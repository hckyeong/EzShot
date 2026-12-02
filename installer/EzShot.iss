#define MyAppName "EzShot"
#ifndef MyAppVersion
#define MyAppVersion "0.1.0"
#endif
#define MyAppPublisher "EzShot"
#define MyAppExeName "EzShot.App.exe"
#define ShellManagerHash GetSHA256OfFile(SourcePath + "shell\Manage-ShellIdentity.ps1")
#ifndef PublishDir
#define PublishDir "..\artifacts\publish\EzShot-win-x64-portable"
#endif

[Setup]
AppId={{A2B57A8E-6C1D-421A-B7E6-E8D1D20C2E91}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=EzShotSetup
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
PrivilegesRequired=admin
SetupIconFile=..\src\EzShot.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern
CloseApplications=force
CloseApplicationsFilter={#MyAppExeName},EzShot.DesktopHost.exe
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Messages]
ApplicationsFound=EzShot이 실행 중입니다. 종료하시겠습니까?%n%n종료하면 저장하지 않은 캡처 기록과 진행 중인 작업이 사라질 수 있습니다. 아래에서 선택한 뒤 [다음]을 누르세요.
ApplicationsFound2=EzShot이 실행 중입니다. 종료하시겠습니까?%n%n종료하면 저장하지 않은 캡처 기록과 진행 중인 작업이 사라질 수 있습니다. 아래에서 선택한 뒤 [다음]을 누르세요.
CloseApplications=예, EzShot을 종료하고 설치합니다(&Y)
DontCloseApplications=아니요, 종료하지 않습니다(&N)

[CustomMessages]
CloseEzShotRequired=EzShot을 종료하지 않으면 설치를 진행할 수 없습니다. 종료에 동의하거나 [취소]를 눌러 설치를 닫으세요.

[Tasks]
Name: "desktopicon"; Description: "바탕화면 바로가기 만들기"; GroupDescription: "추가 아이콘:"; Flags: unchecked

#ifdef IncludeShellExtension
Name: "exploreredit"; Description: "탐색기 편집 메뉴 추가"; MinVersion: 10.0.22621
#endif

[Files]
; 사용자 설정과 진단 심볼은 지정한 배포 폴더에 남아 있어도 설치파일에 포함하지 않습니다.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "\Config\*,*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

#ifdef IncludeShellExtension
Source: "shell\Check-ShellLocation.ps1"; Flags: dontcopy
Source: "..\artifacts\shell\EzShot.ShellExtension.dll"; DestDir: "{app}"; Flags: ignoreversion; Tasks: exploreredit
Source: "..\artifacts\shell\EzShot.ShellIdentity.msix"; DestDir: "{app}\shell"; Flags: ignoreversion; Tasks: exploreredit
#endif
Source: "shell\Manage-ShellIdentity.ps1"; DestDir: "{app}\shell"; Flags: ignoreversion

[Dirs]
Name: "{app}\Config"; Flags: uninsneveruninstall

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[InstallDelete]
#include "RemovedRuntimeFiles.iss"
Type: filesandordirs; Name: "{app}\tools\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses\ffmpeg"
Type: files; Name: "{app}\Install-EzShotDependencies.ps1"
Type: files; Name: "{app}\Uninstall-EzShotDependencies.ps1"
Type: filesandordirs; Name: "{app}\bootstrap"
Type: filesandordirs; Name: "{app}\prerequisites"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\tools\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses\ffmpeg"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait runasoriginaluser skipifsilent

[Code]
// 현재 Windows 세션의 앱만 추가 종료 대상으로 찾습니다.
function GetCurrentProcessId(): Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
// 다른 로그인 세션의 포터블 앱은 추가 종료 대상에서 제외합니다.
function ProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';

// 설치 위치가 다른 실행본도 실제 파일 경로로 등록하고 종료 동의·처리는 Restart Manager에 맡깁니다.
procedure RegisterExtraCloseApplicationsResources;
var Locator, Services, Processes, Process: Variant;
    Index: Integer; SessionId: Cardinal; AppPath, HostPath: String;
begin
  if not ProcessIdToSessionId(GetCurrentProcessId(), SessionId) then
    RaiseException('실행 중인 EzShot의 Windows 세션을 확인하지 못했습니다.');
  Locator := CreateOleObject('WbemScripting.SWbemLocator');
  Services := Locator.ConnectServer('', 'root\CIMV2');
  Processes := Services.ExecQuery('SELECT ExecutablePath, SessionId FROM Win32_Process WHERE Name=''EzShot.App.exe''');
  for Index := 0 to Processes.Count - 1 do
  begin
    Process := Processes.ItemIndex(Index);
    if Process.Properties_.Item('SessionId').Value = SessionId then
    begin
      if VarIsNull(Process.Properties_.Item('ExecutablePath').Value) then
        RaiseException('실행 중인 EzShot의 경로를 확인하지 못했습니다. 앱을 종료한 뒤 다시 설치해 주세요.');
      AppPath := Process.Properties_.Item('ExecutablePath').Value;
      if (CompareText(ExtractFileName(AppPath), '{#MyAppExeName}') = 0) and FileExists(AppPath) then
      begin
        if not RegisterExtraCloseApplicationsResource(True, AppPath) then
          RaiseException('실행 중인 EzShot을 설치 종료 대상에 등록하지 못했습니다.');
        HostPath := AddBackslash(ExtractFileDir(AppPath)) + 'host\EzShot.DesktopHost.exe';
        if FileExists(HostPath) and not RegisterExtraCloseApplicationsResource(True, HostPath) then
          RaiseException('실행 중인 EzShot 백엔드를 설치 종료 대상에 등록하지 못했습니다.');
      end;
    end;
  end;
end;

// 보호된 폴더 안에 고유 임시 파일을 원자적으로 예약합니다.
function GetTempFileNameW(PathName, PrefixString: String; Unique: Cardinal; FileName: String): Cardinal;
  external 'GetTempFileNameW@kernel32.dll stdcall';
// 보호된 복사본의 고정 해시를 검사한 뒤 설치·제거·원사용자 등록을 실행합니다.
procedure ManageShellIdentity(Action: String);
var ExitCode: Integer; ReservedPath, VerifiedPath, Arguments: String; Succeeded: Boolean; Contents: AnsiString;
begin
  ReservedPath := StringOfChar(#0, 32768);
  if GetTempFileNameW(ExpandConstant('{autopf}'), 'EZS', 0, ReservedPath) = 0 then
    RaiseException('보호된 셸 관리 임시 파일을 예약하지 못했습니다.');
  SetLength(ReservedPath, Pos(#0, ReservedPath) - 1);
  VerifiedPath := ChangeFileExt(ReservedPath, '.ps1');
  try
    if not RenameFile(ReservedPath, VerifiedPath) then
      RaiseException('보호된 셸 관리 임시 파일을 준비하지 못했습니다.');
    if not Exec(ExpandConstant('{sys}\icacls.exe'), '"' + VerifiedPath + '" /setowner *S-1-5-32-544 /L',
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
      RaiseException('셸 관리 임시 파일 소유자를 보호하지 못했습니다.');
    if not Exec(ExpandConstant('{sys}\icacls.exe'), '"' + VerifiedPath + '" /inheritance:r /grant:r *S-1-5-32-544:F *S-1-5-18:F *S-1-5-32-545:R /L',
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
      RaiseException('셸 관리 임시 파일 쓰기 권한을 제한하지 못했습니다.');
    if not LoadStringFromFile(ExpandConstant('{app}\shell\Manage-ShellIdentity.ps1'), Contents) then
      RaiseException('셸 관리 파일을 읽지 못했습니다.');
    if not SaveStringToFile(VerifiedPath, Contents, False) then
      RaiseException('셸 관리 파일을 보호된 위치로 복사하지 못했습니다.');
    if CompareText(GetSHA256OfFile(VerifiedPath), '{#ShellManagerHash}') <> 0 then
      RaiseException('셸 관리 파일이 변경되어 실행을 거부했습니다. 설치 파일로 복구해 주세요.');
    Arguments := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + VerifiedPath +
      '" -InstallDirectory "' + ExpandConstant('{app}') + '" -Action ' + Action;
    if Action = 'RegisterUser' then
      Succeeded := ExecAsOriginalUser(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        Arguments, '', SW_HIDE, ewWaitUntilTerminated, ExitCode)
    else
      Succeeded := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        Arguments, '', SW_HIDE, ewWaitUntilTerminated, ExitCode);
    if not Succeeded or (ExitCode <> 0) then
      RaiseException('탐색기 편집 메뉴 등록 변경에 실패했습니다. 신뢰 서명과 Windows 패키지 배포 정책을 확인해 주세요.');
  finally
    DeleteFile(VerifiedPath);
    DeleteFile(ReservedPath);
  end;
end;

// 설정 루트가 외부 경로로 연결된 경우 권한 변경과 설치를 거부한다.
function GetFileAttributesW(lpFileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

// 설치 전에 셸 실행 경로의 권한과 사용자 데이터 폴더의 연결 여부를 검사합니다.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Attributes: LongWord; ExitCode: Integer;
begin
  Result := '';
#ifdef IncludeShellExtension
  if WizardIsTaskSelected('exploreredit') then
  begin
    ExtractTemporaryFile('Check-ShellLocation.ps1');
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\Check-ShellLocation.ps1') + '" -InstallDirectory "' + ExpandConstant('{app}') + '"',
      '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    begin
      Result := '탐색기 편집 메뉴는 일반 사용자가 수정할 수 없는 Program Files 하위 일반 폴더에 설치해야 합니다.';
      Exit;
    end;
  end;
#endif
  Attributes := GetFileAttributesW(ExpandConstant('{app}\Config'));
  if (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0) then
    Result := 'Config 폴더가 연결 경로입니다. 일반 폴더로 변경한 후 다시 설치해 주세요.';
end;

// 셸 등록을 갱신하고 설정 루트에 사용자별 하위 폴더 생성만 허용합니다.
procedure CurStepChanged(CurStep: TSetupStep);
var Code: Integer; ConfigPath: String;
begin
  if CurStep <> ssPostInstall then Exit;
#ifdef IncludeShellExtension
  if WizardIsTaskSelected('exploreredit') then
  begin
    ManageShellIdentity('InstallMachine');
    ManageShellIdentity('RegisterUser');
  end
  else ManageShellIdentity('RemoveMachine');
#else
  ManageShellIdentity('RemoveMachine');
#endif
  ConfigPath := ExpandConstant('{app}\Config');
  if (GetFileAttributesW(ConfigPath) and $400) <> 0 then
    RaiseException('설정 경로에 연결 폴더를 사용할 수 없습니다.');
  if not Exec(ExpandConstant('{sys}\icacls.exe'), '"' + ConfigPath + '" /reset /L', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    RaiseException('설정 폴더 권한을 초기화하지 못했습니다.');
  if not Exec(ExpandConstant('{sys}\icacls.exe'), '"' + ConfigPath + '" /setowner *S-1-5-32-544 /L', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    RaiseException('설정 폴더 소유자를 지정하지 못했습니다.');
  if not Exec(ExpandConstant('{sys}\icacls.exe'), '"' + ConfigPath + '" /inheritance:r /grant:r *S-1-5-32-544:(OI)(CI)F *S-1-5-18:(OI)(CI)F *S-1-5-32-545:(RX,AD) *S-1-3-0:(OI)(CI)(IO)M /L', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    RaiseException('설정 폴더의 제한된 쓰기 권한을 준비하지 못했습니다.');
end;

// 종료에 동의하지 않은 상태에서는 설치 파일 교체 단계로 넘어가지 않습니다.
function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if CurPageID = wpPreparing then
  begin
    if WizardForm.PreparingNoRadio.Visible and
       (WizardForm.PreparingNoRadio.Caption = SetupMessage(msgDontCloseApplications)) and
       WizardForm.PreparingNoRadio.Checked then
    begin
      MsgBox(CustomMessage('CloseEzShotRequired'), mbInformation, MB_OK);
      Result := False;
    end;
  end;
end;

// 설치 시작을 막던 공통 뮤텍스 검사 대신 제거 시의 기존 실행 보호만 유지합니다.
function InitializeUninstall(): Boolean;
begin
  Result := False;
  while CheckForMutexes('Local\EzShot.SingleInstance') do
  begin
    if SuppressibleMsgBox(
      FmtMessage(SetupMessage(msgUninstallAppRunningError), ['{#MyAppName}']),
      mbError, MB_OKCANCEL, IDCANCEL) <> IDOK then
      Exit;
  end;
  Result := True;
end;

// 제거 계정의 EzShot 자동 시작 항목만 정리합니다.
procedure RemoveEzShotStartupRegistration();
begin
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'EzShot');
end;

// 파일 제거 전에 모든 사용자용 EzShot 패키지를 해제합니다.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then ManageShellIdentity('RemoveMachine');
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveEzShotStartupRegistration();
  end;
end;
