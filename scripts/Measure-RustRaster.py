import ctypes as c, json, hashlib, time, statistics, sys, gc
from pathlib import Path
# 독립 프로세스에서 같은 입력으로 네이티브 변환의 시간·프로세스 전용 메모리를 측정합니다.
class Layout(c.Structure):
    _fields_=[(x,c.c_uint) for x in ['width','height','stride','alpha']]
class Transform(c.Structure):
    _fields_=[(x,c.c_double) for x in ['left','top','right','bottom']]+[(x,c.c_uint) for x in ['rotation','width','height','stride']]
class Memory(c.Structure):
    _fields_=[('cb',c.c_uint),('PageFaultCount',c.c_uint)]+[(x,c.c_size_t) for x in ['PeakWorkingSetSize','WorkingSetSize','QuotaPeakPagedPoolUsage','QuotaPagedPoolUsage','QuotaPeakNonPagedPoolUsage','QuotaNonPagedPoolUsage','PagefileUsage','PeakPagefileUsage','PrivateUsage']]
kernel=c.WinDLL('kernel32');kernel.GetCurrentProcess.restype=c.c_void_p
psapi=c.WinDLL('psapi');psapi.GetProcessMemoryInfo.argtypes=[c.c_void_p,c.POINTER(Memory),c.c_uint]
# 자체 프로세스의 메모리만 읽고 다른 앱이나 창에는 접근하지 않습니다.
def private_bytes():
    info=Memory();info.cb=c.sizeof(info)
    if not psapi.GetProcessMemoryInfo(kernel.GetCurrentProcess(),c.byref(info),info.cb):raise c.WinError()
    return info.PrivateUsage
library=Path(sys.argv[1]).resolve();dll=c.CDLL(str(library))
dll.ezshot_raster_create.argtypes=[Layout,Transform,c.POINTER(c.c_void_p)]
dll.ezshot_raster_render.argtypes=[c.c_void_p,c.c_void_p,c.c_size_t,c.c_void_p,c.c_size_t,c.c_void_p,c.c_size_t]
dll.ezshot_raster_destroy.argtypes=[c.c_void_p]
results=[]
for sw,sh,w,h,rotation in [(1920,1080,960,540,0),(3840,2160,1920,1080,0),(3840,2160,2880,1620,0),(3840,2160,1080,1920,90)]:
    # 원본·출력 할당은 시간 측정 밖에서 수행합니다.
    pattern=bytes(v for n in range(4096) for v in [n%256,(n*17)%256,(n*31)%256,255])
    size=sw*sh*4;source=c.create_string_buffer((pattern*((size+len(pattern)-1)//len(pattern)))[:size]);output=c.create_string_buffer(w*h*4)
    gc.collect();before=private_bytes();handle=c.c_void_p();start=time.perf_counter_ns()
    status=dll.ezshot_raster_create(Layout(sw,sh,sw*4,2),Transform(0,0,1,1,rotation,w,h,w*4),c.byref(handle))
    if status:raise RuntimeError(status)
    prepare=(time.perf_counter_ns()-start)/1e6;created=private_bytes()
    times=[]
    try:
        for repeat in range(10):
            start=time.perf_counter_ns();status=dll.ezshot_raster_render(handle,source,size,output,w*h*4,None,0);elapsed=(time.perf_counter_ns()-start)/1e6
            if status:raise RuntimeError(status)
            if repeat>=3:times.append(elapsed)
        rendered=private_bytes();digest=hashlib.sha256(output.raw).hexdigest()
    finally:dll.ezshot_raster_destroy(handle)
    released=private_bytes()
    results.append(dict(source=[sw,sh],target=[w,h],rotation=rotation,prepare_ms=prepare,render_ms=times,median_ms=statistics.median(times),private_before=before,private_created=created,private_rendered=rendered,private_released=released,sha256=digest))
Path(sys.argv[2]).write_text(json.dumps(dict(library=str(library),sha256=hashlib.sha256(library.read_bytes()).hexdigest(),cases=results),indent=2),encoding='utf-8')
for row in results:print(json.dumps({k:row[k] for k in ['source','target','rotation','prepare_ms','median_ms','private_before','private_created','private_rendered','private_released','sha256']}))