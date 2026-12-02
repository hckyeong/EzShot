"""분할 MP4의 여러 주소 방식과 영상·오디오 교차 배치를 독립 기준 도구로 생성합니다."""
import json
from pathlib import Path
import subprocess
import sys


def run(arguments):
    """기준 프로세스는 숨김 실행하고 실패 출력을 보존합니다."""
    result = subprocess.run(arguments, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8', errors='replace'))


def main():
    """이미 있는 기준 AAC를 재포장하고 같은 파일의 전체 원시 표본을 기록합니다."""
    ffmpeg, root = (Path(value).resolve() for value in sys.argv[1:3])
    manifest = root / 'manifest.json'
    entries = [entry for entry in json.loads(manifest.read_text('utf-8')) if not entry['file'].startswith('fragment-extra-')]
    base = [str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y']
    source = root / 'aac-48000-2.m4a'
    for kind, flags, extra in [
        ('relative', 'empty_moov+frag_keyframe+default_base_moof', []),
        ('absolute', 'empty_moov+frag_keyframe', []),
        ('implicit', 'empty_moov+frag_keyframe+omit_tfhd_offset', []),
        ('sidx', 'empty_moov+frag_keyframe+default_base_moof+global_sidx', []),
        ('interleaved', 'empty_moov+frag_keyframe+default_base_moof', ['-frag_interleave', '3']),
        ('separate', 'empty_moov+frag_keyframe+separate_moof', []),
    ]:
        for video in [False, True]:
            name = 'fragment-extra-' + kind + ('-video.mp4' if video else '.m4a')
            path = root / name
            inputs = ['-i', str(source)]
            if video:
                inputs += ['-f', 'lavfi', '-i', 'color=c=navy:s=128x80:r=10:d=2.2', '-map', '0:a:0', '-map', '1:v:0', '-c:v', 'mpeg4', '-q:v', '4']
            run(base + inputs + ['-c:a', 'copy', '-movflags', flags, '-frag_duration', '250000'] + extra + [str(path)])
            reference = path.with_name(path.name + '.f32le')
            run(base + ['-i', str(path), '-map', '0:a:0', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)])
            entries.append({'file': name, 'codec': 'aac', 'rate': 48000, 'channels': 2, 'pns': False, 'reference': reference.name})
    manifest.write_text(json.dumps(entries, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'분할추가조건': 12, '전체조건': len(entries)}, ensure_ascii=False))


if __name__ == '__main__':
    main()
