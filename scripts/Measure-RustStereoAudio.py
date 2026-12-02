import ctypes as c
import hashlib
import importlib.util
import json
from pathlib import Path
import statistics
import subprocess
import sys
import time
import numpy as np

spec = importlib.util.spec_from_file_location('resampler_reference', Path(__file__).with_name('Measure-RustAudioResampler.py'))
reference = importlib.util.module_from_spec(spec)
spec.loader.exec_module(reference)
Progress = reference.Progress

LAYOUTS = [('mono',4),('stereo',3),('2.1',11),('3.0',7),('3.0(back)',259),('4.0',263),('quad',51),('quad(side)',1539),
    ('3.1',15),('5.0',55),('5.0(side)',1543),('4.1',271),('5.1',63),('5.1(side)',1551),('6.0',1799),('6.0(front)',1731),
    ('hexagonal',311),('6.1',1807),('6.1(back)',319),('6.1(front)',1739),('7.0',1591),('7.0(front)',1735),('7.1',1599),
    ('7.1(wide)',255),('7.1(wide-side)',1743),('octagonal',1847),('cube',184371),('top-stereo',20483),('all-windows',262143)]
LAYOUTS += [(f'단일 위치 {bit}',1<<bit) for bit in range(18) if bit!=2]
LAYOUTS += [('센터와 위쪽 후방 좌측',0x8004),('센터와 위쪽 후방 우측',0x20004)]


class Engine:
    """스테레오 변환·WAV 기록 ABI를 독립 기준 도구와 비교합니다."""

    def __init__(self, library, ffmpeg):
        """실행 파일과 라이브러리의 절대 경로 및 인자 형식을 고정합니다."""
        self.dll, self.ffmpeg = c.CDLL(str(library)), str(ffmpeg)
        self.dll.ezshot_stereo_create.argtypes = [c.c_uint32]*4 + [c.POINTER(c.c_void_p)]
        self.dll.ezshot_stereo_process.argtypes = [c.c_void_p,c.c_void_p,c.c_size_t,c.c_void_p,c.c_size_t,c.c_uint32,c.POINTER(Progress),c.c_void_p,c.c_size_t]
        self.dll.ezshot_stereo_destroy.argtypes = [c.c_void_p]
        self.dll.ezshot_pcm_wave_create.argtypes = [c.c_wchar_p,c.c_size_t]+[c.c_uint32]*4+[c.POINTER(c.c_void_p),c.c_void_p,c.c_size_t]
        self.dll.ezshot_pcm_wave_write.argtypes = [c.c_void_p,c.c_void_p,c.c_size_t,c.c_void_p,c.c_size_t]
        self.dll.ezshot_pcm_wave_finish.argtypes = [c.c_void_p,c.POINTER(c.c_uint64),c.c_void_p,c.c_size_t]
        self.dll.ezshot_pcm_wave_destroy.argtypes = [c.c_void_p]

    def native(self, source, rate, target, mask, chunk=4096, output_chunk=4096):
        """부분 입력 소비와 잔여 출력을 추적하고 준비·첫 결과·전체 시간을 분리합니다."""
        start=time.perf_counter_ns();handle=c.c_void_p()
        checked(self.dll.ezshot_stereo_create(rate,target,source.shape[1],mask,c.byref(handle)))
        prepared=time.perf_counter_ns();parts=[];offset=0;first=None
        output=np.empty((output_chunk,2),dtype=np.float32)
        try:
            while True:
                end=min(len(source),offset+chunk);progress=Progress()
                checked(self.dll.ezshot_stereo_process(handle,source.ctypes.data+offset*source.shape[1]*4,(end-offset)*source.shape[1],
                    output.ctypes.data,output.size,end==len(source),c.byref(progress),None,0))
                offset+=progress.consumed
                if progress.produced:
                    if first is None:first=(time.perf_counter_ns()-start)/1e6
                    parts.append(output[:progress.produced].copy())
                if progress.finished:break
                if not (progress.consumed or progress.produced):raise RuntimeError('변환 진행 중단')
            if offset!=len(source):raise RuntimeError('입력 소비 수 불일치')
        finally:checked(self.dll.ezshot_stereo_destroy(handle))
        result=np.concatenate(parts) if parts else np.empty((0,2),dtype=np.float32)
        return result,dict(total_ms=(time.perf_counter_ns()-start)/1e6,prepare_ms=(prepared-start)/1e6,first_ms=first)

    def run(self, arguments, source=None):
        """기준 도구는 숨김 프로세스로 실행하고 오류가 나면 비교를 실패시킵니다."""
        process=subprocess.run([self.ffmpeg,'-hide_banner','-v','error','-nostdin']+arguments,input=None if source is None else source.tobytes(),
            capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=60)
        if process.returncode:raise RuntimeError(process.stderr.decode('utf-8',errors='replace'))
        return process.stdout

    def expected(self, source, rate, target, mask):
        """제품에서 사용 중인 실수 스테레오 필터의 출력값을 읽습니다."""
        start=time.perf_counter_ns();layout=['-channel_layout',hex(mask)] if mask else []
        data=self.run(['-f','f32le','-ar',str(rate),'-ac',str(source.shape[1])]+layout+['-i','pipe:0','-af',
            f'aresample={target},aformat=sample_fmts=fltp:channel_layouts=stereo','-c:a','pcm_f32le','-f','f32le','pipe:1'],source)
        return np.frombuffer(data,dtype=np.float32).reshape(-1,2),dict(total_ms=(time.perf_counter_ns()-start)/1e6)

    def wave(self, source, path, bits, rate=48000, mask=3, chunk=4096):
        """새 임시 WAV를 기록하고 길이 확정 뒤 핸들을 닫습니다."""
        start=time.perf_counter_ns();handle=c.c_void_p();count=c.c_uint64()
        checked(self.dll.ezshot_pcm_wave_create(str(path),len(str(path)),rate,source.shape[1],mask,bits,c.byref(handle),None,0))
        try:
            for offset in range(0,len(source),chunk):
                frames=min(chunk,len(source)-offset)
                checked(self.dll.ezshot_pcm_wave_write(handle,source.ctypes.data+offset*source.shape[1]*4,frames*source.shape[1],None,0))
            checked(self.dll.ezshot_pcm_wave_finish(handle,c.byref(count),None,0))
        finally:checked(self.dll.ezshot_pcm_wave_destroy(handle))
        if count.value!=len(source):raise RuntimeError('WAV 길이 불일치')
        return dict(total_ms=(time.perf_counter_ns()-start)/1e6,bytes=path.stat().st_size,frames=count.value)


def checked(status):
    """오류를 정상 결과로 숨기지 않고 즉시 검사를 중단합니다."""
    if status:raise RuntimeError(f'Rust 처리 오류: {status:#x}')


def main():
    """채널 배치·표본률·짧은 구간·양자화·파일 읽기와 교차 성능을 검사합니다."""
    library,ffmpeg,output=(Path(x).resolve() for x in sys.argv[1:4]);output.parent.mkdir(parents=True,exist_ok=True)
    engine=Engine(library,ffmpeg);result=dict(library=str(library),sha256=hashlib.sha256(library.read_bytes()).hexdigest(),cases=[],waves=[])
    try:
        for name,mask in LAYOUTS:
            channels=mask.bit_count()
            for rate in [44100,48000,96000]:
                source=reference.signal(rate,channels)
                actual,_=engine.native(source,rate,48000,mask)
                expected,_=engine.expected(source,rate,48000,mask)
                result['cases'].append(dict(name=name,mask=mask,rate=rate,comparison=reference.compare(expected,actual)))
        for channels in range(1,9):
            source=reference.signal(48000,channels)
            actual,_=engine.native(source,48000,48000,0);expected,_=engine.expected(source,48000,48000,0)
            result['cases'].append(dict(name='배치 미지정',channels=channels,comparison=reference.compare(expected,actual)))
        for channels,mask in [(1,4),(6,63)]:
            for frames in [0,1,16,31,33,70]:
                source=reference.signal(44100,channels,frames)
                actual,_=engine.native(source,44100,48000,mask,3,2);expected,_=engine.expected(source,44100,48000,mask)
                result['cases'].append(dict(channels=channels,short_frames=frames,comparison=reference.compare(expected,actual)))
        values=np.arange(-32768,32768,dtype=np.float32)+np.float32(.5)
        values=np.concatenate([values/32768,np.nextafter(values,-np.inf)/32768,np.nextafter(values,np.inf)/32768,
            np.array([-2.,-1.,-0.,0.,1.,2.],dtype=np.float32)])
        for bits in [16,32]:
            source=values.reshape(-1,2);path=output.parent/f'quantization-{bits}.wav'
            if path.exists():path.unlink()
            timing=engine.wave(source,path,bits,chunk=7)
            fmt='s16le' if bits==16 else 'f32le';codec='pcm_'+fmt
            actual=engine.run(['-i',str(path),'-c:a',codec,'-f',fmt,'pipe:1'])
            expected=engine.run(['-f','f32le','-ar','48000','-ac','2','-i','pipe:0','-c:a',codec,'-f',fmt,'pipe:1'],source)
            result['waves'].append(dict(bits=bits,passed=actual==expected,samples=source.size,sha256=hashlib.sha256(actual).hexdigest(),**timing))
        if '--benchmark' in sys.argv:
            source=reference.signal(44100,6,44100*60);rows=[];digests={};rendered={}
            for run in range(7):
                for native in ([False,True] if run%2==0 else [True,False]):
                    samples,timing=engine.native(source,44100,48000,63) if native else engine.expected(source,44100,48000,63)
                    digest=hashlib.sha256(samples.tobytes()).hexdigest()
                    if native in digests and digest!=digests[native]:raise RuntimeError('반복 결과 불일치')
                    digests[native]=digest;rendered[native]=samples;rows.append(dict(run=run,engine='Rust' if native else 'FFmpeg',**timing))
            result['benchmark']=rows;result['benchmark_comparison']=reference.compare(rendered[False],rendered[True])
            # 파일 저장 시간에는 버퍼 배출까지 포함하고 비교용 디코딩 시간은 제외합니다.
            result['wave_benchmark']=[]
            stereo=rendered[True]
            for bits in [16,32]:
                golden=stereo.tobytes() if bits==32 else np.clip(np.rint(np.clip(stereo,-1,1)*32768),-32768,32767).astype('<i2').tobytes()
                for run in range(7):
                    for native in ([False,True] if run%2==0 else [True,False]):
                        path=output.parent/f'benchmark-wave-{bits}-{int(native)}.wav'
                        if path.exists():path.unlink()
                        if native:timing=engine.wave(stereo,path,bits)
                        else:
                            start=time.perf_counter_ns()
                            engine.run(['-f','f32le','-ar','48000','-ac','2','-i','pipe:0','-c:a',
                                'pcm_s16le' if bits==16 else 'pcm_f32le','-rf64','auto',str(path)],stereo)
                            timing=dict(total_ms=(time.perf_counter_ns()-start)/1e6,bytes=path.stat().st_size,frames=len(stereo))
                        fmt='s16le' if bits==16 else 'f32le'
                        decoded=engine.run(['-i',str(path),'-c:a','pcm_'+fmt,'-f',fmt,'pipe:1'])
                        if decoded!=golden:raise RuntimeError('파일 성능 검사의 전체 표본 불일치')
                        result['wave_benchmark'].append(dict(run=run,bits=bits,engine='Rust' if native else 'FFmpeg',sha256=hashlib.sha256(decoded).hexdigest(),**timing))
        failed=sum(not x['comparison']['passed'] for x in result['cases'])+sum(not x['passed'] for x in result['waves'])
        if 'benchmark_comparison' in result:failed+=not result['benchmark_comparison']['passed']
        print(json.dumps(dict(채널조건=len(result['cases']),파일조건=len(result['waves']),실패=failed),ensure_ascii=False))
        if 'benchmark' in result:
            for name in ['Rust','FFmpeg']:print(name,statistics.median(x['total_ms'] for x in result['benchmark'] if x['run'] and x['engine']==name))
        return int(failed>0)
    finally:output.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')


if __name__=='__main__':sys.exit(main())
