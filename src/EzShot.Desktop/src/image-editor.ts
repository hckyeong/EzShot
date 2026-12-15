import "./image-editor.css";
import { dateFileName } from "./api";
import type { EditorContext, FileDrag } from "./api";
import { imageEditorInput, imageNumber, imageTextKey, imageToolKey } from "./image-editor-controls";
import type { ImageBox, ImageParameter, ImagePoint, ImageValue } from "./image-editor-controls";
import { ImageCanvasLayers, parseImageFrame } from "./image-editor-frame";
import type { FloatingImage } from "./image-editor-frame";
import { imageEditorView } from "./image-editor-view";

type Tool = { id: string; title: string; groupId: string; description: string; showColor: boolean; showThickness: boolean; showFontSize: boolean };
type Effect = { id: string; name: string; category: string; parameters: ImageParameter[] };
type Catalog = { groups: { id: string; title: string }[]; tools: Tool[]; common: ImageParameter[]; parameters: Record<string, ImageParameter[]>; effects: Effect[] };
type Inline = { version: number; tool: string; point: ImagePoint; content: string; family: string; fontSize: number; bold: boolean };
type Guide = { coordinate: number; start: number; end: number };
type State = {
  generation: number; id?: string; width: number; height: number; toolId: string; propertyTool?: string;
  canUndo?: boolean; canRedo?: boolean; hasChanges?: boolean; isAwaitingFirstImage?: boolean; showOriginal?: boolean;
  selection?: boolean; options?: Record<string, ImageValue | null>; handles?: ImagePoint[]; pixelSelection?: ImagePoint[] | null;
  pixelTransform?: boolean; inline?: Inline | null; floating?: FloatingImage | null; region?: ImageBox | null;
  move?: { offset: ImagePoint; vertical?: Guide | null; horizontal?: Guide | null } | null;
  compositionBounds?: ImageBox | null;
  originalSize?: { width: number; height: number };
};
type PointerSample = ImagePoint & { kind: "down" | "move" | "up" | "cancel" | "double"; shift: boolean; alt: boolean };
type Capture = { id: string; title: string; date: string; edited: boolean; originalIsEmptyCanvas: boolean };
type Margins = { left: number; top: number; right: number; bottom: number };
type ColorTarget = { value: string; change: (color: string) => void };
type CaptureSize = { id: string; width: number; height: number };
type DropPreview = { position: ImagePoint; positions?: ImagePoint[]; canvas?: ImageBox; vertical?: Guide | null; horizontal?: Guide | null };
type CapturePress = { id: string; point: ImagePoint; pointer: number; control: boolean; shift: boolean; dragging: boolean; hotSpot: ImagePoint;
  generation: number; latest: ImagePoint; released?: ImagePoint; ready?: boolean; native?: boolean };

const pictureFilters = [{ name: "이미지", extensions: ["png", "jpg", "jpeg", "bmp", "webp", "gif", "ico"] }];
const saveFilters = [{ name: "PNG 이미지", extensions: ["png"] }, { name: "JPEG 이미지", extensions: ["jpg", "jpeg"] }, { name: "WebP 이미지", extensions: ["webp"] }];
const icon: Record<string, string> = {
  Select: "\uE8B0", Pen: "\uED63", Rectangle: "\uE739", Ellipse: "\uEA3A", Line: "\uE738", Arrow: "\uE72A",
  Text: "\uE8D2", SpeechBalloon: "\uE8F2", Step: "\uE8FD", Image: "\uE8B9", Emoji: "\uE899", Cursor: "\uE8B0",
  Highlight: "\uE7E6", Eraser: "\uE75C", SmartEraser: "\uE75C", Blur: "\uE790", Pixelate: "\uE80A", Magnify: "\uE71E", Spotlight: "\uE706",
  Crop: "\uE7A8", CutOut: "\uE8C6", Rotate: "\uE7AD", Flip: "\uE8AB", Resize: "\uE740", CanvasSize: "\uE8A9",
  AutoCrop: "\uE7A8", Background: "\uE91B", BucketFill: "\uE771", Padding: "\uE8A9", RoundedCorners: "\uE91B", Shadow: "\uE790", Effects: "\uE8FD"
};
const transforms: Record<string, string> = {
  Crop: "자르기 적용", CutOut: "구간 제거", Rotate: "회전 적용", Flip: "뒤집기 적용",
  Resize: "크기 적용", CanvasSize: "크기 적용", AutoCrop: "자동 자르기 적용"
};
const colorChoices: [string, string][] = [
  ["빨강", "#FFE5484D"], ["노랑", "#FFF5D90A"], ["초록", "#FF30A46C"], ["파랑", "#FF0090FF"], ["흰색", "#FFFFFFFF"], ["검정", "#FF000000"]
];
const zoomMin = .05, zoomMax = 8, zoomStep = 1.12;


// 실제 ShareX 카탈로그와 처음 선택한 입력을 로드한 뒤 창 수명 정리 함수를 돌려줍니다.
export async function mountImageEditor(root: HTMLElement, context: EditorContext): Promise<() => void> {
  const editor = new ImageEditor(root, context);
  try { await editor.mount(); }
  catch (error) { editor.dispose(); throw error; }
  return () => editor.dispose();
}

class ImageEditor {
  private readonly life = new AbortController();
  private readonly surface: HTMLElement;
  private readonly scroll: HTMLElement;
  private readonly frame: ImageCanvasLayers;
  private readonly overlay: HTMLCanvasElement;
  private readonly textarea: HTMLTextAreaElement;
  private readonly groupRow: HTMLElement;
  private readonly optionRow: HTMLElement;
  private readonly effects: HTMLElement;
  private readonly history: HTMLElement;
  private readonly status: HTMLElement;
  private readonly unsubscribers: (() => void)[] = [];
  private readonly thumbnails = new Map<string, { url: string; dirty: boolean }>();
  private readonly saved: Record<string, ImageValue> = {};
  private pendingPreferences: Record<string, ImageValue> = {};
  private preferencesTimer = 0;
  private catalog!: Catalog;
  private state: State = { generation: 0, width: 0, height: 0, toolId: "Select" };
  private queue: Promise<void> = Promise.resolve();
  private samples: PointerSample[] = [];
  private scheduledSamples = 0;
  private submittingSamples = false;
  private scheduledFrame = 0;
  private dirtyFrame = true;
  private forceFrame = true;
  private painting = false;
  private effectVersion = 0;
  private effect: Effect | null = null;
  private effectValues: Record<string, ImageValue> = {};
  private applyingEffect = false;
  private effectPreviewActive = false;
  private effectClosed = false;
  private resizeTimer = 0;
  private zoom = 1;
  private observer: ResizeObserver | null = null;
  private pointer = -1;
  private lastPointer: ImagePoint | null = null;
  private eraserPointer: ImagePoint | null = null;
  private pan: { x: number; y: number; left: number; top: number } | null = null;
  private expansion: { axis: string; point: ImagePoint; margins: Margins } | null = null;
  private groups: { id: string; button: HTMLButtonElement; list: HTMLElement }[] = [];
  private popup: HTMLElement | null = null;
  private propertySignature = "";
  private inlineVersion = 0;
  private composing = false;
  private compositionEnding = false;
  private sampling: ColorTarget | null = null;
  private colorTarget: ColorTarget | null = null;
  private captures: Capture[] = [];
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

  // 고정 문구와 기존 배치를 한 번 구성하고 상태에 따라 필요한 부분만 바꿉니다.
  constructor(private readonly host: HTMLElement, private readonly context: EditorContext) {
    host.innerHTML = imageEditorView;
    this.surface = this.get(".ie-surface");
    this.scroll = this.get(".ie-scroll");
    this.overlay = this.get(".ie-overlay");
    this.textarea = this.get(".ie-inline");
    this.groupRow = this.get(".ie-groups");
    this.optionRow = this.get(".ie-options");
    this.effects = this.get(".ie-effects");
    this.status = this.get(".ie-status");
    this.history = this.get(".ie-history-list");
    this.frame = new ImageCanvasLayers(this.get(".ie-bitmap"));
  }

  // 공용 사용자 설정의 원자 저장소에서 이미지 도구 기본값만 복원합니다.
  private async loadPreferences(): Promise<void> {
    Object.assign(this.saved, await this.context.api.call<Record<string, ImageValue>>("image.preferences.get"));
  }

  // 드래그 중 받은 설정을 짧게 합쳐 사용자별 편집기 설정으로 저장합니다.
  private flushPreferences(): void {
    if (this.preferencesTimer) window.clearTimeout(this.preferencesTimer);
    this.preferencesTimer = 0;
    const values = this.pendingPreferences;
    if (!Object.keys(values).length) return;
    this.pendingPreferences = {};
    void this.enqueue(async () => {
      await this.context.api.call("image.preferences.save", { values });
    });
  }

  // 창 루트 안에서 같은 이름의 화면 노드만 찾습니다.
  private get<T extends HTMLElement>(selector: string): T {
    const element = this.host.querySelector<T>(selector);
    if (!element) throw new Error("이미지 편집기 화면 요소가 없습니다.");
    return element;
  }

  // 실패한 명령을 상태 표시줄에 알려 편집 입력의 큐를 계속 사용합니다.
  private notify(text: unknown): void {
    if (!this.life.signal.aborted) this.status.textContent = text instanceof Error ? text.message : String(text);
  }

  // 전체 편집 입력을 순서대로 적용하고 독립 프레임 요청을 한 번만 예약합니다.
  private enqueue(action: () => Promise<void>): Promise<void> {
    this.queue = this.queue.then(async () => {
      if (!this.life.signal.aborted) await action();
    }).catch(error => this.notify(error));
    return this.queue;
  }

  // 현재 편집기 세대를 붙여 오래된 입력이 다시 열린 문서에 적용되지 않게 합니다.
  private args(data: Record<string, unknown> = {}): Record<string, unknown> {
    return { ...data, generation: this.state.generation };
  }

  // 포인터 조각들을 푼 뒤 정상 명령과 결과 표시를 같은 순서로 처리합니다.
  private mutate(method: string, data: Record<string, unknown> = {}, fit = false): Promise<void> {
    this.flushPointer();
    return this.enqueue(async () => {
      const before = this.state;
      const state = await this.context.api.call<State>(method, this.args(data));
      if (this.life.signal.aborted) return;
      this.setState(state);
      if (fit || before.isAwaitingFirstImage && !state.isAwaitingFirstImage || before.generation !== state.generation)
        this.fit();
      this.requestFrame();
    });
  }

  // 임시 창 핸들러와 고정 도구·최근 캡처 목록을 실제 호스트에 연결합니다.
  async mount(): Promise<void> {
    this.catalog = await this.context.api.call<Catalog>("image.catalog");
    await this.loadPreferences();
    this.makeGroups();
    this.wireEvents();
    const detachOpen = await this.context.onOpen(initial => this.open(initial, true));
    this.unsubscribers.push(detachOpen);
    const detachDrop = await this.context.api.onFileDrop((paths, position) => { void this.dropFiles(paths, position); });
    this.unsubscribers.push(detachDrop);
    this.unsubscribers.push(await this.context.api.onFileDrag(event => { void this.fileDrag(event); }));
    await this.open(this.context.initial, false);
  }

  // 현재 편집을 보존해 사진을 열고, 목록에서 이미 지정한 선택은 유지합니다.
  private async open(initial: unknown, external: boolean, fromList = false): Promise<void> {
    const payload = initial && typeof initial === "object" ? initial as Record<string, unknown> : {};
    if (external && payload.path && this.state.id &&
        !await this.confirm("외부 이미지 열기", "현재 편집 상태를 기록에 저장하고 새 이미지를 열까요?")) return;
    this.completeText();
    this.flushPointer();
    await this.enqueue(async () => {
      this.effectClosed = false;
      this.closeSample();
      this.setState(await this.context.api.call<State>("image.open", payload));
      if (!fromList) {
        this.captureSelection = this.state.id ? new Set([this.state.id]) : new Set();
        this.captureAnchor = this.state.id ?? null;
      }
      this.fit();
      this.requestFrame(true);
      this.notify(typeof payload.captureNote === "string" ? payload.captureNote : "");
    });
    void this.refreshHistory();
  }

  // 창에서 재생성한 레이어와 구독을 모두 해제합니다.
  dispose(): void {
    this.cancelCaptureDrag();
    this.life.abort();
    this.observer?.disconnect();
    if (this.resizeTimer) window.clearTimeout(this.resizeTimer);
    if (this.preferencesTimer) window.clearTimeout(this.preferencesTimer);
    if (this.scheduledSamples) cancelAnimationFrame(this.scheduledSamples);
    if (this.scheduledFrame) cancelAnimationFrame(this.scheduledFrame);
    for (const unsubscribe of this.unsubscribers.splice(0)) unsubscribe();
    for (const { url } of this.thumbnails.values()) URL.revokeObjectURL(url);
    this.thumbnails.clear();
    this.frame.clear();
    this.clearDropPreview();
    if (this.ownDrag) URL.revokeObjectURL(this.ownDrag.source);
    this.ownDrag = null;
  }

  // 원래 도구 카탈로그에서 핀 버튼과 스크롤 가능한 분류 팝업을 만듭니다.
  private makeGroups(): void {
    const select = this.toolButton(this.catalog.tools.find(tool => tool.id === "Select")!);
    select.classList.add("ie-pinned");
    this.groupRow.append(select);
    for (const group of this.catalog.groups) {
      const item = document.createElement("div");
      item.className = "ie-group";
      item.dataset.group = group.id;
      if (group.id === "Drawing") item.classList.add("ie-group-break");
      const button = this.button(group.title, () => this.togglePopup(list, button));
      button.classList.add("ie-group-toggle");
      button.setAttribute("aria-haspopup", "menu");
      button.setAttribute("aria-expanded", "false");
      const list = document.createElement("div");
      list.className = "ie-menu";
      list.role = "menu";
      list.hidden = true;
      for (const tool of this.catalog.tools.filter(tool => tool.groupId === group.id && tool.id !== "Select"))
        list.append(this.toolButton(tool));
      item.append(button, list);
      this.groupRow.append(item);
      this.groups.push({ id: group.id, button, list });
    }
    const information = document.createElement("span");
    information.className = "ie-tool-information";
    information.textContent = "도구를 선택해 이미지를 편집하세요.";
    this.groupRow.append(information);
  }

  // 버튼의 클릭 흐름에서만 해당 명령을 실행하고 키보드 접근성을 유지합니다.
  private button(label: string, action: () => void): HTMLButtonElement {
    const button = document.createElement("button");
    button.type = "button"; button.textContent = label;
    button.addEventListener("click", action, { signal: this.life.signal });
    return button;
  }

  // 지우개 단축키를 포함한 도구 표기와 선택 상태를 메뉴에 연결합니다.
  private toolButton(tool: Tool): HTMLButtonElement {
    const suffix = tool.id === "Eraser" ? " (E)" : tool.id === "MarqueeSelection" ? " (M)" : tool.id === "LassoSelection" ? " (L)" : "";
    const button = this.button(tool.title + suffix, () => { void this.selectTool(tool.id); });
    button.dataset.tool = tool.id;
    button.title = tool.description;
    if (tool.id !== "Select") button.role = "menuitemradio";
    const glyph = icon[tool.id];
    if (glyph) {
      const symbol = document.createElement("span");
      symbol.className = "ie-icon"; symbol.textContent = glyph; symbol.setAttribute("aria-hidden", "true");
      button.prepend(symbol);
    }
    return button;
  }

  // 현재 메뉴만 열고 화면 바깥으로 벗어나는 경우 가로 위치를 제한합니다.
  private togglePopup(list: HTMLElement, button: HTMLButtonElement): void {
    const wasOpen = this.popup === list;
    this.closePopup();
    if (wasOpen) return;
    const position = button.getBoundingClientRect();
    list.style.left = Math.max(4, Math.min(position.left, window.innerWidth - 224)) + "px";
    list.style.top = position.bottom + 4 + "px";
    list.hidden = false;
    button.setAttribute("aria-expanded", "true");
    this.popup = list;
    list.querySelector<HTMLButtonElement>("button")?.focus();
  }

  // Escape 또는 바깥 클릭은 팝업만 닫아 현재 선택 도구를 보존합니다.
  private closePopup(): void {
    if (!this.popup) return;
    this.popup.hidden = true;
    this.popup.previousElementSibling?.setAttribute("aria-expanded", "false");
    this.popup = null;
  }

  // UI가 고른 도구를 연결하며 선택한 단일 객체를 다시 편집할 수 있게 합니다.
  private async selectTool(tool: string): Promise<void> {
    this.closePopup(); this.closeSample(); this.completeText();
    this.cancelPreview();
    this.effectClosed = false;
    this.effect = null; this.effectValues = {};
    await this.mutate("image.tool", { tool });
    if (this.effectTool()) this.scheduleEffectPreview();
    this.focus();
  }

  // 효과 패널은 실제 배경·효과 도구만 사용하고 색 채우기는 상단 입력에 둡니다.
  private effectTool(): boolean {
    return this.catalog.tools.find(tool => tool.id === this.state.toolId)?.groupId === "Effects" && this.state.toolId !== "BucketFill";
  }

  // 서버가 반환한 작은 편집 상태를 UI와 전경 위치에 반영합니다.
  private setState(state: State): void {
    const changedSession = this.state.generation !== state.generation;
    this.state = state;
    if (changedSession) {
      this.cancelCaptureDrag();
      this.forceFrame = true; this.propertySignature = ""; this.frame.clear();
      this.inlineVersion = 0; this.textarea.hidden = true;
      this.effect = null; this.effectValues = {};
    }
    for (const group of this.groups) {
      const active = this.catalog.tools.find(tool => tool.id === state.toolId)?.groupId === group.id && state.toolId !== "Select";
      group.button.classList.toggle("ie-active", active);
      group.button.disabled = !state.width || !!state.showOriginal || this.applyingEffect;
      for (const item of group.list.querySelectorAll<HTMLElement>("[data-tool]"))
        item.setAttribute("aria-checked", String(item.dataset.tool === state.toolId));
    }
    const select = this.get<HTMLButtonElement>('[data-tool="Select"]');
    select.setAttribute("aria-pressed", String(state.toolId === "Select"));
    select.classList.toggle("ie-active", state.toolId === "Select");
    select.disabled = !state.width || !!state.showOriginal || this.applyingEffect;
    this.get<HTMLButtonElement>('[data-action="reset"]').disabled = !state.hasChanges || !!state.showOriginal || this.applyingEffect;
    this.get<HTMLButtonElement>('[data-action="undo"]').disabled = !(state.canUndo || state.pixelTransform) || this.applyingEffect;
    this.get<HTMLButtonElement>('[data-action="redo"]').disabled = !state.canRedo || !!state.pixelTransform || this.applyingEffect;
    const original = this.get<HTMLButtonElement>('[data-action="original"]');
    original.disabled = !state.width || this.applyingEffect;
    original.setAttribute("aria-pressed", String(!!state.showOriginal));
    this.get<HTMLButtonElement>('[data-action="copy-all"]').disabled = !state.width || this.applyingEffect;
    this.get<HTMLButtonElement>('[data-action="save"]').disabled = !state.width || this.applyingEffect;
    this.get(".ie-placeholder").hidden = !!state.width && !state.isAwaitingFirstImage;
    this.effectPresentation();
    this.properties();
    this.presentInline();
    this.resizeSurface();
  }

  // 선택된 도형과 활성 도구에 따라 기존 위치의 설정과 편집 버튼을 구성합니다.
  private properties(): void {
    const { state } = this;
    const tool = this.catalog.tools.find(item => item.id === (state.propertyTool ?? state.toolId));
    if (!tool) return;
    const key = [tool.id, state.toolId, state.width, state.height, !!state.showOriginal, !!state.selection,
      !!state.pixelTransform, (state.pixelSelection?.length ?? 0) >= 3, !!state.region, this.applyingEffect].join("|");
    this.optionRow.hidden = this.effectTool();
    if (this.optionRow.hidden || key === this.propertySignature && !this.syncFields(this.optionRow)) return;
    if (this.optionRow.contains(document.activeElement) && key === this.propertySignature) return;
    this.propertySignature = key;
    this.optionRow.replaceChildren();
    const title = document.createElement("strong");
    title.textContent = tool.title; this.optionRow.append(title);
    for (const parameter of this.toolParameters(tool))
      this.optionRow.append(this.parameter(parameter, this.optionValue(parameter), value => this.changeOption(parameter.key, value)));
    if (tool.id === "Image") this.optionRow.append(this.button("이미지 파일 선택", () => { void this.pickImage(); }));
    if (transforms[tool.id] && state.toolId !== "Select") {
      const apply = this.button(transforms[tool.id], () => { void this.command(tool.id); });
      apply.disabled = !state.width || (tool.id === "Crop" || tool.id === "CutOut") && !state.region;
      this.optionRow.append(apply);
      if (tool.id === "Crop") this.optionRow.append(this.button("취소", () => { void this.command("cancel"); }));
    }
    if ((state.pixelSelection?.length ?? 0) >= 3) {
      this.optionRow.append(
        this.button(state.pixelTransform ? "확정 (Enter)" : "자유 변형 (Ctrl+T)", () => { void this.command(state.pixelTransform ? "pixelApply" : "pixelTransform"); }),
        this.button("취소 (Esc)", () => { void this.command("pixelCancel"); })
      );
    }
    if (state.toolId === "Select" && state.width) {
      const actions = [["복제", "duplicate"], ["삭제", "delete"], ["앞으로", "forward"], ["뒤로", "backward"], ["맨 앞으로", "front"], ["맨 뒤로", "back"]];
      for (const [title, name] of tool.id === "Text" || tool.id === "SpeechBalloon" ? actions.slice(0, 2) : actions) {
        const control = this.button(title, () => { void this.command(name); });
        control.disabled = !state.selection;
        this.optionRow.append(control);
      }
    }
    const hint = document.createElement("span");
    hint.className = "ie-tool-hint";
    hint.textContent = tool.id === "CanvasSize" ? "픽셀값 입력 후 적용하거나, 네 변·모서리 손잡이를 바깥으로 드래그하여 확장하세요."
      : tool.description + (tool.id === "Select" ? " · Shift 비율/방향 제한 · Alt 중심 크기 · 방향키 1px · Shift+방향키 10px"
        : tool.id === "Rectangle" || tool.id === "Ellipse" ? " · Shift 정비율 · Alt 중심 · Shift+Alt 중심 정비율"
          : tool.id === "Line" || tool.id === "Arrow" ? " · Shift 45° 제한 · Alt 중심 기준" : "");
    this.optionRow.append(hint);
    for (const input of this.optionRow.querySelectorAll<HTMLInputElement | HTMLButtonElement | HTMLSelectElement>("input,button,select"))
      if (!state.width || state.showOriginal || this.applyingEffect) input.disabled = true;
  }

  // 포커스된 숫자·텍스트를 유지하면서 타이핑 중이 아닌 채 기존 옵션을 교체합니다.
  private syncFields(parent: HTMLElement): boolean {
    if (parent.contains(document.activeElement) || this.pointer !== -1) return false;
    return [...parent.querySelectorAll<HTMLElement>("[data-option]")].some(field => {
      const value = this.state.options?.[field.dataset.option ?? ""];
      return value != null && String(value) !== field.dataset.value;
    });
  }

  // 공통 속성과 현재 도구 전용 속성을 원래 순서로 이어 붙입니다.
  private toolParameters(tool: Tool): ImageParameter[] {
    const common = this.catalog.common.filter(item => item.key === "color" ? tool.showColor : item.key === "thickness" ? tool.showThickness : tool.showFontSize);
    return [...common, ...(this.catalog.parameters[tool.id] ?? [])];
  }

  // 현재 치수를 기본값으로 쓰고 선택 객체의 실제 값을 설정 기억값보다 먼저 표시합니다.
  private optionValue(parameter: ImageParameter): ImageValue {
    const live = this.state.options?.[parameter.key];
    if (live != null) return live;
    if (parameter.key === "Resize.width" || parameter.key === "CanvasSize.width") return this.state.width || 1;
    if (parameter.key === "Resize.height" || parameter.key === "CanvasSize.height") return this.state.height || 1;
    return this.saved[parameter.key] ?? parameter.value;
  }

  // 같은 속성 정의에서 한글 라벨과 알맞은 입력기를 만듭니다.
  private parameter(parameter: ImageParameter, value: ImageValue, change: (value: ImageValue) => void, effect = false): HTMLElement {
    const wrapper = document.createElement("label");
    wrapper.className = "ie-field"; wrapper.dataset.option = parameter.key; wrapper.dataset.value = String(value);
    const label = document.createElement("span"); label.textContent = parameter.label; wrapper.append(label);
    // 연속 제어는 한 주석 속성 이력으로 처리합니다.
    const update = (next: ImageValue): void => { wrapper.dataset.value = String(next); change(next); };
    if (parameter.kind === "number") {
      wrapper.append(imageNumber(parameter, Number(value), update,
        begin => { if (!effect) void this.mutate("image.option.interaction", { begin }); }));
    } else if (parameter.kind === "color") {
      const select = document.createElement("select"); select.setAttribute("aria-label", parameter.label); select.className = "ie-color-select";
      const custom = this.button("색상 선택", () => this.showColor({ value: wrapper.dataset.value ?? String(value), change: update }));
      if (parameter.key === "color" && !effect) {
        for (const [title, color] of colorChoices) select.add(new Option(title, color, color === value, color === value));
        if (!colorChoices.some(pair => pair[1] === value)) select.add(new Option(String(value), String(value), true, true));
        select.addEventListener("change", () => update(select.value), { signal: this.life.signal });
        wrapper.append(select);
      } else {
        custom.classList.add("ie-swatch");
        custom.style.setProperty("--sample-color", this.cssColor(String(value)));
        wrapper.append(custom);
      }
      wrapper.append(this.button("스포이드", () => this.beginSample({ value: wrapper.dataset.value ?? String(value), change: update })));
    } else if (parameter.kind === "choice" || parameter.kind === "enum") {
      const select = document.createElement("select"); select.setAttribute("aria-label", parameter.label);
      (parameter.choices ?? []).forEach((label, index) => {
        const key = parameter.kind === "enum" ? String(index) : label;
        select.add(new Option(label, key, key === String(value), key === String(value)));
      });
      select.addEventListener("change", () => update(parameter.kind === "enum" ? Number(select.value) : select.value), { signal: this.life.signal });
      wrapper.append(select);
    } else {
      const input = document.createElement("input");
      input.setAttribute("aria-label", parameter.label);
      input.type = parameter.kind === "slider" ? "range" : parameter.kind === "check" ? "checkbox" : "text";
      input.value = String(value);
      if (parameter.kind === "slider") {
        input.min = String(parameter.min); input.max = String(parameter.max); input.step = String(parameter.step ?? 1);
      }
      if (parameter.kind === "check") input.checked = Boolean(value);
      const event = parameter.kind === "slider" ? "input" : "change";
      input.addEventListener(event, () => update(parameter.kind === "slider" ? Number(input.value) :
        parameter.kind === "check" ? input.checked : input.value), { signal: this.life.signal });
      wrapper.append(input);
      if (parameter.kind === "file") wrapper.append(this.button(parameter.folder ? "폴더 선택" : "파일 선택", () => {
        void (parameter.folder ? this.context.api.pickFolder() : this.context.api.openFiles(pictureFilters).then(paths => paths[0] ?? null))
          .then(path => { if (path) { input.value = path; update(path); } }).catch(error => this.notify(error));
      }));
    }
    return wrapper;
  }

  // 도구 설정을 앱의 독립 저장소에 기억하고 기존 효과 미리보기를 무효화합니다.
  private changeOption(key: string, value: ImageValue): void {
    if (!this.state.selection) {
      this.saved[key] = value;
      this.pendingPreferences[key] = value;
      if (this.preferencesTimer) window.clearTimeout(this.preferencesTimer);
      this.preferencesTimer = window.setTimeout(() => this.flushPreferences(), 160);
    }
    void this.mutate("image.option", { key, value }).then(() => { if (this.effectTool()) this.scheduleEffectPreview(); });
  }

  // 효과 목록은 닫힌 패널을 되살리지 않고 선택한 원본 효과의 입력만 표시합니다.
  private effectPresentation(): void {
    this.effects.hidden = !this.effectTool() || this.effectClosed || !!this.state.showOriginal;
    if (this.effects.hidden) return;
    const tool = this.catalog.tools.find(item => item.id === this.state.toolId)!;
    const title = this.effects.querySelector<HTMLElement>("strong")!;
    title.textContent = this.effect?.name ?? tool.title;
    const search = this.get<HTMLInputElement>(".ie-effect-search");
    const list = this.get(".ie-effect-list");
    search.hidden = list.hidden = tool.id !== "Effects";
    const properties = this.get(".ie-effect-properties");
    const signature = tool.id + ":" + (this.effect?.id ?? "");
    if (properties.dataset.effect !== signature) {
      properties.dataset.effect = signature;
      properties.replaceChildren();
      const description = document.createElement("p"); description.textContent = tool.description; properties.append(description);
      for (const parameter of this.effect?.parameters ?? this.catalog.parameters[tool.id] ?? []) {
        const value = this.effect ? this.effectValues[parameter.key] ?? parameter.value : this.optionValue(parameter);
        properties.append(this.parameter(parameter, value, next => {
          if (this.effect) { this.effectValues[parameter.key] = next; this.scheduleEffectPreview(); }
          else this.changeOption(parameter.key, next);
        }, true));
      }
      this.effectList();
    }
    this.get<HTMLButtonElement>('[data-action="effect-apply"]').disabled = this.applyingEffect || tool.id === "Effects" && !this.effect;
  }

  // 검색어를 이름과 분류에 적용하고 효과 선택은 이미 존재하는 ShareX ID를 사용합니다.
  private effectList(): void {
    const list = this.get(".ie-effect-list");
    const search = this.get<HTMLInputElement>(".ie-effect-search").value.toLocaleLowerCase().trim();
    list.replaceChildren();
    for (const effect of this.catalog.effects.filter(value => (value.name + " " + value.category).toLocaleLowerCase().includes(search))) {
      const row = this.button(effect.name + " · " + effect.category, () => {
        this.effect = effect; this.effectValues = {};
        this.effectPresentation(); this.scheduleEffectPreview();
      });
      row.role = "option"; row.setAttribute("aria-selected", String(this.effect?.id === effect.id)); list.append(row);
    }
  }

  // 효과 계산 취소를 입력 큐 밖에서 전달해 오래 걸리는 미리보기를 중단합니다.
  private cancelPreview(): void {
    this.effectVersion++;
    if (this.effectPreviewActive || this.applyingEffect)
      void this.context.api.call("image.effect.cancel").catch(() => {});
  }

  // 최신 효과 설정만 화면에 그리며 정지 장면의 저장 픽셀은 바꾸지 않습니다.
  private scheduleEffectPreview(): void {
    if (this.effects.hidden || this.state.toolId === "Effects" && !this.effect || this.applyingEffect) return;
    this.cancelPreview();
    this.effectPreviewActive = true;
    this.requestFrame();
  }

  // 취소 후에는 원래 합성을 다시 그려 효과 미리보기의 기하·픽셀을 없앱니다.
  private hideEffect(): void {
    this.cancelPreview(); this.effectPreviewActive = false; this.effectClosed = true;
    this.effectPresentation(); this.requestFrame(true); this.focus();
  }

  // 효과 결과를 기존의 단일 이력 항목으로 확정합니다.
  private async applyEffect(): Promise<void> {
    if (this.applyingEffect) return;
    this.cancelPreview(); this.effectPreviewActive = false; this.applyingEffect = true;
    this.setState(this.state);
    try { await this.mutate("image.effect.apply", { id: this.effect?.id ?? "", values: this.effectValues }); }
    finally { this.applyingEffect = false; this.setState(this.state); this.focus(); }
  }

  // 이미지 좌표를 DOM 타일 표시와 일치시키는 포인터 정보를 만듭니다.
  private point(clientX: number, clientY: number): ImagePoint {
    const bounds = this.surface.getBoundingClientRect();
    return { x: (clientX - bounds.left) / this.zoom, y: (clientY - bounds.top) / this.zoom };
  }

  // 휠과 버튼은 원래 배율 범위를 쓰고 휠에서는 지금 가리키던 픽셀 위치를 유지합니다.
  private setZoom(zoom: number, anchor?: { client: ImagePoint; image: ImagePoint }): void {
    const bounded = Math.max(zoomMin, Math.min(zoomMax, zoom));
    if (!this.state.width || Math.abs(bounded - this.zoom) < .00001) return;
    this.zoom = bounded; this.resizeSurface();
    if (anchor) {
      const surface = this.surface.getBoundingClientRect();
      this.scroll.scrollLeft += surface.left + anchor.image.x * bounded - anchor.client.x;
      this.scroll.scrollTop += surface.top + anchor.image.y * bounded - anchor.client.y;
    }
    const generation = this.state.generation;
    this.flushPointer();
    void this.enqueue(async () => {
      if (this.state.generation === generation) await this.context.api.call("image.zoom", { generation, zoom: bounded });
    });
  }

  // 창 크기와 첫 이미지의 실제 치수만 사용해 화면 내부에 맞춥니다.
  private fit(): void {
    const size = this.state.originalSize ?? this.state;
    if (!size.width || !size.height) return;
    this.setZoom(Math.min((this.scroll.clientWidth - 24) / size.width, (this.scroll.clientHeight - 24) / size.height));
    this.scroll.scrollLeft = this.scroll.scrollTop = 0;
  }

  // 표시 치수와 전경 이미지의 위치를 합성 결과와 선택 영역에 맞춥니다.
  private resizeSurface(): void {
    const size = this.state.originalSize ?? this.state;
    this.surface.hidden = !size.width;
    this.surface.style.width = size.width * this.zoom + "px";
    this.surface.style.height = size.height * this.zoom + "px";
    this.get(".ie-info").textContent = size.width ? size.width + " × " + size.height + " px" : "선택된 이미지 없음";
    this.get(".ie-zoom output").textContent = size.width ? Math.round(this.zoom * 100) + "%" : "—";
    this.get<HTMLButtonElement>('[data-action="zoom-out"]').disabled = !size.width || this.zoom <= zoomMin;
    this.get<HTMLButtonElement>('[data-action="zoom-in"]').disabled = !size.width || this.zoom >= zoomMax;
    this.get<HTMLButtonElement>('[data-action="fit"]').disabled = !size.width;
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

  // 세대가 일치한 프레임만 적용하고 다음 요청은 지금 프레임이 끝난 뒤 예약합니다.
  private async paint(): Promise<void> {
    this.painting = true;
    try {
      await this.queue;
      if (!this.dirtyFrame || this.life.signal.aborted) return;
      this.dirtyFrame = false;
      const generation = this.state.generation;
      const effect = this.effectPreviewActive && !this.effects.hidden;
      const effectVersion = this.effectVersion;
      const force = this.forceFrame;
      this.forceFrame = false;
      try {
        const bytes = await this.context.api.bytes(effect ? "image.effect.preview" : "image.frame", effect
          ? { generation, id: this.effect?.id ?? "", values: this.effectValues } : { generation, force });
        if (this.life.signal.aborted || generation !== this.state.generation || effect && effectVersion !== this.effectVersion) return;
        this.frame.apply(parseImageFrame(bytes));
        this.frame.resize(this.zoom, this.state.floating, this.state.move?.offset);
      } catch (error) {
        this.forceFrame = true;
        if (!effect || effectVersion === this.effectVersion) this.notify(error);
      }
    } finally {
      this.painting = false;
      if (this.dirtyFrame) this.requestFrame();
    }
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
          this.setState(state);
        }
        this.requestFrame();
      } finally {
        this.submittingSamples = false;
        if (this.samples.length && !this.scheduledSamples)
          this.scheduledSamples = requestAnimationFrame(() => { this.scheduledSamples = 0; this.flushPointer(); });
      }
    });
  }

  // 선택 경계·스냅과 현재 배율의 지우개 원을 표시 전용 캔버스에 그립니다.
  private drawOverlay(): void {
    const area = this.overlay.getBoundingClientRect();
    const dpr = devicePixelRatio || 1;
    const width = Math.round(area.width * dpr), height = Math.round(area.height * dpr);
    if (this.overlay.width !== width || this.overlay.height !== height) { this.overlay.width = width; this.overlay.height = height; }
    const ctx = this.overlay.getContext("2d");
    if (!ctx) return;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0); ctx.clearRect(0, 0, area.width, area.height);
    if (this.state.showOriginal) return;
    const rect = this.surface.getBoundingClientRect();
    const delta = { x: rect.left - area.left, y: rect.top - area.top };
    // 위치는 확대되지만 전달된 핸들과 점선의 화면 굵기는 그대로 유지합니다.
    const project = (p: ImagePoint): ImagePoint => ({ x: p.x * this.zoom + delta.x, y: p.y * this.zoom + delta.y });
    const stroke = (points: ImagePoint[], line: string, close: boolean, dashed = false): void => {
      if (!points.length) return;
      ctx.beginPath();
      const start = project(points[0]); ctx.moveTo(start.x, start.y);
      for (const p of points.slice(1)) { const q = project(p); ctx.lineTo(q.x, q.y); }
      if (close) ctx.closePath();
      ctx.setLineDash(dashed ? [4, 4] : []); ctx.strokeStyle = line; ctx.lineWidth = 1.5; ctx.stroke();
    };
    if (this.state.toolId === "Eraser" && this.eraserPointer && !this.pan) {
      const center = project(this.eraserPointer);
      const radius = Number(this.state.options?.["Eraser.size"] ?? this.saved["Eraser.size"] ?? 24) * this.zoom / 2;
      ctx.setLineDash([]); ctx.beginPath(); ctx.arc(center.x, center.y, radius, 0, Math.PI * 2);
      ctx.strokeStyle = "#111"; ctx.lineWidth = 3; ctx.stroke();
      ctx.strokeStyle = "#fff"; ctx.lineWidth = 1; ctx.stroke();
    }
    const points = this.state.pixelSelection ?? [];
    const handles = this.state.handles ?? [];
    if (this.state.pixelTransform && handles.length >= 9) {
      stroke([handles[0], handles[2], handles[4], handles[6]], "#38bdf8", true);
      stroke([handles[1], handles[8]], "#38bdf8", false);
    } else if (points.length) {
      stroke(points, "#fff", true); stroke(points, "#000", true, true);
    }
    if (this.state.region) {
      const r = this.state.region;
      stroke([r, { x: r.x + r.width, y: r.y }, { x: r.x + r.width, y: r.y + r.height }, { x: r.x, y: r.y + r.height }], "#38bdf8", true);
    }
    ctx.setLineDash([]);
    if (!points.length || this.state.pixelTransform) for (const point of handles) {
      const position = project(point);
      ctx.fillStyle = "#fff"; ctx.strokeStyle = "#0284c7"; ctx.lineWidth = 1;
      ctx.fillRect(position.x - 5, position.y - 5, 10, 10);
      ctx.strokeRect(position.x - 5, position.y - 5, 10, 10);
    }
    const canvas = this.dropGuides?.canvas ?? this.state.compositionBounds;
    if (canvas && (canvas.x !== 0 || canvas.y !== 0 || canvas.width !== this.state.width || canvas.height !== this.state.height)) {
      stroke([canvas, { x: canvas.x + canvas.width, y: canvas.y },
        { x: canvas.x + canvas.width, y: canvas.y + canvas.height }, { x: canvas.x, y: canvas.y + canvas.height }], "#38bdf8", true, true);
      const label = project(canvas); ctx.fillStyle = "#38bdf8"; ctx.font = "12px sans-serif";
      ctx.fillText(`${canvas.width} × ${canvas.height} px`, Math.max(4, label.x + 6), Math.max(16, label.y + 16));
    }
    const move = this.dropGuides ?? this.state.move;
    if (move?.vertical) stroke([{ x: move.vertical.coordinate, y: move.vertical.start },
      { x: move.vertical.coordinate, y: move.vertical.end }], "#38bdf8", false);
    if (move?.horizontal) stroke([{ x: move.horizontal.start, y: move.horizontal.coordinate },
      { x: move.horizontal.end, y: move.horizontal.coordinate }], "#38bdf8", false);
  }

  // 이미지 원본 좌표의 새 텍스트 상자는 빈 내용으로 시작하고 재편집만 기존 내용을 선택합니다.
  private presentInline(): void {
    const edit = this.state.inline;
    if (!edit) { this.textarea.hidden = true; return; }
    if (edit.version === this.inlineVersion) return;
    this.inlineVersion = edit.version;
    this.textarea.value = edit.content;
    this.textarea.style.fontFamily = '"' + edit.family.replaceAll('"', "") + '", "Noto Sans KR", sans-serif';
    this.textarea.style.fontWeight = edit.bold ? "700" : "400";
    this.textarea.hidden = false;
    this.positionInline();
    this.textarea.focus(); this.textarea.select();
    this.notify("이미지에 직접 입력하세요. Enter로 확정, Shift+Enter로 줄바꿈, Esc로 취소합니다.");
  }

  // 인라인 입력기의 기준점과 보이는 글자 크기를 화면 배율에 맞춥니다.
  private positionInline(): void {
    const inline = this.state.inline;
    if (!inline || this.textarea.hidden) return;
    this.textarea.style.left = Math.max(0, inline.point.x * this.zoom) + "px";
    this.textarea.style.top = Math.max(0, inline.point.y * this.zoom) + "px";
    this.textarea.style.fontSize = Math.max(12, Math.min(100, inline.fontSize * this.zoom)) + "px";
  }

  // 조합 입력이 끝난 내용만 전송하고 숨긴 입력기에 대한 이전 이벤트는 무시합니다.
  private completeText(cancel = false): void {
    if (this.textarea.hidden || this.composing || this.compositionEnding) return;
    const text = this.textarea.value;
    const width = this.textarea.offsetWidth / this.zoom, height = this.textarea.offsetHeight / this.zoom;
    this.textarea.hidden = true;
    this.notify("");
    if (cancel) void this.mutate("image.command", { action: "cancel" });
    else void this.mutate("image.text", { text, width, height, version: this.inlineVersion });
  }

  // 원본 색상과 투명도를 사용하되 CSS의 알파 배치 규칙으로 변환합니다.
  private cssColor(argb: string): string { return argb.length === 9 ? "#" + argb.slice(3) + argb.slice(1, 3) : argb; }

  // 알파가 포함된 앱 자체 색상 설정을 어두운 대화상자에 표시합니다.
  private showColor(target: ColorTarget): void {
    this.colorTarget = target;
    const dialog = this.get<HTMLDialogElement>(".ie-color-dialog");
    dialog.querySelector<HTMLInputElement>('input[type="color"]')!.value = target.value.length === 9 ? "#" + target.value.slice(3) : target.value;
    dialog.querySelector<HTMLInputElement>('input[type="range"]')!.value = target.value.length === 9 ?
      String(Math.round(parseInt(target.value.slice(1, 3), 16) * 100 / 255)) : "100";
    dialog.showModal();
  }

  // 색상 선택 모드에서는 다음 캔버스 클릭을 해당 색상 입력에만 전달합니다.
  private beginSample(target: ColorTarget): void {
    this.sampling = target;
    this.surface.classList.add("ie-sampling");
    this.notify("이미지에서 색상을 선택하세요. Esc로 취소합니다.");
    this.focus();
  }

  // 색 추출 대기와 커서를 함께 정리합니다.
  private closeSample(): void { this.sampling = null; this.surface.classList.remove("ie-sampling"); }

  // 원본 좌표에 보이는 픽셀의 비선곱 알파와 색을 추출합니다.
  private sample(point: ImagePoint, target: ColorTarget): void {
    this.closeSample();
    void this.enqueue(async () => {
      const color = await this.context.api.call<string>("image.sample", this.args(point));
      target.change(color);
      this.notify("색상 " + color);
    });
  }

  // 확장 도구 밖에서는 손잡이를 숨기고 이미지 경계의 여덟 방향만 허용합니다.
  private expansionHandles(): void {
    const layer = this.get(".ie-expansion");
    const visible = this.state.toolId === "CanvasSize" && !!this.state.width && !this.state.showOriginal;
    layer.hidden = !visible && !this.expansion;
    if (layer.childElementCount || !visible) return;
    const outline = document.createElement("div"); outline.className = "ie-expansion-outline"; outline.hidden = true; layer.append(outline);
    for (const direction of ["left", "right", "top", "bottom", "top-left", "top-right", "bottom-left", "bottom-right"] as const) {
      const handle = this.button("", () => {});
      handle.dataset.axis = direction;
      handle.setAttribute("aria-label", "캔버스 확장 " + ({ left: "왼쪽", right: "오른쪽", top: "위쪽", bottom: "아래쪽",
        "top-left": "왼쪽 위", "top-right": "오른쪽 위", "bottom-left": "왼쪽 아래", "bottom-right": "오른쪽 아래" }[direction]));
      layer.append(handle);
    }
  }

  // 실제 이미지 변경 없이 여백을 확장 경계와 치수로만 표시합니다.
  private resizeExpansion(point: ImagePoint): void {
    if (!this.expansion) return;
    const { axis, point: start } = this.expansion;
    const left = axis.includes("left") ? Math.max(0, Math.min(32768 - this.state.width, Math.round(start.x - point.x))) : 0;
    const right = axis.includes("right") ? Math.max(0, Math.min(32768 - this.state.width, Math.round(point.x - start.x))) : 0;
    const top = axis.includes("top") ? Math.max(0, Math.min(32768 - this.state.height, Math.round(start.y - point.y))) : 0;
    const bottom = axis.includes("bottom") ? Math.max(0, Math.min(32768 - this.state.height, Math.round(point.y - start.y))) : 0;
    this.expansion.margins = { left, right, top, bottom };
    const outline = this.get(".ie-expansion-outline");
    const width = this.state.width + left + right, height = this.state.height + top + bottom;
    outline.hidden = false;
    Object.assign(outline.style, { left: -left * this.zoom + "px", top: -top * this.zoom + "px", width: width * this.zoom + "px", height: height * this.zoom + "px" });
    this.notify("캔버스 " + width + " × " + height + " px · 놓으면 확장, Esc로 취소");
  }

  // 마우스를 놓았을 때만 네 방향 여백을 한 번 적용합니다.
  private endExpansion(commit: boolean): void {
    const result = this.expansion?.margins;
    this.expansion = null;
    this.get(".ie-expansion-outline").hidden = true;
    if (commit && result && Object.values(result).some(value => value !== 0)) void this.mutate("image.expand", result);
    else this.notify("");
  }

  // 하단 출력·캔버스 조작·키보드와 브라우저 입력 수명을 한 창에 연결합니다.
  private wireEvents(): void {
    const signal = this.life.signal;
    const root = this.get(".ie-root");
    root.addEventListener("click", event => {
      const target = event.target as Element;
      const action = target.closest<HTMLButtonElement>("[data-action]")?.dataset.action;
      if (action) void this.action(action);
      if (this.popup && !this.popup.contains(target) && !target.closest(".ie-group-toggle")) this.closePopup();
    }, { signal });
    root.addEventListener("keydown", event => { this.modifierChanged(event); this.key(event); }, { signal });
    root.addEventListener("keyup", event => this.modifierChanged(event), { signal });
    this.get<HTMLInputElement>(".ie-effect-search").addEventListener("input", () => this.effectList(), { signal });
    this.scroll.addEventListener("scroll", () => this.drawOverlay(), { signal });
    this.surface.addEventListener("pointerdown", event => this.pointerDown(event), { signal });
    this.surface.addEventListener("pointermove", event => this.pointerMove(event), { signal });
    // 화면을 벗어난 브러시 표시는 지우고 편집 중 포인터 캡처는 유지합니다.
    this.surface.addEventListener("pointerleave", () => { this.eraserPointer = null; this.drawOverlay(); }, { signal });
    this.surface.addEventListener("pointerup", event => this.pointerEnd(event, true), { signal });
    this.surface.addEventListener("pointercancel", event => this.pointerEnd(event, false), { signal });
    this.surface.addEventListener("lostpointercapture", event => this.pointerEnd(event, false), { signal });
    this.surface.addEventListener("dblclick", event => {
      if (!imageEditorInput(event.target) && !this.state.showOriginal) this.record("double", event);
    }, { signal });
    this.surface.addEventListener("wheel", event => {
      if (imageEditorInput(event.target)) return;
      event.preventDefault();
      this.setZoom(this.zoom * (event.deltaY < 0 ? zoomStep : 1 / zoomStep), {
        client: { x: event.clientX, y: event.clientY }, image: this.point(event.clientX, event.clientY)
      });
    }, { signal, passive: false });
    this.surface.addEventListener("contextmenu", event => { if (!imageEditorInput(event.target)) event.preventDefault(); }, { signal });
    this.textarea.addEventListener("compositionstart", () => { this.composing = true; }, { signal });
    this.textarea.addEventListener("compositionend", () => {
      this.composing = false; this.compositionEnding = true;
      requestAnimationFrame(() => { this.compositionEnding = false; });
    }, { signal });
    this.textarea.addEventListener("keydown", event => {
      event.stopPropagation();
      const action = imageTextKey(event.key, event.shiftKey, event.isComposing || this.composing || this.compositionEnding || event.keyCode === 229);
      if (action) { event.preventDefault(); this.completeText(action === "cancel"); this.focus(); }
    }, { signal });
    this.textarea.addEventListener("blur", () => this.completeText(), { signal });
    this.history.addEventListener("pointerdown", event => this.captureDown(event), { signal });
    window.addEventListener("pointermove", event => this.captureMove(event), { signal });
    window.addEventListener("pointerup", event => this.captureUp(event), { signal });
    window.addEventListener("pointercancel", () => { if (!this.capturePress?.native) this.cancelCaptureDrag(); }, { signal });
    this.history.addEventListener("lostpointercapture", () => {
      if (this.capturePress && !this.capturePress.native && !this.capturePress.released) this.cancelCaptureDrag();
    }, { signal });
    window.addEventListener("blur", () => { if (!this.capturePress?.native) this.cancelCaptureDrag(); }, { signal });
    this.observer = new ResizeObserver(() => {
      window.clearTimeout(this.resizeTimer);
      this.resizeTimer = window.setTimeout(() => {
        if (this.pointer === -1 && !this.expansion && !this.draggingHistory) this.fit();
        this.drawOverlay();
      }, 120);
    });
    this.observer.observe(root);
  }

  // 포인터 캡처는 조합 중 텍스트에는 맡기고 선택·채우기·팬·확장만 명시적으로 시작합니다.
  private pointerDown(event: PointerEvent): void {
    if (imageEditorInput(event.target) || this.draggingHistory || this.pointer >= 0 || !this.state.width || this.applyingEffect) return;
    if (event.button !== 0 && event.button !== 1) return;
    this.completeText();
    const point = this.point(event.clientX, event.clientY);
    const axis = (event.target as Element).closest<HTMLElement>("[data-axis]")?.dataset.axis;
    if (axis) {
      this.expansion = { axis, point, margins: { left: 0, top: 0, right: 0, bottom: 0 } };
      this.resizeExpansion(point);
    } else if (event.button === 1 || this.state.showOriginal) {
      this.pan = { x: event.clientX, y: event.clientY, left: this.scroll.scrollLeft, top: this.scroll.scrollTop };
    } else if (this.sampling || this.state.toolId === "BucketFill" && event.altKey) {
      const target = this.sampling ?? { value: "", change: (color: string) => this.changeOption("BucketFill.color", color) };
      this.sample(point, target); event.preventDefault(); return;
    } else {
      if (this.state.toolId === "Image") { void this.pickImage(); return; }
      this.record("down", event);
    }
    this.pointer = event.pointerId;
    this.surface.setPointerCapture(event.pointerId);
    this.focus(); event.preventDefault();
  }

  // 지우개 크기는 호버에도 표시하고 실제 편집 표본은 눌린 포인터만 전달합니다.
  private pointerMove(event: PointerEvent): void {
    if (this.state.toolId === "Eraser") {
      this.eraserPointer = this.point(event.clientX, event.clientY);
      this.drawOverlay();
    }
    if (event.pointerId !== this.pointer) return;
    if (this.expansion) this.resizeExpansion(this.point(event.clientX, event.clientY));
    else if (this.pan) {
      this.scroll.scrollLeft = this.pan.left - event.clientX + this.pan.x;
      this.scroll.scrollTop = this.pan.top - event.clientY + this.pan.y;
    } else this.record("move", event);
  }

  // 놓기와 취소는 하나의 종료 샘플을 기록하고 브라우저 캡처를 반환합니다.
  private pointerEnd(event: PointerEvent, apply: boolean): void {
    if (event.pointerId !== this.pointer) return;
    this.pointer = -1;
    if (this.expansion) this.endExpansion(apply);
    else if (this.pan) this.pan = null;
    else this.record(apply ? "up" : "cancel", event);
    if (this.surface.hasPointerCapture(event.pointerId)) this.surface.releasePointerCapture(event.pointerId);
  }

  // 마우스가 멈춰 있어도 보조키 전환을 마지막 이미지 좌표에 적용합니다.
  private modifierChanged(event: KeyboardEvent): void {
    if (!['Shift', 'Alt'].includes(event.key) || event.repeat || this.pointer === -1 ||
        this.pan || this.expansion || !this.lastPointer || imageEditorInput(event.target)) return;
    this.samples.push({ kind: "move", ...this.lastPointer, shift: event.shiftKey, alt: event.altKey });
    this.flushPointer();
    event.preventDefault();
  }

  // 픽셀 선택·단축키·편집기 닫기의 우선순위를 포커스와 함께 보존합니다.
  private key(event: KeyboardEvent): void {
    if (event.defaultPrevented || event.isComposing || this.host.querySelector("dialog[open]")) return;
    if (this.draggingHistory) {
      if (event.key === "Escape" && !this.capturePress?.native) { event.preventDefault(); this.cancelCaptureDrag(); }
      return;
    }
    const key = event.key.toLowerCase();
    const history = this.history.contains(event.target as Node);
    if (key === "escape") {
      if (event.repeat) return;
      if (this.popup) this.closePopup();
      else if (this.expansion) this.endExpansion(false);
      else if (this.sampling) { this.closeSample(); this.notify(""); }
      else if (this.applyingEffect || this.state.toolId === "BucketFill" && this.pointer !== -1) {
        void this.context.api.call("image.effect.cancel").catch(error => this.notify(error));
      }
      else if (!this.effects.hidden) this.hideEffect();
      else if (this.state.pixelTransform || this.state.pixelSelection?.length) void this.command("pixelCancel");
      else if (this.pointer !== -1) {
        const id = this.pointer; this.pointer = -1; this.pan = null;
        if (this.surface.hasPointerCapture(id)) this.surface.releasePointerCapture(id);
        void this.command("cancel");
      } else if (this.state.toolId !== "Select") void this.selectTool("Select");
      else if (this.state.selection) void this.command("deselect");
      else void this.close();
      event.preventDefault(); return;
    }
    if (imageEditorInput(event.target) || this.applyingEffect) return;
    const row = history && (event.target as HTMLElement).closest<HTMLElement>("[data-capture]");
    if (row && row.dataset.capture && (key === "enter" || key === " ")) {
      event.preventDefault();
      this.selectCapture(row.dataset.capture, event.ctrlKey, event.shiftKey, true);
      return;
    }
    let action: (() => void) | null = null;
    if (event.ctrlKey && !event.altKey) {
      switch (key) {
        case "a": if (history) action = () => { this.captureSelection = new Set(this.captures.map(item => item.id)); this.updateHistorySelection(); }; break;
        case "c": action = history ? () => { void this.copyHistory(); } : () => { void this.copy(event.shiftKey); }; break;
        case "v": action = () => { void this.mutate("image.paste").then(() => this.refreshHistory()); }; break;
        case "z": action = () => { void this.command(event.shiftKey ? "redo" : this.state.pixelTransform ? "pixelCancel" : "undo"); }; break;
        case "y": action = () => { if (!this.state.pixelTransform) void this.command("redo"); }; break;
        case "s": action = () => { void (this.captureSelection.size > 1 ? this.saveHistory(false) : this.save()); }; break;
        case "d": action = () => { void this.command(this.state.pixelSelection?.length ? "pixelCancel" : "duplicate"); }; break;
        case "t": action = () => { void this.command("pixelTransform"); }; break;
      }
    } else if (!event.altKey && !event.metaKey) {
      const tool = imageToolKey(key);
      if (tool && this.state.width && !history) action = () => { void this.selectTool(tool); };
      else if (key === "delete") action = history ? () => { void this.deleteHistory(false); } : () => { void this.command("delete"); };
      else if (key === "enter" && this.state.pixelTransform) action = () => { void this.command("pixelApply"); };
      else if (key === "enter" && (this.state.toolId === "Crop" || this.state.toolId === "CutOut")) action = () => { void this.command(this.state.toolId); };
      else if (!history && (this.state.selection || this.state.pixelTransform) && key.startsWith("arrow")) {
        const delta = event.shiftKey ? 10 : 1;
        const map: Record<string, ImagePoint> = { arrowleft: { x: -delta, y: 0 }, arrowright: { x: delta, y: 0 }, arrowup: { x: 0, y: -delta }, arrowdown: { x: 0, y: delta } };
        if (map[key]) action = () => { void this.mutate("image.nudge", map[key]); };
      }
    }
    if (action) { event.preventDefault(); action(); }
  }

  // 상단·하단 버튼은 동일한 키보드 명령 구현을 호출합니다.
  private async action(action: string): Promise<void> {
    switch (action) {
      case "blank": await this.open({ blank: true }, false); this.notify("빈 캔버스 2000 × 1500 px · 편집 전 첫 붙여넣기는 이미지 크기에 맞춥니다."); break;
      case "undo": await this.command(this.state.pixelTransform ? "pixelCancel" : "undo"); break;
      case "reset": case "redo": await this.command(action); break;
      case "original": this.completeText(); await this.mutate("image.original", { show: !this.state.showOriginal }); break;
      case "zoom-out": this.setZoom(this.zoom / zoomStep); break;
      case "zoom-in": this.setZoom(this.zoom * zoomStep); break;
      case "fit": this.fit(); break;
      case "copy-all": await this.copy(true); break;
      case "save": await this.save(); break;
      case "close": await this.close(); break;
      case "effect-close": this.hideEffect(); break;
      case "effect-apply": await this.applyEffect(); break;
      case "history-delete": await this.deleteHistory(false); break;
      case "history-clear": await this.deleteHistory(true); break;
      case "history-save": await this.saveHistory(); break;
      case "color-close": this.get<HTMLDialogElement>(".ie-color-dialog").close(); break;
      case "color-sample":
        this.get<HTMLDialogElement>(".ie-color-dialog").close();
        if (this.colorTarget) this.beginSample(this.colorTarget);
        break;
      case "color-apply": {
        const dialog = this.get<HTMLDialogElement>(".ie-color-dialog");
        const color = dialog.querySelector<HTMLInputElement>('input[type="color"]')!.value;
        const opacity = Number(dialog.querySelector<HTMLInputElement>('input[type="range"]')!.value);
        const argb = "#" + Math.round(opacity * 255 / 100).toString(16).padStart(2, "0") + color.slice(1);
        dialog.close(); this.colorTarget?.change(argb.toUpperCase()); this.colorTarget = null;
        break;
      }
    }
  }

  // 미확정 텍스트와 변형을 출력 전에 기존 경로로 정리합니다.
  private async command(action: string): Promise<void> {
    if (!this.state.width) return;
    this.completeText(action === "cancel");
    await this.mutate("image.command", { action });
    this.focus();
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
    const path = await this.context.api.saveFile(saveFilters, dateFileName("png")).catch(error => { this.notify(error); return null; });
    if (!path) return;
    await this.mutate("image.save", { path, reveal: true });
    await this.refreshHistory();
  }

  // 이미지 파일 선택 결과만 호스트에서 열고 편집창으로 이진 픽셀을 돌려받습니다.
  private async pickImage(): Promise<void> {
    const paths = await this.context.api.openFiles(pictureFilters, true).catch(error => { this.notify(error); return []; });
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
    await this.mutate("image.insert", { ...(own ? { ids: own.ids } : { paths }), ...at });
    if (own) { URL.revokeObjectURL(own.source); this.ownDrag = null; }
  }

  // 창 닫기 전에 인라인 내용을 확정하고 다음 입력을 받지 않도록 수명 순서를 지킵니다.
  private async close(): Promise<void> {
    this.completeText(); this.flushPointer(); this.cancelPreview(); this.flushPreferences();
    await this.enqueue(async () => { await this.context.api.closeEditor(); });
  }

  // 단축키 포커스를 유지하면서 불필요한 스크롤 점프를 방지합니다.
  private focus(): void { this.get(".ie-root").focus({ preventScroll: true }); }

  // 선택한 삭제나 외부 원본 교체를 같은 어두운 앱 대화상자로 확인합니다.
  private confirm(title: string, message: string): Promise<boolean> {
    const dialog = this.get<HTMLDialogElement>(".ie-dialog");
    if (dialog.open) return Promise.resolve(false);
    dialog.querySelector("strong")!.textContent = title;
    dialog.querySelector("p")!.textContent = message;
    dialog.returnValue = "cancel";
    return new Promise(resolve => {
      dialog.addEventListener("close", () => resolve(dialog.returnValue === "confirm"), { once: true });
      dialog.showModal();
    });
  }

  // 남은 행의 포커스를 유지하고 삭제된 썸네일을 해제한 뒤 필요한 미리보기만 읽습니다.
  private async refreshHistory(reuseThumbnails = false): Promise<void> {
    const generation = ++this.historyLoad;
    if (!reuseThumbnails) for (const thumbnail of this.thumbnails.values()) thumbnail.dirty = true;
    try {
      const list = await this.context.api.call<Capture[]>("image.history");
      if (generation !== this.historyLoad || this.life.signal.aborted) return;
      this.captures = list;
      const current = new Set(list.map(item => item.id));
      this.captureSelection = new Set([...this.captureSelection].filter(id => current.has(id)));
      if (!this.captureAnchor || !current.has(this.captureAnchor)) {
        this.captureAnchor = this.state.id ?? null;
        if (!this.captureSelection.size && this.captureAnchor && current.has(this.captureAnchor))
          this.captureSelection.add(this.captureAnchor);
      }
      const rows = new Map<string, HTMLButtonElement>();
      let lostFocus = false;
      for (const row of this.history.querySelectorAll<HTMLButtonElement>("[data-capture]")) {
        const id = row.dataset.capture!;
        if (current.has(id)) { rows.set(id, row); continue; }
        lostFocus ||= row === document.activeElement;
        row.querySelector("img")!.removeAttribute("src");
        row.remove();
        const thumbnail = this.thumbnails.get(id);
        if (thumbnail) URL.revokeObjectURL(thumbnail.url);
        this.thumbnails.delete(id);
      }
      for (const [index, capture] of list.entries()) {
        let row = rows.get(capture.id);
        if (!row) {
          row = document.createElement("button"); row.type = "button";
          row.className = "ie-capture"; row.dataset.capture = capture.id; row.role = "option";
          const preview = document.createElement("img"); preview.alt = ""; preview.width = 72; preview.height = 48; preview.draggable = false;
          const text = document.createElement("span");
          const title = document.createElement("strong"); title.textContent = capture.title;
          const time = document.createElement("span"); time.textContent = capture.date;
          text.append(title, time); row.append(preview, text); rows.set(capture.id, row);
        }
        const at = this.history.children.item(index);
        if (at !== row) this.history.insertBefore(row, at);
      }
      this.updateHistorySelection();
      if (lostFocus) (rows.get(this.state.id ?? "") ?? this.history).focus({ preventScroll: true });
      for (const { id } of list) {
        const old = this.thumbnails.get(id);
        if (old && !old.dirty) continue;
        const bytes = await this.context.api.bytes("image.history.thumbnail", { id });
        if (generation !== this.historyLoad || this.life.signal.aborted) return;
        const url = URL.createObjectURL(new Blob([bytes], { type: "image/png" }));
        rows.get(id)!.querySelector("img")!.src = url;
        this.thumbnails.set(id, { url, dirty: false });
        if (old) URL.revokeObjectURL(old.url);
      }
    } catch (error) { if (generation === this.historyLoad) this.notify(error); }
  }

  // Ctrl 토글과 Shift 범위는 선택만 변경하고 일반 클릭만 현재 편집을 전환합니다.
  private selectCapture(id: string, control: boolean, shift: boolean, open: boolean): void {
    const index = this.captures.findIndex(item => item.id === id);
    if (index < 0) return;
    const anchor = this.captures.findIndex(item => item.id === this.captureAnchor);
    if (shift && anchor >= 0) {
      const range = this.captures.slice(Math.min(anchor, index), Math.max(anchor, index) + 1).map(item => item.id);
      this.captureSelection = new Set(control ? [...this.captureSelection, ...range] : range);
    } else if (control) {
      if (this.captureSelection.has(id)) this.captureSelection.delete(id);
      else this.captureSelection.add(id);
      this.captureAnchor = id;
    } else {
      this.captureSelection = new Set([id]); this.captureAnchor = id;
      if (open) void this.open({ id }, false, true);
    }
    this.updateHistorySelection();
  }

  // 선택된 기록 수와 행 상태를 표시하고 선택이 있을 때만 선택 삭제를 허용합니다.
  private updateHistorySelection(): void {
    this.get(".ie-history-count").textContent = this.captureSelection.size + "개 선택 · Ctrl 클릭 / Shift 범위 선택";
    for (const row of this.history.querySelectorAll<HTMLElement>("[data-capture]"))
      row.setAttribute("aria-selected", String(this.captureSelection.has(row.dataset.capture ?? "")));
    for (const action of ["history-save", "history-clear"])
      this.get<HTMLButtonElement>('[data-action="' + action + '"]').disabled = !this.captures.length;
    this.get<HTMLButtonElement>('[data-action="history-delete"]').disabled = !this.captureSelection.size;
  }

  // 클릭 시점의 선택 조합키를 보관해 드래그 전에 떼어도 선택 범위를 유지합니다.
  private captureDown(event: PointerEvent): void {
    if (event.button !== 0 || this.draggingHistory || this.applyingEffect || this.state.showOriginal || this.state.pixelTransform) return;
    const row = (event.target as Element).closest<HTMLElement>("[data-capture]");
    if (!row?.dataset.capture) return;
    const thumbnail = row.querySelector("img");
    const bounds = thumbnail?.getBoundingClientRect();
    const scale = thumbnail && bounds ? Math.min(bounds.width / thumbnail.naturalWidth, bounds.height / thumbnail.naturalHeight) : 0;
    const width = (thumbnail?.naturalWidth ?? 0) * scale, height = (thumbnail?.naturalHeight ?? 0) * scale;
    const hotSpot = bounds && width > 0 && height > 0 ? {
      x: Math.max(0, Math.min(1, (event.clientX - bounds.left - (bounds.width - width) / 2) / width)),
      y: Math.max(0, Math.min(1, (event.clientY - bounds.top - (bounds.height - height) / 2) / height))
    } : { x: .5, y: .5 };
    this.capturePress = { id: row.dataset.capture, hotSpot, point: { x: event.clientX, y: event.clientY }, pointer: event.pointerId,
      control: event.ctrlKey, shift: event.shiftKey, dragging: false, generation: this.state.generation, latest: { x: event.clientX, y: event.clientY } };
    row.focus({ preventScroll: true }); event.preventDefault();
  }

  // 창 안의 합성은 포인터와 메모리 캡처 ID로 처리하고 창 밖에서만 파일 드래그로 전환합니다.
  private captureMove(event: PointerEvent): void {
    const press = this.capturePress;
    if (!press || press.pointer !== event.pointerId || press.released || press.native) return;
    press.latest = { x: event.clientX, y: event.clientY };
    if (press.dragging) { if (press.ready) this.updateCaptureDrag(press); return; }
    if (Math.abs(event.clientX - press.point.x) + Math.abs(event.clientY - press.point.y) < 6) return;
    press.dragging = true;
    if (!this.captureSelection.has(press.id)) this.selectCapture(press.id, press.control, press.shift, false);
    const ids = this.captures.filter(item => this.captureSelection.has(item.id)).map(item => item.id);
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
      } catch (error) { if (press === this.capturePress) { this.cancelCaptureDrag(); this.notify(error); } }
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

  // 캡처 ID를 직접 삽입하고 실제 합성 경계만큼 원점을 이동한 뒤 같은 배율로 표시합니다.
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
      const generation = press.generation, before = this.state;
      const preview = await this.context.api.call<DropPreview>("image.drop.preview", { generation, ...at, items: own.items });
      const origin = this.surface.getBoundingClientRect();
      const state = await this.context.api.call<State>("image.insert", { generation, ids: own.ids, ...at });
      if (this.life.signal.aborted || generation !== this.state.generation) return;
      this.setState(state);
      if (before.isAwaitingFirstImage) this.fit();
      else if (preview.canvas) {
        const after = this.surface.getBoundingClientRect();
        this.scroll.scrollLeft += after.left - preview.canvas.x * this.zoom - origin.left;
        this.scroll.scrollTop += after.top - preview.canvas.y * this.zoom - origin.top;
      }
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
    } catch (error) { this.notify(error); }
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
    return !!own && paths.length > 0 && paths.length === own.paths.length && paths.every((path, index) => path.toLowerCase() === own.paths[index].toLowerCase());
  }

  // 문서는 건드리지 않고 늦게 도착한 드래그 미리보기와 정렬 가이드를 폐기합니다.
  private clearDropPreview(): void {
    ++this.dropVersion; this.dropActive = false;
    this.dropGhost?.remove(); this.dropGhost = null; this.dropGuides = null;
    this.drawOverlay();
  }

  // 운영체제 드래그 위치를 원본 좌표로 바꿔 같은 삽입 정렬의 반투명 미리보기를 표시합니다.
  private async fileDrag(event: FileDrag): Promise<void> {
    if (event.type === "leave" || event.type === "drop") { this.clearDropPreview(); return; }
    if (event.paths) this.dropActive = this.matchOwnDrag(event.paths);
    const own = this.ownDrag;
    if (!this.dropActive || !own || !event.position || this.state.showOriginal || this.state.pixelTransform || this.applyingEffect) return;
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
      if (!this.dropGhost) {
        this.dropGhost = document.createElement("img"); this.dropGhost.className = "ie-drop-ghost"; this.dropGhost.alt = "";
        this.dropGhost.src = own.source; this.surface.append(this.dropGhost);
      }
      Object.assign(this.dropGhost.style, { left: preview.position.x * this.zoom + "px", top: preview.position.y * this.zoom + "px", width: own.width * this.zoom + "px", height: own.height * this.zoom + "px" });
      this.dropGuides = preview; this.drawOverlay();
    } catch (error) { if (version === this.dropVersion) { this.clearDropPreview(); this.notify(error); } }
  }

  // 캡처 선택의 Ctrl+C는 현재 합성 출력을 확정한 후 선택한 파일 목록을 복사합니다.
  private async copyHistory(): Promise<void> {
    if (!this.captureSelection.size) return;
    this.completeText(); this.flushPointer();
    await this.enqueue(async () => {
      await this.context.api.call("image.history.copy", this.args({ ids: [...this.captureSelection] }));
      this.notify(this.captureSelection.size + "개 캡처를 복사했습니다.");
    });
  }

  // 확인창을 연 시점의 선택을 삭제하고 성공한 뒤에만 편집 문서와 목록을 갱신합니다.
  private async deleteHistory(all: boolean): Promise<void> {
    const ids = [...this.captureSelection];
    const count = all ? this.captures.length : ids.length;
    if (!count || !await this.confirm(all ? "캡처 기록 모두 삭제" : "선택한 캡처 삭제", count + "개 캡처 기록을 삭제할까요?")) return;
    this.completeText(); this.flushPointer();
    await this.enqueue(async () => {
      const before = this.state.generation;
      const state = await this.context.api.call<State>("image.history.delete", this.args({ all, ids }));
      if (this.life.signal.aborted) return;
      this.setState(state);
      if (state.generation !== before) this.fit();
      this.requestFrame();
      if (all) this.captureSelection.clear();
      else for (const id of ids) this.captureSelection.delete(id);
      if (!this.captureSelection.size && state.id) this.captureSelection.add(state.id);
      void this.refreshHistory(true);
    });
  }

  // 전체 또는 선택한 기록을 선택한 폴더에 원래 캡처 순서로 저장합니다.
  private async saveHistory(all = true): Promise<void> {
    const ids = [...this.captureSelection];
    if (!(all ? this.captures.length : ids.length)) return;
    this.completeText(); this.flushPointer();
    const folder = await this.context.api.pickFolder().catch(error => { this.notify(error); return null; });
    if (!folder) return;
    await this.enqueue(async () => {
      const result = await this.context.api.call<{ count: number }>("image.history.save", this.args({ all, ids, folder }));
      this.notify(result.count + "개 캡처를 저장했습니다.");
    });
  }
}

