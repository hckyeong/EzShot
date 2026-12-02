"""드문 FLAC 비트 형식을 독립적으로 구성하고 FFmpeg 결과와 예상 표본을 먼저 대조합니다."""
import array
import json
from pathlib import Path
import struct
import subprocess
import sys


def checksum(data, width, polynomial):
    """검사 원본용 다항식 나눗셈을 비트별로 수행합니다."""
    value = 0
    for byte in data:
        value ^= byte << (width - 8)
        for _ in range(8):
            value = (value << 1) ^ (polynomial if value & (1 << (width - 1)) else 0)
            value &= (1 << width) - 1
    return value


class Bits:
    """검사 원본의 필드를 상위 비트부터 패킹합니다."""
    def __init__(self):
        """빈 검사 비트열을 준비합니다."""
        self.values = []

    def put(self, value, width):
        """부호 여부와 관계없이 지정한 하위 비트를 기록합니다."""
        self.values.extend((value >> shift) & 1 for shift in reversed(range(width)))

    def bytes(self):
        """남은 비트를 0으로 채워 바이트열로 반환합니다."""
        values = self.values + [0] * (-len(self.values) % 8)
        return bytes(sum(values[index + bit] << (7 - bit) for bit in range(8)) for index in range(0, len(values), 8))


def number(value):
    """FLAC 표본 번호의 확장 UTF-8 형식을 검사 데이터에 기록합니다."""
    if value < 128:
        return bytes([value])
    length = next(length for length in range(2, 8) if value < (1 << (7 - length + 6 * (length - 1))))
    result = [0x80 | ((value >> shift) & 63) for shift in reversed(range(0, 6 * (length - 1), 6))]
    return bytes([((0xff << (8 - length)) & 255) | (value >> (6 * (length - 1))), *result])


def frame(start, index, size, depth, kind, variable):
    """상수·직접 표본·Rice·예외 분할을 서로 다른 예상 파형으로 기록합니다."""
    header = bytearray([255, 249 if variable else 248, 0x74, 0])
    header.extend(number(start if variable else index))
    header.extend((size - 1).to_bytes(2, 'big'))
    header.append(checksum(header, 8, 7))
    bits = Bits()
    wasted = 8 if kind == 'wasted' else 0
    valid = depth - wasted
    samples = [((start + i) * 7) % (1 << min(valid, 8)) - (1 << (min(valid, 8) - 1)) for i in range(size)]
    code = 0 if kind == 'constant' else 8 if kind in ('escape', 'rice2') else 1
    bits.put(code * 2 + bool(wasted), 8)
    if wasted:
        bits.put(1, wasted)
    if code == 0:
        samples = [3] * size
        bits.put(3, valid)
    elif code == 1:
        for sample in samples:
            bits.put(sample, valid)
    else:
        bits.put(1, 2)
        bits.put(0, 4)
        bits.put(31 if kind == 'escape' else 3, 5)
        if kind == 'escape':
            bits.put(8, 5)
            for sample in samples:
                bits.put(sample, 8)
        else:
            for sample in samples:
                folded = sample * 2 if sample >= 0 else -sample * 2 - 1
                bits.put(1, (folded >> 3) + 1)
                bits.put(folded & 7, 3)
    result = header + bits.bytes()
    result.extend(checksum(result, 16, 0x8005).to_bytes(2, 'big'))
    return result, [sample << wasted for sample in samples]


def main():
    """기존 27조건에 가변 블록·비표준 비트 수·탐색 표 검사를 추가합니다."""
    ffmpeg, target = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
    manifest_path = target / 'manifest.json'
    manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
    variants = [(f'depth-{depth}', depth, 'verbatim', False, False) for depth in (4, 8, 12, 20)]
    variants += [('constant4', 4, 'constant', False, False), ('escape', 16, 'escape', False, False),
                 ('rice2', 16, 'rice2', False, False), ('wasted', 24, 'wasted', False, False),
                 ('variable-seektable', 16, 'verbatim', True, False), ('unknown-length', 16, 'verbatim', True, True)]
    for name, depth, kind, variable, unknown in variants:
        sizes = [17, 4096, 31, 4096, 4096, 4464] if variable else [256] * 65 + [160]
        data = bytearray()
        expected = []
        points = bytearray()
        for index, size in enumerate(sizes):
            points.extend(struct.pack('>QQH', len(expected), len(data), size))
            encoded, samples = frame(len(expected), index, size, depth, kind, variable)
            data.extend(encoded)
            expected.extend(samples)
        packed = (8000 << 44) | ((depth - 1) << 36) | (0 if unknown else len(expected))
        info = struct.pack('>HH', min(sizes[:-1]), max(sizes)) + bytes(6) + packed.to_bytes(8, 'big') + bytes(16)
        points.extend(struct.pack('>QQH', 2**64-1, 0, 0))
        output = target / (f'boundary-{name}.flac')
        content = b'fLaC' + b'\x00\x00\x00\x22' + info + bytes([0x83]) + len(points).to_bytes(3, 'big') + points + data
        output.write_bytes(content)
        reference = target / (output.name + '.f32le')
        subprocess.run([str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y', '-i', str(output), '-map', '0:a:0',
                        '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)], check=True, creationflags=subprocess.CREATE_NO_WINDOW)
        raw = array.array('f', (value / (1 << (depth - 1)) for value in expected))
        if sys.byteorder != 'little': raw.byteswap()
        if raw.tobytes() != reference.read_bytes():
            raise RuntimeError(f'독립 표본과 기준 디코더가 다름: {name}')
        manifest = [item for item in manifest if item['file'] != output.name]
        manifest.append({'file': output.name, 'reference': reference.name, 'depth': depth, 'rate': 8000, 'channels': 1})
    manifest_path.write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f'경계 10조건 추가, 총 {len(manifest)}조건')


if __name__ == '__main__':
    main()
