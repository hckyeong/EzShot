param(
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string] $Version = '0.2.0',
    [ValidatePattern('^EzShot-[A-Za-z0-9-]+$')]
    [string] $OutputName = 'EzShot-tauri-rust-secure-update',
    [string] $NativeAssetsRoot = $env:NUGET_PACKAGES,
    [string] $CompilerPath,
    [switch] $UseSystemToolchain
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (!$CompilerPath) {
    $CompilerPath = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (!$CompilerPath) { throw 'Inno Setup 6 컴파일러가 필요합니다.' }
# 앱과 설치파일은 같은 버전을 사용하며 호출자의 환경 설정은 복원합니다.
$previousVersion = $env:EZSHOT_BUILD_VERSION
$previousConfig = $env:TAURI_CONFIG
try {
    $env:EZSHOT_BUILD_VERSION = $Version
    $config = if ($previousConfig) { $previousConfig | ConvertFrom-Json } else { [pscustomobject]@{} }
    $config | Add-Member -NotePropertyName version -NotePropertyValue $Version -Force
    $env:TAURI_CONFIG = $config | ConvertTo-Json -Depth 32 -Compress
    & (Join-Path $PSScriptRoot 'Build-TauriRustPortable.ps1') -OutputName $OutputName -NativeAssetsRoot $NativeAssetsRoot -UseSystemToolchain:$UseSystemToolchain
    $publish = Join-Path $repo "artifacts\dev\$OutputName"
    & $CompilerPath "/DMyAppVersion=$Version" "/DPublishDir=$publish" (Join-Path $repo 'installer\EzShot.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Rust 설치파일 생성에 실패했습니다.' }
    & (Join-Path $PSScriptRoot 'Build-SourceArchive.ps1') -Tauri -Version $Version -PublishDirectory "artifacts\dev\$OutputName"
} finally { $env:EZSHOT_BUILD_VERSION = $previousVersion; $env:TAURI_CONFIG = $previousConfig }
Write-Host "Rust 설치파일과 대응 소스 생성 완료: $Version"
