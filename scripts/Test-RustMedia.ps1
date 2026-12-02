[CmdletBinding()]
param(
    [string]$OutputDirectory = 'artifacts\migration\media-validation',
    [switch]$IncludeHighResolution,
    [switch]$BenchmarkSampling,
    [switch]$BenchmarkRendering
)
$ErrorActionPreference = 'Stop'
if ($BenchmarkRendering -and !$IncludeHighResolution) { throw '영상 변환 성능 측정에는 -IncludeHighResolution 옵션이 필요합니다.' }
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
if (!$output.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw '검사 출력은 프로젝트 내부 폴더로 지정하세요.'
}
$ffmpeg = Join-Path $repo 'third_party\ffmpeg\bin\ffmpeg.exe'
$dotnet = Join-Path $repo 'artifacts\toolchain\dotnet10\dotnet.exe'
if (!(Test-Path -LiteralPath $ffmpeg) -or !(Test-Path -LiteralPath $dotnet)) { throw '기준 FFmpeg와 .NET 검사 도구가 필요합니다.' }
$samples = Join-Path $output 'samples'
New-Item -ItemType Directory -Force $samples | Out-Null

# 비교용 원본만 생성하며 제품 디코더는 이 실행 파일을 호출하지 않습니다.
function Invoke-Reference([string[]]$Arguments) {
    & $ffmpeg -hide_banner -loglevel error -nostdin -y @Arguments
    if ($LASTEXITCODE -ne 0) { throw '미디어 비교 표본 생성에 실패했습니다.' }
}

Invoke-Reference @('-f','lavfi','-i','testsrc2=size=854x480:rate=24:duration=5','-f','lavfi','-i','sine=frequency=880:sample_rate=44100:duration=5','-c:v','mpeg4','-q:v','3','-c:a','aac','-shortest',(Join-Path $samples 'embedded.mp4'))
Invoke-Reference @('-f','lavfi','-i','testsrc2=size=320x240:rate=60:duration=5','-c:v','mpeg4','-q:v','3','-an',(Join-Path $samples 'silent.mp4'))
Invoke-Reference @('-f','lavfi','-i','testsrc2=size=640x360:rate=30:duration=5','-c:v','h264_mf','-b:v','4M','-an',(Join-Path $samples 'capture-h264.mkv'))
Invoke-Reference @('-display_rotation','90','-i',(Join-Path $samples 'embedded.mp4'),'-c','copy',(Join-Path $samples 'rotated.mp4'))
Invoke-Reference @('-i',(Join-Path $samples 'silent.mp4'),'-vf','setsar=4/3','-c:v','h264_mf','-b:v','2M','-an',(Join-Path $samples 'anamorphic.mp4'))
Invoke-Reference @('-i',(Join-Path $samples 'capture-h264.mkv'),'-vf','scale=out_color_matrix=bt709','-colorspace','bt709','-color_primaries','bt709','-color_trc','bt709','-c:v','h264_mf','-b:v','4M','-an',(Join-Path $samples 'color-709.mp4'))
Invoke-Reference @('-i',(Join-Path $samples 'capture-h264.mkv'),'-vf','scale=out_range=full','-color_range','pc','-c:v','h264_mf','-b:v','4M','-an',(Join-Path $samples 'color-full.mp4'))
# 시스템 인코더가 색 태그를 생략해도 비트스트림과 컨테이너에 같은 색 정보를 확정합니다.
Invoke-Reference @('-i',(Join-Path $samples 'color-709.mp4'),'-c','copy','-bsf:v','h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1:video_full_range_flag=0','-colorspace','bt709','-color_primaries','bt709','-color_trc','bt709','-color_range','tv',(Join-Path $samples 'color-tagged-709.mp4'))
Invoke-Reference @('-i',(Join-Path $samples 'color-full.mp4'),'-c','copy','-bsf:v','h264_metadata=matrix_coefficients=6:video_full_range_flag=1','-colorspace','smpte170m','-color_range','pc',(Join-Path $samples 'color-tagged-full.mp4'))
Invoke-Reference @('-f','lavfi','-i','testsrc2=size=640x360:rate=30000/1001:duration=5','-c:v','h264_mf','-profile:v','100','-bf','2','-g','30','-b:v','4M','-an',(Join-Path $samples 'bframes-mf.mp4'))
Invoke-Reference @('-i',(Join-Path $samples 'bframes-mf.mp4'),'-map','0:v:0','-c','copy',(Join-Path $samples 'bframes-mf.mkv'))
Invoke-Reference @('-f','lavfi','-i','testsrc2=size=128x72:rate=13:duration=2.75','-c:v','h264_mf','-profile:v','100','-bf','2','-g','13','-b:v','800k','-an',(Join-Path $samples 'sampling-fixed.mp4'))
Invoke-Reference @('-f','lavfi','-i','testsrc2=size=128x72:rate=30:duration=3.5','-vf','select=eq(n\,0)+eq(n\,1)+eq(n\,2)+eq(n\,11)+eq(n\,30)+eq(n\,31)+eq(n\,61)+eq(n\,104)','-fps_mode','vfr','-c:v','h264_mf','-profile:v','100','-bf','2','-g','13','-b:v','800k','-an',(Join-Path $samples 'sampling-vfr.mp4'))
Invoke-Reference @('-display_rotation','90','-i',(Join-Path $samples 'sampling-fixed.mp4'),'-c','copy',(Join-Path $samples 'rotated-avc90.mp4'))
Invoke-Reference @('-display_rotation','270','-i',(Join-Path $samples 'sampling-fixed.mp4'),'-c','copy',(Join-Path $samples 'rotated-avc270.mp4'))
Invoke-Reference @('-i',(Join-Path $samples 'sampling-fixed.mp4'),'-c:v','mpeg4','-q:v','3','-an',(Join-Path $samples 'sampling-mpeg4.mp4'))
if ($IncludeHighResolution) {
    foreach ($height in 1080,2160) {
        $width = [int]($height * 16 / 9)
        Invoke-Reference @('-f','lavfi','-i',"testsrc2=size=${width}x${height}:rate=30:duration=5",'-c:v','h264_mf','-b:v','20M','-an',(Join-Path $samples "seek-$height-h264.mkv"))
        Invoke-Reference @('-i',(Join-Path $samples "seek-$height-h264.mkv"),'-c','copy',(Join-Path $samples "seek-$height-h264.mp4"))
    }
}
$env:DOTNET_ROOT = Split-Path $dotnet
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$env:DOTNET_ROLL_FORWARD = 'Major'
$env:PATH = $env:DOTNET_ROOT + ';' + $env:PATH
& $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release -- $samples $ffmpeg (Join-Path $output 'comparison.json')
if ($LASTEXITCODE -ne 0) { throw 'Rust 미디어 기능 검사에 실패했습니다. 결과 JSON을 확인하세요.' }
# 합성 수치·ABI 검사는 기존 FFmpeg 출력 동등성 검사와 구분합니다.
& $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'raster-contracts.json') --raster-contracts
if ($LASTEXITCODE -ne 0) { throw 'Rust 픽셀 변환·합성 계약 검사에 실패했습니다.' }
# 영상용 RGB 변환의 기존 출력 호환성은 일반 이미지 수치 검사와 함께 유지합니다.
& $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'raster-rgb.json') --raster
if ($LASTEXITCODE -ne 0) { throw 'Rust 영상용 RGB 변환 비교에 실패했습니다.' }
# 회전·자르기·색 태그·극단 축소의 실제 영상 126조건을 검사합니다.
& $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'raster-video.json') --video-raster
if ($LASTEXITCODE -ne 0) { throw 'Rust 실제 영상 변환 비교에 실패했습니다.' }
# 다중 원본·시간 경계·효과 레이어를 기존 합성 그래프와 비교합니다.
& $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'composition.json') --composition
if ($LASTEXITCODE -ne 0) { throw 'Rust 다중 원본 합성 비교에 실패했습니다.' }
& $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'composition-effects.json') --composition-effects
if ($LASTEXITCODE -ne 0) { throw 'Rust 효과 합성 비교에 실패했습니다.' }
if ($BenchmarkRendering) {
    & $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'render-benchmark.json') --render-benchmark
    if ($LASTEXITCODE -ne 0) { throw 'Rust 지속 변환 출력·성능 검사에 실패했습니다.' }
    & $dotnet run --project (Join-Path $repo 'tests\EzShot.NativeMedia.Tests') -c Release --no-build -- $samples $ffmpeg (Join-Path $output 'composition-benchmark.json') --composition-benchmark
    if ($LASTEXITCODE -ne 0) { throw 'Rust 다중 원본 합성·성능 검사에 실패했습니다.' }
}
$env:RUSTUP_HOME = Join-Path $repo 'artifacts\toolchain\rust\rustup'
$env:CARGO_HOME = Join-Path $repo 'artifacts\toolchain\rust\cargo'
$env:CARGO_TARGET_DIR = Join-Path $repo 'artifacts\native-rust\target'
$env:EZSHOT_REFERENCE_FFMPEG = $ffmpeg
$env:EZSHOT_MEDIA_SAMPLES = $samples
$env:EZSHOT_MEDIA_OUTPUT = $output
# 제품 공급기의 프로젝트 변환·준비 프레임·취소·메모리 반환과 PNG 대체 픽셀을 검사합니다.
& $dotnet test (Join-Path $repo 'tests\EzShot.ImageEditing.ShareX.Tests\EzShot.ImageEditing.ShareX.Tests.csproj') -c Release --filter 'FullyQualifiedName~NativeVideoFrameSourceTests|FullyQualifiedName~VideoEffectMemoryRasterTests'
if ($LASTEXITCODE) { throw 'Rust 제품 프레임 공급기 연결 검사에 실패했습니다.' }
if ($BenchmarkRendering) {
    $previousBenchmark = $env:EZSHOT_NATIVE_SOURCE_BENCHMARK
    try {
        $env:EZSHOT_NATIVE_SOURCE_BENCHMARK = '1'
        & $dotnet test (Join-Path $repo 'tests\EzShot.ImageEditing.ShareX.Tests\EzShot.ImageEditing.ShareX.Tests.csproj') -c Release --no-build --filter FullyQualifiedName~NativeVideoFrameBenchmarkTests
        if ($LASTEXITCODE) { throw '기존 제품 공급기와 Rust 공급기의 성능 비교에 실패했습니다.' }
    }
    finally { $env:EZSHOT_NATIVE_SOURCE_BENCHMARK = $previousBenchmark }
}
Push-Location (Join-Path $repo 'src\EzShot.Native')
try {
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked
    if ($LASTEXITCODE -ne 0) { throw 'Rust 단위·ABI 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked local_media_metadata_and_frames -- --ignored
    if ($LASTEXITCODE -ne 0) { throw 'Rust 원본 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked mp4_packets_match_reference -- --ignored
    if ($LASTEXITCODE -ne 0) { throw 'Rust MP4 패킷 비교에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked matroska_packets_match_reference -- --ignored
    if ($LASTEXITCODE) { throw 'MKV 패킷 비교 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked packet_detection_uses_file_content -- --ignored
    if ($LASTEXITCODE) { throw '파일 내용 기반 형식 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked container_probe_matches_source_reader -- --ignored
    if ($LASTEXITCODE) { throw '원본 정보 비교 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked packet_decoder_matches_source_reader -- --ignored
    if ($LASTEXITCODE -ne 0) { throw 'Rust MP4·MKV 출력 비교에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked sampler_converts_only_selected_frames -- --ignored
    if ($LASTEXITCODE) { throw '선택 프레임 변환·재사용 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked rendered_sampler_reuses_and_recovers -- --ignored
    if ($LASTEXITCODE) { throw '변환 프레임 재사용·취소 복구 검사에 실패했습니다.' }
    & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked composition_reuses_cut_decoder_and_releases_inactive -- --ignored
    if ($LASTEXITCODE) { throw '합성 디코더 재사용·해제 검사에 실패했습니다.' }
    if ($IncludeHighResolution) {
        & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked composition_cancel_recovers_same_scene -- --ignored
        if ($LASTEXITCODE) { throw '다중 원본 합성 취소·복구 검사에 실패했습니다.' }
        & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked sampler_cancel_releases_lookahead_and_recovers -- --ignored
        if ($LASTEXITCODE) { throw '표본 선택 취소·복구 검사에 실패했습니다.' }
        if ($BenchmarkSampling) {
            & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked sampler_conversion_benchmark -- --ignored
            if ($LASTEXITCODE) { throw '선택 후 변환 비교 측정에 실패했습니다.' }
        }
        if ($BenchmarkRendering) {
            & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked rendered_source_stage_benchmark -- --ignored
            if ($LASTEXITCODE) { throw '변환 단계별 성능 측정에 실패했습니다.' }
        }
        & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked cancelled_seek_can_be_reused -- --ignored
        if ($LASTEXITCODE -ne 0) { throw 'Rust 4K 취소 검사에 실패했습니다.' }
        & "$env:CARGO_HOME\bin\cargo.exe" test --release --locked packet_seek_cancellation_latency -- --ignored
        if ($LASTEXITCODE -ne 0) { throw 'Rust MP4 취소 검사에 실패했습니다.' }
    }
    & "$env:CARGO_HOME\bin\cargo.exe" clippy --locked --all-targets -- -D warnings
    if ($LASTEXITCODE -ne 0) { throw 'Rust 정적 검사에 실패했습니다.' }
} finally { Pop-Location }
Write-Output (Join-Path $output 'comparison.json')
