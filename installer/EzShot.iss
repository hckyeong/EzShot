#define MyAppName "EzShot"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "EzShot"
#define MyAppExeName "EzShot.App.exe"
#define PublishDir "..\artifacts\publish\EzShot-win-x64-portable"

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
CloseApplicationsFilter={#MyAppExeName}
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

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[InstallDelete]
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
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent

[Code]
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

procedure RemoveEzShotStartupRegistration();
begin
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'EzShot');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveEzShotStartupRegistration();
  end;
end;
