param(
    [string] $Python = 'python',
    [string] $OutputDirectory = 'artifacts\migration\ffv1',
    [switch] $Benchmark
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$output = [IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
if (-not $output.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '검사 산출물은 저장소 내부 폴더에만 생성할 수 있습니다.'
}
$samples = Join-Path $output 'samples'
New-Item -ItemType Directory -Path $samples -Force | Out-Null
$ffmpeg = Join-Path $repo 'third_party\ffmpeg\bin\ffmpeg.exe'
$env:RUSTUP_HOME = Join-Path $repo 'artifacts\toolchain\rust\rustup'
$env:CARGO_HOME = Join-Path $repo 'artifacts\toolchain\rust\cargo'
$env:CARGO_TARGET_DIR = Join-Path $repo 'artifacts\native-rust\target'
$env:EZSHOT_MEDIA_SAMPLES = $samples
$env:EZSHOT_REFERENCE_FFMPEG = $ffmpeg
$env:EZSHOT_MEDIA_OUTPUT = $output
$env:PYTHONIOENCODING = 'utf-8'

# 실패한 개별 비교를 숨기지 않고 같은 Rust 검사 실행 조건을 적용합니다.
function Invoke-Ffv1Test([string] $Name, [switch] $Ignored) {
    $testArguments = @('test', '--release', '--locked', $Name)
    if ($Ignored) { $testArguments += @('--', '--ignored', '--nocapture') }
    & (Join-Path $env:CARGO_HOME 'bin\cargo.exe') @testArguments
    if ($LASTEXITCODE) { throw "FFV1 검사 실패: $Name" }
}

Push-Location $repo
try {
    & $Python scripts/Make-RustFfv1Samples.py --ffmpeg $ffmpeg --output $samples
    if ($LASTEXITCODE) { throw 'FFV1 비교 표본 생성에 실패했습니다.' }
    & $ffmpeg -hide_banner -loglevel error -nostdin -y -f lavfi -i testsrc=size=64x32:rate=30:duration=1 -c:v ffv1 -pix_fmt yuv444p (Join-Path $samples 'crop-pattern-ffv1.mkv')
    if ($LASTEXITCODE) { throw '기존 자르기 표본 생성에 실패했습니다.' }
    if ($Benchmark) {
        foreach ($size in @(@(1920, 1080), @(3840, 2160))) {
            $filter = "testsrc2=size=$($size[0])x$($size[1]):rate=24:duration=0.5"
            & $ffmpeg -hide_banner -loglevel error -nostdin -y -f lavfi -i $filter -c:v ffv1 -level 3 -coder 2 -context 1 -slices 16 -slicecrc 1 -g 6 -pix_fmt yuv444p (Join-Path $samples "ffv1-benchmark-$($size[1]).mkv")
            if ($LASTEXITCODE) { throw 'FFV1 성능 표본 생성에 실패했습니다.' }
        }
    }
    Set-Location (Join-Path $repo 'src\EzShot.Native')
    Invoke-Ffv1Test 'codec::ffv1'
    Invoke-Ffv1Test 'ffv1_original_planes_match_reference' -Ignored
    Invoke-Ffv1Test 'ffv1_corruption_cancel_and_recovery' -Ignored
    Invoke-Ffv1Test 'media::planar::tests' -Ignored
    if ($Benchmark) {
        Invoke-Ffv1Test 'ffv1_parallel_matches_serial_and_cancellation' -Ignored
        Invoke-Ffv1Test 'ffv1_decode_benchmark' -Ignored
    }
    & (Join-Path $env:CARGO_HOME 'bin\cargo.exe') clippy --release --locked --all-targets -- -D warnings
    if ($LASTEXITCODE) { throw 'Rust 정적 검사에 실패했습니다.' }
}
finally { Pop-Location }
Write-Output "FFV1 검사 산출물: $output"
