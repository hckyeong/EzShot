"""독립 FLAC 원본을 MKV로 묶어 직접 오디오 읽기의 채널·탐색·트랙 선택을 비교합니다."""
import json
from pathlib import Path
import subprocess
import sys


def run(arguments):
    """사용자 창을 생성하지 않고 기준 미디어 명령을 실행합니다."""
    result = subprocess.run(arguments, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8', errors='replace'))


def main():
    """비트 수·채널과 영상 동반·시차·복수 트랙·스트리밍 조건의 기준을 생성합니다."""
    ffmpeg, source, target = (Path(value).resolve() for value in sys.argv[1:4])
    target.mkdir(parents=True, exist_ok=True)
    base = [str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y']
    manifest = []

    def create(name, inputs, options):
        """압축 프레임을 보존한 원본과 별도 디코딩 표본을 함께 기록합니다."""
        path = target / (name + '.mkv')
        run(base + inputs + options + [str(path)])
        reference = path.with_suffix('.mkv.f32le')
        run(base + ['-i', str(path), '-map', '0:a:0', '-vn', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)])
        manifest.append({'file': path.name, 'codec': 'flac', 'reference': reference.name, 'bytes': reference.stat().st_size})

    for item in json.loads((source / 'manifest.json').read_text(encoding='utf-8')):
        path = source / item['file']
        create(path.stem, ['-i', str(path)], ['-map', '0:a:0', '-c:a', 'copy'])
    primary = source / '16-indep.flac'
    secondary = source / 'noise.flac'
    create('offset-375ms', ['-itsoffset', '0.375', '-i', str(primary)], ['-c:a', 'copy'])
    create('with-video', ['-f', 'lavfi', '-i', 'color=c=blue:s=64x48:r=25:d=2.1', '-i', str(primary)],
           ['-map', '0:v', '-map', '1:a', '-c:v', 'ffv1', '-c:a', 'copy', '-shortest'])
    create('two-audio-tracks', ['-i', str(primary), '-i', str(secondary)], ['-map', '0:a', '-map', '1:a', '-c:a', 'copy'])
    create('streaming-no-cues', ['-i', str(primary)], ['-c:a', 'copy', '-live', '1'])
    create('cut-remux', ['-ss', '0.192', '-i', str(primary)], ['-t', '1.7', '-c:a', 'copy'])
    (target / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'표본': len(manifest), '기준바이트': sum(item['bytes'] for item in manifest)}, ensure_ascii=False))


if __name__ == '__main__':
    main()
