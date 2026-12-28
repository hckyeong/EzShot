import "./image-editor.css";
import { dateFileName } from "./api";
import type { EditorContext, FileDrag } from "./api";
import { BrushPreview, dragSize, muteContextMenu } from "./brush-size";
import { icon } from "./editor-icons";
import { bindFocusRing, bindNumbers, bindTabs, EditorMenu, rovingFocus, showStatus, uiButton } from "./editor-ui";
import { imageEditorInput, imageTextKey } from "./image-editor-controls";
import type { ImageBox, ImageParameter, ImagePoint, ImageValue } from "./image-editor-controls";
import { ImageCanvasLayers, parseImageFrame } from "./image-editor-frame";
import type { FloatingImage } from "./image-editor-frame";
import { imageEditorView } from "./image-editor-view";
import { ImageEffects } from "./image-effects";
import type { ImageEffect } from "./image-effects";
import { cssColor, ImageField } from "./image-fields";
import type { ImageFieldActions } from "./image-fields";
import { imageToolLook, ImageToolbar } from "./image-tools";
import type { ImageTool } from "./image-tools";
import { showShortcutList } from "./shortcut-list";
import { runShortcut, shortcutInput, shortcutKey, shortcutLabel, shortcutTitle, ShortcutTools } from "./shortcuts";
import type { Shortcut } from "./shortcuts";
import { node, whenText } from "./video-types";

type Catalog = { tools: ImageTool[]; common: ImageParameter[]; parameters: Record<string, ImageParameter[]>; effects: ImageEffect[] };
type Size = { width: number; height: number };
type Inline = { version: number; tool: string; point: ImagePoint; content: string; family: string; fontSize: number; bold: boolean; size?: Size | null };
type Guide = { coordinate: number; start: number; end: number };
type State = Size & {
  generation: number; id?: string; toolId: string; propertyTool?: string;
  canUndo?: boolean; canRedo?: boolean; hasChanges?: boolean; isAwaitingFirstImage?: boolean; showOriginal?: boolean;
  selection?: boolean; options?: Record<string, ImageValue | null>; handles?: ImagePoint[]; pixelSelection?: ImagePoint[] | null;
  pixelTransform?: boolean; inline?: Inline | null; floating?: FloatingImage | null; region?: ImageBox | null;
  move?: { offset: ImagePoint; vertical?: Guide | null; horizontal?: Guide | null } | null;
  compositionBounds?: ImageBox | null;
  origin?: ImagePoint;
  originalSize?: Size;
};
type PointerSample = ImagePoint & { kind: "down" | "move" | "up" | "cancel" | "double"; shift: boolean; alt: boolean };
type Capture = { id: string; title: string; date: string; edited: boolean; originalIsEmptyCanvas: boolean };
type Margins = { left: number; top: number; right: number; bottom: number };
type CaptureSize = Size & { id: string };
type SizeDrag = { parameter: ImageParameter; at: ImagePoint; x: number; start: number; value: number; sent: number; begun: boolean; busy: boolean };
type DropPreview = { position: ImagePoint; positions?: ImagePoint[]; canvas?: ImageBox; vertical?: Guide | null; horizontal?: Guide | null };
type CapturePress = { id: string; point: ImagePoint; pointer: number; control: boolean; shift: boolean; dragging: boolean; hotSpot: ImagePoint;
  generation: number; latest: ImagePoint; released?: ImagePoint; ready?: boolean; native?: boolean };

const pictureFilters = [{ name: "이미지", extensions: ["png", "jpg", "jpeg", "bmp", "webp", "gif", "ico"] }];
const saveFilters = [{ name: "PNG 이미지", extensions: ["png"] }, { name: "JPEG 이미지", extensions: ["jpg", "jpeg"] }, { name: "WebP 이미지", extensions: ["webp"] }];
// [와 ] 키, Alt+우클릭 끌기가 바꾸는 속성입니다. 도구마다 하나만 가지고 있습니다.
const sizeKeys = ["thickness", "fontSize", "Eraser.size", "Emoji.size", "Cursor.size", "Pixelate.blockSize", "Blur.strength"];
const effectKeys: Readonly<Record<string, string>> = {
  "effect.levels": "levels", "effect.hue": "hue", "effect.balance": "color_balance", "effect.invert": "invert", "effect.grayscale": "grayscale"
};
// 이미지를 직접 누르거나 끌지 않는 도구입니다.
const stillTools = ["Select", "Rotate", "Flip", "Resize", "CanvasSize", "AutoCrop"];
const idleText = "캡처를 사진 위로 끌면 합성, 창 밖으로 끌면 파일로 저장합니다.";
const accent = "#59cfff";
const zoomMin = .05, zoomMax = 8, zoomStep = 1.12;
// 작업 영역 가장자리와 이미지 사이의 여백으로 .ie-scroll-content의 안쪽 여백과 같습니다.
const edge = 12;

// 실제 ShareX 카탈로그와 처음 선택한 입력을 로드한 뒤 창 수명 정리 함수를 돌려줍니다.
export async function mountImageEditor(root: HTMLElement, context: EditorContext): Promise<() => void> {
  const editor = new ImageEditor(root, context);
  try { await editor.mount(); }
  catch (error) { editor.dispose(); throw error; }
  return () => editor.dispose();
}

class ImageEditor {
  private readonly life = new AbortController();
  private readonly root: HTMLElement;
  private readonly work: HTMLElement;
  private readonly scroll: HTMLElement;
  private readonly surface: HTMLElement;
  private readonly overlay: HTMLCanvasElement;
  private readonly textarea: HTMLTextAreaElement;
  private readonly optionRow: HTMLElement;
  private readonly object: HTMLElement;
  private readonly history: HTMLElement;
  private readonly status: HTMLElement;
  private readonly frame: ImageCanvasLayers;
  private readonly menu: EditorMenu;
  private readonly tabs: (name: string) => void;
  private readonly narrow = window.matchMedia("(max-width: 899px)");
  private readonly toolKeys = new ShortcutTools("image");
  private readonly brush = new BrushPreview();
  private readonly unsubscribers: (() => void)[] = [];
  private catalog!: Catalog;
  private toolbar!: ImageToolbar;
  private effects!: ImageEffects;
  private fonts?: Promise<readonly string[]>;
  private readonly saved: Record<string, ImageValue> = {};
  private pendingPreferences: Record<string, ImageValue> = {};
  private preferencesTimer = 0;
  private state: State = { generation: 0, width: 0, height: 0, toolId: "Select" };
  private queue: Promise<void> = Promise.resolve();
  private waiting = 0;
  private samples: PointerSample[] = [];
  private scheduledSamples = 0;
  private submittingSamples = false;
  private scheduledFrame = 0;
  private dirtyFrame = true;
  private forceFrame = true;
  private painting = false;
  private effectVersion = 0;
  private effectShown?: boolean;
  private previewing = false;
  private previewSize?: Size;
  private applying = false;
  private fields: ImageField[] = [];
  private signature = "";
  private zoom = 1;
  private fitted = true;
  private observer: ResizeObserver | null = null;
  private resizeTimer = 0;
  private pointed = false;
  private pointer = -1;
  private lastPointer: ImagePoint | null = null;
  private hover: ImagePoint | null = null;
  private pan: { x: number; y: number; left: number; top: number } | null = null;
  private space = false;
  private sizing = false;
  private sizeDrag: SizeDrag | null = null;
  private expansion: { axis: string; point: ImagePoint; margins: Margins } | null = null;
  private inlineVersion = 0;
  private composing = false;
  private compositionEnding = false;
  private sampling: ((color: string) => void) | null = null;
  private hinted = "";
  private failed = "";
  private captures: Capture[] = [];
  private readonly captureRows = new Map<string, HTMLElement>();
  private readonly captureSizes = new Map<string, Size>();
  private readonly thumbnails = new Map<string, string>();
  private readonly opened = new Set<string>();
  private captureSelection = new Set<string>();
  private captureAnchor: string | null = null;
  private capturePress: CapturePress | null = null;
  private draggingHistory = false;
  private ownDrag: { items: CaptureSize[]; ids: string[]; paths: string[]; hotSpot: ImagePoint; width: number; height: number; source: string } | null = null;
  private dropGhost: HTMLImageElement | null = null;
  private dropGuides: DropPreview | null = null;
  private dropActive = false;
  private dropVersion = 0;
  private historyLoad = 0;

  // 고정된 틀을 한 번 만들고 그 뒤에는 상태에 따라 필요한 부분만 바꿉니다.
  constructor(private readonly host: HTMLElement, private readonly context: EditorContext) {
    host.innerHTML = imageEditorView();
    this.root = this.get(".ie-root");
    this.work = this.get(".ie-work");
    this.scroll = this.get(".ie-scroll");
    this.surface = this.get(".ie-surface");
    this.overlay = this.get(".ie-overlay");
    this.overlay.after(this.brush.element);
    this.textarea = this.get(".ie-inline");
    this.optionRow = this.get(".ie-options");
    this.object = this.get(".ie-object");
    this.history = this.get(".ie-history-list");
    this.status = this.get(".ie-status");
    this.frame = new ImageCanvasLayers(this.get(".ie-bitmap"));
    this.menu = new EditorMenu(this.root, this.life.signal);
    this.tabs = bindTabs(this.get(".eu-tabs"), name => this.showTab(name), this.life.signal);
  }

  // 창 루트 안에서 같은 이름의 화면 노드만 찾습니다.
  private get<T extends HTMLElement>(selector: string): T {
    const element = this.host.querySelector<T>(selector);
    if (!element) throw new Error("이미지 편집기 화면 요소가 없습니다.");
    return element;
  }

  // 알릴 것이 없을 때는 캡처를 끌어 쓰는 방법을 상태 줄에 남깁니다.
  private notify(text: unknown): void {
    if (this.life.signal.aborted) return;
    showStatus(this.status, (text instanceof Error ? text.message : String(text)) || idleText);
  }

  // 색 찍기나 글자 입력 중의 안내는 끝날 때 지우되 그 사이에 나온 다른 알림은 남깁니다.
  private hint(message = ""): void {
    if (!message && (!this.hinted || this.status.textContent !== this.hinted)) return;
    this.hinted = message; this.notify(message);
  }

  // 실패한 까닭은 다음 편집이 성공할 때까지 보입니다.
  private fail(error: unknown): void { this.notify(error); this.failed = this.status.textContent ?? ""; }

  // 도구 기본값과 즐겨찾기를 짧게 모아 사용자별 편집기 설정에 저장합니다.
  private remember(key: string, value: ImageValue): void {
    this.saved[key] = this.pendingPreferences[key] = value;
    window.clearTimeout(this.preferencesTimer);
    this.preferencesTimer = window.setTimeout(() => this.flushPreferences(), 160);
  }

  // 모아 둔 설정을 한 번에 보내고 창을 닫을 때도 남은 값을 잃지 않게 합니다.
  private flushPreferences(): void {
    window.clearTimeout(this.preferencesTimer);
    const values = this.pendingPreferences;
    if (!Object.keys(values).length) return;
    this.pendingPreferences = {};
    void this.enqueue(async () => { await this.context.api.call("image.preferences.save", { values }); });
  }

  // 모든 편집 입력을 순서대로 적용하고 실패해도 다음 입력을 계속 받습니다.
  private enqueue(action: () => Promise<void>): Promise<void> {
    this.waiting++;
    this.queue = this.queue.then(async () => {
      if (!this.life.signal.aborted) await action();
    }).catch(error => this.fail(error)).finally(() => { this.waiting--; });
    return this.queue;
  }

  // 현재 편집기 세대를 붙여 오래된 입력이 다시 열린 문서에 적용되지 않게 합니다.
  private args(data: Record<string, unknown> = {}): Record<string, unknown> {
    return { ...data, generation: this.state.generation };
  }

  // 남은 포인터 입력을 먼저 보낸 뒤 명령과 결과 표시를 같은 순서로 처리합니다. keep이면 크기가 바뀌어도 배율을 그대로 둡니다.
  private mutate(method: string, data: Record<string, unknown> = {}, keep = false): Promise<void> {
    this.flushPointer();
    return this.enqueue(async () => {
      const state = await this.context.api.call<State>(method, this.args(data));
      if (this.life.signal.aborted) return;
      this.receive(state, keep);
      this.requestFrame();
    });
  }

  // 새 상태를 보이고, 화면 맞춤 상태에서 크기가 달라졌으면 다시 맞춥니다. 그 밖에는 보고 있던 픽셀을 그 자리에 둡니다.
  private receive(state: State, keep = false): void {
    const before = this.state, size = this.shown(), view = this.surface.getBoundingClientRect();
    const shift = { x: (state.origin?.x ?? 0) - (before.origin?.x ?? 0), y: (state.origin?.y ?? 0) - (before.origin?.y ?? 0) };
    if (this.failed && this.status.textContent === this.failed) this.notify("");
    this.failed = "";
    this.frame.slide(shift);
    this.setState(state);
    const next = this.shown(), resized = size.width !== next.width || size.height !== next.height || !!shift.x || !!shift.y;
    const fresh = before.generation !== state.generation || before.isAwaitingFirstImage && !state.isAwaitingFirstImage;
    if (fresh || resized && this.fitted && !keep) this.fit();
    else if (resized) {
      if (keep) { this.fitted = false; this.showZoom(); }
      this.holdView(view.left - shift.x * this.zoom, view.top - shift.y * this.zoom, keep);
    }
  }

  // 도구 목록과 기억한 설정을 읽어 화면을 채운 뒤 바깥에서 오는 파일과 열기 요청을 받습니다.
  async mount(): Promise<void> {
    this.catalog = await this.context.api.call<Catalog>("image.catalog");
    Object.assign(this.saved, await this.context.api.call<Record<string, ImageValue>>("image.preferences.get"));
    this.toolbar = new ImageToolbar(this.get(".eu-tools"), this.catalog.tools, this.toolKeys, this.menu, id => { void this.selectTool(id); });
    this.effects = new ImageEffects(this.get(".ie-effects"), this.catalog.tools.filter(tool => this.effectTool(tool.id)), this.catalog.effects,
      String(this.saved.effectFavorites ?? ""), Object.assign(this.fieldActions(() => {}), {
        tool: (id: string) => { void this.selectTool(id); },
        preview: () => this.schedulePreview(),
        parameters: (tool: ImageTool) => this.toolParameters(tool),
        option: (parameter: ImageParameter) => this.optionValue(parameter),
        setOption: (key: string, value: ImageValue) => this.changeOption(key, value),
        setFavorites: (ids: string) => this.remember("effectFavorites", ids),
      }));
    this.wireEvents();
    this.unsubscribers.push(await this.context.onOpen(initial => this.open(initial, true)));
    this.unsubscribers.push(await this.context.api.onFileDrop((paths, position) => { void this.dropFiles(paths, position); }));
    this.unsubscribers.push(await this.context.api.onFileDrag(event => { void this.fileDrag(event); }));
    await this.open(this.context.initial, false);
    this.focus();
  }

  // 현재 편집을 보존한 채 사진을 열고 다른 사진으로 바뀐 때만 화면에 맞춥니다.
  private async open(initial: unknown, external: boolean): Promise<void> {
    const payload = initial && typeof initial === "object" ? initial as Record<string, unknown> : {};
    if (external && payload.path && this.state.id &&
        !await this.confirm("외부 이미지 열기", "현재 편집 상태를 기록에 저장하고 새 이미지를 열까요?", "열기")) return;
    this.closeSample();
    this.completeText();
    this.flushPointer();
    await this.enqueue(async () => {
      this.receive(await this.context.api.call<State>("image.open", payload));
      this.requestFrame(true);
      this.notify(typeof payload.captureNote === "string" ? payload.captureNote : "");
    });
    void this.refreshHistory();
  }

  // 창에서 만든 레이어와 구독을 모두 해제합니다.
  dispose(): void {
    this.cancelCaptureDrag();
    this.life.abort();
    this.observer?.disconnect();
    window.clearTimeout(this.resizeTimer);
    window.clearTimeout(this.preferencesTimer);
    if (this.scheduledSamples) cancelAnimationFrame(this.scheduledSamples);
    if (this.scheduledFrame) cancelAnimationFrame(this.scheduledFrame);
    for (const unsubscribe of this.unsubscribers.splice(0)) unsubscribe();
    for (const url of this.thumbnails.values()) URL.revokeObjectURL(url);
    this.thumbnails.clear();
    this.frame.clear();
  }

  // 카탈로그에서 도구를 찾습니다.
  private tool(id: string): ImageTool {
    const tool = this.catalog.tools.find(item => item.id === id);
    if (!tool) throw new Error(`이미지 도구 목록에 없는 도구입니다. ${id}`);
    return tool;
  }

  // 오른쪽 효과 탭을 쓰는 도구인지 알려 줍니다. 채우기는 이미지를 눌러 쓰므로 속성 줄을 씁니다.
  private effectTool(id = this.state.toolId): boolean { return id !== "BucketFill" && this.tool(id).groupId === "Effects"; }

  // 적던 글과 효과 미리보기를 정리한 뒤 도구를 바꿉니다.
  private async selectTool(id: string): Promise<void> {
    this.menu.close(); this.closeSample(); this.completeText();
    this.cancelPreview(); this.previewing = false; this.effects.reset();
    await this.mutate("image.tool", { tool: id });
    this.schedulePreview();
    this.settle();
  }

  // 효과 단축키는 바로 적용하지 않고 효과 탭에서 그 효과를 골라 둡니다.
  private async openEffect(id: string): Promise<void> {
    if (this.state.toolId !== "Effects") await this.selectTool("Effects");
    if (this.state.toolId === "Effects") this.effects.pick(id, true);
  }

  // 크기 도구를 열고 너비를 바로 적을 수 있게 합니다.
  private async openSize(id: string): Promise<void> {
    await this.selectTool(id);
    if (this.state.toolId !== id) return;
    const input = this.optionRow.querySelector<HTMLInputElement>(".eu-number input");
    input?.focus(); input?.select();
  }

  // 오른쪽 탭은 지금 도구를 따르므로 탭을 누르면 도구를 바꿉니다.
  private showTab(name: string): void {
    if ((name === "effects") !== this.effectTool()) void this.selectTool(name === "effects" ? "Effects" : "Select");
  }

  // 좁은 창에서만 오른쪽 패널을 서랍으로 여닫습니다.
  private drawer(open: boolean): void {
    const shown = open && this.narrow.matches;
    if (!shown && this.narrow.matches && this.get(".ie-side").contains(document.activeElement)) this.focus();
    this.root.classList.toggle("ie-drawer", shown);
    this.get('[data-action="drawer"]').setAttribute("aria-expanded", String(shown));
  }

  // 엔진이 돌려준 상태를 도구·단추·속성·이미지 위치에 반영합니다.
  private setState(state: State): void {
    const before = this.state, fresh = before.generation !== state.generation;
    this.state = state;
    if (fresh) {
      this.cancelCaptureDrag();
      this.forceFrame = true; this.signature = ""; this.frame.clear();
      this.previewing = false; this.previewSize = undefined;
      this.inlineVersion = 0; this.textarea.hidden = true;
      this.effects.reset();
    }
    if (state.id) this.opened.add(state.id);
    const busy = this.applying, original = !!state.showOriginal, blocked = !state.width || original || busy;
    // 지금 할 수 없는 단추만 끕니다.
    const off = (name: string, disabled: boolean): void => { this.get<HTMLButtonElement>(`[data-action="${name}"]`).disabled = disabled; };
    off("reset", blocked || !state.hasChanges);
    off("undo", blocked || !(state.canUndo || state.pixelTransform));
    off("redo", blocked || !state.canRedo || !!state.pixelTransform);
    for (const name of ["original", "copyAll", "save"]) off(name, !state.width || busy);
    this.get('[data-action="original"]').setAttribute("aria-pressed", String(original));
    this.get(".ie-placeholder").hidden = !!state.width && !state.isAwaitingFirstImage;
    this.toolKeys.use(state.toolId);
    this.toolbar.show(state.toolId, blocked);
    this.showPanel(blocked);
    this.properties(blocked);
    this.showCursor();
    this.presentInline();
    this.resizeSurface();
    if (fresh || before.hasChanges !== state.hasChanges || before.width !== state.width || before.height !== state.height) this.showCaptures();
  }

  // 효과 도구를 쓰는 동안에만 효과 탭을 보이고 좁은 창에서는 서랍도 함께 여닫습니다.
  private showPanel(blocked: boolean): void {
    const effect = this.effectTool();
    if (effect !== this.effectShown) {
      this.effectShown = effect;
      if (!effect) this.effects.reset();
      this.tabs(effect ? "effects" : "history");
      this.get('[data-action="captures"]').hidden = effect;
      this.drawer(effect);
    }
    if (effect) this.effects.update(this.tool(this.state.toolId), blocked);
    this.get<HTMLButtonElement>('[data-tab="effects"]').disabled = blocked && !effect;
  }

  // 고른 항목이나 도구의 속성을 한 줄로 만들고 값만 바뀐 때는 그 칸만 다시 채웁니다.
  private properties(blocked: boolean): void {
    const { state, optionRow: row } = this;
    const tool = this.tool(state.propertyTool ?? state.toolId), effect = this.effectTool();
    const picked = !!state.selection, area = (state.pixelSelection?.length ?? 0) >= 3;
    row.inert = blocked;
    const signature = [tool.id, state.toolId, picked, area, !!state.pixelTransform, !!state.region].join("|");
    if (signature === this.signature) {
      if (this.waiting <= 1) for (const field of this.fields) field.show(this.optionValue(field.parameter));
      return;
    }
    this.signature = signature;
    const held = row.contains(document.activeElement);
    const name = node("strong", "ie-name"), actions = node("span", "ie-actions"), hint = node("span", "ie-hint");
    const look = imageToolLook(tool);
    name.title = tool.title;
    name.append(icon(look.icon), node("span", "", tool.title));
    this.fields = effect ? [] : this.toolParameters(tool).map(parameter => new ImageField(parameter, this.optionValue(parameter),
      value => this.changeOption(parameter.key, value), this.fieldActions(begin => { void this.mutate("image.option.interaction", { begin }); }), 240));
    const size = this.sizeField();
    if (size) size.element.title = shortcutTitle("image", "size.drag");
    // 지금 도구로 바로 할 수 있는 일만 단추로 둡니다.
    const add = (label: string, css: string, run: () => void, title = ""): void => actions.append(uiButton({ label, css, run, title }));
    if (effect) add("효과 설정 열기", "eu-filled ie-narrow", () => this.drawer(true));
    if (state.toolId === "Image") add("이미지 파일 선택", "eu-filled", () => { void this.pickImage(); });
    if (state.toolId === tool.id && tool.groupId === "Transform" && (state.region || tool.id !== "Crop" && tool.id !== "CutOut")) {
      add("적용", "eu-primary", () => { void this.command(tool.id); }, state.region ? shortcutTitle("image", "apply", "적용") : "");
      if (state.region) add("취소", "eu-filled", () => { void this.command("cancel"); });
    }
    if (area && state.pixelTransform) add("변형 확정", "eu-primary", () => { void this.command("pixelApply"); }, shortcutTitle("image", "apply", "변형 확정"));
    else if (area) add("자유 변형", "eu-filled", () => this.run("transform"), shortcutTitle("image", "transform"));
    if (area) add(state.pixelTransform ? "변형 취소" : "선택 해제", "eu-filled", () => this.run("deselect"), shortcutTitle("image", "deselect", state.pixelTransform ? "변형 취소" : "선택 해제"));
    hint.append(node("span", "", effect ? "설정은 오른쪽 효과 탭에 있습니다." : !picked ? look.hint : this.fields.length ? "" : "끌어서 옮기고 손잡이로 크기를 바꿉니다."));
    hint.title = hint.textContent ?? "";
    row.replaceChildren(name, ...this.fields.map(field => field.element), ...(actions.childElementCount ? [actions] : []), hint);
    this.tighten();
    if (held) this.focus();
  }

  // 한 줄에 다 들어가지 않으면 모양만 보고도 알 수 있는 칸의 이름을 감추고, 그래도 모자라면 펼친 선택지를 접습니다.
  private tighten(): void {
    const { optionRow: row, fields } = this, over = (): boolean => row.scrollWidth > row.clientWidth;
    row.classList.remove("ie-tight");
    for (const field of fields) field.fold(false);
    if (over()) row.classList.add("ie-tight");
    if (over()) for (const field of fields) field.fold(true);
  }

  // 속성 줄과 효과 탭의 칸이 함께 쓰는 색 고르기·찍기와 파일·글꼴 찾기입니다.
  private fieldActions(interact: (begin: boolean) => void): ImageFieldActions {
    // 글꼴 목록은 글꼴 칸을 처음 보일 때 한 번만 읽습니다.
    const fonts = (): Promise<readonly string[]> => this.fonts ??= this.context.api.call<string[]>("image.fonts").catch(error => { this.fail(error); return []; });
    return {
      color: (value, change) => this.showColor(value, change),
      sample: change => this.beginSample(change),
      file: folder => (folder ? this.context.api.pickFolder() : this.context.api.openFiles(pictureFilters).then(paths => paths[0] ?? null))
        .catch(error => { this.fail(error); return null; }),
      get fonts() { return fonts(); },
      interact,
    };
  }

  // 공통 속성과 현재 도구 전용 속성을 원래 순서로 이어 붙입니다.
  private toolParameters(tool: ImageTool): ImageParameter[] {
    const common = this.catalog.common.filter(item => item.key === "color" ? tool.showColor : item.key === "thickness" ? tool.showThickness : tool.showFontSize);
    return [...common, ...(this.catalog.parameters[tool.id] ?? [])];
  }

  // 현재 치수를 기본값으로 쓰고 끌고 있는 값과 선택 객체의 실제 값을 설정 기억값보다 먼저 표시합니다.
  private optionValue(parameter: ImageParameter): ImageValue {
    if (this.sizeDrag?.parameter.key === parameter.key) return this.sizeDrag.value;
    const live = this.state.options?.[parameter.key];
    if (live != null) return live;
    if (parameter.key === "Resize.width" || parameter.key === "CanvasSize.width") return this.state.width || 1;
    if (parameter.key === "Resize.height" || parameter.key === "CanvasSize.height") return this.state.height || 1;
    return this.saved[parameter.key] ?? parameter.value;
  }

  // 고른 항목이 없을 때 바꾼 값만 다음에 쓸 도구 설정으로 기억합니다.
  private changeOption(key: string, value: ImageValue): void {
    if (!this.state.selection) this.remember(key, value);
    void this.mutate("image.option", { key, value }).then(() => { if (this.effectTool()) this.schedulePreview(); });
  }

  // 지금 도구나 고른 항목의 굵기·크기 칸을 찾습니다.
  private sizeField(): ImageField | undefined { return this.fields.find(field => sizeKeys.includes(field.parameter.key)); }

  // 굵기나 크기를 십분의 일쯤 바꾸고 키를 누르고 있는 동안은 편집 기록 하나로 묶습니다.
  private changeSize(direction: number): void {
    const parameter = this.sizeField()?.parameter;
    if (!parameter) return;
    const value = Number(this.optionValue(parameter)), step = Math.max(1, Math.round(value * .1));
    const next = Math.min(parameter.max ?? value, Math.max(parameter.min ?? value, value + direction * step));
    if (next === value) return;
    if (!this.sizing) { this.sizing = true; void this.mutate("image.option.interaction", { begin: true }); }
    this.changeOption(parameter.key, next);
  }

  // 누른 자리에 원과 값을 띄우고 끌어서 바꾸기 시작합니다. 굵기나 크기가 없는 도구에서는 시작하지 않습니다.
  private beginSize(at: ImagePoint, x: number): boolean {
    const parameter = this.sizeField()?.parameter;
    if (!parameter || this.state.showOriginal) return false;
    const start = Number(this.optionValue(parameter));
    muteContextMenu(this.life.signal);
    this.sizeDrag = { parameter, at, x, start, value: start, sent: start, begun: false, busy: false };
    this.showCursor();
    return true;
  }

  // 값은 바로 보이고 엔진에는 앞의 요청이 끝난 뒤 마지막 값만 보내 큰 이미지에서도 밀리지 않게 합니다.
  private async moveSize(x: number): Promise<void> {
    const drag = this.sizeDrag!, { key, min = 1, max = drag.start } = drag.parameter;
    drag.value = dragSize(drag.start, x - drag.x, min, max);
    this.sizeField()?.show(drag.value);
    this.showBrush();
    if (drag.busy) return;
    drag.busy = true;
    while (this.sizeDrag === drag && drag.sent !== drag.value) {
      if (!drag.begun) { drag.begun = true; void this.mutate("image.option.interaction", { begin: true }); }
      drag.sent = drag.value;
      await this.mutate("image.option", { key, value: drag.sent });
    }
    drag.busy = false;
  }

  // 놓으면 편집 기록 하나로 확정하고, 취소했거나 처음 값 그대로면 시작하기 전으로 되돌립니다.
  private endSize(apply: boolean): void {
    const { parameter: { key }, start, value, begun } = this.sizeDrag!, changed = apply && value !== start;
    this.sizeDrag = null;
    this.showCursor();
    if (!begun) return;
    if (changed) this.changeOption(key, value); else void this.mutate("image.option", { key, value: start });
    void this.mutate("image.option.interaction", { begin: false, cancel: !changed });
  }

  // 효과 계산 취소를 입력 큐 밖에서 전달해 오래 걸리는 미리보기를 중단합니다.
  private cancelPreview(): void {
    this.effectVersion++;
    if (this.previewing || this.applying) void this.context.api.call("image.effect.cancel").catch(() => {});
  }

  // 최신 효과 설정만 화면에 그리고 고른 효과가 없으면 편집본을 다시 보입니다. 저장된 픽셀은 바꾸지 않습니다.
  private schedulePreview(): void {
    if (this.applying) return;
    const ready = this.effectTool() && this.effects.ready;
    if (!ready && !this.previewing) return;
    this.cancelPreview();
    this.previewing = ready;
    this.requestFrame();
  }

  // 효과 결과를 이력 하나로 확정하고 취소하거나 실패하면 미리보기로 돌아갑니다.
  private async applyEffect(): Promise<void> {
    if (this.applying || !this.effectTool() || !this.effects.ready) return;
    const request = this.effects.request;
    this.cancelPreview(); this.previewing = false; this.applying = true;
    this.setState(this.state);
    this.hint(`효과를 적용하는 중입니다. ${shortcutLabel("image", "cancel")}로 취소합니다.`);
    await this.mutate("image.effect.apply", request);
    if (this.life.signal.aborted) return;
    this.applying = false;
    this.hint();
    this.setState(this.state);
    this.schedulePreview();
    this.focus();
  }

  // 이미지 좌표를 DOM 타일 표시와 일치시키는 포인터 정보를 만듭니다.
  private point(clientX: number, clientY: number): ImagePoint {
    const bounds = this.surface.getBoundingClientRect();
    return { x: (clientX - bounds.left) / this.zoom, y: (clientY - bounds.top) / this.zoom };
  }

  // 지금 보이는 그림의 크기입니다. 원본 보기와 효과 미리보기는 편집본과 크기가 다를 수 있습니다.
  private shown(): Size { return this.previewSize ?? this.state.originalSize ?? this.state; }

  // 직접 고른 배율로 바꾸고 포인터나 화면 가운데에 있던 픽셀을 그 자리에 둡니다.
  private setZoom(zoom: number, client?: ImagePoint): void {
    if (!this.state.width) return;
    const view = this.scroll.getBoundingClientRect();
    const at = client ?? { x: view.left + view.width / 2, y: view.top + view.height / 2 }, image = this.point(at.x, at.y);
    this.fitted = false;
    this.changeZoom(zoom);
    const surface = this.surface.getBoundingClientRect();
    this.scroll.scrollLeft += surface.left + image.x * this.zoom - at.x;
    this.scroll.scrollTop += surface.top + image.y * this.zoom - at.y;
  }

  // 캔버스의 왼쪽 위를 지정한 화면 위치에 둡니다. free이면 여백까지 써서 가운데에서 벗어난 자리도 지키고, 아니면 스크롤할 수 있는 만큼만 맞춥니다.
  private holdView(left: number, top: number, free: boolean): void {
    const { scroll, surface } = this;
    this.center();
    if (free) {
      const view = scroll.getBoundingClientRect(), size = surface.getBoundingClientRect();
      // 앞 여백은 화면 안에서 떨어진 거리이고, 뒤 여백은 화면 밖으로 나간 만큼 스크롤할 자리입니다.
      const space = (at: number, room: number): [number, number] => [Math.max(0, at), Math.max(0, Math.floor(room - at))];
      const [before, after] = space(left - view.left - edge, scroll.clientWidth - size.width - edge * 2);
      const [above, below] = space(top - view.top - edge, scroll.clientHeight - size.height - edge * 2);
      surface.style.margin = [above, after, below, before].map(value => value + "px").join(" ");
      surface.style.placeSelf = "start";
    }
    const after = surface.getBoundingClientRect();
    scroll.scrollLeft += after.left - left;
    scroll.scrollTop += after.top - top;
    this.drawOverlay();
  }

  // 화면보다 작은 캔버스를 다시 가운데에 둡니다.
  private center(): void { this.surface.style.placeSelf = this.surface.style.margin = ""; }

  // 이미지 전체가 보이는 배율로 맞추고 창이나 이미지의 크기가 바뀌면 다시 맞추게 합니다.
  private fit(): void {
    const size = this.shown();
    if (!size.width || !size.height) return;
    this.fitted = true;
    this.changeZoom(Math.min((this.scroll.offsetWidth - edge * 2) / size.width, (this.scroll.offsetHeight - edge * 2) / size.height));
    this.scroll.scrollLeft = this.scroll.scrollTop = 0;
  }

  // 배율을 범위 안에서 바꾸고 엔진에도 알려 손잡이를 잡는 거리가 화면과 맞게 합니다.
  private changeZoom(zoom: number): void {
    const next = Math.max(zoomMin, Math.min(zoomMax, zoom)), changed = Math.abs(next - this.zoom) > .00001;
    if (changed) this.zoom = next;
    this.center();
    this.resizeSurface();
    if (!changed) return;
    const { generation } = this.state;
    this.flushPointer();
    void this.enqueue(async () => {
      if (this.state.generation === generation) await this.context.api.call("image.zoom", { generation, zoom: next });
    });
  }

  // 배율 숫자와 지금 맞춘 방식을 표시합니다.
  private showZoom(): void {
    const empty = !this.state.width;
    this.get(".ie-zoom output").textContent = empty ? "—" : `${Math.round(this.zoom * 100)}%`;
    for (const [name, disabled, pressed] of [["zoomOut", this.zoom <= zoomMin], ["zoomIn", this.zoom >= zoomMax], ["fit", false, this.fitted], ["actual", false, Math.abs(this.zoom - 1) < .00001]] as const) {
      const button = this.get<HTMLButtonElement>(`[data-action="${name}"]`);
      button.disabled = empty || disabled;
      if (pressed !== undefined) button.setAttribute("aria-pressed", String(!empty && pressed));
    }
  }

  // 이미지와 전경 이미지, 입력 상자의 위치를 지금 크기와 배율에 맞춥니다.
  private resizeSurface(): void {
    const size = this.shown();
    this.surface.hidden = !size.width;
    this.surface.style.width = size.width * this.zoom + "px";
    this.surface.style.height = size.height * this.zoom + "px";
    this.get(".ie-info").textContent = size.width ? `${size.width} × ${size.height} px` : "선택된 이미지 없음";
    this.showZoom();
    this.frame.resize(this.zoom, this.state.floating, this.state.move?.offset);
    this.positionInline();
    this.expansionHandles();
    this.drawOverlay();
  }

  // 초기 프레임과 이후 변경을 병합해 동시에 한 개의 바이너리 응답만 받습니다.
  private requestFrame(force = false): void {
    this.forceFrame ||= force;
    this.dirtyFrame = true;
    if (this.scheduledFrame || this.painting || this.life.signal.aborted) return;
    this.scheduledFrame = requestAnimationFrame(() => { this.scheduledFrame = 0; void this.paint(); });
  }

  // 세대가 일치한 프레임만 적용하고 다음 요청은 지금 프레임이 끝난 뒤 예약합니다. 색을 찍는 동안에는 편집본을 보입니다.
  private async paint(): Promise<void> {
    this.painting = true;
    try {
      await this.queue;
      if (!this.dirtyFrame || this.life.signal.aborted) return;
      this.dirtyFrame = false;
      const { generation } = this.state, version = this.effectVersion, force = this.forceFrame;
      const preview = this.previewing && !this.state.showOriginal && !this.sampling;
      this.forceFrame = false;
      try {
        const bytes = await this.context.api.bytes(preview ? "image.effect.preview" : "image.frame", preview
          ? { generation, ...this.effects.request } : { generation, force });
        if (this.life.signal.aborted || generation !== this.state.generation || preview && version !== this.effectVersion) return;
        const frame = parseImageFrame(bytes);
        this.frame.apply(frame);
        this.showPreviewSize(preview ? { width: frame.width, height: frame.height } : undefined);
      } catch (error) {
        this.forceFrame = true;
        if (!preview || version === this.effectVersion) this.fail(error);
      }
    } finally {
      this.painting = false;
      if (this.dirtyFrame) this.requestFrame();
    }
  }

  // 여백처럼 크기를 바꾸는 효과는 미리보기 크기로 보이고 끝나면 편집본의 크기로 돌아갑니다.
  private showPreviewSize(size?: Size): void {
    const before = this.shown();
    this.previewSize = size;
    const after = this.shown();
    if (before.width === after.width && before.height === after.height) this.frame.resize(this.zoom, this.state.floating, this.state.move?.offset);
    else if (this.fitted) this.fit();
    else { this.center(); this.resizeSurface(); }
  }

  // 브라우저가 묶은 모든 포인터 샘플을 버리지 않고 원래 좌표 및 수정키 순서대로 큐에 넣습니다.
  private record(kind: PointerSample["kind"], event: PointerEvent | MouseEvent): void {
    this.lastPointer = this.point(event.clientX, event.clientY);
    const events = kind === "move" && event instanceof PointerEvent ? event.getCoalescedEvents?.() ?? [] : [];
    for (const sample of events.length ? events : [event])
      this.samples.push({ kind, ...this.point(sample.clientX, sample.clientY), shift: event.shiftKey, alt: event.altKey });
    if (kind !== "move") this.flushPointer();
    else if (!this.scheduledSamples && !this.submittingSamples)
      this.scheduledSamples = requestAnimationFrame(() => { this.scheduledSamples = 0; this.flushPointer(); });
  }

  // 프레임보다 입력이 느려지면 다음 표본을 하나의 요청으로 합치며 순서는 바꾸지 않습니다.
  private flushPointer(): void {
    if (!this.samples.length) return;
    const events = this.samples.splice(0);
    const generation = this.state.generation;
    this.submittingSamples = true;
    void this.enqueue(async () => {
      try {
        if (generation !== this.state.generation) return;
        for (let offset = 0; offset < events.length; offset += 4096) {
          const state = await this.context.api.call<State>("image.pointer", { generation, events: events.slice(offset, offset + 4096) });
          if (this.life.signal.aborted) return;
          this.receive(state, true);
        }
        this.requestFrame();
      } finally {
        this.submittingSamples = false;
        if (this.samples.length && !this.scheduledSamples)
          this.scheduledSamples = requestAnimationFrame(() => { this.scheduledSamples = 0; this.flushPointer(); });
      }
    });
  }

  // 선택 경계와 스냅을 표시 전용 캔버스에 그리고 굵기 원도 지금 배율에 맞춥니다.
  private drawOverlay(): void {
    const area = this.overlay.getBoundingClientRect();
    const dpr = devicePixelRatio || 1;
    const width = Math.round(area.width * dpr), height = Math.round(area.height * dpr);
    if (this.overlay.width !== width || this.overlay.height !== height) { this.overlay.width = width; this.overlay.height = height; }
    const ctx = this.overlay.getContext("2d");
    if (!ctx) return;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0); ctx.clearRect(0, 0, area.width, area.height);
    const { state } = this, rect = this.surface.getBoundingClientRect();
    const delta = { x: rect.left - area.left, y: rect.top - area.top };
    // 위치는 확대되지만 전달된 핸들과 점선의 화면 굵기는 그대로 유지합니다.
    const project = (p: ImagePoint): ImagePoint => ({ x: p.x * this.zoom + delta.x, y: p.y * this.zoom + delta.y });
    const handles = state.showOriginal || state.inline ? [] : (state.handles ?? []).map(project);
    this.placeObject(handles, area);
    this.showBrush();
    if (state.showOriginal) return;
    const stroke = (points: ImagePoint[], line: string, close: boolean, dashed = false): void => {
      if (!points.length) return;
      ctx.beginPath();
      ctx.moveTo(points[0]!.x, points[0]!.y);
      for (const point of points.slice(1)) ctx.lineTo(point.x, point.y);
      if (close) ctx.closePath();
      ctx.setLineDash(dashed ? [4, 4] : []); ctx.strokeStyle = line; ctx.lineWidth = 1.5; ctx.stroke();
    };
    const box = (r: ImageBox): ImagePoint[] => [r, { x: r.x + r.width, y: r.y }, { x: r.x + r.width, y: r.y + r.height }, { x: r.x, y: r.y + r.height }].map(project);
    // 영역은 점선으로, 고른 항목과 변형 중인 영역은 손잡이를 잇는 테두리로 구분합니다.
    const points = (state.pixelSelection ?? []).map(project);
    if (points.length && !state.pixelTransform) { stroke(points, "#fff", true); stroke(points, "#000", true, true); }
    else if (handles.length >= 9) {
      stroke([handles[0]!, handles[2]!, handles[4]!, handles[6]!], accent, true);
      stroke([handles[1]!, handles[8]!], accent, false);
    }
    if (state.region) stroke(box(state.region), accent, true);
    ctx.setLineDash([]);
    if (!points.length || state.pixelTransform) for (const { x, y } of handles) {
      ctx.fillStyle = "#fff"; ctx.strokeStyle = "#0284c7"; ctx.lineWidth = 1;
      ctx.fillRect(x - 5, y - 5, 10, 10);
      ctx.strokeRect(x - 5, y - 5, 10, 10);
    }
    const canvas = this.dropGuides?.canvas ?? state.compositionBounds;
    if (canvas && (canvas.x !== 0 || canvas.y !== 0 || canvas.width !== state.width || canvas.height !== state.height)) {
      stroke(box(canvas), accent, true, true);
      // 밝은 이미지 위에서도 읽히도록 크기 글자 뒤를 어둡게 칠합니다.
      const label = project(canvas), text = `${canvas.width} × ${canvas.height} px`, x = Math.max(4, label.x + 6), y = Math.max(4, label.y + 6);
      ctx.font = "12px sans-serif";
      ctx.fillStyle = "#202022e6"; ctx.fillRect(x, y, ctx.measureText(text).width + 12, 20);
      ctx.fillStyle = accent; ctx.fillText(text, x + 6, y + 14);
    }
    const move = this.dropGuides ?? state.move;
    if (move?.vertical) stroke([{ x: move.vertical.coordinate, y: move.vertical.start }, { x: move.vertical.coordinate, y: move.vertical.end }].map(project), accent, false);
    if (move?.horizontal) stroke([{ x: move.horizontal.start, y: move.horizontal.coordinate }, { x: move.horizontal.end, y: move.horizontal.coordinate }].map(project), accent, false);
  }

  // 선 굵기와 지우개 크기를 포인터 자리에 원으로 보이고, 끌어서 바꾸는 동안에는 누른 자리에 색과 값까지 보입니다.
  private showBrush(): void {
    const { state, sizeDrag, zoom } = this, field = this.sizeField(), at = sizeDrag?.at ?? this.hover;
    const line = field?.parameter.key === "thickness", round = line || field?.parameter.key === "Eraser.size";
    // 그리는 중에는 선 자체가 굵기를 보여 주므로 지우개의 원만 남깁니다.
    const idle = !!state.width && state.toolId !== "Select" && !state.showOriginal && !this.sampling && !this.space && !this.pan && (this.pointer === -1 || !line);
    if (!field || !at || !sizeDrag && !(round && idle)) { this.brush.hide(); return; }
    const area = this.overlay.getBoundingClientRect(), rect = this.surface.getBoundingClientRect(), value = Number(this.optionValue(field.parameter));
    const color = line ? this.fields.find(item => item.parameter.key === "color")?.parameter : undefined;
    this.brush.show(at.x * zoom + rect.left - area.left, at.y * zoom + rect.top - area.top, round ? value * zoom : 0,
      ...(sizeDrag ? [field.describe(value), color && cssColor(String(this.optionValue(color)))] as const : []));
  }

  // 복제·삭제·순서 단추를 고른 항목의 위쪽에 두고 자리가 없으면 아래쪽이나 항목 안쪽으로 옮깁니다.
  private placeObject(handles: readonly ImagePoint[], area: DOMRect): void {
    const { state, object } = this;
    const ready = handles.length > 0 && state.toolId === "Select" && !!state.selection && !this.applying && this.pointer === -1 && !this.draggingHistory;
    const xs = handles.map(point => point.x), ys = handles.map(point => point.y);
    const left = Math.min(...xs), right = Math.max(...xs), top = Math.min(...ys), bottom = Math.max(...ys);
    const visible = ready && right > 0 && bottom > 0 && left < area.width && top < area.height;
    if (!visible && object.contains(document.activeElement)) this.focus();
    object.hidden = !visible;
    if (!visible) return;
    const width = object.offsetWidth, height = object.offsetHeight;
    const y = top - 10 - height >= 6 ? top - 10 - height : bottom + 12 + height <= area.height - 6 ? bottom + 12 : Math.min(bottom, area.height) - 14 - height;
    object.style.left = `${Math.max(6, Math.min((left + right - width) / 2, area.width - width - 6))}px`;
    object.style.top = `${Math.max(6, y)}px`;
  }

  // 새 글은 빈 상자로 시작하고 다시 고치는 글만 기존 내용을 모두 선택합니다.
  private presentInline(): void {
    const edit = this.state.inline, { style } = this.textarea;
    if (!edit) { this.textarea.hidden = true; return; }
    if (edit.version === this.inlineVersion) return;
    this.inlineVersion = edit.version;
    this.textarea.value = edit.content;
    style.width = style.height = "";
    style.fontFamily = '"' + edit.family.replaceAll('"', "") + '", "Noto Sans KR", sans-serif';
    style.fontWeight = edit.bold ? "700" : "400";
    this.textarea.classList.toggle("ie-balloon", edit.tool === "SpeechBalloon");
    this.textarea.hidden = false;
    this.positionInline();
    this.textarea.focus(); this.textarea.select();
    this.hint("텍스트 입력 · Enter: 확정 · Shift+Enter: 줄바꿈 · Esc: 취소");
  }

  // 글자가 확정된 뒤의 자리와 크기로 보이게 하고, 상자는 글에 맞춰 커지되 다시 고칠 때는 원래 글을 모두 덮습니다.
  private positionInline(): void {
    const { inline } = this.state, { zoom, textarea: { style } } = this;
    if (!inline || this.textarea.hidden) return;
    // 말풍선은 상자가 곧 말풍선이고, 텍스트는 상자의 안쪽 여백과 테두리만큼 바깥으로 넓힙니다.
    const balloon = inline.tool === "SpeechBalloon", x = balloon ? 0 : 9, y = balloon ? 0 : 5, { size } = inline;
    style.left = Math.max(-x, inline.point.x * zoom - x) + "px";
    style.top = Math.max(-y, inline.point.y * zoom - y) + "px";
    style.padding = balloon ? `${5 * zoom}px ${8 * zoom}px` : "";
    style.fontSize = Math.max(12, Math.min(100, inline.fontSize * zoom)) + "px";
    style.minWidth = size ? size.width * zoom + x * 2 + "px" : "";
    style.minHeight = size ? size.height * zoom + y * 2 + "px" : "";
    style.maxWidth = balloon ? Math.max(180, size ? size.width * zoom : (this.state.width - inline.point.x) * zoom) + "px" : "";
  }

  // 조합 입력이 끝난 내용만 전송하고 숨긴 입력기에 대한 이전 이벤트는 무시합니다.
  private completeText(cancel = false): void {
    if (this.textarea.hidden || this.composing || this.compositionEnding) return;
    const text = this.textarea.value;
    const width = this.textarea.offsetWidth / this.zoom, height = this.textarea.offsetHeight / this.zoom;
    this.textarea.hidden = true;
    this.hint();
    if (cancel) void this.mutate("image.command", { action: "cancel" });
    else void this.mutate("image.text", { text, width, height, version: this.inlineVersion });
  }

  // 투명도가 들어간 색을 고르고 확인한 때만 바꿉니다. 이미지에서 찍기를 누르면 창을 닫고 색을 찍습니다.
  private showColor(value: string, change: (value: string) => void): void {
    const dialog = this.get<HTMLDialogElement>(".ie-color-dialog");
    const color = dialog.querySelector<HTMLInputElement>('input[type="color"]')!, opacity = dialog.querySelector<HTMLInputElement>('input[type="range"]')!;
    color.value = "#" + value.slice(-6);
    opacity.value = value.length === 9 ? String(Math.round(parseInt(value.slice(1, 3), 16) * 100 / 255)) : "100";
    this.showOpacity();
    dialog.returnValue = "cancel";
    dialog.addEventListener("close", () => {
      if (dialog.returnValue === "sample") this.beginSample(change);
      else if (dialog.returnValue === "confirm")
        change(("#" + Math.round(Number(opacity.value) * 255 / 100).toString(16).padStart(2, "0") + color.value.slice(1)).toUpperCase());
    }, { once: true });
    dialog.showModal();
  }

  // 불투명도 막대의 값을 숫자로 함께 보입니다.
  private showOpacity(): void {
    this.get(".ie-color-dialog output").textContent = this.get<HTMLInputElement>('.ie-color-dialog input[type="range"]').value + "%";
  }

  // 다음에 누른 이미지의 색을 요청한 칸에만 전달합니다.
  private beginSample(change: (color: string) => void): void {
    this.sampling = change;
    if (this.previewing) this.requestFrame();
    this.showCursor();
    this.focus();
    this.hint(`이미지에서 색을 누르세요. ${shortcutLabel("image", "cancel")}로 취소합니다.`);
  }

  // 색 찍기를 끝내고 안내와 커서, 효과 미리보기를 되돌립니다.
  private closeSample(): void {
    if (!this.sampling) return;
    this.sampling = null;
    if (this.previewing) this.requestFrame();
    this.showCursor();
    this.hint();
  }

  // 원본 좌표에 보이는 픽셀의 비선곱 알파와 색을 추출합니다.
  private sample(point: ImagePoint, change: (color: string) => void): void {
    this.closeSample();
    void this.enqueue(async () => {
      const color = await this.context.api.call<string>("image.sample", this.args(point));
      change(color);
      this.notify("색상 " + color);
    });
  }

  // 단축키로는 지금 보이는 첫 색 칸에 찍고, 색 칸이 없는 도구에서는 다음에 그릴 색에 찍습니다.
  private sampleKey(): void {
    const field = this.effectTool() ? this.effects.color : this.fields.find(item => item.parameter.kind === "color");
    if (field) field.sample();
    else if (this.state.selection || this.effectTool()) this.notify("지금은 바꿀 색이 없습니다.");
    else this.beginSample(color => this.changeOption("color", color));
  }

  // 지금 이미지를 눌러 할 수 있는 일을 커서와 굵기 원으로 알립니다.
  private showCursor(): void {
    const { state } = this, move = this.space || !!state.showOriginal;
    this.scroll.classList.toggle("ie-panning", !!this.pan);
    this.scroll.classList.toggle("ie-sizing", !!this.sizeDrag);
    this.scroll.classList.toggle("ie-grab", move);
    this.scroll.classList.toggle("ie-drawing", !move && !!state.width && (!!this.sampling || !stillTools.includes(state.toolId) && !this.effectTool()));
    this.showBrush();
  }

  // 확장 도구 밖에서는 손잡이를 숨기고 이미지 경계의 여덟 방향만 허용합니다.
  private expansionHandles(): void {
    const layer = this.get(".ie-expansion");
    const visible = this.state.toolId === "CanvasSize" && !!this.state.width && !this.state.showOriginal;
    layer.hidden = !visible && !this.expansion;
    if (layer.childElementCount || !visible) return;
    const outline = node("div", "ie-expansion-outline");
    outline.hidden = true; layer.append(outline);
    for (const [axis, name] of Object.entries({ left: "왼쪽", right: "오른쪽", top: "위쪽", bottom: "아래쪽",
      "top-left": "왼쪽 위", "top-right": "오른쪽 위", "bottom-left": "왼쪽 아래", "bottom-right": "오른쪽 아래" })) {
      const handle = node("button");
      handle.type = "button"; handle.tabIndex = -1; handle.dataset.axis = axis;
      handle.setAttribute("aria-label", "캔버스 확장 " + name);
      layer.append(handle);
    }
  }

  // 실제 이미지 변경 없이 여백을 확장 경계와 치수로만 표시합니다.
  private resizeExpansion(point: ImagePoint): void {
    if (!this.expansion) return;
    const { axis, point: start } = this.expansion, { state } = this;
    const left = axis.includes("left") ? Math.max(0, Math.min(32768 - state.width, Math.round(start.x - point.x))) : 0;
    const right = axis.includes("right") ? Math.max(0, Math.min(32768 - state.width, Math.round(point.x - start.x))) : 0;
    const top = axis.includes("top") ? Math.max(0, Math.min(32768 - state.height, Math.round(start.y - point.y))) : 0;
    const bottom = axis.includes("bottom") ? Math.max(0, Math.min(32768 - state.height, Math.round(point.y - start.y))) : 0;
    this.expansion.margins = { left, right, top, bottom };
    const outline = this.get(".ie-expansion-outline");
    const width = state.width + left + right, height = state.height + top + bottom;
    outline.hidden = false;
    Object.assign(outline.style, { left: -left * this.zoom + "px", top: -top * this.zoom + "px", width: width * this.zoom + "px", height: height * this.zoom + "px" });
    this.hint(`캔버스 ${width} × ${height} px · 놓으면 확장, ${shortcutLabel("image", "cancel")}로 취소`);
  }

  // 마우스를 놓았을 때만 네 방향 여백을 한 번 적용합니다.
  private endExpansion(commit: boolean): void {
    const result = this.expansion?.margins;
    this.expansion = null;
    this.get(".ie-expansion-outline").hidden = true;
    this.hint();
    if (commit && result && Object.values(result).some(value => value !== 0)) void this.mutate("image.expand", result, true);
  }

  // 단추·포인터·키보드·창 크기 입력을 창의 수명에 맞춰 연결합니다.
  private wireEvents(): void {
    const { signal } = this.life, options = { signal }, early = { signal, capture: true };
    // 마우스로 고른 뒤에만 이미지로 초점을 돌리도록 마지막 입력 방식을 기억하고, 펼친 긴 안내는 다음 입력에서 접습니다.
    const touched = (pointed: boolean): void => { this.pointed = pointed; this.status.classList.remove("eu-open"); };
    this.root.addEventListener("pointerdown", () => touched(true), early);
    window.addEventListener("keydown", () => touched(false), early);
    window.addEventListener("keydown", event => this.keys(event), options);
    window.addEventListener("keyup", event => this.keyUp(event), options);
    window.addEventListener("blur", () => this.releaseKeys(), options);
    this.narrow.addEventListener("change", () => this.drawer(this.effectTool()), options);
    this.root.addEventListener("click", event => {
      const button = (event.target as Element).closest<HTMLElement>("[data-action]");
      if (button) this.run(button.dataset.action!, button);
    }, options);
    for (const panel of [this.optionRow, this.get(".ie-effect-properties")]) {
      panel.addEventListener("click", event => { if ((event.target as Element).closest("button")) this.settle(); }, options);
      panel.addEventListener("change", event => { if ((event.target as HTMLInputElement).type !== "text") this.settle(); }, options);
    }
    bindFocusRing(this.root, signal);
    bindNumbers(this.root, signal);
    this.get('.ie-color-dialog input[type="range"]').addEventListener("input", () => this.showOpacity(), options);
    this.scroll.addEventListener("scroll", () => this.drawOverlay(), options);
    this.scroll.addEventListener("pointerdown", event => this.pointerDown(event), options);
    this.scroll.addEventListener("pointermove", event => this.pointerMove(event), options);
    // 화면을 벗어나면 굵기 원을 지우고 편집 중 포인터 캡처는 유지합니다.
    this.scroll.addEventListener("pointerleave", () => { this.hover = null; this.showBrush(); }, options);
    this.scroll.addEventListener("pointerup", event => this.pointerEnd(event, true), options);
    this.scroll.addEventListener("pointercancel", event => this.pointerEnd(event, false), options);
    this.scroll.addEventListener("lostpointercapture", event => this.pointerEnd(event, false), options);
    this.scroll.addEventListener("dblclick", event => {
      if (!imageEditorInput(event.target) && this.state.width && !this.state.showOriginal && !this.space) this.record("double", event);
    }, options);
    this.work.addEventListener("wheel", event => {
      if (imageEditorInput(event.target)) return;
      event.preventDefault();
      this.setZoom(this.zoom * (event.deltaY < 0 ? zoomStep : 1 / zoomStep), { x: event.clientX, y: event.clientY });
    }, { signal, passive: false });
    this.work.addEventListener("contextmenu", event => { if (!imageEditorInput(event.target)) event.preventDefault(); }, options);
    this.textarea.addEventListener("compositionstart", () => { this.composing = true; }, options);
    this.textarea.addEventListener("compositionend", () => {
      this.composing = false; this.compositionEnding = true;
      requestAnimationFrame(() => { this.compositionEnding = false; });
    }, options);
    this.textarea.addEventListener("keydown", event => {
      event.stopPropagation();
      const action = imageTextKey(event.key, event.shiftKey, event.isComposing || this.composing || this.compositionEnding || event.keyCode === 229);
      if (action) { event.preventDefault(); this.completeText(action === "cancel"); this.focus(); }
    }, options);
    this.textarea.addEventListener("blur", () => this.completeText(), options);
    rovingFocus(this.history, ".ie-capture > button", item => item.scrollIntoView({ block: "nearest" }));
    this.history.addEventListener("click", event => {
      const target = event.target as Element, id = target.closest<HTMLElement>("[data-capture]")?.dataset.capture;
      if (!id) return;
      if (target instanceof HTMLInputElement) this.checkCapture(id, event.shiftKey);
      // 마우스 클릭은 놓을 때 이미 처리했으므로 화면 낭독기가 보낸 클릭만 받습니다.
      else if (event.detail === 0) this.selectCapture(id, event.ctrlKey, event.shiftKey, true);
    }, options);
    this.history.addEventListener("pointerdown", event => this.captureDown(event), options);
    window.addEventListener("pointermove", event => this.captureMove(event), options);
    window.addEventListener("pointerup", event => this.captureUp(event), options);
    window.addEventListener("pointercancel", () => { if (!this.capturePress?.native) this.cancelCaptureDrag(); }, options);
    this.history.addEventListener("lostpointercapture", () => {
      if (this.capturePress && !this.capturePress.native && !this.capturePress.released) this.cancelCaptureDrag();
    }, options);
    window.addEventListener("blur", () => { if (!this.capturePress?.native) this.cancelCaptureDrag(); }, options);
    this.observer = new ResizeObserver(() => {
      this.tighten();
      window.clearTimeout(this.resizeTimer);
      this.resizeTimer = window.setTimeout(() => {
        if (this.pointer !== -1 || this.draggingHistory) this.drawOverlay();
        else if (this.fitted) this.fit();
        else { this.center(); this.drawOverlay(); }
      }, 120);
    });
    this.observer.observe(this.work);
  }

  // 누른 곳에 초점을 먼저 옮겨 적던 값을 확정한 뒤 굵기 조절·확장·이동·색 찍기·편집 중 하나를 시작합니다.
  private pointerDown(event: PointerEvent): void {
    if (imageEditorInput(event.target) || this.draggingHistory || this.pointer >= 0 || !this.state.width || this.applying) return;
    const sizing = event.button === 2 && event.altKey;
    if (event.button !== 0 && event.button !== 1 && !sizing) return;
    const { state } = this, view = this.scroll.getBoundingClientRect();
    // 스크롤 막대를 누른 입력은 브라우저에 맡깁니다.
    if (event.clientX - view.left >= this.scroll.clientWidth || event.clientY - view.top >= this.scroll.clientHeight) return;
    this.focus();
    this.completeText();
    event.preventDefault();
    const point = this.point(event.clientX, event.clientY);
    const inside = point.x >= 0 && point.y >= 0 && point.x < state.width && point.y < state.height;
    const axis = (event.target as Element).closest<HTMLElement>("[data-axis]")?.dataset.axis;
    if (sizing) { if (!this.beginSize(point, event.clientX)) return; }
    else if (axis && event.button === 0) {
      this.expansion = { axis, point, margins: { left: 0, top: 0, right: 0, bottom: 0 } };
      this.resizeExpansion(point);
    } else if (event.button === 1 || state.showOriginal || this.space) {
      this.pan = { x: event.clientX, y: event.clientY, left: this.scroll.scrollLeft, top: this.scroll.scrollTop };
      this.showCursor();
    } else if (this.sampling || state.toolId === "BucketFill" && event.altKey) {
      if (inside) this.sample(point, this.sampling ?? (color => this.changeOption("BucketFill.color", color)));
      return;
    } else {
      // 이미지 밖에서는 고른 항목의 손잡이를 잡거나 선택을 푸는 일만 합니다.
      if (!inside && state.toolId !== "Select" && !state.pixelTransform) return;
      if (state.toolId === "Image") { void this.pickImage(); return; }
      this.record("down", event);
    }
    this.pointer = event.pointerId;
    this.scroll.setPointerCapture(event.pointerId);
    this.drawOverlay();
  }

  // 굵기 원은 누르지 않은 때에도 따라가고 실제 편집 표본은 눌린 포인터만 전달합니다.
  private pointerMove(event: PointerEvent): void {
    this.hover = this.point(event.clientX, event.clientY);
    this.showBrush();
    if (event.pointerId !== this.pointer) return;
    if (this.sizeDrag) void this.moveSize(event.clientX);
    else if (this.expansion) this.resizeExpansion(this.point(event.clientX, event.clientY));
    else if (this.pan) {
      this.scroll.scrollLeft = this.pan.left - event.clientX + this.pan.x;
      this.scroll.scrollTop = this.pan.top - event.clientY + this.pan.y;
    } else this.record("move", event);
  }

  // 놓기와 취소는 하나의 종료 샘플을 기록하고 브라우저 캡처를 반환합니다.
  private pointerEnd(event: PointerEvent, apply: boolean): void {
    if (event.pointerId !== this.pointer) return;
    this.pointer = -1;
    if (this.sizeDrag) this.endSize(apply);
    else if (this.expansion) this.endExpansion(apply);
    else if (this.pan) { this.pan = null; this.showCursor(); this.drawOverlay(); }
    else this.record(apply ? "up" : "cancel", event);
    if (this.scroll.hasPointerCapture(event.pointerId)) this.scroll.releasePointerCapture(event.pointerId);
  }

  // 누른 채 Esc를 누르면 그 조작만 되돌리고 도구는 그대로 둡니다.
  private cancelPointer(): void {
    const id = this.pointer, { state } = this, editing = !this.expansion && !this.pan && !this.sizeDrag;
    this.pointer = -1; this.pan = null; this.samples = [];
    if (this.expansion) this.endExpansion(false);
    if (this.sizeDrag) this.endSize(false);
    if (this.scroll.hasPointerCapture(id)) this.scroll.releasePointerCapture(id);
    this.showCursor();
    if (!editing) return;
    if (state.toolId === "BucketFill") void this.context.api.call("image.effect.cancel").catch(error => this.fail(error));
    else void this.command(state.pixelTransform || state.pixelSelection?.length ? "pixelCancel" : "cancel");
  }

  // 마우스가 멈춰 있어도 보조키 전환을 마지막 이미지 좌표에 적용합니다.
  private modifierChanged(event: KeyboardEvent): void {
    if (!["Shift", "Alt"].includes(event.key) || event.repeat || this.pointer === -1 || this.pan || this.expansion || this.sizeDrag || !this.lastPointer) return;
    this.samples.push({ kind: "move", ...this.lastPointer, shift: event.shiftKey, alt: event.altKey });
    this.flushPointer();
    event.preventDefault();
  }

  // 초점이 있는 곳에 맞춰 단축키 표의 동작 하나만 실행하고 끄는 중에는 취소와 보조키만 받습니다.
  private keys(event: KeyboardEvent): void {
    const target = event.target instanceof Element ? event.target : document.body;
    if (event.defaultPrevented || target !== document.body && !this.root.contains(target) || this.root.querySelector("dialog[open]")) return;
    const key = shortcutKey(event), escape = key === "Esc", typing = shortcutInput(target), over = this.work.matches(":hover");
    if (this.draggingHistory) {
      if (escape && !this.capturePress?.native) { event.preventDefault(); this.cancelCaptureDrag(); }
      return;
    }
    if (this.pointer !== -1) {
      this.modifierChanged(event);
      event.preventDefault();
      if (escape) this.cancelPointer();
      return;
    }
    // 이미지 위에서 누른 Alt가 창 메뉴로 초점을 옮기지 않게 합니다.
    if (event.key === "Alt" && over) { event.preventDefault(); return; }
    if (key === "Space" && over && !typing) {
      event.preventDefault();
      this.space = true; this.showCursor();
      return;
    }
    if (typing) { if (escape) { event.preventDefault(); this.focus(); } return; }
    runShortcut("image", event, target.closest("#ie-panel-history") ? "list" : "canvas", item => this.shortcut(item, event, target));
  }

  // 화면 이동과 크기 조절은 키를 누르고 있는 동안만 이어집니다.
  private keyUp(event: KeyboardEvent): void {
    if (event.key === " " && this.space) event.preventDefault();
    this.modifierChanged(event);
    if (event.key === " " || this.sizing) this.releaseKeys();
  }

  // 키를 떼거나 창을 벗어나면 누르고 있던 동작을 끝냅니다.
  private releaseKeys(): void {
    if (this.space) { this.space = false; this.showCursor(); }
    if (this.sizing) { this.sizing = false; void this.mutate("image.option.interaction", { begin: false }); }
  }

  // 표에서 찾은 항목을 화면의 동작으로 옮기고 지금 할 수 없는 항목은 다음 범위나 브라우저에 넘깁니다.
  private shortcut(item: Shortcut, event: KeyboardEvent, target: Element): boolean | void {
    const { state } = this, blocked = !state.width || !!state.showOriginal;
    // 처리하지 못한 반복 입력이 쌓여 키를 놓은 뒤에도 계속 바뀌지 않게 합니다.
    if (event.repeat && this.waiting > 1 || this.applying && !["cancel", "close", "help"].includes(item.id)) return;
    if (item.tools) { if (!blocked) void this.selectTool(this.toolKeys.pick(item)); return; }
    if (effectKeys[item.id]) { if (!blocked) void this.openEffect(effectKeys[item.id]!); return; }
    switch (item.id) {
      case "nudge":
      case "nudge.far": return this.nudge(shortcutKey(event), item.id === "nudge" ? 1 : 10, event.repeat);
      case "apply": return this.apply(target);
      case "cancel": this.cancel(target); return;
      case "sample": if (!blocked) this.sampleKey(); return;
      case "size.up":
      case "size.down": if (!blocked) this.changeSize(item.id === "size.up" ? 1 : -1); return;
      case "resize":
      case "canvasSize": if (!blocked) void this.openSize(item.id === "resize" ? "Resize" : "CanvasSize"); return;
      case "list.open": {
        const id = target.closest<HTMLElement>("[data-capture]")?.dataset.capture;
        if (!id) return false;
        this.selectCapture(id, false, false, true);
        return;
      }
    }
    this.run(item.id);
  }

  // 고른 항목이나 변형 중인 영역이 있을 때만 옮기고 누르고 있는 동안은 편집 기록 하나로 묶습니다.
  private nudge(key: string, distance: number, repeat: boolean): boolean {
    const { state } = this;
    if (state.showOriginal || !state.selection && !state.pixelTransform) return false;
    const x = key === "←" ? -distance : key === "→" ? distance : 0, y = key === "↑" ? -distance : key === "↓" ? distance : 0;
    void this.mutate("image.nudge", { x, y, repeat }, true);
    return true;
  }

  // 변형·자르기·효과를 확정합니다. 단추에 초점이 있으면 그 단추를 누르게 둡니다.
  private apply(target: Element): boolean {
    const { state } = this;
    if (target.closest("button")) return false;
    if (state.pixelTransform) void this.command("pixelApply");
    else if (state.region) void this.command(state.toolId);
    else if (this.effectTool() && this.effects.ready) void this.applyEffect();
    else return false;
    return true;
  }

  // Esc는 가장 나중에 시작한 일부터 하나씩 되돌리고 남은 일이 없을 때만 창을 닫습니다.
  private cancel(target: Element): void {
    const { state } = this, list = !!target.closest(".ie-side") && !this.effectTool();
    if (this.menu.close()) return;
    if (list && this.captureSelection.size) this.run("list.clear");
    else if (list && this.root.classList.contains("ie-drawer")) this.drawer(false);
    else if (this.sampling) this.closeSample();
    else if (this.applying) void this.context.api.call("image.effect.cancel").catch(error => this.fail(error));
    else if (state.showOriginal) this.run("original");
    else if (this.effectTool()) void this.selectTool("Select");
    else if (state.pixelTransform || state.pixelSelection?.length) void this.command("pixelCancel");
    else if (state.region) void this.command("cancel");
    else if (state.toolId !== "Select") void this.selectTool("Select");
    else if (state.selection) void this.command("deselect");
    else if (this.captureSelection.size) this.run("list.clear");
    else if (this.root.classList.contains("ie-drawer")) this.drawer(false);
    else void this.close();
  }

  // 단추와 메뉴, 단축키가 같은 이름의 동작 하나를 함께 씁니다.
  private run(id: string, button?: HTMLElement): void {
    const { state } = this;
    switch (id) {
      case "undo": void this.command(state.pixelTransform ? "pixelCancel" : "undo"); break;
      case "redo": if (!state.pixelTransform) void this.command("redo"); break;
      case "transform": void this.command("pixelTransform"); break;
      case "deselect": void this.command(state.pixelTransform || state.pixelSelection?.length ? "pixelCancel" : "deselect"); break;
      case "reset": case "delete": case "selectAll": void this.command(id); break;
      case "duplicate": case "forward": case "backward": case "front": case "back": if (state.selection) void this.command(id); break;
      case "order": this.menu.toggle(button!, [
        { label: "맨 앞으로", icon: "up", key: shortcutLabel("image", "front"), run: () => this.run("front") },
        { label: "맨 뒤로", icon: "down", key: shortcutLabel("image", "back"), run: () => this.run("back") },
      ], "right"); break;
      case "copy": case "copyAll": void this.copy(id === "copyAll"); break;
      case "paste": void this.mutate("image.paste").then(() => this.refreshHistory()); break;
      case "save": void this.save(); break;
      case "blank":
        void this.open({ blank: true }, false).then(() => this.notify("빈 캔버스 2000 × 1500 px · 편집 전 첫 붙여넣기는 이미지 크기에 맞춥니다."));
        break;
      case "original": this.completeText(); void this.mutate("image.original", { show: !state.showOriginal }); break;
      case "close": void this.close(); break;
      case "help": this.menu.close(); showShortcutList(this.root, "image"); break;
      case "fit": this.fit(); break;
      case "actual": this.setZoom(1); break;
      case "zoomIn": this.setZoom(this.zoom * zoomStep); break;
      case "zoomOut": this.setZoom(this.zoom / zoomStep); break;
      case "effect.list": this.effects.pick(null); break;
      case "effect.close": void this.selectTool("Select"); break;
      case "effect.apply": void this.applyEffect(); break;
      case "drawer": this.drawer(!this.root.classList.contains("ie-drawer")); break;
      case "drawer.close": this.drawer(false); break;
      case "captures": {
        const disabled = !this.captures.length;
        this.menu.toggle(button!, [
          { label: "모두 고르기", icon: "check", key: shortcutLabel("image", "list.all"), disabled, run: () => this.run("list.all") },
          { label: "모두 저장", icon: "save", disabled, run: () => { void this.saveHistory(true); } }, null,
          { label: "모두 삭제…", icon: "trash", danger: true, disabled, run: () => { void this.deleteHistory(true); } },
        ], "right");
        break;
      }
      case "list.all": this.captureSelection = new Set(this.captures.map(item => item.id)); this.showCaptures(); break;
      case "list.clear": this.captureSelection.clear(); this.showCaptures(); break;
      case "list.copy": void this.copyHistory(); break;
      case "list.save": void this.saveHistory(false); break;
      case "list.delete": void this.deleteHistory(false); break;
      case "dialog.close": button!.closest("dialog")!.close("cancel"); break;
      case "color.sample": button!.closest("dialog")!.close("sample"); break;
    }
  }

  // 적던 글을 먼저 정리한 뒤 엔진의 편집 명령을 실행합니다.
  private async command(action: string): Promise<void> {
    if (!this.state.width || this.state.showOriginal) return;
    this.completeText(action === "cancel");
    await this.mutate("image.command", { action });
    this.settle();
  }

  // 전체 또는 선택 픽셀 복사는 Windows 호스트의 표준 클립보드를 사용합니다.
  private async copy(all: boolean): Promise<void> {
    if (!this.state.width) return;
    this.completeText();
    await this.mutate("image.copy", { all });
    await this.refreshHistory();
  }

  // 사용자가 고른 형식과 경로로 현재 실제 원본 해상도의 그림을 저장합니다.
  private async save(): Promise<void> {
    if (!this.state.width) return;
    this.completeText();
    const path = await this.context.api.saveFile(saveFilters, dateFileName("png")).catch(error => { this.fail(error); return null; });
    if (!path) return;
    await this.mutate("image.save", { path, reveal: true });
    await this.refreshHistory();
  }

  // 이미지 파일 선택 결과만 호스트에서 열고 편집창으로 이진 픽셀을 돌려받습니다.
  private async pickImage(): Promise<void> {
    const paths = await this.context.api.openFiles(pictureFilters, true).catch(error => { this.fail(error); return []; });
    if (paths.length) await this.mutate("image.insert", { paths });
  }

  // 바깥에서 놓은 파일은 현재 캔버스에 배치하고 빈 편집기는 첫 파일을 원본으로 엽니다.
  private async dropFiles(paths: string[], position?: ImagePoint): Promise<void> {
    if (!paths.length || this.life.signal.aborted) return;
    if (!this.state.width) { await this.open({ path: paths[0] }, false); return; }
    const bounds = this.scroll.getBoundingClientRect();
    if (position && (position.x < bounds.left || position.x > bounds.right || position.y < bounds.top || position.y > bounds.bottom)) return;
    const own = this.matchOwnDrag(paths) ? this.ownDrag : null;
    const point = position ? this.point(position.x, position.y) : null;
    const at = point && own ? { x: Math.round(point.x - own.hotSpot.x), y: Math.round(point.y - own.hotSpot.y) } : point ?? {};
    this.clearDropPreview();
    await this.mutate("image.insert", { ...(own ? { ids: own.ids } : { paths }), ...at }, true);
    if (own) { URL.revokeObjectURL(own.source); this.ownDrag = null; }
  }

  // 창 닫기 전에 인라인 내용을 확정하고 다음 입력을 받지 않도록 수명 순서를 지킵니다.
  private async close(): Promise<void> {
    this.completeText(); this.flushPointer(); this.cancelPreview(); this.flushPreferences();
    await this.enqueue(async () => { await this.context.api.closeEditor(); });
  }

  // 단축키가 바로 듣도록 이미지에 초점을 두고 화면은 움직이지 않습니다.
  private focus(): void { this.scroll.focus({ preventScroll: true }); }

  // 마우스로 고른 뒤에는 이미지로 돌아가고 키보드로 옮겨 다니던 초점은 그대로 둡니다.
  private settle(): void { if (this.pointed && !this.root.querySelector("dialog[open]")) this.focus(); }

  // 되돌릴 수 없는 일은 취소가 기본이고 그 밖에는 Enter로 확인합니다.
  private confirm(title: string, message: string, accept: string, danger = false): Promise<boolean> {
    const dialog = this.get<HTMLDialogElement>(".ie-dialog");
    if (dialog.open) return Promise.resolve(false);
    const button = dialog.querySelector<HTMLButtonElement>("button[value=confirm]")!, other = dialog.querySelector<HTMLButtonElement>("button[type=button]")!;
    dialog.querySelector("h2")!.textContent = title;
    dialog.querySelector("p")!.textContent = message;
    button.textContent = accept;
    button.className = `eu-button ${danger ? "eu-delete" : "eu-primary"}`;
    button.autofocus = !danger; other.autofocus = danger;
    dialog.returnValue = "cancel";
    return new Promise(resolve => {
      dialog.addEventListener("close", () => resolve(dialog.returnValue === "confirm"), { once: true });
      dialog.showModal();
    });
  }

  // 목록에 새로 들어온 캡처와 이 창에서 연 캡처의 그림만 다시 읽고 지워진 캡처의 그림은 놓습니다.
  private async refreshHistory(): Promise<void> {
    const load = ++this.historyLoad;
    try {
      const list = await this.context.api.call<Capture[]>("image.history");
      if (load !== this.historyLoad || this.life.signal.aborted) return;
      this.captures = list;
      const current = new Set(list.map(item => item.id));
      this.captureSelection = new Set([...this.captureSelection].filter(id => current.has(id)));
      if (this.captureAnchor && !current.has(this.captureAnchor)) this.captureAnchor = null;
      let lost = false;
      for (const [id, row] of this.captureRows) {
        if (current.has(id)) continue;
        lost ||= row.contains(document.activeElement);
        row.remove();
        const url = this.thumbnails.get(id);
        if (url) URL.revokeObjectURL(url);
        this.captureRows.delete(id); this.captureSizes.delete(id); this.thumbnails.delete(id); this.opened.delete(id);
      }
      for (const [index, capture] of list.entries()) {
        const row = this.captureRows.get(capture.id) ?? this.captureRow(capture);
        this.captureRows.set(capture.id, row);
        const at = this.history.children.item(index);
        if (at !== row) this.history.insertBefore(row, at);
      }
      this.showCaptures();
      if (lost) (this.captureRows.get(this.state.id ?? "")?.querySelector<HTMLElement>("button") ?? this.history).focus({ preventScroll: true });
      for (const { id } of list) {
        if (this.thumbnails.has(id) && !this.opened.has(id)) continue;
        const [size, bytes] = await Promise.all([
          this.context.api.call<Size>("image.history.dimensions", { id }), this.context.api.bytes("image.history.thumbnail", { id })
        ]);
        if (load !== this.historyLoad || this.life.signal.aborted) return;
        const old = this.thumbnails.get(id), url = URL.createObjectURL(new Blob([bytes], { type: "image/png" }));
        this.captureRows.get(id)!.querySelector("img")!.src = url;
        this.thumbnails.set(id, url); this.captureSizes.set(id, size);
        if (id !== this.state.id) this.opened.delete(id);
        if (old) URL.revokeObjectURL(old);
        this.showCaptures();
      }
    } catch (error) { if (load === this.historyLoad) this.fail(error); }
  }

  // 누르면 여는 단추와 여러 장을 고르는 확인란을 한 행에 나란히 둡니다.
  private captureRow(capture: Capture): HTMLElement {
    const row = node("div", "ie-capture"), open = node("button"), picture = node("img"), text = node("span", "ie-capture-text"), check = node("input");
    row.role = "listitem"; row.dataset.capture = capture.id;
    open.type = "button"; picture.alt = ""; picture.draggable = false;
    text.append(node("strong", "", capture.title), node("span", "", whenText(capture.date)), node("span"));
    text.title = capture.title;
    open.append(picture, text);
    check.type = "checkbox"; check.title = "여러 장 고르기"; check.setAttribute("aria-label", `${capture.title} ${whenText(capture.date)} 고르기`);
    row.append(open, check);
    return row;
  }

  // 지금 연 캡처와 고른 캡처, 크기와 편집 여부를 목록에 표시합니다.
  private showCaptures(): void {
    const { state } = this, count = this.captureSelection.size;
    const held = this.history.contains(document.activeElement);
    for (const [index, { id, edited }] of this.captures.entries()) {
      const row = this.captureRows.get(id)!, [open, check] = row.children as unknown as [HTMLButtonElement, HTMLInputElement];
      const current = id === state.id, size = current ? state : this.captureSizes.get(id), detail = open.querySelector(".ie-capture-text")!.lastElementChild!;
      open.setAttribute("aria-current", String(current));
      check.checked = this.captureSelection.has(id);
      if (!held) open.tabIndex = check.tabIndex = (this.captureRows.has(state.id ?? "") ? current : !index) ? 0 : -1;
      detail.textContent = size ? `${size.width} × ${size.height}` : "";
      if (current ? state.hasChanges : edited) detail.append(size ? " · " : "", node("em", "", "편집함"));
    }
    for (const label of this.root.querySelectorAll("[data-role=count]")) label.textContent = String(this.captures.length);
    this.history.classList.toggle("ie-picking", !!count);
    this.get(".ie-picked").hidden = !count;
    this.get(".ie-picked-count").textContent = `${count}장 고름`;
  }

  // 그냥 누르면 열고, Ctrl은 한 장씩, Shift는 기준부터 이어서 고릅니다.
  private selectCapture(id: string, control: boolean, shift: boolean, open: boolean): void {
    const index = this.captures.findIndex(item => item.id === id);
    if (index < 0 || this.applying) return;
    if (!control && !shift) {
      this.captureSelection.clear(); this.captureAnchor = id;
      if (open) void this.open({ id }, false);
    } else if (shift) {
      const range = this.captureRange(index);
      this.captureSelection = new Set(control ? [...this.captureSelection, ...range] : range);
    } else {
      // 처음 고를 때는 지금 열어 둔 캡처도 함께 고르고, 그 뒤에는 누를 때마다 더하거나 뺍니다.
      const first = !this.captureSelection.size, { id: current } = this.state;
      if (first && current && this.captureRows.has(current)) this.captureSelection.add(current);
      if (first || !this.captureSelection.delete(id)) this.captureSelection.add(id);
      this.captureAnchor = id;
    }
    this.showCaptures();
  }

  // 확인란은 그 캡처만 고르거나 풀고 Shift를 누르면 기준부터 이어서 고릅니다.
  private checkCapture(id: string, shift: boolean): void {
    if (shift) for (const item of this.captureRange(this.captures.findIndex(capture => capture.id === id))) this.captureSelection.add(item);
    else if (!this.captureSelection.delete(id)) this.captureSelection.add(id);
    this.captureAnchor = id;
    this.showCaptures();
  }

  // 마지막으로 고르거나 연 캡처부터 누른 캡처까지의 목록을 구합니다.
  private captureRange(index: number): string[] {
    const start = this.captures.findIndex(item => item.id === (this.captureAnchor ?? this.state.id));
    return this.captures.slice(start < 0 ? index : Math.min(start, index), Math.max(start, index) + 1).map(item => item.id);
  }

  // 클릭 시점의 선택 조합키를 보관해 드래그 전에 떼어도 선택 범위를 유지합니다.
  private captureDown(event: PointerEvent): void {
    const target = event.target as Element, row = target.closest<HTMLElement>("[data-capture]");
    if (event.button !== 0 || this.draggingHistory || this.applying || !row || target instanceof HTMLInputElement) return;
    const thumbnail = row.querySelector("img")!, bounds = thumbnail.getBoundingClientRect();
    const scale = Math.min(bounds.width / thumbnail.naturalWidth, bounds.height / thumbnail.naturalHeight);
    const width = thumbnail.naturalWidth * scale, height = thumbnail.naturalHeight * scale;
    const hotSpot = width > 0 && height > 0 ? {
      x: Math.max(0, Math.min(1, (event.clientX - bounds.left - (bounds.width - width) / 2) / width)),
      y: Math.max(0, Math.min(1, (event.clientY - bounds.top - (bounds.height - height) / 2) / height))
    } : { x: .5, y: .5 };
    this.capturePress = { id: row.dataset.capture!, hotSpot, point: { x: event.clientX, y: event.clientY }, pointer: event.pointerId,
      control: event.ctrlKey, shift: event.shiftKey, dragging: false, generation: this.state.generation, latest: { x: event.clientX, y: event.clientY } };
    row.querySelector("button")!.focus({ preventScroll: true }); event.preventDefault();
  }

  // 창 안의 합성은 포인터와 메모리 캡처 ID로 처리하고 창 밖에서만 파일 드래그로 전환합니다. 고르지 않은 캡처를 끌면 그 한 장만 옮깁니다.
  private captureMove(event: PointerEvent): void {
    const press = this.capturePress;
    if (!press || press.pointer !== event.pointerId || press.released || press.native) return;
    press.latest = { x: event.clientX, y: event.clientY };
    if (press.dragging) { if (press.ready) this.updateCaptureDrag(press); return; }
    if (Math.abs(event.clientX - press.point.x) + Math.abs(event.clientY - press.point.y) < 6 || this.state.showOriginal || this.state.pixelTransform) return;
    press.dragging = true;
    const ids = this.captureSelection.has(press.id) ? this.captures.filter(item => this.captureSelection.has(item.id)).map(item => item.id) : [press.id];
    this.draggingHistory = true; this.completeText(); this.flushPointer();
    this.history.setPointerCapture(press.pointer);
    event.preventDefault();
    void this.enqueue(async () => {
      try {
        if (press !== this.capturePress || press.generation !== this.state.generation) return;
        const items = await this.context.api.call<CaptureSize[]>("image.history.prepareDrop", this.args({ ids }));
        if (press !== this.capturePress || press.generation !== this.state.generation || this.life.signal.aborted) return;
        const pressed = items.find(item => item.id === press.id), first = items[0];
        if (!pressed || !first) throw new Error("배치할 캡처 기록을 찾을 수 없습니다.");
        const thumbnail = await this.context.api.bytes("image.history.thumbnail", { id: first.id });
        if (press !== this.capturePress || press.generation !== this.state.generation || this.life.signal.aborted) return;
        if (this.ownDrag) URL.revokeObjectURL(this.ownDrag.source);
        this.ownDrag = { items, ids: items.map(item => item.id), paths: [], width: first.width, height: first.height,
          hotSpot: { x: press.hotSpot.x * pressed.width, y: press.hotSpot.y * pressed.height },
          source: URL.createObjectURL(new Blob([thumbnail], { type: "image/png" })) };
        press.ready = true;
        if (press.released) this.placeCaptureDrag(press);
        else this.updateCaptureDrag(press);
      } catch (error) { if (press === this.capturePress) { this.cancelCaptureDrag(); this.fail(error); } }
    });
  }

  // 준비가 늦어도 놓은 좌표를 보관해 빠른 드래그를 잃지 않습니다.
  private captureUp(event: PointerEvent): void {
    const press = this.capturePress;
    if (!press || press.pointer !== event.pointerId || press.native) return;
    if (!press.dragging) {
      this.capturePress = null;
      this.selectCapture(press.id, press.control, press.shift, true);
      return;
    }
    press.released = press.latest = { x: event.clientX, y: event.clientY };
    if (this.history.hasPointerCapture(press.pointer)) this.history.releasePointerCapture(press.pointer);
    if (press.ready) this.placeCaptureDrag(press);
  }

  // 포인터가 작업 영역 안에 있으면 배치 가이드를 표시하고 창 밖이면 외부 전송을 시작합니다.
  private updateCaptureDrag(press: CapturePress): void {
    if (press !== this.capturePress || press.native || !press.ready) return;
    const { x, y } = press.latest;
    if (x < 0 || y < 0 || x >= window.innerWidth || y >= window.innerHeight) {
      void this.exportCaptureDrag(press); return;
    }
    this.dropActive = true;
    void this.fileDrag({ type: "over", position: press.latest });
  }

  // 캡처 ID를 직접 삽입하고 캔버스가 넓어져도 배율과 보던 자리를 그대로 둡니다.
  private placeCaptureDrag(press: CapturePress): void {
    const own = this.ownDrag, client = press.released;
    if (press !== this.capturePress || !own || !client) return;
    const viewport = this.scroll.getBoundingClientRect();
    if (client.x < viewport.left || client.x > viewport.right || client.y < viewport.top || client.y > viewport.bottom) {
      this.cancelCaptureDrag(); return;
    }
    const point = this.point(client.x, client.y);
    const at = { x: Math.round(point.x - own.hotSpot.x), y: Math.round(point.y - own.hotSpot.y) };
    this.cancelCaptureDrag();
    void this.enqueue(async () => {
      if (this.life.signal.aborted || press.generation !== this.state.generation) return;
      const { generation } = press;
      const state = await this.context.api.call<State>("image.insert", { generation, ids: own.ids, ...at });
      if (this.life.signal.aborted || generation !== this.state.generation) return;
      this.receive(state, true);
      this.requestFrame();
    });
  }

  // 외부 프로그램으로 나갈 때만 실제 PNG 파일 묶음을 만들어 운영체제에 전달합니다.
  private async exportCaptureDrag(press: CapturePress): Promise<void> {
    const own = this.ownDrag;
    if (press !== this.capturePress || !own || press.native) return;
    press.native = true;
    if (this.history.hasPointerCapture(press.pointer)) this.history.releasePointerCapture(press.pointer);
    this.clearDropPreview();
    try {
      own.paths = await this.context.api.call<string[]>("image.history.transfer", { generation: press.generation, ids: own.ids });
      if (press !== this.capturePress || this.life.signal.aborted || press.generation !== this.state.generation) return;
      await this.context.api.call("image.history.drag", { generation: press.generation, ids: own.ids });
    } catch (error) { this.fail(error); }
    finally { if (press === this.capturePress) this.cancelCaptureDrag(); }
  }

  // 취소·교체·완료에서 포인터 캡처와 미확정 미리보기만 해제합니다.
  private cancelCaptureDrag(): void {
    const press = this.capturePress;
    this.capturePress = null; this.draggingHistory = false;
    if (press && this.history.hasPointerCapture(press.pointer)) this.history.releasePointerCapture(press.pointer);
    this.clearDropPreview();
    if (this.ownDrag) { URL.revokeObjectURL(this.ownDrag.source); this.ownDrag = null; }
  }

  // 현재 내부 전송의 파일 목록과 일치할 때만 썸네일 잡은 위치를 재사용합니다.
  private matchOwnDrag(paths: string[]): boolean {
    const own = this.ownDrag;
    return !!own && paths.length > 0 && paths.length === own.paths.length && paths.every((path, index) => path.toLowerCase() === own.paths[index]!.toLowerCase());
  }

  // 문서는 건드리지 않고 늦게 도착한 드래그 미리보기와 정렬 가이드를 폐기합니다.
  private clearDropPreview(): void {
    ++this.dropVersion; this.dropActive = false;
    this.root.classList.remove("ie-dropping");
    this.dropGhost?.remove(); this.dropGhost = null; this.dropGuides = null;
    this.drawOverlay();
  }

  // 운영체제 드래그 위치를 원본 좌표로 바꿔 같은 삽입 정렬의 반투명 미리보기를 표시합니다.
  private async fileDrag(event: FileDrag): Promise<void> {
    if (event.type === "leave" || event.type === "drop") { this.clearDropPreview(); return; }
    if (event.paths) this.dropActive = this.matchOwnDrag(event.paths);
    const own = this.ownDrag;
    if (!this.dropActive || !own || !event.position || this.state.showOriginal || this.state.pixelTransform || this.applying) return;
    this.root.classList.add("ie-dropping");
    const viewport = this.scroll.getBoundingClientRect();
    const client = event.position;
    if (client.x < viewport.left || client.x > viewport.right || client.y < viewport.top || client.y > viewport.bottom) {
      this.dropGhost?.remove(); this.dropGhost = null; this.dropGuides = null; ++this.dropVersion; this.drawOverlay(); return;
    }
    const point = this.point(client.x, client.y);
    const version = ++this.dropVersion;
    try {
      const preview = await this.context.api.call<DropPreview>("image.drop.preview",
        this.args({ x: Math.round(point.x - own.hotSpot.x), y: Math.round(point.y - own.hotSpot.y), items: own.items }));
      if (version !== this.dropVersion || this.life.signal.aborted) return;
      // 이미지 밖으로 나온 미리보기 때문에 스크롤 막대가 생겨 화면이 밀리지 않도록 이미지 위의 층에 둡니다.
      if (!this.dropGhost) {
        this.dropGhost = document.createElement("img"); this.dropGhost.className = "ie-drop-ghost"; this.dropGhost.alt = "";
        this.dropGhost.src = own.source; this.work.append(this.dropGhost);
      }
      const area = this.work.getBoundingClientRect(), surface = this.surface.getBoundingClientRect();
      Object.assign(this.dropGhost.style, { left: surface.left - area.left + preview.position.x * this.zoom + "px", top: surface.top - area.top + preview.position.y * this.zoom + "px",
        width: own.width * this.zoom + "px", height: own.height * this.zoom + "px" });
      this.dropGuides = preview; this.drawOverlay();
    } catch (error) { if (version === this.dropVersion) { this.clearDropPreview(); this.fail(error); } }
  }

  // 목록에서 하는 일의 대상은 고른 캡처이고, 고르지 않았으면 초점이 있는 캡처 한 장입니다.
  private targets(): string[] {
    if (this.captureSelection.size) return this.captures.filter(item => this.captureSelection.has(item.id)).map(item => item.id);
    const id = document.activeElement?.closest<HTMLElement>("[data-capture]")?.dataset.capture;
    return id ? [id] : [];
  }

  // 현재 합성 결과를 확정한 뒤 캡처를 파일 묶음으로 복사합니다.
  private async copyHistory(): Promise<void> {
    const ids = this.targets();
    if (!ids.length) return;
    this.completeText(); this.flushPointer();
    await this.enqueue(async () => {
      await this.context.api.call("image.history.copy", this.args({ ids }));
      this.notify(ids.length + "개 캡처를 복사했습니다.");
    });
  }

  // 확인창을 연 시점의 대상을 삭제하고 성공한 뒤에만 편집 문서와 목록을 갱신합니다.
  private async deleteHistory(all: boolean): Promise<void> {
    const ids = all ? [] : this.targets(), count = all ? this.captures.length : ids.length;
    if (!count || !await this.confirm(all ? "캡처 기록 모두 삭제" : "캡처 삭제", `${count}개 캡처 기록을 삭제할까요? 되돌릴 수 없습니다.`, "삭제", true)) return;
    this.completeText(); this.flushPointer();
    await this.enqueue(async () => {
      const state = await this.context.api.call<State>("image.history.delete", this.args({ all, ids }));
      if (this.life.signal.aborted) return;
      this.receive(state);
      this.requestFrame();
      void this.refreshHistory();
    });
  }

  // 전체 또는 고른 캡처를 선택한 폴더에 원래 캡처 순서로 저장합니다.
  private async saveHistory(all: boolean): Promise<void> {
    const ids = all ? [] : this.targets();
    if (!(all ? this.captures.length : ids.length)) return;
    this.completeText(); this.flushPointer();
    const folder = await this.context.api.pickFolder().catch(error => { this.fail(error); return null; });
    if (!folder) return;
    await this.enqueue(async () => {
      const result = await this.context.api.call<{ count: number }>("image.history.save", this.args({ all, ids, folder }));
      this.notify(result.count + "개 캡처를 저장했습니다.");
    });
  }
}
