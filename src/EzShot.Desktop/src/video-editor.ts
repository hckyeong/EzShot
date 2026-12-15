import { dateFileName } from "./api";
import type { EditorContext } from "./api";
import { VideoFrameReader, type PreviewFrame } from "./video-frame-reader";
import { VideoSurface, VideoAudio } from "./video-preview";
import { VideoTimeline } from "./video-timeline";
import type { TimelineTarget, TrimRequest } from "./video-timeline";
import { bounds, clock, effectKind, effectNames, node } from "./video-types";
import type { Asset, CachedRange, CacheState, DrawTool, EffectStyle, Rect, VideoState, View } from "./video-types";
import { bindVideoNumberDrag, createVideoPalette, videoColorHex } from "./video-controls";
import { imageTextKey } from "./image-editor-controls";
import { VideoDraftSurface } from "./video-inspection";
import type { Stage, Guide, Draft } from "./video-inspection";
import { preserveVideoDropView, referencedVideoRects, videoCanvasBounds, videoDropLayout } from "./video-drop";
import type { VideoDropReady } from "./video-drop";
import "./video-editor.css";

const videoFilter = [{ name: "MP4 영상", extensions: ["mp4"] }];
type CanvasNavigation = { pointer: number; screen: Point } & (
  { kind: "pan"; view: View } |
  { kind: "marquee"; origin: Point; at: number; clips: string[] }
);
type InlineEdit = { input: HTMLTextAreaElement; rect: Rect; size: number; finish: (value: string|null)=>void };
type Picker = { buffer: ArrayBuffer; finish: (color: string|null)=>void };
type FrameRequest = { at: number; playing: boolean; generation: number };
type ColorProperty = "background"|"strokeColor"|"fillColor";
const handles = [[0,0],[1,0],[0,1],[1,1],[0,.5],[1,.5],[.5,0],[.5,1]];
type Point = { x: number; y: number };
type AssetDrag = { pointer: number; assetId: string; projectId: string; start: Point; latest: Point;
  moved: boolean; released?: Point; ready?: VideoDropReady; ids: string[] };
type Sketch = Point & { pointer: number; screenX: number; screenY: number; handle: number; effect?: string; tool: DrawTool; selection?: Promise<void> };

const template = `
<header class="v-top"><strong>영상 편집</strong><button data-act="new">새 편집</button>
<details class="v-menu"><summary>설정</summary><div><button data-act="ram">RAM 캐시</button><button data-act="project">자동 해상도·프레임률</button><button data-act="storage">영상 보관 위치·용량</button><button data-act="folder">보관 폴더 열기</button></div></details></header>
<main class="v-main"><section class="v-left" aria-label="영상 편집 작업공간"><div class="v-tabs">
<button data-act="program">편집본</button><button data-act="source">원본</button><i></i>
<details class="v-menu"><summary data-role="drawing">그리기</summary><div><button data-tool="Rectangle">사각형</button><button data-tool="Ellipse">원</button><button data-tool="Line">직선</button><button data-tool="Arrow">화살표</button><button data-tool="Text">텍스트</button></div></details>
<button data-tool="Mosaic">모자이크</button><button data-tool="Blur">흐림</button><button data-act="background-picker">배경색</button></div>
<div class="v-preview"><div class="v-effect-options" hidden></div><div class="v-viewport" tabindex="0" aria-label="영상 미리보기"><canvas class="v-frame"></canvas><div class="v-draft-tiles" hidden></div><canvas class="v-trim-preview" hidden></canvas><div class="v-guides"></div><div class="v-asset-drop" hidden></div><div class="v-selection-marquee" hidden></div><div class="v-notice">오른쪽 목록에서 영상을 선택하세요</div></div></div>
<div class="v-divider" role="separator" aria-label="미리보기와 타임라인 높이 조절" aria-orientation="horizontal" tabindex="0"><i></i></div>
<div class="v-transport"><button data-act="prev" title="이전 프레임 (←)">◀</button><button data-act="play" title="재생 / 일시정지 (Space)">재생</button><button data-act="next" title="다음 프레임 (→)">▶</button><i></i>
<button data-act="view-out">−</button><button data-act="view-in">+</button><button data-act="view-fit">화면 맞춤</button><i></i>
<label>미리보기 <select data-act="quality" aria-label="미리보기 화질"><option value="1">1/1</option><option value="2">1/2</option><option value="4">1/4</option><option value="8">1/8</option></select></label>
<label>FPS <input data-act="fps" list="v-fps" inputmode="numeric" aria-label="미리보기 FPS"><datalist id="v-fps"><option value="원본"><option value="24"><option value="30"><option value="48"><option value="60"><option value="120"></datalist></label>
<span class="v-placement-settings" hidden><i></i><label><input type="checkbox" data-act="aspect" checked> 비율 유지</label><button data-act="resetPlacement">원본 크기</button></span>
<i></i><button data-act="crop" title="영상 영역 자르기">영상 자르기</button><button data-act="resolution" title="캔버스 해상도 설정">빈 캔버스</button>
<span class="v-time">00:00:00.000 / 00:00:00.000</span></div>
<div class="v-timeline-panel"><div class="v-timeline-tools"><button data-act="select" title="선택 도구 (V)">선택</button><button data-act="cut-tool" title="타임라인 컷 도구 (C)">컷</button>
<details class="v-menu"><summary>편집</summary><div><button data-act="copy">복사 <kbd>Ctrl+C</kbd></button><button data-act="cut">잘라내기 <kbd>Ctrl+X</kbd></button><button data-act="paste">붙여넣기 <kbd>Ctrl+V</kbd></button></div></details>
<button data-act="undo" title="실행 취소 (Ctrl+Z)">↶</button><button data-act="redo" title="다시 실행 (Ctrl+Shift+Z)">↷</button><button data-act="snap">스냅</button><button data-act="time-out">−</button><button data-act="time-in">+</button><button data-act="time-fit">전체 맞춤</button><span class="v-cache-status" role="status" hidden title="녹색: RAM에 미리 렌더되어 바로 재생되는 구간 · 회색: 아직 렌더되지 않은 구간"><i><b></b></i><span></span></span></div>
<div class="v-timeline-root" aria-label="다중 트랙 타임라인"></div><div class="v-timeline-foot"><label>선택 클립 배속 <input data-act="speed" type="number" min=".01" step=".1" value="1"></label><label>목표 길이 (초) <input data-act="duration" type="number" min=".01" step=".1" value="0"></label></div></div></section>
<aside class="v-library"><h2>영상 캡처 목록</h2><div class="v-assets" role="listbox" aria-label="영상 캡처 목록" aria-multiselectable="true" tabindex="0"></div><div class="v-library-tools"><button data-act="insert">추가</button><button data-act="import">가져오기</button><details class="v-menu v-menu-up"><summary>⋯</summary><div><button data-act="deleteAssets">선택 원본 삭제 <kbd>Delete</kbd></button></div></details></div></aside></main>
<footer class="v-footer"><div><span class="v-status" role="status">영상 목록을 불러오는 중입니다.</span><progress class="v-progress" max="100" hidden></progress></div><button data-act="cancelExport" hidden>출력 취소</button><button data-act="export">내보내기</button><button data-act="close">닫기</button></footer><dialog class="v-dialog"></dialog>`;

// 독립 화면의 미리보기와 편집 조작을 기존 영상 호스트에 연결합니다.
export async function mountVideoEditor(root: HTMLElement, context: EditorContext): Promise<() => void> {
  const view = new VideoEditor(root, context);
  await view.open();
  return () => view.dispose();
}

class VideoEditor {
  private readonly surface: VideoSurface;
  private readonly audio: VideoAudio;
  private readonly tileSurface: VideoDraftSurface;
  private readonly trimSurface: VideoSurface;
  private trimWanted?: TrimRequest;
  private trimBusy = false;
  private trimGeneration = 0;
  private readonly frames: VideoFrameReader;
  private readonly timeline: VideoTimeline;
  private readonly viewport: HTMLElement;
  private readonly resize: ResizeObserver;
  private readonly selectedAssets = new Set<string>();
  private readonly thumbs = new Map<string, string>();
  private readonly thumbBusy = new Set<string>();
  private readonly thumbObserver: IntersectionObserver;
  private readonly events = new AbortController();
  private state?: VideoState;
  private queue: Promise<unknown> = Promise.resolve();
  private disposers: (() => void)[] = [];
  private disposed = false;
  private stage?: Stage;
  private navigation?: CanvasNavigation;
  private viewDraft?: View;
  private localTime = 0;
  private presented: number | null = null;
  private presentedGeneration = -1;
  private generation = 0;
  private frameBusy = false;
  private wanted?: FrameRequest;
  private playing = false;
  private playbackId = 0;
  private raf = 0;
  private cacheTimer = 0;
  private cachedRevision = -1;
  private cacheMemory: [number, number] = [0, 0];
  private cacheReadBusy = false;
  private exportTimer = 0;
  private anchor?: string;
  private tool: DrawTool = null;
  private crop = false;
  private sketch?: Sketch;
  private draft?: Draft;
  private draftWanted?: Record<string, unknown>;
  private draftBusy = false;
  private draftGeneration = 0;
  private style: EffectStyle = {};
  private inline?: InlineEdit;
  private picker?: Picker;
  private pickerGeneration = 0;
  private numericEffect?: string;
  private readonly clipInputs = new Map<HTMLInputElement, { ids: string[]; value: string }>();
  private height = 252;
  private assetDrag?: AssetDrag;
  private ignoreAssetClick = false;

  // 영상·오디오 출력과 입력 영역을 준비하고 창 수명에 연결합니다.
  constructor(private readonly root: HTMLElement, private readonly context: EditorContext) {
    root.classList.add("ez-video-editor");
    root.innerHTML = template;
    this.viewport = this.find(".v-viewport");
    this.surface = new VideoSurface(this.find("canvas.v-frame"));
    this.audio = new VideoAudio(context.api);
    this.frames = new VideoFrameReader(context.api);
    this.tileSurface = new VideoDraftSurface(this.find(".v-draft-tiles"));
    this.trimSurface = new VideoSurface(this.find("canvas.v-trim-preview"));
    this.timeline = new VideoTimeline(this.find(".v-timeline-root"), context.api, {
      run: (operation, args) => this.command(operation, args),
      seek: (at, commit) => this.seek(at, commit, true),
      interact: active => this.interact(active),
      trim: request => this.previewTrim(request),
      insertAsset: (id, target) => { void this.insert(id, target); },
      textEffect: id => { void this.textEffect(id); },
      status: message => this.status(message),
    });
    this.thumbObserver = new IntersectionObserver(entries => {
      for (const item of entries) {
        if (!item.isIntersecting || !(item.target instanceof HTMLElement)) continue;
        this.thumbObserver.unobserve(item.target);
        if (item.target.dataset.assetId) void this.thumbnail(item.target.dataset.assetId);
      }
    }, { root: this.find(".v-assets"), rootMargin: "100px" });
    this.resize = new ResizeObserver(() => { this.placeStage(); this.drawGuides(); });
    this.resize.observe(this.viewport);
    const options = { signal: this.events.signal };
    root.addEventListener("click", this.clicked, options);
    root.addEventListener("change", this.changed, options);
    root.addEventListener("focusin", event => {
      const field = event.target;
      if (field instanceof HTMLInputElement && ["speed", "duration"].includes(field.dataset.act ?? "")) {
        this.clipInputs.set(field, { ids: [...(this.state?.selection.clipIds ?? [])], value: field.value });
      }
    }, options);
    root.addEventListener("focusout", event => {
      if (event.target instanceof HTMLInputElement) this.clipInputs.delete(event.target);
    }, options);
    root.addEventListener("input", this.numberInputChanged, options);
    bindVideoNumberDrag(root, options.signal, (active,input)=>this.startNumericEffect(active,input));
    root.addEventListener("keydown", this.keys, options);
    this.find(".v-assets").addEventListener("pointerdown", this.assetDown, options);
    root.addEventListener("pointermove", this.assetMove, options);
    root.addEventListener("pointerup", this.assetUp, options);
    root.addEventListener("pointercancel", this.cancelAssetDrag, options);
    root.addEventListener("lostpointercapture", event => {
      if (this.assetDrag?.pointer === event.pointerId && !this.assetDrag.released) this.cancelAssetDrag();
    }, options);
    window.addEventListener("blur", this.cancelAssetDrag, options);
    this.viewport.addEventListener("pointerdown", this.canvasDown, options);
    this.viewport.addEventListener("pointermove", this.canvasMove, options);
    this.viewport.addEventListener("pointerup", this.canvasUp, options);
    this.viewport.addEventListener("pointercancel", this.canvasCancel, options);
    this.viewport.addEventListener("lostpointercapture", event => {
      if (this.navigation?.pointer === event.pointerId) this.canvasCancel();
    }, options);
    this.viewport.addEventListener("dblclick", this.canvasDouble, options);
    this.viewport.addEventListener("contextmenu", event=>{
      if (this.picker) {event.preventDefault();this.finishPicker(null);}
    },options);
    this.viewport.addEventListener("wheel", event => {
      if (event.ctrlKey) { event.preventDefault(); void this.viewZoom(event.deltaY < 0 ? 1.15 : 1 / 1.15); }
    }, { ...options, passive: false });
    this.find(".v-divider").addEventListener("pointerdown", this.divider, options);
  }

  // 외부에서 전달된 경로와 다시 열린 창의 요청을 동일하게 받습니다.
  async open(): Promise<void> {
    this.disposers = await Promise.all([
      this.context.onOpen(payload => this.openPayload(payload)),
      this.context.api.onFileDrop((paths, position) => { void this.externalDrop(paths, position); }),
    ]);
    await this.openPayload(this.context.initial);
    this.cacheTimer = window.setInterval(() => { void this.refreshCache(); }, 260);
  }

  // 최초 전달된 파일 목록을 기존 열기 계약으로 정규화합니다.
  private openPayload(payload: unknown): Promise<void> {
    const args = Array.isArray(payload) ? { paths: payload } : payload && typeof payload === "object" ? payload : {};
    return this.update("video.open", args, true);
  }

  // 클릭한 활성 텍스트가 더 위의 영상 레이어에 가려졌는지 먼저 판정합니다.
  private canvasDouble = (event: MouseEvent): void => {
    const state=this.state, at=this.presented, point=this.world(event.clientX,event.clientY);
    if (!state||state.sourceMode||at===null||!point||this.inline||this.picker||this.tool&&this.tool!=="Text") return;
    const hits=(rect:Rect)=>point.x>=rect.x&&point.y>=rect.y&&point.x<=rect.x+rect.width&&point.y<=rect.y+rect.height;
    for (const layer of [...state.layerOrder].reverse()) {
      const effect=state.effects.find(item=>item.trackId===layer&&item.isVisible&&item.start<=at&&at<item.end&&hits(item));
      if (effect&&state.effectTracks.find(track=>track.id===layer)?.isVisible) {
        if (effectKind(effect)==="Text") {event.preventDefault();void this.textEffect(effect.id);}
        return;
      }
      if (state.clips.some(item=>item.trackId===layer&&item.start<=at&&at<item.end&&state.placements.some(placement=>placement.id===item.placementId&&hits(placement)))) return;
    }
  };

  // 화면 안의 텍스트는 원래 프레임에서 실제 입력을 받고 확정 전에는 프로젝트를 바꾸지 않습니다.
  private readInline(text:string,rect:Rect,size:number):Promise<string|null> {
    if (this.inline) return Promise.resolve(null);
    const input=node("textarea","v-inline-text");
    input.value=text;input.setAttribute("aria-label","텍스트 내용");input.spellcheck=false;
    this.viewport.append(input);
    return new Promise(resolve=>{
      // 자동 높이를 맞춘 뒤 Enter·Shift+Enter·IME 입력을 따로 처리합니다.
      const update=()=>{input.style.height="auto";input.style.height=`${Math.max(30,input.scrollHeight+2)}px`;};
      // 입력 종료 시 캔버스 키보드 포커스를 복원합니다.
      const finish=(value:string|null)=>{
        if (this.inline?.input!==input) return;
        this.inline=undefined;input.remove();
        if (!this.disposed) this.viewport.focus({preventScroll:true});
        resolve(value);
      };
      this.inline={input,rect,size,finish};
      input.addEventListener("input",update);
      input.addEventListener("keydown",event=>{
        const command=imageTextKey(event.key,event.shiftKey,event.isComposing||event.keyCode===229);
        if (!command) return;
        event.preventDefault();event.stopPropagation();finish(command==="apply"?input.value:null);
      });
      this.positionInline();update();input.focus({preventScroll:true});input.select();
      this.status("텍스트 입력 · Enter: 확정 · Shift+Enter: 줄바꿈 · Esc: 취소");
    });
  }

  // 확대나 화면 맞춤 뒤에도 글자 입력 상자가 원래 세계 좌표를 따릅니다.
  private positionInline():void {
    const item=this.inline, stage=this.stage, canvas=this.state?.canvas;
    if (!item||!stage||!canvas) return;
    const x=stage.left+(item.rect.x-canvas.x)*stage.scale;
    const y=stage.top+(item.rect.y-canvas.y)*stage.scale;
    Object.assign(item.input.style,{left:`${x}px`,top:`${y}px`,width:`${Math.max(80,item.rect.width*stage.scale)}px`,
      fontSize:`${Math.min(256,Math.max(8,item.size*stage.scale))}px`});
  }

  // 스타일 드래그는 현재 효과에 실제 타일 초안을 준비하지만 이력 변경은 놓을 때뿐입니다.
  private startNumericEffect(active:boolean,input:HTMLInputElement):void {
    if (active) {
      const selection=this.state?.selection.primary;
      if (!input.dataset.style||this.tool||!selection?.isEffect) return;
      this.stop();this.tileSurface.clear();this.numericEffect=selection.id;this.interact(true);
    } else if (this.numericEffect&&input.dataset.style) {
      this.numericEffect=undefined;this.draft=undefined;this.draftWanted=undefined;this.draftGeneration++;
      this.interact(false);this.requestFrame(this.localTime);this.drawGuides();
    }
  }

  // 숫자 이동의 마지막 값을 기존 효과 스타일 초안에 전달합니다.
  private numberInputChanged=(event:Event):void=>{
    const field=event.target;
    if (!this.numericEffect||!(field instanceof HTMLInputElement)||!field.dataset.style||!Number.isFinite(field.valueAsNumber)) return;
    const value=field.dataset.style==="opacity"?field.valueAsNumber/100:field.valueAsNumber;
    this.draftWanted={kind:"style",id:this.numericEffect,style:{[field.dataset.style]:value}};
    void this.previewDraft();
  };

  // 선택한 색상은 확정 버튼에서만 현재 효과 또는 배경에 반영합니다.
  private async editColor(property:ColorProperty):Promise<void> {
    const selected=this.state?.effects.find(effect=>effect.id===this.state?.selection.primary?.id);
    const tool=this.tool;
    const alpha=property!=="background";
    let value=property==="background"?this.state?.backgroundColor??"#FF000000":
      (tool?this.style:selected?.style??this.style)[property]??(property==="strokeColor"?"#FFFF453A":"#00FFFFFF");
    const title=property==="background"?"배경색":property==="strokeColor"?"선색":"채움색";
    while (!this.disposed) {
      let sample=false;
      let read=()=>value;
      const result=await this.dialog(title,panel=>{
        read=createVideoPalette(panel,value,alpha);
        const button=node("button","","스포이드");button.type="button";
        button.addEventListener("click",()=>{sample=true;this.find<HTMLDialogElement>(".v-dialog").close("sample");});
        panel.append(button);
      },"확정");
      if (sample) {
        const picked=await this.pickColor();
        if (!picked) return;
        value=picked;
        continue;
      }
      if (!result) return;
      if (property==="background") await this.command("background",{color:read()});
      else if (tool&&tool===this.tool) {
        this.style={...this.style,[property]:read()};
        await this.update("video.preferences",{effectStyle:this.style});
      } else if (selected?.id===this.state?.selection.primary?.id&&selected) {
        await this.command("effectStyle",{id:selected.id,style:{[property]:read()}});
      }
      return;
    }
  }

  // 스포이드는 현재 합성 프레임만 읽고 ESC 또는 오른쪽 클릭에서 취소합니다.
  private async pickColor():Promise<string|null> {
    if (!this.state?.displayDuration||this.state.sourceMode) return null;
    this.stop();
    const generation=++this.pickerGeneration;
    const buffer=await this.context.api.bytes("video.frame",{at:this.presented??this.localTime});
    if (this.disposed||generation!==this.pickerGeneration||buffer.byteLength<24) return null;
    this.viewport.classList.add("v-eyedropper");
    this.viewport.focus({preventScroll:true});
    this.status("스포이드: 캔버스의 색상을 클릭하세요. Esc 또는 오른쪽 클릭으로 취소합니다.");
    return new Promise(resolve=>{this.picker={buffer,finish:resolve};});
  }

  // 표시 배율을 역변환하여 캐시된 실제 합성 픽셀의 RGB 값을 읽습니다.
  private sampleCanvasColor(x:number,y:number):void {
    const picker=this.picker, point=this.world(x,y), base=this.state?.canvas;
    if (!picker||!point||!base) return;
    const u=(point.x-base.x)/base.width,v=(point.y-base.y)/base.height;
    if (u<0||u>=1||v<0||v>=1) return;
    const header=new DataView(picker.buffer), width=header.getInt32(0,true), height=header.getInt32(4,true), stride=header.getInt32(8,true);
    const offset=24+Math.floor(v*height)*stride+Math.floor(u*width)*4;
    if (offset<24||offset+3>=picker.buffer.byteLength) return;
    this.finishPicker(videoColorHex(header.getUint8(offset+2),header.getUint8(offset+1),header.getUint8(offset)));
  }

  // 샘플 메모리와 임시 입력 상태를 함께 해제합니다.
  private finishPicker(color:string|null):void {
    this.pickerGeneration++;
    const request=this.picker;this.picker=undefined;
    this.viewport.classList.remove("v-eyedropper");
    request?.finish(color);
  }

  // 고정 화면 요소를 검증하여 가져옵니다.
  private find<T extends HTMLElement>(selector: string): T {
    const result = this.root.querySelector<T>(selector);
    if (!result) throw new Error("영상 편집 화면 요소를 찾을 수 없습니다.");
    return result;
  }

  // 편집 응답을 입력 순서로 적용하고 렌더 요청은 별도로 병합합니다.
  private async update(method: string, args: unknown = {}, preview = false): Promise<void> {
    const next = this.queue.then(async () => {
      if (this.disposed) return;
      const result = await this.context.api.call<VideoState>(method, args);
      if (!this.disposed) this.apply(result, preview);
    });
    this.queue = next.catch(() => undefined);
    try { await next; } catch (error) { this.status(String(error)); }
  }

  // 편집 모델에 변경을 전달하고 재생 중이면 해당 편집을 확정하기 전에 멈춥니다.
  private async command(operation: string, args: Record<string, unknown> = {}): Promise<void> {
    if (!["select","clearSelection","selectAll","selectItems","selectPlacements","seek","view","timelineZoom","copy"].includes(operation)) this.stop();
    await this.update("video.command", { operation, ...args }, operation === "seek");
  }

  // 호스트 상태와 달라진 장면에만 새 프레임을 요청합니다.
  private apply(next: VideoState, preview: boolean): void {
    const old = this.state;
    this.state = next;
    if (this.assetDrag && this.assetDrag.projectId !== next.projectId) this.cancelAssetDrag();
    if (!old) { this.style = { ...next.effectStyle }; this.height = next.timelineHeight ?? 252; }
    this.timeline.snap = next.snap ?? this.timeline.snap;
    if (!this.playing) this.localTime = next.position;
    const changed = !old || old.projectId !== next.projectId || old.revision !== next.revision ||
      old.sourceMode !== next.sourceMode || old.sourceAsset !== next.sourceAsset || old.divisor !== next.divisor || old.fps !== next.fps;
    if (changed) { this.generation++; this.timeline.setCached([]); this.showCache([]); this.cachedRevision = -1; }
    this.root.style.setProperty("--video-timeline-height", `${this.height}px`);
    this.timeline.setPosition(next.sourceMode ? 0 : this.localTime);
    this.timeline.render(next);
    this.renderAssets(); this.effectOptions(); this.placeStage(); this.controls(); this.drawGuides();
    if (next.message) this.status(next.message);
    else if (!old) this.status("목록의 영상을 타임라인으로 끌어 놓으세요. 편집은 자동 저장됩니다.");
    if (preview || changed) this.requestFrame(this.localTime);
  }

  // 현재 탭과 선택 상태에 맞춰 기존 도구 컨트롤을 갱신합니다.
  private controls(): void {
    const state = this.state;
    if (!state) return;
    const selected = state.clips.filter(clip => state.selection.clipIds.includes(clip.id));
    for (const [name, active] of Object.entries({ undo: state.canUndo, redo: state.canRedo,
      source: !!state.sourceAsset || !!this.selectedAssets.size, insert: !!state.sourceAsset || !!this.selectedAssets.size,
      play: state.displayDuration > 0, export: state.duration > 0 && !this.exportTimer })) {
      this.find<HTMLButtonElement>(`[data-act="${name}"]`).disabled = !active;
    }
    for (const [name, active] of Object.entries({ program: !state.sourceMode, source: state.sourceMode, crop: this.crop,
      select: !this.timeline.razor, "cut-tool": this.timeline.razor, snap: this.timeline.snap })) {
      this.find(`[data-act="${name}"]`).setAttribute("aria-pressed", String(active));
    }
    this.find("[data-act=play]").textContent = this.playing ? "일시정지" : "재생";
    this.find<HTMLSelectElement>("[data-act=quality]").value = String(state.divisor);
    this.find<HTMLInputElement>("[data-act=fps]").value = state.fps ? String(state.fps) : "원본";
    this.find("[data-act=resolution]").textContent = state.canvas.width ? `${state.canvas.width} × ${state.canvas.height}` : "빈 캔버스";
    const speed = this.find<HTMLInputElement>("[data-act=speed]"), duration = this.find<HTMLInputElement>("[data-act=duration]");
    speed.disabled = duration.disabled = !selected.length;
    const primary = selected.find(clip => clip.id === state.selection.primary?.id) ?? selected[0];
    for (const [field, values, empty] of [
      [speed, selected.map(clip => clip.playbackSpeed), "1"],
      [duration, selected.map(clip => clip.end - clip.start), "0"],
    ] as const) {
      const mixed = new Set(values).size > 1;
      field.placeholder = mixed ? "여러 값" : "";
      if (document.activeElement !== field && !field.classList.contains("v-dragging-number")) {
        field.value = mixed ? "" : values.length ? String(values[0]) : empty;
      }
    }
    this.find(".v-placement-settings").hidden = !selected.length || state.sourceMode;
    this.find<HTMLInputElement>("[data-act=aspect]").checked = state.placements.find(p => p.id === primary?.placementId)?.preserveAspect ?? state.preserveAspect ?? true;
    this.find(".v-notice").hidden = state.displayDuration > 0;
    this.showTime();
  }

  // 재생 중에는 시간자와 영상만 바꿉니다.
  private showTime(): void { this.find(".v-time").textContent = `${clock(this.localTime)} / ${clock(this.state?.displayDuration ?? 0)}`; }

  // 선택한 도형에 필요한 속성만 캔버스 위에 배치합니다.
  private effectOptions(): void {
    const host = this.find(".v-effect-options");
    const effect = this.state?.effects.find(item => item.id === this.state?.selection.primary?.id);
    const kind = this.tool ?? (effect ? effectKind(effect) : null);
    this.find("[data-role=drawing]").textContent = this.tool && !["Mosaic","Blur"].includes(this.tool) ? effectNames[this.tool] : "그리기";
    for (const button of this.root.querySelectorAll<HTMLElement>("[data-tool]"))
      button.setAttribute("aria-pressed", String(button.dataset.tool === this.tool));
    if (!kind || this.state?.sourceMode) { host.hidden = true; host.replaceChildren(); return; }
    host.hidden = false;
    const style = !this.tool && effect ? effect.style : this.style;
    const fields: [string, keyof EffectStyle, "number"|"checkbox", number|boolean, number?,number?][] = [];
    const options = node("div","v-effect-fields");
    if (kind !== "Mosaic" && kind !== "Blur") {
      const stroke=node("button","","선색");stroke.dataset.act="stroke-picker";options.append(stroke);
      if (kind==="Rectangle"||kind==="Ellipse") {const fill=node("button","","채움색");fill.dataset.act="fill-picker";options.append(fill);}
      if (kind!=="Text") fields.push(["선 굵기","strokeWidth","number",style.strokeWidth??4,0,1000]);
    } else fields.push(["강도","strength","number",style.strength??16,1,256]);
    fields.push(["불투명도 %","opacity","number",(style.opacity??1)*100,0,100]);
    if (kind==="Text") fields.push(["글자 크기","fontSize","number",style.fontSize??32,1,1000]);
    if (kind==="Arrow") fields.push(["시작 화살표","arrowAtStart","checkbox",style.arrowAtStart??false],["끝 화살표","arrowAtEnd","checkbox",style.arrowAtEnd??true]);
    for (const [title,key,type,value,min,max] of fields) {
      const input = node("input");
      input.type = type; input.dataset.style = key; input.value = String(value);
      if (type === "checkbox") input.checked = Boolean(value);
      if (type === "number") { input.step="1";input.min=String(min);input.max=String(max); }
      options.append(this.label(title,input));
    }
    if (kind==="Text") {
      options.append(node("span","","Noto Sans KR · 일반"));
      const alignment=node("select");alignment.dataset.style="textAlignment";alignment.setAttribute("aria-label","텍스트 정렬");
      for (const [value,label] of [["Left","왼쪽 정렬"],["Center","가운데 정렬"],["Right","오른쪽 정렬"]]) {
        const option=node("option","",label);option.value=value;alignment.append(option);
      }
      alignment.value=style.textAlignment??"Left";options.append(alignment);
      if (effect) { const button = node("button","","내용 편집"); button.dataset.act = "effect-text"; options.append(button); }
    }
    host.replaceChildren(node("strong","v-effect-heading",effectNames[kind]), options);
  }

  // 목록은 복수 선택과 썸네일을 그대로 표시하고 문구는 텍스트 노드로 전달합니다.
  private renderAssets(): void {
    const assets = this.state?.assets ?? [], root = this.find(".v-assets");
    this.thumbObserver.disconnect();
    for (const id of this.selectedAssets) if (!assets.some(item => item.id === id)) this.selectedAssets.delete(id);
    root.replaceChildren(...assets.map(asset => {
      const row = node("div","v-asset");
      row.dataset.assetId = asset.id; row.draggable = false; row.setAttribute("role","option");
      row.setAttribute("aria-selected", String(this.selectedAssets.has(asset.id)));
      row.classList.toggle("missing", !asset.available);
      const thumb = node("div","v-thumb","▣"), url = this.thumbs.get(asset.id);
      if (url) { const image = node("img"); image.alt = ""; image.src = url; image.draggable = false; thumb.replaceChildren(image); }
      const labels = node("div","v-asset-text");
      labels.append(node("strong","",asset.name), node("span","",asset.available
        ? `${asset.width} × ${asset.height} · ${clock(asset.duration)}` : "원본 없음"),
        node("span","",new Date(asset.createdAt).toLocaleString("ko-KR")));
      row.append(thumb, labels);
      if (!url && asset.available) this.thumbObserver.observe(row);
      return row;
    }));
  }

  // 목록 클릭은 그대로 두고 이동 임계값을 넘은 원본만 내부 합성 드래그로 전환합니다.
  private assetDown = (event: PointerEvent): void => {
    if (event.button !== 0 || this.assetDrag || !this.state || !(event.target instanceof Element)) return;
    const id = event.target.closest<HTMLElement>(".v-asset")?.dataset.assetId;
    const asset = this.state.assets.find(item => item.id === id);
    if (!asset?.available) return;
    this.ignoreAssetClick = false;
    const point = { x: event.clientX, y: event.clientY };
    this.assetDrag = { pointer: event.pointerId, assetId: asset.id, projectId: this.state.projectId,
      start: point, latest: point, moved: false, ids: [] };
  };

  // HTML 파일 드래그 대신 창 루트의 포인터 캡처로 캔버스·타임라인까지 추적합니다.
  private assetMove = (event: PointerEvent): void => {
    const drag = this.assetDrag;
    if (!drag || drag.pointer !== event.pointerId || drag.released) return;
    drag.latest = { x: event.clientX, y: event.clientY };
    if (!drag.moved) {
      if (Math.hypot(event.clientX - drag.start.x, event.clientY - drag.start.y) < 6) return;
      drag.moved = true; this.stop(); this.canvasCancel();
      this.tool = null; this.crop = false;
      if (!this.selectedAssets.has(drag.assetId)) {
        if (!event.ctrlKey && !event.metaKey) this.selectedAssets.clear();
        this.selectedAssets.add(drag.assetId);
      }
      drag.ids = this.state!.assets.filter(asset => asset.available && this.selectedAssets.has(asset.id)).map(asset => asset.id);
      this.root.setPointerCapture(drag.pointer);
      this.find(".v-assets").focus({ preventScroll: true });
      this.renderAssets(); this.controls(); this.effectOptions();
      void this.prepareAssetDrag(drag);
    }
    event.preventDefault();
    if (drag.ready) this.showAssetDrop(drag);
  };

  // 실제 표시 치수를 한 번 준비하며 그동안 놓은 좌표와 편집본 재생 위치를 보존합니다.
  private async prepareAssetDrag(drag: AssetDrag): Promise<void> {
    try {
      await this.queue;
      if (drag !== this.assetDrag || this.disposed) return;
      if (this.state?.sourceMode) await this.update("video.program", {}, true);
      if (drag !== this.assetDrag || this.state?.projectId !== drag.projectId) return;
      drag.ready = await this.context.api.call<VideoDropReady>("video.prepareDrop", { projectId: drag.projectId, assetIds: drag.ids });
      if (drag !== this.assetDrag || this.disposed || this.state?.projectId !== drag.ready.projectId) return;
      if (drag.released) void this.commitAssetDrop(drag);
      else this.showAssetDrop(drag);
    } catch (error) { if (drag === this.assetDrag) { this.cancelAssetDrag(); this.status(String(error)); } }
  }

  // 준비 전의 빠른 놓기도 보관하고 단순 클릭은 기존 원본 선택에 맡깁니다.
  private assetUp = (event: PointerEvent): void => {
    const drag = this.assetDrag;
    if (!drag || drag.pointer !== event.pointerId) return;
    if (!drag.moved) { this.assetDrag = undefined; return; }
    drag.released = drag.latest = { x: event.clientX, y: event.clientY };
    this.ignoreAssetClick = true;
    window.setTimeout(() => { this.ignoreAssetClick = false; }, 0);
    if (this.root.hasPointerCapture(drag.pointer)) this.root.releasePointerCapture(drag.pointer);
    if (drag.ready) void this.commitAssetDrop(drag);
  };

  // 캔버스와 타임라인의 보이는 영역만 드롭 대상으로 판정합니다.
  private assetDropTarget(point: Point): "canvas" | "timeline" | null {
    for (const [kind, element] of [["canvas", this.viewport], ["timeline", this.timeline.root]] as const) {
      const rect = element.getBoundingClientRect();
      if (point.x >= rect.left && point.x <= rect.right && point.y >= rect.top && point.y <= rect.bottom) return kind;
    }
    return null;
  }

  // 원본 썸네일과 전체 영상의 예정 경계를 표시하되 실제 프레임·이력은 변경하지 않습니다.
  private showAssetDrop(drag: AssetDrag): void {
    const host = this.find(".v-asset-drop"), state = this.state, ready = drag.ready;
    host.replaceChildren(); host.hidden = true;
    if (!state || !ready || drag !== this.assetDrag) return;
    const target = this.assetDropTarget(drag.latest);
    if (!target) return;
    if (target === "timeline") {
      const at = this.timeline.targetAt(drag.latest.x, drag.latest.y).at;
      this.status(`${ready.items.length}개 영상 · ${clock(at)}에 추가`); return;
    }
    const stage = this.stage;
    if (!stage) { this.status(`${ready.items.length}개 영상으로 편집 시작`); return; }
    const point = this.world(drag.latest.x, drag.latest.y)!;
    const layout = videoDropLayout(state, ready.items, point, 24 / stage.scale);
    host.hidden = false;
    for (const [index, rect] of layout.placements.entries()) {
      const ghost = node("div", "v-asset-ghost"), url = this.thumbs.get(ready.items[index].id);
      Object.assign(ghost.style, { left: `${stage.left + (rect.x - state.canvas.x) * stage.scale}px`,
        top: `${stage.top + (rect.y - state.canvas.y) * stage.scale}px`, width: `${rect.width * stage.scale}px`, height: `${rect.height * stage.scale}px` });
      if (url) { const image = node("img"); image.src = url; image.alt = ""; ghost.append(image); }
      host.append(ghost);
    }
    this.paintCanvasExtent(host, layout.canvas);
    this.status(`${ready.items.length}개 영상 · ${clock(ready.at)} · 캔버스 ${layout.canvas.width} × ${layout.canvas.height}`);
  }

  // 놓은 대상의 시간·좌표를 고정하고 한 번의 편집으로 독립 영상 트랙들을 추가합니다.
  private async commitAssetDrop(drag: AssetDrag): Promise<void> {
    if (drag !== this.assetDrag || !drag.ready || !drag.released || !this.state) return;
    const ready = drag.ready, target = this.assetDropTarget(drag.released), before = this.state;
    const stage = this.stage;
    const point = this.world(drag.released.x, drag.released.y) ?? { x: 0, y: 0 };
    const spacing = stage ? 24 / stage.scale : 24;
    const args = target === "timeline" ? this.timeline.targetAt(drag.released.x, drag.released.y) : { at: ready.at, ...point, spacing };
    const layout = target === "canvas" ? videoDropLayout(before, ready.items, point, spacing) : null;
    this.cancelAssetDrag();
    if (!target || before.projectId !== drag.projectId) return;
    const retained = layout && stage && before.clips.length ? preserveVideoDropView(before.canvas, layout.canvas, stage,
      this.viewport.clientWidth, this.viewport.clientHeight) : undefined;
    if (retained && retained.zoom >= .05 && retained.zoom <= 16) this.viewDraft = retained;
    try {
      await this.update("video.insert", { projectId: drag.projectId, assetIds: ready.items.map(item => item.id), ...args }, true);
      if (this.viewDraft && this.state?.projectId === drag.projectId && this.state.clips.length === before.clips.length + ready.items.length)
        await this.command("view", this.viewDraft);
      await this.fitTimeline();
    } finally { this.viewDraft = undefined; this.placeStage(); this.drawGuides(); }
  }

  // 취소·문서 교체·창 종료 시 준비 중인 드래그와 표시만 버립니다.
  private cancelAssetDrag = (): void => {
    const drag = this.assetDrag; this.assetDrag = undefined;
    if (drag && this.root.hasPointerCapture(drag.pointer)) this.root.releasePointerCapture(drag.pointer);
    const host = this.find(".v-asset-drop"); host.replaceChildren(); host.hidden = true;
  };

  // 현재 표시 배율로 전체 캔버스의 확장·축소 예정 경계와 픽셀 치수를 그립니다.
  private paintCanvasExtent(host: HTMLElement, rect: Rect): void {
    if (!this.stage || !this.state) return;
    const stage = this.stage, canvas = this.state.canvas, box = node("div", "v-canvas-extent");
    Object.assign(box.style, { left: `${stage.left + (rect.x - canvas.x) * stage.scale}px`, top: `${stage.top + (rect.y - canvas.y) * stage.scale}px`,
      width: `${rect.width * stage.scale}px`, height: `${rect.height * stage.scale}px` });
    box.append(node("span", "", `${rect.width} × ${rect.height} px`)); host.append(box);
  }

  // 보이는 목록의 작은 썸네일만 요청하고 브라우저의 객체 URL을 재사용합니다.
  private async thumbnail(id: string): Promise<void> {
    if (this.thumbBusy.has(id) || this.thumbs.has(id)) return;
    this.thumbBusy.add(id);
    try {
      const data = await this.context.api.bytes("video.thumbnail",{assetId:id});
      if (this.disposed || !data.byteLength) return;
      const url = URL.createObjectURL(new Blob([data]));
      this.thumbs.set(id,url);
      if (this.thumbs.size > 128) {
        const first = this.thumbs.keys().next().value!;
        URL.revokeObjectURL(this.thumbs.get(first)!); this.thumbs.delete(first);
      }
      const visible = [...this.find(".v-assets").children].find(child => (child as HTMLElement).dataset.assetId === id)?.querySelector(".v-thumb");
      if (visible) { const image = node("img"); image.alt = ""; image.src = url; image.draggable = false; visible.replaceChildren(image); }
    } catch { /* 썸네일 실패 시 기본 아이콘을 유지합니다. */ }
    finally { this.thumbBusy.delete(id); }
  }

  // 수정키는 목록 선택만 바꾸고 일반 클릭에서만 원본 뷰를 엽니다.
  private async chooseAsset(asset: Asset, event: MouseEvent): Promise<void> {
    const assets = this.state?.assets ?? [];
    this.find(".v-assets").focus({preventScroll:true});
    if (event.shiftKey && this.anchor) {
      const a = assets.findIndex(item => item.id === this.anchor), b = assets.indexOf(asset);
      if (a >= 0) {
        if (!event.ctrlKey && !event.metaKey) this.selectedAssets.clear();
        for (const item of assets.slice(Math.min(a,b),Math.max(a,b)+1)) this.selectedAssets.add(item.id);
      }
    } else if (event.ctrlKey || event.metaKey) {
      if (!this.selectedAssets.delete(asset.id)) this.selectedAssets.add(asset.id);
      this.anchor = asset.id;
    } else { this.selectedAssets.clear(); this.selectedAssets.add(asset.id); this.anchor = asset.id; }
    this.renderAssets(); this.controls();
    if (!event.shiftKey && !event.ctrlKey && !event.metaKey && asset.available) {
      this.stop(); await this.update("video.source",{assetId:asset.id},true);
    }
  }

  // 캔버스 원본 크기와 별도로 미리보기의 맞춤 비율을 적용합니다.
  private placeStage(): void {
    const state = this.state;
    if (!state?.canvas.width || !state.canvas.height) { this.stage = undefined; return; }
    const fit = Math.min(this.viewport.clientWidth / state.canvas.width, this.viewport.clientHeight / state.canvas.height);
    if (!(fit > 0)) return;
    const view = this.viewDraft ?? state.view;
    const scale = fit * (state.sourceMode ? 1 : view.zoom);
    const width = state.canvas.width * scale, height = state.canvas.height * scale;
    const left = (this.viewport.clientWidth-width)/2+(state.sourceMode ? 0 : view.offsetX);
    const top = (this.viewport.clientHeight-height)/2+(state.sourceMode ? 0 : view.offsetY);
    this.stage = {scale,left,top};
    this.tileSurface.layout(this.stage,state.canvas); this.positionInline();
    Object.assign(this.find(".v-frame").style,{left:`${left}px`,top:`${top}px`,width:`${width}px`,height:`${height}px`});
  }

  // 캔버스 배치 입력을 서버의 세계 좌표로 바꿉니다.
  private world(x: number, y: number): Point | null {
    const state = this.state, stage = this.stage;
    if (!state || !stage) return null;
    const rect = this.viewport.getBoundingClientRect();
    return {x:state.canvas.x+(x-rect.left-stage.left)/stage.scale,y:state.canvas.y+(y-rect.top-stage.top)/stage.scale};
  }

  // 출력된 프레임 시각과 동일한 시점에만 선택 틀과 가이드를 표시합니다.
  private drawGuides(): void {
    const host = this.find(".v-guides"), state = this.state, at = this.presented;
    host.replaceChildren();
    if (!state || !this.stage || state.sourceMode || at === null || this.presentedGeneration !== this.generation) return;
    const selected = new Set(state.selection.clipIds);
    if (this.navigation?.kind === "marquee") for (const id of this.navigation.clips) selected.add(id);
    const ids = new Set(state.clips.filter(c => selected.has(c.id) && c.start <= at && at < c.end).map(c => c.placementId));
    const placements = this.draft?.placements ?? state.placements.filter(p => ids.has(p.id));
    const group = bounds(placements);
    if (group) {
      if (placements.length > 1) for (const placement of placements) this.paintOutline(host,placement,false);
      this.paintOutline(host,group,true);
    }
    const effect = this.draft?.effect ?? state.effects.find(item => state.selection.effectIds.includes(item.id) && item.start <= at && at < item.end);
    if (effect) this.paintOutline(host,effect,true,effect.id);
    if (this.draft?.vertical) this.paintSnap(host,this.draft.vertical,true);
    if (this.draft?.horizontal) this.paintSnap(host,this.draft.horizontal,false);
    if (this.draft?.placements.length) {
      const next = videoCanvasBounds(referencedVideoRects(state).map(rect => {
        const id = (rect as { id?: string }).id;
        return this.draft!.placements.find(item => item.id === id) ?? rect;
      }));
      if (next && (next.x !== state.canvas.x || next.y !== state.canvas.y || next.width !== state.canvas.width || next.height !== state.canvas.height))
        this.paintCanvasExtent(host, next);
    }
  }

  // 기존 모서리 네 개와 변 중앙 네 개를 동일한 번호로 연결합니다.
  private paintOutline(host: HTMLElement, rect: Rect, interactive: boolean, effect?: string): void {
    const stage = this.stage!, canvas = this.state!.canvas;
    const box = node("div",interactive ? "v-outline" : "v-outline v-inner-outline");
    Object.assign(box.style,{left:`${stage.left+(rect.x-canvas.x)*stage.scale}px`,top:`${stage.top+(rect.y-canvas.y)*stage.scale}px`,
      width:`${rect.width*stage.scale}px`,height:`${rect.height*stage.scale}px`});
    if (interactive) {
      box.dataset.box = "true";
      if (effect) box.dataset.effect = effect;
      for (const [index,[x,y]] of handles.entries()) {
        const grip = node("i","v-handle");
        grip.dataset.handle = String(index); grip.style.left = `${x*100}%`; grip.style.top = `${y*100}%`;
        box.append(grip);
      }
    }
    host.append(box);
  }

  // 스냅 세션이 반환한 세로·가로 축만 실제 표시 좌표에 놓습니다.
  private paintSnap(host: HTMLElement, line: Guide, vertical: boolean): void {
    const stage = this.stage!, canvas = this.state!.canvas, guide = node("i","v-snap-guide");
    const x = stage.left+((vertical ? line.position : line.start)-canvas.x)*stage.scale;
    const y = stage.top+((vertical ? line.start : line.position)-canvas.y)*stage.scale;
    const extent = (line.end-line.start)*stage.scale;
    Object.assign(guide.style,{left:`${x}px`,top:`${y}px`,width:`${vertical ? 1:extent}px`,height:`${vertical ? extent:1}px`});
    host.append(guide);
  }

  // 현재 프레임을 기준으로 캔버스 조작 시작 대상과 도구를 고릅니다.
  private canvasDown = (event: PointerEvent): void => {
    if (this.picker) {
      event.preventDefault();
      if (event.button===0) this.sampleCanvasColor(event.clientX,event.clientY);
      else if (event.button===2) this.finishPicker(null);
      return;
    }
    if (this.inline || this.navigation || this.sketch) return;
    const state = this.state, point = this.world(event.clientX,event.clientY), at = this.presented;
    if (!state || state.sourceMode || !point || !(event.target instanceof HTMLElement)) return;
    const box = event.target.closest<HTMLElement>("[data-box]");
    const inside = point.x >= state.canvas.x && point.y >= state.canvas.y &&
      point.x <= state.canvas.x + state.canvas.width && point.y <= state.canvas.y + state.canvas.height;
    const screen = { x: event.clientX, y: event.clientY };
    if (event.button === 1 || (event.button === 0 && !event.shiftKey && !this.tool && !box && !inside)) {
      this.beginNavigation(event, { kind: "pan", pointer: event.pointerId, screen, view: this.viewDraft ?? state.view });
      return;
    }
    if (event.button !== 0) return;
    let selection: Promise<void> | undefined;
    if (!this.tool && !box) {
      const clip = at === null ? undefined : [...state.clips].sort((a,b)=>state.layerOrder.indexOf(b.trackId)-state.layerOrder.indexOf(a.trackId)).find(item => {
        const p = state.placements.find(value => value.id === item.placementId);
        return p && item.start <= at && at < item.end && point.x >= p.x && point.x <= p.x+p.width && point.y >= p.y && point.y <= p.y+p.height;
      });
      if (!clip) {
        if (event.shiftKey && at !== null) this.beginNavigation(event, { kind: "marquee", pointer: event.pointerId, screen, origin: point, at, clips: [] });
        else void this.command("clearSelection");
        return;
      }
      if (!state.selection.clipIds.includes(clip.id) || event.ctrlKey || event.shiftKey)
        selection = this.command("select",{id:clip.id,toggle:event.ctrlKey,extend:event.shiftKey});
      if (event.ctrlKey || event.shiftKey) return;
    }
    const handle = event.target.dataset.handle === undefined ? -1 : Number(event.target.dataset.handle);
    if (this.crop && handle < 0) return;
    this.stop(); this.tileSurface.clear(); this.interact(true);
    this.viewport.focus({preventScroll:true});
    this.sketch = {...point,pointer:event.pointerId,screenX:event.clientX,screenY:event.clientY,handle,effect:box?.dataset.effect,tool:this.tool,selection};
    this.viewport.setPointerCapture(event.pointerId);
  };

  // 포인터 이동은 마지막 초안 하나만 보내고 입력 중 도형 영역을 표시합니다.
  private canvasMove = (event: PointerEvent): void => {
    const navigation = this.navigation;
    if (navigation) {
      if (navigation.pointer === event.pointerId) this.updateNavigation(navigation, event);
      return;
    }
    const sketch = this.sketch, point = this.world(event.clientX,event.clientY);
    if (!sketch || !point || sketch.pointer !== event.pointerId) return;
    if (sketch.tool) {
      const host = this.find(".v-guides"), viewport = this.viewport.getBoundingClientRect();
      host.querySelector(".v-draft-shape")?.remove();
      const draft = node("i","v-draft-shape");
      Object.assign(draft.style,{left:`${Math.min(sketch.screenX,event.clientX)-viewport.left}px`,top:`${Math.min(sketch.screenY,event.clientY)-viewport.top}px`,
        width:`${Math.abs(sketch.screenX-event.clientX)}px`,height:`${Math.abs(sketch.screenY-event.clientY)}px`});
      host.append(draft);
    }
    const drag = this.placementArgs(sketch,point,event);
    this.draftWanted = sketch.tool
      ? {kind:"shape",shape:sketch.tool,x:Math.min(sketch.x,point.x),y:Math.min(sketch.y,point.y),
         width:Math.max(1,Math.abs(point.x-sketch.x)),height:Math.max(1,Math.abs(point.y-sketch.y)),
         flipX:point.x<sketch.x,flipY:point.y<sketch.y,style:this.style}
      : {kind:sketch.effect?"effect":"place",id:sketch.effect,...drag};
    void this.previewDraft();
  };

  // 조작 타일은 실제 화면 픽셀 밀도까지만 요청하고 확정된 미리보기 설정은 유지합니다.
  private async previewDraft(): Promise<void> {
    if (this.draftBusy) return;
    this.draftBusy = true;
    try {
      while (this.draftWanted && (this.sketch||this.numericEffect) && !this.disposed) {
        const args = this.draftWanted, generation = this.draftGeneration;
        this.draftWanted = undefined; await this.sketch?.selection; await this.queue;
        if (generation !== this.draftGeneration) continue;
        const pixels = await this.context.api.bytes("video.draftTiles",{...args, renderScale: (this.stage?.scale ?? 1) * (window.devicePixelRatio || 1)});
        if (generation === this.draftGeneration && (this.sketch||this.numericEffect) && this.stage && this.state) {
          this.draft=this.tileSurface.update(pixels,this.stage,this.state.canvas);
          this.viewport.classList.add("v-inspecting");
          this.drawGuides();
        }
      }
    } catch (error) { if (this.sketch||this.numericEffect) this.status(String(error)); }
    finally { this.draftBusy = false; }
  }

  // 사용자 조작을 한 번만 이력으로 확정합니다.
  private canvasUp = (event: PointerEvent): void => {
    const navigation = this.navigation;
    if (navigation) {
      if (navigation.pointer === event.pointerId) {
        this.updateNavigation(navigation, event);
        void this.commitNavigation(navigation);
      }
      return;
    }
    const sketch = this.sketch, point = this.world(event.clientX,event.clientY);
    if (!sketch || !point || sketch.pointer !== event.pointerId) return;
    this.sketch=undefined; this.draft=undefined; this.draftWanted=undefined; this.draftGeneration++; this.drawGuides();
    void (async () => {
      try {
        await sketch.selection;
        if (Math.hypot(event.clientX-sketch.screenX,event.clientY-sketch.screenY) < 2) return;
        if (sketch.tool) {
          const style = {...this.style}, dx = point.x-sketch.x, dy = point.y-sketch.y;
          if (sketch.tool === "Text") {
            const rect={x:Math.min(sketch.x,point.x),y:Math.min(sketch.y,point.y),width:Math.max(1,Math.abs(dx)),height:Math.max(1,Math.abs(dy))};
            const text = await this.readText("",rect,style.fontSize??32);
            if (text === null) return;
            style.text = text;
          }
          await this.command("addEffect",{kind:sketch.tool,x:Math.min(sketch.x,point.x),y:Math.min(sketch.y,point.y),width:Math.max(1,Math.abs(dx)),
            height:Math.max(1,Math.abs(dy)),flipX:dx<0,flipY:dy<0,style});
        } else await this.command(sketch.effect ? "effectPlace":"place",{id:sketch.effect,...this.placementArgs(sketch,point,event)});
      } finally { this.interact(false); this.requestFrame(this.localTime); }
    })().catch(error => this.status(String(error)));
  };

  // 화면 이동과 범위 선택은 편집 모델을 바꾸기 전에 포인터 수명을 고정합니다.
  private beginNavigation(event: PointerEvent, navigation: CanvasNavigation): void {
    event.preventDefault();
    this.stop();
    this.navigation = navigation;
    this.viewport.focus({ preventScroll: true });
    this.viewport.setPointerCapture(event.pointerId);
    this.viewport.classList.toggle("v-canvas-panning", navigation.kind === "pan");
    this.interact(true);
  }

  // 화면 이동은 보기 오프셋만 바꾸고 범위 선택은 같은 확대 좌표의 활성 영상만 찾습니다.
  private updateNavigation(navigation: CanvasNavigation, event: PointerEvent): void {
    if (navigation.kind === "pan") {
      const { view, screen } = navigation;
      this.viewDraft = { ...view, offsetX: view.offsetX + event.clientX - screen.x, offsetY: view.offsetY + event.clientY - screen.y };
      this.placeStage();
      this.drawGuides();
      return;
    }
    const point = this.world(event.clientX, event.clientY), state = this.state;
    if (!point || !state) return;
    const x = Math.min(navigation.origin.x, point.x), y = Math.min(navigation.origin.y, point.y);
    const right = Math.max(navigation.origin.x, point.x), bottom = Math.max(navigation.origin.y, point.y);
    const hits = new Set(state.placements.filter(p => p.x <= right && p.x + p.width >= x &&
      p.y <= bottom && p.y + p.height >= y).map(p => p.id));
    navigation.clips = state.clips.filter(clip => hits.has(clip.placementId) &&
      clip.start <= navigation.at && navigation.at < clip.end).map(clip => clip.id);

    const viewport = this.viewport.getBoundingClientRect(), area = this.find(".v-selection-marquee");
    area.hidden = false;
    Object.assign(area.style, {
      left: `${Math.min(navigation.screen.x, event.clientX) - viewport.left}px`,
      top: `${Math.min(navigation.screen.y, event.clientY) - viewport.top}px`,
      width: `${Math.abs(navigation.screen.x - event.clientX)}px`,
      height: `${Math.abs(navigation.screen.y - event.clientY)}px`,
    });
    this.drawGuides();
  }

  // 보기는 실제 이동량을 저장하고 범위에 포함된 영상만 기존 선택 집합에 추가합니다.
  private async commitNavigation(navigation: CanvasNavigation): Promise<void> {
    const view = this.viewDraft;
    this.clearNavigation();
    try {
      if (navigation.kind === "pan" && view &&
          (view.offsetX !== navigation.view.offsetX || view.offsetY !== navigation.view.offsetY)) {
        await this.command("view", view);
      } else if (navigation.kind === "marquee" && navigation.clips.length) {
        await this.command("selectPlacements", { at: navigation.at, ids: navigation.clips, additive: true });
      }
    } finally {
      if (view && this.viewDraft === view) this.viewDraft = undefined;
      this.interact(false);
      if (!this.disposed) { this.placeStage(); this.drawGuides(); }
    }
  }

  // 확정이나 취소에서 포인터와 임시 사각형만 해제합니다.
  private clearNavigation(): void {
    const pointer = this.navigation?.pointer;
    this.navigation = undefined;
    if (pointer !== undefined && this.viewport.hasPointerCapture(pointer)) this.viewport.releasePointerCapture(pointer);
    this.viewport.classList.remove("v-canvas-panning");
    this.find(".v-selection-marquee").hidden = true;
  }

  // 화면 조작의 보조 키와 렌더 배율을 기존 모델에 넘깁니다.
  private placementArgs(sketch: Sketch, point: Point, event: PointerEvent): Record<string,unknown> {
    return {handle:sketch.handle,dx:point.x-sketch.x,dy:point.y-sketch.y,snap:this.timeline.snap,zoom:this.stage?.scale ?? 1,
      shift:event.shiftKey,centered:event.altKey,bypass:event.ctrlKey,crop:this.crop};
  }

  // 취소 시 포인터 초안과 선행 렌더 보류를 해제합니다.
  private canvasCancel = (): void => {
    if (this.navigation) {
      this.clearNavigation();
      this.viewDraft = undefined;
      this.placeStage();
    }
    this.sketch=undefined; this.draft=undefined; this.draftWanted=undefined; this.draftGeneration++;
    this.interact(false); this.tileSurface.clear(); this.viewport.classList.remove("v-inspecting"); this.drawGuides();
  };

  // 포인터 조작 도중에는 선택 프레임 선행 렌더를 멈춥니다.
  private interact(active: boolean): void {
    const next = this.queue.then(async () => { if (!this.disposed) await this.context.api.call("video.interaction",{active,at:this.presented??this.localTime}); });
    this.queue = next.catch(error=>this.status(String(error)));
  }

  // 타임라인·캔버스·목록 드롭을 표시된 대상 좌표에 연결합니다.
  private async externalDrop(paths: string[], position?: Point): Promise<void> {
    if (this.disposed || !paths.length) return;
    const target=position ? document.elementFromPoint(position.x,position.y):null;
    const timeline=target?.closest(".v-timeline"), canvas=target?.closest(".v-viewport");
    const args=timeline && position ? this.timeline.targetAt(position.x,position.y):canvas && position
      ? {at:this.localTime,...this.world(position.x,position.y)}:{};
    this.stop(); await this.update("video.import",{paths,insert:!!(timeline||canvas),...args},!!(timeline||canvas));
    if (timeline||canvas) await this.fitTimeline();
  }

  // 선택 원본을 지정 시간과 행에 추가합니다.
  private async insert(assetId: string, target: TimelineTarget & Partial<Point>): Promise<void> {
    this.stop(); await this.update("video.insert",{assetId,...target},true); await this.fitTimeline();
  }

  // 최신 프레임 요청을 유지하고 정지 탐색의 대기 항목을 합칩니다.
  private requestFrame(at: number, playing = false): void {
    this.wanted={at,playing,generation:this.generation};
    if (!this.frameBusy) void this.paintFrames();
  }

  // 표시 중에는 다음 재생 프레임 하나만 준비하고 모든 공유 메모리를 표시·폐기 후 반환합니다.
  private async paintFrames(): Promise<void> {
    this.frameBusy=true;
    let prepared: { item: FrameRequest; frame: Promise<PreviewFrame> } | undefined;
    try {
      while ((prepared || this.wanted) && !this.disposed) {
        const item=prepared?.item ?? this.wanted!;
        const task=prepared?.frame ?? this.frames.read(item.at,item.playing);
        if (!prepared) this.wanted=undefined;
        prepared=undefined;
        try {
          const frame=await task;
          try {
            const waiting=this.wanted as typeof item|undefined;
            if (this.disposed || item.generation!==this.generation || !item.playing && waiting && waiting.at!==item.at) continue;
            if (item.playing && waiting?.playing && waiting.generation===this.generation && waiting.at>item.at) {
              this.wanted=undefined;
              prepared={item:waiting,frame:this.frames.read(waiting.at,true)};
            }
            this.presented=this.surface.draw(frame.bytes); this.presentedGeneration=item.generation;
            if (!this.sketch&&!this.numericEffect) { this.tileSurface.clear(); this.viewport.classList.remove("v-inspecting"); }
            this.drawGuides();
          } finally { frame.release(); }
        } catch (error) { if (item.generation===this.generation && !this.wanted) this.status(String(error)); }
      }
    } finally {
      if (prepared) void prepared.frame.then(frame=>frame.release(),()=>undefined);
      this.frameBusy=false;
    }
  }

  // 트림의 최신 원본 시각을 임시 보조 화면으로 읽고 기존 재생 위치를 건드리지 않습니다.
  private previewTrim(request: TrimRequest | null): void {
    if (!request) {
      this.trimWanted=undefined; this.trimGeneration++;
      this.find(".v-trim-preview").hidden=true;
      return;
    }
    this.trimWanted=request;
    if (!this.trimBusy) void this.paintTrim();
  }

  // 기존 포인터 세대가 끝나면 늦은 보조 프레임을 폐기합니다.
  private async paintTrim(): Promise<void> {
    this.trimBusy=true;
    try {
      while (this.trimWanted&&!this.disposed) {
        const request=this.trimWanted, generation=this.trimGeneration;
        this.trimWanted=undefined;
        await this.queue;
        if (generation!==this.trimGeneration) continue;
        const bytes=await this.context.api.bytes("video.trimFrame",request);
        if (generation!==this.trimGeneration||this.disposed||this.trimWanted) continue;
        this.trimSurface.draw(bytes); this.find(".v-trim-preview").hidden=false;
      }
    } catch (error) {
      if (!this.disposed&&!this.find(".v-trim-preview").hidden) this.status(String(error));
    } finally {
      this.trimBusy=false;
      if (this.trimWanted&&!this.disposed) void this.paintTrim();
    }
  }

  // 재생 위치 선은 바로 옮기고 완료한 시각만 편집 모델로 확정합니다.
  private seek(at: number, commit: boolean, timeline = false): void {
    if (!this.state) return;
    this.stop();
    if (timeline && this.state.sourceMode) { void this.update("video.program").then(()=>this.seek(at,commit)); return; }
    this.localTime=Math.min(this.state.displayDuration,Math.max(0,at));
    if (!this.state.sourceMode) this.timeline.setPosition(this.localTime);
    this.showTime(); this.requestFrame(this.localTime);
    if (commit) void this.command("seek",{at:this.localTime});
  }

  // 음원이 있을 때만 공통 오디오 시계에 시작 위치를 맞춥니다.
  private async play(): Promise<void> {
    const state=this.state;
    if (!state?.displayDuration) return;
    if (this.playing) { this.stop(); void this.command("seek",{at:this.localTime}); return; }
    if (this.localTime>=state.displayDuration) this.localTime=0;
    const id=++this.playbackId, from=this.localTime;
    this.playing=true; this.controls(); this.requestFrame(from);
    const hasAudio=state.sourceMode ? state.assets.some(asset=>asset.id===state.sourceAsset&&asset.hasAudio) :
      state.clips.some(clip=>state.assets.some(asset=>asset.id===clip.assetId&&asset.hasAudio)&&!state.tracks.find(track=>track.id===clip.trackId)?.isMuted);
    try { if (hasAudio) await this.audio.play(from); } catch (error) { if (id===this.playbackId) this.status(String(error)); }
    if (!this.playing || id!==this.playbackId || this.disposed) return;
    const start=performance.now();
    const source=state.sourceMode?state.assets.find(asset=>asset.id===state.sourceAsset):undefined;
    const originalFps=source?source.frameRateNumerator/source.frameRateDenominator:state.settings.frameRateNumerator/state.settings.frameRateDenominator;
    const previewFps=state.fps?Math.min(originalFps,state.fps):originalFps;
    let lastFrame=-1;
    // 오디오가 준비되면 오디오 출력 시계를 영상 위치와 공유합니다.
    const step=(now:number)=>{
      if (!this.playing || id!==this.playbackId) return;
      this.localTime=Math.min(state.displayDuration,(hasAudio ? this.audio.position():undefined)??from+(now-start)/1000);
      if (!state.sourceMode) this.timeline.setPosition(this.localTime);
      this.showTime();
      const frame=Math.floor(this.localTime*previewFps);
      if (frame!==lastFrame) {lastFrame=frame;this.requestFrame(this.localTime,true);}
      if (this.localTime<state.displayDuration) this.raf=requestAnimationFrame(step);
      else { this.stop(); void this.command("seek",{at:this.localTime}); }
    };
    this.raf=requestAnimationFrame(step);
  }

  // 재생·음원 예약을 중단하고 버튼을 갱신합니다.
  private stop(): void {
    if (!this.playing) return;
    this.playing=false; this.playbackId++; cancelAnimationFrame(this.raf); this.audio.stop();
    if (!this.disposed) this.controls();
  }

  // 가렌더가 끝난 비율과 RAM 캐시 사용량을 타임라인 도구 줄에 표시합니다.
  private showCache(ranges: CachedRange[]): void {
    const label=this.find(".v-cache-status"), duration=this.state?.duration??0;
    label.hidden=!duration||!!this.state?.sourceMode;
    const done=ranges.reduce((sum,range)=>sum+Math.max(0,Math.min(duration,range.end)-Math.max(0,range.start)),0);
    const percent=duration?Math.min(100,Math.round(done/duration*100)):0;
    const size=(bytes:number)=>bytes>=2**30?`${(bytes/2**30).toFixed(1)}GB`:`${Math.round(bytes/2**20)}MB`;
    const [bytes,limit]=this.cacheMemory;
    label.querySelector<HTMLElement>("b")!.style.width=`${percent}%`;
    label.querySelector("span")!.textContent=`가렌더 ${percent}%`+(limit?` · RAM ${size(bytes)} / ${size(limit)}`:"");
  }

  // 현재 편집본의 완성 캐시 구간만 녹색 막대로 나타냅니다.
  private async refreshCache(): Promise<void> {
    if (this.disposed||this.cacheReadBusy||this.state?.sourceMode) return;
    this.cacheReadBusy=true;
    const generation=this.generation;
    try {
      const data=await this.context.api.call<CacheState|null>("video.cache",{revision:this.cachedRevision});
      if (data&&!this.disposed&&generation===this.generation) {
        this.cachedRevision=data.revision; this.cacheMemory=[data.bytes,data.limit];
        this.timeline.setCached(data.ranges); this.showCache(data.ranges);
      }
    } catch { /* 다음 상태 조회에서 다시 읽습니다. */ }
    finally { this.cacheReadBusy=false; }
  }

  // 화면 모달의 긍정 입력에서만 실제 변경 명령을 보냅니다.
  private dialog(title: string, content: (element: HTMLElement)=>void, action = "확인"): Promise<FormData|null> {
    const dialog=this.find<HTMLDialogElement>(".v-dialog");
    if (dialog.open) return Promise.resolve(null);
    const form=node("form"), main=node("div","v-dialog-content"), buttons=node("div","v-dialog-buttons");
    form.method="dialog"; content(main);
    const cancel=node("button","","취소"), accept=node("button","v-primary",action);
    cancel.value="cancel"; cancel.autofocus=true; accept.value="ok"; buttons.append(cancel,accept);
    form.append(node("h2","",title),main,buttons); dialog.replaceChildren(form); dialog.returnValue="cancel";
    return new Promise(resolve=>{
      dialog.addEventListener("close",()=>resolve(dialog.returnValue==="ok"?new FormData(form):null),{once:true});
      dialog.showModal();
    });
  }

  // 모달과 옵션의 버튼 이름을 입력에 연결합니다.
  private label(title:string,input:HTMLElement): HTMLElement {
    const label=node("label","",title); label.append(input); return label;
  }

  // 숫자 설정 입력을 같은 필드 계약으로 만듭니다.
  private numberInput(name:string, value:number|string, minimum:string, step="1"): HTMLInputElement {
    const input=node("input");
    input.type="number"; input.name=name; input.value=String(value); input.min=minimum; input.step=step;
    return input;
  }

  // 현재 프레임의 재생 위치를 유지하면서 텍스트를 수정합니다.
  private async readText(text:string, rect?:Rect, size=32): Promise<string|null> {
    if (rect&&this.stage) return this.readInline(text,rect,size);
    const result=await this.dialog("텍스트 수정",panel=>{
      const area=node("textarea"); area.name="text"; area.value=text; area.rows=4; area.setAttribute("aria-label","텍스트"); panel.append(area);
    });
    return result?String(result.get("text")??""):null;
  }

  // 타임라인의 텍스트 조각도 같은 수정 상자를 사용합니다.
  private async textEffect(id:string): Promise<void> {
    const effect=this.state?.effects.find(item=>item.id===id);
    if (!effect||this.inline) return;
    this.stop();
    this.tool=null;this.crop=false;this.timeline.razor=false;
    await this.command("select",{id,effect:true});
    const at=this.presented;
    const rect=at!==null&&!this.state?.sourceMode&&effect.start<=at&&at<effect.end?effect:undefined;
    this.interact(true);
    try {
      const text=await this.readText(effect.style.text??"",rect,effect.style.fontSize??32);
      if (text?.trim()) await this.command("effectStyle",{id,style:{text}});
    } finally {this.interact(false);}
  }

  // 기존 비율·짝수 해상도·긴 변 프리셋을 하나의 네이티브 크기 조정으로 반영합니다.
  private async resolution(): Promise<void> {
    const state=this.state;
    if (!state?.canvas.width) return;
    const result=await this.dialog("캔버스 해상도", panel=>{
      const width=this.numberInput("width",state.canvas.width,"2","2"), height=this.numberInput("height",state.canvas.height,"2","2"), lock=node("input");
      lock.type="checkbox"; lock.checked=true;
      let ratio=state.canvas.width/state.canvas.height;
      // 영상 인코더가 허용하는 가장 가까운 짝수를 사용합니다.
      const even=(value:number)=>String(Math.max(2,Math.round(value/2)*2));
      lock.addEventListener("change",()=>{ if (lock.checked) ratio=Number(width.value)/Number(height.value); });
      width.addEventListener("input",()=>{ if (lock.checked) height.value=even(Number(width.value)/ratio); });
      height.addEventListener("input",()=>{ if (lock.checked) width.value=even(Number(height.value)*ratio); });
      const options=node("div","v-size-fields");
      for (const [index,size] of [1920,2880,3840].entries()) {
        const button=node("button","",`${index+2}K`); button.type="button";
        button.addEventListener("click",()=>{
          width.value=even(ratio>=1?size:size*ratio);
          height.value=even(ratio>=1?size/ratio:size);
        });
        options.append(button);
      }
      const fields=node("div","v-size-fields");
      fields.append(this.label("너비",width),this.label("높이",height),this.label("비율 유지",lock));
      panel.append(options,fields);
    });
    if (result) await this.command("resize",{width:Number(result.get("width")),height:Number(result.get("height"))});
  }

  // 저장 창에 현지 날짜와 시·분을 기본 파일명으로 제안하고 선택한 경로로 내보냅니다.
  private async exportVideo(): Promise<void> {
    if (!this.state?.duration||this.exportTimer) return;
    this.stop();
    const saved=this.state.exportPreferences ?? {};
    let normalFps=saved.exportFps && Number.isInteger(saved.exportFps) && saved.exportFps > 0 ? String(saved.exportFps) : "";
    let scaleIndex=saved.exportScale ?? 0;
    const options=await this.dialog("영상 내보내기",panel=>{
      const format=node("select"); format.name="format";
      for (const [value,title] of [["mp4","MP4"],["gif","GIF"],["proxy","미리보기 프록시 (MP4)"]]) {
        const option=node("option","",title); option.value=value; format.append(option);
      }
      format.value=saved.exportPreset===1?"proxy":saved.exportFormat===1?"gif":"mp4";
      const scale=node("select"); scale.name="scale";
      for (const value of [1,.75,.5]) {
        const option=node("option","",`${value*100}%`); option.value=String(value); scale.append(option);
      }
      scale.selectedIndex=scaleIndex;
      const fps=this.numberInput("fps",normalFps,"1");
      // 비활성화된 프록시 옵션도 일반 출력으로 복귀할 때 이전 입력을 복원합니다.
      fps.addEventListener("input",()=>{normalFps=fps.value;});
      scale.addEventListener("change",()=>{scaleIndex=scale.selectedIndex;});
      fps.max="240";
      const palette=node("select"); palette.name="paletteSize";
      for (const colors of [256,128,64,32]) {
        const option=node("option","",String(colors)); option.value=String(colors); palette.append(option);
      }
      palette.selectedIndex=saved.exportPalette ?? 0;
      const paletteLabel=this.label("GIF 색상 수",palette);
      const notice=node("p","","현재 미리보기의 해상도와 FPS로 저장하며 RAM 캐시를 재사용합니다.");
      // 프록시가 사용하는 실제 설정을 안내하고 해당하지 않는 출력 옵션을 비활성화합니다.
      const refresh=()=>{
        scale.disabled=fps.disabled=format.value==="proxy";
        notice.hidden=format.value!=="proxy";
        paletteLabel.hidden=format.value!=="gif";
      };
      format.addEventListener("change",refresh); refresh();
      panel.append(this.label("형식",format),this.label("크기 배율",scale),
        this.label("FPS (빈 칸은 원본)",fps),this.label("영상 비트레이트 (Mbps)",this.numberInput("bitrate",saved.exportMbps ?? 8,".1",".1")),paletteLabel,notice);
    },"내보내기");
    if (!options) return;
    const format=String(options.get("format")), extension=format==="gif"?"gif":"mp4";
    const path=await this.context.api.saveFile([{name:extension.toUpperCase(),extensions:[extension]}],dateFileName(extension),saved.exportDirectory ?? undefined);
    if (!path) return;
    await this.update("video.preferences",{
      exportPreset:format==="proxy"?1:0,exportFormat:format==="gif"?1:0,exportScale:scaleIndex,
      exportFps:Number(normalFps)||0,exportMbps:Number(options.get("bitrate")),
      exportPalette:[256,128,64,32].indexOf(Number(options.get("paletteSize"))),
      exportDirectory:path.slice(0,Math.max(path.lastIndexOf("/"),path.lastIndexOf("\\"))+1),
    });
    const progress=this.find<HTMLProgressElement>(".v-progress"), cancel=this.find("[data-act=cancelExport]");
    progress.value=0; progress.hidden=cancel.hidden=false;
    this.exportTimer=window.setInterval(()=>{
      void this.context.api.call<{percent:number}>("video.exportStatus").then(value=>{progress.value=value.percent;}).catch(()=>undefined);
    },200);
    this.controls(); this.status("영상 내보내는 중…");
    try {
      const fps=String(options.get("fps")??"");
      await this.context.api.call("video.export",{path,proxy:format==="proxy",scale:format==="proxy"?1:Number(options.get("scale")),fps:fps?Number(fps):undefined,
        paletteSize:Number(options.get("paletteSize")),bitrate:Math.round(Number(options.get("bitrate"))*1_000_000)});
      this.status(`내보내기 완료 · ${path}`);
    } catch (error) { this.status(String(error)); }
    finally {
      clearInterval(this.exportTimer); this.exportTimer=0; progress.hidden=cancel.hidden=true;
      if (!this.disposed) this.controls();
    }
  }

  // 캡처 원본 삭제는 취소가 기본인 확인창을 거칩니다.
  private async deleteAssets(): Promise<void> {
    const selected=this.state?.assets.filter(asset=>this.selectedAssets.has(asset.id))??[];
    if (!selected.length) return;
    const managed=selected.filter(asset=>asset.managed);
    if (managed.length&&!await this.dialog("캡처 원본 삭제",panel=>{
      panel.append(node("p","",`캡처 영상 ${managed.length}개의 원본과 연결 오디오를 영구 삭제합니다. 타임라인·보관 프로젝트와 실행 취소 기록의 연결 클립도 삭제됩니다. 이 삭제는 되돌릴 수 없습니다.`));
      for (const asset of managed.slice(0,6)) panel.append(node("p","",asset.name));
    },"원본과 연결 클립 삭제")) return;
    this.stop(); await this.update("video.deleteAssets",{ids:selected.map(asset=>asset.id),confirmed:managed.length>0},true);
  }

  // 프로젝트 길이가 시간자 너비 안에 들어가도록 한 번만 표시 폭을 정합니다.
  private fitTimeline(): Promise<void> {
    const duration=this.state?.duration??0;
    const scale=duration>0?Math.max(2,Math.min(800,(this.timeline.root.clientWidth-124)/(duration*1.04))):80;
    return this.command("timelineZoom",{pixelsPerSecond:scale});
  }

  // 출력 해상도와 무관한 캔버스 확대 값을 저장합니다.
  private viewZoom(factor:number): Promise<void> {
    const view=this.state?.view;
    return view?this.command("view",{...view,zoom:Math.min(16,Math.max(.05,view.zoom*factor))}):Promise.resolve();
  }

  // 메뉴, 도구, 원본 행의 클릭을 같은 편집 조작으로 연결합니다.
  private clicked=(event:MouseEvent):void=>{
    if (this.ignoreAssetClick || this.assetDrag?.moved) { event.preventDefault(); return; }
    if (!(event.target instanceof HTMLElement)) return;
    const row=event.target.closest<HTMLElement>(".v-asset");
    const asset=this.state?.assets.find(item=>item.id===row?.dataset.assetId);
    if (asset) {void this.chooseAsset(asset,event); return;}
    const button=event.target.closest<HTMLButtonElement>("button");
    if (!button||button.disabled) return;
    const menu=button.closest("details"); if (menu) menu.open=false;
    const tool=button.dataset.tool as DrawTool|undefined;
    if (tool) {this.tool=this.tool===tool?null:tool;this.crop=false;this.effectOptions();this.controls();return;}
    if (button.dataset.act) void this.action(button.dataset.act).catch(error=>this.status(String(error)));
  };

  // 화면 명령을 기존 프로젝트·저장·재생 경계로 분기합니다.
  private async action(action:string):Promise<void> {
    if (action==="close") {this.stop();await this.context.api.closeEditor();return;}
    const state=this.state;
    if (!state) return;
    const asset=this.selectedAssets.values().next().value??state.sourceAsset;
    switch (action) {
      case "new": this.stop(); this.selectedAssets.clear(); await this.update("video.new",{},true); break;
      case "program": this.stop(); await this.update("video.program",{},true); break;
      case "source": if (asset) {this.stop();await this.update("video.source",{assetId:asset},true);} break;
      case "prev":
      case "next": this.seek(this.localTime+(action==="prev"?-1:1)*state.settings.frameRateDenominator/state.settings.frameRateNumerator,true); break;
      case "play": await this.play(); break;
      case "view-out": await this.viewZoom(.8); break;
      case "view-in": await this.viewZoom(1.25); break;
      case "view-fit": await this.command("view",{zoom:1,offsetX:0,offsetY:0}); break;
      case "time-out":
      case "time-in": await this.command("timelineZoom",{pixelsPerSecond:Math.max(2,Math.min(800,state.pixelsPerSecond*(action==="time-in"?1.25:.8)))}); break;
      case "time-fit": await this.fitTimeline(); break;
      case "crop": this.crop=!this.crop; this.tool=null; this.effectOptions(); this.controls(); break;
      case "resolution": await this.resolution(); break;
      case "background-picker": await this.editColor("background"); break;
      case "stroke-picker": await this.editColor("strokeColor"); break;
      case "fill-picker": await this.editColor("fillColor"); break;
      case "select":
      case "cut-tool": this.timeline.razor=action==="cut-tool"; this.timeline.render(state); this.controls(); break;
      case "snap": this.timeline.snap=!this.timeline.snap; await this.update("video.preferences",{snap:this.timeline.snap}); break;
      case "undo":
      case "redo":
      case "copy":
      case "cut":
      case "paste":
      case "delete":
      case "split": await this.command(action,{at:this.localTime}); break;
      case "resetPlacement": await this.command(action); break;
      case "insert": if (asset) await this.insert(asset,{at:this.localTime}); break;
      case "import": {
        const paths=await this.context.api.openFiles(videoFilter,true);
        if (paths.length) {this.stop();await this.update("video.import",{paths,showSource:true},true);}
        break;
      }
      case "deleteAssets": await this.deleteAssets(); break;
      case "export": await this.exportVideo(); break;
      case "cancelExport": await this.context.api.call("video.cancelExport"); break;
      case "effect-text": if (state.selection.primary) await this.textEffect(state.selection.primary.id); break;
      case "ram": {
        const value=await this.dialog("RAM 캐시",panel=>panel.append(this.label("시스템 RAM 사용 비율 (%)",this.numberInput("percent",state.ramPercent,"5"))));
        if (value) await this.update("video.preferences",{ramPercent:Number(value.get("percent"))});
        break;
      }
      case "project": {
        const value=await this.dialog("자동 해상도·프레임률",panel=>panel.append(this.label("편집본 프레임률",
          this.numberInput("fps",Math.round(state.settings.frameRateNumerator/state.settings.frameRateDenominator),"1"))));
        if (value) await this.command("outputSettings",{fps:Number(value.get("fps"))});
        break;
      }
      case "storage": {
        const current=await this.context.api.call<{path:string;bytes:number}>("video.storage");
        const value=await this.dialog("영상 보관 위치·용량",panel=>panel.append(node("p","",current.path),
          node("p","",`${(current.bytes/1024/1024).toFixed(1)} MB 사용 중`)),"보관 위치 변경");
        if (value) {const path=await this.context.api.pickFolder(); if (path) await this.update("video.changeRecordingDirectory",{path});}
        break;
      }
      case "folder": await this.context.api.call("video.openStorage"); break;
    }
  }

  // 숫자·색·효과·선호 입력은 기존 설정이나 편집 명령을 호출합니다.
  private changed=(event:Event):void=>{
    const field=event.target;
    if (!(field instanceof HTMLInputElement||field instanceof HTMLSelectElement)) return;
    const apply=async()=>{
      const value=field.value, number=Number(value);
      if (field.dataset.style) {
        const sample=field instanceof HTMLInputElement&&field.type==="checkbox"?field.checked:field.type==="number"?(field.dataset.style==="opacity"?number/100:number):
          field.type==="color"?`#FF${value.slice(1)}`:value;
        const style={[field.dataset.style]:sample};
        if (this.tool) {this.style={...this.style,...style};await this.update("video.preferences",{effectStyle:this.style});}
        else if (this.state?.selection.primary?.isEffect) await this.command("effectStyle",{id:this.state.selection.primary.id,style});
        return;
      }
      switch (field.dataset.act) {
        case "quality": await this.update("video.preferences",{divisor:number},true); break;
        case "fps": await this.update("video.preferences",{fps:value==="원본"||!value?0:number},true); break;
        case "speed":
        case "duration": {
          if (!(field instanceof HTMLInputElement)) break;
          const input = this.clipInputs.get(field);
          const ids = input?.ids ?? [...(this.state?.selection.clipIds ?? [])];
          if (!value.trim() || input?.value === value) break;
          if (!Number.isFinite(number) || number <= 0) {
            this.status("0보다 큰 숫자를 입력하세요.");
            break;
          }
          if (input) input.value = value;
          await this.command(field.dataset.act, { value: number, ids });
          break;
        }
        case "aspect":
          if (field instanceof HTMLInputElement) {
            await this.command("aspect",{value:field.checked});
            await this.update("video.preferences",{preserveAspect:field.checked});
          }
          break;
        case "background": await this.command("background",{color:`#FF${value.slice(1)}`}); break;
      }
    };
    void apply().catch(error=>this.status(String(error)));
  };

  // 목록과 타임라인의 단축키를 현재 포커스 범위에 맞춥니다.
  private keys=(event:KeyboardEvent):void=>{
    if (this.assetDrag?.moved) {
      event.preventDefault(); if (event.key === "Escape") this.cancelAssetDrag(); return;
    }
    const field = event.target;
    if (field instanceof HTMLInputElement && ["speed", "duration"].includes(field.dataset.act ?? "") &&
        (event.key === "Escape" || event.key === "Enter")) {
      event.preventDefault();
      event.stopPropagation();
      if (event.key === "Escape") field.value = this.clipInputs.get(field)?.value ?? field.value;
      else field.dispatchEvent(new Event("change", { bubbles: true }));
      return;
    }
    if (event.target instanceof HTMLElement&&(event.target.matches("input,select,textarea")||event.target.isContentEditable)&&event.key!=="Escape") return;
    if (this.find<HTMLDialogElement>(".v-dialog").open||!this.state) return;
    const key=event.key.toLowerCase(), ctrl=event.ctrlKey||event.metaKey;
    const library=event.target instanceof HTMLElement&&!!event.target.closest(".v-assets");
    if (ctrl&&key==="a") {
      event.preventDefault();
      if (library) {for (const asset of this.state.assets) this.selectedAssets.add(asset.id);this.renderAssets();this.controls();}
      else if (event.target instanceof HTMLElement&&event.target.closest(".v-viewport")) void this.command("selectPlacements",{at:this.presented??this.localTime});
      else void this.command("selectAll");
      return;
    }
    if (key==="escape"&&this.picker) {this.finishPicker(null);return;}
    if (key==="escape") {this.tool=null;this.crop=false;this.canvasCancel();this.effectOptions();this.controls();return;}
    const onCanvas=event.target instanceof HTMLElement&&!!event.target.closest(".v-viewport");
    if (!ctrl&&onCanvas&&!this.state.sourceMode&&this.state.selection.clipIds.length&&key.startsWith("arrow")) {
      const step=event.shiftKey?10:1;
      event.preventDefault();
      void this.command("place",{dx:key==="arrowleft"?-step:key==="arrowright"?step:0,
        dy:key==="arrowup"?-step:key==="arrowdown"?step:0,handle:-1,snap:false});
      return;
    }
    const actions:Record<string,string>=ctrl?{z:event.shiftKey?"redo":"undo",k:"split",c:"copy",x:"cut",v:"paste"}:
      {" ":"play",c:"cut-tool",v:"select",arrowleft:"prev",arrowright:"next",delete:library?"deleteAssets":"delete"};
    if (actions[key]) {event.preventDefault();void this.action(actions[key]).catch(error=>this.status(String(error)));}
  };

  // 구분선 드래그를 상대 높이로 표시하고 마지막 값을 저장합니다.
  private divider=(event:PointerEvent):void=>{
    const target=event.currentTarget;
    if (!(target instanceof HTMLElement)) return;
    const start=event.clientY, initial=this.height;
    target.setPointerCapture(event.pointerId);
    // 포인터 이동의 최신 높이를 현재 화면에서 표시합니다.
    const move=(value:PointerEvent)=>{
      this.height=Math.min(Math.max(168,this.find(".v-left").clientHeight-260),Math.max(168,initial+start-value.clientY));
      this.root.style.setProperty("--video-timeline-height",`${this.height}px`);
    };
    // 확정과 취소 모두 브라우저에 연결한 임시 이벤트를 해제합니다.
    const end=()=>{
      target.removeEventListener("pointermove",move);target.removeEventListener("pointerup",end);target.removeEventListener("pointercancel",end);
      void this.update("video.preferences",{timelineHeight:this.height});
    };
    target.addEventListener("pointermove",move,{signal:this.events.signal});
    target.addEventListener("pointerup",end,{signal:this.events.signal});
    target.addEventListener("pointercancel",end,{signal:this.events.signal});
  };

  // 진행과 오류를 기존 하단 상태 위치에 표시합니다.
  private status(message:string):void {if (!this.disposed) this.find(".v-status").textContent=message;}

  // 화면이 닫힐 때 프레임·오디오·썸네일·입력 수명을 반환합니다.
  dispose():void {
    if (this.disposed) return;
    this.cancelAssetDrag();
    this.disposed=true;this.generation++;this.stop();this.inline?.finish(null);this.finishPicker(null);this.events.abort();
    clearInterval(this.cacheTimer);clearInterval(this.exportTimer);
    this.resize.disconnect();this.thumbObserver.disconnect();this.timeline.dispose();this.frames.dispose();this.surface.dispose();this.audio.dispose();this.trimSurface.dispose();this.tileSurface.clear();
    for (const url of this.thumbs.values()) URL.revokeObjectURL(url);
    for (const dispose of this.disposers) dispose();
    this.root.classList.remove("ez-video-editor");this.root.replaceChildren();
  }
}
