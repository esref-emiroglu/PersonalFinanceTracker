param(
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$appPath = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows\PersonalFinanceTracker.Wpf.exe'
$builderPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'PersonalFinanceTracker.Wpf.PreviewTool\bin\Debug\net10.0-windows\PersonalFinanceTracker.Wpf.PreviewTool.exe'
$realPath = [System.IO.Path]::GetFullPath('C:\Users\esref\AppData\Local\PersonalFinanceTracker\transactions.db')
$tempBase = [System.IO.Path]::GetFullPath((Join-Path $env:TEMP 'PersonalFinanceTracker-VisualReview'))
$guid = [Guid]::NewGuid().ToString('N')
$testRoot = Join-Path $tempBase $guid
$testPath = Join-Path $testRoot 'transactions-preview.db'

if (-not (Test-Path -LiteralPath $appPath -PathType Leaf)) {
    throw "WPF uygulaması bulunamadı. Önce Visual Studio'da çözümü derleyin: $appPath"
}
if (-not (Test-Path -LiteralPath $builderPath -PathType Leaf)) {
    throw "Görsel test veritabanı hazırlayıcısı bulunamadı. Önce çözümü derleyin: $builderPath"
}
if ([string]::Equals([System.IO.Path]::GetFullPath($testPath), $realPath, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'Güvenlik kontrolü durdurdu: test yolu gerçek veritabanıyla aynı.'
}
if (-not $testPath.StartsWith($tempBase + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'Güvenlik kontrolü durdurdu: önizleme dosyası geçici klasörün dışında.'
}
if (Test-Path -LiteralPath $testRoot) {
    throw 'Güvenlik kontrolü durdurdu: rastgele test klasörü zaten mevcut; üzerine yazılmadı.'
}
if ((Test-Path -LiteralPath $tempBase) -and ((Get-Item -LiteralPath $tempBase).Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw 'Güvenlik kontrolü durdurdu: görsel inceleme geçici klasörü bağlantı noktası olamaz.'
}

function Start-IsolatedAppProcess {
    param([string]$Arguments, [switch]$Wait)
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $appPath
    $startInfo.WorkingDirectory = Split-Path -Parent $appPath
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $false
    $startInfo.Arguments = $Arguments
    $startInfo.EnvironmentVariables['PERSONAL_FINANCE_TRACKER_TEST_DB_ROOT'] = $testRoot
    $startInfo.EnvironmentVariables['PERSONAL_FINANCE_TRACKER_TEST_DB_PATH'] = $testPath
    $process = [System.Diagnostics.Process]::Start($startInfo)
    if ($null -eq $process) { throw 'Test uygulaması başlatılamadı.' }
    if ($Wait) {
        if (-not $process.WaitForExit(90000)) {
            throw 'Test veritabanı hazırlama 90 saniyede tamamlanmadı. Uygulama başlatılmadı ve gerçek veritabanına geçilmedi.'
        }
        if ($process.ExitCode -ne 0) {
            $errorPath = Join-Path $testRoot 'preview-prepare-error.txt'
            $detail = if (Test-Path -LiteralPath $errorPath) { Get-Content -LiteralPath $errorPath -Raw } else { 'Ayrıntılı hata kaydı oluşturulamadı.' }
            throw "Test veritabanı hazırlığı başarısız oldu (kod $($process.ExitCode)). $detail Uygulama başlatılmadı ve gerçek veritabanına geçilmedi."
        }
    }
    return $process
}

function Prepare-IsolatedPreviewDatabase {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $builderPath
    $startInfo.WorkingDirectory = Split-Path -Parent $builderPath
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.Arguments = "--prepare `"$testPath`" `"$testRoot`""
    $process = [System.Diagnostics.Process]::Start($startInfo)
    if ($null -eq $process) { throw 'Test veritabanı hazırlayıcısı başlatılamadı.' }
    if (-not $process.WaitForExit(90000)) {
        try { $process.Kill($true) } catch { }
        throw 'Test veritabanı hazırlama 90 saniyede tamamlanmadı. WPF başlatılmadı.'
    }
    $output = $process.StandardOutput.ReadToEnd()
    if ($process.ExitCode -ne 0) {
        throw "Test veritabanı hazırlığı başarısız oldu: $($process.StandardError.ReadToEnd())"
    }
    if (-not [string]::IsNullOrWhiteSpace($output)) { Write-Host $output.Trim() }
}

Write-Host 'GÜVENLİ GÖRSEL İNCELEME MODU' -ForegroundColor Yellow
Write-Host 'Gerçek veritabanı açılmayacak; kullanıcı verileri kopyalanmayacak.'
Write-Host "Geçici test dosyası: $testPath"

try {
    New-Item -ItemType Directory -Path $testRoot -Force:$false | Out-Null
    Prepare-IsolatedPreviewDatabase
    $verify = Start-IsolatedAppProcess '--validate-test-db' -Wait
    if (-not (Test-Path -LiteralPath $testPath -PathType Leaf)) {
        throw 'Hazırlama sonrası test veritabanı bulunamadı; gerçek veritabanına dönülmedi.'
    }
    $item = Get-Item -LiteralPath $testPath
    if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'Test veritabanı bağlantı noktası olarak algılandı; WPF başlatılmadı.'
    }
    Write-Host 'Şema 4 ve SQLite bütünlüğü uygulamanın salt okunur doğrulamasından geçti.' -ForegroundColor Green
    if ($ValidateOnly) {
        Write-Host 'Yalnızca doğrulama istendi; WPF penceresi açılmadı.'
        return
    }
    $application = Start-IsolatedAppProcess ''
    Start-Sleep -Seconds 2
    $application.Refresh()
    if ($application.HasExited) {
        throw "WPF uygulaması test veritabanıyla açılırken kapandı (kod $($application.ExitCode))."
    }
    Write-Host 'WPF uygulaması açıldı. Üst kısımda TEST MODU işareti görünmelidir.' -ForegroundColor Green
    Write-Host "İşlem numarası: $($application.Id)"
    Write-Host "Test veritabanı: $testPath"
    Write-Host 'Örnek kayıtlar yalnızca bu geçici dosyadadır. Uygulamayı kapatınca dosya yerinde kalır; kendiniz silebilirsiniz.'
}
catch {
    throw "Güvenli önizleme başlatılamadı: $($_.Exception.Message) Gerçek veritabanına fallback yapılmadı."
}
