; Built by installer\build.ps1. Directives were checked against the Inno Setup 7.1.1 help.
#define AppExe "RemoteLauncher.exe"
; Read from the published program, whose version comes from Directory.Build.props.
#define AppVersion GetStringFileInfo("..\publish\" + AppExe, "ProductVersion")
#define AppPublisher GetStringFileInfo("..\publish\" + AppExe, "CompanyName")
; The name people see, from Directory.Build.props. Folders, AppId, task and firewall names do not follow it.
#define AppName GetStringFileInfo("..\publish\" + AppExe, "ProductName")
; "0.13.1-test-usbip-1" for a test build: see TestEdition in Directory.Build.props.
#define TestAt Pos("-test-", AppVersion)
#if TestAt > 0
  #define OutputName AppName + "-Test-" + Copy(AppVersion, TestAt + 6) + "-" + Copy(AppVersion, 1, TestAt - 1)
#else
  #define OutputName AppName + "-Setup-" + AppVersion
#endif
; What earlier versions called the Start menu entry.
#define FirstName "원격 런처"
#define SecondName "Farline"

[Setup]
; Never change this: an upgrade finds the earlier install by it.
AppId={{6F3A2C71-9B4E-4D8A-A1C6-2E5B7D90F413}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\RemoteLauncher
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; The launcher may be waiting by the clock. It is asked to quit (see CloseLauncher) and never ended,
; because ending it during a session would leave the tablet shared.
CloseApplications=no
; The uninstaller looks at the user's own settings folder on purpose.
UsedUserAreasWarning=no
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile=..\App\Assets\app.ico
OutputDir=..\publish
OutputBaseFilename={#OutputName}
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Files]
; Only the launcher. Other companies' programs are not included.
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
; The licences of everything that is inside the program.
Source: "..\publish\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
; The licence of the font that is inside the program.
Source: "..\App\Fonts\Pretendard-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
Type: files; Name: "{autoprograms}\{#FirstName}.lnk"

Type: files; Name: "{autoprograms}\{#SecondName}.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Code]
const
  RunningMutex = 'Local\RemoteLauncher';
  EventModifyState = $0002;

function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

{ Asks a launcher that is waiting by the clock to quit. It does not while a remote session is on.
  True once none is running; False when the user gives up. }
function CloseLauncher: Boolean;
var
  Event: THandle;
  I: Integer;
begin
  repeat
    if CheckForMutexes(RunningMutex) then
    begin
      Event := OpenEvent(EventModifyState, False, 'Local\RemoteLauncher.Quit');
      if Event <> 0 then
      begin
        SetEvent(Event);
        CloseHandle(Event);
        for I := 1 to 40 do
          if CheckForMutexes(RunningMutex) then
            Sleep(250);
      end;
    end;
    Result := not CheckForMutexes(RunningMutex);
    if not Result then
      if SuppressibleMsgBox(
        '{#AppName}가 아직 켜져 있습니다.' + #13#10 + #13#10 +
        '원격 중이면 끊지 않습니다. 먼저 원격을 끝낸 뒤, 작업 표시줄 알림 영역의 아이콘에서 종료(Quit)하고 "다시 시도"를 누르세요.',
        mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
        exit;
  until Result;
end;

{ The tested programs are for x64 only, so ARM is turned away with the reason. }
function InitializeSetup: Boolean;
begin
  Result := not IsArm64;
  if not Result then
    SuppressibleMsgBox('ARM 프로세서를 쓰는 Windows에는 설치할 수 없습니다.' + #13#10 +
      '함께 쓰는 프로그램을 x64에서만 시험해 ARM PC에서는 동작을 확인하지 못했습니다.',
      mbCriticalError, MB_OK, IDOK);
  if Result then
    Result := CloseLauncher;
end;

{ A sign-in entry the launcher made, in the profiles that are loaded now. }
procedure RemoveSignInEntry(const Name: String);
var
  Users: TArrayOfString;
  I: Integer;
begin
  if not RegGetSubkeyNames(HKEY_USERS, '', Users) then
    exit;
  for I := 0 to GetArrayLength(Users) - 1 do
    RegDeleteValue(HKEY_USERS, Users[I] + '\Software\Microsoft\Windows\CurrentVersion\Run', Name);
end;

{ The uninstaller may run as another administrator than the person who used the launcher,
  so every user profile on the computer is looked at. }
function ProfileFolders: TArrayOfString;
var
  Keys: TArrayOfString;
  I, N: Integer;
  Root, Path: String;
begin
  Root := 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList';
  SetArrayLength(Result, 0);
  if not RegGetSubkeyNames(HKLM64, Root, Keys) then
    exit;
  for I := 0 to GetArrayLength(Keys) - 1 do
    if RegQueryStringValue(HKLM64, Root + '\' + Keys[I], 'ProfileImagePath', Path) and (Pos('%', Path) = 0) then
    begin
      N := GetArrayLength(Result);
      SetArrayLength(Result, N + 1);
      Result[N] := Path;
    end;
end;

{ True when the launcher has written down a change it can still take back. }
function HasRecordedChanges: Boolean;
var
  Profiles: TArrayOfString;
  Text: AnsiString;
  I: Integer;
begin
  Result := False;
  Profiles := ProfileFolders;
  for I := 0 to GetArrayLength(Profiles) - 1 do
    if LoadStringFromFile(Profiles[I] + '\AppData\Roaming\RemoteLauncher\changes.json', Text) then
      if Pos('"', String(Text)) > 0 then
        Result := True;
end;

{ A program that is running cannot be opened for writing. }
function InUse(const Path: String): Boolean;
var
  Stream: TFileStream;
begin
  Result := False;
  if not FileExists(Path) then
    exit;
  try
    Stream := TFileStream.Create(Path, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

{ ---- What versions up to 0.13 made for VirtualHere, which the launcher no longer uses. The app itself knows
  nothing of it any more, so it is taken away here: at an upgrade and at the removal. Only what the launcher
  made is touched, and nothing is asked. ---- }

{ Whether Windows has a rule for a program in one of the launcher's folders. Reading the list takes no time,
  while the command that removes them takes seconds and is seldom needed. }
function HasOldFirewallRules: Boolean;
var
  Names: TArrayOfString;
  Rules, Rule: String;
  I: Integer;
begin
  Result := False;
  Rules := 'SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules';
  if not RegGetValueNames(HKLM64, Rules, Names) then
    exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if RegQueryStringValue(HKLM64, Rules, Names[I], Rule) then
    begin
      Rule := Lowercase(Rule);
      if (Pos('\remotelauncher\bin\vh', Rule) > 0) or (Pos('\remotelauncher\virtualhere\vh', Rule) > 0) then
        Result := True;
    end;
end;

{ Removes the firewall entries Windows made for the programs in the launcher's own folder.
  A rule is picked only when its program path is exactly one of these, never by its name. }
procedure RemoveFirewallRules;
var
  Profiles, Names: TArrayOfString;
  I, J, Code: Integer;
  Path, List: String;
begin
  if not HasOldFirewallRules then
    exit;
  Profiles := ProfileFolders;
  Names := ['vhusbdwinw64.exe', 'vhusbdwinarmw64.exe', 'vhusbdwin64.exe', 'vhui64.exe', 'vhuiarm64.exe'];
  List := '';
  for I := 0 to GetArrayLength(Profiles) - 1 do
    for J := 0 to GetArrayLength(Names) - 1 do
    begin
      Path := Profiles[I] + '\AppData\Local\RemoteLauncher\bin\' + Names[J];
      if not InUse(Path) then
      begin
        StringChangeEx(Path, '''', '''''', True);
        if List <> '' then
          List := List + ',';
        List := List + '''' + Path + '''';
      end;
    end;
  for J := 0 to 2 do
  begin
    Path := ExpandConstant('{commonpf64}\RemoteLauncher\VirtualHere\') + Names[J];
    if not InUse(Path) then
    begin
      if List <> '' then
        List := List + ',';
      List := List + '''' + Path + '''';
    end;
  end;
  if List = '' then
    exit;
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "Get-NetFirewallApplicationFilter | Where-Object { $_.Program -in @(' + List +
    ') } | Get-NetFirewallRule | Remove-NetFirewallRule"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ The scheduled tasks run with administrator rights, so none may stay behind. They are looked for by
  the file Windows keeps for each (also one whose user profile is gone) and by every user's SID. }
function TaskCommand(const Verb, Name, Extra: String): Integer;
begin
  if not Exec(ExpandConstant('{sys}\schtasks.exe'), '/' + Verb + ' /TN "' + Name + '"' + Extra, '', SW_HIDE,
    ewWaitUntilTerminated, Result) then
    Result := -1;
end;

function TaskNames: TArrayOfString;
var
  Keys: TArrayOfString;
  Found: TFindRec;
  I, N: Integer;
begin
  SetArrayLength(Result, 0);
  { The uninstaller is a 32-bit program: only sysnative is the real System32 for it. }
  if FindFirst(ExpandConstant('{sysnative}\Tasks\RemoteLauncher VirtualHere *'), Found) then
  try
    repeat
      N := GetArrayLength(Result);
      SetArrayLength(Result, N + 1);
      Result[N] := Found.Name;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
  if RegGetSubkeyNames(HKLM64, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList', Keys) then
    for I := 0 to GetArrayLength(Keys) - 1 do
      if TaskCommand('Query', 'RemoteLauncher VirtualHere ' + Keys[I], '') = 0 then
      begin
        N := GetArrayLength(Result);
        SetArrayLength(Result, N + 1);
        Result[N] := 'RemoteLauncher VirtualHere ' + Keys[I];
      end;
end;

{ Stops and deletes the tasks. Returns the names of those that are still there. }
function RemoveTasks: String;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := '';
  Names := TaskNames;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    { Deleting a task does not stop what it started. }
    TaskCommand('End', Names[I], '');
    TaskCommand('Delete', Names[I], ' /F');
  end;
  Names := TaskNames;
  for I := 0 to GetArrayLength(Names) - 1 do
    if Pos(Names[I], Result) = 0 then
      Result := Result + #13#10 + Names[I];
end;

function ProtectedFolder: String;
begin
  Result := ExpandConstant('{commonpf64}\RemoteLauncher\VirtualHere');
end;

function ProtectedServerBusy: Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  Names := ['vhusbdwinw64.exe', 'vhusbdwinarmw64.exe', 'vhusbdwin64.exe'];
  for I := 0 to GetArrayLength(Names) - 1 do
    if InUse(ProtectedFolder + '\' + Names[I]) then
      Result := True;
end;

{ The programs the launcher put into one of its own folders, by their exact names. One that is running, and a
  config.ini holding a license, are left in place. }
procedure RemoveOldPrograms(const Folder: String);
var
  Names: TArrayOfString;
  I: Integer;
  Text: AnsiString;
begin
  if not DirExists(Folder) then
    exit;
  Names := ['vhusbdwinw64.exe', 'vhusbdwinarmw64.exe', 'vhusbdwin64.exe', 'vhui64.exe', 'vhuiarm64.exe'];
  for I := 0 to GetArrayLength(Names) - 1 do
    DeleteFile(Folder + '\' + Names[I]);
  if LoadStringFromFile(Folder + '\config.ini', Text) then
    if Pos('License', String(Text)) = 0 then
      DeleteFile(Folder + '\config.ini');
  DeleteFile(Folder + '\allowed.before');
  RemoveDir(Folder);
end;

{ Returns the tasks that could not be deleted. A server that is still running keeps its file and its rule;
  the next upgrade or the removal finds them again. }
function RemoveOldLeftovers: String;
var
  Profiles: TArrayOfString;
  I: Integer;
begin
  { Tasks first: ending one also frees the program and its firewall rule. }
  Result := RemoveTasks;
  for I := 1 to 20 do
    if ProtectedServerBusy then
      Sleep(250);
  RemoveSignInEntry('RemoteLauncher-VirtualHere');
  RemoveFirewallRules;
  if not ProtectedServerBusy then
    RemoveOldPrograms(ProtectedFolder);
  Profiles := ProfileFolders;
  for I := 0 to GetArrayLength(Profiles) - 1 do
    RemoveOldPrograms(Profiles[I] + '\AppData\Local\RemoteLauncher\bin');
end;

{ ---- end of what earlier versions made ---- }

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RemoveOldLeftovers;
end;

{ Every user's launcher folder that still holds something. }
function KeptFolders: String;
var
  Profiles: TArrayOfString;
  I: Integer;
  Bin: String;
begin
  Result := '';
  Profiles := ProfileFolders;
  for I := 0 to GetArrayLength(Profiles) - 1 do
  begin
    Bin := Profiles[I] + '\AppData\Local\RemoteLauncher\bin';
    if DirExists(Bin) then
      Result := Result + #13#10 + Bin;
  end;
end;

{ RemoveDir only removes a folder that has nothing in it. }
procedure RemoveEmptyFolders;
var
  Profiles: TArrayOfString;
  I: Integer;
  Own, Folder: String;
begin
  Profiles := ProfileFolders;
  for I := 0 to GetArrayLength(Profiles) - 1 do
  begin
    Own := Profiles[I] + '\AppData\Local\RemoteLauncher';
    { Installers the launcher downloaded and did not get to delete. }
    Folder := Own + '\setup';
    DeleteFile(Folder + '\usbipd-win_5.3.0_x64.msi');
    DeleteFile(Folder + '\USBip-0.9.8.1-x64.exe');
    RemoveDir(Folder);
    RemoveDir(Own + '\bin');
    RemoveDir(Own);
  end;
end;

{ What may be left, in words. }
const
  WhatIsLeft = '(USB 장치 공유·방화벽·예약 작업, Tailscale unattended, 절전, Sunshine 설정)';

{ True when the person who is uninstalling has changes the launcher can take back. Only those can be
  offered: the launcher started from here reads this person's profile. }
function HasOwnChanges: Boolean;
var
  Text: AnsiString;
begin
  Result := LoadStringFromFile(ExpandConstant('{userappdata}\RemoteLauncher\changes.json'), Text);
  if Result then
    Result := Pos('"', String(Text)) > 0;
end;

{ Opens the launcher on "Undo all" and waits until it is closed. It runs with the uninstaller's rights:
  an uninstaller cannot start a program as the person before the administrator prompt. }
procedure UndoFirst;
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{app}\{#AppExe}'), '--undo', '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
    SuppressibleMsgBox('{#AppName}를 열지 못했습니다. 되돌리려면 제거를 취소하고 런처에서 직접 하세요.', mbError, MB_OK, IDOK);
end;

function InitializeUninstall(): Boolean;
var
  Answer: Integer;
begin
  Result := CloseLauncher;
  if not Result then
    exit;
  if not HasRecordedChanges then
    exit;
  if HasOwnChanges then
  begin
    { With nobody to choose, the removal goes on as before. "Cancel" has the focus. }
    Answer := SuppressibleMsgBox(
      '런처가 바꾼 것이 아직 남아 있습니다.' + #13#10 +
      WhatIsLeft + #13#10 + #13#10 +
      '"예": 런처를 열어 먼저 되돌립니다. 되돌린 뒤 런처 창을 닫으면 제거가 이어집니다.' + #13#10 +
      '"아니요": USB 장치 공유·방화벽·예약 작업만 되돌리고, 나머지는 그대로 두고 제거합니다.' + #13#10 +
      '"취소": 제거하지 않습니다.',
      mbConfirmation, MB_YESNOCANCEL or MB_DEFBUTTON3, IDNO);
    Result := Answer <> IDCANCEL;
    if Answer <> IDYES then
      exit;
    UndoFirst;
    Result := CloseLauncher;
    if not Result then
      exit;
    { Something may be left, or the window was closed without undoing. }
    if not HasRecordedChanges then
      exit;
  end;
  Result := SuppressibleMsgBox(
    '런처가 바꾼 것이 아직 남아 있습니다. "Setup(설치·설정) > Undo all launcher changes(모두 되돌리기)"를 먼저 하시기를 권합니다.' + #13#10 +
    WhatIsLeft + #13#10 + #13#10 +
    '그대로 두고 제거를 계속할까요?',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDYES) = IDYES;
end;

{ The usbip setup (sharing, service start, firewall, tasks) is put back by the launcher itself, while its
  program is still there: only its own record says what was there before. }
procedure UndoUsbip;
var
  Code: Integer;
begin
  { components.json alone: a program the launcher installed is closed to the network, also when it was never set up. }
  if not FileExists(ExpandConstant('{commonpf64}\RemoteLauncher\Usbip\setup.json'))
    and not FileExists(ExpandConstant('{commonpf64}\RemoteLauncher\Usbip\components.json')) then
    exit;
  if not Exec(ExpandConstant('{app}\{#AppExe}'), '--usbip-remove', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Code := -1;
  if Code = 78 then
    SuppressibleMsgBox(
      'usbipd-win은 지우지 않고 남겨 둡니다. 런처가 설치한 것이라 네트워크에는 닫아 두었습니다.' + #13#10 + #13#10 +
      'usbipd의 방화벽 규칙은 꺼져 있고, 서비스는 수동으로만 켜집니다. 필요 없으면 "설치된 앱"에서 제거하세요.',
      mbInformation, MB_OK, IDOK)
  else if Code <> 70 then
    SuppressibleMsgBox(
      'usbipd의 공유, 방화벽, 예약 작업을 되돌리지 못했습니다.' + #13#10 + #13#10 +
      '남은 것은 작업 스케줄러의 "RemoteLauncher Usbip"와 Windows 방화벽의 "Ateliport - usbipd (TCP 3240)", "Ateliport - usbipd setup, closed (TCP 3240)"입니다. 직접 지우세요.' + #13#10 +
      '방화벽의 "usbipd" 규칙이 켜져 있으면 끄세요.',
      mbError, MB_OK, IDOK);
end;

{ usbipd-win and usbip-win2 stay, like Sunshine: from here on they are the user's own. }
procedure ForgetComponents;
var
  Folder: String;
begin
  Folder := ExpandConstant('{commonpf64}\RemoteLauncher\Usbip');
  DeleteFile(Folder + '\components.json');
  RemoveDir(Folder);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  State, Left, Tasks: String;
begin
  if CurUninstallStep = usUninstall then
    UndoUsbip;
  if CurUninstallStep <> usPostUninstall then
    exit;
  Tasks := RemoveOldLeftovers;
  RemoveSignInEntry('RemoteLauncher');
  ForgetComponents;
  RemoveDir(ExpandConstant('{app}'));
  RemoveEmptyFolders;
  if Tasks <> '' then
    SuppressibleMsgBox(
      '관리자 권한으로 실행되는 다음 예약 작업을 지우지 못했습니다.' + #13#10 + Tasks + #13#10 + #13#10 +
      '작업 스케줄러를 관리자 권한으로 열어 "작업 스케줄러 라이브러리"에서 직접 지우세요.',
      mbError, MB_OK, IDOK);
  { Nothing the person may have put there is deleted; a config.ini may hold a license. }
  Left := KeptFolders;
  if DirExists(ProtectedFolder) then
    Left := Left + #13#10 + ProtectedFolder;
  if Left <> '' then
    SuppressibleMsgBox(
      '다음 폴더에 예전 버전에서 쓰던 파일이 남아 있습니다.' + #13#10 + Left + #13#10 + #13#10 +
      '런처는 더 이상 쓰지 않습니다. 필요 없으면 직접 지우세요. config.ini에는 그 프로그램의 라이선스가 들어 있을 수 있습니다.',
      mbInformation, MB_OK, IDOK);
  { "Yes" keeps, which is also the default. }
  State := ExpandConstant('{userappdata}\RemoteLauncher');
  if DirExists(State) then
    if SuppressibleMsgBox(
      '런처의 설정·기록은 남겨 두고 제거를 마칠까요?' + #13#10 + State + #13#10 + #13#10 +
      '"아니요"를 누르면 상대 PC 선택, 저장한 인증서 지문, 되돌리기 정보를 지웁니다.',
      mbConfirmation, MB_YESNO, IDYES) = IDNO then
      DelTree(State, True, True, True);
end;
