param([string] $CertificateThumbprint = '', [switch] $Unsigned, [string] $Version = '0.1.0.0')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio C++ x64 빌드 도구가 필요합니다.' }
$sdk = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin') -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'x64\makeappx.exe') } | Sort-Object Name -Descending | Select-Object -First 1
if (-not $sdk) { throw 'Windows SDK MakeAppx와 SignTool이 필요합니다.' }
if (-not $Unsigned -and -not $CertificateThumbprint) { throw '배포용 인증서 지문을 지정하거나 개발 검증용 -Unsigned를 명시하세요.' }
& (Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe') (Join-Path $root 'src\EzShot.ShellExtension\EzShot.ShellExtension.vcxproj') /m /p:Configuration=Release /p:Platform=x64 /v:minimal
if ($LASTEXITCODE) { throw '셸 확장 컴파일에 실패했습니다.' }
$output = Join-Path $root 'artifacts\shell'
$packageInput = Join-Path $output 'identity'
New-Item -ItemType Directory -Force $packageInput | Out-Null
[xml] $manifest = Get-Content -LiteralPath (Join-Path $root 'installer\shell\AppxManifest.xml') -Raw
$manifest.Package.Identity.Version = $Version
$manifest.Save((Join-Path $packageInput 'AppxManifest.xml'))
$package = Join-Path $output 'EzShot.ShellIdentity.msix'
& (Join-Path $sdk.FullName 'x64\makeappx.exe') pack /o /d $packageInput /nv /p $package
if ($LASTEXITCODE) { throw '외부 위치 패키지 생성에 실패했습니다.' }
if (-not $Unsigned) {
    $cert = Get-Item -LiteralPath ('Cert:\CurrentUser\My\' + $CertificateThumbprint)
    if ($cert.Subject -ne $manifest.Package.Identity.Publisher -or -not $cert.HasPrivateKey) { throw '인증서 발급자 이름 또는 개인 키가 패키지와 일치하지 않습니다.' }
    $signTool = Join-Path $sdk.FullName 'x64\signtool.exe'
    & $signTool sign /sha1 $CertificateThumbprint /fd SHA256 $package
    if ($LASTEXITCODE) { throw '패키지 서명에 실패했습니다.' }
    & $signTool verify /pa $package
    if ($LASTEXITCODE) { throw '패키지 서명 신뢰 검증에 실패했습니다.' }
}
Write-Host "셸 확장 및 패키지 생성 완료: $output (미서명 개발 검증: $Unsigned)"
