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
AppMutex=Local\EzShot.SingleInstance
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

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
