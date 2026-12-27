; The installer, made by pack.ps1. For the one user, without an administrator. What belongs to the user lies in .SightPilot in
; their profile and is never touched here.
#define Name "SightPilot"

[Setup]
AppId={{7C0E1B52-5B0B-4C5E-9D0A-3F6A2E8C41D7}
AppName={#Name}
AppVersion={#Version}
AppPublisher=Thomasff
AppPublisherURL=https://github.com/Thomasff/SightPilot
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={localappdata}\Programs\{#Name}
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=yes
ShowLanguageDialog=yes
UsePreviousLanguage=no
AppMutex=SightPilot-installed
CloseApplications=no
SetupIconFile=src\Shell\app.ico
UninstallDisplayIcon={app}\SightPilot.exe
UninstallDisplayName={#Name}
WizardStyle=modern dynamic
Compression=lzma2/ultra64
SolidCompression=yes
OutputBaseFilename={#Name}-{#Version}-Setup

[Languages]
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
zh.DeleteModel=要一起删除语音识别模型吗？它占 0.7 到 1 GB，以后要用可以重新下载。%n%n设置、记忆和对话会保留在 %1。
en.DeleteModel=Delete the speech model too? It takes 0.7 to 1 GB and can be downloaded again.%n%nSettings, memories and conversations are kept in %1.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"

[InstallDelete]
; What the version before had and this one may not. Only where that version is, for the user can choose any folder.
Type: filesandordirs; Name: "{app}\web"; Check: Before
Type: filesandordirs; Name: "{app}\fixtures"; Check: Before
; Not the whole folder: the speech model lies in it too if the user chose {localappdata}\SightPilot.
Type: files; Name: "{app}\models\*.onnx"; Check: Before
Type: filesandordirs; Name: "{app}\llama"; Check: Before
Type: filesandordirs; Name: "{app}\licenses"; Check: Before

[Files]
Source: "{#From}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\SightPilot.exe"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\SightPilot.exe"; Tasks: desktopicon

[Registry]
; Written by the program if the user has it open with Windows, see Startup.cs.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#Name}"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueType: none; ValueName: "{#Name}"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\SightPilot.exe"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent
; An update that the program started itself.
Filename: "{app}\SightPilot.exe"; Flags: nowait; Check: Updating

[Code]
function Before: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\SightPilot.Agent.exe')) and FileExists(ExpandConstant('{app}\unins000.exe'));
end;

function Updating: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

function InitializeSetup: Boolean;
var
  Left: Integer;
begin
  // The program that started this is still closing.
  Left := 100;
  while Updating and CheckForMutexes('SightPilot-installed') and (Left > 0) do begin
    Sleep(200);
    Left := Left - 1;
  end;
  Result := True;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Models: String;
begin
  if Step <> usPostUninstall then Exit;
  Models := ExpandConstant('{localappdata}\SightPilot\models');
  if not DirExists(Models) then Exit;
  if SuppressibleMsgBox(FmtMessage(CustomMessage('DeleteModel'), [GetEnv('USERPROFILE') + '\.SightPilot']), mbConfirmation, MB_YESNO, IDNO) <> IDYES then Exit;
  DelTree(Models + '\lightstudio\Qwen3-ASR-0.6B-Q4_K_M-GGUF', True, True, True);
  RemoveDir(Models + '\lightstudio');
  DelTree(Models + '\ggml-org\Qwen3-ASR-0.6B-GGUF', True, True, True);   // of versions up to 0.1.1
  RemoveDir(Models + '\ggml-org');
  RemoveDir(Models);
  RemoveDir(ExpandConstant('{localappdata}\SightPilot'));
end;
