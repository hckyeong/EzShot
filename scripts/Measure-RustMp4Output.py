import ctypes as c
import hashlib
import json
from pathlib import Path
import statistics
import subprocess
import sys
import tempfile
import time
import numpy as np
import psutil


class Settings(c.Structure):
    _fields_ = [('width', c.c_uint), ('height', c.c_uint), ('num', c.c_uint),
        ('den', c.c_uint), ('bitrate', c.c_uint), ('reserved', c.c_uint), ('frames', c.c_uint64)]


def check(status):
    """네이티브 저장 오류를 숨기지 않고 측정을 중단합니다."""
    if status:
        raise RuntimeError(f'MP4 저장 실패: {status & 0xffffffff:#x}')


def native(dll, output, frame, count):
    """한 출력에 인코더를 한 번 열고 색 변환·인코딩·인덱스 이동 시간을 함께 측정합니다."""
    height, width, _ = frame.shape
    settings = Settings(width, height, 30, 1, 8_000_000, 0, count)
    handle = c.c_void_p(); process = psutil.Process(); before = process.memory_info().rss; maximum = before
    start = time.perf_counter_ns()
    check(dll.ezshot_mp4_open(settings, str(output), len(str(output)), None, 0, None, 0, c.byref(handle)))
    ready = time.perf_counter_ns()
    try:
        for index in range(count):
            frame[:32, :, 1] = index % 256
            check(dll.ezshot_mp4_write(handle, frame.ctypes.data, frame.nbytes, None, 0))
            maximum = max(maximum, process.memory_info().rss)
        encoded = time.perf_counter_ns()
        check(dll.ezshot_mp4_finish(handle, None, 0))
    finally:
        check(dll.ezshot_mp4_close(handle))
    end = time.perf_counter_ns()
    return dict(total_ms=(end-start)/1e6, open_ms=(ready-start)/1e6, frames_ms=(encoded-ready)/1e6,
        finalize_ms=(end-encoded)/1e6, peak_rss_increase_bytes=maximum-before, bytes=output.stat().st_size)


def reference(ffmpeg, output, frame, count):
    """기존 프록시의 BGRA 표준 입력·H.264 MF·빠른 재생 MP4 저장 명령을 비교합니다."""
    height, width, _ = frame.shape
    args = [str(ffmpeg), '-hide_banner', '-v', 'error', '-nostdin', '-f', 'rawvideo', '-pixel_format', 'bgra',
        '-video_size', f'{width}x{height}', '-framerate', '30/1', '-i', 'pipe:0', '-map', '0:v:0',
        '-c:v', 'h264_mf', '-b:v', '8000000', '-pix_fmt', 'yuv420p', '-an', '-frames:v', str(count),
        '-t', str(count/30), '-movflags', '+faststart', str(output)]
    start = time.perf_counter_ns(); maximum = 0
    with tempfile.TemporaryFile() as errors:
        process = subprocess.Popen(args, stdin=subprocess.PIPE, stderr=errors, stdout=subprocess.DEVNULL,
            creationflags=subprocess.CREATE_NO_WINDOW)
        observed = psutil.Process(process.pid)
        try:
            for index in range(count):
                frame[:32, :, 1] = index % 256
                process.stdin.write(memoryview(frame).cast('B'))
                maximum = max(maximum, observed.memory_info().rss)
            process.stdin.close(); process.wait(timeout=60)
            if process.returncode:
                errors.seek(0); raise RuntimeError(errors.read().decode('utf-8', errors='replace')[:2000])
        finally:
            if process.poll() is None: process.kill(); process.wait()
    return dict(total_ms=(time.perf_counter_ns()-start)/1e6, peak_rss_bytes=maximum, bytes=output.stat().st_size)


def main():
    """1080p 60프레임 한 조건을 교차 측정하고 최초 실행과 이후 중앙값을 구분해 보관합니다."""
    library, ffmpeg, result_file = [Path(x).resolve() for x in sys.argv[1:4]]
    result_file.parent.mkdir(parents=True, exist_ok=True)
    dll = c.CDLL(str(library))
    dll.ezshot_mp4_open.argtypes = [Settings, c.c_wchar_p, c.c_size_t, c.c_wchar_p, c.c_size_t,
        c.c_void_p, c.c_size_t, c.POINTER(c.c_void_p)]
    dll.ezshot_mp4_write.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t, c.c_void_p, c.c_size_t]
    dll.ezshot_mp4_finish.argtypes = [c.c_void_p, c.c_void_p, c.c_size_t]
    dll.ezshot_mp4_close.argtypes = [c.c_void_p]
    frame = np.empty((1080, 1920, 4), dtype=np.uint8)
    yy, xx = np.indices(frame.shape[:2]); frame[:, :, 0] = xx % 256
    frame[:, :, 1] = yy % 256; frame[:, :, 2] = (xx + yy) % 256; frame[:, :, 3] = 255
    result = dict(sha256=hashlib.sha256(library.read_bytes()).hexdigest(), width=1920, height=1080, frames=60,
        fps=30, bitrate=8_000_000, audio=False, excludes='관리 계층의 프레임 복사·오디오 준비·완료 파일 검증', runs=[])
    with tempfile.TemporaryDirectory(prefix='encode-', dir=result_file.parent) as folder:
        for iteration in range(4):
            for name in (['rust', 'ffmpeg'] if iteration % 2 == 0 else ['ffmpeg', 'rust']):
                path = Path(folder) / f'{iteration}-{name}.mp4'
                value = native(dll, path, frame, 60) if name == 'rust' else reference(ffmpeg, path, frame, 60)
                result['runs'].append(dict(iteration=iteration, engine=name, **value))
        result['median_ms'] = {name: statistics.median(x['total_ms'] for x in result['runs']
            if x['engine'] == name and x['iteration'] > 0) for name in ['rust', 'ffmpeg']}
    result_file.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(result, ensure_ascii=False))


if __name__ == '__main__':
    main()
