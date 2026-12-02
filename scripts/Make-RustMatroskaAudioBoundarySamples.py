"""MKV 오디오 레이싱·패딩을 독립 생성하고 예상 표본을 기존 디코더와 대조합니다."""
import array
import json
from pathlib import Path
import runpy
import struct
import subprocess
import sys


def vint(value):
    """요소 크기·레이스 길이를 최소 바이트 EBML 정수로 만듭니다."""
    length = next(length for length in range(1, 9) if value < (1 << (7 * length)) - 1)
    return (value | (1 << (7 * length))).to_bytes(length, 'big')


def element(identifier, body):
    """합성 문서의 EBML 요소에 식별자·크기·본문을 붙입니다."""
    return identifier.to_bytes((identifier.bit_length() + 7) // 8, 'big') + vint(len(body)) + body


def unsigned(identifier, value):
    """양수 메타데이터를 최소 바이트로 기록합니다."""
    return element(identifier, value.to_bytes(max(1, (value.bit_length() + 7) // 8), 'big'))


def main():
    """모든 레이스와 양방향 패딩·반 표본 반올림의 원본을 별도로 만듭니다."""
    ffmpeg, target = (Path(value).resolve() for value in sys.argv[1:3])
    make = runpy.run_path(str(Path(__file__).with_name('Make-RustFlacBoundarySamples.py')))['frame']
    entries = json.loads((target / 'manifest.json').read_text(encoding='utf-8'))
    variants = [('lace-fixed', 2, 0), ('lace-xiph', 1, 0), ('lace-ebml', 3, 0),
                ('padding-start', 0, -1625000), ('padding-end', 0, 3625000), ('padding-half-sample', 0, 62500)]
    for name, mode, padding in variants:
        frames = [make(index * 256, index, 256, 16, 'verbatim', False) for index in range(72)]
        expected = [sample for _, samples in frames for sample in samples]
        header = element(0x4282, b'matroska') + unsigned(0x4287, 4) + unsigned(0x4285, 2)
        info = unsigned(0x2ad7b1, 1000000) + element(0x4489, struct.pack('>d', 2304))
        packed = (8000 << 44) | (15 << 36) | len(expected)
        private = b'fLaC\x80\x00\x00\x22' + struct.pack('>HH', 256, 256) + bytes(6) + packed.to_bytes(8, 'big') + bytes(16)
        audio = element(0xb5, struct.pack('>d', 8000)) + unsigned(0x9f, 1) + unsigned(0x6264, 16)
        track = unsigned(0xd7, 1) + unsigned(0x73c5, 1) + unsigned(0x83, 2) + element(0x86, b'A_FLAC')
        track += element(0x63a2, private) + element(0xe1, audio)
        cluster = unsigned(0xe7, 0)
        group_size = 3 if mode else 1
        for start in range(0, len(frames), group_size):
            payloads = [bytes(frame) for frame, _ in frames[start:start + group_size]]
            block = bytes([0x81]) + struct.pack('>hB', start * 32, 0x80 | mode * 2)
            if mode:
                block += bytes([group_size - 1])
                if mode == 1:
                    for frame in payloads[:-1]:
                        block += bytes([255]) * (len(frame) // 255) + bytes([len(frame) % 255])
                if mode == 3:
                    block += vint(len(payloads[0])) + vint(63 + len(payloads[1]) - len(payloads[0]))
            block += b''.join(payloads)
            at_padding = (padding < 0 and start == 0) or (padding > 0 and start + group_size == len(frames))
            if at_padding:
                # BlockGroup 내부 Block에는 SimpleBlock 전용 키프레임 비트를 쓰지 않습니다.
                block = block[:3] + bytes([mode * 2]) + block[4:]
                group = element(0xa1, block) + element(0x75a2, struct.pack('>q', padding))
                cluster += element(0xa0, group)
            else:
                cluster += element(0xa3, block)
        path = target / (name + '.mkv')
        path.write_bytes(element(0x1a45dfa3, header) + element(0x18538067,
            element(0x1549a966, info) + element(0x1654ae6b, element(0xae, track)) + element(0x1f43b675, cluster)))
        skip = (abs(padding) * 8000 + 500000000) // 1000000000
        if padding < 0:
            expected = expected[skip:]
        elif padding > 0:
            expected = expected[:-skip]
        floats = array.array('f', [sample / 32768 for sample in expected])
        if sys.byteorder != 'little':
            floats.byteswap()
        reference = path.with_suffix('.mkv.f32le')
        result = subprocess.run([str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y',
            '-i', str(path), '-map', '0:a:0', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)],
            capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
        if result.returncode:
            raise RuntimeError(result.stderr.decode('utf-8', errors='replace'))
        if reference.read_bytes() != floats.tobytes():
            raise AssertionError(name + ': 독립 예상 표본과 기준 디코더 불일치')
        entries = [item for item in entries if item['file'] != path.name]
        entries.append({'file': path.name, 'codec': 'flac', 'reference': reference.name, 'bytes': reference.stat().st_size})
    (target / 'manifest.json').write_text(json.dumps(entries, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'표본': len(entries), '추가경계조건': len(variants)}, ensure_ascii=False))


if __name__ == '__main__':
    main()
