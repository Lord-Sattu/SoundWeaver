; Microsoft Store Win32 EXE Installer Script for SoundWeaver (Windows x64)
; Recommended Partner Center Silent Install:   ms-store.exe /VERYSILENT /SUPPRESSMSGBOXES /SP- /NORESTART
; Recommended Partner Center Silent Uninstall: "{pf}\SoundWeaver\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART

#ifndef MyAppVersion
  #define MyAppVersion "1.0.1"
#endif
#ifndef PublishDir
  #define PublishDir "bin\Release\net11.0\win-x64\publish"
#endif
#ifndef OutDir
  #define OutDir "..\.."
#endif

#define MyAppName "SoundWeaver"
#define MyAppPublisher "Lord Sattu"
#define MyAppUrl "https://github.com/Lord-Sattu/SoundWeaver"
#define MyAppExeName "SoundWeaver.exe"
#define DoubleAmp(Value) StringChange(Value, "&", "&&")

[Setup]
AppId={{9EE19CF4-B6A4-4C66-820F-BE88AC67FFC6}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
AppUpdatesURL={#MyAppUrl}/releases
AppCopyright=Copyright (C) 2026 {#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
DefaultDirName={autopf}\{#MyAppName}
SetupIconFile=icon.ico
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
DisableWelcomePage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline dialog
CloseApplications=force
RestartIfNeededByRun=no
OutputDir={#OutDir}
OutputBaseFilename=ms-store
Compression=lzma2/ultra64
LZMANumBlockThreads=4
SolidCompression=yes
WizardStyle=modern slate

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#DoubleAmp(MyAppName)}}"; Flags: nowait postinstall skipifsilent
