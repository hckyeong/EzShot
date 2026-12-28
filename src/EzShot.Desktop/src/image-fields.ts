import type { IconName } from "./editor-icons";
import { segmented, swatches, uiButton } from "./editor-ui";
import { imageNumber } from "./image-editor-controls";
import type { ImageParameter, ImageValue } from "./image-editor-controls";
import { shortcutTitle } from "./shortcuts";
import { node } from "./video-types";

// 속성 칸이 편집 창에 부탁하는 일입니다.
export type ImageFieldActions = {
  color(value: string, change: (value: string) => void): void;
  sample(change: (value: string) => void): void;
  file(folder: boolean): Promise<string | null>;
  fonts: Promise<readonly string[]>;
  interact(begin: boolean): void;
};

const colors: readonly (readonly [name: string, value: string])[] = [
  ["빨강", "#FFE5484D"], ["노랑", "#FFF5D90A"], ["초록", "#FF30A46C"], ["파랑", "#FF0090FF"], ["흰색", "#FFFFFFFF"], ["검정", "#FF000000"]
];
// 카탈로그 이름에 단위가 없는 도구 속성만 따로 적습니다.
const units: Readonly<Record<string, string>> = {
  thickness: "px", fontSize: "px", "Eraser.size": "px", "Emoji.size": "px", "Cursor.size": "px", "Magnify.scale": "배"
};
const choiceIcons: Readonly<Record<string, IconName>> = {
  왼쪽: "alignLeft", 가운데: "alignCenter", 오른쪽: "alignRight", "끝에 표시": "arrowEnd", "양쪽에 표시": "arrowBoth"
};

// 투명도가 앞에 오는 앱의 색을 투명도가 뒤에 오는 CSS 색으로 바꿉니다.
export function cssColor(argb: string): string { return argb.length === 9 ? "#" + argb.slice(3) + argb.slice(1, 3) : argb; }

// 카탈로그의 속성 하나를 알맞은 입력으로 만들고 바깥에서 값이 바뀐 때만 다시 그립니다.
export class ImageField {
  readonly element = node("div", "ie-field");
  private folded = false;
  private readonly name: string;
  private readonly unit: string;

  // 위쪽 속성 줄과 오른쪽 설정에 같은 입력을 쓰며 펼친 선택지는 room 픽셀 안에 들어갈 때만 씁니다.
  constructor(readonly parameter: ImageParameter, value: ImageValue, private readonly change: (value: ImageValue) => void,
    private readonly actions: ImageFieldActions, private readonly room = 200) {
    const [, name, unit] = /^(.*) \((.+)\)$/.exec(parameter.label) ?? [];
    this.name = name ?? parameter.label;
    this.unit = unit ?? units[parameter.key] ?? "";
    this.element.dataset.option = parameter.key;
    this.element.dataset.kind = parameter.kind;
    // 좁은 줄에서 이름을 감춰도 무엇인지 알 수 있게 합니다.
    if (parameter.kind !== "number" && parameter.kind !== "check") this.element.title = this.name;
    this.draw(value);
  }

  // 직접 적고 있는 칸은 그대로 두고 실행 취소나 다른 항목 선택으로 바뀐 값을 보입니다.
  show(value: ImageValue): void {
    const active = document.activeElement;
    const typing = active instanceof HTMLInputElement && active.type !== "checkbox" && this.element.contains(active);
    if (!typing && String(value) !== this.element.dataset.value) this.draw(value);
  }

  // 줄이 좁을 때는 펼친 선택지를 눌러서 여는 목록으로 바꿉니다.
  fold(folded: boolean): void {
    if (folded === this.folded) return;
    this.folded = folded;
    if (this.parameter.choices) this.draw(this.element.dataset.value!);
  }

  // 값을 이름과 단위까지 붙여 한 줄로 적습니다.
  describe(value: ImageValue): string { return `${this.name} ${value}${this.unit && " " + this.unit}`; }

  // 색을 받는 칸이면 이미지에서 찍은 색을 이 속성에 넣습니다.
  sample(): void { this.actions.sample(next => this.update(next)); }

  // 입력을 새로 만들고 초점이 안에 있었으면 같은 칸으로 돌려줍니다.
  private draw(value: ImageValue): void {
    const held = this.element.contains(document.activeElement);
    this.element.dataset.value = String(value);
    this.element.replaceChildren(...this.build(value));
    if (held) this.element.querySelector<HTMLElement>("[aria-checked=true], button, input, select")?.focus({ preventScroll: true });
  }

  // 실제로 달라진 값만 알리고 고른 색의 표시를 함께 바꿉니다.
  private update(next: ImageValue): void {
    if (String(next) === this.element.dataset.value) return;
    this.element.dataset.value = String(next);
    this.change(next);
    if (this.parameter.kind === "color") this.draw(next);
  }

  // 속성 종류에 맞는 입력을 이름과 함께 만듭니다.
  private build(value: ImageValue): HTMLElement[] {
    const label = node("span", "ie-label", this.name);
    switch (this.parameter.kind) {
      case "number": return [label, this.number(Number(value), next => this.update(next))];
      case "slider": return [label, ...this.slider(Number(value))];
      case "check": return [this.check(Boolean(value))];
      case "color": return [label, this.color(String(value))];
      case "choice": case "enum": return [label, this.choice(value)];
      case "file": return [label, this.file(String(value))];
      default: return [label, this.name === "글꼴" ? this.font(String(value)) : this.text(String(value))];
    }
  }

  // 숫자 칸은 누르면 직접 적고 끌면 값을 바꾸며 한 번 끈 변경은 편집 기록 하나로 묶습니다.
  private number(value: number, change: (value: number) => void): HTMLElement {
    const box = node("label", "eu-number");
    const input = imageNumber(this.parameter, value, change, begin => this.actions.interact(begin));
    input.setAttribute("aria-label", this.name);
    box.append(input);
    if (this.unit) box.append(node("i", "", this.unit));
    return box;
  }

  // 막대로 대략 맞추고 숫자로 정확히 적을 수 있게 두 입력의 값을 함께 바꿉니다.
  private slider(value: number): HTMLElement[] {
    const { min, max, step } = this.parameter;
    const range = node("input");
    range.type = "range"; range.min = String(min); range.max = String(max); range.step = String(step ?? 1);
    range.value = String(value); range.setAttribute("aria-label", this.name);
    const box = this.number(value, next => { range.value = String(next); this.update(next); });
    range.addEventListener("input", () => {
      box.querySelector("input")!.value = range.value;
      this.update(Number(range.value));
    });
    return [box, range];
  }

  // 켜고 끄는 값은 이름까지 누를 수 있게 합니다.
  private check(value: boolean): HTMLElement {
    const label = node("label", "ie-check"), input = node("input");
    input.type = "checkbox"; input.checked = value;
    input.addEventListener("change", () => this.update(input.checked));
    label.append(input, node("span", "", this.name));
    return label;
  }

  // 자주 쓰는 색과 직접 고르기, 이미지에서 찍기를 나란히 둡니다.
  private color(value: string): HTMLElement {
    const group = node("span", "ie-color");
    group.append(
      swatches({ label: this.name, value, colors, css: cssColor, change: next => this.update(next),
        custom: () => this.actions.color(this.element.dataset.value ?? value, next => this.update(next)) }),
      uiButton({ label: "이미지에서 색 찍기", title: shortcutTitle("image", "sample"), icon: "dropper", iconOnly: true, run: () => this.sample() }));
    return group;
  }

  // 선택지가 한 줄에 들어가면 바로 누르고 많거나 길면 펼쳐서 고릅니다.
  private choice(value: ImageValue): HTMLElement {
    const { kind, key, choices = [] } = this.parameter;
    const items = choices.map((label, index) => ({ value: kind === "enum" ? String(index) : label, label,
      icon: /\.(alignment|arrowhead)$/.test(key) ? choiceIcons[label] : undefined }));
    // 이름이나 번호로 받은 선택을 카탈로그의 값 형식으로 돌려줍니다.
    const pick = (next: string): void => this.update(kind === "enum" ? Number(next) : next);
    const width = choices.reduce((sum, text) => sum + 18 + [...text].reduce((size, letter) => size + (letter > "\u00ff" ? 13 : 7), 0), 4);
    if (items.every(item => item.icon) || !this.folded && width <= this.room) return segmented(this.name, items, String(value), pick);
    const select = node("select", "eu-select");
    select.setAttribute("aria-label", this.name);
    for (const item of items) select.add(new Option(item.label, item.value, false, item.value === String(value)));
    select.addEventListener("change", () => pick(select.value));
    return select;
  }

  // 설치된 글꼴을 목록으로 고르고 목록에 없는 지금 글꼴도 그대로 보입니다.
  private font(value: string): HTMLElement {
    const select = node("select", "eu-select ie-font");
    select.setAttribute("aria-label", this.name);
    // 글꼴 목록이 늦게 와도 그동안 고른 글꼴을 유지합니다.
    const fill = (names: readonly string[]): void => {
      const current = select.value || value;
      select.replaceChildren(...[...new Set(names.includes(current) ? names : [current, ...names])].map(name => new Option(name, name, false, name === current)));
    };
    fill([]);
    void this.actions.fonts.then(fill);
    select.addEventListener("change", () => this.update(select.value));
    return select;
  }

  // 글 속성은 적기를 끝낸 값만 보냅니다.
  private text(value: string): HTMLInputElement {
    const input = node("input", "ie-text");
    input.type = "text"; input.value = value; input.setAttribute("aria-label", this.name);
    input.addEventListener("change", () => this.update(input.value));
    return input;
  }

  // 파일이나 폴더 경로는 직접 적거나 찾아서 넣습니다.
  private file(value: string): HTMLElement {
    const group = node("span", "ie-file"), input = this.text(value), folder = !!this.parameter.folder;
    group.append(input, uiButton({ label: folder ? "폴더 찾기" : "파일 찾기", icon: "folder", iconOnly: true, css: "eu-filled", run: () => {
      void this.actions.file(folder).then(path => { if (path) { input.value = path; this.update(path); } });
    } }));
    return group;
  }
}
