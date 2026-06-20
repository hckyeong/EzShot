param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses',
    [string] $PublishProfile = 'win-x64-lightweight',
    [string] $InnoCompilerPath = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$dotNetRuntimeInstaller = Join-Path $repoRoot 'installer\prerequisites\windowsdesktop-runtime-8.0-win-x64.exe'
$windowsAppRuntimeInstaller = Join-Path $repoRoot 'installer\prerequisites\WindowsAppRuntimeInstall-x64.exe'
$publishOutputDirectory = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64'

function Assert-FileExists([string] $Path, [string] $Description) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Missing $Description`: $Path"
    }
}

function Assert-MicrosoftSignedInstaller([string] $Path, [string] $Description) {
    Assert-FileExists -Path $Path -Description $Description

    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid') {
        throw "$Description is not signed with a valid Authenticode signature: $Path"
    }

    $subject = $signature.SignerCertificate.Subject
    if ($subject -notmatch 'O=Microsoft Corporation') {
        throw "$Description must be signed by Microsoft Corporation. Actual signer: $subject"
    }
}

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

Assert-MicrosoftSignedInstaller -Path $dotNetRuntimeInstaller -Description '.NET Desktop Runtime installer'
Assert-MicrosoftSignedInstaller -Path $windowsAppRuntimeInstaller -Description 'Windows App Runtime installer'

if (-not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw "Inno Setup compiler was not found: $InnoCompilerPath"
}

& powershell -NoProfile -File 'scripts\Verify-FfmpegLgpl.ps1' `
    -FfmpegPath $FfmpegPath `
    -LicenseDirectory $LicenseDirectory

if ($LASTEXITCODE -ne 0) {
    throw "FFmpeg LGPL verification failed with exit code $LASTEXITCODE"
}

Clear-PublishOutputDirectory -Path $publishOutputDirectory

dotnet publish 'src\EzShot.App\EzShot.App.csproj' `
    -c $Configuration `
    -r $RuntimeIdentifier `
    -p:PublishProfile=$PublishProfile

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

& $InnoCompilerPath 'installer\EzShot.iss'

if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compiler failed with exit code $LASTEXITCODE"
}

$installerPath = Join-Path $repoRoot 'artifacts\installer\EzShotSetup.exe'
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "Installer was not produced: $installerPath"
}

$installerSizeMb = [Math]::Round((Get-Item -LiteralPath $installerPath).Length / 1MB, 1)
Write-Host "Installer created: $installerPath ($installerSizeMb MB)"
