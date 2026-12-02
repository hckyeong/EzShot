param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $InnoCompilerPath = '',
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'

$delegatedParameters = $PSBoundParameters
& powershell -NoProfile -File (Join-Path $PSScriptRoot 'Build-SelfContainedInstaller.ps1') @delegatedParameters

if ($LASTEXITCODE -ne 0) {
    throw "self-contained installer build failed with exit code $LASTEXITCODE"
}
