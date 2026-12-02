"""AAC 시간·프레임 경계는 엄격 비교하고 잡음 재생 차이는 별도 원본에 보존합니다."""
import array
import json
import math
from pathlib import Path
import subprocess
import sys


def run(arguments):
    """기준 도구를 화면 없이 실행하며 실패 진단은 검사 호출자에게 전달합니다."""
    result=subprocess.run(arguments,capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8',errors='replace'))


def main():
    """표본률·채널·소리 경계별 MKV와 독립적인 기준 표본을 만듭니다."""
    ffmpeg,target=(Path(value).resolve() for value in sys.argv[1:3]);target.mkdir(parents=True,exist_ok=True)
    base=[str(ffmpeg),'-hide_banner','-loglevel','error','-nostdin','-y']
    entries=[]
    variants=[(rate,channels,None) for rate in [8000,11025,12000,16000,22050,24000,32000,44100,48000] for channels in [1,2]]
    variants += [(48000,channels,None) for channels in [3,4,5,6]]
    variants += [(48000,3,'3.0'),(48000,4,'quad'),(48000,5,'5.0(side)'),(48000,6,'5.1(side)')]
    for rate,channels,layout in variants:
        name=f'aac-{rate}-{channels}'+('' if layout is None else '-'+layout)
        path=target/(name+'.mkv');raw=target/(name+'.input.f32le')
        floats=array.array('f',(.2*math.sin(2*math.pi*(251+channel*173)*frame/rate)
            +(.5 if frame in [0,rate//10,rate-1,rate+1,2*rate] else 0)
            for frame in range(rate*21//10) for channel in range(channels)))
        if sys.byteorder!='little':floats.byteswap()
        raw.write_bytes(floats.tobytes())
        extra=[] if layout is None else ['-channel_layout',layout]
        run(base+['-f','f32le','-ar',str(rate),'-ac',str(channels)]+extra+['-i',str(raw),'-c:a','aac','-aac_pns','0',
            '-b:a',str(min(rate*channels*3,384000)),str(path)])
        reference=path.with_suffix('.mkv.f32le')
        run(base+['-i',str(path),'-map','0:a:0','-c:a','pcm_f32le','-f','f32le',str(reference)])
        entries.append({'file':path.name,'codec':'aac','reference':reference.name,'rate':rate,'channels':channels,'layout':layout,'pns':False})
    (target/'manifest.json').write_text(json.dumps(entries,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'AAC조건':len(entries)},ensure_ascii=False))


if __name__=='__main__':
    main()
