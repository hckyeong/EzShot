export type ImagePoint = { x: number; y: number };
export type ImageBox = ImagePoint & { width: number; height: number };
export type ImageParameter = {
  key: string; label: string; kind: "number" | "slider" | "check" | "choice" | "enum" | "color" | "text" | "file";
  value: ImageValue; min?: number; max?: number; step?: number; choices?: string[]; folder?: boolean;
};
export type ImageValue = string | number | boolean;
export type DragOrigin = { x: number; y: number; value: number; axis: "x" | "y" | null };

const threshold = 6;

// 처음 6 DIP를 넘은 축을 고정하고 기존 숫자 입력의 단계로 환산합니다.
export function dragImageNumber(origin: DragOrigin, x: number, y: number, min: number, max: number, step: number): number | null {
  const dx = x - origin.x;
  const dy = origin.y - y;
  if (!origin.axis) {
    if (Math.max(Math.abs(dx), Math.abs(dy)) < threshold) return null;
    origin.axis = Math.abs(dx) >= Math.abs(dy) ? "x" : "y";
  }
  const count = Math.trunc((origin.axis === "x" ? dx : dy) / threshold);
  return Math.min(max, Math.max(min, Number((origin.value + count * step).toPrecision(12))));
}

// 클릭으로 직접 편집하고 궤적이 임계값을 넘을 때만 숨은 숫자 드래그를 시작합니다.
export function imageNumber(
  parameter: ImageParameter, value: number, change: (value: number) => void, interaction: (begin: boolean) => void
): HTMLInputElement {
  const input = document.createElement("input");
  input.type = "text";
  input.inputMode = "decimal";
  input.className = "ie-number";
  input.value = String(value);
  input.setAttribute("aria-label", parameter.label);
  const min = parameter.min ?? 0;
  const max = parameter.max ?? 32768;
  const step = parameter.step ?? 1;
  let drag: DragOrigin | null = null;
  let pointer = -1;
  let oldValue = value;
  let committed = value;
  let editing = false;

  // 직접 입력과 드래그가 같은 유한 범위 값만 게시합니다.
  const set = (next: number): void => {
    const bounded = Math.max(min, Math.min(max, next));
    input.value = String(bounded);
    if (bounded !== committed) {
      committed = bounded;
      change(bounded);
    }
  };

  // 수치 편집의 처음과 끝을 ShareX 편집 이력에 한 번씩 전달합니다.
  const begin = (): void => { if (!editing) { editing = true; interaction(true); } };
  const end = (): void => { if (editing) { editing = false; interaction(false); } };

  // 포인터를 놓거나 취소하면 임시 이벤트 구독을 제거합니다.
  const finish = (cancel = false): void => {
    if (!drag) return;
    const active = drag.axis !== null;
    const id = pointer;
    drag = null;
    pointer = -1;
    window.removeEventListener("pointermove", move, true);
    window.removeEventListener("pointerup", release, true);
    window.removeEventListener("pointercancel", cancelPointer, true);
    window.removeEventListener("keydown", cancelKey, true);
    if (input.hasPointerCapture(id)) input.releasePointerCapture(id);
    if (active) {
      if (cancel) set(oldValue);
      input.classList.remove("ie-dragging");
      end();
    }
  };

  // 스핀 버튼을 표시하지 않고 선택 방향에 따라 드래그 증감을 반영합니다.
  const move = (event: PointerEvent): void => {
    if (!drag || pointer !== event.pointerId) return;
    const wasActive = drag.axis !== null;
    const next = dragImageNumber(drag, event.clientX, event.clientY, min, max, step);
    if (next === null) return;
    if (!wasActive) {
      begin();
      input.classList.add("ie-dragging");
      try { input.setPointerCapture(event.pointerId); } catch { /* 포인터가 이미 놓였으면 원래 종료 이벤트를 사용합니다. */ }
    }
    event.preventDefault();
    set(next);
  };

  // 일반 클릭은 텍스트 커서에 맡기며 실제 드래그만 확정합니다.
  const release = (event: PointerEvent): void => { if (event.pointerId === pointer) finish(); };
  const cancelPointer = (event: PointerEvent): void => { if (event.pointerId === pointer) finish(true); };

  // 드래그 중 Escape는 초기 수치 복원에만 사용합니다.
  const cancelKey = (event: KeyboardEvent): void => {
    if (event.key !== "Escape" || !drag?.axis) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    finish(true);
  };

  // 현재 필드의 수치만 드래그 시작점으로 보관합니다.
  input.addEventListener("pointerdown", event => {
    if (event.button !== 0) return;
    committed = Number(input.value);
    if (!Number.isFinite(committed)) committed = value;
    oldValue = committed;
    pointer = event.pointerId;
    drag = { x: event.clientX, y: event.clientY, value: committed, axis: null };
    window.addEventListener("pointermove", move, true);
    window.addEventListener("pointerup", release, true);
    window.addEventListener("pointercancel", cancelPointer, true);
    window.addEventListener("keydown", cancelKey, true);
  });

  // 키보드에서 Enter는 직접 값을 적용하고 화살표는 원래 단계를 사용합니다.
  input.addEventListener("keydown", event => {
    if (event.isComposing) return;
    if (event.key === "ArrowUp" || event.key === "ArrowDown") {
      event.preventDefault();
      begin();
      const start = Number(input.value);
      set((Number.isFinite(start) ? start : committed) + (event.key === "ArrowUp" ? step : -step));
    } else if (event.key === "Enter") input.blur();
    else if (event.key === "Escape") {
      event.stopPropagation();
      input.value = String(committed);
      input.blur();
    }
  });

  // 편집기를 떠날 때 숫자 하나만 확정하고 빈 입력은 마지막 값으로 복구합니다.
  input.addEventListener("blur", () => {
    if (drag?.axis) return;
    const text = input.value.trim();
    const next = Number(text);
    if (text && Number.isFinite(next)) {
      if (next !== committed) begin();
      set(next);
    } else input.value = String(committed);
    end();
  });
  return input;
}

// 단축키와 편집기의 일반 텍스트·색 입력을 교차 적용하지 않습니다.
export function imageEditorInput(target: EventTarget | null): boolean {
  return target instanceof HTMLElement && !!target.closest("input, textarea, select, [contenteditable=true]");
}

// IME 조합과 줄바꿈은 브라우저 텍스트 입력기에 그대로 맡깁니다.
export function imageTextKey(key: string, shift: boolean, composing: boolean): "apply" | "cancel" | null {
  if (composing) return null;
  if (key === "Escape") return "cancel";
  return key === "Enter" && !shift ? "apply" : null;
}

// 영역·채우기·지우개 단축키를 고정된 이미지 도구 식별자로 변환합니다.
export function imageToolKey(key: string): string | null {
  switch (key.toLowerCase()) {
    case "m": return "MarqueeSelection";
    case "l": return "LassoSelection";
    case "g": return "BucketFill";
    case "e": return "Eraser";
    default: return null;
  }
}
