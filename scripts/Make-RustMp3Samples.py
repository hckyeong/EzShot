"""MP3 패딩·탐색 비교용 합성 표본을 만들며 사용자 미디어는 사용하지 않습니다."""
from pathlib import Path
import json
import subprocess
import sys


def run(ffmpeg, arguments):
    """기준 도구를 숨김 실행하고 실패 시 표본 생성을 중단합니다."""
    subprocess.run([str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y', *arguments],
                   check=True, creationflags=subprocess.CREATE_NO_WINDOW)


def main():
    """표본률·채널·가변 비트율·독립 프레임의 기존 디코딩 기준을 저장합니다."""
    ffmpeg, source, target = (Path(v).resolve() for v in sys.argv[1:4])
    target.mkdir(parents=True, exist_ok=True)
    variants = [(rate, channels, 'vbr', ['-q:a', '2'])
                for rate in (8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000) for channels in (1, 2)]
    variants += [(rate, 2, 'cbr', ['-b:a', '192k']) for rate in (44100, 48000)]
    variants += [(rate, 2, 'independent', ['-q:a', '2', '-reservoir', '0']) for rate in (22050, 48000)]
    manifest = []
    for rate, channels, mode, options in variants:
        name = f'mp3-{rate}-{channels}-{mode}.mp3'
        path = target / name
        run(ffmpeg, ['-f', 'f32le', '-ar', '48000', '-ac', '2', '-i', str(source), '-ar', str(rate), '-ac', str(channels),
                     '-c:a', 'libmp3lame', *options, '-id3v2_version', '4', '-write_id3v1', '1', '-metadata', 'title=한글 MP3 비교', str(path)])
        reference = target / (name + '.f32le')
        run(ffmpeg, ['-i', str(path), '-map', '0:a:0', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)])
        manifest.append({'file': name, 'codec': 'mp3', 'reference': reference.name, 'rate': rate, 'channels': channels})
    (target / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f'MP3 비교 표본 {len(manifest)}개 생성')


if __name__ == '__main__':
    main()
