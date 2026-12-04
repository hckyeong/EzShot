import assert from 'node:assert/strict';
import {createRequire} from 'node:module';
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';
const require=createRequire(resolve('src/EzShot.Desktop/package.json'));
const result=await require('esbuild').build({entryPoints:['src/EzShot.Desktop/src/video-editor.ts'],bundle:true,format:'esm',write:false,loader:{'.css':'empty'},plugins:[{name:'검사에서만 편집기 접근',setup(build){build.onLoad({filter:/video-editor\.ts$/},async({path})=>({contents:(await readFile(path,'utf8')).replace('class VideoEditor {','export class VideoEditor {'),loader:'ts'}));}}]});
const {VideoEditor}=await import('data:text/javascript;base64,'+Buffer.from(result.outputFiles[0].text).toString('base64'));
// 실제 프레임 루프에 지연 응답을 연결해 동시 준비 순서와 해제 수명을 검사합니다.
function fixture(){
 const events=[],jobs=[];const editor=Object.create(VideoEditor.prototype);
 Object.assign(editor,{disposed:false,generation:0,frameBusy:false,sketch:true,frames:{read(at){events.push('요청 '+at);return new Promise((resolve,reject)=>jobs.push({at,resolve:()=>resolve({bytes:at,release:()=>events.push('해제 '+at)}),reject}));}},surface:{draw(at){events.push('표시 '+at);return at;}},drawGuides(){},status(message){events.push('오류 '+message);}});
 return {editor,events,jobs};
}
// Promise 연속 실행이 프레임 루프에 전달되도록 현재 작업 큐를 비웁니다.
const tick=()=>new Promise(resolve=>setImmediate(resolve));
{
 const {editor,events,jobs}=fixture();editor.requestFrame(0,true);editor.requestFrame(1,true);jobs[0].resolve();await tick();
 assert.ok(events.indexOf('요청 1')<events.indexOf('표시 0'));assert.equal(jobs.length,2);jobs[1].resolve();await tick();assert.deepEqual(events,['요청 0','요청 1','표시 0','해제 0','표시 1','해제 1']);assert.equal(editor.frameBusy,false);
 console.log('통과: 화면 업로드 전에 다음 프레임 하나만 준비');
}
{
 const {editor,events,jobs}=fixture();editor.requestFrame(0,false);editor.generation++;editor.requestFrame(2,false);jobs[0].resolve();await tick();assert.ok(!events.includes('표시 0'));assert.ok(events.includes('해제 0'));jobs[1].resolve();await tick();assert.ok(events.includes('표시 2'));
 console.log('통과: 변경된 세대의 늦은 프레임 폐기');
}
{
 const {editor,events,jobs}=fixture();editor.surface.draw=at=>{events.push('표시 '+at);editor.disposed=true;return at;};editor.requestFrame(0,true);editor.requestFrame(1,true);jobs[0].resolve();await tick();jobs[1].resolve();await tick();assert.ok(events.includes('해제 0'));assert.ok(events.includes('해제 1'));assert.ok(!events.includes('표시 1'));
 console.log('통과: 닫는 순간 이미 준비 중인 다음 프레임 반환');
}
{
 const {editor,events,jobs}=fixture();editor.requestFrame(0,true);editor.requestFrame(1,true);jobs[0].reject(new Error('예상 실패'));await tick();jobs[1].resolve();await tick();assert.ok(events.includes('표시 1'));assert.ok(events.includes('해제 1'));assert.equal(editor.frameBusy,false);
 console.log('통과: 실패 이후 최신 프레임 처리 재개');
}
