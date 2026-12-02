"""FLAC 직접 해독의 비트 수·채널·예측·프레임 크기별 기준 원본을 만듭니다."""
import array
import json
import math
from pathlib import Path
import random
import subprocess
import sys


def run(arguments):
    """기준 인코더를 화면 없이 실행하고 생성 실패는 그대로 보고합니다."""
    subprocess.run(arguments, check=True, creationflags=subprocess.CREATE_NO_WINDOW)


def main():
    """합성 원본과 독립 FFmpeg 출력을 같은 검사 폴더에 기록합니다."""
    ffmpeg, target = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
    target.mkdir(parents=True, exist_ok=True)
    variants = []
    for depth in (16, 24, 32):
        for mode in ('indep', 'left_side', 'right_side', 'mid_side'):
            variants.append((f'{depth}-{mode}', depth, 48000, 2, 'tone', ['-ch_mode', mode]))
    for channels in (1, 3, 4, 5, 6, 7, 8):
        variants.append((f'channels-{channels}', 24, 44100, channels, 'tone', []))
    variants += [('constant', 16, 8000, 2, 'constant', []),
                 ('noise', 24, 48000, 2, 'noise', []),
                 ('wasted-bits', 24, 48000, 2, 'wasted', []),
                 ('fixed-order-4', 16, 32000, 2, 'tone', ['-lpc_type', 'fixed', '-min_prediction_order', '4', '-max_prediction_order', '4']),
                 ('lpc-order-32', 24, 96000, 2, 'tone', ['-lpc_type', 'cholesky', '-min_prediction_order', '32', '-max_prediction_order', '32']),
                 ('block-192', 24, 48000, 2, 'tone', ['-frame_size', '192']),
                 ('block-65535', 24, 192000, 2, 'tone', ['-frame_size', '65535']),
                 ('extremes32', 32, 48000, 2, 'extremes', ['-ch_mode', 'mid_side'])]
    manifest = []
    base = [str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y']
    for name, depth, rate, channels, pattern, options in variants:
        randomizer = random.Random(711)
        samples = array.array('i')
        for frame in range(rate * 21 // 10):
            for channel in range(channels):
                if pattern == 'constant': value = 0x34000000 if channel == 0 else -0x17000000
                elif pattern == 'noise': value = randomizer.randrange(-2147483648, 2147483648)
                elif pattern == 'extremes': value = (2147483647, -2147483648, 1, -1, 0)[(frame + channel) % 5]
                else:
                    value = int(math.sin((frame + channel * 83) * .0311) * .7 * 2147483647)
                    if pattern == 'wasted': value = (value >> 20) << 20
                samples.append(value)
        if sys.byteorder != 'little': samples.byteswap()
        raw = target / (name + '.s32le')
        raw.write_bytes(samples.tobytes())
        output = target / (name + '.flac')
        run(base + ['-f', 's32le', '-ar', str(rate), '-ac', str(channels), '-i', str(raw), '-c:a', 'flac',
                    '-sample_fmt', 's16' if depth == 16 else 's32', '-bits_per_raw_sample', str(depth),
                    '-compression_level', '8', *options, str(output)])
        reference = target / (output.name + '.f32le')
        run(base + ['-i', str(output), '-map', '0:a:0', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)])
        manifest.append({'file': output.name, 'reference': reference.name, 'depth': depth, 'rate': rate, 'channels': channels})
    (target / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f'{len(manifest)}개 FLAC 비교 원본 생성')


if __name__ == '__main__':
    main()
