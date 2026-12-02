"""Opus 패킷 시간·채널·모드의 패딩 및 탐색 비교용 합성 표본을 만듭니다."""
from pathlib import Path
import json
import subprocess
import sys


def run(ffmpeg, arguments):
    """기준 도구를 숨김 실행하고 실패를 그대로 전달합니다."""
    subprocess.run([str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y', *arguments],
                   check=True, creationflags=subprocess.CREATE_NO_WINDOW)


def main():
    """모노·스테레오와 2.5~60ms·음성 모드 표본을 같은 입력에서 생성합니다."""
    ffmpeg, source, target = (Path(v).resolve() for v in sys.argv[1:4])
    target.mkdir(parents=True, exist_ok=True)
    variants = [(channels, duration, 'audio', '96k') for channels in (1, 2) for duration in (2.5, 5, 10, 20, 40, 60)]
    variants += [(channels, duration, 'voip', '20k') for channels in (1, 2) for duration in (10, 20, 40, 60)]
    manifest = []
    for channels, duration, mode, bitrate in variants:
        name = f'opus-{channels}-{duration}-{mode}.opus'
        path = target / name
        run(ffmpeg, ['-f', 'f32le', '-ar', '48000', '-ac', '2', '-i', str(source), '-ac', str(channels),
                     '-c:a', 'libopus', '-application', mode, '-frame_duration', str(duration), '-b:a', bitrate,
                     '-metadata', 'title=한글 Opus 비교', str(path)])
        reference = target / (name + '.f32le')
        run(ffmpeg, ['-i', str(path), '-map', '0:a:0', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)])
        opus_reference = target / (name + '.libopus.f32le')
        run(ffmpeg, ['-c:a', 'libopus', '-request_sample_fmt', 'flt', '-i', str(path), '-map', '0:a:0',
                     '-c:a', 'pcm_f32le', '-f', 'f32le', str(opus_reference)])
        manifest.append({'file': name, 'codec': 'opus', 'reference': opus_reference.name,
                         'legacy_reference': reference.name, 'rate': 48000, 'channels': channels})
    (target / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f'Opus 비교 표본 {len(manifest)}개 생성')


if __name__ == '__main__':
    main()
