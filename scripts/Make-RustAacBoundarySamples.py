"""독립 AAC 패킷을 다른 MKV 레이스·시각·패딩으로 묶어 경계 동작을 비교합니다."""
import json
from pathlib import Path
import runpy
import struct
import subprocess
import sys


def execute(arguments):
    """기준 디코더를 숨김 실행하고 오류가 발생하면 원인을 전달합니다."""
    result = subprocess.run(arguments, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8', errors='replace'))
    return result.stdout


def packets(data):
    """검사 원본의 ADTS 헤더를 검증하고 프레임별 원시 AAC 본문을 분리합니다."""
    result = []
    offset = 0
    while offset < len(data):
        if len(data) - offset < 7 or data[offset] != 255 or data[offset + 1] & 0xf6 != 0xf0:
            raise ValueError('잘못된 검사 ADTS 헤더')
        length = ((data[offset + 3] & 3) << 11) | (data[offset + 4] << 3) | (data[offset + 5] >> 5)
        header = 7 if data[offset + 1] & 1 else 9
        if length <= header or offset + length > len(data) or data[offset + 6] & 3:
            raise ValueError('잘린 검사 AAC 프레임')
        result.append(data[offset + header:offset + length])
        offset += length
    return result


def signed_lace(value):
    """양수·음수 패킷 길이 차이를 부호 있는 EBML 레이스 정수로 기록합니다."""
    length = next(n for n in range(1, 9) if -(1 << (7*n-1))+1 <= value <= (1 << (7*n-1))-1)
    return (value + (1 << (7*length-1))-1 + (1 << (7*length))).to_bytes(length, 'big')


def main():
    """같은 압축 본문의 다양한 묶음·패딩에 대해 독립 기준 PCM을 만듭니다."""
    ffmpeg, target = (Path(value).resolve() for value in sys.argv[1:3])
    helpers = runpy.run_path(str(Path(__file__).with_name('Make-RustMatroskaAudioBoundarySamples.py')))
    element, unsigned, vint = (helpers[name] for name in ['element', 'unsigned', 'vint'])
    args = [str(ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-y']
    encoded = packets(execute(args + ['-i', str(target/'aac-8000-1.mkv'), '-map', '0:a:0', '-c:a', 'copy', '-f', 'adts', 'pipe:1']))
    variants = [('aac-lace-xiph', 1, 0, 128000000, 0), ('aac-lace-ebml', 3, 0, 128000000, 0),
                ('aac-lace-fixed', 2, 0, 128000000, 0), ('aac-padding-first', 0, -1625000, 0, 0),
                ('aac-padding-end', 0, 3625000, 128000000, 0), ('aac-offset', 0, 0, 128000000, 375),
                ('aac-delay-half', 0, 0, 62500, 0)]
    entries = json.loads((target/'manifest.json').read_text(encoding='utf-8'))
    for name, mode, padding, delay, offset in variants:
        # 무음 골든 프레임은 모든 본문 길이가 같아 고정 레이스의 조건을 충족합니다.
        source = [bytes.fromhex('01182007')]*18 if mode == 2 else encoded
        header = element(0x4282, b'matroska') + unsigned(0x4287, 4) + unsigned(0x4285, 2)
        info = unsigned(0x2ad7b1, 1000000) + element(0x4489, struct.pack('>d', len(source)*128+offset))
        audio = element(0xb5, struct.pack('>d', 8000)) + unsigned(0x9f, 1)
        track = unsigned(0xd7, 1) + unsigned(0x73c5, 1) + unsigned(0x83, 2) + element(0x86, b'A_AAC')
        track += element(0x63a2, bytes.fromhex('1588')) + unsigned(0x56aa, delay) + element(0xe1, audio)
        cluster = unsigned(0xe7, offset)
        size = 3 if mode else 1
        for start in range(0, len(source), size):
            group = source[start:start+size]
            block = bytes([0x81]) + struct.pack('>hB', start*128, 0x80 | mode*2)
            if mode:
                block += bytes([len(group)-1])
                if mode == 1:
                    for item in group[:-1]:
                        block += bytes([255])*(len(item)//255) + bytes([len(item)%255])
                if mode == 3 and len(group) > 1:
                    block += vint(len(group[0]))
                    for previous, current in zip(group, group[1:-1]):
                        block += signed_lace(len(current)-len(previous))
            block += b''.join(group)
            if (padding < 0 and start == 0) or (padding > 0 and start+size >= len(source)):
                block = block[:3] + bytes([mode*2]) + block[4:]
                cluster += element(0xa0, element(0xa1, block) + element(0x75a2, struct.pack('>q', padding)))
            else:
                cluster += element(0xa3, block)
        path = target/(name+'.mkv')
        path.write_bytes(element(0x1a45dfa3, header) + element(0x18538067,
            element(0x1549a966, info) + element(0x1654ae6b, element(0xae, track)) + element(0x1f43b675, cluster)))
        reference = path.with_suffix('.mkv.f32le')
        execute(args+['-i', str(path), '-map', '0:a:0', '-c:a', 'pcm_f32le', '-f', 'f32le', str(reference)])
        expected = len(source)*1024-(delay*8000+500000000)//1000000000-(abs(padding)*8000+500000000)//1000000000
        if reference.stat().st_size != expected*4:
            raise AssertionError(name+': 기준 디코더 표본 수가 독립 계산과 다릅니다.')
        entries = [item for item in entries if item['file'] != path.name]
        entries.append({'file': path.name, 'codec': 'aac', 'reference': reference.name, 'rate': 8000, 'channels': 1})
    (target/'manifest.json').write_text(json.dumps(entries, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'AAC전체조건': len(entries), '추가경계조건': len(variants)}, ensure_ascii=False))


if __name__ == '__main__':
    main()
