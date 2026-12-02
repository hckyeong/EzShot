param([ValidateSet('Debug','Release')][string]$Configuration='Release')
$ErrorActionPreference='Stop'
$repoRoot=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$env:RUSTUP_HOME=Join-Path $repoRoot 'artifacts\toolchain\rust\rustup'
$env:CARGO_HOME=Join-Path $repoRoot 'artifacts\toolchain\rust\cargo'
$env:CARGO_TARGET_DIR=Join-Path $repoRoot 'artifacts\native-rust\target'
$cargo=Join-Path $env:CARGO_HOME 'bin\cargo.exe'
if (!(Test-Path -LiteralPath $cargo)) { throw '저장소 Rust 도구 체인이 없습니다. SOURCE-BUILD.md의 Rust 준비 절차를 확인하세요.' }
Push-Location (Join-Path $repoRoot 'src\EzShot.Native')
try {
    $arguments=@('build','--locked','--target','x86_64-pc-windows-msvc')
    $profile='debug'
    if ($Configuration -eq 'Release') { $arguments+='--release'; $profile='release' }
    & $cargo @arguments
    if ($LASTEXITCODE) { throw 'Rust 백엔드 빌드에 실패했습니다.' }
    $output=Join-Path $repoRoot "artifacts\native-rust\$Configuration"
    New-Item -ItemType Directory -Force -Path $output | Out-Null
    Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR "x86_64-pc-windows-msvc\$profile\ezshot_native.dll") -Destination $output -Force
} finally { Pop-Location }