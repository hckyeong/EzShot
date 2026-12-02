"""AAC의 순차·새 핸들·반복 탐색을 비교하며 제품 통과 기준은 변경하지 않습니다."""
import ctypes as c
import hashlib
import json
from pathlib import Path
import sys
import subprocess
import time
import numpy as np

class Info(c.Structure):
    _fields_=[('rate',c.c_uint32),('channels',c.c_uint32),('mask',c.c_uint32),('reserved',c.c_uint32),('duration',c.c_int64),('total',c.c_int64)]
class Block(c.Structure):
    _fields_=[('start',c.c_int64),('frames',c.c_uint32),('reserved',c.c_uint32)]

def checked(status):
    """실패 상태를 숨기지 않고 진단을 중단합니다."""
    if status: raise RuntimeError(f'네이티브 오류: {status}')

class Reader:
    def __init__(self,dll,path):
        """네이티브 오디오 핸들의 소유권을 획득합니다."""
        self.dll=dll;self.handle=c.c_void_p();self.info=Info();p=str(path.resolve())
        checked(dll.ezshot_audio_open(p,len(p),None,0,c.byref(self.handle),c.byref(self.info)))
    def close(self):
        """전용 작업자가 소유한 디코더와 파일을 반환합니다."""
        checked(self.dll.ezshot_audio_close(self.handle));self.handle=None
    def read(self,target=-1,count=4096):
        """표본 좌표와 실제 반환된 부동소수점 표본을 함께 읽습니다."""
        data=np.empty((count,self.info.channels),dtype=np.float32);b=Block()
        checked(self.dll.ezshot_audio_read(self.handle,target,data.ctypes.data,data.size,None,0,c.byref(b)))
        return b.start,data[:b.frames].copy()
    def all(self):
        """순차 읽기의 좌표 연속성을 검사하고 전체 표본을 모읍니다."""
        chunks=[];position=0
        while True:
            start,data=self.read()
            if start!=position: raise RuntimeError('순차 읽기 위치 불일치')
            if not len(data):break
            chunks.append(data);position+=len(data)
        return np.concatenate(chunks)

def compare(a,b):
    """길이·절대 오차·제곱평균·채널별 에너지를 독립 진단값으로 기록합니다."""
    if a.shape!=b.shape:return dict(length_equal=False,a=list(a.shape),b=list(b.shape))
    d=a.astype(np.float64)-b
    energy_a=np.sum(a.astype(np.float64)**2,axis=0);energy_b=np.sum(b.astype(np.float64)**2,axis=0)
    return dict(length_equal=True,exact=int(np.count_nonzero(a.view(np.uint32)==b.view(np.uint32))),samples=a.size,
        maximum=float(np.max(abs(d))),mean=float(np.mean(abs(d))),rms=float(np.sqrt(np.mean(d*d))),
        above_1e4=int(np.count_nonzero(abs(d)>1e-4)),energy_ratio=[float(y/x) if x else None for x,y in zip(energy_a,energy_b)])

def spectrum(a,b,rate):
    """파형 통과 판정과 별개로 주파수 대역 에너지와 채널 상관을 기록합니다."""
    count=min(len(a),len(b));a=a[:count].astype(np.float64);b=b[:count].astype(np.float64)
    size=2048;window=np.hanning(size)[:,None];pa=[];pb=[]
    for start in range(0,count-size+1,size//2):
        pa.append(abs(np.fft.rfft(a[start:start+size]*window,axis=0))**2)
        pb.append(abs(np.fft.rfft(b[start:start+size]*window,axis=0))**2)
    ea=np.sum(pa,axis=0);eb=np.sum(pb,axis=0);f=np.fft.rfftfreq(size,1/rate);bands=[]
    for low,high in [(0,1000),(1000,4000),(4000,8000),(8000,12000),(12000,24001)]:
        selected=(f>=low)&(f<high);x=np.sum(ea[selected],axis=0);y=np.sum(eb[selected],axis=0)
        bands.append(dict(low=low,high=high,energy_db=[float(10*np.log10(v/u)) if u>0 and v>0 else None for u,v in zip(x,y)]))
    return dict(bands=bands,reference_correlation=float(np.corrcoef(a.T)[0,1]) if a.shape[1]==2 else None,
        native_correlation=float(np.corrcoef(b.T)[0,1]) if b.shape[1]==2 else None)

def generate(ffmpeg,target):
    """같은 합성 잡음의 PNS 사용 여부만 바꾼 원본과 기준 출력을 격리 생성합니다."""
    target.mkdir(parents=True,exist_ok=True);rng=np.random.default_rng(20261201);base=rng.normal(0,.12,(144000,2)).astype('<f4');cases=[]
    for name,source in [('independent',base),('correlated',np.repeat(base[:,:1],2,axis=1))]:
        raw=target/(name+'.f32le');raw.write_bytes(source.tobytes())
        for pns in [0,1]:
            path=target/(name+f'-pns{pns}.m4a');reference=path.with_suffix('.m4a.f32le')
            args=[str(ffmpeg),'-hide_banner','-v','error','-nostdin','-y']
            subprocess.run(args+['-f','f32le','-ar','48000','-ac','2','-i',str(raw),'-c:a','aac','-b:a','64k','-aac_pns',str(pns),str(path)],check=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=60)
            subprocess.run(args+['-i',str(path),'-c:a','pcm_f32le','-f','f32le',str(reference)],check=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=60)
            cases.append((path,reference))
    return cases

def diagnose(dll,path,reference):
    """처음부터 읽기와 탐색 재현성을 기준 디코더 차이와 분리합니다."""
    first=Reader(dll,path)
    try:
        begun=time.perf_counter();sequential=first.all();sequential_ms=(time.perf_counter()-begun)*1000;ref=np.fromfile(reference,dtype='<f4').reshape(-1,first.info.channels)
        second=Reader(dll,path)
        try: again=second.all()
        finally:second.close()
        targets=[0,13,4801,48031,max(0,len(sequential)-113),0,48031,4801,0]
        seeks=[]
        for target in targets:
            begun=time.perf_counter();start,data=first.read(target);warm_ms=(time.perf_counter()-begun)*1000
            cold=Reader(dll,path)
            try:
                begun=time.perf_counter();cold_start,cold_data=cold.read(target);cold_ms=(time.perf_counter()-begun)*1000
            finally:cold.close()
            seeks.append(dict(target=target,start=start,cold_start=cold_start,warm_ms=warm_ms,cold_ms=cold_ms,
                warm_vs_sequential=compare(sequential[target:target+len(data)],data),
                cold_vs_sequential=compare(sequential[target:target+len(cold_data)],cold_data),
                warm_vs_cold=compare(cold_data,data)))
        return dict(file=str(path),frames=len(sequential),rate=first.info.rate,channels=first.info.channels,sequential_ms=sequential_ms,
            ffmpeg_vs_native=compare(ref,sequential),spectrum=spectrum(ref,sequential,first.info.rate),fresh_sequential_repeat=compare(sequential,again),seeks=seeks)
    finally:first.close()

def main():
    """명시한 라이브러리와 기존 표본만 읽고 별도의 진단 보고서를 만듭니다."""
    root=Path(__file__).resolve().parents[1];library=Path(sys.argv[1]);output=Path(sys.argv[2]);dll=c.CDLL(str(library.resolve()))
    dll.ezshot_audio_open.argtypes=[c.c_wchar_p,c.c_size_t,c.c_void_p,c.c_size_t,c.POINTER(c.c_void_p),c.POINTER(Info)]
    dll.ezshot_audio_read.argtypes=[c.c_void_p,c.c_int64,c.c_void_p,c.c_size_t,c.c_void_p,c.c_size_t,c.POINTER(Block)]
    dll.ezshot_audio_close.argtypes=[c.c_void_p]
    cases=[('audio-reference/samples/aac.m4a','audio-reference/samples/aac.m4a.f32le'),('audio-reference/samples/aac.mkv','audio-reference/samples/aac.mkv.f32le'),('aac-reference/no-pns.mkv','aac-reference/no-pns.f32le'),('aac-reference/samples/benchmark-aac.mkv','aac-reference/samples/benchmark-aac.mkv.f32le')]
    cases=[(root/'artifacts/migration'/a,root/'artifacts/migration'/b) for a,b in cases]
    if len(sys.argv)>3:cases+=generate(Path(sys.argv[3]).resolve(),output.parent/'pns-isolation')
    report=dict(library=str(library.resolve()),sha256=hashlib.sha256(library.read_bytes()).hexdigest(),results=[diagnose(dll,a,b) for a,b in cases])
    output.write_text(json.dumps(report,ensure_ascii=False,indent=2,allow_nan=False),encoding='utf-8')
    for item in report['results']:
        print(item['file'],item['ffmpeg_vs_native']['maximum'],item['fresh_sequential_repeat']['maximum'],max(s['warm_vs_sequential']['maximum'] for s in item['seeks']),max(s['warm_vs_cold']['maximum'] for s in item['seeks']))
if __name__=='__main__':main()
