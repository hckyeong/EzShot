param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses',
    [string] $PublishProfile = 'win-x64-lightweight',
    [string] $InnoCompilerPath = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $repoRoot

$dotNetRuntimeInstaller = Join-Path $repoRoot 'installer\prerequisites\windowsdesktop-runtime-8.0-win-x64.exe'
$windowsAppRuntimeInstaller = Join-Path $repoRoot 'installer\prerequisites\WindowsAppRuntimeInstall-x64.exe'

if (-not (Test-Path -LiteralPath $dotNetRuntimeInstaller)) {
    throw "Missing prerequisite installer: $dotNetRuntimeInstaller"
}

if (-not (Test-Path -LiteralPath $windowsAppRuntimeInstaller)) {
    throw "Missing prerequisite installer: $windowsAppRuntimeInstaller"
}

if (-not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw "Inno Setup compiler was not found: $InnoCompilerPath"
}

& powershell -NoProfile -File 'scripts\Verify-FfmpegLgpl.ps1' `
    -FfmpegPath $FfmpegPath `
    -LicenseDirectory $LicenseDirectory

if ($LASTEXITCODE -ne 0) {
    throw "FFmpeg LGPL verification failed with exit code $LASTEXITCODE"
}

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
