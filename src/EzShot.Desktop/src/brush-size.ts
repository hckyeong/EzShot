import { node } from "./video-types";

// 끈 거리만큼 굵기를 바꿉니다. 작은 값은 2픽셀에 1씩 세밀하게, 큰 값은 처음 값에 비례해 빠르게 움직입니다.
export function dragSize(start: number, distance: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, start + Math.trunc(distance * Math.max(.5, start / 50))));
}

// 오른쪽 단추로 끌기 시작하면 어디에서 놓아도 그 한 번은 브라우저 메뉴가 뜨지 않게 합니다.
export function muteContextMenu(signal: AbortSignal): void {
  const mute = (event: Event): void => event.preventDefault(), once = { capture: true, once: true, signal };
  window.addEventListener("contextmenu", mute, once);
  window.addEventListener("pointerdown", () => window.removeEventListener("contextmenu", mute, true), once);
}

// 선 굵기를 화면에 보이는 크기 그대로 원으로 그리고, 끌어서 바꾸는 동안에는 색을 채우고 값을 적습니다.
export class BrushPreview {
  readonly element = node("div", "eu-brush");
  private readonly circle = node("i");
  private readonly label = node("span");

  // 같은 값이 속성 칸에 있으므로 화면 낭독기에는 알리지 않습니다.
  constructor() {
    this.element.hidden = true;
    this.element.setAttribute("aria-hidden", "true");
    this.element.append(this.circle, this.label);
  }

  // x·y는 부모의 왼쪽 위에서 잰 원의 가운데이고 size는 지름입니다. 지름이 0이면 값만 적습니다.
  show(x: number, y: number, size: number, text = "", color = ""): void {
    const { element, circle, label } = this;
    element.hidden = false;
    element.style.left = `${x}px`; element.style.top = `${y}px`;
    circle.hidden = !size;
    circle.style.width = circle.style.height = `${size}px`;
    circle.style.background = color;
    label.hidden = !text;
    if (!text) return;
    label.textContent = text;
    // 원이 크면 원 안에 적고, 오른쪽에 자리가 없으면 왼쪽에 적습니다.
    const gap = Math.min(size / 2, 60) + 14, left = x + gap + label.offsetWidth > element.parentElement!.clientWidth;
    label.style.left = left ? "" : `${gap}px`;
    label.style.right = left ? `${gap}px` : "";
  }

  // 원과 값을 모두 감춥니다.
  hide(): void { this.element.hidden = true; }
}
