param([string] $DotnetPath = '', [string] $OutputDirectory = '', [switch] $Include4K)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$DotnetPath) { $DotnetPath = Join-Path $root 'artifacts/toolchain/dotnet10/dotnet.exe' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root ('artifacts/video-timeline-probe/' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$allowed = [IO.Path]::GetFullPath((Join-Path $root 'artifacts/video-timeline-probe')) + [IO.Path]::DirectorySeparatorChar
if (!$output.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $output)) {
    throw '검증 출력은 artifacts/video-timeline-probe 아래의 새 폴더여야 합니다.'
}
New-Item -ItemType Directory -Path $output -Force | Out-Null
$ffmpeg = Join-Path $root 'third_party/ffmpeg/bin/ffmpeg.exe'
# 기존 LGPL 도구로 표본과 검증 출력을 만들고 실패를 즉시 보고합니다.
function Invoke-ProbeFfmpeg([string[]] $Arguments) {
    & $ffmpeg -hide_banner -nostdin -y @Arguments 2>> (Join-Path $output 'ffmpeg.log')
    if ($LASTEXITCODE -ne 0) { throw "FFmpeg 검증 실패: $($Arguments -join ' ')" }
}
Invoke-ProbeFfmpeg @('-f','lavfi','-i','color=c=red:s=640x360:r=30:d=5','-an','-c:v','h264_mf','-b:v','1500k',"$output/capture.mkv")
Invoke-ProbeFfmpeg @('-f','lavfi','-i','sine=frequency=440:sample_rate=48000:duration=3','-c:a','pcm_s16le',"$output/capture.system.wav")
Invoke-ProbeFfmpeg @('-i',"$output/capture.mkv",'-i',"$output/capture.system.wav",'-filter_complex','[1:a]adelay=750:all=1,apad,atrim=duration=5[a]','-map','0:v','-map','[a]','-c:v','copy','-c:a','aac','-t','5',"$output/capture.mp4")
Invoke-ProbeFfmpeg @('-f','lavfi','-i','color=c=green:s=854x480:r=24:d=5','-f','lavfi','-i','sine=frequency=880:sample_rate=44100:duration=5','-c:v','h264_mf','-b:v','1500k','-c:a','aac','-shortest',"$output/embedded.mp4")
Invoke-ProbeFfmpeg @('-f','lavfi','-i','color=c=blue:s=320x240:r=60:d=5','-an','-c:v','h264_mf','-b:v','1500k',"$output/silent.mp4")
$filters = '[0:v]trim=start=0.5:end=2.5,setpts=PTS-STARTPTS,scale=640:360,setsar=1,fps=30[v0];[1:a]adelay=750:all=1,apad,atrim=start=0.5:end=2.5,asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo[a0];[2:v]trim=start=1:end=3,setpts=PTS-STARTPTS,scale=640:360,setsar=1,fps=30[v1];[2:a]atrim=start=1:end=3,asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo[a1];[3:v]trim=start=2:end=4,setpts=PTS-STARTPTS,scale=640:360,setsar=1,fps=30[v2];anullsrc=r=48000:cl=stereo,atrim=duration=2,asetpts=PTS-STARTPTS[a2];[v0][a0][v1][a1][v2][a2]concat=n=3:v=1:a=1[v][a]'
Invoke-ProbeFfmpeg @('-i',"$output/capture.mkv",'-i',"$output/capture.system.wav",'-i',"$output/embedded.mp4",'-i',"$output/silent.mp4",'-filter_complex',$filters,'-map','[v]','-map','[a]','-c:v','h264_mf','-b:v','1500k','-c:a','aac',"$output/concat.mp4")
Invoke-ProbeFfmpeg @('-i',"$output/concat.mp4",'-vf','scale=1:1','-an','-pix_fmt','rgb24','-f','rawvideo',"$output/concat.rgb")
Invoke-ProbeFfmpeg @('-i',"$output/concat.mp4",'-vn','-ac','1','-ar','48000','-c:a','pcm_s16le','-f','s16le',"$output/concat.pcm")
Invoke-ProbeFfmpeg @('-i',"$output/capture.mkv",'-i',"$output/capture.system.wav",'-filter_complex','[0:v]trim=start=0.5:end=2.5,setpts=PTS-STARTPTS,scale=640:360,setsar=1,fps=30[v];[1:a]adelay=750:all=1,apad,atrim=start=0.5:end=2.5,asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo[a]','-map','[v]','-map','[a]','-c:v','ffv1','-c:a','pcm_s16le',"$output/segment0.nut")
Invoke-ProbeFfmpeg @('-i',"$output/embedded.mp4",'-filter_complex','[0:v]trim=start=1:end=3,setpts=PTS-STARTPTS,scale=640:360,setsar=1,fps=30[v];[0:a]atrim=start=1:end=3,asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo[a]','-map','[v]','-map','[a]','-c:v','ffv1','-c:a','pcm_s16le',"$output/segment1.nut")
Invoke-ProbeFfmpeg @('-i',"$output/silent.mp4",'-filter_complex','[0:v]trim=start=2:end=4,setpts=PTS-STARTPTS,scale=640:360,setsar=1,fps=30[v];anullsrc=r=48000:cl=stereo,atrim=duration=2,asetpts=PTS-STARTPTS[a]','-map','[v]','-map','[a]','-c:v','ffv1','-c:a','pcm_s16le',"$output/segment2.nut")
@('file segment0.nut','file segment1.nut','file segment2.nut') | Set-Content "$output/segments.txt" -Encoding utf8NoBOM
Invoke-ProbeFfmpeg @('-f','concat','-safe','0','-i',"$output/segments.txt",'-c:v','h264_mf','-b:v','1500k','-c:a','aac',"$output/concat-nut.mp4")
Invoke-ProbeFfmpeg @('-i',"$output/concat-nut.mp4",'-vf','scale=1:1','-an','-pix_fmt','rgb24','-f','rawvideo',"$output/concat-nut.rgb")
Invoke-ProbeFfmpeg @('-i',"$output/concat-nut.mp4",'-vn','-ac','1','-ar','48000','-c:a','pcm_s16le','-f','s16le',"$output/concat-nut.pcm")
& $DotnetPath build (Join-Path $root 'tests/EzShot.VideoMediaProbe/EzShot.VideoMediaProbe.csproj') -c Release -o "$output/runner" -nr:false
if ($LASTEXITCODE -ne 0) { throw '검증 프로젝트 빌드 실패' }
& $DotnetPath "$output/runner/EzShot.VideoMediaProbe.dll" $output
if ($LASTEXITCODE -ne 0) { throw '미디어 검증 실패: 결과 파일을 확인하세요.' }
if ($Include4K) {
    $fourK = Join-Path $output '4k'
    New-Item -ItemType Directory -Path $fourK | Out-Null
    foreach ($sample in @(@('red','capture'),@('green','embedded'),@('blue','silent'))) {
        Invoke-ProbeFfmpeg @('-f','lavfi','-i',"color=c=$($sample[0]):s=3840x2160:r=30:d=5",'-an','-c:v','h264_mf','-b:v','8M',"$fourK/$($sample[1]).mp4")
    }
    & $DotnetPath "$output/runner/EzShot.VideoMediaProbe.dll" $fourK --playback-only
    if ($LASTEXITCODE -ne 0) { throw '4K 미디어 검증 실패' }
    $proxy = Join-Path $output '4k-proxy'
    New-Item -ItemType Directory -Path $proxy | Out-Null
    foreach ($sample in @('capture','embedded','silent')) {
        Invoke-ProbeFfmpeg @('-i',"$fourK/$sample.mp4",'-vf','scale=1280:720','-c:v','h264_mf','-b:v','3M','-an',"$proxy/$sample.mp4")
    }
    & $DotnetPath "$output/runner/EzShot.VideoMediaProbe.dll" $proxy --playback-only
    if ($LASTEXITCODE -ne 0) { throw '4K 프록시 미디어 검증 실패' }
}
Write-Output "검증 결과: $output/results.json"
