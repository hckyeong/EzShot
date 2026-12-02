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
    _fields_=[('consumed',c.c_size_t),('produced',c.c_size_t),('finished',c.c_uint32),('reserved',c.c_uint32)]


class Engine:
    """Rust WSOLA와 기존 배속 필터의 길이·음높이·시간 및 성능을 비교합니다."""

    def __init__(self,library,ffmpeg):
        """이번 빌드의 고정 C ABI와 기준 실행 파일을 설정합니다."""
        self.dll=c.CDLL(str(library));self.ffmpeg=str(ffmpeg)
        self.dll.ezshot_tempo_create.argtypes=[c.c_uint32,c.c_uint32,c.c_double,c.POINTER(c.c_void_p)]
        self.dll.ezshot_tempo_process.argtypes=[c.c_void_p,c.c_void_p,c.c_size_t,c.c_void_p,c.c_size_t,c.c_uint32,c.POINTER(Progress),c.c_void_p,c.c_size_t]
        self.dll.ezshot_tempo_destroy.argtypes=[c.c_void_p]

    def native(self,source,speed,rate=48000):
        """입력을 작은 블록으로 공급하고 처리기가 소비한 위치부터 계속합니다."""
        channels=source.shape[1];handle=c.c_void_p();start=time.perf_counter_ns()
        checked(self.dll.ezshot_tempo_create(rate,channels,speed,c.byref(handle)));prepared=time.perf_counter_ns()
        output=np.empty((4096,channels),dtype=np.float32);parts=[];offset=0;first=None
        try:
            while True:
                end=min(len(source),offset+4096);p=Progress()
                checked(self.dll.ezshot_tempo_process(handle,source.ctypes.data+offset*channels*4,(end-offset)*channels,
                    output.ctypes.data,output.size,end==len(source),c.byref(p),None,0))
                offset+=p.consumed
                if p.produced:
                    if first is None:first=(time.perf_counter_ns()-start)/1e6
                    parts.append(output[:p.produced].copy())
                if p.finished:break
                if not (p.consumed or p.produced):raise RuntimeError('배속 처리 진행 중단')
            if offset!=len(source):raise RuntimeError('소비한 원본 길이 불일치')
        finally:checked(self.dll.ezshot_tempo_destroy(handle))
        result=np.concatenate(parts) if parts else np.empty((0,channels),dtype=np.float32)
        return result,dict(total_ms=(time.perf_counter_ns()-start)/1e6,prepare_ms=(prepared-start)/1e6,first_ms=first)

    def expected(self,source,speed,rate=48000):
        """제품과 같은 단계별 배속·최종 표본 길이 필터를 숨김 실행합니다."""
        start=time.perf_counter_ns();factors=[];remaining=speed
        while remaining>2:factors.append(2);remaining/=2
        while remaining<.5:factors.append(.5);remaining*=2
        if speed!=1:factors.append(remaining)
        filters=[f'atempo={factor:.9f}' for factor in factors]
        filters += ['apad',f'atrim=end_sample={int(len(source)/speed+.5)}']
        p=subprocess.run([self.ffmpeg,'-hide_banner','-v','error','-nostdin','-f','f32le','-ar',str(rate),'-ac',str(source.shape[1]),
            '-i','pipe:0','-af',','.join(filters),'-c:a','pcm_f32le','-f','f32le','pipe:1'],input=source.tobytes(),capture_output=True,
            creationflags=subprocess.CREATE_NO_WINDOW,timeout=60)
        if p.returncode:raise RuntimeError(p.stderr.decode('utf-8',errors='replace'))
        return np.frombuffer(p.stdout,dtype=np.float32).reshape(-1,source.shape[1]),dict(total_ms=(time.perf_counter_ns()-start)/1e6)


def checked(status):
    """실패 상태를 빈 결과나 무음으로 바꾸지 않습니다."""
    if status:raise RuntimeError(f'Rust 배속 오류: {status:#x}')


def tone(rate,seconds,onset=2):
    """소리 시작 시각과 반대 위상 채널이 알려진 정현파를 생성합니다."""
    t=np.arange(int(rate*seconds),dtype=np.float64)/rate
    left=np.asarray(np.where(t>=onset,.5*np.sin(2*np.pi*440*t),0),dtype=np.float32)
    return np.column_stack([left,-left])


def metrics(samples,speed,rate=48000):
    """소리 시작점·안정 구간 음높이·위상 및 유한성을 독립적으로 계산합니다."""
    left=samples[:,0];indices=np.flatnonzero(np.abs(left)>.03);onset=float(indices[0]/rate) if len(indices) else None
    begin=int((2/speed+.12)*rate);end=int((4/speed-.08)*rate);a=left[begin:end]
    crossings=np.flatnonzero((a[:-1]<=0)&(a[1:]>0))
    positions=crossings-a[crossings]/(a[crossings+1]-a[crossings])
    frequency=float((len(positions)-1)*rate/(positions[-1]-positions[0]))
    phase=float(np.max(np.abs(samples[:,0]+samples[:,1])))
    return dict(onset=onset,onset_error=abs(onset-2/speed) if onset is not None else None,frequency=frequency,phase_error=phase,
        peak=float(np.max(np.abs(samples))),finite=bool(np.isfinite(samples).all()),
        passed=bool(onset is not None and abs(onset-2/speed)<=1/30+.020 and abs(frequency-440)<=4.4 and phase<1e-6 and np.isfinite(samples).all()))


def main():
    """대표 단일·다단계 배속과 짧은 경계 및 한 조건의 교차 성능만 확인합니다."""
    library,ffmpeg,output=(Path(x).resolve() for x in sys.argv[1:4]);output.parent.mkdir(parents=True,exist_ok=True)
    engine=Engine(library,ffmpeg);result=dict(sha256=hashlib.sha256(library.read_bytes()).hexdigest(),cases=[],short=[])
    try:
        source=tone(48000,4)
        for speed in [.3,.5,.6,1,1.37,2,4]:
            native,_=engine.native(source,speed);expected,_=engine.expected(source,speed)
            result['cases'].append(dict(speed=speed,native_frames=len(native),expected_frames=len(expected),native=metrics(native,speed),reference=metrics(expected,speed)))
        for frames in [0,1,31,1023,2048]:
            for speed in [.5,2,4]:
                actual,_=engine.native(np.ones((frames,2),dtype=np.float32)*.25,speed)
                result['short'].append(dict(frames=frames,speed=speed,actual_frames=len(actual),passed=len(actual)==int(frames/speed+.5) and np.isfinite(actual).all().item()))
        if '--benchmark' in sys.argv:
            source=tone(48000,60,0);result['benchmark']=[];digests={}
            for run in range(4):
                for native in ([False,True] if run%2==0 else [True,False]):
                    samples,timing=engine.native(source,1.37) if native else engine.expected(source,1.37)
                    digest=hashlib.sha256(samples.tobytes()).hexdigest()
                    if native in digests and digests[native]!=digest:raise RuntimeError('같은 배속의 반복 표본 불일치')
                    digests[native]=digest
                    result['benchmark'].append(dict(run=run,engine='Rust' if native else 'FFmpeg',frames=len(samples),sha256=digest,**timing))
            for name in ['Rust','FFmpeg']:print(name,statistics.median(x['total_ms'] for x in result['benchmark'] if x['run'] and x['engine']==name))
        failed=sum(not x['native']['passed'] or x['native_frames']!=x['expected_frames'] for x in result['cases'])+sum(not x['passed'] for x in result['short'])
        print(json.dumps(dict(배속조건=len(result['cases']),경계조건=len(result['short']),실패=failed),ensure_ascii=False));return int(failed>0)
    finally:output.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')


if __name__=='__main__':sys.exit(main())
