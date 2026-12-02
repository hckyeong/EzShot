import ctypes as c
import hashlib
import json
from pathlib import Path
import statistics
import struct
import subprocess
import sys
import tempfile
import time
import wave
import numpy as np


class Clip(c.Structure):
    _fields_ = [('path', c.c_wchar_p), ('length', c.c_size_t), ('source_in', c.c_int64), ('source_out', c.c_int64),
        ('offset', c.c_int64), ('start', c.c_int64), ('end', c.c_int64), ('speed', c.c_double)]


def run(ffmpeg, args):
    """기존 제품의 기준 명령만 숨김 실행하며 실패를 그대로 반환합니다."""
    p = subprocess.run([str(ffmpeg), '-hide_banner', '-v', 'error', '-nostdin', '-y'] + args,
        capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, timeout=90)
    if p.returncode:
        raise RuntimeError(p.stderr.decode('utf-8', errors='replace'))


def read_pcm(path):
    """두 엔진의 헤더 차이를 제외하고 실제 PCM16 표본만 비교합니다."""
    with path.open('rb') as f:
        header = f.read(12)
        if header[:4] != b'RIFF' or header[8:] != b'WAVE':
            raise RuntimeError('비교 파일의 RIFF 형식 불일치')
        while True:
            chunk = f.read(8)
            if len(chunk) != 8:
                raise RuntimeError('PCM 데이터 없음')
            size = struct.unpack_from('<I', chunk, 4)[0]
            if chunk[:4] == b'data':
                return np.frombuffer(f.read(size), dtype='<i2').reshape(-1, 2)
            f.seek(size + (size & 1), 1)


def reference(ffmpeg, path, output, speed):
    """네 소스 중간 합산·최종 제한·완료 확인까지 기존 제품 경로를 재현합니다."""
    intermediate = output.with_suffix('.float.wav'); args = []; graph = []; labels = []
    for index in range(4):
        length = 15 * speed
        args += ['-ss', str(index * .25), '-t', str(length), '-i', str(path)]
        text = f'[{index}:a:0]asetpts=PTS-STARTPTS,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,apad,atrim=duration={length},asetpts=N/SR/TB,'
        if speed != 1:
            text += f'atempo={speed},'
        text += f'apad,atrim=end_sample=720000,asetpts=N/SR/TB[sped{index}]'
        graph.append(text)
        if index:
            graph += [f'anullsrc=r=48000:cl=stereo,atrim=end_sample={index*720000},asetpts=N/SR/TB[silence{index}]',
                f'[silence{index}][sped{index}]concat=n=2:v=0:a=1,apad,asetpts=N/SR/TB,atrim=end_sample=2880000[a{index}]']
        else:
            graph += ['[sped0]apad,asetpts=N/SR/TB,atrim=end_sample=2880000[a0]']
        labels.append(f'[a{index}]')
    graph += [''.join(labels) + 'amix=inputs=4:normalize=0:duration=longest:dropout_transition=0,asetpts=N/SR/TB,atrim=duration=60[mix]']
    start = time.perf_counter_ns()
    run(ffmpeg, args + ['-filter_complex', ';'.join(graph), '-map', '[mix]', '-vn', '-c:a', 'pcm_f32le', '-ar', '48000', '-ac', '2', str(intermediate)])
    run(ffmpeg, ['-i', str(intermediate), '-map', '0:a:0', '-af', 'alimiter=limit=.95:level=false:latency=true,apad,atrim=duration=60',
        '-c:a', 'pcm_s16le', '-ar', '48000', '-ac', '2', '-rf64', 'auto', str(output)])
    run(ffmpeg, ['-xerror', '-i', str(output), '-map', '0:a:0', '-t', '0.05', '-f', 'null', '-'])
    return (time.perf_counter_ns() - start) / 1e6


def native(dll, path, output, speed):
    """실제 제품에서 호출하는 하나의 오디오 합성 API를 측정합니다."""
    clips = (Clip * 4)()
    for index in range(4):
        clips[index] = Clip(str(path), len(str(path)), int(index * .25 * 10_000_000), int((index * .25 + 15 * speed) * 10_000_000),
            0, index * 150_000_000, (index + 1) * 150_000_000, speed)
    start = time.perf_counter_ns()
    status = dll.ezshot_audio_composition_render(clips, 4, 600_000_000, str(output), len(str(output)), None, 0)
    if status:
        raise RuntimeError(f'오디오 합성 실패: {status:#x}')
    return (time.perf_counter_ns() - start) / 1e6


def main():
    """44.1kHz 네 클립을 60초로 합성하는 원속도·배속 두 조건만 비교합니다."""
    library, ffmpeg, result_path = (Path(x).resolve() for x in sys.argv[1:4]); result_path.parent.mkdir(parents=True, exist_ok=True)
    dll = c.CDLL(str(library)); dll.ezshot_audio_composition_render.argtypes = [c.POINTER(Clip), c.c_size_t, c.c_int64, c.c_wchar_p, c.c_size_t, c.c_void_p, c.c_size_t]
    result = dict(sha256=hashlib.sha256(library.read_bytes()).hexdigest(), cases=[])
    try:
        with tempfile.TemporaryDirectory(prefix='composition-', dir=result_path.parent) as folder:
            folder = Path(folder); source = folder / 'source.wav'
            t = np.arange(44100 * 28, dtype=np.float64) / 44100
            values = np.asarray(np.sin(2 * np.pi * 440 * t) * 3276, dtype='<i2')
            stereo = np.column_stack([values, -values])
            with wave.open(str(source), 'wb') as f:
                f.setnchannels(2); f.setsampwidth(2); f.setframerate(44100); f.writeframes(stereo.tobytes())
            for speed in [1, 1.37]:
                case = dict(speed=speed, runs=[]); outputs = {}
                for iteration in range(4):
                    for use_native in ([True, False] if iteration % 2 == 0 else [False, True]):
                        output = folder / f'{speed}-{iteration}-{use_native}.wav'
                        elapsed = native(dll, source, output, speed) if use_native else reference(ffmpeg, source, output, speed)
                        samples = read_pcm(output); outputs[use_native] = samples
                        case['runs'].append(dict(run=iteration, engine='Rust' if use_native else 'FFmpeg', milliseconds=elapsed,
                            frames=len(samples), sha256=hashlib.sha256(samples.tobytes()).hexdigest()))
                actual, expected = outputs[True], outputs[False]
                case['max_sample_difference'] = int(np.max(np.abs(actual.astype(np.int32) - expected.astype(np.int32))))
                case['length_equal'] = len(actual) == len(expected) == 2_880_000
                case['passed'] = case['length_equal'] and (speed != 1 or case['max_sample_difference'] <= 1)
                result['cases'].append(case)
                timings = {name: statistics.median(x['milliseconds'] for x in case['runs'] if x['run'] and x['engine'] == name) for name in ['Rust', 'FFmpeg']}
                print(json.dumps(dict(배속=speed, 중앙값_ms=timings, 표본최대차이=case['max_sample_difference'], 통과=case['passed']), ensure_ascii=False))
        return int(any(not case['passed'] for case in result['cases']))
    finally:
        result_path.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')


if __name__ == '__main__':
    sys.exit(main())
