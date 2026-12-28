import { dateFileName } from "./api";
import type { EditorContext } from "./api";
import { BrushPreview, dragSize, muteContextMenu } from "./brush-size";
import { VideoFrameReader, type PreviewFrame } from "./video-frame-reader";
import { VideoSurface, VideoAudio } from "./video-preview";
import { VideoTimeline } from "./video-timeline";
import type { TimelineTarget, TrimRequest } from "./video-timeline";
import { VideoThumbnails } from "./video-thumbnails";
import { VideoProperties, effectIcons } from "./video-properties";
import type { ColorProperty } from "./video-properties";
import { savedVideoExport, videoExportForm, videoExportPreferences } from "./video-export";
import { videoProjectList } from "./video-projects";
import type { VideoProject } from "./video-projects";
import { bounds, clock, effectKind, effectNames, node, shortClock, whenText } from "./video-types";
import type { Asset, CachedRange, CacheState, Clip, DrawTool, Effect, EffectKind, EffectStyle, Rect, VideoState, View } from "./video-types";
import { bindVideoNumberDrag, createVideoPalette, videoColorHex } from "./video-controls";
import { imageTextKey } from "./image-editor-controls";
import { buttonMarkup as button, icon, iconMarkup } from "./editor-icons";
import type { IconName } from "./editor-icons";
import { EditorMenu, bindFocusRing, bindNumbers, bindTabs, rovingFocus, showStatus } from "./editor-ui";
import type { MenuItem } from "./editor-ui";
import { ShortcutTools, runShortcut, shortcutKey, shortcutLabel, shortcutTitle } from "./shortcuts";
import type { Shortcut, ShortcutPlace } from "./shortcuts";
import { showShortcutList } from "./shortcut-list";
import { VideoDraftSurface } from "./video-inspection";
import type { Stage, Guide, Draft } from "./video-inspection";
import { preserveVideoDropView, referencedVideoRects, videoCanvasBounds, videoDropLayout } from "./video-drop";
import type { VideoDropReady } from "./video-drop";
import "./video-editor.css";
import "./video-timeline.css";

const videoFilter = [{ name: "MP4 영상", extensions: ["mp4"] }];
// 영상 가장자리의 손잡이가 잘리지 않도록 미리보기 둘레에 두는 여백입니다.
const stageGap = { width: 24, height: 16 };
const lineTools: readonly EffectKind[] = ["Rectangle", "Ellipse", "Line", "Arrow"], drawTools: readonly EffectKind[] = [...lineTools, "Text"];
const drawHint = `영상 위를 끌어서 그립니다. ${shortcutLabel("video", "size.drag")}: 굵기·크기·강도 조절 · Esc: 취소`;
const cropHint = "가장자리의 손잡이를 끌어 보일 부분을 정합니다. Esc로 끝냅니다.";
type CanvasNavigation = { pointer: number; screen: Point } & (
  { kind: "pan"; view: View } |
  { kind: "marquee"; origin: Point; at: number; clips: string[] }
);
type InlineEdit = { input: HTMLTextAreaElement; rect: Rect; size: number; finish: (value: string|null)=>void };
type Picker = { buffer: ArrayBuffer; finish: (color: string|null)=>void };
type FrameRequest = { at: number; playing: boolean; generation: number };
type Hit = { id: string; effect: boolean };
type StyleField = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
const handles = [[0,0],[1,0],[0,1],[1,1],[0,.5],[1,.5],[.5,0],[.5,1]];
type Point = { x: number; y: number };
type AssetDrag = { pointer: number; assetId: string; projectId: string; start: Point; latest: Point;
  moved: boolean; released?: Point; ready?: VideoDropReady; ids: string[] };
type Sketch = Point & { pointer: number; screenX: number; screenY: number; handle: number; effect?: string; tool: DrawTool; selection?: Promise<void> };
// 단축키 표의 이름과 화면 단추의 이름이 다른 동작만 연결합니다.
const keyActions: Record<string, string> = {
  "tool.select": "select", "tool.cut": "cut-tool", "trim.start": "trimStart", "trim.end": "trimEnd", "time.fit": "time-fit", "list.delete": "deleteAssets",
};

// 창의 틀은 열 때 만들어 단추 설명이 단축키 표와 항상 같은 키를 보이게 합니다.
const template = (): string => {
  const key = (id: string, text?: string): string => shortcutTitle("video", id, text);
  return `
<header class="v-command">${button('data-menu="new"', "새 편집", { menu: true })}${button('data-menu="settings"', "설정", { menu: true })}
<i class="eu-divider"></i><span class="eu-segmented" role="radiogroup" aria-label="보기"><button type="button" role="radio" data-act="program">편집본</button><button type="button" role="radio" data-act="source" title="고른 원본 영상 보기">원본</button></span>
<i class="eu-divider"></i>${button('data-act="undo"', "실행 취소", { icon: "undo", iconOnly: true, title: key("undo") })}${button('data-act="redo"', "다시 실행", { icon: "redo", iconOnly: true, title: key("redo") })}
<i class="eu-space"></i>${button('data-act="drawer" aria-expanded="false"', "목록·속성", { icon: "list", css: "v-narrow" })}${button('data-act="export"', "내보내기", { icon: "save", css: "eu-primary", title: key("export") })}</header>
<div class="eu-tools" role="toolbar" aria-label="도구" aria-orientation="vertical">${button('data-act="select"', "선택", { icon: "select", css: "eu-tool", title: key("tool.select") })}${button('data-act="cut-tool"', "컷", { icon: "scissors", css: "eu-tool", title: key("tool.cut") })}
<i class="eu-divider"></i>${button('data-menu="draw"', "그리기", { icon: "rectangle", css: "eu-tool", menu: true })}${button('data-tool="Mosaic"', "모자이크", { icon: "mosaic", css: "eu-tool" })}${button('data-tool="Blur"', "흐림", { icon: "blur", css: "eu-tool" })}</div>
<section class="v-stage" aria-label="미리보기"><div class="v-viewport" tabindex="0" aria-label="영상 미리보기"><canvas class="v-frame"></canvas><div class="v-draft-tiles" hidden></div><canvas class="v-trim-preview" hidden></canvas><div class="v-guides"></div><div class="v-asset-drop" hidden></div><div class="v-selection-marquee" hidden></div><div class="v-notice">목록의 영상을 이곳이나 타임라인으로 끌어 놓으세요</div></div>
<div class="v-view-zoom" role="group" aria-label="화면 확대">${button('data-act="view-in"', "화면 확대", { icon: "plus", iconOnly: true, title: `화면 확대 (${shortcutLabel("video", "view.wheel")})` })}${button('data-act="view-fit"', "화면 맞춤", { icon: "fit", iconOnly: true, title: "영상을 화면에 맞춤" })}${button('data-act="view-out"', "화면 축소", { icon: "minus", iconOnly: true, title: `화면 축소 (${shortcutLabel("video", "view.wheel")})` })}</div></section>
<section class="v-transport" aria-label="재생"><div class="v-divider" role="separator" aria-label="미리보기와 타임라인 높이 조절" aria-orientation="horizontal" tabindex="0"></div>
<div class="v-transport-side">${button('data-act="resolution"', "빈 캔버스", { title: "캔버스 해상도 설정" })}</div>
<div class="v-play-group">${button('data-act="prev"', "이전 프레임", { icon: "previous", iconOnly: true, title: key("frame.prev", "이전 프레임") })}<button type="button" data-act="play" class="v-play" aria-label="재생" title="${key("play")}">${iconMarkup("play")}</button>${button('data-act="next"', "다음 프레임", { icon: "next", iconOnly: true, title: key("frame.next", "다음 프레임") })}<span class="v-time"><b>00:00.000</b><span>/ 00:00</span><i></i></span></div>
<div class="v-transport-side"><button type="button" data-menu="quality" class="eu-button" title="미리보기 화질과 프레임률" aria-haspopup="menu" aria-expanded="false"><span class="v-wide v-muted">미리보기</span><span data-role="quality">1/1</span><span class="v-wide" data-role="fps">· 원본 FPS</span>${iconMarkup("caret", 13)}</button></div></section>
<section class="v-timeline-panel" aria-label="타임라인"><div class="v-timeline-tools">${button('data-menu="edit"', "편집", { menu: true })}${button('data-act="snap"', "스냅", { icon: "snap", title: key("snap") })}
<i class="eu-space"></i><span class="v-cache-status" role="status" hidden><i><b></b></i><span></span><span class="v-cache-memory"></span></span>
<label class="v-time-zoom">시간 확대<input type="range" data-act="time-zoom" min="0" max="100" step="any" value="0" aria-label="시간 확대" title="${key("time.in")} · ${key("time.out")} · ${shortcutLabel("video", "time.wheel")}"></label>${button('data-act="time-fit"', "전체", { title: key("time.fit") })}</div>
<div class="v-timeline-root" aria-label="다중 트랙 타임라인"></div></section>
<aside class="v-side" aria-label="영상 목록과 속성"><div class="eu-tabs" role="tablist" aria-label="오른쪽 패널"><button type="button" role="tab" data-tab="list" aria-controls="v-panel-list">영상 목록 <span data-role="count">0</span></button><button type="button" role="tab" data-tab="properties" aria-controls="v-panel-properties">속성</button><i class="eu-space"></i>${button('data-act="drawer-close"', "목록과 속성 닫기", { icon: "close", iconOnly: true, css: "v-narrow" })}</div>
<div id="v-panel-list" class="v-library" role="tabpanel" aria-label="영상 목록"><div class="v-assets eu-scroll" role="listbox" aria-label="영상 목록" aria-multiselectable="true" tabindex="0"></div><div class="v-library-tools">${button('data-act="insert"', "타임라인에 추가", { css: "eu-primary" })}${button('data-act="import"', "가져오기", { css: "eu-filled", title: key("import") })}<i class="eu-space"></i>${button('data-menu="list" aria-haspopup="menu" aria-expanded="false"', "목록 메뉴", { icon: "more", iconOnly: true })}</div></div>
<div id="v-panel-properties" class="v-properties eu-scroll" role="tabpanel" aria-label="속성" hidden></div></aside>
<footer class="v-footer"><span class="v-status eu-status" role="status">영상 목록을 불러오는 중입니다.</span><progress class="v-progress" max="100" aria-label="내보내기 진행률" hidden></progress>${button('data-act="cancelExport" hidden', "출력 취소", { css: "eu-filled" })}</footer><dialog class="v-dialog eu-dialog"></dialog>`;
};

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
  private readonly properties: VideoProperties;
  private readonly menu: EditorMenu;
  private readonly tabs: (name: string) => void;
  private readonly toolKeys = new ShortcutTools("video");
  private readonly brush = new BrushPreview();
  private readonly narrow = window.matchMedia("(max-width: 899px)");
  private readonly low = window.matchMedia("(max-height: 559px)");
  private readonly viewport: HTMLElement;
  private readonly resize: ResizeObserver;
  private readonly selectedAssets = new Set<string>();
  private readonly thumbs: VideoThumbnails;
  private readonly thumbObserver: IntersectionObserver;
  private readonly events = new AbortController();
  private state?: VideoState;
  private queue: Promise<unknown> = Promise.resolve();
  private waiting = 0;
  private problem = "";
  private hinted = "";
  private disposers: (() => void)[] = [];
  private disposed = false;
  private stage?: Stage;
  private navigation?: CanvasNavigation;
  private viewDraft?: View;
  private localTime = 0;
  private seekTicket = 0;
  private seekSent = 0;
  private seekSettled = 0;
  private seekTimer = 0;
  private presented: number | null = null;
  private presentedGeneration = -1;
  private generation = 0;
  private frameBusy = false;
  private wanted?: FrameRequest;
  private playing = false;
  private rate = 1;
  private playbackId = 0;
  private raf = 0;
  private cacheTimer = 0;
  private cachedRevision = -1;
  private cacheMemory: [number, number] = [0, 0];
  private cacheReadBusy = false;
  private exportTimer = 0;
  private anchor?: string;
  private assetKey?: string;
  private tool: DrawTool = null;
  private crop = false;
  private sketch?: Sketch;
  private sizing?: { pointer: number; input: HTMLInputElement; at: Point; x: number; start: number };
  private hover?: Point;
  private still = false;
  private draft?: Draft;
  private draftWanted?: Record<string, unknown>;
  private draftBusy = false;
  private draftGeneration = 0;
  private style: EffectStyle = {};
  private fonts?: Promise<string[]>;
  private inline?: InlineEdit;
  private picker?: Picker;
  private pickerGeneration = 0;
  private numericEffect?: string;
  private readonly clipInputs = new Map<HTMLInputElement, { ids: string[]; value: string }>();
  private height = 252;
  private assetDrag?: AssetDrag;
  private ignoreAssetClick = false;
  private area: HTMLElement;
  private pointed = false;
  private held: EventTarget | null = null;

  // 영상·오디오 출력과 입력 영역을 준비하고 창 수명에 연결합니다.
  constructor(private readonly root: HTMLElement, private readonly context: EditorContext) {
    root.classList.add("ez-video-editor", "eu");
    root.innerHTML = template();
    this.viewport = this.area = this.find(".v-viewport");
    this.find(".v-guides").after(this.brush.element);
    this.surface = new VideoSurface(this.find("canvas.v-frame"));
    this.audio = new VideoAudio(context.api);
    this.frames = new VideoFrameReader(context.api);
    this.thumbs = new VideoThumbnails(context.api);
    this.tileSurface = new VideoDraftSurface(this.find(".v-draft-tiles"));
    this.trimSurface = new VideoSurface(this.find("canvas.v-trim-preview"));
    this.timeline = new VideoTimeline(this.find(".v-timeline-root"), context.api, {
      run: (operation, args) => {
        // 타임라인에서 직접 고른 항목의 속성을 오른쪽에 보입니다.
        if (operation === "select" || operation === "selectItems" && [args?.clipIds, args?.effectIds].some(ids => Array.isArray(ids) && ids.length)) this.showTab("properties");
        return this.command(operation, args);
      },
      seek: (at, commit) => this.seek(at, commit, true),
      interact: active => this.interact(active),
      trim: request => this.previewTrim(request),
      insertAsset: (id, target) => { void this.insert(id, target); },
      textEffect: id => { void this.textEffect(id); },
      status: message => this.status(message),
    }, this.thumbs);
    this.properties = new VideoProperties(this.find(".v-properties"), this.thumbs, {
      style: style => { void this.restyle(style); },
      color: (property, value) => { void (property === "background" ? this.command("background", { color: value }) : this.restyle({ [property]: value })); },
      pick: property => { void this.editColor(property).catch(error => this.status(String(error))); },
      speed: value => { void this.command("speed", { value, ids: [...(this.state?.selection.clipIds ?? [])] }); },
      leave: () => this.refocus(),
      fonts: () => this.fontNames(),
    });
    this.thumbObserver = new IntersectionObserver(entries => {
      for (const item of entries) {
        if (!item.isIntersecting || !(item.target instanceof HTMLElement)) continue;
        this.thumbObserver.unobserve(item.target);
        void this.thumbnail(item.target);
      }
    }, { root: this.find(".v-assets"), rootMargin: "100px" });
    this.resize = new ResizeObserver(() => { this.placeStage(); this.drawGuides(); });
    this.resize.observe(this.viewport);
    const options = { signal: this.events.signal };
    this.menu = new EditorMenu(root, options.signal);
    this.tabs = bindTabs(this.find(".eu-tabs"), name => this.showTab(name), options.signal);
    this.showTab("list");
    rovingFocus(this.find(".v-command .eu-segmented"), "button", item => item.click());
    this.narrow.addEventListener("change", () => this.drawer(false), options);
    root.addEventListener("click", this.clicked, options);
    root.addEventListener("change", this.changed, options);
    root.addEventListener("focusin", this.focused, options);
    root.addEventListener("focusout", event => {
      if (event.target instanceof HTMLInputElement) this.clipInputs.delete(event.target);
      if (event.target instanceof HTMLTextAreaElement) this.endStyleDraft();
    }, options);
    root.addEventListener("input", this.numberInputChanged, options);
    bindFocusRing(root, options.signal);
    bindNumbers(root, options.signal);
    bindVideoNumberDrag(root, options.signal, (active, input) => {
      if (active) { this.startStyleDraft(input); return; }
      if (input.dataset.style) this.endStyleDraft();
      if (!input.closest("dialog")) this.refocus();
    });
    window.addEventListener("pointerdown", event => { this.pointed = true; this.held = event.target; this.foldStatus(); }, { ...options, capture: true });
    window.addEventListener("keydown", () => { this.pointed = false; this.foldStatus(); }, { ...options, capture: true });
    for (const name of ["pointerup", "pointercancel"] as const) window.addEventListener(name, this.released, { ...options, capture: true });
    // 단추가 꺼지거나 사라져 초점이 본문으로 돌아간 뒤에도 같은 키를 받습니다.
    window.addEventListener("keydown", this.keys, options);
    this.find(".v-assets").addEventListener("pointerdown", this.assetDown, options);
    this.find(".v-assets").addEventListener("dblclick", event => {
      const id = event.target instanceof Element ? event.target.closest<HTMLElement>(".v-asset")?.dataset.assetId : undefined;
      if (id && !event.ctrlKey && !event.metaKey && !event.shiftKey) void this.openSource(id);
    }, options);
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
      if ((this.navigation ?? this.sizing)?.pointer === event.pointerId) this.canvasCancel();
    }, options);
    this.viewport.addEventListener("pointerleave", () => { this.hover = undefined; this.showBrush(); }, options);
    // 누르고 놓을 때 외곽선을 다시 그리면 dblclick이 오지 않을 수 있어 놓는 순간의 누른 횟수로 판정합니다.
    this.viewport.addEventListener("mouseup", event => { if (event.button === 0 && event.detail === 2 && this.still) this.canvasDouble(event); }, options);
    this.viewport.addEventListener("contextmenu", event=>{
      if (this.picker) {event.preventDefault();this.finishPicker(null);}
    },options);
    this.viewport.addEventListener("wheel", event => {
      if (event.ctrlKey) { event.preventDefault(); void this.viewZoom(event.deltaY < 0 ? 1.15 : 1 / 1.15); }
    }, { ...options, passive: false });
    this.find(".v-divider").addEventListener("pointerdown", this.divider, options);
    this.find(".v-divider").addEventListener("keydown", this.dividerKey, options);
    this.find(".v-divider").addEventListener("keyup", event => {
      if (event.key === "ArrowUp" || event.key === "ArrowDown") void this.update("video.preferences", { timelineHeight: this.height });
    }, options);
  }

  // 외부에서 전달된 경로와 다시 열린 창의 요청을 동일하게 받고 단축키가 바로 듣도록 미리보기에 초점을 둡니다.
  async open(): Promise<void> {
    this.disposers = await Promise.all([
      this.context.onOpen(payload => this.openPayload(payload)),
      this.context.api.onFileDrop((paths, position) => { void this.externalDrop(paths, position); }),
    ]);
    await this.openPayload(this.context.initial);
    this.cacheTimer = window.setInterval(() => { void this.refreshCache(); }, 260);
    this.viewport.focus({ preventScroll: true });
  }

  // 최초 전달된 파일 목록을 기존 열기 계약으로 정규화합니다.
  private openPayload(payload: unknown): Promise<void> {
    const args = Array.isArray(payload) ? { paths: payload } : payload && typeof payload === "object" ? payload : {};
    return this.update("video.open", args, true);
  }

  // 오른쪽 탭을 바꿉니다. 좁은 창의 서랍은 사용자가 연 경우에만 보입니다.
  private showTab(name: string): void { this.tabs(name); }

  // 좁은 창에서만 목록과 속성을 서랍으로 여닫습니다.
  private drawer(open: boolean): void {
    const shown = open && this.narrow.matches;
    if (!shown && this.narrow.matches && this.find(".v-side").contains(document.activeElement)) this.refocus();
    this.root.classList.toggle("v-drawer", shown);
    this.find("[data-act=drawer]").setAttribute("aria-expanded", String(shown));
  }

  // 마지막으로 쓴 캔버스나 타임라인으로 초점을 돌려 단축키가 이어지게 합니다.
  private refocus(): void { this.area.focus({ preventScroll: true }); }

  // 초점이 놓인 작업 영역과 숫자 칸의 처음 값, 그때 고른 클립을 기억합니다.
  private focused = (event: FocusEvent): void => {
    const field = event.target;
    if (!(field instanceof HTMLElement)) return;
    for (const area of [this.viewport, this.timeline.root]) if (area.contains(field)) this.area = area;
    if (field instanceof HTMLInputElement && field.type === "number" && field.closest(".v-properties"))
      this.clipInputs.set(field, { ids: [...(this.state?.selection.clipIds ?? [])], value: field.value });
  };

  // 막대를 놓으면 값이 그대로여도 초안을 끝내고 편집하던 곳으로 초점을 돌립니다.
  private released = (event: PointerEvent): void => {
    this.held = null;
    const field = event.target;
    if (field instanceof HTMLInputElement && field.type === "range" && !field.closest("dialog"))
      window.setTimeout(() => { if (!this.disposed) { this.endStyleDraft(); this.refocus(); } });
  };

  // 설치된 글꼴 이름은 처음 필요할 때 한 번만 받아 이름순으로 둡니다.
  private fontNames(): Promise<string[]> {
    return this.fonts ??= this.context.api.call<string[]>("video.fonts").then(names => names.sort((a, b) => a.localeCompare(b, "ko")))
      .catch(() => { this.fonts = undefined; return []; });
  }

  // 꺼진 줄의 영상과 숨긴 효과는 캔버스에서 고르거나 옮기지 않습니다.
  private shown(item: Clip | Effect, at: number): boolean {
    const track = [...this.state!.tracks, ...this.state!.effectTracks].find(value => value.id === item.trackId);
    return item.start <= at && at < item.end && track?.isVisible !== false && !("isVisible" in item && !item.isVisible);
  }

  // 화면의 한 점에서 가장 위에 보이는 영상이나 효과를 찾고 가는 선은 조금 넓게 받습니다.
  private topAt(point: Point, at: number): Hit | undefined {
    const state = this.state!, slack = 6 / (this.stage?.scale ?? 1);
    const inside = (rect: Rect | undefined, extra = 0): boolean => !!rect && point.x >= rect.x - extra && point.x <= rect.x + rect.width + extra &&
      point.y >= rect.y - extra && point.y <= rect.y + rect.height + extra;
    for (const layer of [...state.layerOrder].reverse()) {
      const effect = state.effects.find(item => item.trackId === layer && this.shown(item, at) &&
        inside(item, ["Line", "Arrow"].includes(effectKind(item)) ? slack : 0));
      if (effect) return { id: effect.id, effect: true };
      const clip = state.clips.find(item => item.trackId === layer && this.shown(item, at) && inside(state.placements.find(place => place.id === item.placementId)));
      if (clip) return { id: clip.id, effect: false };
    }
    return undefined;
  }

  // 화면에서 직접 고른 항목의 속성을 오른쪽에 보입니다.
  private pick(hit: Hit, event: MouseEvent): Promise<void> {
    this.showTab("properties");
    return this.command("select", { ...hit, toggle: event.ctrlKey, extend: event.shiftKey });
  }

  // 텍스트가 가장 위에 있을 때만 두 번 눌러 그 자리에서 고칩니다.
  private canvasDouble = (event: MouseEvent): void => {
    const state = this.state, at = this.presented, point = this.world(event.clientX, event.clientY);
    if (!state || state.sourceMode || at === null || !point || this.inline || this.picker || this.tool && this.tool !== "Text") return;
    const hit = this.topAt(point, at), effect = state.effects.find(item => item.id === hit?.id);
    if (effect && effectKind(effect) === "Text") { event.preventDefault(); void this.textEffect(effect.id); }
  };

  // 화면 안의 텍스트는 원래 프레임에서 실제 입력을 받고 확정 전에는 프로젝트를 바꾸지 않습니다.
  private readInline(text:string,rect:Rect,size:number,font?:string):Promise<string|null> {
    if (this.inline) return Promise.resolve(null);
    const input=node("textarea","v-inline-text");
    input.value=text;input.setAttribute("aria-label","텍스트 내용");input.spellcheck=false;
    if (font) input.style.fontFamily=JSON.stringify(font);
    this.viewport.append(input);
    return new Promise(resolve=>{
      // 입력 종료 시 캔버스 키보드 포커스를 복원합니다.
      const finish=(value:string|null)=>{
        if (this.inline?.input!==input) return;
        this.inline=undefined;input.remove();this.hint();
        if (!this.disposed) this.viewport.focus({preventScroll:true});
        resolve(value);
      };
      this.inline={input,rect,size,finish};
      input.addEventListener("input",()=>this.positionInline());
      // Enter·Shift+Enter·IME 입력을 따로 처리합니다.
      input.addEventListener("keydown",event=>{
        const command=imageTextKey(event.key,event.shiftKey,event.isComposing||event.keyCode===229);
        if (!command) return;
        event.preventDefault();event.stopPropagation();finish(command==="apply"?input.value:null);
      });
      this.positionInline();input.focus({preventScroll:true});input.select();
      this.hint("텍스트 입력 · Enter: 확정 · Shift+Enter: 줄바꿈 · Esc: 취소");
    });
  }

  // 글자 입력 상자는 확대한 뒤에도 원래 자리를 따르고, 글이 늘어나도 화면 밖으로 잘리지 않습니다.
  private positionInline():void {
    const item=this.inline, stage=this.stage, canvas=this.state?.canvas;
    if (!item||!stage||!canvas) return;
    const {input,rect,size}=item;
    Object.assign(input.style,{width:`${Math.max(80,rect.width*stage.scale)}px`,fontSize:`${Math.min(256,Math.max(8,size*stage.scale))}px`,height:"auto"});
    input.style.height=`${Math.max(30,input.scrollHeight+2)}px`;
    const x=stage.left+(rect.x-canvas.x)*stage.scale, y=stage.top+(rect.y-canvas.y)*stage.scale;
    input.style.left=`${Math.max(0,Math.min(x,this.viewport.clientWidth-input.offsetWidth))}px`;
    input.style.top=`${Math.max(0,Math.min(y,this.viewport.clientHeight-input.offsetHeight))}px`;
  }

  // 효과의 값을 바꾸는 동안에는 실제 타일 초안만 보이고 이력은 놓을 때 한 번만 남깁니다.
  private startStyleDraft(field: HTMLElement): void {
    const effect = this.styled();
    if (!field.dataset.style || !effect || this.numericEffect) return;
    this.stop(); this.tileSurface.clear(); this.numericEffect = effect.id; this.interact(true);
  }

  // 확정한 값이 반영된 뒤에 초안을 걷어 이전 모양이 잠깐 보이지 않게 합니다.
  private endStyleDraft(applied?: Promise<unknown>): void {
    if (!this.numericEffect) return;
    this.numericEffect = undefined; this.draftWanted = undefined;
    const generation = ++this.draftGeneration;
    void Promise.resolve(applied).finally(() => {
      if (this.disposed || generation !== this.draftGeneration || this.numericEffect || this.sketch) return;
      this.draft = undefined;
      this.interact(false); this.requestFrame(this.localTime); this.drawGuides();
    });
  }

  // 입력 종류에 맞는 값으로 바꾸고 비었거나 숫자가 아니면 아무것도 바꾸지 않게 합니다.
  private fieldValue(field: StyleField): string | number | boolean | undefined {
    if (!(field instanceof HTMLInputElement)) return field.value.trim() ? field.value : undefined;
    if (field.type === "checkbox") return field.checked;
    if (!Number.isFinite(field.valueAsNumber)) return undefined;
    const value = Math.min(field.max ? Number(field.max) : Infinity, Math.max(field.min ? Number(field.min) : -Infinity, field.valueAsNumber));
    return field.dataset.style === "opacity" ? value / 100 : value;
  }

  // 막대와 글 상자는 첫 입력부터, 숫자 칸은 끌기 시작한 뒤부터 마지막 값을 초안으로 보입니다.
  private numberInputChanged = (event: Event): void => {
    const field = event.target;
    if (!(field instanceof HTMLInputElement || field instanceof HTMLTextAreaElement)) return;
    if (field.dataset.act === "time-zoom") { this.timeline.zoomTo(this.zoomScale(Number(field.value))); return; }
    if (!field.dataset.style) return;
    if (field instanceof HTMLTextAreaElement || field.type === "range") this.startStyleDraft(field);
    const value = this.fieldValue(field);
    if (!this.numericEffect || value === undefined) return;
    this.draftWanted = { kind: "style", id: this.numericEffect, style: { [field.dataset.style]: value } };
    void this.previewDraft();
  };

  // 속성 탭이 고칠 효과를 찾습니다. 켜 둔 도구와 종류가 다르면 새로 그릴 모양만 고칩니다.
  private styled(): Effect | undefined {
    const state = this.state, primary = state?.selection.primary;
    const effect = primary?.isEffect && !state!.sourceMode ? state!.effects.find(item => item.id === primary.id) : undefined;
    return effect && this.tool && effectKind(effect) !== this.tool ? undefined : effect;
  }

  // 바꾼 값은 고른 효과에 적용하고 켜 둔 도구가 있으면 다음에 그릴 모양으로도 기억합니다.
  private async restyle(style: EffectStyle): Promise<void> {
    const effect = this.styled(), tasks: Promise<void>[] = [];
    if (this.tool && style.text === undefined) {
      this.style = { ...this.style, ...style };
      tasks.push(this.update("video.preferences", { effectStyle: this.style }));
    }
    if (effect) tasks.push(this.command("effectStyle", { id: effect.id, style }));
    await Promise.all(tasks);
  }

  // 선택한 색상은 확정 버튼에서만 현재 효과 또는 배경에 반영합니다.
  private async editColor(property:ColorProperty):Promise<void> {
    const effect=this.styled(), alpha=property!=="background";
    let value=property==="background"?this.state?.backgroundColor??"#FF000000":
      (effect?.style??this.style)[property]??(property==="strokeColor"?"#FFFF453A":"#00FFFFFF");
    const title=property==="background"?"배경색":property==="fillColor"?"채움색":(this.tool??(effect&&effectKind(effect)))==="Text"?"글자색":"선색";
    while (!this.disposed) {
      let sample=false;
      let read=()=>value;
      const result=await this.dialog(title,panel=>{
        read=createVideoPalette(panel,value,alpha);
        if (!this.state?.displayDuration||this.state.sourceMode) return;
        const button=node("button","eu-button eu-filled","스포이드");button.type="button";
        button.addEventListener("click",()=>{sample=true;this.find<HTMLDialogElement>(".v-dialog").close("sample");});
        panel.append(button);
      },"확정");
      if (sample) {
        const picked=await this.pickColor();
        if (!picked) return;
        value=picked;
        continue;
      }
      if (!result||this.styled()?.id!==effect?.id) return;
      if (property==="background") await this.command("background",{color:read()});
      else await this.restyle({[property]:read()});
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
    this.hint("스포이드: 캔버스의 색상을 클릭하세요. Esc 또는 오른쪽 클릭으로 취소합니다.");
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
    if (request) this.hint();
    this.viewport.classList.remove("v-eyedropper");
    request?.finish(color);
  }

  // 고정 화면 요소를 검증하여 가져옵니다.
  private find<T extends HTMLElement>(selector: string): T {
    const result = this.root.querySelector<T>(selector);
    if (!result) throw new Error("영상 편집 화면 요소를 찾을 수 없습니다.");
    return result;
  }

  // 아직 저장하지 않은 재생 위치를 먼저 확정한 뒤 편집 요청을 입력 순서로 보냅니다.
  private async update(method: string, args: unknown = {}, preview = false): Promise<void> {
    this.flushSeek();
    await this.send(method, args, preview);
  }

  // 응답을 받은 순서대로 적용하고 실패하면 편집본을 그대로 둔 채 상태 줄에 알립니다. 다음 조작이 성공하면 지난 오류는 지웁니다.
  private async send(method: string, args: unknown, preview: boolean, seek?: number): Promise<void> {
    this.waiting++;
    const next = this.queue.then(async () => {
      if (this.disposed) return;
      const result = await this.context.api.call<VideoState>(method, args).finally(() => { if (seek !== undefined) this.seekSettled = seek; });
      if (!this.disposed) this.apply(result, preview);
    });
    this.queue = next.catch(() => undefined);
    try {
      await next;
      if (this.problem && this.find(".v-status").textContent === this.problem) this.status("");
      this.problem = "";
    } catch (error) { this.problem = String(error); this.status(this.problem); } finally { this.waiting--; }
  }

  // 편집 모델에 변경을 전달하고 재생 중이면 해당 편집을 확정하기 전에 멈춥니다.
  private async command(operation: string, args: Record<string, unknown> = {}): Promise<void> {
    if (!["select","clearSelection","selectAll","selectItems","selectPlacements","view","timelineZoom","copy"].includes(operation)) this.stop();
    await this.update("video.command", { operation, ...args });
  }

  // 호스트 상태와 달라진 장면에만 새 프레임을 요청합니다.
  private apply(next: VideoState, preview: boolean): void {
    const old = this.state;
    this.state = next;
    if (this.assetDrag && this.assetDrag.projectId !== next.projectId) this.cancelAssetDrag();
    if (!old) { this.style = { ...next.effectStyle }; this.height = next.timelineHeight ?? 252; }
    this.timeline.snap = next.snap ?? this.timeline.snap;
    // 재생하거나 새 위치로 옮기는 중에는 늦게 도착한 이전 위치로 되돌아가지 않습니다.
    if (!this.playing && this.seekTicket === this.seekSettled) this.localTime = next.position;
    if (next.sourceMode || !next.selection.clipIds.length) this.crop = false;
    const changed = !old || old.projectId !== next.projectId || old.revision !== next.revision ||
      old.sourceMode !== next.sourceMode || old.sourceAsset !== next.sourceAsset || old.divisor !== next.divisor || old.fps !== next.fps;
    if (changed) { this.generation++; this.timeline.setCached([]); this.showCache([]); this.cachedRevision = -1; }
    this.root.style.setProperty("--video-timeline-height", `${this.height}px`);
    this.timeline.setPosition(next.sourceMode ? 0 : this.localTime);
    this.timeline.render(next);
    this.renderAssets(); this.effectOptions(); this.placeStage(); this.controls(); this.drawGuides();
    if (next.message) this.status(next.message);
    else if (!old) this.status("목록의 영상을 타임라인으로 끌어 놓으세요. 편집은 자동 저장됩니다.");
    if (preview || changed) this.requestFrame(this.localTime, this.playing);
  }

  // 현재 보기·도구·선택에 맞춰 단추의 사용 여부와 눌린 상태, 설명을 갱신합니다.
  private controls(): void {
    const state = this.state;
    if (!state) return;
    for (const [name, active] of Object.entries({ undo: state.canUndo, redo: state.canRedo,
      source: !!state.sourceAsset || !!this.selectedAssets.size, insert: !!state.sourceAsset || !!this.selectedAssets.size,
      prev: state.displayDuration > 0, play: state.displayDuration > 0, next: state.displayDuration > 0,
      resolution: state.canvas.width > 0, export: state.duration > 0 && !this.exportTimer })) {
      this.find<HTMLButtonElement>(`[data-act="${name}"]`).disabled = !active;
    }
    for (const [name, on] of [["program", !state.sourceMode], ["source", state.sourceMode]] as const) {
      const item = this.find(`[data-act="${name}"]`);
      item.setAttribute("aria-checked", String(on));
      item.tabIndex = on ? 0 : -1;
    }
    for (const [name, active] of Object.entries({ select: !this.timeline.razor && !this.tool, "cut-tool": this.timeline.razor, snap: this.timeline.snap }))
      this.find(`[data-act="${name}"]`).setAttribute("aria-pressed", String(active));
    const drawing = this.tool && drawTools.includes(this.tool) ? this.tool : null, draw = this.find("[data-menu=draw]");
    draw.setAttribute("aria-pressed", String(!!drawing));
    draw.querySelector("span")!.textContent = drawing ? effectNames[drawing] : "그리기";
    draw.title = drawing ? this.toolTitle(drawing) : `그리기 (${drawTools.map(tool => effectNames[tool]).join("·")})`;
    this.setIcon(draw, drawing ? effectIcons[drawing] : "rectangle");
    for (const item of this.root.querySelectorAll<HTMLElement>("[data-tool]")) {
      const tool = item.dataset.tool as EffectKind;
      item.setAttribute("aria-pressed", String(tool === this.tool));
      item.title = this.toolTitle(tool);
    }
    this.viewport.classList.toggle("v-drawing", !!this.tool && !state.sourceMode);
    const play = this.find("[data-act=play]"), shuttle = this.playing && this.rate !== 1;
    play.setAttribute("aria-label", this.playing ? "일시정지" : "재생");
    this.setIcon(play, this.playing ? "pause" : "play");
    this.find(".v-time i").textContent = shuttle ? `${this.rate < 0 ? "−" : ""}${Math.abs(this.rate)}×` : "";
    this.find("[data-role=quality]").textContent = `1/${state.divisor}`;
    this.find("[data-role=fps]").textContent = `· ${state.fps ? `${state.fps}` : "원본"} FPS`;
    this.find("[data-act=resolution] span").textContent = state.canvas.width ? `${state.canvas.width} × ${state.canvas.height}` : "빈 캔버스";
    this.find("[data-role=count]").textContent = String(state.assets.length);
    this.find(".v-notice").hidden = state.displayDuration > 0;
    this.find(".v-time").title = `재생 위치 / 전체 길이 ${clock(state.displayDuration)}`;
    const zoom = this.find<HTMLInputElement>("[data-act=time-zoom]");
    if (this.held !== zoom) zoom.value = String(this.zoomValue(this.timeline.scale));
    this.showTime();
  }

  // 도구 이름 뒤에 지금 그 도구를 고르는 키를 적습니다.
  private toolTitle(tool: EffectKind): string {
    const key = this.toolKeys.key(tool);
    return effectNames[tool] + (key ? ` (${key})` : "");
  }

  // 그림이 달라진 때만 단추의 아이콘을 바꿉니다.
  private setIcon(button: HTMLElement, name: IconName): void {
    if (button.dataset.icon === name) return;
    button.dataset.icon = name;
    button.querySelector("svg")!.replaceWith(icon(name));
  }

  // 재생 중에는 시간자와 영상만 바꾸고 한 시간이 넘을 때만 시를 적습니다.
  private showTime(): void {
    const total = this.state?.displayDuration ?? 0, [now, end] = this.find(".v-time").children;
    now!.textContent = shortClock(this.localTime, 3, total >= 3600);
    end!.textContent = `/ ${shortClock(total, 1).replace(/\.0$/, "")}`;
  }

  // 고른 항목이나 켜 둔 도구의 설정을 영상 크기와 관계없는 오른쪽 속성 탭에 보입니다.
  private effectOptions(): void {
    if (this.state) this.properties.show(this.state, this.tool, this.styled(), this.style, this.crop);
    this.showBrush();
  }

  // 목록은 원본 정보가 바뀔 때만 다시 만들고 평소에는 고른 표시만 바꿉니다.
  private renderAssets(): void {
    const assets = this.state?.assets ?? [], root = this.find(".v-assets");
    for (const id of this.selectedAssets) if (!assets.some(item => item.id === id)) this.selectedAssets.delete(id);
    const key = JSON.stringify(assets.map(item => [item.id, item.name, item.available, item.duration, item.width, item.height, item.createdAt]));
    if (key !== this.assetKey) {
      this.assetKey = key;
      this.thumbObserver.disconnect();
      root.replaceChildren(...assets.map(asset => {
        const row = node("div", "v-asset"), thumb = node("div", "v-thumb"), labels = node("div", "v-asset-text"), url = this.thumbs.get(asset.id);
        row.dataset.assetId = asset.id; row.draggable = false; row.setAttribute("role", "option");
        row.classList.toggle("missing", !asset.available);
        row.title = `${asset.name}\n${new Date(asset.createdAt).toLocaleString("ko-KR")}\n두 번 눌러 원본 보기`;
        thumb.append(icon("film", 22), node("em", "", shortClock(asset.duration, 0)));
        if (url) this.showThumbnail(thumb, url);
        else if (asset.available) this.thumbObserver.observe(row);
        labels.append(node("strong", "", asset.name), node("span", "", asset.available ? `${asset.width} × ${asset.height}` : "원본 없음"),
          node("span", "", whenText(asset.createdAt)));
        row.append(thumb, labels);
        return row;
      }));
      if (!assets.length) root.append(node("p", "v-hint", "캡처한 영상이 없습니다. ‘가져오기’로 MP4 영상을 추가하세요."));
    }
    for (const row of root.children) if (row instanceof HTMLElement && row.dataset.assetId)
      row.setAttribute("aria-selected", String(this.selectedAssets.has(row.dataset.assetId)));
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
      this.root.setPointerCapture(drag.pointer); this.root.classList.add("v-asset-dragging");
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
      this.hint(`${ready.items.length}개 영상 · ${clock(at)}에 추가`); return;
    }
    const stage = this.stage;
    if (!stage) { this.hint(`${ready.items.length}개 영상으로 편집 시작`); return; }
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
    this.hint(`${ready.items.length}개 영상 · ${clock(ready.at)} · 캔버스 ${layout.canvas.width} × ${layout.canvas.height}`);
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
      this.viewport.clientWidth, this.viewport.clientHeight, stageGap) : undefined;
    if (retained && retained.zoom >= .05 && retained.zoom <= 16) this.viewDraft = retained;
    try {
      await this.update("video.insert", { projectId: drag.projectId, assetIds: ready.items.map(item => item.id), ...args }, true);
      if (this.viewDraft && this.state?.projectId === drag.projectId && this.state.clips.length === before.clips.length + ready.items.length)
        await this.command("view", this.viewDraft);
      await this.fitTimeline();
    } finally { this.viewDraft = undefined; this.placeStage(); this.drawGuides(); }
  }

  // 취소·문서 교체·창 종료 시 준비 중인 드래그와 표시·안내만 버립니다.
  private cancelAssetDrag = (): void => {
    const drag = this.assetDrag; this.assetDrag = undefined;
    if (drag?.moved) this.hint();
    this.root.classList.remove("v-asset-dragging");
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

  // 보이는 목록의 장면만 요청하고 받은 뒤에 기본 그림을 바꿉니다.
  private async thumbnail(row: HTMLElement): Promise<void> {
    const url = await this.thumbs.load(row.dataset.assetId!), thumb = row.querySelector<HTMLElement>(".v-thumb");
    if (url && thumb && row.isConnected) this.showThumbnail(thumb, url);
  }

  // 길이 표시는 남기고 기본 그림만 원본 장면으로 바꿉니다.
  private showThumbnail(thumb: HTMLElement, url: string): void {
    const image = node("img");
    image.alt = ""; image.src = url; image.draggable = false;
    thumb.firstElementChild!.replaceWith(image);
  }

  // 한 번 누르면 고르기만 하고 원본은 두 번 누르거나 ‘원본’을 골라야 엽니다.
  private chooseAsset(asset: Asset, event: MouseEvent): void {
    const assets = this.state?.assets ?? [], add = event.ctrlKey || event.metaKey;
    this.find(".v-assets").focus({ preventScroll: true });
    const first = event.shiftKey ? assets.findIndex(item => item.id === this.anchor) : -1, last = assets.indexOf(asset);
    if (first >= 0) {
      if (!add) this.selectedAssets.clear();
      for (const item of assets.slice(Math.min(first, last), Math.max(first, last) + 1)) this.selectedAssets.add(item.id);
    } else {
      if (!add) this.selectedAssets.clear();
      if (!add || !this.selectedAssets.delete(asset.id)) this.selectedAssets.add(asset.id);
      this.anchor = asset.id;
    }
    this.renderAssets(); this.controls();
  }

  // 원본 영상은 편집본과 따로 처음부터 보여 줍니다.
  private async openSource(id: string): Promise<void> {
    if (!this.state?.assets.some(asset => asset.id === id && asset.available)) return;
    this.stop(); await this.update("video.source", { assetId: id }, true);
  }

  // 캔버스 원본 크기와 별도로 손잡이 자리를 남긴 미리보기의 맞춤 비율을 적용합니다.
  private placeStage(): void {
    const state = this.state;
    if (!state?.canvas.width || !state.canvas.height) {
      this.stage = undefined;
      Object.assign(this.find(".v-frame").style, { width: "0", height: "0" });
      return;
    }
    const fit = Math.min((this.viewport.clientWidth - stageGap.width) / state.canvas.width, (this.viewport.clientHeight - stageGap.height) / state.canvas.height);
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
    host.replaceChildren(); this.showBrush();
    if (!state || !this.stage || state.sourceMode || at === null || this.presentedGeneration !== this.generation) return;
    const selected = new Set(state.selection.clipIds);
    if (this.navigation?.kind === "marquee") for (const id of this.navigation.clips) selected.add(id);
    const ids = new Set(state.clips.filter(clip => selected.has(clip.id) && this.shown(clip, at)).map(clip => clip.placementId));
    const placements = this.draft?.placements ?? state.placements.filter(p => ids.has(p.id));
    const group = bounds(placements);
    if (group) {
      if (placements.length > 1) for (const placement of placements) this.paintOutline(host,placement,false);
      this.paintOutline(host,group,true);
    }
    const effect = this.draft?.effect ?? this.shownEffect(at);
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

  // 지금 화면에 보이는 선택 효과를 찾고 여러 개면 마지막에 고른 효과를 먼저 씁니다.
  private shownEffect(at: number): Effect | undefined {
    const { effects, selection } = this.state!;
    const chosen = effects.filter(item => selection.effectIds.includes(item.id) && this.shown(item, at));
    return chosen.find(item => item.id === selection.primary?.id) ?? chosen[0];
  }

  // 도형 도구에서는 포인터 자리에 선 굵기를 원으로 보이고, 끌어서 바꾸는 동안에는 누른 자리에 색과 값까지 보입니다.
  private showBrush(): void {
    const { sizing, stage, tool } = this, input = sizing?.input, at = sizing?.at ?? this.hover;
    const line = input ? input.dataset.style === "strokeWidth" : !!tool && lineTools.includes(tool);
    const busy = this.sketch || this.navigation || this.picker || this.state?.sourceMode;
    if (!at || !stage || !input && (!line || busy)) { this.brush.hide(); return; }
    const width = input ? input.valueAsNumber : this.style.strokeWidth ?? 4, color = (this.styled()?.style ?? this.style).strokeColor ?? "#FFFF453A";
    this.brush.show(at.x, at.y, line ? width * stage.scale : 0,
      ...(input ? [`${input.getAttribute("aria-label")} ${width} ${input.nextElementSibling?.textContent ?? ""}`, `#${color.slice(3)}${color.slice(1, 3)}`] as const : []));
  }

  // 속성 탭의 굵기·크기·강도 칸을 캔버스에서 끌어 바꾸기 시작합니다. 그런 칸이 없으면 아무 일도 하지 않습니다.
  private beginSize(event: PointerEvent): void {
    this.viewport.focus({ preventScroll: true });
    const input = this.find(".v-properties").querySelector<HTMLInputElement>("[data-style=strokeWidth], [data-style=fontSize], [data-style=strength]");
    if (!input || !Number.isFinite(input.valueAsNumber)) return;
    const view = this.viewport.getBoundingClientRect();
    event.preventDefault(); muteContextMenu(this.events.signal);
    this.sizing = { pointer: event.pointerId, input, at: { x: event.clientX - view.left, y: event.clientY - view.top }, x: event.clientX, start: input.valueAsNumber };
    this.viewport.setPointerCapture(event.pointerId);
    this.viewport.classList.add("v-sizing");
    this.showBrush();
  }

  // 바뀐 값만 숫자 칸을 끌 때와 같은 초안으로 보입니다.
  private moveSize(x: number): void {
    const { input, x: from, start } = this.sizing!, value = dragSize(start, x - from, Number(input.min), Number(input.max));
    if (!input.isConnected) { this.endSize(false); return; }
    if (value === input.valueAsNumber) return;
    input.classList.add("v-dragging-number"); this.startStyleDraft(input);
    input.value = String(value); input.dispatchEvent(new Event("input", { bubbles: true }));
    this.showBrush();
  }

  // 놓으면 달라진 값을 한 번만 확정하고 취소하면 처음 값으로 돌아갑니다.
  private endSize(apply: boolean): void {
    const { pointer, input, start } = this.sizing!;
    this.sizing = undefined;
    if (this.viewport.hasPointerCapture(pointer)) this.viewport.releasePointerCapture(pointer);
    this.viewport.classList.remove("v-sizing"); input.classList.remove("v-dragging-number");
    if (!apply) input.value = String(start);
    else if (input.valueAsNumber !== start) input.dispatchEvent(new Event("change", { bubbles: true }));
    this.endStyleDraft(); this.showBrush();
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
    if (this.inline || this.navigation || this.sketch || this.sizing) return;
    if (event.button === 2 && event.altKey) { this.beginSize(event); return; }
    this.still = false;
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
    let selection: Promise<void> | undefined, effect = box?.dataset.effect;
    if (!this.tool && !box) {
      const hit = at === null ? undefined : this.topAt(point, at);
      if (!hit) {
        if (event.shiftKey && at !== null) this.beginNavigation(event, { kind: "marquee", pointer: event.pointerId, screen, origin: point, at, clips: [] });
        else void this.command("clearSelection");
        return;
      }
      if (!(hit.effect ? state.selection.effectIds : state.selection.clipIds).includes(hit.id) || event.ctrlKey || event.shiftKey) selection = this.pick(hit, event);
      if (event.ctrlKey || event.shiftKey) return;
      if (hit.effect) effect = hit.id;
    }
    const handle = event.target.dataset.handle === undefined ? -1 : Number(event.target.dataset.handle);
    if (this.crop && handle < 0) return;
    this.stop(); this.tileSurface.clear(); this.interact(true);
    this.viewport.focus({preventScroll:true});
    this.sketch = {...point,pointer:event.pointerId,screenX:event.clientX,screenY:event.clientY,handle,effect,tool:this.tool,selection};
    this.viewport.setPointerCapture(event.pointerId);
  };

  // 포인터 이동은 마지막 초안 하나만 보내고 입력 중 도형 영역을 표시합니다.
  private canvasMove = (event: PointerEvent): void => {
    const view = this.viewport.getBoundingClientRect();
    this.hover = { x: event.clientX - view.left, y: event.clientY - view.top };
    if (this.sizing) { if (this.sizing.pointer === event.pointerId) this.moveSize(event.clientX); return; }
    this.showBrush();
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

  // 사용자 조작을 한 번만 이력으로 확정하고 움직이지 않은 클릭은 그 자리의 맨 위 항목을 고릅니다.
  private canvasUp = (event: PointerEvent): void => {
    if (this.sizing) { if (this.sizing.pointer === event.pointerId) this.endSize(true); return; }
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
    const still = this.still = Math.hypot(event.clientX-sketch.screenX,event.clientY-sketch.screenY) < 2;
    void (async () => {
      try {
        await sketch.selection;
        if (still) {
          const hit = sketch.tool || sketch.selection || sketch.handle >= 0 || this.presented === null ? undefined : this.topAt(point, this.presented);
          if (hit && hit.id !== this.state?.selection.primary?.id) await this.pick(hit, event);
          return;
        }
        if (sketch.tool) {
          const style = {...this.style}, dx = point.x-sketch.x, dy = point.y-sketch.y;
          if (sketch.tool === "Text") {
            const rect={x:Math.min(sketch.x,point.x),y:Math.min(sketch.y,point.y),width:Math.max(1,Math.abs(dx)),height:Math.max(1,Math.abs(dy))};
            const text = await this.readText("",rect,style.fontSize??32,style.fontFamily);
            if (text === null) return;
            style.text = text;
          }
          await this.command("addEffect",{kind:sketch.tool,x:Math.min(sketch.x,point.x),y:Math.min(sketch.y,point.y),width:Math.max(1,Math.abs(dx)),
            height:Math.max(1,Math.abs(dy)),flipX:dx<0,flipY:dy<0,style});
          this.showTab("properties");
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
    navigation.clips = state.clips.filter(clip => hits.has(clip.placementId) && this.shown(clip, navigation.at)).map(clip => clip.id);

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
    if (this.sizing) { this.endSize(false); return; }
    if (this.navigation) {
      this.clearNavigation();
      this.viewDraft = undefined;
      this.placeStage();
    }
    this.sketch=undefined; this.draft=undefined; this.draftWanted=undefined; this.draftGeneration++;
    this.interact(false); this.tileSurface.clear(); this.viewport.classList.remove("v-inspecting"); this.drawGuides();
  };

  // 포인터 조작 도중에는 선택 프레임 선행 렌더를 멈추고 옮기던 재생 위치는 먼저 확정합니다.
  private interact(active: boolean): void {
    this.flushSeek();
    const next = this.queue.then(async () => { if (!this.disposed) await this.context.api.call("video.interaction",{active,at:this.presented??this.localTime}); });
    this.queue = next.catch(error=>this.status(String(error)));
  }

  // 타임라인·캔버스·목록 드롭을 표시된 대상 좌표에 연결합니다.
  private async externalDrop(paths: string[], position?: Point): Promise<void> {
    if (this.disposed || !paths.length) return;
    const target=position ? document.elementFromPoint(position.x,position.y):null;
    const timeline=target?.closest(".v-timeline"), canvas=target?.closest(".v-viewport");
    const args=timeline && position ? this.timeline.targetAt(position.x,position.y):canvas && position
      ? {at:this.playhead(),...this.world(position.x,position.y)}:{};
    this.stop(); await this.update("video.import",{paths,insert:!!(timeline||canvas),...args},!!(timeline||canvas));
    if (timeline||canvas) await this.fitTimeline();
  }

  // 선택 원본을 지정 시간과 행에 추가합니다.
  private async insert(assetId: string, target: Partial<TimelineTarget & Point>): Promise<void> {
    this.stop(); await this.update("video.insert",{assetId,...target},true); await this.fitTimeline();
  }

  // 고른 영상을 편집본의 재생 위치에 넣고 여러 개면 새 줄에 목록 순서대로 이어 붙입니다.
  private async insertAssets(): Promise<void> {
    const state = this.state!, ids = state.assets.filter(asset => asset.available && this.selectedAssets.has(asset.id)).map(asset => asset.id);
    if (!ids.length && state.sourceAsset) ids.push(state.sourceAsset);
    const at = this.playhead();
    if (ids.length === 1) await this.insert(ids[0]!, { at });
    else if (ids.length) {
      this.stop();
      await this.update("video.insert", { projectId: state.projectId, assetIds: ids, at, layerIndex: state.layerOrder.length }, true);
      await this.fitTimeline();
    }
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
        } catch (error) {
          if (item.generation!==this.generation || this.wanted) continue;
          // 처리 중인 편집이 이전 장면을 취소한 것이면 오류로 알리지 않고 편집이 끝난 뒤의 장면을 다시 받습니다.
          if (this.waiting) void this.queue.then(()=>{ if (!this.disposed && item.generation===this.generation) this.requestFrame(this.localTime,this.playing); });
          else this.status(String(error));
        }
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
    window.clearTimeout(this.seekTimer);
    if (this.playing) { this.halt(); this.controls(); }
    if (timeline && this.state.sourceMode) { void this.update("video.program").then(()=>this.seek(at,commit)); return; }
    this.localTime=Math.min(this.state.displayDuration,Math.max(0,at));
    this.seekTicket++;
    if (!this.state.sourceMode) this.timeline.setPosition(this.localTime);
    this.showTime(); this.requestFrame(this.localTime);
    if (commit) this.flushSeek();
  }

  // 마지막으로 보인 재생 위치를 한 번만 저장하고 이미 보낸 위치는 다시 보내지 않습니다.
  private flushSeek(): void {
    window.clearTimeout(this.seekTimer);
    if (this.seekTicket === this.seekSent || this.disposed || !this.state) return;
    const seek = this.seekSent = this.seekTicket;
    void this.send("video.command", { operation: "seek", at: this.localTime }, true, seek);
  }

  // 키로 옮긴 위치는 화면에 바로 보이고 누르고 있는 동안에는 멈춘 뒤 한 번만 저장합니다.
  private moveTo(at: number, hold = false): void {
    this.seek(at, !hold);
    if (hold) this.seekTimer = window.setTimeout(() => this.flushSeek(), 120);
    if (!this.state?.sourceMode) this.timeline.reveal();
  }

  // 원본을 볼 때는 원본의, 편집할 때는 편집본의 초당 프레임 수를 씁니다.
  private frameRate(): number {
    const state = this.state!;
    const { frameRateNumerator, frameRateDenominator } = (state.sourceMode && state.assets.find(asset => asset.id === state.sourceAsset)) || state.settings;
    return frameRateNumerator / frameRateDenominator;
  }

  // 프레임 경계에 맞춰 옮겨 여러 번 눌러도 위치가 조금씩 어긋나지 않게 합니다.
  private step(count: number, hold = false): void {
    const rate = this.frameRate();
    this.moveTo((Math.round(this.localTime * rate) + count) / rate, hold);
  }

  // 편집 명령에 보낼 재생 위치입니다. 원본을 보는 동안에는 호스트가 기억한 편집본의 위치를 쓰게 비워 둡니다.
  private playhead(): number | undefined { return this.state?.sourceMode ? undefined : this.localTime; }

  // 1배속으로 앞으로 재생할 때만 오디오 시계를 쓰고 뒤로 가거나 빠르게 볼 때는 소리 없이 보여 줍니다.
  private async play(rate = 1): Promise<void> {
    const state=this.state;
    if (!state?.displayDuration) return;
    if (rate<0&&this.localTime<=0) { this.stop(); return; }
    this.halt(); this.flushSeek();
    if (rate>0&&this.localTime>=state.displayDuration) this.localTime=0;
    const id=++this.playbackId, from=this.localTime;
    this.playing=true; this.rate=rate; this.controls(); this.requestFrame(from);
    const hasAudio=rate===1&&(state.sourceMode ? state.assets.some(asset=>asset.id===state.sourceAsset&&asset.hasAudio) :
      state.clips.some(clip=>state.assets.some(asset=>asset.id===clip.assetId&&asset.hasAudio)&&!state.tracks.find(track=>track.id===clip.trackId)?.isMuted));
    try { if (hasAudio) await this.audio.play(from); } catch (error) { if (id===this.playbackId) this.status(String(error)); }
    if (!this.playing || id!==this.playbackId || this.disposed) return;
    const start=performance.now(), originalFps=this.frameRate();
    const previewFps=state.fps?Math.min(originalFps,state.fps):originalFps;
    let lastFrame=-1;
    // 오디오가 준비되면 오디오 출력 시계를 영상 위치와 공유합니다.
    const step=(now:number)=>{
      if (!this.playing || id!==this.playbackId) return;
      const at=(hasAudio ? this.audio.position():undefined)??from+(now-start)/1000*rate;
      this.localTime=Math.min(state.displayDuration,Math.max(0,at));
      if (!state.sourceMode) this.timeline.setPosition(this.localTime);
      this.showTime();
      const frame=Math.floor(this.localTime*previewFps);
      if (frame!==lastFrame) {lastFrame=frame;this.requestFrame(this.localTime,true);}
      if (rate>0 ? this.localTime<state.displayDuration : this.localTime>0) this.raf=requestAnimationFrame(step);
      else this.stop();
    };
    this.raf=requestAnimationFrame(step);
  }

  // 같은 방향으로 다시 누르면 2배와 4배로, 반대 방향이면 1배부터 시작합니다.
  private shuttle(direction: 1 | -1): void {
    const rate = this.playing && Math.sign(this.rate) === direction ? Math.min(4, Math.abs(this.rate) * 2) * direction : direction;
    if (this.playing && rate === this.rate) return;
    void this.play(rate);
    if (rate !== 1) this.hint("소리는 1배속으로 앞으로 재생할 때만 나옵니다. K를 누르면 멈춥니다.");
  }

  // 재생과 음원 예약만 중단합니다.
  private halt(): void {
    if (!this.playing) return;
    this.playing=false; this.playbackId++; cancelAnimationFrame(this.raf); this.audio.stop();
  }

  // 재생을 멈추고 멈춘 자리를 편집본의 재생 위치로 저장합니다.
  private stop(): void {
    if (!this.playing) return;
    this.halt();
    if (this.disposed) return;
    this.seekTicket++; this.flushSeek(); this.hint(); this.controls();
  }

  // 가렌더가 끝난 비율과 RAM 캐시 사용량을 타임라인 도구 줄에 표시합니다.
  private showCache(ranges: CachedRange[]): void {
    const label=this.find(".v-cache-status"), duration=this.state?.duration??0;
    label.hidden=!duration||!!this.state?.sourceMode;
    const done=ranges.reduce((sum,range)=>sum+Math.max(0,Math.min(duration,range.end)-Math.max(0,range.start)),0);
    const percent=duration?Math.min(100,Math.round(done/duration*100)):0;
    const size=(bytes:number)=>bytes>=2**30?`${(bytes/2**30).toFixed(1)}GB`:`${Math.round(bytes/2**20)}MB`;
    const [bytes,limit]=this.cacheMemory, memory=limit?`RAM ${size(bytes)} / ${size(limit)}`:"";
    label.querySelector<HTMLElement>("b")!.style.width=`${percent}%`;
    label.children[1]!.textContent=`가렌더 ${percent}%`;
    label.children[2]!.textContent=memory&&`· ${memory}`;
    label.title=`녹색: RAM에 미리 렌더되어 바로 재생되는 구간 · 회색: 아직 렌더되지 않은 구간${memory?` · ${memory}`:""}`;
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

  // 화면 모달의 긍정 입력에서만 실제 변경 명령을 보냅니다. 입력 칸의 Enter는 확인으로, 위험한 작업은 취소가 기본입니다.
  private dialog(title: string, content: (element: HTMLElement)=>void, action: string | null = "확인", danger = false): Promise<FormData|null> {
    const dialog=this.find<HTMLDialogElement>(".v-dialog");
    if (dialog.open) return Promise.resolve(null);
    const form=node("form"), main=node("div","v-dialog-content"), buttons=node("div","v-dialog-buttons");
    form.method="dialog"; content(main);
    const cancel=node("button","eu-button eu-filled",action===null?"닫기":"취소");
    cancel.type="button"; cancel.autofocus=danger||action===null;
    cancel.addEventListener("click",()=>dialog.close("cancel"));
    buttons.append(cancel);
    if (action!==null) {
      const accept=node("button",`eu-button ${danger?"eu-delete":"eu-primary"}`,action);
      accept.value="ok"; buttons.append(accept);
    }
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
  private async readText(text:string, rect?:Rect, size=32, font?:string): Promise<string|null> {
    if (rect&&this.stage) return this.readInline(text,rect,size,font);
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
    this.setTool(null);
    await this.command("select",{id,effect:true});
    const at=this.presented;
    const rect=at!==null&&!this.state?.sourceMode&&this.shown(effect,at)?effect:undefined;
    this.interact(true);
    try {
      const text=await this.readText(effect.style.text??"",rect,effect.style.fontSize??32,effect.style.fontFamily);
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
        const button=node("button","eu-button eu-filled",`${index+2}K`); button.type="button";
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
    const state=this.state;
    if (!state?.duration||this.exportTimer) return;
    this.stop();
    const value=savedVideoExport(state);
    if (!await this.dialog("영상 내보내기",panel=>videoExportForm(panel,state,value),"내보내기")) return;
    const proxy=value.format==="proxy", extension=value.format==="gif"?"gif":"mp4";
    const path=await this.context.api.saveFile([{name:extension.toUpperCase(),extensions:[extension]}],dateFileName(extension),state.exportPreferences?.exportDirectory ?? undefined);
    if (!path) return;
    await this.update("video.preferences",videoExportPreferences(value,path));
    const progress=this.find<HTMLProgressElement>(".v-progress"), cancel=this.find("[data-act=cancelExport]");
    progress.value=0; progress.hidden=cancel.hidden=false;
    this.exportTimer=window.setInterval(()=>{
      void this.context.api.call<{percent:number}>("video.exportStatus").then(status=>{progress.value=status.percent;}).catch(()=>undefined);
    },200);
    this.controls(); this.status("영상 내보내는 중…");
    try {
      await this.context.api.call("video.export",{path,proxy,scale:proxy?1:value.scale,fps:proxy||!value.fps?undefined:value.fps,
        paletteSize:value.colors,bitrate:Math.round(value.mbps*1_000_000)});
      this.status(`내보내기 완료 · ${path}`);
    } catch (error) { this.status(String(error)); }
    finally {
      clearInterval(this.exportTimer); this.exportTimer=0; progress.hidden=cancel.hidden=true;
      if (!this.disposed) this.controls();
    }
  }

  // 새 편집을 시작하며 보관된 이전 편집본을 장면과 시각으로 골라 다시 엽니다.
  private async openProject(): Promise<void> {
    const { projects }=await this.context.api.call<{projects:VideoProject[]}>("video.projects");
    let chosen=():string|undefined=>undefined;
    const result=await this.dialog("이전 편집본 열기",panel=>{
      chosen=videoProjectList(panel,projects,this.thumbs,()=>this.find<HTMLDialogElement>(".v-dialog").close("ok"));
    },projects.length?"열기":null);
    const id=chosen();
    if (!result||!id) return;
    this.stop(); this.selectedAssets.clear();
    await this.update("video.openProject",{id},true); await this.fitTimeline();
  }

  // 캡처 원본 삭제는 취소가 기본인 확인창을 거칩니다.
  private async deleteAssets(): Promise<void> {
    const selected=this.state?.assets.filter(asset=>this.selectedAssets.has(asset.id))??[];
    if (!selected.length) return;
    const managed=selected.filter(asset=>asset.managed);
    if (managed.length&&!await this.dialog("캡처 원본 삭제",panel=>{
      panel.append(node("p","",`캡처 영상 ${managed.length}개의 원본과 연결 오디오를 영구 삭제합니다. 타임라인·보관 프로젝트와 실행 취소 기록의 연결 클립도 삭제됩니다. 이 삭제는 되돌릴 수 없습니다.`));
      for (const asset of managed.slice(0,6)) panel.append(node("p","v-hint",asset.name));
      if (managed.length>6) panel.append(node("p","v-hint",`외 ${managed.length-6}개`));
    },"원본과 연결 클립 삭제",true)) return;
    this.stop(); await this.update("video.deleteAssets",{ids:selected.map(asset=>asset.id),confirmed:managed.length>0},true);
  }

  // 프로젝트 길이가 시간자 너비 안에 들어가도록 한 번만 표시 폭을 정합니다.
  private fitTimeline(): Promise<void> { return this.command("timelineZoom",{pixelsPerSecond:this.timeline.fitScale()}); }

  // 막대의 왼쪽 끝은 전체 길이, 오른쪽 끝은 가장 크게 본 배율이며 그 사이는 같은 비율로 커집니다.
  private zoomScale(value: number): number {
    const fit=this.timeline.fitScale();
    return fit*(800/fit)**(value/100);
  }

  // 지금 배율을 막대의 위치로 바꿉니다.
  private zoomValue(scale: number): number {
    const fit=this.timeline.fitScale();
    return fit>=800?0:Math.min(100,Math.max(0,Math.log(scale/fit)/Math.log(800/fit)*100));
  }

  // 출력 해상도와 무관한 캔버스 확대 값을 저장합니다.
  private viewZoom(factor:number): Promise<void> {
    const view=this.state?.view;
    return view?this.command("view",{...view,zoom:Math.min(16,Math.max(.05,view.zoom*factor))}):Promise.resolve();
  }

  // 그리기·컷·선택 중 하나만 켜고 그릴 때는 그 모양의 속성과 안내를 함께 보입니다.
  private setTool(tool: DrawTool, razor = false): void {
    const state=this.state, cut=this.timeline.razor!==razor;
    if (!state) return;
    if (!tool) this.hint();
    this.tool=tool; this.crop=false; this.timeline.razor=razor;
    if (cut) this.timeline.render(state);
    if (tool) {
      this.toolKeys.use(tool); this.showTab("properties"); this.hint(drawHint);
      if (state.sourceMode) { this.stop(); void this.update("video.program",{},true); }
    }
    this.effectOptions(); this.controls();
  }

  // 메뉴는 열 때의 상태로 만들어 고른 값과 쓸 수 없는 항목을 바로 보입니다.
  private menuItems(name: string): MenuItem[] {
    const state=this.state;
    if (!state) return [];
    const run=(action: string)=>()=>this.run(action), key=(id: string)=>shortcutLabel("video",id);
    const picked=state.selection.clipIds.length+state.selection.effectIds.length>0, timed=state.duration>0;
    switch (name) {
      case "new": return [{label:"새 편집",run:run("new"),key:key("new")},{label:"이전 편집본 열기…",run:run("projects"),key:key("projects")}];
      case "settings": return [{label:"RAM 캐시…",run:run("ram")},{label:"자동 해상도·프레임률…",run:run("project")},
        {label:"영상 보관 위치·용량…",run:run("storage")},{label:"보관 폴더 열기",run:run("folder")},null,
        {label:"단축키 목록",run:run("help"),key:key("help")}];
      case "draw": return drawTools.map(tool=>({label:effectNames[tool],icon:effectIcons[tool],key:this.toolKeys.key(tool),checked:this.tool===tool,
        run:()=>this.setTool(this.tool===tool?null:tool as DrawTool)}));
      case "edit": return [{label:"복사",run:run("copy"),key:key("copy"),disabled:!picked},{label:"잘라내기",run:run("cut"),key:key("cut"),disabled:!picked},
        {label:"붙여넣기",run:run("paste"),key:key("paste")},null,
        {label:"재생 위치에서 나누기",run:run("split"),key:key("split"),disabled:!timed},{label:"모든 트랙 나누기",run:run("splitAll"),key:key("splitAll"),disabled:!timed},
        {label:"앞을 잘라 내고 당기기",run:run("trimStart"),key:key("trim.start"),disabled:!timed},{label:"뒤를 잘라 내고 당기기",run:run("trimEnd"),key:key("trim.end"),disabled:!timed},null,
        {label:"삭제",run:run("delete"),key:key("delete"),disabled:!picked},{label:"삭제하고 뒤를 당기기",run:run("rippleDelete"),key:key("rippleDelete"),disabled:!picked}];
      case "list": return [{label:"원본 보기",run:run("source"),disabled:!this.selectedAssets.size},
        {label:"고른 영상 삭제…",run:run("deleteAssets"),key:key("list.delete"),disabled:!this.selectedAssets.size,danger:true}];
      case "quality": {
        const rates=[24,30,48,60,120], shown=state.fps&&!rates.includes(state.fps)?[...rates,state.fps].sort((a,b)=>a-b):rates;
        return [...[1,2,4,8].map(divisor=>({label:divisor===1?"화질 1/1 (원본)":`화질 1/${divisor}`,checked:state.divisor===divisor,
          run:()=>{void this.update("video.preferences",{divisor},true);}})),null,
          ...[0,...shown].map(fps=>({label:fps?`${fps} FPS`:"원본 FPS",checked:(state.fps||0)===fps,run:()=>{void this.update("video.preferences",{fps},true);}})),
          {label:"FPS 직접 입력…",run:run("previewFps")}];
      }
      default: return [];
    }
  }

  // 단추·메뉴·키가 부르는 동작의 오류를 한 곳에서 상태 줄에 알립니다.
  private run(action: string): void { void this.action(action).catch(error=>this.status(String(error))); }

  // 메뉴, 도구, 원본 행의 클릭을 같은 편집 조작으로 연결합니다.
  private clicked=(event:MouseEvent):void=>{
    if (this.ignoreAssetClick || this.assetDrag?.moved) { event.preventDefault(); return; }
    if (!(event.target instanceof Element)) return;
    const row=event.target.closest<HTMLElement>(".v-assets .v-asset");
    const asset=this.state?.assets.find(item=>item.id===row?.dataset.assetId);
    if (asset) {this.chooseAsset(asset,event); return;}
    const button=event.target.closest<HTMLButtonElement>("button");
    if (!button||button.disabled||button.closest("dialog")) return;
    const { menu, tool, act }=button.dataset;
    if (menu) this.menu.toggle(button,this.menuItems(menu),menu==="draw"?"side":menu==="quality"||menu==="list"?"right":"left");
    else if (tool) this.setTool(this.tool===tool?null:tool as DrawTool);
    else if (act) this.run(act);
  };

  // 화면 명령을 기존 프로젝트·저장·재생 경계로 분기합니다.
  private async action(action:string):Promise<void> {
    if (action==="close") {this.stop();await this.context.api.closeEditor();return;}
    const state=this.state;
    if (!state) return;
    const at=this.playhead();
    switch (action) {
      case "new":
        this.stop(); this.selectedAssets.clear(); await this.update("video.new",{},true);
        if (state.duration>0) this.status(`새 편집을 시작했습니다. 이전 편집본은 ‘이전 편집본 열기’(${shortcutLabel("video","projects")})에서 다시 열 수 있습니다.`);
        break;
      case "projects": await this.openProject(); break;
      case "help": showShortcutList(this.root,"video"); break;
      case "drawer": this.drawer(!this.root.classList.contains("v-drawer")); break;
      case "drawer-close": this.drawer(false); break;
      case "program": if (state.sourceMode) {this.stop(); await this.update("video.program",{},true);} break;
      case "source": {
        const id=state.assets.find(asset=>this.selectedAssets.has(asset.id))?.id??state.sourceAsset;
        if (id&&!(state.sourceMode&&id===state.sourceAsset)) await this.openSource(id);
        break;
      }
      case "prev": this.step(-1); break;
      case "next": this.step(1); break;
      case "play": if (this.playing) this.stop(); else await this.play(); break;
      case "view-out": await this.viewZoom(.8); break;
      case "view-in": await this.viewZoom(1.25); break;
      case "view-fit": await this.command("view",{zoom:1,offsetX:0,offsetY:0}); break;
      case "time-fit": await this.fitTimeline(); break;
      case "crop": {
        const crop=!this.crop&&state.selection.clipIds.length>0;
        this.setTool(null);
        if (crop) { this.crop=true; this.effectOptions(); this.hint(cropHint); }
        break;
      }
      case "resolution": await this.resolution(); break;
      case "select": this.setTool(null); break;
      case "cut-tool": this.setTool(null,true); break;
      case "snap": this.timeline.snap=!this.timeline.snap; await this.update("video.preferences",{snap:this.timeline.snap}); break;
      case "undo":
      case "redo":
      case "copy":
      case "cut":
      case "delete":
      case "rippleDelete":
      case "resetPlacement": await this.command(action); break;
      case "paste":
      case "split":
      case "splitAll": await this.command(action,{at}); break;
      case "trimStart":
      case "trimEnd": await this.command("rippleTrim",{side:action==="trimStart"?"start":"end",at}); break;
      case "speed": this.focusSpeed(); break;
      case "insert": await this.insertAssets(); break;
      case "import": {
        const paths=await this.context.api.openFiles(videoFilter,true);
        if (paths.length) {this.stop();await this.update("video.import",{paths,showSource:true},true);}
        break;
      }
      case "deleteAssets": await this.deleteAssets(); break;
      case "export": await this.exportVideo(); break;
      case "cancelExport": await this.context.api.call("video.cancelExport"); break;
      case "previewFps": {
        const value=await this.dialog("미리보기 프레임률",panel=>panel.append(this.label("초당 프레임 수",this.numberInput("fps",state.fps||60,"1"))));
        if (value) await this.update("video.preferences",{fps:Number(value.get("fps"))},true);
        break;
      }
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

  // 배속 칸을 열어 바로 숫자를 적을 수 있게 하고 고른 클립이 없으면 먼저 고르게 안내합니다.
  private focusSpeed(): void {
    if (!this.state?.selection.clipIds.length||this.state.sourceMode) { this.status("배속을 바꿀 클립을 먼저 고르세요."); return; }
    this.setTool(null); this.showTab("properties"); this.drawer(true);
    const field=this.root.querySelector<HTMLInputElement>(".v-properties [data-act=speed]");
    if (!field) { this.status("배속을 바꿀 클립을 먼저 고르세요."); return; }
    field.focus(); field.select();
  }

  // 속성 탭의 숫자·글꼴·확인란은 값이 확정될 때 기존 편집 명령으로 보냅니다.
  private changed=(event:Event):void=>{
    const field=event.target;
    if (!(field instanceof HTMLInputElement||field instanceof HTMLSelectElement||field instanceof HTMLTextAreaElement)||field.closest("dialog")) return;
    if (field.dataset.style) {
      const value=this.fieldValue(field);
      const applied=value===undefined?Promise.resolve():this.restyle({[field.dataset.style]:value});
      this.endStyleDraft(applied);
      void applied.catch(error=>this.status(String(error))).finally(()=>{if (!this.disposed) this.effectOptions();});
    } else if (field instanceof HTMLInputElement&&field.dataset.act) {
      void this.clipValue(field,field.dataset.act).catch(error=>this.status(String(error))).finally(()=>{if (!this.disposed) this.effectOptions();});
    }
    if (this.pointed&&(field instanceof HTMLSelectElement||field.type==="checkbox")) this.refocus();
  };

  // 배속과 길이는 칸에 들어갈 때 고른 클립에만 적용하고 같은 값은 다시 보내지 않습니다.
  private async clipValue(field: HTMLInputElement, act: string): Promise<void> {
    if (act==="aspect") {
      await this.command("aspect",{value:field.checked});
      await this.update("video.preferences",{preserveAspect:field.checked});
      return;
    }
    if (act!=="speed"&&act!=="duration") return;
    const input=this.clipInputs.get(field), value=Number(field.value), ids=input?.ids??[...(this.state?.selection.clipIds??[])];
    if (!field.value.trim()||input?.value===field.value) return;
    if (!Number.isFinite(value)||value<=0) { this.status("0보다 큰 숫자를 입력하세요."); return; }
    if (input) input.value=field.value;
    await this.command(act,{value,ids});
  }

  // 숫자 칸의 Enter는 확정, Esc는 처음 값으로 되돌리기이며 둘 다 편집하던 곳으로 돌아갑니다.
  private numberKey(event: KeyboardEvent): boolean {
    const field=event.target;
    if (!(field instanceof HTMLInputElement)||field.type!=="number"||!field.closest(".v-properties")||event.key!=="Escape"&&event.key!=="Enter") return false;
    event.preventDefault();
    if (event.key==="Escape") {
      field.value=this.clipInputs.get(field)?.value??field.value;
      field.dispatchEvent(new Event("input",{bubbles:true}));
    } else if (field.dataset.act) field.dispatchEvent(new Event("change",{bubbles:true}));
    this.refocus();
    return true;
  }

  // 초점이 있는 곳에 맞춰 단축키 표의 동작 하나만 실행하고 끌거나 고르는 중에는 취소만 받습니다.
  private keys=(event:KeyboardEvent):void=>{
    const target=event.target instanceof Element?event.target:document.body;
    if (event.defaultPrevented||!this.state||target!==document.body&&!this.root.contains(target)) return;
    if (this.assetDrag?.moved) {
      event.preventDefault(); if (event.key==="Escape") this.cancelAssetDrag(); return;
    }
    if (this.numberKey(event)||this.root.querySelector("dialog[open]")) return;
    const escape=shortcutKey(event)==="Esc";
    if (this.picker) { event.preventDefault(); if (escape) this.finishPicker(null); return; }
    if (this.sketch||this.navigation||this.sizing) { event.preventDefault(); if (escape) this.canvasCancel(); return; }
    // 영상 위에서 누른 Alt가 창 메뉴로 초점을 옮기지 않게 합니다.
    if (event.key==="Alt"&&this.viewport.matches(":hover")) { event.preventDefault(); return; }
    const place:ShortcutPlace=target.closest(".v-assets")?"list":target.closest(".v-viewport")?"canvas":"window";
    runShortcut("video",event,place,item=>this.shortcut(item,event));
  };

  // 표에서 찾은 항목을 화면의 동작으로 옮기고 지금 할 수 없는 캔버스 이동만 시간 이동으로 넘깁니다.
  private shortcut(item: Shortcut, event: KeyboardEvent): boolean|void {
    const state=this.state!, repeat=event.repeat, far=item.id.endsWith(".far");
    // 처리하지 못한 반복 입력이 쌓여 키를 놓은 뒤에도 계속 움직이지 않게 합니다.
    if (repeat&&this.waiting>1&&/^(undo|redo|nudge|shift)/.test(item.id)) return;
    if (item.tools) { this.setTool(this.toolKeys.pick(item) as DrawTool); return; }
    switch (item.id) {
      case "nudge":
      case "nudge.far": return this.nudge(event,far?10:1);
      case "frame.prev":
      case "frame.prev.far": this.step(far?-5:-1,repeat); return;
      case "frame.next":
      case "frame.next.far": this.step(far?5:1,repeat); return;
      case "edit.prev":
      case "edit.next": {
        const direction=item.id==="edit.next"?1:-1;
        const at=state.sourceMode?direction>0?state.displayDuration:0:this.timeline.editPoint(direction);
        if (at!==undefined) this.moveTo(at,repeat);
        return;
      }
      case "start": this.moveTo(0); return;
      case "end": this.moveTo(state.displayDuration); return;
      case "play.back": this.shuttle(-1); return;
      case "play.stop": this.stop(); return;
      case "play.forward": this.shuttle(1); return;
      case "shift.prev":
      case "shift.prev.far":
      case "shift.next":
      case "shift.next.far":
        if (state.selection.clipIds.length+state.selection.effectIds.length) void this.command("shift",{frames:(far?5:1)*(item.id.startsWith("shift.next")?1:-1),repeat});
        return;
      case "time.in": this.timeline.zoomTo(this.timeline.scale*1.25); return;
      case "time.out": this.timeline.zoomTo(this.timeline.scale*.8); return;
      case "canvas.all": if (state.sourceMode) return false; void this.command("selectPlacements",{at:this.presented??this.localTime}); return;
      case "selectAll": void this.command("selectAll"); return;
      case "list.all":
        for (const asset of state.assets) this.selectedAssets.add(asset.id);
        this.renderAssets(); this.controls(); return;
      case "selectClip": void this.selectClip().catch(error=>this.status(String(error))); return;
      case "cancel": this.cancel(); return;
    }
    this.run(keyActions[item.id]??item.id);
  }

  // 화면에 보이는 선택 항목이 있을 때만 방향키로 위치를 옮기고 누르고 있는 동안은 한 번의 편집으로 묶습니다.
  private nudge(event: KeyboardEvent, distance: number): boolean {
    const state=this.state!, at=this.presented??this.localTime, key=shortcutKey(event);
    if (state.sourceMode) return false;
    const dx=key==="←"?-distance:key==="→"?distance:0, dy=key==="↑"?-distance:key==="↓"?distance:0, repeat=event.repeat;
    const effect=state.selection.primary?.isEffect||!state.selection.clipIds.length?this.shownEffect(at):undefined;
    if (effect) void this.command("effectPlace",{id:effect.id,dx,dy,repeat});
    else if (state.clips.some(clip=>state.selection.clipIds.includes(clip.id)&&this.shown(clip,at))) void this.command("place",{dx,dy,handle:-1,snap:false,repeat});
    else return false;
    return true;
  }

  // 재생 위치에서 가장 위에 보이는 클립을 고르고 모두 꺼져 있으면 꺼진 클립이라도 고릅니다.
  private async selectClip(): Promise<void> {
    if (this.state!.sourceMode) { this.stop(); await this.update("video.program",{},true); }
    const state=this.state!, at=this.localTime;
    const clips=[...state.layerOrder].reverse().flatMap(layer=>state.clips.filter(clip=>clip.trackId===layer&&clip.start<=at&&at<clip.end));
    const clip=clips.find(item=>this.shown(item,at))??clips[0];
    if (!clip) { this.status("재생 위치에 영상이 없습니다."); return; }
    this.showTab("properties");
    await this.command("select",{id:clip.id,effect:false});
  }

  // Esc는 도구와 자르기를 먼저 끄고 끌 것이 없을 때만 열린 서랍을 닫습니다.
  private cancel(): void {
    if (this.tool||this.crop||this.timeline.razor) { this.setTool(null); this.drawGuides(); }
    else this.drawer(false);
  }

  // 타임라인 높이를 미리보기와 재생 줄이 남는 범위로 제한하고 자리가 없는 낮은 창에서는 그대로 둡니다.
  private setTimelineHeight(height: number): void {
    const most=this.viewport.clientHeight+this.find(".v-timeline-panel").clientHeight-(this.low.matches?200:140);
    if (most<=168) return;
    this.height=Math.round(Math.min(most,Math.max(168,height)));
    this.root.style.setProperty("--video-timeline-height",`${this.height}px`);
  }

  // 구분선 드래그를 실제 보이는 높이에서 시작하고 마지막 값을 저장합니다.
  private divider=(event:PointerEvent):void=>{
    const target=event.currentTarget;
    if (!(target instanceof HTMLElement)||event.button!==0) return;
    const start=event.clientY, initial=this.find(".v-timeline-panel").clientHeight;
    target.setPointerCapture(event.pointerId);
    // 포인터 이동의 최신 높이를 현재 화면에서 표시합니다.
    const move=(value:PointerEvent)=>{ if (value.pointerId===event.pointerId) this.setTimelineHeight(initial+start-value.clientY); };
    // 확정과 취소 모두 브라우저에 연결한 임시 이벤트를 해제합니다.
    const end=(value:PointerEvent)=>{
      if (value.pointerId!==event.pointerId) return;
      target.removeEventListener("pointermove",move);target.removeEventListener("pointerup",end);target.removeEventListener("pointercancel",end);
      void this.update("video.preferences",{timelineHeight:this.height});
    };
    target.addEventListener("pointermove",move,{signal:this.events.signal});
    target.addEventListener("pointerup",end,{signal:this.events.signal});
    target.addEventListener("pointercancel",end,{signal:this.events.signal});
  };

  // 구분선에 초점이 있으면 위아래 키로 높이를 바꾸고 시간 이동 단축키로 넘기지 않습니다.
  private dividerKey=(event:KeyboardEvent):void=>{
    if (event.key!=="ArrowUp"&&event.key!=="ArrowDown"||event.ctrlKey||event.altKey) return;
    event.preventDefault();
    this.setTimelineHeight(this.find(".v-timeline-panel").clientHeight+(event.shiftKey?32:8)*(event.key==="ArrowUp"?1:-1));
  };

  // 진행과 오류를 하단 상태 위치에 보입니다.
  private status(message:string):void { if (!this.disposed) showStatus(this.find(".v-status"),message); }

  // 도구를 쓰는 동안의 안내는 끝날 때 지우되 그 사이에 나온 다른 알림은 남깁니다.
  private hint(message = ""):void {
    if (!message&&(!this.hinted||this.find(".v-status").textContent!==this.hinted)) return;
    this.hinted=message; this.status(message);
  }

  // 펼쳐 둔 긴 안내는 다음 입력에서 한 줄로 접습니다.
  private foldStatus():void { this.find(".v-status").classList.remove("eu-open"); }

  // 화면이 닫힐 때 프레임·오디오·썸네일·입력 수명을 반환합니다.
  dispose():void {
    if (this.disposed) return;
    this.cancelAssetDrag();
    this.disposed=true;this.generation++;this.stop();this.inline?.finish(null);this.finishPicker(null);this.events.abort();
    clearInterval(this.cacheTimer);clearInterval(this.exportTimer);clearTimeout(this.seekTimer);
    this.resize.disconnect();this.thumbObserver.disconnect();this.timeline.dispose();this.frames.dispose();this.surface.dispose();this.audio.dispose();this.trimSurface.dispose();this.tileSurface.clear();
    this.thumbs.dispose();
    for (const dispose of this.disposers) dispose();
    this.root.classList.remove("ez-video-editor","eu","v-drawer");this.root.replaceChildren();
  }
}
