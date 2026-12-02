"""Rust 오디오 읽기의 원본별 표본·탐색 비교를 위한 작은 기준 파일을 생성합니다."""
from pathlib import Path
import array
import json
import math
import subprocess
import sys


def main():
    """영상 UI나 녹음 장치를 사용하지 않고 합성 오디오를 여러 파일 형식으로 저장합니다."""
    ffmpeg, target = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
    target.mkdir(parents=True, exist_ok=True)
    samples = array.array('f', (
        (0.25 * math.sin(2 * math.pi * (311 if channel == 0 else 733) * frame / 48000)
         + (0.6 if frame in (0, 4801, 47999, 48001, 96000) else 0)) * (1 if channel == 0 else -1)
        for frame in range(100800) for channel in range(2)))
    if sys.byteorder != 'little':
        samples.byteswap()
    raw = target / 'reference.f32le'
    raw.write_bytes(samples.tobytes())
    variants = [(f'{codec}.wav', codec, []) for codec in ('pcm_u8','pcm_s16le','pcm_s24le','pcm_s32le','pcm_f32le','pcm_f64le')]
    variants += [('rf64.wav','pcm_s24le',['-rf64','always']), ('surround.wav','pcm_s24le',['-ac','6']),
                 ('mono44100.wav','pcm_s16le',['-ar','44100','-ac','1']), ('aac.m4a','aac',['-b:a','192k']),
                 ('aac.mkv','aac',['-b:a','192k']), ('lossless.flac','flac',[]), ('lossless.mkv','flac',[]),
                 ('audio.mp3','libmp3lame',['-b:a','192k']), ('audio.wma','wmav2',['-b:a','192k']),
                 ('audio.opus','libopus',['-b:a','128k']), ('audio.ogg','libvorbis',['-q:a','5'])]
    manifest = []
    for name, codec, options in variants:
        output = target / name
        args = [str(ffmpeg),'-hide_banner','-loglevel','error','-nostdin','-y','-f','f32le','-ar','48000','-ac','2',
                '-i',str(raw),'-c:a',codec,*options,str(output)]
        subprocess.run(args,check=True,creationflags=subprocess.CREATE_NO_WINDOW)
        reference = target / (name + '.f32le')
        subprocess.run([str(ffmpeg),'-hide_banner','-loglevel','error','-nostdin','-y','-i',str(output),'-map','0:a:0',
                        '-c:a','pcm_f32le','-f','f32le',str(reference)],check=True,creationflags=subprocess.CREATE_NO_WINDOW)
        manifest.append({'file':name,'codec':codec,'reference':reference.name,'bytes':reference.stat().st_size})
    (target/'manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
    print(f'{len(manifest)}개 오디오 원본·기준 생성')


if __name__ == '__main__':
    main()
