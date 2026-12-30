#define Product "OLED Guard"
#define Exe "OLED-Guard.exe"
#ifndef ReleaseDir
  #define ReleaseDir "..\..\releases"
#endif
#define Payload AddBackslash(SourcePath) + "..\build\installed\" + Exe
#define Version GetStringFileInfo(Payload, "ProductVersion")

[Setup]
AppId={{CFDB4C37-8B42-4794-BAD3-D3909A5BFE69}
AppName={#Product}
AppVersion={#Version}
AppPublisher=nadilk
AppPublisherURL=https://github.com/nadilk/oled-guard
AppSupportURL=https://github.com/nadilk/oled-guard/issues
AppUpdatesURL=https://github.com/nadilk/oled-guard/releases
DefaultDirName={localappdata}\Programs\OLED Guard
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir={#ReleaseDir}
OutputBaseFilename=OLED-Guard-Setup-{#Version}-x64
SetupIconFile=..\assets\OLED-Guard.ico
UninstallDisplayIcon={app}\{#Exe}
UninstallDisplayName={#Product}
VersionInfoVersion={#Version}
VersionInfoProductName={#Product}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=no
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
en.CloseGuard=Close OLED Guard from the system tray and retry.
ru.CloseGuard=Закройте OLED Guard через меню в трее и повторите попытку.

[Files]
Source: "{#Payload}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#Product}"; Filename: "{app}\{#Exe}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#Exe}"; Flags: nowait; Check: IsGuardUpdate
Filename: "{app}\{#Exe}"; Description: "{cm:LaunchProgram,{#Product}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#Exe}"; Parameters: "--exit"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "StopGuard"
Filename: "{app}\{#Exe}"; Parameters: "--startup-off"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "RemoveLogin"

[Code]
function IsGuardUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:OLEDUPDATE|0}') = '1');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Path: String;
  ExitCode: Integer;
begin
  Result := '';
  Path := ExpandConstant('{app}\{#Exe}');
  if FileExists(Path) then begin
    if not Exec(Path, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
      Result := CustomMessage('CloseGuard');
  end;
end;
