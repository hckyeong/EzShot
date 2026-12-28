import { spawn } from "node:child_process";
import { createServer } from "node:http";
import { mkdtemp, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { createRequire } from "node:module";

const [chrome, scratch] = process.argv.slice(2);
if (!chrome || !scratch) throw new Error("Chrome 실행 파일과 검사 전용 폴더를 지정하세요.");
const repo=path.resolve(import.meta.dirname,"../..");
const require=createRequire(path.join(repo,"src/EzShot.Desktop/package.json"));
const esbuild=require("esbuild");
const work=await mkdtemp(path.join(path.resolve(scratch),"video-ui-"));
const pages=await esbuild.build({entryPoints:[path.join(import.meta.dirname,"video-ui-fixture.mjs")],
  bundle:true,format:"esm",outdir:work,entryNames:"fixture",write:false});
const html='<!DOCTYPE html><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/fixture.css"><style>html,body,#app{margin:0;height:100%;width:100%;overflow:hidden}</style><div id="app"></div><script type="module" src="/fixture.js"></script>';
const server=createServer((request,response)=>{
  const resource=pages.outputFiles.find(item=>path.basename(item.path)===request.url?.slice(1));
  if (request.url==="/") response.writeHead(200,{"Content-Type":"text/html; charset=utf-8"}).end(html);
  else if(resource) response.writeHead(200,{"Content-Type":resource.path.endsWith(".css")?"text/css":"text/javascript"}).end(resource.contents);
  else response.writeHead(404).end();
});
await new Promise(resolve=>server.listen(0,"127.0.0.1",resolve));
const address=server.address();
const app=`http://127.0.0.1:${address.port}/`;
const browser=spawn(chrome,["--headless","--no-first-run","--disable-background-networking","--disable-extensions","--no-default-browser-check",
  "--remote-debugging-port=0","--window-size=1300,900",`--user-data-dir=${work}`,"about:blank"],{stdio:"ignore",windowsHide:true});

// 제한된 시간만 기다리며 실제 페이지나 호출 상태가 검사 조건에 도달했는지 확인합니다.
async function waitFor(predicate, label) {
  for(let attempt=0;attempt<100;attempt++) {
    try {const value=await predicate();if(value)return value;}catch{}
    await new Promise(resolve=>setTimeout(resolve,80));
  }
  throw new Error(`확인하지 못한 UI 조건: ${label}`);
}

// DevTools 로컬 연결에서 평가와 실제 포인터 입력을 전송합니다.
async function connection() {
  const port=await waitFor(async()=>Number((await readFile(path.join(work,"DevToolsActivePort"),"utf8")).split("\n")[0]),"브라우저 준비");
  const info=await waitFor(async()=>{
    const tabs=await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
    return tabs.find(item=>item.type==="page");
  },"페이지 준비");
  const socket=new WebSocket(info.webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{socket.addEventListener("open",resolve,{once:true});socket.addEventListener("error",reject,{once:true});});
  const waiting=new Map();let id=0;
  socket.addEventListener("message",event=>{
    const result=JSON.parse(event.data);const task=waiting.get(result.id);
    if(task){waiting.delete(result.id);if(result.error)task.reject(new Error(result.error.message));else task.resolve(result.result);}
  });
  // DevTools 메시지의 번호와 결과 수명을 연결합니다.
  const send=(method,params={})=>new Promise((resolve,reject)=>{
    const request=++id;waiting.set(request,{resolve,reject});socket.send(JSON.stringify({id:request,method,params}));
  });
  return {socket,send};
}
let client;
try {
  client=await connection();
  await client.send("Page.navigate",{url:app});

  // 실제 로드된 DOM에 설치된 핸들러를 호출하고 반환값을 읽습니다.
  const evaluate=async expression=>{
    const value=await client.send("Runtime.evaluate",{expression,awaitPromise:true,returnByValue:true});
    if(value.exceptionDetails)throw new Error(value.exceptionDetails.exception?.description??value.exceptionDetails.text);
    return value.result.value;
  };
  // 키보드나 클릭과 다른 브라우저의 실제 포인터 입력을 화면 좌표로 보냅니다.
  const pointer=async (type,x,y,buttons,modifiers=0,button="left")=>await client.send("Input.dispatchMouseEvent",{
    type,x,y,buttons,modifiers,button:type==="mouseMoved"?"none":button,clickCount:1,
  });
  // 요소의 내부 화면 좌표를 찾아 실제 마우스 클릭을 전달합니다.
  const clickAt=async (selector,modifiers=0)=>{
    const [x,y]=await evaluate(`(()=>{const r=document.querySelector(${JSON.stringify(selector)}).getBoundingClientRect();return[r.left+r.width/2,r.top+r.height/2]})()`);
    await pointer("mousePressed",x,y,1,modifiers);await pointer("mouseReleased",x,y,0,modifiers);
  };
  await waitFor(()=>evaluate('document.body.dataset.ready==="yes"&&window.updateFrame()[0][0]===80'),"바이너리 프레임 표시");
  if(await evaluate('document.querySelectorAll(".v-track").length')!==4)throw new Error("영상·오디오·효과 행 개수가 다릅니다.");
  await clickAt('.v-track-video .v-span[data-id="ca"]');
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="select"&&a.id==="ca")'),"클립 선택");
  await evaluate('(()=>{const speed=document.querySelector("[data-act=speed]");speed.value="2";speed.dispatchEvent(new Event("change",{bubbles:true}));})()');
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="speed"&&a.value===2)'),"선택 배속");
  const number=await evaluate('(()=>{const b=document.querySelector("[data-act=speed]").getBoundingClientRect();return[b.left+20,b.top+b.height/2]})()');
  await pointer("mousePressed",...number,1);await pointer("mouseMoved",number[0]+24,number[1],1);await pointer("mouseReleased",number[0]+24,number[1],0);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="speed"&&a.value===2.4)'),"수치 드래그 확정");
  await clickAt('[data-tab=list]');
  await clickAt('.v-asset[data-asset-id="a"]',2);
  await clickAt('.v-asset[data-asset-id="c"]',2);
  await clickAt('.v-asset[data-asset-id="b"]',8);
  const assets=await evaluate('[...document.querySelectorAll(".v-asset[aria-selected=true]")].map(row=>row.dataset.assetId)');
  if(JSON.stringify(assets)!==JSON.stringify(["b","c"]))throw new Error("Shift 범위 선택이 이전 선택을 교체하지 않았습니다.");
  if(await evaluate('window.calls.some(([m])=>m==="video.source")'))throw new Error("수정키가 원본 재생 위치를 변경했습니다.");
  await evaluate('document.querySelector("[data-act=view-in]").click()');
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="view"&&a.zoom===1.25)'),"캔버스 확대");
  const center=await evaluate('(()=>{const v=document.querySelector(".v-viewport").getBoundingClientRect();return [Math.round(v.left+v.width/2),Math.round(v.top+v.height/2)]})()');
  await pointer("mousePressed",...center,4,0,"middle");
  await pointer("mouseMoved",center[0]+238,center[1]+15,4);
  await pointer("mouseReleased",center[0]+238,center[1]+15,0,0,"middle");
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="view"&&a.zoom===1.25&&a.offsetX===238&&a.offsetY===15)'),"가운데 버튼으로 미리보기 이동");
  const margin=await evaluate('(()=>{const v=document.querySelector(".v-viewport").getBoundingClientRect(), f=document.querySelector(".v-frame").getBoundingClientRect();return [Math.round(v.left+4),Math.round(v.top+v.height*.3),f.left]})()');
  if(margin[0]>=margin[2])throw new Error("캔버스 바깥 조작 영역을 찾지 못했습니다.");
  await pointer("mousePressed",margin[0],margin[1],1);
  await pointer("mouseMoved",margin[0]+18,margin[1]-5,1);
  await pointer("mouseReleased",margin[0]+18,margin[1]-5,0);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="view"&&a.zoom===1.25&&a.offsetX===256&&a.offsetY===10)'),"빈 영역 드래그로 미리보기 이동");
  const marquee=await evaluate('(()=>{const v=document.querySelector(".v-viewport").getBoundingClientRect(), f=document.querySelector(".v-frame").getBoundingClientRect();return [v.left+4,Math.max(v.top+4,f.top+f.height*.16),f.left+f.width*.24,f.top+f.height*.32]})()');
  await pointer("mousePressed",marquee[0],marquee[1],1,8);
  await pointer("mouseMoved",marquee[2],marquee[3],1,8);
  await waitFor(()=>evaluate('!!document.querySelector(".v-selection-marquee:not([hidden])")'),"범위 선택 사각형 표시");
  await pointer("mouseReleased",marquee[2],marquee[3],0,8);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="selectPlacements"&&a.at===0&&a.additive&&a.ids.length===1&&a.ids[0]==="cb")'),"이동·확대 후 활성 영상 범위 선택");
  await waitFor(()=>evaluate('["ca","cb"].every(id=>!!document.querySelector(".v-track-video .v-span.selected[data-id="+id+"]"))'),"기존 선택과 범위 선택을 함께 표시");
  await evaluate('document.querySelector("[data-act=view-fit]").click()');
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="view"&&a.zoom===1&&a.offsetX===0&&a.offsetY===0)'),"화면 맞춤 복원");
  const ruler=await evaluate('(()=>{const b=document.querySelector(".v-ruler").getBoundingClientRect();return[b.left+200,b.top+12]})()');
  await pointer("mousePressed",...ruler,1);await pointer("mouseReleased",...ruler,0);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="seek"&&a.at>0)'),"타임라인 탐색");
  await evaluate('document.querySelector("[data-menu=draw]").click();[...document.querySelectorAll(".eu-menu button")].find(b=>b.textContent.trim().startsWith("사각형")).click()');
  const draw=await evaluate('(()=>{const b=document.querySelector(".v-frame").getBoundingClientRect();return[b.left+b.width*.3,b.top+b.height*.3,b.left+b.width*.6,b.top+b.height*.6]})()');
  await pointer("mousePressed",draw[0],draw[1],1);await pointer("mouseMoved",draw[2],draw[3],1);
  await waitFor(()=>evaluate('document.querySelector(".v-draft-tiles canvas")!==null'),"조작 타일 표시");
  await pointer("mouseReleased",draw[2],draw[3],0);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="addEffect"&&a.kind==="Rectangle")'),"효과 그리기");
  await evaluate('document.querySelector("[data-act=export]").click()');
  await waitFor(()=>evaluate('!!document.querySelector(".v-dialog[open]")'),"내보내기 설정");
  await evaluate('document.querySelector(".v-dialog[open] button[value=ok]").click()');
  await waitFor(()=>evaluate('window.calls.some(([m])=>m==="video.export")'),"내보내기 버튼");
  const liveText=await evaluate('(()=>{const b=document.querySelector(".v-ruler").getBoundingClientRect();return[b.left+110+3.4*120,b.top+12]})()');
  await pointer("mousePressed",...liveText,1);await pointer("mouseReleased",...liveText,0);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.frame"&&a.at>3&&a.at<4)'),"텍스트 재생 구간");
  await client.send("Input.dispatchKeyEvent",{type:"keyDown",key:"Escape",code:"Escape",windowsVirtualKeyCode:27});
  const textPoint=await evaluate('(()=>{const r=document.querySelector(".v-frame").getBoundingClientRect();return [r.left+r.width*.15,r.top+r.height*.15]})()');
  for (const clickCount of [1,2]) {
    await client.send("Input.dispatchMouseEvent",{type:"mousePressed",x:textPoint[0],y:textPoint[1],button:"left",buttons:1,clickCount});
    await client.send("Input.dispatchMouseEvent",{type:"mouseReleased",x:textPoint[0],y:textPoint[1],button:"left",buttons:0,clickCount});
    if(clickCount===1)await new Promise(resolve=>setTimeout(resolve,140));
  }
  await waitFor(()=>evaluate('!!document.querySelector(".v-inline-text")'),"텍스트 인라인 입력");
  await evaluate('(()=>{const input=document.querySelector(".v-inline-text");input.value="새"+String.fromCharCode(10)+"텍스트";input.dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",shiftKey:true,bubbles:true}));})()');
  if(!await evaluate('!!document.querySelector(".v-inline-text")'))throw new Error("Shift+Enter가 인라인 텍스트를 조기 확정했습니다.");
  await evaluate('document.querySelector(".v-inline-text").dispatchEvent(new KeyboardEvent("keydown",{key:"Enter",bubbles:true}))');
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="effectStyle"&&a.style.text==="새"+String.fromCharCode(10)+"텍스트")'),"텍스트 Enter 확정");
  await client.send("Input.dispatchKeyEvent",{type:"keyDown",key:"Escape",code:"Escape",windowsVirtualKeyCode:27});
  await pointer("mousePressed",ruler[0]+460,ruler[1],1);await pointer("mouseReleased",ruler[0]+460,ruler[1],0);
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.frame"&&a.at>4)'),"텍스트 종료 뒤 탐색");
  const empty=await evaluate('(()=>{const r=document.querySelector(".v-frame").getBoundingClientRect();return [r.left+r.width*.1,r.top+r.height*.8]})()');
  await pointer("mousePressed",...empty,1);await pointer("mouseReleased",...empty,0);
  await clickAt('[data-tab=properties]');
  await waitFor(()=>evaluate('!!document.querySelector(\'[aria-label="배경색"]\')'),"캔버스 속성");
  await evaluate('document.querySelector(\'[aria-label="배경색"] .eu-pick\').click()');
  await waitFor(()=>evaluate('!!document.querySelector(".v-dialog[open] .v-color-spectrum")'),"배경색 팔레트");
  await evaluate('[...document.querySelectorAll(".v-dialog button")].find(button=>button.textContent==="스포이드").click()');
  await waitFor(()=>evaluate('document.querySelector(".v-viewport").classList.contains("v-eyedropper")'),"스포이드 준비");
  await clickAt(".v-frame");
  await waitFor(()=>evaluate('document.querySelector(".v-hex-color")?.value==="#E02010"'),"원시 BGRA 스포이드");
  await evaluate('document.querySelector(".v-dialog[open] button[value=ok]").click()');
  await waitFor(()=>evaluate('window.calls.some(([m,a])=>m==="video.command"&&a.operation==="background"&&a.color==="#FFE02010")'),"선택 색 확정");
  const screenshot=await client.send("Page.captureScreenshot",{format:"png"});
  await writeFile(path.join(work,"video-ui.png"),Buffer.from(screenshot.data,"base64"));
  const calls=await evaluate('window.calls.map(([method])=>method)');
  console.log(JSON.stringify({work,rows:4,frame:await evaluate("window.updateFrame()[0]"),calls}));
} catch(error) {
  if(client) {
    const state=await client.send("Runtime.evaluate",{expression:"JSON.stringify({error:document.body?.dataset.error,calls:window.calls})",returnByValue:true});
    console.error(state.result.value);
  }
  throw error;
} finally {
  client?.socket.close();browser.kill();server.close();
}
