#define MyAppName "EzShot"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "EzShot"
#define MyAppExeName "EzShot.App.exe"
#define PublishDir "..\artifacts\publish\EzShot-win-x64"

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

[Tasks]
Name: "desktopicon"; Description: "바탕화면 바로가기 만들기"; GroupDescription: "추가 아이콘:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "prerequisites\windowsdesktop-runtime-8.0-win-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "prerequisites\WindowsAppRuntimeInstall-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "bootstrap\Install-EzShotDependencies.ps1"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "bootstrap\Uninstall-EzShotDependencies.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[InstallDelete]
Type: filesandordirs; Name: "{app}\tools\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses\ffmpeg"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\tools\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses\ffmpeg"

[Run]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File ""{tmp}\Install-EzShotDependencies.ps1"""; StatusMsg: "필수 구성 요소를 설치하는 중입니다..."; Flags: waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File ""{app}\Uninstall-EzShotDependencies.ps1"""; StatusMsg: "EzShot 공유 구성 요소를 제거하는 중입니다..."; Check: ShouldRemoveSharedDependencies; Flags: waituntilterminated; RunOnceId: "RemoveEzShotSharedDependencies"

[Code]
var
  RemoveSharedDependenciesOnUninstall: Boolean;

procedure RunTaskKill(Parameters: string);
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure StopEzShotProcessForSetup();
begin
  RunTaskKill('/IM "{#MyAppExeName}" /T');
  Sleep(1500);
  RunTaskKill('/IM "{#MyAppExeName}" /T /F');
  Sleep(500);
end;

function ShouldRemoveSharedDependencies(): Boolean;
begin
  Result := RemoveSharedDependenciesOnUninstall;
end;

procedure RemoveEzShotStartupRegistration();
begin
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'EzShot');
end;

function InitializeUninstall(): Boolean;
var
  Answer: Integer;
begin
  RemoveSharedDependenciesOnUninstall := False;
  Result := True;

  if UninstallSilent then
  begin
    Exit;
  end;

  Answer := MsgBox(
    'EzShot 제거와 함께 .NET Desktop Runtime 8, Windows App Runtime 1.8, FFmpeg도 함께 제거하시겠습니까?' + #13#10 + #13#10 +
    '주의: 이 구성 요소들은 다른 프로그램에서도 사용할 수 있습니다. 함께 제거하면 다른 프로그램이 실행되지 않거나 영상 변환 기능이 동작하지 않을 수 있습니다.' + #13#10 + #13#10 +
    '확실하지 않다면 아니요를 선택하세요.',
    mbConfirmation,
    MB_YESNO or MB_DEFBUTTON2);

  RemoveSharedDependenciesOnUninstall := Answer = IDYES;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    StopEzShotProcessForSetup();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopEzShotProcessForSetup();
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    RemoveEzShotStartupRegistration();
  end;
end;
