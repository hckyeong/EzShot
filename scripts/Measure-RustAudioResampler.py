"""Rust 스트리밍 표본률 변환의 경계·채널·주파수·성능을 독립 기준과 비교합니다."""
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


class Engine:
    """호출 중에만 NumPy 버퍼를 빌려 네이티브 필터를 측정합니다."""

    def __init__(self, library, ffmpeg):
        """정확한 DLL·기준 도구를 고정하고 호출 규약을 지정합니다."""
        self.library, self.ffmpeg = library, ffmpeg
        self.dll = c.CDLL(str(library))
        self.dll.ezshot_resampler_create.argtypes = [c.c_uint32, c.c_uint32, c.c_uint32, c.POINTER(c.c_void_p)]
        self.dll.ezshot_resampler_process.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t, c.c_void_p, c.c_size_t, c.c_uint32, c.POINTER(Progress), c.c_void_p, c.c_size_t]
        self.dll.ezshot_resampler_destroy.argtypes = [c.c_void_p]

    def native(self, source, rate, target, chunk=4096, output_chunk=4096):
        """같은 핸들로 작은 입력과 출력을 순환하고 마지막 잔여 표본까지 가져옵니다."""
        channels = source.shape[1]
        handle = c.c_void_p()
        start = time.perf_counter_ns()
        status = self.dll.ezshot_resampler_create(rate, target, channels, c.byref(handle))
        if status:
            raise RuntimeError(('생성 오류', status))
        prepared = time.perf_counter_ns()
        parts, offset, first = [], 0, None
        output = np.empty((output_chunk, channels), dtype=np.float32)
        try:
            while True:
                end = min(len(source), offset + chunk)
                progress = Progress()
                status = self.dll.ezshot_resampler_process(handle, source.ctypes.data + offset * channels * 4, (end - offset) * channels,
                    output.ctypes.data, output.size, end == len(source), c.byref(progress), None, 0)
                if status:
                    raise RuntimeError(('변환 오류', status, rate, target, offset))
                offset += progress.consumed
                if progress.produced:
                    if first is None:
                        first = (time.perf_counter_ns() - start) / 1e6
                    parts.append(output[:progress.produced].copy())
                if progress.finished:
                    break
                if not (progress.consumed or progress.produced):
                    raise RuntimeError('변환 진행이 중단됐습니다.')
            if offset != len(source):
                raise RuntimeError('입력 표본을 모두 소비하지 않았습니다.')
        finally:
            self.dll.ezshot_resampler_destroy(handle)
        result = np.concatenate(parts) if parts else np.empty((0, channels), dtype=np.float32)
        return result, dict(total_ms=(time.perf_counter_ns() - start) / 1e6, prepare_ms=(prepared-start) / 1e6, first_ms=first)

    def reference(self, source, rate, target):
        """FFmpeg 기본 sinc 변환을 숨김 프로세스에서 실행하고 같은 실수 형식으로 받습니다."""
        start = time.perf_counter_ns()
        process = subprocess.run([str(self.ffmpeg), '-hide_banner', '-loglevel', 'error', '-nostdin', '-f', 'f32le', '-ar', str(rate),
            '-ac', str(source.shape[1]), '-i', 'pipe:0', '-af', f'aresample={target}:osf=fltp', '-c:a', 'pcm_f32le', '-f', 'f32le', 'pipe:1'],
            input=source.tobytes(), capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=30)
        if process.returncode:
            raise RuntimeError(process.stderr.decode('utf-8', errors='replace'))
        return np.frombuffer(process.stdout, dtype=np.float32).reshape(-1, source.shape[1]), dict(total_ms=(time.perf_counter_ns()-start)/1e6)


def signal(rate, channels, frames=None):
    """고정 난수·음·처음과 끝 충격을 섞어 경계와 실제 저역 필터를 검사합니다."""
    frames = frames if frames is not None else rate // 3 + 17
    ticks = np.arange(frames, dtype=np.float64) / rate
    noise = np.random.default_rng(103).uniform(-0.2, 0.2, (frames, channels))
    source = np.asarray(noise + 0.2*np.sin(2*np.pi*ticks[:, None]*(997+np.arange(channels)*53)) + 0.031, dtype=np.float32)
    if frames:
        source[0] = 0.85
        source[-1] = -0.65
    return source


def compare(expected, actual):
    """길이·최대 절대 오차·제곱평균 오차를 전체와 내부 구간으로 구분합니다."""
    count = min(len(expected), len(actual))
    difference = expected[:count].astype(np.float64)-actual[:count]
    interior = difference[512:-512] if count>1024 else difference
    return dict(expected_frames=len(expected), actual_frames=len(actual), maximum=float(np.max(np.abs(difference))) if difference.size else 0,
        rms=float(np.sqrt(np.mean(difference**2))) if difference.size else 0,
        interior_maximum=float(np.max(np.abs(interior))) if interior.size else 0,
        passed=bool(len(expected)==len(actual) and (not difference.size or np.max(np.abs(difference))<=0.0001)))


def main():
    """대표 표본률과 채널·짧은 구간을 검증하고 선택적으로 교차 성능을 기록합니다."""
    library, ffmpeg, output = (Path(value).resolve() for value in sys.argv[1:4])
    engine = Engine(library, ffmpeg)
    results = dict(library=str(library), sha256=hashlib.sha256(library.read_bytes()).hexdigest(), cases=[])
    try:
        rates = [(rate, 48000) for rate in [8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 192000, 48001]]
        rates += [(48000, rate) for rate in [8000, 11025, 16000, 44100, 96000]]
        for rate, target in rates:
            for channels in [1, 2, 6]:
                source=signal(rate,channels)
                expected, reference_time=engine.reference(source,rate,target)
                actual, native_time=engine.native(source,rate,target)
                results['cases'].append(dict(rate=rate,target=target,channels=channels,comparison=compare(expected,actual),native=native_time,reference=reference_time))
        for frames in [0,1,2,7,16,31,32,33,70]:
            source=signal(44100,2,frames)
            expected,_=engine.reference(source,44100,48000)
            actual,_=engine.native(source,44100,48000,3,2)
            results['cases'].append(dict(rate=44100,target=48000,channels=2,short_frames=frames,comparison=compare(expected,actual)))
        if '--benchmark' in sys.argv:
            source=signal(44100,2,44100*60)
            measurements=[];digests={};rendered={}
            for run in range(7):
                for native in ([False,True] if run%2==0 else [True,False]):
                    samples,elapsed=engine.native(source,44100,48000) if native else engine.reference(source,44100,48000)
                    digest=hashlib.sha256(samples.tobytes()).hexdigest()
                    if native in digests and digests[native]!=digest:
                        raise RuntimeError('같은 엔진의 반복 변환 결과가 달라졌습니다.')
                    digests[native]=digest;rendered[native]=samples
                    measurements.append(dict(run=run,engine='Rust' if native else 'FFmpeg',sha256=digest,frames=len(samples),**elapsed))
            results['benchmark']=measurements
            results['benchmark_comparison']=compare(rendered[False],rendered[True])
        failures=sum(not row['comparison']['passed'] for row in results['cases'])
        if 'benchmark_comparison' in results and not results['benchmark_comparison']['passed']:
            failures+=1
        print(json.dumps(dict(조건=len(results['cases']),실패=failures),ensure_ascii=False))
        return int(failures>0)
    finally:
        output.parent.mkdir(parents=True,exist_ok=True)
        output.write_text(json.dumps(results,indent=2,ensure_ascii=False),encoding='utf-8')


if __name__=='__main__':
    sys.exit(main())
