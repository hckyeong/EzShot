"""Rust FFV1 디코더의 버전·색 평면·문맥 경계를 검사할 재현 가능한 표본을 생성합니다."""
import argparse
from pathlib import Path
import random
import struct
import subprocess


def make_pixels(width, height, bits, shifts, alpha, rgb, packed, frames):
    """평탄 영역·극값·경사·난수를 함께 넣어 반복 길이와 부호 있는 잔차를 모두 자극합니다."""
    rng = random.Random(9043)
    data = bytearray()
    mask = (1 << bits) - 1
    for frame in range(frames):
        planes = []
        count = (3 if shifts is not None or rgb else 1) + int(alpha)
        for plane in range(count):
            sx, sy = shifts if shifts is not None and plane in (1, 2) else (0, 0)
            w, h = (width + (1 << sx) - 1) >> sx, (height + (1 << sy) - 1) >> sy
            pixels = []
            for y in range(h):
                for x in range(w):
                    value = (x * 911 + y * 367 + frame * 127 + plane * 41) & mask
                    if frame % 5 == 0:
                        value = (mask if plane & 1 else 0) if x < w // 2 else (mask // 2)
                    elif (x + y + plane) % 7 == 0:
                        value = rng.randrange(mask + 1)
                    pixels.append(value)
            planes.append(pixels)
        if packed:
            order = (1, 0, 2, 3) if rgb and alpha else (1, 0, 2) if rgb else (0, 1)
            values = [planes[p][i] for i in range(width * height) for p in order]
            if packed == "bgr0":
                values = [v for i in range(width * height) for v in (planes[1][i], planes[0][i], planes[2][i], 0)]
        else:
            values = [value for plane in planes for value in plane]
        data.extend(bytes(values) if bits == 8 else struct.pack("<" + "H" * len(values), *values))
    return data


def main():
    """비교용 FFmpeg로만 표본을 만들고 제품 디코더에는 생성 파일 경로만 전달합니다."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--ffmpeg", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    formats = [
        ("yuv444p", 8, (0, 0), False, False, "", "yuv444p"),
        ("yuv420p", 8, (1, 1), False, False, "", "yuv420p"),
        ("yuv422p", 8, (1, 0), False, False, "", "yuv422p"),
        ("yuva420p", 8, (1, 1), True, False, "", "yuva420p"),
        ("gray", 8, None, False, False, "", "gray"),
        ("ya8", 8, None, True, False, "ya8", "ya8"),
        ("bgr0", 8, None, False, True, "bgr0", "gbrp"),
        ("bgra", 8, None, True, True, "bgra", "gbrap"),
        ("yuv444p10le", 10, (0, 0), False, False, "", "yuv444p10le"),
        ("yuv420p16le", 16, (1, 1), False, False, "", "yuv420p16le"),
        ("yuva444p16le", 16, (0, 0), True, False, "", "yuva444p16le"),
        ("gray16le", 16, None, False, False, "", "gray16le"),
        ("gbrp10le", 10, None, False, True, "", "gbrp10le"),
        ("gbrp16le", 16, None, False, True, "", "gbrp16le"),
        ("gbrap16le", 16, None, True, True, "", "gbrap16le"),
    ]
    for fmt, shifts in [("yuv440p", (0, 1)), ("yuv411p", (2, 0)), ("yuv410p", (2, 2))]:
        formats.append((fmt, 8, shifts, False, False, "", fmt))
    for bits in [9, 12, 14]:
        for prefix, shifts, rgb in [("gray", None, False), ("yuv444p", (0, 0), False), ("gbrp", None, True)]:
            fmt = f"{prefix}{bits}le"
            formats.append((fmt, bits, shifts, False, rgb, "", fmt))
    for bits in [10, 12, 14]:
        fmt = f"gbrap{bits}le"
        formats.append((fmt, bits, None, True, True, "", fmt))
    for bits in [9, 10, 12]:
        fmt = f"yuva444p{bits}le"
        formats.append((fmt, bits, (0, 0), True, False, "", fmt))
    manifest = []
    for fmt, bits, shifts, alpha, rgb, packed, reference in formats:
        variants = [(73, 49, *entry) for entry in [(0 if bits == 8 else 1, 0, 0, 1, 0), (1, -2, 1, 1, 0), (3, 0, 1, 4, 1), (3, -2, 0, 4, 0), (3, 2, 1, 9, 1)]]
        variants.append((64, 48, 3, 2, 1, 9, 1))
        for width, height, version, coder, context, slices, crc in variants:
            if bits > 8 and coder == 0:
                continue  # 참조 인코더가 고비트 골롬 모드를 범위 부호로 자동 전환하므로 중복 표본을 피합니다.
            frames = 13
            suffix = "-even" if width == 64 else ""
            name = f"ffv1-{fmt}{suffix}-v{version}-c{coder}-q{context}-s{slices}-crc{crc}.mkv"
            command = [str(args.ffmpeg), "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                       "-f", "rawvideo", "-pixel_format", fmt, "-video_size", f"{width}x{height}",
                       "-framerate", "13", "-i", "pipe:0", "-frames:v", str(frames), "-c:v", "ffv1",
                       "-level", str(version), "-coder", str(coder), "-context", str(context),
                       "-slices", str(slices), "-slicecrc", str(crc), "-g", "5", str(args.output / name)]
            result = subprocess.run(command, input=make_pixels(width, height, bits, shifts, alpha, rgb, packed, frames), capture_output=True, check=False, creationflags=subprocess.CREATE_NO_WINDOW)
            if result.returncode:
                raise RuntimeError(f"{name}: {result.stderr.decode('utf-8', errors='replace')}")
            manifest.append(f"{name}\t{reference}\t{bits}\t{int(reference == 'ya8')}")
    (args.output / "ffv1-cases.tsv").write_text("\n".join(manifest) + "\n", encoding="utf-8")
    print(f"FFV1 표본 {len(manifest)}개 생성 완료")


if __name__ == "__main__":
    main()
