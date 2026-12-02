import { dragImageNumber } from "./image-editor-controls";
import type { DragOrigin } from "./image-editor-controls";
import { node } from "./video-types";

// 기존 6픽셀 숫자 조절을 영상 입력에도 적용하고 한 번만 변경을 확정합니다.
export function bindVideoNumberDrag(root: HTMLElement, signal: AbortSignal, changed: (active: boolean, input: HTMLInputElement) => void): void {
  let drag: { input: HTMLInputElement; pointer: number; origin: DragOrigin; min: number; max: number; step: number } | undefined;
  // 실제 드래그가 끝날 때만 편집 변경을 게시하며 취소는 최초 수치를 복원합니다.
  const finish = (cancel: boolean) => {
    const session = drag;
    drag = undefined;
    if (!session || !session.origin.axis) return;
    const input=session.input;
    input.classList.remove("v-dragging-number");
    if (input.hasPointerCapture(session.pointer)) input.releasePointerCapture(session.pointer);
    if (cancel) input.value=String(session.origin.value);
    else if (Number(input.value)!==session.origin.value) input.dispatchEvent(new Event("change",{bubbles:true}));
    changed(false,input);
  };
  root.addEventListener("pointerdown",event=>{
    const input=event.target;
    if (!(input instanceof HTMLInputElement)||input.type!=="number"||input.disabled||input.readOnly||event.button!==0||event.pointerType!=="mouse") return;
    if (!input.title) input.title="드래그: 오른쪽·위로 증가, 왼쪽·아래로 감소 · Esc: 취소";
    const value=input.valueAsNumber;
    if (!Number.isFinite(value)) return;
    finish(false);
    drag={input,pointer:event.pointerId,origin:{x:event.clientX,y:event.clientY,value,axis:null},
      min:input.min?Number(input.min):-Number.MAX_SAFE_INTEGER,max:input.max?Number(input.max):Number.MAX_SAFE_INTEGER,step:Number(input.step)||1};
  },{signal,capture:true});
  window.addEventListener("pointermove",event=>{
    if (!drag||drag.pointer!==event.pointerId) return;
    if (!drag.input.isConnected||drag.input.disabled) {finish(true);return;}
    const before=drag.origin.axis;
    const value=dragImageNumber(drag.origin,event.clientX,event.clientY,drag.min,drag.max,drag.step);
    if (value===null) return;
    if (!before) {
      drag.input.classList.add("v-dragging-number");
      drag.input.setPointerCapture(event.pointerId);
      changed(true,drag.input);
    }
    event.preventDefault();
    drag.input.value=String(value);
    drag.input.dispatchEvent(new Event("input",{bubbles:true}));
  },{signal,capture:true});
  for (const eventName of ["pointerup","pointercancel","lostpointercapture"] as const) {
    window.addEventListener(eventName,event=>{if (drag?.pointer===(event as PointerEvent).pointerId) finish(eventName!=="pointerup");},{signal,capture:true});
  }
  window.addEventListener("keydown",event=>{
    if (!drag?.origin.axis||event.key!=="Escape") return;
    event.preventDefault();event.stopImmediatePropagation();finish(true);
  },{signal,capture:true});
  signal.addEventListener("abort",()=>finish(true),{once:true});
}

// 빨강·초록·파랑과 알파를 프로젝트의 십육진수 표현으로 변환합니다.
export function videoColorHex(r: number,g: number,b: number,a = 255): string {
  return "#" + [a,r,g,b].map(value=>Math.round(Math.min(255,Math.max(0,value))).toString(16).padStart(2,"0")).join("").toUpperCase();
}

// 밝기와 채도로 선택한 영역에서 빨강·초록·파랑을 구합니다.
function hsv(h: number,s: number,v: number): [number,number,number] {
  const unit=(n:number)=>{
    const k=(n+h/60)%6;
    return 255*v*(1-s*Math.max(0,Math.min(k,4-k,1)));
  };
  return [unit(5),unit(3),unit(1)];
}

// 현재 색을 색상환과 밝기 조절기가 조회할 수 있게 바꿉니다.
function rgb(r: number,g: number,b: number): [number,number,number] {
  const top=Math.max(r,g,b), low=Math.min(r,g,b), range=top-low;
  const h=!range?0:top===r?((g-b)/range+6)%6:top===g?(b-r)/range+2:(r-g)/range+4;
  return [h*60,top?range/top:0,top/255];
}

// 기존 색 선택 팝업처럼 스펙트럼, 색 채널, 십육진수와 알파를 함께 편집합니다.
export function createVideoPalette(container: HTMLElement, initial: string, alpha: boolean): () => string {
  const hex=node("input");hex.type="text";hex.className="v-hex-color";hex.setAttribute("aria-label","십육진수 색상");
  let a=alpha?parseInt(initial.slice(1,3),16):255;
  let [h,s,v]=rgb(parseInt(initial.slice(-6,-4),16),parseInt(initial.slice(-4,-2),16),parseInt(initial.slice(-2),16));
  const surface=node("div","v-color-spectrum"), marker=node("span","v-color-marker");
  surface.append(marker);
  surface.setAttribute("aria-label","채도와 밝기");
  const hue=node("input");hue.type="range";hue.min="0";hue.max="359";hue.setAttribute("aria-label","색상");
  const channels=node("div","v-color-fields"), fields: HTMLInputElement[]=[];
  for (const name of alpha?["R","G","B","A"]:["R","G","B"]) {
    const label=node("label","",name),input=node("input");
    input.type="number";input.min="0";input.max="255";input.step="1";input.setAttribute("aria-label",name);
    label.append(input);channels.append(label);fields.push(input);
  }
  const sample=node("span","v-color-sample");
  const hexRow=node("label","v-color-hex","색상 코드");hexRow.append(hex,sample);
  container.append(surface,hue,channels,hexRow);

  // 현재 스펙트럼 좌표를 모든 표시와 채널 필드에 반영합니다.
  const update=()=>{
    const [r,g,b]=hsv(h,s,v);
    const value=videoColorHex(r,g,b,a);
    hue.value=String(Math.round(h));
    surface.style.backgroundColor=`hsl(${h} 100% 50%)`;
    marker.style.left=`${s*100}%`;marker.style.top=`${(1-v)*100}%`;
    for (const [index,field] of fields.entries()) field.value=String(Math.round([r,g,b,a][index]));
    hex.value=alpha?value:`#${value.slice(-6)}`;
    sample.style.backgroundColor=`#${value.slice(-6)}${value.slice(1,3)}`;
  };

  // 입력이 유효할 때만 새 색상 상태를 반영합니다.
  const load=()=>{
    const code=hex.value.trim().replace(/^#/,"");
    if (!/^([\da-f]{6}|[\da-f]{8})$/i.test(code)) {update();return;}
    if (alpha&&code.length===8) a=parseInt(code.slice(0,2),16);
    [h,s,v]=rgb(parseInt(code.slice(-6,-4),16),parseInt(code.slice(-4,-2),16),parseInt(code.slice(-2),16));
    update();
  };
  // 포인터를 놓을 때까지 스펙트럼의 채도와 밝기를 따라갑니다.
  const pick=(event:PointerEvent)=>{
    const box=surface.getBoundingClientRect();
    s=Math.min(1,Math.max(0,(event.clientX-box.left)/box.width));
    v=1-Math.min(1,Math.max(0,(event.clientY-box.top)/box.height));update();
  };
  surface.addEventListener("pointerdown",event=>{if(event.button===0){surface.setPointerCapture(event.pointerId);pick(event);}});
  surface.addEventListener("pointermove",event=>{if(surface.hasPointerCapture(event.pointerId))pick(event);});
  hue.addEventListener("input",()=>{h=Number(hue.value);update();});
  hex.addEventListener("change",load);
  channels.addEventListener("change",()=>{
    const colors=fields.map(field=>Math.min(255,Math.max(0,field.valueAsNumber||0)));
    [h,s,v]=rgb(colors[0],colors[1],colors[2]);
    if(alpha)a=colors[3];update();
  });
  update();
  return ()=>{load();const [r,g,b]=hsv(h,s,v);return videoColorHex(r,g,b,a);};
}
