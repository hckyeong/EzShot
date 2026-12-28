export type Rect = { x: number; y: number; width: number; height: number };
export type Placement = Rect & { id: string; preserveAspect: boolean; stretch: boolean; crop?: object };
export type View = { zoom: number; offsetX: number; offsetY: number };
export type SelectionItem = { id: string; isEffect: boolean };
export type Clip = { id: string; assetId: string; trackId: string; placementId: string; start: number; end: number; sourceIn: number; sourceOut: number; speed: number; playbackSpeed: number };
export type Effect = Rect & { id: string; trackId: string; kind: EffectKind | number; start: number; end: number; style: EffectStyle; isVisible: boolean };
export type EffectKind = "Rectangle" | "Ellipse" | "Line" | "Arrow" | "Text" | "Mosaic" | "Blur";
export type EffectStyle = { strokeColor?: string; fillColor?: string; strokeWidth?: number; opacity?: number; fontSize?: number; fontFamily?: string; text?: string; textAlignment?: string; strength?: number; ellipseMask?: boolean; arrowAtStart?: boolean; arrowAtEnd?: boolean };
export type Asset = { id: string; name: string; duration: number; width: number; height: number; createdAt: string; frameRateNumerator: number; frameRateDenominator: number; managed: boolean; hasAudio: boolean; available: boolean };
export type Track = { id: string; name: string; isMuted: boolean; isVisible: boolean };
export type EffectTrack = { id: string; name: string; isVisible: boolean };
export type VideoState = {
  projectId: string; revision: number; message?: string; canUndo: boolean; canRedo: boolean;
  sourceMode: boolean; sourceAsset: string | null; position: number; duration: number; displayDuration: number;
  canvas: Rect; settings: { width: number; height: number; frameRateNumerator: number; frameRateDenominator: number; playbackSpeed: number };
  backgroundColor: string; pixelsPerSecond: number; view: View; divisor: number; fps: number; ramPercent: number;
  selection: { clipIds: string[]; effectIds: string[]; primary: SelectionItem | null };
  assets: Asset[]; clips: Clip[]; placements: Placement[]; tracks: Track[]; effectTracks: EffectTrack[]; layerOrder: string[];
  effects: Effect[]; activeClips: string[]; activeEffects: string[];
  exportPreferences?: { exportPreset?: number; exportFormat?: number; exportScale?: number; exportFps?: number; exportMbps?: number; exportPalette?: number; exportDirectory?: string | null };
  snap?: boolean; timelineHeight?: number; preserveAspect?: boolean; effectStyle?: EffectStyle;
};
export type CachedRange = { start: number; end: number };
export type CacheState = { revision: number; ranges: CachedRange[]; bytes: number; limit: number };
export type WaveBins = { bins: { minimum: number; maximum: number; rms: number }[]; failed: boolean };
export type DrawTool = EffectKind | null;

export const effectNames: Record<EffectKind, string> = {
  Rectangle: "사각형", Ellipse: "원", Line: "직선", Arrow: "화살표", Text: "텍스트", Mosaic: "모자이크", Blur: "흐림",
};

// 숫자 열거형과 문자열 열거형을 기존 효과 이름으로 표시합니다.
export function effectKind(effect: Effect): EffectKind {
  return typeof effect.kind === "number" ? Object.keys(effectNames)[effect.kind] as EffectKind : effect.kind;
}

// 부동소수점 초를 기존 영상 편집 표시 형식으로 바꿉니다.
export function clock(seconds: number): string {
  const ms = Math.max(0, Math.round(seconds * 1000));
  const two = (value: number) => String(value).padStart(2, "0");
  return `${two(Math.floor(ms / 3600000))}:${two(Math.floor(ms / 60000) % 60)}:${two(Math.floor(ms / 1000) % 60)}.${String(ms % 1000).padStart(3, "0")}`;
}

// 한 시간이 안 되면 시를 빼고 필요한 소수 자리까지만 짧게 표시합니다.
export function shortClock(seconds: number, digits = 3, hours = seconds >= 3600): string {
  const unit = 10 ** digits, full = clock(Math.round(seconds * unit) / unit);
  return (digits ? full.slice(0, full.length - 3 + digits) : full.slice(0, -4)).slice(hours ? 0 : 3);
}

// 캡처와 편집본의 시각은 오늘·어제와 날짜로 짧게 적습니다.
export function whenText(value: string, now = new Date()): string {
  const at = new Date(value), day = (date: Date) => new Date(date.getFullYear(), date.getMonth(), date.getDate()).getTime();
  const days = Math.round((day(now) - day(at)) / 86400000);
  const time = [at.getHours(), at.getMinutes()].map(item => String(item).padStart(2, "0")).join(":");
  const date = `${at.getFullYear() === now.getFullYear() ? "" : `${at.getFullYear()}년 `}${at.getMonth() + 1}월 ${at.getDate()}일`;
  return `${days === 0 ? "오늘" : days === 1 ? "어제" : date} ${time}`;
}

// 서버에서 반환된 문자나 파일명을 텍스트 노드로만 표시합니다.
export function node<K extends keyof HTMLElementTagNameMap>(tag: K, css = "", label?: string): HTMLElementTagNameMap[K] {
  const result = document.createElement(tag);
  if (css) result.className = css;
  if (label !== undefined) result.textContent = label;
  return result;
}

// 조작 가이드와 원본 캔버스의 교차 영역에 쓸 경계를 구합니다.
export function bounds(rects: Rect[]): Rect | null {
  if (!rects.length) return null;
  const x = Math.min(...rects.map(item => item.x));
  const y = Math.min(...rects.map(item => item.y));
  const right = Math.max(...rects.map(item => item.x + item.width));
  const bottom = Math.max(...rects.map(item => item.y + item.height));
  return { x, y, width: right - x, height: bottom - y };
}
