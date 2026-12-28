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
zh.DeleteModel=要一起删除语音识别模型吗？它占 0.7 到 1 GB，以后要用可以重新下载。它在：%n%1%n%n设置、记忆和对话会保留在 %2。
en.DeleteModel=Delete the speech model too? It takes 0.7 to 1 GB and can be downloaded again. It is in:%n%1%n%nSettings, memories and conversations are kept in %2.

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

// The folder that the user chose for the speech model, from voice.json, see VoiceModel.cs. Empty if it is in the usual one.
function Chosen: String;
var
  Raw: AnsiString;
  S: String;
  I: Integer;
begin
  Result := '';
  if not LoadStringFromFile(GetEnv('USERPROFILE') + '\.SightPilot\voice.json', Raw) then Exit;
  S := UTF8Decode(Raw);
  I := Pos('"folder":"', S);
  if I = 0 then Exit;
  I := I + Length('"folder":"');
  try
    while S[I] <> '"' do begin
      if Copy(S, I, 2) = '\u' then begin
        Result := Result + Chr(StrToInt('$' + Copy(S, I + 2, 4)));
        I := I + 6;
      end else begin
        if S[I] = '\' then I := I + 1;
        Result := Result + S[I];
        I := I + 1;
      end;
    end;
  except
    Result := '';   // damaged
  end;
end;

// Whether the speech model or a part of it is in the folder. Only its own files are deleted, for the folder may be the user's.
function Model(Folder: String; Delete: Boolean): Boolean;
var
  Names, Ends: TArrayOfString;
  I, J: Integer;
  Name: String;
begin
  Result := False;
  if Folder = '' then Exit;
  Names := ['Qwen3-ASR-0.6B.Q4_K_M.gguf', 'Qwen3-ASR-0.6B.mmproj-Q8_0.gguf', 'Qwen3-ASR-0.6B-Q8_0.gguf', 'mmproj-Qwen3-ASR-0.6B-Q8_0.gguf'];
  Ends := ['', '.part', '.moving', '.part.moving'];
  for I := 0 to GetArrayLength(Names) - 1 do
    for J := 0 to GetArrayLength(Ends) - 1 do begin
      Name := AddBackslash(Folder) + Names[I] + Ends[J];
      if not FileExists(Name) then Continue;
      Result := True;
      if Delete then DelTree(Name, False, True, False);
    end;
end;

// Only what is made again when it is needed. What the user has is kept: conversations, memory and settings, also how the pages
// were left, which is in webview2.
procedure Leftovers;
var
  Python: String;
begin
  Python := ExpandConstant('{localappdata}\SightPilot\python');
  if FileExists(Python + '\pyvenv.cfg') then DelTree(Python, True, True, True);
  if GetEnv('USERPROFILE') = '' then Exit;
  DelTree(GetEnv('USERPROFILE') + '\.SightPilot\update', True, True, True);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Models, Where: String;
  Folders: TArrayOfString;
  I: Integer;
begin
  if Step <> usPostUninstall then Exit;
  Leftovers;
  Models := ExpandConstant('{localappdata}\SightPilot\models');
  Folders := [Models + '\lightstudio\Qwen3-ASR-0.6B-Q4_K_M-GGUF', Models + '\ggml-org\Qwen3-ASR-0.6B-GGUF', Chosen];   // the second is of versions up to 0.1.1
  if SameText(Folders[2], Folders[0]) or SameText(Folders[2], Folders[1]) then Folders[2] := '';
  for I := 0 to 2 do
    if Model(Folders[I], False) then begin
      if Where <> '' then Where := Where + #13#10;
      Where := Where + Folders[I];
    end;
  if Where <> '' then
    if SuppressibleMsgBox(FmtMessage(CustomMessage('DeleteModel'), [Where, GetEnv('USERPROFILE') + '\.SightPilot']), mbConfirmation, MB_YESNO, IDNO) = IDYES then
      for I := 0 to 2 do Model(Folders[I], True);
  // Those that are empty now, or were since the model was moved.
  if SameText(ExtractFileName(Folders[2]), 'SightPilot-voice') then RemoveDir(Folders[2]);
  RemoveDir(Folders[0]);
  RemoveDir(Folders[1]);
  RemoveDir(Models + '\lightstudio');
  RemoveDir(Models + '\ggml-org');
  RemoveDir(Models);
  RemoveDir(ExpandConstant('{localappdata}\SightPilot'));
end;
