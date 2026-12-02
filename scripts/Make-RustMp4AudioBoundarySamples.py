"""AAC 패킷은 보존하고 MP4 편집 목록·색인은 독립 구성해 경계를 비교합니다."""
import json
from pathlib import Path
import runpy
import struct
import subprocess
import sys


def atom(kind,body):
    """검사 문서의 상자 크기를 실제 본문 길이로 기록합니다."""
    return struct.pack('>I',len(body)+8)+kind+body


def integers(*values):
    """부호 없는 32비트 필드를 네트워크 바이트 순서로 만듭니다."""
    return b''.join(struct.pack('>I',value) for value in values)


def descriptor(tag,data):
    """작은 검사 MPEG 설명자에 가변 길이 헤더를 붙입니다."""
    length=len(data);encoded=[length&127];length>>=7
    while length:encoded.insert(0,(length&127)|128);length>>=7
    return bytes([tag]+encoded)+data


def document(payloads,edits,version=0):
    """동일 미디어에 32·64비트 편집 목록·실제 청크 위치를 적용합니다."""
    rate=8000;scale=1000;count=len(payloads)
    ftyp=atom(b'ftyp',b'isom'+integers(0)+b'isommp42')
    mdat=atom(b'mdat',b''.join(payloads));offset=len(ftyp)+8
    duration=sum(value[0] for value in edits) if edits else count*128
    matrix=integers(65536,0,0,0,65536,0,0,0,1<<30)
    mvhd=atom(b'mvhd',integers(0,0,0,scale,duration,65536)+struct.pack('>H',256)+bytes(10)+matrix+bytes(24)+integers(2))
    tkhd=atom(b'tkhd',integers(7,0,0,1,0,duration)+bytes(8)+struct.pack('>HHHH',0,0,256,0)+matrix+bytes(8))
    mdhd=atom(b'mdhd',integers(0,0,0,rate,count*1024)+struct.pack('>HH',0x55c4,0))
    hdlr=atom(b'hdlr',integers(0,0)+b'soun'+bytes(12)+b'\0')
    codec=descriptor(4,bytes([0x40,0x15])+bytes(3)+integers(64000,64000)+descriptor(5,bytes.fromhex('1588')))
    esds=atom(b'esds',integers(0)+descriptor(3,bytes([0,1,0])+codec+descriptor(6,bytes([2]))))
    entry=bytes(6)+struct.pack('>H',1)+bytes(8)+struct.pack('>HHHHI',1,16,0,0,rate<<16)+esds
    stsd=atom(b'stsd',integers(0,1)+atom(b'mp4a',entry))
    stts=atom(b'stts',integers(0,1,count,1024))
    stsc=atom(b'stsc',integers(0,1,1,count,1))
    stsz=atom(b'stsz',integers(0,0,count)+integers(*(len(packet) for packet in payloads)))
    stco=atom(b'stco',integers(0,1,offset))
    dinf=atom(b'dinf',atom(b'dref',integers(0,1)+atom(b'url ',integers(1))))
    minf=atom(b'minf',atom(b'smhd',bytes(8))+dinf+atom(b'stbl',stsd+stts+stsc+stsz+stco))
    edit=b''
    if edits:
        entries=b''.join(struct.pack('>QqI' if version else '>IiI',length,start,65536) for length,start in edits)
        edit=atom(b'edts',atom(b'elst',integers(version<<24,len(edits))+entries))
    return ftyp+mdat+atom(b'moov',mvhd+atom(b'trak',tkhd+edit+atom(b'mdia',mdhd+hdlr+minf)))


def main():
    """정렬·비정렬 시작과 반복 편집·빈 구간을 독립 FFmpeg 출력과 대조합니다."""
    ffmpeg,target=(Path(value).resolve() for value in sys.argv[1:3])
    helper=runpy.run_path(str(Path(__file__).with_name('Make-RustAacBoundarySamples.py')))
    run=helper['execute'];base=[str(ffmpeg),'-hide_banner','-loglevel','error','-nostdin','-y']
    payloads=helper['packets'](run(base+['-i',str(target/'aac-8000-1.m4a'),'-c:a','copy','-f','adts','pipe:1']))
    variants=[('independent',[],0),('version-one',[(2100,1024)],1),('fractional',[(900,2057)],0),
              ('repeat',[(512,2048),(512,8192)],0),('leading-empty',[(375,-1),(1500,1024)],0),
              ('middle-empty',[(512,2048),(125,-1),(512,8192)],0),('end-partial',[(1501,1024)],0)]
    entries=json.loads((target/'manifest.json').read_text('utf-8'))
    for name,edits,version in variants:
        path=target/('synthetic-'+name+'.m4a');path.write_bytes(document(payloads,edits,version))
        reference=path.with_name(path.name+'.f32le')
        run(base+['-i',str(path),'-map','0:a:0','-c:a','pcm_f32le','-f','f32le',str(reference)])
        entries=[item for item in entries if item['file']!=path.name]
        entries.append({'file':path.name,'codec':'aac','reference':reference.name,'rate':8000,'channels':1})
    (target/'manifest.json').write_text(json.dumps(entries,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'MP4전체조건':len(entries),'독립경계조건':len(variants)},ensure_ascii=False))


if __name__=='__main__':main()
