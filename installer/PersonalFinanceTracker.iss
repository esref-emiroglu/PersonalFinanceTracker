#ifndef MyAppVersion
  #define MyAppVersion "2.9.0"
#endif
#ifndef MyAppRuntime
  #define MyAppRuntime "win-x64"
#endif

#define MyAppName "Personal Finance Tracker"
#define MyAppPublisher "Eşref Emiroğlu"
#define MyAppExeName "PersonalFinanceTracker.Wpf.exe"
#define MyAppAssocName "PersonalFinanceTracker.EncryptedBackup"
#define MyAppAssocExt ".pftbak"

[Setup]
AppId={{8E2D7D3A-5A2F-4F96-9A3B-0E5B9A1B2100}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/MUH4FIZ/PersonalFinanceTracker
AppSupportURL=https://github.com/MUH4FIZ/PersonalFinanceTracker/issues
AppUpdatesURL=https://github.com/MUH4FIZ/PersonalFinanceTracker/releases
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist\installer
OutputBaseFilename=PersonalFinanceTracker-{#MyAppVersion}-{#MyAppRuntime}-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "associatepftbak"; Description: ".pftbak şifreli yedek dosyalarını bu uygulama ile ilişkilendir"; GroupDescription: "Dosya İlişkilendirme"

[Files]
Source: "..\dist\PersonalFinanceTracker-{#MyAppVersion}-{#MyAppRuntime}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\PersonalFinanceTracker-{#MyAppVersion}-{#MyAppRuntime}\VERSION.txt"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Per-user .pftbak encrypted backup file association
Root: HKCU; Subkey: "Software\Classes\{#MyAppAssocExt}"; ValueType: string; ValueName: ""; ValueData: "{#MyAppAssocName}"; Flags: uninsdeletevalue; Tasks: associatepftbak
Root: HKCU; Subkey: "Software\Classes\{#MyAppAssocName}"; ValueType: string; ValueName: ""; ValueData: "Personal Finance Tracker Şifreli Yedek (.pftbak)"; Flags: uninsdeletekey; Tasks: associatepftbak
Root: HKCU; Subkey: "Software\Classes\{#MyAppAssocName}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: associatepftbak
Root: HKCU; Subkey: "Software\Classes\{#MyAppAssocName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: associatepftbak

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
