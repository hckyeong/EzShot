"""AAC 원본과 컨테이너·편집 목록 변형을 독립 도구로 생성합니다."""
import json
from pathlib import Path
import subprocess
import sys


def run(arguments):
    """기준 프로세스는 화면 없이 실행하며 오류를 호출자에게 전달합니다."""
    result=subprocess.run(arguments,capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW)
    if result.returncode:
        raise RuntimeError(result.stderr.decode('utf-8',errors='replace'))


def main():
    """같은 AAC 본문을 MP4로 옮기고 표본률·채널·컷·시차·복수 트랙을 비교합니다."""
    ffmpeg,source,target=(Path(value).resolve() for value in sys.argv[1:4]);target.mkdir(parents=True,exist_ok=True)
    base=[str(ffmpeg),'-hide_banner','-loglevel','error','-nostdin','-y'];entries=[]
    for item in json.loads((source/'manifest.json').read_text('utf-8')):
        if not item['file'].startswith('aac-') or 'pns' not in item:continue
        name=Path(item['file']).stem+'.m4a';path=target/name
        run(base+['-i',str(source/item['file']),'-map','0:a:0','-c:a','copy',str(path)])
        reference=path.with_suffix('.m4a.f32le')
        run(base+['-i',str(path),'-map','0:a:0','-c:a','pcm_f32le','-f','f32le',str(reference)])
        entries.append(dict(item,file=path.name,reference=reference.name))
    original=target/'aac-48000-2.m4a'
    variants=[('cut.m4a',['-ss','0.337','-i',str(original),'-t','1.2','-c:a','copy']),
              ('shift.m4a',['-itsoffset','0.375','-i',str(original),'-c:a','copy']),
              ('no-edits.m4a',['-i',str(original),'-c:a','copy','-use_editlist','0']),
              ('faststart.m4a',['-i',str(original),'-c:a','copy','-movflags','+faststart']),
              ('multiple.m4a',['-i',str(original),'-i',str(target/'aac-44100-1.m4a'),'-map','0:a:0','-map','1:a:0','-c:a','copy']),
              ('embedded.mp4',['-f','lavfi','-i','color=c=navy:s=128x80:r=10:d=2.2','-i',str(original),'-map','0:v:0','-map','1:a:0','-c:v','mpeg4','-q:v','4','-c:a','copy']),
              ('fragmented.m4a',['-i',str(original),'-c:a','copy','-movflags','empty_moov+frag_keyframe+default_base_moof'])]
    for name,args in variants:
        path=target/name;run(base+args+[str(path)]);reference=path.with_name(path.name+'.f32le')
        run(base+['-i',str(path),'-map','0:a:0','-c:a','pcm_f32le','-f','f32le',str(reference)])
        entries.append({'file':name,'codec':'aac','reference':reference.name,'rate':48000,'channels':2,'pns':False})
    (target/'manifest.json').write_text(json.dumps(entries,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'MP4조건':len(entries)},ensure_ascii=False))


if __name__=='__main__':main()
