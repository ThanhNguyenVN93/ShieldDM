; ShieldDM 1.0 - Inno Setup 6 Installer Script
; Compile with: iscc.exe ShieldDM-Setup.iss (after running .\publish-release.ps1)

#define MyAppName "ShieldDM"
#define MyAppVersion "1.0.12"
#define MyAppPublisher "ShieldDM"
#define MyAppExeName "ShieldDM.exe"

[Setup]
AppId={{8F4B9A21-6B3C-4E11-9D4A-3A7C9E1B5D20}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
CloseApplications=yes
PrivilegesRequired=lowest
OutputDir=dist\Installer
OutputBaseFilename=ShieldDM-Setup-{#MyAppVersion}
SetupIconFile=src\ShieldDM\Assets\shielddm.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
; Uncomment below once you have a Code Signing certificate configured in Inno Setup:
; SignTool=signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $f

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "Launch ShieldDM minimized on Windows startup"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "dist\ShieldDM\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; Optional Startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ShieldDM"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Flags: uninsdeletevalue; Tasks: startup

; Clean up Native Messaging & External Extension keys on uninstall (ShieldDM writes paths at first launch)
Root: HKCU; Subkey: "Software\Google\Chrome\NativeMessagingHosts\com.shielddm.native"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Edge\NativeMessagingHosts\com.shielddm.native"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Mozilla\NativeMessagingHosts\com.shielddm.native"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Google\Chrome\Extensions\bdcbgblmpfhcainimbfbplckjbohgjem"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Edge\Extensions\oiahbiipeggjdjioknnmnoogfclhniii"; Flags: uninsdeletekey

; Register ShieldDM in Windows "Open with" for .torrent files
Root: HKCU; Subkey: "Software\Classes\.torrent\OpenWithProgids"; ValueType: string; ValueName: "ShieldDM.Torrent"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\ShieldDM.Torrent"; ValueType: string; ValueName: ""; ValueData: "ShieldDM Torrent File"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\ShieldDM.Torrent\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\ShieldDM.Torrent\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
procedure KillRunningShieldDM;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ShieldDM.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ShieldDM.NativeHost.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  KillRunningShieldDM;
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  KillRunningShieldDM;
  Result := True;
end;
