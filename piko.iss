; Per-user installer: no administrator rights. Built on CI with Inno Setup.
#ifndef Version
  #define Version "0.9.0"
#endif
[Setup]
AppId={{7C1B7E0E-5C6B-4E7B-9F0E-51A0C4B7D2A1}
AppName=Piko
AppVersion={#Version}
DefaultDirName={localappdata}\Programs\Piko
DefaultGroupName=Piko
PrivilegesRequired=lowest
OutputDir=installer
OutputBaseFilename=Piko-setup
SetupIconFile=Piko.App\piko.ico
UninstallDisplayIcon={app}\Piko.exe
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Files]
Source: "out\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\Piko"; Filename: "{app}\Piko.exe"

[Registry]
; Removes "start with Windows" on uninstall. Your notes are left where they are.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Piko"; ValueType: none; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\Piko.exe"; Description: "Open Piko"; Flags: nowait postinstall skipifsilent
