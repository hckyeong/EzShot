param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $InnoCompilerPath = '',
    [string] $WindowsSdkPath = '',
    [switch] $IncludeShellExtension,
    [string] $ShellCertificateThumbprint = '',
    [string] $ShellVersion = '0.1.0.0'
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$publishOutputDirectory = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64-portable'

function Assert-SupportedSelfContainedInstallerTarget() {
    if ($RuntimeIdentifier -ne 'win-x64') {
        throw "Self-contained installer supports only RuntimeIdentifier win-x64. Requested: $RuntimeIdentifier"
    }

    if ($PublishProfile -ne 'win-x64-portable') {
        throw "Self-contained installer supports only PublishProfile win-x64-portable. Requested: $PublishProfile"
    }
}

function Resolve-InnoCompilerPath([string] $RequestedPath) {
    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (Test-Path -LiteralPath $RequestedPath -PathType Leaf) {
            return $RequestedPath
        }

        throw "Inno Setup compiler was not found: $RequestedPath"
    }

    $candidateRoots = @(
        ${env:ProgramFiles(x86)},
        $env:ProgramFiles,
        (Join-Path $env:LOCALAPPDATA 'Programs')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($root in $candidateRoots) {
        $candidate = Join-Path $root 'Inno Setup 6\ISCC.exe'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    throw "Inno Setup compiler was not found. Install Inno Setup 6 or pass -InnoCompilerPath."
}

Assert-SupportedSelfContainedInstallerTarget
$resolvedInnoCompilerPath = Resolve-InnoCompilerPath -RequestedPath $InnoCompilerPath

$portableBuildArguments = @(
    '-NoProfile',
    '-File', 'scripts\Build-PortableFolder.ps1',
    '-Configuration', $Configuration,
    '-RuntimeIdentifier', $RuntimeIdentifier,
    '-PublishProfile', $PublishProfile
)

if (-not [string]::IsNullOrWhiteSpace($WindowsSdkPath)) {
    $portableBuildArguments += @('-WindowsSdkPath', $WindowsSdkPath)
}

& powershell @portableBuildArguments

if ($LASTEXITCODE -ne 0) {
    throw "portable publish failed with exit code $LASTEXITCODE"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishOutputDirectory 'EzShot.App.exe') -PathType Leaf)) {
    throw "Portable publish output is missing EzShot.App.exe: $publishOutputDirectory"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishOutputDirectory 'ezshot_native.dll') -PathType Leaf)) {
    throw "Portable publish output is missing Rust backend: $publishOutputDirectory"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishOutputDirectory 'licenses\rust') -PathType Container)) {
    throw "Portable publish output is missing Rust license directory: $publishOutputDirectory"
}

# 선택한 경우에만 신뢰 서명 셸 패키지를 별도로 빌드합니다.
$innoArguments = @('installer\EzShot.iss')
if ($IncludeShellExtension) {
    & powershell -NoProfile -File scripts\Build-ShellExtension.ps1 -CertificateThumbprint $ShellCertificateThumbprint -Version $ShellVersion
    if ($LASTEXITCODE) { throw '서명된 탐색기 패키지를 준비하지 못했습니다.' }
    $innoArguments += '/DIncludeShellExtension'
}
& $resolvedInnoCompilerPath @innoArguments

if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compiler failed with exit code $LASTEXITCODE"
}

$installerPath = Join-Path $repoRoot 'artifacts\installer\EzShotSetup.exe'
if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
    throw "Installer was not produced: $installerPath"
}

$installerSizeMb = [Math]::Round((Get-Item -LiteralPath $installerPath).Length / 1MB, 1)

# 설치 파일과 동일한 작업 트리의 대응 소스 및 빌드 해시를 함께 제공합니다.
& powershell -NoProfile -File 'scripts\Build-SourceArchive.ps1'
if ($LASTEXITCODE -ne 0) {
    throw "대응 소스 묶음 생성에 실패했습니다. 종료 코드: $LASTEXITCODE"
}
Write-Host "Self-contained installer created: $installerPath ($installerSizeMb MB)"
