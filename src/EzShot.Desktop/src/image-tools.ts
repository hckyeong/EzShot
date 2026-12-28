import { icon } from "./editor-icons";
import type { IconName } from "./editor-icons";
import { rovingFocus, uiButton } from "./editor-ui";
import type { EditorMenu } from "./editor-ui";
import { shortcutLabel } from "./shortcuts";
import type { ShortcutTools } from "./shortcuts";

export type ImageTool = {
  id: string; title: string; groupId: string; description: string; showColor: boolean; showThickness: boolean; showFontSize: boolean;
};
// 도구 줄에 쓰는 짧은 이름과 속성 줄 끝의 안내는 카탈로그의 이름이나 설명으로 모자랄 때만 적습니다.
type Look = { icon: IconName; short?: string; hint?: string };

const key = (id: string): string => shortcutLabel("image", id);
const thickness = `${key("size.drag")} 굵기`;
const region = `${key("delete")} 삭제 · ${key("copy")} 복사 · ${key("transform")} 자유 변형`;
const looks: Readonly<Record<string, Look>> = {
  Select: { icon: "select", hint: "사진 위 항목을 누르면 속성이 여기에 나옵니다." },
  MarqueeSelection: { icon: "marquee", short: "영역", hint: `끌어서 영역 선택 · ${region}` },
  LassoSelection: { icon: "lasso", short: "올가미", hint: `자유롭게 영역 선택 · ${region}` },
  Pen: { icon: "pen", hint: `자유롭게 선을 그립니다 · ${thickness}` },
  Rectangle: { icon: "rectangle", hint: `Shift 정사각형 · Alt 가운데부터 · ${thickness}` },
  Ellipse: { icon: "ellipse", hint: `Shift 원 · Alt 가운데부터 · ${thickness}` },
  Line: { icon: "line", hint: `Shift 45° 단위 · Alt 가운데부터 · ${thickness}` },
  Arrow: { icon: "arrow", hint: `Shift 45° 단위 · Alt 가운데부터 · ${thickness}` },
  Text: { icon: "text", hint: "사진을 눌러 입력 · Enter 확정 · Shift+Enter 줄바꿈" },
  SpeechBalloon: { icon: "balloon", hint: "사진을 눌러 입력 · Enter 확정 · Shift+Enter 줄바꿈" },
  Image: { icon: "image", hint: "사진을 누르거나 단추로 넣을 이미지 파일을 고릅니다." },
  Emoji: { icon: "emoji", hint: "사진을 눌러 이모지를 넣습니다." },
  Cursor: { icon: "cursor", hint: "사진을 눌러 커서 모양을 넣습니다." },
  Step: { icon: "step", hint: "누를 때마다 번호가 하나씩 커집니다." },
  Highlight: { icon: "highlight", short: "강조", hint: "끌어서 강조할 영역을 정합니다." },
  Magnify: { icon: "magnify", hint: "끌어서 크게 볼 영역을 정합니다." },
  Spotlight: { icon: "spotlight", short: "어둡게", hint: "끌어서 밝게 남길 영역을 정합니다." },
  Pixelate: { icon: "mosaic", hint: "끌어서 가릴 영역을 정합니다." },
  Blur: { icon: "blur", hint: "끌어서 흐리게 할 영역을 정합니다." },
  Eraser: { icon: "eraser", hint: `끌어서 지웁니다 · ${key("size.drag")} 크기` },
  SmartEraser: { icon: "smartEraser", short: "스마트", hint: "지울 부분을 끌면 주변 배경에 맞춰 채웁니다." },
  Crop: { icon: "crop", hint: `끌어서 남길 영역을 정합니다. ${key("apply")} 적용` },
  CutOut: { icon: "cutOut", short: "구간 제거", hint: `끌어서 없앨 구간을 정합니다. ${key("apply")} 적용` },
  Rotate: { icon: "rotate" },
  Flip: { icon: "flip" },
  Resize: { icon: "resize", short: "크기" },
  CanvasSize: { icon: "canvas", short: "캔버스", hint: "숫자를 적거나 가장자리 손잡이를 바깥으로 끌어 넓힙니다." },
  AutoCrop: { icon: "autoCrop", short: "여백 제거" },
  Effects: { icon: "effects", short: "효과" },
  Background: { icon: "background" },
  Padding: { icon: "padding" },
  RoundedCorners: { icon: "corners", short: "모서리" },
  Shadow: { icon: "shadow" },
  BucketFill: { icon: "bucket", hint: `누른 곳과 비슷한 색을 채웁니다. Alt+클릭 · ${key("sample")} 색 찍기` },
};
// 비슷한 도구를 한 칸에 묶은 도구 줄의 순서이며 null은 구분선입니다.
const layout: readonly (readonly string[] | null)[] = [
  ["Select"], ["MarqueeSelection", "LassoSelection"], null,
  ["Pen"], ["Rectangle", "Ellipse", "Line"], ["Arrow"], ["Text", "SpeechBalloon", "Image", "Emoji", "Cursor"], ["Step"], null,
  ["Highlight", "Magnify", "Spotlight"], ["Pixelate", "Blur"], ["Eraser", "SmartEraser"], null,
  ["Crop", "CutOut", "Rotate", "Flip", "Resize", "CanvasSize", "AutoCrop"],
  ["Effects", "Background", "Padding", "RoundedCorners", "Shadow", "BucketFill"],
];

// 도구의 그림과 짧은 이름, 안내를 찾습니다. 없는 도구는 화면과 카탈로그가 어긋난 것이므로 바로 알립니다.
export function imageToolLook(tool: ImageTool): { icon: IconName; short: string; hint: string } {
  const look = looks[tool.id];
  if (!look) throw new Error(`도구 줄에 없는 이미지 도구입니다. ${tool.id}`);
  return { icon: look.icon, short: look.short ?? tool.title, hint: look.hint ?? tool.description };
}

type Slot = { tools: readonly ImageTool[]; tool: ImageTool; button: HTMLButtonElement; more?: HTMLButtonElement };

// 왼쪽 도구 줄입니다. 칸에는 묶음에서 마지막에 쓴 도구를 보이고 나머지는 옆으로 펼쳐 고릅니다.
export class ImageToolbar {
  private readonly slots: Slot[] = [];

  // 카탈로그의 모든 도구가 빠지거나 겹치지 않게 칸을 만듭니다.
  constructor(host: HTMLElement, tools: readonly ImageTool[], private readonly keys: ShortcutTools, private readonly menu: EditorMenu,
    private readonly select: (tool: string) => void) {
    const placed = layout.flatMap(ids => ids ?? []);
    if (placed.length !== tools.length || new Set(placed).size !== placed.length) throw new Error("도구 줄과 이미지 도구 목록이 다릅니다.");
    for (const ids of layout) {
      if (!ids) { const line = document.createElement("i"); line.className = "eu-divider"; host.append(line); continue; }
      host.append(this.slot(ids.map(id => {
        const tool = tools.find(item => item.id === id);
        if (!tool) throw new Error(`이미지 도구 목록에 없는 도구입니다. ${id}`);
        return tool;
      })));
    }
    rovingFocus(host, ".eu-tool");
  }

  // 도구를 고르면 그 칸의 도구를 바꾸고 고를 수 없는 동안에는 모두 끕니다.
  show(tool: string, disabled: boolean): void {
    for (const slot of this.slots) {
      const current = slot.tools.find(item => item.id === tool);
      if (current) slot.tool = current;
      const look = imageToolLook(slot.tool), { button, more } = slot;
      if (button.dataset.tool !== slot.tool.id) {
        button.dataset.tool = slot.tool.id;
        button.querySelector("svg")!.replaceWith(icon(look.icon));
        button.querySelector("span")!.textContent = look.short;
      }
      button.title = this.title(slot.tool);
      button.setAttribute("aria-label", slot.tool.title);
      button.setAttribute("aria-pressed", String(!!current));
      button.tabIndex = current ? 0 : -1;
      button.disabled = disabled;
      if (more) more.disabled = disabled;
    }
  }

  // 여러 도구가 든 칸은 켜진 도구를 다시 누르거나 오른쪽 단추로 눌러도 펼칩니다.
  private slot(tools: readonly ImageTool[]): HTMLElement {
    const tool = tools[0]!, look = imageToolLook(tool), holder = document.createElement("span");
    holder.className = "ie-slot"; holder.dataset.menuGroup = "";
    const button = uiButton({ label: look.short, icon: look.icon, css: "eu-tool", run: () => {
      if (slot.more && button.getAttribute("aria-pressed") === "true") this.expand(slot);
      else { this.menu.close(); this.select(slot.tool.id); }
    } });
    button.dataset.tool = tool.id;
    const slot: Slot = { tools, tool, button };
    holder.append(button);
    if (tools.length > 1) {
      slot.more = uiButton({ label: `${tools.map(item => item.title).join("·")} 펼치기`, icon: "caret", iconOnly: true, css: "ie-more", run: () => this.expand(slot) });
      slot.more.setAttribute("aria-haspopup", "menu");
      slot.more.setAttribute("aria-expanded", "false");
      slot.more.tabIndex = -1;
      holder.addEventListener("contextmenu", event => { event.preventDefault(); if (!button.disabled) this.expand(slot); });
      holder.append(slot.more);
    }
    this.slots.push(slot);
    return holder;
  }

  // 묶인 도구를 도구 줄 오른쪽에 펼치고 지금 도구와 단축키를 함께 보입니다.
  private expand(slot: Slot): void {
    const active = slot.button.getAttribute("aria-pressed") === "true";
    this.menu.toggle(slot.more!, slot.tools.map(tool => ({
      label: tool.title, icon: imageToolLook(tool).icon, key: this.keys.key(tool.id), checked: active && tool === slot.tool, run: () => this.select(tool.id)
    })), "side");
  }

  // 지금 바로 고를 수 있는 키가 있으면 도구 이름 뒤에 적습니다.
  private title(tool: ImageTool): string {
    const chord = this.keys.key(tool.id);
    return chord ? `${tool.title} (${chord})` : tool.title;
  }
}
