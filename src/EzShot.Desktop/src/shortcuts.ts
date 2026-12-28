// 두 편집 창의 단축키를 한 표에 모읍니다. 키 처리·버튼 설명·메뉴 표기·F1 목록이 모두 이 표만 읽습니다.
export type ShortcutWindow = "image" | "video";
// 초점 위치입니다. 캔버스와 목록 전용 항목을 먼저 찾고 없으면 창 전체 항목을 사용합니다.
export type ShortcutPlace = "canvas" | "list" | "window";
export type Shortcut = {
  readonly id: string;
  // "Ctrl+Shift+Z"처럼 적으며 첫 번째가 대표 키입니다.
  readonly keys: readonly string[];
  readonly label: string;
  readonly group: string;
  readonly place?: "canvas" | "list";
  // 누르고 있는 동안 계속 실행합니다.
  readonly repeat?: boolean;
  // 같은 글자로 고르는 도구 묶음입니다.
  readonly tools?: readonly string[];
  // 묶음에서 다음 도구를 고릅니다.
  readonly next?: boolean;
  // 목록에 키 대신 보여 줄 문구입니다. 마우스와 함께 쓰는 항목은 키 없이 이 문구만 둡니다.
  readonly show?: string;
};
export type ShortcutEvent = Pick<KeyboardEvent, "key" | "code" | "ctrlKey" | "shiftKey" | "altKey" | "metaKey">;

const crop = ["Crop", "CutOut"], shapes = ["Rectangle", "Ellipse", "Line"], texts = ["Text", "SpeechBalloon"];
const erasers = ["Eraser", "SmartEraser"], emphasis = ["Highlight", "Magnify", "Spotlight"], hiding = ["Pixelate", "Blur"];
const videoHiding = ["Mosaic", "Blur"];

const image: readonly Shortcut[] = [
  { id: "tool.select", keys: ["V"], label: "선택", group: "도구", tools: ["Select"] },
  { id: "tool.marquee", keys: ["M"], label: "사각형 선택", group: "도구", tools: ["MarqueeSelection"] },
  { id: "tool.lasso", keys: ["L"], label: "올가미 선택", group: "도구", tools: ["LassoSelection"] },
  { id: "tool.crop", keys: ["C"], label: "자르기 → 중간 구간 제거", group: "도구", tools: crop },
  { id: "tool.crop.next", keys: ["Shift+C"], label: "자르기 → 중간 구간 제거", group: "도구", tools: crop, next: true },
  { id: "tool.pen", keys: ["B", "P"], label: "펜", group: "도구", tools: ["Pen"] },
  { id: "tool.shape", keys: ["U"], label: "사각형 → 원형 → 직선", group: "도구", tools: shapes },
  { id: "tool.shape.next", keys: ["Shift+U"], label: "사각형 → 원형 → 직선", group: "도구", tools: shapes, next: true },
  { id: "tool.arrow", keys: ["A"], label: "화살표", group: "도구", tools: ["Arrow"] },
  { id: "tool.text", keys: ["T"], label: "텍스트 → 말풍선", group: "도구", tools: texts },
  { id: "tool.text.next", keys: ["Shift+T"], label: "텍스트 → 말풍선", group: "도구", tools: texts, next: true },
  { id: "tool.step", keys: ["N"], label: "번호", group: "도구", tools: ["Step"] },
  { id: "tool.emphasis", keys: ["O"], label: "영역 강조 → 확대 → 주변 어둡게", group: "도구", tools: emphasis },
  { id: "tool.emphasis.next", keys: ["Shift+O"], label: "영역 강조 → 확대 → 주변 어둡게", group: "도구", tools: emphasis, next: true },
  { id: "tool.hide", keys: ["R"], label: "모자이크 → 흐림", group: "도구", tools: hiding },
  { id: "tool.hide.next", keys: ["Shift+R"], label: "모자이크 → 흐림", group: "도구", tools: hiding, next: true },
  { id: "tool.eraser", keys: ["E"], label: "지우개 → 스마트 지우개", group: "도구", tools: erasers },
  { id: "tool.eraser.next", keys: ["Shift+E"], label: "지우개 → 스마트 지우개", group: "도구", tools: erasers, next: true },
  { id: "tool.fill", keys: ["G"], label: "채우기", group: "도구", tools: ["BucketFill"] },
  { id: "sample", keys: ["I"], label: "이미지에서 색 찍기", group: "도구" },

  { id: "undo", keys: ["Ctrl+Z"], label: "실행 취소", group: "편집", repeat: true },
  { id: "redo", keys: ["Ctrl+Y", "Ctrl+Shift+Z"], label: "다시 실행", group: "편집", repeat: true },
  { id: "duplicate", keys: ["Ctrl+J"], label: "선택한 개체 복제", group: "편집" },
  { id: "duplicate.drag", keys: [], show: "Alt+끌기", label: "개체를 복제하며 옮기기", group: "편집" },
  { id: "delete", keys: ["Delete", "Backspace"], label: "선택한 개체·영역 삭제", group: "편집", place: "canvas" },
  { id: "forward", keys: ["Ctrl+]"], label: "앞으로", group: "편집" },
  { id: "backward", keys: ["Ctrl+["], label: "뒤로", group: "편집" },
  { id: "front", keys: ["Ctrl+Shift+]"], label: "맨 앞으로", group: "편집" },
  { id: "back", keys: ["Ctrl+Shift+["], label: "맨 뒤로", group: "편집" },
  { id: "nudge", keys: ["←", "→", "↑", "↓"], show: "방향키", label: "선택한 항목 1px 이동", group: "편집", place: "canvas", repeat: true },
  { id: "nudge.far", keys: ["Shift+←", "Shift+→", "Shift+↑", "Shift+↓"], show: "Shift+방향키", label: "선택한 항목 10px 이동", group: "편집", place: "canvas", repeat: true },
  { id: "size.up", keys: ["]"], label: "굵기·크기 늘리기", group: "편집", repeat: true },
  { id: "size.down", keys: ["["], label: "굵기·크기 줄이기", group: "편집", repeat: true },
  { id: "size.drag", keys: [], show: "Alt+우클릭 끌기", label: "굵기·크기 조절", group: "편집" },

  { id: "selectAll", keys: ["Ctrl+A"], label: "캔버스 전체 영역 선택", group: "영역 선택", place: "canvas" },
  { id: "deselect", keys: ["Ctrl+D"], label: "선택 해제", group: "영역 선택" },
  { id: "transform", keys: ["Ctrl+T"], label: "선택 영역 자유 변형", group: "영역 선택" },
  { id: "apply", keys: ["Enter"], label: "변형·자르기·효과 적용", group: "영역 선택", place: "canvas" },
  { id: "cancel", keys: ["Esc"], label: "취소 · 선택 도구로 돌아가기 · 창 닫기", group: "영역 선택" },

  { id: "copy", keys: ["Ctrl+C"], label: "복사", group: "파일", place: "canvas" },
  { id: "copyAll", keys: ["Ctrl+Shift+C"], label: "전체 이미지 복사", group: "파일", place: "canvas" },
  { id: "paste", keys: ["Ctrl+V"], label: "붙여넣기", group: "파일" },
  { id: "save", keys: ["Ctrl+S"], label: "현재 이미지 저장", group: "파일", place: "canvas" },
  { id: "blank", keys: ["Ctrl+N"], label: "빈 캔버스", group: "파일" },
  { id: "resize", keys: ["Ctrl+Alt+I"], label: "크기 조절", group: "파일" },
  { id: "canvasSize", keys: ["Ctrl+Alt+C"], label: "캔버스 크기", group: "파일" },
  { id: "close", keys: ["Ctrl+W"], label: "창 닫기", group: "파일" },
  { id: "help", keys: ["F1"], label: "단축키 목록", group: "파일" },

  { id: "fit", keys: ["Ctrl+0"], label: "화면 맞춤", group: "화면" },
  { id: "actual", keys: ["Ctrl+1"], label: "실제 크기", group: "화면" },
  { id: "zoomIn", keys: ["Ctrl+="], label: "확대", group: "화면", repeat: true },
  { id: "zoomOut", keys: ["Ctrl+-"], label: "축소", group: "화면", repeat: true },
  { id: "zoom.wheel", keys: [], show: "휠", label: "포인터 위치를 기준으로 확대·축소", group: "화면" },
  { id: "pan", keys: [], show: "Space+끌기", label: "화면 이동", group: "화면" },

  { id: "effect.levels", keys: ["Ctrl+L"], label: "레벨 열기", group: "효과" },
  { id: "effect.hue", keys: ["Ctrl+U"], label: "색상 열기", group: "효과" },
  { id: "effect.balance", keys: ["Ctrl+B"], label: "색상 균형 열기", group: "효과" },
  { id: "effect.invert", keys: ["Ctrl+I"], label: "색상 반전 열기", group: "효과" },
  { id: "effect.grayscale", keys: ["Ctrl+Shift+U"], label: "회색조 열기", group: "효과" },

  { id: "list.open", keys: ["Enter", "Space"], label: "캡처 열기", group: "최근 캡처", place: "list" },
  { id: "list.all", keys: ["Ctrl+A"], label: "모두 고르기", group: "최근 캡처", place: "list" },
  { id: "list.copy", keys: ["Ctrl+C"], label: "고른 캡처 복사", group: "최근 캡처", place: "list" },
  { id: "list.save", keys: ["Ctrl+S"], label: "고른 캡처 저장", group: "최근 캡처", place: "list" },
  { id: "list.delete", keys: ["Delete", "Backspace"], label: "고른 캡처 삭제", group: "최근 캡처", place: "list" },
];

const video: readonly Shortcut[] = [
  { id: "tool.select", keys: ["V"], label: "선택", group: "도구" },
  { id: "tool.cut", keys: ["C"], label: "컷", group: "도구" },
  { id: "snap", keys: ["S"], label: "스냅 켜기·끄기", group: "도구" },
  { id: "tool.text", keys: ["T"], label: "텍스트", group: "도구", tools: ["Text"] },
  { id: "tool.shape", keys: ["U"], label: "사각형 → 원 → 직선", group: "도구", tools: shapes },
  { id: "tool.shape.next", keys: ["Shift+U"], label: "사각형 → 원 → 직선", group: "도구", tools: shapes, next: true },
  { id: "tool.arrow", keys: ["A"], label: "화살표", group: "도구", tools: ["Arrow"] },
  { id: "tool.hide", keys: ["R"], label: "모자이크 → 흐림", group: "도구", tools: videoHiding },
  { id: "tool.hide.next", keys: ["Shift+R"], label: "모자이크 → 흐림", group: "도구", tools: videoHiding, next: true },
  { id: "cancel", keys: ["Esc"], label: "도구·끌기 취소", group: "도구" },

  { id: "play", keys: ["Space"], label: "재생·일시정지", group: "재생" },
  { id: "play.back", keys: ["J"], label: "뒤로 재생 (다시 누르면 2배, 4배)", group: "재생" },
  { id: "play.stop", keys: ["K"], label: "정지", group: "재생" },
  { id: "play.forward", keys: ["L"], label: "재생 (다시 누르면 2배, 4배)", group: "재생" },
  { id: "frame.prev", keys: ["←"], label: "1프레임 뒤로", group: "재생", repeat: true },
  { id: "frame.next", keys: ["→"], label: "1프레임 앞으로", group: "재생", repeat: true },
  { id: "frame.prev.far", keys: ["Shift+←"], label: "5프레임 뒤로", group: "재생", repeat: true },
  { id: "frame.next.far", keys: ["Shift+→"], label: "5프레임 앞으로", group: "재생", repeat: true },
  { id: "edit.prev", keys: ["↑"], label: "이전 편집 지점", group: "재생", repeat: true },
  { id: "edit.next", keys: ["↓"], label: "다음 편집 지점", group: "재생", repeat: true },
  { id: "start", keys: ["Home"], label: "처음으로", group: "재생" },
  { id: "end", keys: ["End"], label: "끝으로", group: "재생" },

  { id: "selectClip", keys: ["D"], label: "재생 위치의 클립 선택", group: "편집" },
  { id: "selectAll", keys: ["Ctrl+A"], label: "모두 선택", group: "편집" },
  { id: "split", keys: ["Ctrl+K"], label: "재생 위치에서 나누기", group: "편집" },
  { id: "splitAll", keys: ["Ctrl+Shift+K"], label: "모든 트랙 나누기", group: "편집" },
  { id: "trim.start", keys: ["Q"], label: "재생 위치까지 앞을 잘라 내고 당기기", group: "편집" },
  { id: "trim.end", keys: ["W"], label: "재생 위치부터 뒤를 잘라 내고 당기기", group: "편집" },
  { id: "delete", keys: ["Delete", "Backspace"], label: "삭제", group: "편집" },
  { id: "rippleDelete", keys: ["Shift+Delete"], label: "삭제하고 뒤를 당기기", group: "편집" },
  { id: "shift.prev", keys: ["Alt+←"], label: "선택한 항목 1프레임 앞당기기", group: "편집", repeat: true },
  { id: "shift.next", keys: ["Alt+→"], label: "선택한 항목 1프레임 늦추기", group: "편집", repeat: true },
  { id: "shift.prev.far", keys: ["Alt+Shift+←"], label: "선택한 항목 5프레임 앞당기기", group: "편집", repeat: true },
  { id: "shift.next.far", keys: ["Alt+Shift+→"], label: "선택한 항목 5프레임 늦추기", group: "편집", repeat: true },
  { id: "speed", keys: ["Ctrl+R"], label: "배속 입력", group: "편집" },
  { id: "copy", keys: ["Ctrl+C"], label: "복사", group: "편집" },
  { id: "cut", keys: ["Ctrl+X"], label: "잘라내기", group: "편집" },
  { id: "paste", keys: ["Ctrl+V"], label: "붙여넣기", group: "편집" },
  { id: "undo", keys: ["Ctrl+Z"], label: "실행 취소", group: "편집", repeat: true },
  { id: "redo", keys: ["Ctrl+Y", "Ctrl+Shift+Z"], label: "다시 실행", group: "편집", repeat: true },

  { id: "nudge", keys: ["←", "→", "↑", "↓"], show: "방향키", label: "선택한 항목 1px 이동", group: "캔버스", place: "canvas", repeat: true },
  { id: "nudge.far", keys: ["Shift+←", "Shift+→", "Shift+↑", "Shift+↓"], show: "Shift+방향키", label: "선택한 항목 10px 이동", group: "캔버스", place: "canvas", repeat: true },
  { id: "canvas.all", keys: ["Ctrl+A"], label: "보이는 영상 모두 선택", group: "캔버스", place: "canvas" },
  { id: "view.wheel", keys: [], show: "Ctrl+휠", label: "화면 확대·축소", group: "캔버스" },
  { id: "size.drag", keys: [], show: "Alt+우클릭 끌기", label: "선 굵기·글자 크기·강도 조절", group: "캔버스" },

  { id: "time.in", keys: ["="], label: "시간 눈금 확대", group: "타임라인", repeat: true },
  { id: "time.out", keys: ["-"], label: "시간 눈금 축소", group: "타임라인", repeat: true },
  { id: "time.fit", keys: ["\\"], label: "전체 길이에 맞추기", group: "타임라인" },
  { id: "time.wheel", keys: [], show: "Ctrl+휠", label: "포인터 위치를 기준으로 시간 확대·축소", group: "타임라인" },

  { id: "import", keys: ["Ctrl+I"], label: "영상 가져오기", group: "파일" },
  { id: "export", keys: ["Ctrl+M"], label: "내보내기", group: "파일" },
  { id: "projects", keys: ["Ctrl+O"], label: "이전 편집본 열기", group: "파일" },
  { id: "new", keys: ["Ctrl+Alt+N"], label: "새 편집", group: "파일" },
  { id: "close", keys: ["Ctrl+W"], label: "창 닫기", group: "파일" },
  { id: "help", keys: ["F1"], label: "단축키 목록", group: "파일" },

  { id: "list.all", keys: ["Ctrl+A"], label: "모두 고르기", group: "영상 목록", place: "list" },
  { id: "list.delete", keys: ["Delete", "Backspace"], label: "고른 영상 삭제", group: "영상 목록", place: "list" },
];

export const shortcuts: Readonly<Record<ShortcutWindow, readonly Shortcut[]>> = { image, video };

const names: Record<string, string> = {
  " ": "Space", Spacebar: "Space", Escape: "Esc", Esc: "Esc", Enter: "Enter", Delete: "Delete", Del: "Delete", Backspace: "Backspace",
  Home: "Home", End: "End", ArrowLeft: "←", ArrowRight: "→", ArrowUp: "↑", ArrowDown: "↓", F1: "F1"
};
const positions: Record<string, string> = {
  Space: "Space", BracketLeft: "[", BracketRight: "]", Equal: "=", NumpadAdd: "=", Minus: "-", NumpadSubtract: "-", Backslash: "\\"
};

// 입력된 글자가 영문이 아니면 자판 위치로 읽어 한글 입력 상태에서도 같은 키로 처리합니다.
export function shortcutKey(event: Pick<ShortcutEvent, "key" | "code">): string {
  if (names[event.key]) return names[event.key]!;
  if (/^[a-z]$/i.test(event.key)) return event.key.toUpperCase();
  if (/^Key[A-Z]$/.test(event.code)) return event.code.slice(3);
  if (/^(Digit|Numpad)\d$/.test(event.code)) return event.code.slice(-1);
  return positions[event.code] ?? event.key;
}

// 누른 보조키를 정해진 순서로 붙여 표의 표기와 그대로 비교합니다.
export function shortcutChord(event: ShortcutEvent): string {
  return (event.ctrlKey ? "Ctrl+" : "") + (event.altKey ? "Alt+" : "") + (event.shiftKey ? "Shift+" : "") + shortcutKey(event);
}

// 글자나 숫자를 받는 칸과 열린 대화상자에서는 편집 단축키를 실행하지 않습니다.
export function shortcutInput(target: unknown): boolean {
  const element = target as { closest?: (selector: string) => unknown } | null | undefined;
  return typeof element?.closest === "function" && !!element.closest(
    "textarea, select, [contenteditable='true'], dialog[open], input:not([type='checkbox'], [type='radio'], [type='range'], [type='color'], [type='button'])"
  );
}

// 막대와 확인란은 자신이 쓰는 키만 직접 처리하고 나머지 단축키는 그대로 받습니다.
function controlKey(target: unknown, event: ShortcutEvent): boolean {
  const element = target as { matches?: (selector: string) => boolean } | null | undefined;
  if (typeof element?.matches !== "function" || event.ctrlKey || event.altKey) return false;
  const key = shortcutKey(event);
  return element.matches("input[type='range']") && ["←", "→", "↑", "↓", "Home", "End"].includes(key) ||
    element.matches("input[type='checkbox'], input[type='radio']") && key === "Space";
}

// 초점 위치에 맞는 항목을 먼저, 창 전체 항목을 다음 순서로 찾습니다.
export function findShortcuts(window: ShortcutWindow, event: ShortcutEvent, place: ShortcutPlace): Shortcut[] {
  if (event.metaKey) return [];
  const chord = shortcutChord(event);
  const matches = shortcuts[window].filter(item => item.keys.includes(chord));
  return [...matches.filter(item => item.place === place), ...matches.filter(item => !item.place)];
}

// 눌린 키의 동작을 한 번만 실행합니다. 실행 함수가 false를 돌려주면 다음 범위의 항목으로 넘깁니다.
export function runShortcut(
  window: ShortcutWindow, event: KeyboardEvent, place: ShortcutPlace, run: (shortcut: Shortcut) => boolean | void
): boolean {
  if (event.defaultPrevented || event.isComposing || shortcutInput(event.target) || controlKey(event.target, event)) return false;
  for (const shortcut of findShortcuts(window, event, place)) {
    if (!(event.repeat && !shortcut.repeat) && run(shortcut) === false) continue;
    event.preventDefault();
    return true;
  }
  return false;
}

// 표에 있는 항목을 찾습니다. 없는 이름은 화면과 표가 어긋난 것이므로 바로 알립니다.
export function shortcutById(window: ShortcutWindow, id: string): Shortcut {
  const found = shortcuts[window].find(item => item.id === id);
  if (!found) throw new Error(`단축키 표에 없는 동작입니다. ${id}`);
  return found;
}

// 버튼과 메뉴에 표시할 대표 키를 돌려줍니다.
export function shortcutLabel(window: ShortcutWindow, id: string): string {
  const found = shortcutById(window, id);
  return found.show ?? found.keys[0] ?? "";
}

// 버튼 설명에 표시 이름과 대표 키를 함께 적습니다.
export function shortcutTitle(window: ShortcutWindow, id: string, text = shortcutById(window, id).label): string {
  const key = shortcutLabel(window, id);
  return key ? `${text} (${key})` : text;
}

// 묶음마다 마지막에 쓴 도구를 기억해 글자와 Shift+글자의 결과를 정합니다.
export class ShortcutTools {
  private readonly window: ShortcutWindow;
  private readonly last = new Map<readonly string[], string>();

  // 창에 맞는 도구 묶음을 사용합니다.
  constructor(window: ShortcutWindow) { this.window = window; }

  // 버튼으로 고른 도구도 묶음의 마지막 도구로 기억합니다.
  use(tool: string): void {
    const tools = this.tools(tool);
    if (tools) this.last.set(tools, tool);
  }

  // 글자는 마지막에 쓴 도구를, Shift+글자는 그다음 도구를 고릅니다.
  pick(shortcut: Shortcut): string {
    const tools = shortcut.tools;
    if (!tools?.length) throw new Error(`도구 단축키가 아닙니다. ${shortcut.id}`);
    const current = this.current(tools);
    const tool = shortcut.next ? tools[(tools.indexOf(current) + 1) % tools.length]! : current;
    this.last.set(tools, tool);
    return tool;
  }

  // 지금 이 도구를 고르는 키를 알려 줍니다. 한 번에 고를 수 없는 도구는 빈 값입니다.
  key(tool: string): string {
    const tools = this.tools(tool);
    if (!tools) return "";
    const current = this.current(tools);
    const next = tools[(tools.indexOf(current) + 1) % tools.length];
    const found = shortcuts[this.window].find(item => item.tools === tools && !!item.next === (tool !== current));
    return tool === current || tool === next ? found?.keys[0] ?? "" : "";
  }

  // 묶음에서 마지막에 쓴 도구를 찾고 처음에는 첫 도구를 사용합니다.
  current(tools: readonly string[]): string { return this.last.get(tools) ?? tools[0]!; }

  // 도구가 들어 있는 묶음을 찾습니다.
  private tools(tool: string): readonly string[] | undefined {
    return shortcuts[this.window].find(item => item.tools?.includes(tool))?.tools;
  }
}
