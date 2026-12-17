param(
    [string]$Version = "2.7.2",
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    [switch]$BuildInstaller
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$solutionPath = Join-Path $repoRoot "PersonalFinanceTracker.slnx"
$wpfProjectPath = Join-Path $repoRoot "PersonalFinanceTracker.Wpf\PersonalFinanceTracker.Wpf.csproj"
$outputDir = Join-Path $repoRoot "dist\PersonalFinanceTracker-$Version-$Runtime"

Write-Host "==================================================" -ForegroundColor Cyan
Write-Host " Personal Finance Tracker Release Publisher" -ForegroundColor Cyan
Write-Host " Version : $Version | Runtime : $Runtime | Config : $Configuration" -ForegroundColor Cyan
Write-Host "==================================================" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "`n[1/3] Running full test suite before publishing..." -ForegroundColor Yellow
    & dotnet test $solutionPath --configuration $Configuration --verbosity minimal
    if ($LASTEXITCODE -ne 0) {
        throw "Test suite failed with exit code $LASTEXITCODE. Release publish aborted."
    }
}
else {
    Write-Host "`n[1/3] Skipping test run (-SkipTests specified)." -ForegroundColor DarkYellow
}

if (Test-Path $outputDir) {
    Remove-Item -Path $outputDir -Recurse -Force
}
New-Item -Path $outputDir -ItemType Directory -Force | Out-Null

Write-Host "`n[2/3] Publishing self-contained single-file WPF executable..." -ForegroundColor Yellow
& dotnet publish $wpfProjectPath `
    --configuration $Configuration `
    --runtime $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:Version=$Version `
    --output $outputDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$exePath = Join-Path $outputDir "PersonalFinanceTracker.Wpf.exe"
if (-not (Test-Path $exePath)) {
    throw "Expected executable not found at $exePath"
}

Write-Host "`n[3/4] Packaging portable ZIP & computing SHA-256 checksums..." -ForegroundColor Yellow
$sha256 = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash
$sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 2)
$timestamp = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss zzz")

$distRoot = Join-Path $repoRoot "dist"
$zipFileName = "PersonalFinanceTracker-$Version-$Runtime.zip"
$zipPath = Join-Path $distRoot $zipFileName
if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}

$versionContent = @"
Personal Finance Tracker
Version   : $Version
Runtime   : $Runtime
Config    : $Configuration
BuiltAt   : $timestamp
File      : PersonalFinanceTracker.Wpf.exe ($sizeMb MB)
SHA-256   : $sha256
"@
Set-Content -Path (Join-Path $outputDir "VERSION.txt") -Value $versionContent -Encoding UTF8

Compress-Archive -Path "$outputDir\*" -DestinationPath $zipPath -CompressionLevel Optimal -Force
$zipSha256 = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash
$zipSizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)

$versionContentWithZip = @"
$versionContent
Portable  : $zipFileName ($zipSizeMb MB)
ZIP SHA256: $zipSha256
"@
Set-Content -Path (Join-Path $outputDir "VERSION.txt") -Value $versionContentWithZip -Encoding UTF8

$checksumsContent = @"
$sha256 *PersonalFinanceTracker-$Version-$Runtime\PersonalFinanceTracker.Wpf.exe
$zipSha256 *$zipFileName
"@
Set-Content -Path (Join-Path $distRoot "SHA256SUMS.txt") -Value $checksumsContent -Encoding UTF8

if ($BuildInstaller) {
    Write-Host "`n[4/4] Building Inno Setup installer..." -ForegroundColor Yellow
    $issPath = Join-Path $repoRoot "installer\PersonalFinanceTracker.iss"
    $isccCmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    $isccPath = if ($isccCmd) { $isccCmd.Source } else {
        @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "${env:ProgramFiles}\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
    }

    if ($isccPath) {
        & $isccPath "/DMyAppVersion=$Version" "/DMyAppRuntime=$Runtime" $issPath
        if ($LASTEXITCODE -ne 0) {
            throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
        }
        Write-Host "Installer built in: $distRoot\installer" -ForegroundColor Green
    }
    else {
        Write-Warning "Inno Setup 6 (iscc.exe) not found. Skipping setup compiler; .iss template is ready at $issPath."
    }
}
else {
    Write-Host "`n[4/4] Skipping Inno Setup compiler (pass -BuildInstaller when iscc.exe is available)." -ForegroundColor DarkYellow
}

Write-Host "`nRelease ready : $outputDir" -ForegroundColor Green
Write-Host "Executable    : $exePath ($sizeMb MB)" -ForegroundColor Green
Write-Host "EXE SHA-256   : $sha256" -ForegroundColor Green
Write-Host "Portable ZIP  : $zipPath ($zipSizeMb MB)" -ForegroundColor Green
Write-Host "ZIP SHA-256   : $zipSha256" -ForegroundColor Green
