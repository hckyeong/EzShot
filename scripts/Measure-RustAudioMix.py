import ctypes as c
import hashlib
import json
from pathlib import Path
import statistics
import subprocess
import sys
import time
import numpy as np


class Progress(c.Structure):
    _fields_ = [('consumed', c.c_size_t), ('produced', c.c_size_t), ('finished', c.c_uint32), ('reserved', c.c_uint32)]


def checked(status):
    """네이티브 실패를 무음으로 대체하지 않습니다."""
    if status:
        raise RuntimeError(f'음량 처리 오류: {status:#x}')


class Engine:
    """기존 제품의 합산·최종 음량 제한 규약을 독립 비교합니다."""

    def __init__(self, library, ffmpeg):
        """빌드 DLL의 ABI와 기준 실행 파일을 설정합니다."""
        self.dll = c.CDLL(str(library)); self.ffmpeg = str(ffmpeg)
        self.dll.ezshot_limiter_create.argtypes = [c.c_uint32, c.c_uint32, c.c_double, c.POINTER(c.c_void_p)]
        self.dll.ezshot_limiter_process.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t, c.c_void_p, c.c_size_t, c.c_uint32, c.POINTER(Progress), c.c_void_p, c.c_size_t]
        self.dll.ezshot_limiter_destroy.argtypes = [c.c_void_p]
        self.dll.ezshot_audio_mix_add.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t, c.c_void_p, c.c_size_t]

    def native(self, source, rate):
        """고정 블록으로 출력하며 끝에서 미리 읽기 버퍼를 완전히 배출합니다."""
        start = time.perf_counter_ns(); handle = c.c_void_p(); channels = source.shape[1]
        checked(self.dll.ezshot_limiter_create(rate, channels, .95, c.byref(handle)))
        output = np.empty((4096, channels), dtype=np.float32); parts = []; offset = 0
        try:
            while True:
                end = min(offset + 4096, len(source)); progress = Progress()
                checked(self.dll.ezshot_limiter_process(handle, source.ctypes.data + offset * channels * 4, (end - offset) * channels,
                    output.ctypes.data, output.size, end == len(source), c.byref(progress), None, 0))
                offset += progress.consumed
                if progress.produced:
                    parts.append(output[:progress.produced].copy())
                if progress.finished:
                    break
                if not (progress.produced or progress.consumed):
                    raise RuntimeError('음량 제한 처리 진행 중단')
        finally:
            checked(self.dll.ezshot_limiter_destroy(handle))
        if offset != len(source):
            raise RuntimeError('원본 소비 길이 불일치')
        result = np.concatenate(parts) if parts else np.empty((0, channels), dtype=np.float32)
        return result, (time.perf_counter_ns() - start) / 1e6

    def expected(self, source, rate):
        """제품의 동일한 제한·지연 보정 옵션만 기준 도구에서 실행합니다."""
        start = time.perf_counter_ns()
        p = subprocess.run([self.ffmpeg, '-hide_banner', '-v', 'error', '-nostdin', '-f', 'f32le', '-ar', str(rate), '-ac', str(source.shape[1]),
            '-i', 'pipe:0', '-af', 'alimiter=limit=.95:level=false:latency=true', '-c:a', 'pcm_f32le', '-f', 'f32le', 'pipe:1'],
            input=source.tobytes(), capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=60)
        if p.returncode:
            raise RuntimeError(p.stderr.decode('utf-8', errors='replace'))
        return np.frombuffer(p.stdout, dtype=np.float32).reshape(-1, source.shape[1]), (time.perf_counter_ns() - start) / 1e6


def signal(frames, channels, rate, kind):
    """순간 피크·연속 과입력·음량 변화·양 끝을 포함한 결정적 입력을 만듭니다."""
    t = np.arange(frames, dtype=np.float64) / rate
    source = np.zeros((frames, channels), dtype=np.float32)
    if kind == '피크':
        source[[0, frames // 2, frames - 1], 0] = [2, -3, 4]
    elif kind == '연속':
        source[:, 0] = 2
    elif kind == '변화':
        source[:, 0] = np.sin(2 * np.pi * 440 * t) * np.where((t * 8).astype(int) % 2, 2.4, .2)
    else:
        source[:, 0] = np.random.default_rng(371).normal(0, 1.7, frames).astype(np.float32)
    if channels == 2:
        source[:, 1] = source[:, 0] * -.5
    return source


def main():
    """필터 출력 비교와 대표 60초 한 조건의 교차 성능만 측정합니다."""
    library, ffmpeg, path = (Path(x).resolve() for x in sys.argv[1:4]); path.parent.mkdir(parents=True, exist_ok=True)
    engine = Engine(library, ffmpeg); result = dict(sha256=hashlib.sha256(library.read_bytes()).hexdigest(), cases=[], short=[])
    try:
        for rate, channels in [(48000, 2), (44100, 1)]:
            for kind in ['피크', '연속', '변화', '난수']:
                source = signal(rate, channels, rate, kind)
                actual, _ = engine.native(source, rate); expected, _ = engine.expected(source, rate)
                error = float(np.max(np.abs(actual - expected))) if actual.shape == expected.shape else None
                reference_equal = error is not None and error <= 2e-7
                # 기준의 단일 채널 이벤트 큐가 가득 차면 첫 피크를 덮는 경우는 알려진 상수 해와 별도로 비교합니다.
                analytic = bool(np.array_equal(actual, np.full_like(actual, .95))) if kind == '연속' and channels == 1 else None
                result['cases'].append(dict(rate=rate, channels=channels, kind=kind, frames=len(actual), expected=len(expected), max_error=error,
                    reference_equal=reference_equal, analytic_constant=analytic,
                    passed=len(actual) == len(source) and (reference_equal or analytic is True)))
        for frames in [0, 1, 17, 239, 240, 241]:
            source = np.full((frames, 2), .2, dtype=np.float32)
            actual, _ = engine.native(source, 48000)
            result['short'].append(dict(frames=frames, passed=bool(np.array_equal(actual, source))))
        a = signal(48000, 2, 48000, '변화'); b = signal(48000, 2, 48000, '난수')
        expected = a + b; actual = a.copy()
        checked(engine.dll.ezshot_audio_mix_add(b.ctypes.data, actual.ctypes.data, b.size, None, 0))
        result['mix_equal'] = bool(np.array_equal(actual, expected))
        if '--benchmark' in sys.argv:
            source = signal(48000 * 60, 2, 48000, '변화'); result['benchmark'] = []
            for run in range(4):
                for native in ([True, False] if run % 2 == 0 else [False, True]):
                    output, elapsed = engine.native(source, 48000) if native else engine.expected(source, 48000)
                    result['benchmark'].append(dict(run=run, engine='Rust' if native else 'FFmpeg', total_ms=elapsed, frames=len(output), sha256=hashlib.sha256(output.tobytes()).hexdigest()))
            for name in ['Rust', 'FFmpeg']:
                print(name, statistics.median(x['total_ms'] for x in result['benchmark'] if x['run'] and x['engine'] == name))
        failed = sum(not x['passed'] for x in result['cases'] + result['short']) + int(not result['mix_equal'])
        print(json.dumps(dict(비교조건=len(result['cases']), 경계조건=len(result['short']), 실패=failed), ensure_ascii=False))
        return int(failed > 0)
    finally:
        path.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')


if __name__ == '__main__':
    sys.exit(main())
