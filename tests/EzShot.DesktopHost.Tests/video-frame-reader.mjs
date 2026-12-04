import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { resolve } from 'node:path';
const require=createRequire(resolve('src/EzShot.Desktop/package.json'));
const built=await require('esbuild').build({entryPoints:['src/EzShot.Desktop/src/video-frame-reader.ts'],bundle:true,format:'esm',write:false});
const {VideoFrameReader}=await import('data:text/javascript;base64,'+Buffer.from(built.outputFiles[0].text).toString('base64'));
// 공유 이벤트의 선후 관계와 수명을 외부 창 없이 재현합니다.
function setup(shared){
 const listeners=new Set(),released=[];
 const view={addEventListener:(_,f)=>listeners.add(f),removeEventListener:(_,f)=>listeners.delete(f),releaseBuffer:b=>released.push(b)};
 globalThis.window={chrome:{webview:view},setTimeout};
 let copies=0;
 const reader=new VideoFrameReader({sharedVideoFrame:shared,bytes:async()=>{copies++;return new ArrayBuffer(40);}});
 return {reader,released,listeners,copies:()=>copies,emit:(id,bytes)=>{for(const f of listeners)f({additionalData:{kind:'ezshot-preview-frame',request:id},getBuffer:()=>bytes});}};
}
// 명령의 완료 또는 실패를 원하는 순서로 전달합니다.
function deferred(){let resolve,reject;const promise=new Promise((a,b)=>{resolve=a;reject=b;});return {promise,resolve,reject};}
{
 const command=deferred();let id;const h=setup((request)=>{id=request;return command.promise;});
 const ready=h.reader.read(0,true),bytes=new ArrayBuffer(40);h.emit(id,bytes);command.resolve('shared');
 const frame=await ready;assert.equal(frame.bytes,bytes);frame.release();frame.release();assert.deepEqual(h.released,[bytes]);h.reader.dispose();assert.equal(h.listeners.size,0);
 console.log('통과: 이벤트 선도착과 중복 해제');
}
{
 let id;const h=setup(async(request)=>{id=request;return 'shared';});const ready=h.reader.read(0,false);await Promise.resolve();const bytes=new ArrayBuffer(40);h.emit(id,bytes);const frame=await ready;h.reader.dispose();frame.release();assert.deepEqual(h.released,[bytes]);
 console.log('통과: 명령 선도착과 종료 시 프레임 해제');
}
{
 let id;const command=deferred(),h=setup(request=>{id=request;return command.promise;});const ready=h.reader.read(0,false);const bytes=new ArrayBuffer(40);h.emit(id,bytes);command.reject(new Error('예상 실패'));await assert.rejects(ready,/예상 실패/);assert.deepEqual(h.released,[bytes]);h.reader.dispose();
 console.log('통과: 이벤트 수신 후 명령 실패 정리');
}
{
 const command=deferred(),h=setup(()=>command.promise);const ready=h.reader.read(0,true);h.reader.dispose();await assert.rejects(ready,/닫혔습니다/);command.resolve('shared');assert.equal(h.listeners.size,0);
 console.log('통과: 처리 중 종료에서 대기 요청 즉시 해제');
}
{
 let calls=0;const h=setup(async()=>{calls++;return 'fallback';});await h.reader.read(0,true);await h.reader.read(1,true);assert.equal(calls,1);assert.equal(h.copies(),2);h.reader.dispose();
 console.log('통과: 미지원 런타임의 기존 프레임 호환');
}
{
 const h=setup(async()=>'empty');const bytes=new ArrayBuffer(40);h.emit(999999,bytes);assert.deepEqual(h.released,[bytes]);const frame=await h.reader.read(0,false);assert.equal(frame.bytes.byteLength,0);h.reader.dispose();
 console.log('통과: 빈 프레임과 알 수 없는 이벤트 정리');
}
