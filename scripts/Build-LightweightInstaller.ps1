param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-lightweight',
    [string] $InnoCompilerPath = '',
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$publishOutputDirectory = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64'
$dotNetDesktopRuntimeInstallerPath = Join-Path $repoRoot 'installer\prerequisites\windowsdesktop-runtime-8.0-win-x64.exe'
$windowsAppRuntimeInstallerPath = Join-Path $repoRoot 'installer\prerequisites\WindowsAppRuntimeInstall-x64.exe'

function Get-RepoChildPath([string] $Path, [string] $Description) {
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $repoRootWithSeparator = $repoRoot.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    if (-not $fullPath.StartsWith($repoRootWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Description must be inside the repository: $fullPath"
    }

    return $fullPath
}

function Clear-PublishOutputDirectory([string] $Path) {
    $safePath = Get-RepoChildPath -Path $Path -Description 'Publish output directory'

    if (Test-Path -LiteralPath $safePath) {
        Remove-Item -LiteralPath $safePath -Recurse -Force
    }
}

function Stop-PublishOutputEzShotProcesses([string] $Path) {
    $safePath = Get-RepoChildPath -Path $Path -Description 'Publish output directory'
    $safePathWithSeparator = $safePath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    Get-Process -Name 'EzShot.App' -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Path -and $_.Path.StartsWith($safePathWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)
        } |
        Stop-Process -Force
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

function Resolve-WindowsSdkPath([string] $RequestedPath) {
    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (Test-Path -LiteralPath $RequestedPath -PathType Container) {
            return $RequestedPath
        }

        throw "Windows SDK path was not found: $RequestedPath"
    }

    $candidateRoots = @(
        ${env:ProgramFiles(x86)},
        $env:ProgramFiles
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($root in $candidateRoots) {
        $candidate = Join-Path $root 'Windows Kits\10'
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            return $candidate
        }
    }

    throw "Windows SDK path was not found. Install Windows 10/11 SDK or pass -WindowsSdkPath."
}

function Assert-MicrosoftSignedInstaller([string] $Path, [string] $Description) {
    $safePath = Get-RepoChildPath -Path $Path -Description $Description
    if (-not (Test-Path -LiteralPath $safePath -PathType Leaf)) {
        throw "$Description was not found: $safePath"
    }

    $signature = Get-AuthenticodeSignature -LiteralPath $safePath
    if ($signature.Status -ne 'Valid') {
        throw "$Description signature is not valid: $safePath"
    }

    if ($signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "$Description signer is not Microsoft Corporation: $safePath"
    }
}

$resolvedInnoCompilerPath = Resolve-InnoCompilerPath -RequestedPath $InnoCompilerPath
$resolvedWindowsSdkPath = Resolve-WindowsSdkPath -RequestedPath $WindowsSdkPath

Assert-MicrosoftSignedInstaller -Path $dotNetDesktopRuntimeInstallerPath -Description '.NET Desktop Runtime 8 installer'
Assert-MicrosoftSignedInstaller -Path $windowsAppRuntimeInstallerPath -Description 'Windows App Runtime 1.8 installer'

Stop-PublishOutputEzShotProcesses -Path $publishOutputDirectory
Clear-PublishOutputDirectory -Path $publishOutputDirectory

dotnet publish 'src\EzShot.App\EzShot.App.csproj' `
    -c $Configuration `
    -r $RuntimeIdentifier `
    -p:PublishProfile=$PublishProfile `
    "-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath" `
    "-p:WindowsSdkPath=$resolvedWindowsSdkPath" `
    -p:TargetPlatformDisplayName=Windows

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

& $resolvedInnoCompilerPath 'installer\EzShot.iss'

if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compiler failed with exit code $LASTEXITCODE"
}

$installerPath = Join-Path $repoRoot 'artifacts\installer\EzShotSetup.exe'
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "Installer was not produced: $installerPath"
}

$installerSizeMb = [Math]::Round((Get-Item -LiteralPath $installerPath).Length / 1MB, 1)
Write-Host "Installer created: $installerPath ($installerSizeMb MB)"
