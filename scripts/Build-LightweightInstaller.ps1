param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $InnoCompilerPath = '',
    [string] $WindowsSdkPath = '',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses'
)

$ErrorActionPreference = 'Stop'

$delegatedParameters = $PSBoundParameters
& powershell -NoProfile -File (Join-Path $PSScriptRoot 'Build-SelfContainedInstaller.ps1') @delegatedParameters

if ($LASTEXITCODE -ne 0) {
    throw "self-contained installer build failed with exit code $LASTEXITCODE"
}
