import { mountShell } from "../../src/EzShot.Desktop/src/shell";
const results=[];
// 비동기 준비 단계 사이에 실제 화면 없이 취소 이벤트를 끼워 넣습니다.
async function flush() { for(let i=0;i<30;i++) await Promise.resolve(); }
for(const phase of ["bounds","overlay","running"]) {
try {
  const root=document.createElement("div");document.body.append(root);
  let completeBounds,starts=0;
  const bounds=new Promise(resolve=>completeBounds=resolve);
  const off=await mountShell(root,{call:async(method)=>{
    if(method==="settings.get") return {};
    if(method==="platform.monitors") return [];
    if(method==="recording.bounds") return phase==="bounds"?bounds:{x:0,y:0,width:320,height:240};
    if(method==="recording.stop") return {state:"idle",message:"취소"};
    if(method==="recording.start") {starts++;return {state:"running",message:"녹화 중"};}
    return null;
  },openEditor:async()=>{}});
  window.escapeHarness.invoke=(name,args)=>phase==="overlay"&&name==="recording_overlay"&&args.show?bounds:null;
  root.querySelector('[data-page="recording"]').click();
  root.querySelector('[data-mode="screen"]').click(); await flush();
  window.escapeHarness.emit("ezshot:recording-escape",{});
  window.escapeHarness.emit("ezshot:recording-stopped",{session:1,result:{state:"idle",message:"취소"}}); await flush();
  completeBounds({x:0,y:0,width:320,height:240}); await flush();
  if(starts!==(phase==="running"?1:0)) throw new Error(`취소 뒤 녹화 시작 횟수 오류: ${starts}`);
  if(root.querySelector("[data-stop]").hidden!==true) throw new Error("종료 후 녹화 상태가 남음");
  off();root.remove();results.push({name:`${phase}: 취소·중지 이후 녹화 재개 차단`,passed:true});
} catch(error) {results.push({name:`${phase}: 녹화 Esc`,passed:false,error:String(error)});}
}
const output=document.createElement("pre");output.id="results";output.textContent=JSON.stringify(results);document.body.append(output);
