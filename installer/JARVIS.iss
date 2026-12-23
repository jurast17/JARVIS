; Plug-and-play per-user Inno Setup 6 installer for J.A.R.V.I.S (no admin UAC prompt).
; Self-contained win-x64 build: zero .NET install required for end users.

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\out\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\out\release"
#endif

[Setup]
AppId={{8F54B2A9-6C3D-4E7A-9B18-2D4E6F8A1C3B}
AppName=J.A.R.V.I.S
AppVersion={#MyAppVersion}
AppVerName=J.A.R.V.I.S v{#MyAppVersion}
AppPublisher=jurast17
AppPublisherURL=https://github.com/jurast17/JARVIS
AppSupportURL=https://github.com/jurast17/JARVIS/issues
AppUpdatesURL=https://github.com/jurast17/JARVIS/releases/latest
DefaultDirName={localappdata}\Programs\JARVIS
DefaultGroupName=J.A.R.V.I.S
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=JARVIS-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\windows\src\JARVIS.App\JARVIS.ico
UninstallDisplayIcon={app}\JARVIS.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\JARVIS.SingleInstance
CloseApplications=force
RestartApplications=no
MinVersion=10.0.19041

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce
Name: "autostart"; Description: "Start J.A.R.V.I.S automatically with Windows (system tray)"; GroupDescription: "Startup:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\J.A.R.V.I.S"; Filename: "{app}\JARVIS.exe"
Name: "{group}\Uninstall J.A.R.V.I.S"; Filename: "{uninstallexe}"
Name: "{autodesktop}\J.A.R.V.I.S"; Filename: "{app}\JARVIS.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "JARVIS"; ValueData: """{app}\JARVIS.exe"" --autostart"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\JARVIS.exe"; Description: "{cm:LaunchProgram,J.A.R.V.I.S}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  ErrCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if not FileExists(ExpandConstant('{sys}\vcruntime140_1.dll')) then
    begin
      if MsgBox('J.A.R.V.I.S voice recognition requires the Microsoft Visual C++ Redistributable (x64), which appears to be missing on this PC.' + #13#10#13#10 + 'Open the official Microsoft download page now?', mbConfirmation, MB_YESNO) = IDYES then
      begin
        ShellExec('open', 'https://aka.ms/vs/17/release/vc_redist.x64.exe', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
      end;
    end;
  end;
end;
