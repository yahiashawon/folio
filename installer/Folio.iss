; Folio - Inno Setup installer script
; Build the publish output first (tools\build.ps1 does this for you), then compile with:
;   ISCC.exe /DMyAppVersion=2.0.0 installer\Folio.iss

#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif

#define MyAppName "Folio"
#define MyAppPublisher "Md Yahia Shawon"
#define MyAppURL "https://github.com/yahiashawon"
#define MyAppExeName "Folio.exe"
#define MyAppProgId "Folio.Document"
#define PublishDir "..\artifacts\publish"

[Setup]
; A stable AppId keeps upgrades and uninstall entries consistent between versions.
AppId=com.folio.reader
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
LicenseFile=..\LICENSE
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoDescription=Folio Setup
VersionInfoCompany={#MyAppPublisher}
VersionInfoCopyright=Copyright (c) 2026 Md Yahia Shawon

; Per-user install: no administrator rights required.
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

; Folio is a 64-bit application for Windows 10 1809 or newer.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

OutputDir=..\dist
OutputBaseFilename=Folio-Setup-{#MyAppVersion}
SetupIconFile=..\assets\folio.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes
SetupLogging=yes
AllowNoIcons=yes
DisableWelcomePage=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "pdfassoc"; Description: "Associate .pdf files with Folio"; GroupDescription: "File associations:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Folio's own open-source license.
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
; Third-party notices shipped with the PDF engine.
Source: "..\third_party\pdfium\LICENSE"; DestDir: "{app}\licenses"; DestName: "pdfium-binaries-LICENSE.txt"; Flags: ignoreversion
Source: "..\third_party\pdfium\VERSION"; DestDir: "{app}\licenses"; DestName: "pdfium-VERSION.txt"; Flags: ignoreversion
Source: "..\third_party\pdfium\licenses\*"; DestDir: "{app}\licenses\pdfium"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\third_party\bouncycastle\LICENSE.md"; DestDir: "{app}\licenses"; DestName: "bouncycastle-LICENSE.txt"; Flags: ignoreversion
Source: "..\third_party\jint\LICENSE.txt"; DestDir: "{app}\licenses"; DestName: "jint-LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "Folio - a calm, focused PDF reader"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "Folio - a calm, focused PDF reader"; Tasks: desktopicon

[Registry]
; --- Optional .pdf association (current user only, removed on uninstall) ---
Root: HKCU; Subkey: "Software\Classes\.pdf"; ValueType: string; ValueName: ""; ValueData: "{#MyAppProgId}"; Flags: uninsdeletevalue; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "{#MyAppProgId}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\{#MyAppProgId}"; ValueType: string; ValueName: ""; ValueData: "Folio PDF Document"; Flags: uninsdeletekey; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\{#MyAppProgId}"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "Folio PDF Document"; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\{#MyAppProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\{#MyAppProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: pdfassoc
; Lets Folio show up under "Open with" and in Windows Default apps.
Root: HKCU; Subkey: "Software\Classes\Applications\{#MyAppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Classes\Applications\{#MyAppExeName}\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Folio\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Folio\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Folio - a calm, focused PDF reader"; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\Folio\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "{#MyAppProgId}"; Tasks: pdfassoc
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "Software\Folio\Capabilities"; Flags: uninsdeletevalue; Tasks: pdfassoc

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Leftover single-instance/lock files, if any (user settings in %LocalAppData%\Folio are kept on purpose).
Type: filesandordirs; Name: "{app}\logs"
