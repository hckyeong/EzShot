param(
    [string] $Target = 'x86_64-pc-windows-msvc',
    [ValidatePattern('^EzShot-[A-Za-z0-9-]+$')]
    [string] $OutputName = 'EzShot-tauri-rust-preview',
    [string] $NativeAssetsRoot = $env:NUGET_PACKAGES,
    [switch] $UseSystemToolchain
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ($Target -ne 'x86_64-pc-windows-msvc') { throw 'Tauri 포터블은 Windows x64만 지원합니다.' }
if ([string]::IsNullOrWhiteSpace($NativeAssetsRoot)) {
    $NativeAssetsRoot = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget\packages'
}
$artifacts = Join-Path $repo 'artifacts'
$development = Join-Path $artifacts 'dev'
$output = Join-Path $development $OutputName
$staging = Join-Path $development ("EzShot-tauri-rust-build-" + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $output) { throw "기존 Rust Tauri 포터블을 덮어쓸 수 없습니다. $output" }
$front = Join-Path $repo 'src\EzShot.Desktop'
$tauri = Join-Path $front 'src-tauri'
$hostProject = Join-Path $repo 'src\EzShot.RustHost'
$toolchain = Join-Path $artifacts 'toolchain'
# CI에서는 준비된 고정 버전 도구를 사용하고 로컬 빌드는 기존 전용 도구를 유지합니다.
if ($UseSystemToolchain) {
    $cargo = (Get-Command cargo.exe -ErrorAction Stop).Source
} else {
    $env:RUSTUP_HOME = Join-Path $toolchain 'rust\rustup'
    $env:CARGO_HOME = Join-Path $toolchain 'tauri-cargo'
    $cargo = Join-Path $toolchain 'rust\cargo\bin\cargo.exe'
}
$env:CARGO_TARGET_DIR = Join-Path $artifacts 'tauri-rust\target'
$npmCache = Join-Path $toolchain 'tauri-npm-cache'

$renderers = @{
    'libSkiaSharp.dll' = 'skiasharp.nativeassets.win32\3.119.4\runtimes\win-x64\native\libSkiaSharp.dll'
    'libHarfBuzzSharp.dll' = 'harfbuzzsharp.nativeassets.win32\8.3.1.5\runtimes\win-x64\native\libHarfBuzzSharp.dll'
}
foreach ($file in $renderers.Values) {
    if (!(Test-Path -LiteralPath (Join-Path $NativeAssetsRoot $file) -PathType Leaf)) {
        throw "기존에 고정된 Windows x64 네이티브 렌더러 파일을 찾을 수 없습니다. $file"
    }
}

# 빌드 실패 시 이전 바이너리가 게시되지 않도록 확인합니다.
function Confirm-Exit([string] $operation) {
    if ($LASTEXITCODE -ne 0) { throw "$operation 실패. 종료 코드 $LASTEXITCODE" }
}

# 별도 출력과 준비 폴더가 개발 산출물 경계를 벗어나지 않는지 확인합니다.
function Confirm-DevelopmentPath([string] $path) {
    $parent = (Resolve-Path -LiteralPath $development).Path
    $full = [IO.Path]::GetFullPath($path)
    if (![string]::Equals([IO.Path]::GetDirectoryName($full), $parent, [StringComparison]::OrdinalIgnoreCase)) {
        throw "포터블 출력 경로가 개발 산출물 폴더 밖에 있습니다. $full"
    }
    foreach ($item in @($parent, $full)) {
        if ((Test-Path -LiteralPath $item) -and ((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "게시 폴더는 파일 시스템 연결을 사용할 수 없습니다. $item"
        }
    }
    return $full
}

# 두 Rust 프로그램의 잠금 파일에서 이용 조건과 실제 고지를 수집합니다.
function Copy-RustNotices([string] $root, [string] $project, [string] $name) {
    Push-Location $project
    try {
        $metadataText = & $cargo metadata --locked --offline --format-version 1 --filter-platform $Target
        Confirm-Exit 'Rust 의존성 고지 확인'
    }
    finally { Pop-Location }
    $metadata = ($metadataText -join [Environment]::NewLine) | ConvertFrom-Json
    $licenses = Join-Path $root "licenses\$name"
    [IO.Directory]::CreateDirectory($licenses) | Out-Null
    $resolved = @($metadata.resolve.nodes | ForEach-Object { $_.id })
    $catalog = foreach ($package in $metadata.packages | Sort-Object name, version) {
        if (!$package.source -or $resolved -notcontains $package.id) { continue }
        $label = "$($package.name)-$($package.version)"
        $directory = [IO.Path]::GetDirectoryName($package.manifest_path)
        $notices = @(Get-ChildItem -LiteralPath $directory -File | Where-Object {
            $_.Name -match '^(LICENSE|COPYING|NOTICE|UNLICENSE)([-_.].*)?$'
        } | Select-Object -ExpandProperty FullName)
        if ($package.license_file) {
            $file = [IO.Path]::GetFullPath((Join-Path $directory $package.license_file))
            $prefix = $directory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            if (!$file.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "라이선스 경로가 패키지 밖입니다. $label" }
            if ($file -notin $notices -and (Test-Path -LiteralPath $file -PathType Leaf)) { $notices += $file }
        }
        if ($notices.Count -gt 0) {
            $destination = Join-Path $licenses $label
            [IO.Directory]::CreateDirectory($destination) | Out-Null
            foreach ($file in $notices) { Copy-Item -LiteralPath $file -Destination $destination }
        }
        [pscustomobject]@{ name = $package.name; version = $package.version; license = $package.license; notices = @($notices | ForEach-Object { [IO.Path]::GetFileName($_) }) }
    }
    ConvertTo-Json -InputObject @($catalog) -Depth 4 | Set-Content -LiteralPath (Join-Path $licenses 'dependencies.json') -Encoding utf8
}

# 브라우저 IPC에 포함된 Tauri JS의 이용 조건을 제공합니다.
function Copy-WebNotices([string] $root) {
    $package = Join-Path $front 'node_modules\@tauri-apps\api'
    $destination = Join-Path $root 'licenses\tauri-web'
    [IO.Directory]::CreateDirectory($destination) | Out-Null
    $notices = @(Get-ChildItem -LiteralPath $package -File | Where-Object { $_.Name -match '^(LICENSE|COPYING|NOTICE)([-_.].*)?$' })
    if ($notices.Count -eq 0) { throw 'Tauri JavaScript API 라이선스를 찾을 수 없습니다.' }
    foreach ($notice in $notices) { Copy-Item -LiteralPath $notice.FullName -Destination $destination }
}

# 포터블에 결합되는 실행 파일·렌더러와 배포 제외 경계를 검증합니다.
function Confirm-Portable([string] $root) {
    foreach ($required in @(
        'EzShot.App.exe', 'host\EzShot.DesktopHost.exe',
        'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'LICENSE.txt', 'THIRD-PARTY.md',
        'licenses\tauri-rust\dependencies.json', 'licenses\host-rust\dependencies.json'
    )) {
        if (!(Test-Path -LiteralPath (Join-Path $root $required) -PathType Leaf)) {
            throw "필수 게시 파일이 없습니다. $required"
        }
    }
    $unexpected = @(Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object {
        $_.Extension -in @('.pdb', '.msi') -or $_.Name -match '\.(runtimeconfig|deps)\.json$' -or
        ($_.Extension -eq '.dll' -and $_.Name -notin $renderers.Keys) -or $_.Name -match '^(ffmpeg|ffprobe)\.exe$'
    })
    if ($unexpected.Count -gt 0 -or (Test-Path -LiteralPath (Join-Path $root 'Config'))) {
        throw "배포 제외 파일이 포함되었습니다. $($unexpected.Name -join ', ')"
    }
}

Push-Location $front
try {
    & npm.cmd ci --ignore-scripts --no-audit --no-fund --prefer-offline --cache $npmCache --registry https://registry.npmjs.org
    Confirm-Exit '프론트엔드 의존성 준비'
    & npm.cmd run build
    Confirm-Exit 'HTML 화면 빌드'
}
finally { Pop-Location }

Push-Location $tauri
try {
    & $cargo build --locked --release --features custom-protocol --target $Target
    Confirm-Exit 'Windows x64 Tauri 빌드'
}
finally { Pop-Location }

Push-Location $hostProject
try {
    & $cargo build --locked --release --target $Target
    Confirm-Exit 'Windows x64 Rust 호스트 빌드'
}
finally { Pop-Location }

[IO.Directory]::CreateDirectory($development) | Out-Null
$staging = Confirm-DevelopmentPath $staging
$output = Confirm-DevelopmentPath $output
[IO.Directory]::CreateDirectory((Join-Path $staging 'host')) | Out-Null
$release = Join-Path $env:CARGO_TARGET_DIR "$Target\release"
Copy-Item -LiteralPath (Join-Path $release 'ezshot_desktop.exe') -Destination (Join-Path $staging 'EzShot.App.exe')
Copy-Item -LiteralPath (Join-Path $release 'ezshot_rust_host.exe') -Destination (Join-Path $staging 'host\EzShot.DesktopHost.exe')
foreach ($file in $renderers.GetEnumerator()) {
    Copy-Item -LiteralPath (Join-Path $NativeAssetsRoot $file.Value) -Destination (Join-Path $staging $file.Key)
}
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE.txt') -Destination $staging
Copy-Item -LiteralPath (Join-Path $repo 'NOTICE.md') -Destination (Join-Path $staging 'THIRD-PARTY.md')
$graphics = Join-Path $staging 'licenses\graphics'
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($graphics)) | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'src\EzShot.ImageEditing.ShareX\Licenses') -Destination $graphics -Recurse
$sharex = Join-Path $staging 'licenses\sharex'
$sharexEditor = Join-Path $staging 'licenses\sharex-image-editor'
[IO.Directory]::CreateDirectory($sharex) | Out-Null
[IO.Directory]::CreateDirectory($sharexEditor) | Out-Null
foreach ($name in @('README.md', 'source-manifest.json', 'original\LICENSE.txt')) {
    Copy-Item -LiteralPath (Join-Path $repo "third_party\sharex\$name") -Destination $sharex
}
foreach ($name in @('LICENSE', 'EZSHOT-UPSTREAM.md', 'EZSHOT-PORT-MAP.json')) {
    Copy-Item -LiteralPath (Join-Path $repo "third_party\sharex-image-editor\$name") -Destination $sharexEditor
}

$nativeNotices = Join-Path $staging 'licenses\rust'
[IO.Directory]::CreateDirectory($nativeNotices) | Out-Null
foreach ($name in @('ffmpeg-alimiter', 'rfc9043')) {
    Copy-Item -LiteralPath (Join-Path $repo "src\EzShot.Native\licenses\$name") -Destination $nativeNotices -Recurse
}

Copy-RustNotices $staging $tauri 'tauri-rust'
Copy-RustNotices $staging $hostProject 'host-rust'
Copy-WebNotices $staging
Confirm-Portable $staging
if (Test-Path -LiteralPath $output) { throw "기존 포터블 폴더를 덮어쓸 수 없습니다. $output" }
[IO.Directory]::Move((Confirm-DevelopmentPath $staging), (Confirm-DevelopmentPath $output))
Write-Host "Rust Tauri 포터블 게시 완료. $output"

