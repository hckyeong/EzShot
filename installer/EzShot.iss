#define MyAppName "EzShot"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "EzShot"
#define MyAppExeName "EzShot.App.exe"
#define PublishDir "..\artifacts\publish\EzShot-win-x64"
#define FfmpegDir "..\third_party\ffmpeg"
#define PrereqDir "prerequisites"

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
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
SetupIconFile=..\src\EzShot.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕화면 바로가기 만들기"; GroupDescription: "추가 아이콘:"; Flags: unchecked

[Files]
Source: "{#PrereqDir}\windowsdesktop-runtime-8.0-win-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "{#PrereqDir}\WindowsAppRuntimeInstall-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#FfmpegDir}\bin\ffmpeg.exe"; DestDir: "{app}\tools\ffmpeg"; Flags: ignoreversion
Source: "{#FfmpegDir}\licenses\*"; DestDir: "{app}\licenses\ffmpeg"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[UninstallDelete]
Type: files; Name: "{app}\tools\ffmpeg\ffmpeg.exe"

[Run]
Filename: "{tmp}\windowsdesktop-runtime-8.0-win-x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: ".NET Desktop Runtime 8을 설치하는 중입니다..."; Check: NeedsDotNetDesktopRuntime
Filename: "{tmp}\WindowsAppRuntimeInstall-x64.exe"; Parameters: "--quiet"; StatusMsg: "Windows App Runtime을 설치하는 중입니다..."; Check: NeedsWindowsAppRuntime
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent

[Code]
function RegKeyExistsAnyRoot(SubKeyName: string; ValueName: string): Boolean;
begin
  Result :=
    RegValueExists(HKLM64, SubKeyName, ValueName) or
    RegValueExists(HKLM32, SubKeyName, ValueName) or
    RegValueExists(HKCU, SubKeyName, ValueName);
end;

function NeedsDotNetDesktopRuntime(): Boolean;
begin
  Result := not RegKeyExistsAnyRoot('SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', 'Version');
end;

function NeedsWindowsAppRuntime(): Boolean;
begin
  Result := not RegKeyExistsAnyRoot('Software\Microsoft\WindowsAppRuntime', 'InstallLocation');
end;
