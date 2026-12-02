param(
    [string] $Target = 'x86_64-pc-windows-msvc'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ($Target -ne 'x86_64-pc-windows-msvc') { throw 'Tauri 포터블은 Windows x64만 지원합니다.' }
$artifacts = Join-Path $repo 'artifacts'
$development = Join-Path $artifacts 'dev'
$output = Join-Path $development 'EzShot-tauri-preview'
$staging = Join-Path $development ("EzShot-tauri-build-" + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $output) { throw "기존 Tauri 포터블을 덮어쓸 수 없습니다. $output" }

$front = Join-Path $repo 'src\EzShot.Desktop'
$native = Join-Path $front 'src-tauri'
$hostProject = Join-Path $repo 'src\EzShot.DesktopHost\EzShot.DesktopHost.csproj'
$tools = Join-Path $artifacts 'toolchain'
$env:RUSTUP_HOME = Join-Path $tools 'rust\rustup'
$env:CARGO_HOME = Join-Path $tools 'tauri-cargo'
$env:CARGO_TARGET_DIR = Join-Path $artifacts 'tauri-rust\target'
$env:DOTNET_ROOT = Join-Path $tools 'dotnet10'
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$env:DOTNET_ROLL_FORWARD = 'Major'
$env:PATH = $env:DOTNET_ROOT + [IO.Path]::PathSeparator + $env:PATH
$cargo = Join-Path $tools 'rust\cargo\bin\cargo.exe'
$dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
$npmCache = Join-Path $tools 'tauri-npm-cache'

# 명령 실패 뒤 오래된 결과를 다음 게시 단계로 복사하지 않습니다.
function Confirm-Exit([string] $operation) {
    if ($LASTEXITCODE -ne 0) { throw "$operation 실패. 종료 코드 $LASTEXITCODE" }
}

# WebView2 외부 런타임을 사용하는 포터블에 WinUI·WPF·FFmpeg가 들어오지 않게 검증합니다.
function Confirm-Portable([string] $root) {
    foreach ($required in @(
        'EzShot.App.exe', 'host\EzShot.DesktopHost.exe', 'host\coreclr.dll', 'host\ezshot_native.dll',
        'host\EzShot.NativeBridge.dll', 'host\EzShot.Infrastructure.dll', 'host\EzShot.ImageEditing.ShareX.dll',
        'host\SkiaSharp.dll', 'host\HarfBuzzSharp.dll', 'host\SkiaSharp.HarfBuzz.dll',
        'host\libSkiaSharp.dll', 'host\libHarfBuzzSharp.dll', 'LICENSE.txt', 'TAURI-PORTABLE.md', 'licenses\tauri-rust\dependencies.json'
    )) {
        if (!(Test-Path -LiteralPath (Join-Path $root $required) -PathType Leaf)) { throw "필수 게시 파일이 없습니다. $required" }
    }
    $config = Get-Content -LiteralPath (Join-Path $root 'host\EzShot.DesktopHost.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = @($config.runtimeOptions.includedFrameworks | ForEach-Object { $_.name })
    if ($frameworks -notcontains 'Microsoft.NETCore.App' -or $frameworks -contains 'Microsoft.WindowsDesktop.App') {
        throw 'Tauri 관리 호스트는 .NET Core 실행기만 포함해야 합니다.'
    }
    $errors = @(Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object {
        $_.Extension -eq '.pdb' -or $_.Name -match '^(Microsoft\.UI\.Xaml|Microsoft\.WinUI|Microsoft\.WindowsAppRuntime.*|PresentationFramework|System\.Windows\.Forms|DirectML.*|onnxruntime.*)\.dll$|^(ffmpeg|ffprobe)\.exe$|^(lib)?(avcodec|avformat|avutil|avfilter|avdevice|swscale|swresample|postproc)(-?[0-9]+)?\.dll$'
    })
    if ($errors.Count -gt 0) { throw "배포 제외 파일이 포함되었습니다. $($errors.Name -join ', ')" }
}

# 새 게시 결과가 생성될 수 있는 실제 위치를 다른 작업 폴더와 구분합니다.
function Confirm-DevelopmentPath([string] $path) {
    $parent = (Resolve-Path -LiteralPath $development).Path
    $resolved = [IO.Path]::GetFullPath($path)
    $prefix = $parent.TrimEnd('\') + [IO.Path]::DirectorySeparatorChar
    if (!$resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        ![string]::Equals([IO.Path]::GetDirectoryName($resolved), $parent, [StringComparison]::OrdinalIgnoreCase)) {
        throw "포터블 출력 경로가 개발 산출물 폴더 밖에 있습니다. $resolved"
    }
    if ((Test-Path -LiteralPath $resolved) -and ((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "게시 폴더는 파일 시스템 연결을 사용할 수 없습니다. $resolved"
    }
    return $resolved
}

# 배포하는 Rust 의존성 목록과 각 패키지가 제공하는 이용 조건을 함께 제공합니다.
function Copy-RustNotices([string] $root) {
    Push-Location $native
    try {
        $metadataText = & $cargo metadata --locked --offline --format-version 1 --filter-platform $Target
        Confirm-Exit 'Tauri 의존성 고지 확인'
    }
    finally { Pop-Location }
    $metadata = ($metadataText -join [Environment]::NewLine) | ConvertFrom-Json
    $licenses = Join-Path $root 'licenses\tauri-rust'
    [IO.Directory]::CreateDirectory($licenses) | Out-Null
    $resolved = @($metadata.resolve.nodes | ForEach-Object { $_.id })
    $catalog = foreach ($package in $metadata.packages | Sort-Object name, version) {
        if (!$package.source -or $resolved -notcontains $package.id) { continue }
        $name = "$($package.name)-$($package.version)"
        $directory = [IO.Path]::GetDirectoryName($package.manifest_path)
        $notices = @(Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Name -match '^(LICENSE|COPYING|NOTICE|UNLICENSE)([-_.].*)?$' } | Select-Object -ExpandProperty FullName)
        if ($package.license_file) {
            $file = [IO.Path]::GetFullPath((Join-Path $directory $package.license_file))
            $prefix = $directory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            if (!$file.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Tauri 라이선스 경로가 패키지 밖입니다. $name" }
            if ($file -notin $notices -and (Test-Path -LiteralPath $file -PathType Leaf)) { $notices += $file }
        }
        if ($notices.Count -gt 0) {
            $destination = Join-Path $licenses $name
            [IO.Directory]::CreateDirectory($destination) | Out-Null
            foreach ($file in $notices) { Copy-Item -LiteralPath $file -Destination $destination }
        }
        [pscustomobject]@{ name = $package.name; version = $package.version; license = $package.license; notices = @($notices | ForEach-Object { [IO.Path]::GetFileName($_) }) }
    }
    ConvertTo-Json -InputObject @($catalog) -Depth 4 | Set-Content -LiteralPath (Join-Path $licenses 'dependencies.json') -Encoding utf8
}

# 브라우저 IPC에 포함한 npm 패키지의 라이선스를 놓치지 않습니다.
function Copy-WebNotices([string] $root) {
    $package = Join-Path $front 'node_modules\@tauri-apps\api'
    $destination = Join-Path $root 'licenses\tauri-web'
    [IO.Directory]::CreateDirectory($destination) | Out-Null
    $notices = @(Get-ChildItem -LiteralPath $package -File | Where-Object { $_.Name -match '^(LICENSE|COPYING|NOTICE)([-_.].*)?$' })
    if ($notices.Count -eq 0) { throw 'Tauri JavaScript API 라이선스를 찾을 수 없습니다.' }
    foreach ($notice in $notices) { Copy-Item -LiteralPath $notice.FullName -Destination $destination }
}

Push-Location $front
try {
    & npm.cmd ci --ignore-scripts --no-audit --no-fund --cache $npmCache --registry https://registry.npmjs.org
    Confirm-Exit '프론트엔드 의존성 준비'
    & npm.cmd run build
    Confirm-Exit 'HTML 화면 빌드'
}
finally { Pop-Location }

Push-Location $native
try {
    & $cargo build --locked --release --features custom-protocol --target $Target
    Confirm-Exit 'Windows x64 Tauri 빌드'
}
finally { Pop-Location }

[IO.Directory]::CreateDirectory($development) | Out-Null
$staging = Confirm-DevelopmentPath $staging
$output = Confirm-DevelopmentPath $output
[IO.Directory]::CreateDirectory($staging) | Out-Null
& $dotnet publish $hostProject -c Release -r win-x64 --self-contained true --output (Join-Path $staging 'host')
Confirm-Exit '관리 엔진 게시'
Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR "$Target\release\ezshot_desktop.exe") -Destination (Join-Path $staging 'EzShot.App.exe')
foreach ($notice in @('LICENSE.txt', 'NOTICE.md', 'SOURCE-BUILD.md')) {
    Copy-Item -LiteralPath (Join-Path $repo $notice) -Destination $staging
}
$graphics = Join-Path $staging 'licenses\graphics'
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($graphics)) | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'src\EzShot.ImageEditing.ShareX\Licenses') -Destination $graphics -Recurse
$dotnetNotices = Join-Path $staging 'licenses\dotnet'
[IO.Directory]::CreateDirectory($dotnetNotices) | Out-Null
foreach ($name in @('LICENSE.txt','ThirdPartyNotices.txt')) {
    Copy-Item -LiteralPath (Join-Path $env:DOTNET_ROOT $name) -Destination $dotnetNotices
}
Copy-Item -LiteralPath (Join-Path $repo 'docs\superpowers\plans\2026-12-01-tauri-ui-parity.md') -Destination (Join-Path $staging 'TAURI-PORTABLE.md')
Copy-RustNotices $staging
Copy-WebNotices $staging
Confirm-Portable $staging
if (Test-Path -LiteralPath $output) { throw "기존 포터블 폴더를 덮어쓸 수 없습니다. $output" }
[IO.Directory]::Move((Confirm-DevelopmentPath $staging), (Confirm-DevelopmentPath $output))
Write-Host "Tauri 포터블 게시 완료: $output"
