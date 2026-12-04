import { mountShell } from "../../src/EzShot.Desktop/src/shell";
const results=[];
// 비동기 준비 단계 사이에 실제 화면 없이 취소 이벤트를 끼워 넣습니다.
async function flush() { for(let i=0;i<30;i++) await Promise.resolve(); }
for(const phase of ["arming","visibility","selection","bounds","overlay","running"]) {
try {
  const root=document.createElement("div");document.body.append(root);
  let completeBounds,starts=0;
  window.escapeHarness.enabled=false;
  window.escapeHarness.arm=undefined;
  const bounds=new Promise(resolve=>completeBounds=resolve);
  const off=await mountShell(root,{call:async(method)=>{
    if(method==="settings.get") return {};
    if(method==="platform.monitors") return [];
    if(method==="recording.bounds") return phase==="bounds"?bounds:{x:0,y:0,width:320,height:240};
    if(method==="recording.stop") return {state:"idle",message:"취소"};
    if(method==="recording.start") {starts++;return {state:"running",message:"녹화 중"};}
    return null;
  },openEditor:async()=>{}});
  window.escapeHarness.arm=phase==="arming"?()=>bounds:undefined;
  // 선택창을 닫고 응답을 돌려주기 전 대기까지 같은 선택 단계로 재현합니다.
  window.escapeHarness.invoke=(name,args)=> {
    if(phase==="visibility"&&name==="capture_visibility"&&args.hidden) return bounds;
    if(name==="select_region") return phase==="selection"?bounds:{rect:{x:0,y:0,width:320,height:240}};
    if(phase==="overlay"&&name==="recording_overlay"&&args.show) return bounds;
    return null;
  };
  root.querySelector('[data-page="recording"]').click();
  root.querySelector(phase==="selection"?'[data-mode="area"]':'[data-mode="screen"]').click(); await flush();
  window.escapeHarness.escape(); await flush();
  completeBounds(phase==="arming"?1:{rect:{x:0,y:0,width:320,height:240},x:0,y:0,width:320,height:240}); await flush();
  if(starts!==(phase==="running"?1:0)) throw new Error(`취소 뒤 녹화 시작 횟수 오류: ${starts}`);
  if(root.querySelector("[data-stop]").hidden!==true) throw new Error("종료 후 녹화 상태가 남음");
  off();root.remove();results.push({name:`${phase}: 취소·중지 이후 녹화 재개 차단`,passed:true});
} catch(error) {results.push({name:`${phase}: 녹화 Esc`,passed:false,error:String(error)});}
}
// 전역 훅 등록 응답을 기다리는 동안에도 버튼 직후 창의 Esc가 녹화를 취소해야 합니다.
async function immediateButtonEscape() {
  const root=document.createElement("div");document.body.append(root);
  let ready,starts=0,hides=0;
  const registration=new Promise(resolve=>ready=resolve);
  window.escapeHarness.enabled=false;
  window.escapeHarness.arm=()=>registration;
  window.escapeHarness.invoke=(name,args)=>{if(name==="capture_visibility"&&args.hidden)hides++;return null;};
  const off=await mountShell(root,{call:async(method)=>{
    if(method==="settings.get")return {};
    if(method==="platform.monitors")return [];
    if(method==="recording.stop")return {state:"idle",message:"녹화 준비가 취소되었습니다."};
    if(method==="recording.bounds")return {x:0,y:0,width:320,height:240};
    if(method==="recording.start"){starts++;return {state:"running",message:"녹화 중"};}
    return null;
  },openEditor:async()=>{}});
  try {
    root.querySelector('[data-page="recording"]').click();
    root.querySelector('[data-mode="screen"]').click();
    window.dispatchEvent(new KeyboardEvent("keydown",{key:"Escape",bubbles:true,cancelable:true}));
    ready(1);await flush();
    if(starts!==0||hides!==0)throw new Error(`버튼 직후 Esc 뒤에 준비가 계속됨: 시작 ${starts}, 창 숨김 ${hides}`);
  } finally {off();root.remove();window.escapeHarness.arm=undefined;}
}

// 인코더 초기화가 끝나지 않아도 취소 요청을 표시하고 늦은 준비 상태로 되돌아가지 않아야 합니다.
async function cancelPendingEncoder() {
  const root=document.createElement("div");document.body.append(root);
  let complete,starts=0,restores=0,overlayCloses=0;
  const preparation=new Promise(resolve=>complete=resolve);
  window.escapeHarness.enabled=false;
  window.escapeHarness.arm=undefined;
  window.escapeHarness.invoke=(name,args)=>{
    if(name==="capture_visibility"&&!args.hidden)restores++;
    if(name==="recording_overlay"&&!args.show)overlayCloses++;
    return null;
  };
  const off=await mountShell(root,{call:async(method)=>{
    if(method==="settings.get")return {};
    if(method==="platform.monitors")return [];
    if(method==="recording.bounds")return {x:0,y:0,width:320,height:240};
    if(method==="recording.start"){starts++;return preparation;}
    return null;
  },openEditor:async()=>{}});
  try {
    root.querySelector('[data-page="recording"]').click();
    root.querySelector('[data-mode="screen"]').click();await flush();
    window.escapeHarness.emit("ezshot:recording-cancel-requested",{session:1});
    window.escapeHarness.emit("ezshot:recording-stopped",{session:1,result:{state:"preparing",message:"인코더 준비 중"}});
    await flush();
    if(restores!==1||overlayCloses!==1)throw new Error("인코더 응답 전 취소 화면이 반영되지 않음");
    complete({state:"idle",message:"녹화 준비가 취소되었습니다."});await flush();
    if(starts!==1||root.querySelector("[data-stop]").hidden!==true)throw new Error("취소 후 녹화 상태가 남음");
    if(root.textContent.includes("인코더 준비 중"))throw new Error("지난 준비 응답이 취소 상태를 덮어씀");
  } finally {complete({state:"idle",message:"취소"});await flush();off();root.remove();}
}
for(const [name,run] of [["버튼 직후 Esc",immediateButtonEscape],["인코더 준비 중 즉시 취소",cancelPendingEncoder]]) {
  try {await run();results.push({name,passed:true});}
  catch(error){results.push({name,passed:false,error:String(error)});}
}
const output=document.createElement("pre");output.id="results";output.textContent=JSON.stringify(results);document.body.append(output);
