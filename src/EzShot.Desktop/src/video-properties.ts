import { icon } from "./editor-icons";
import type { IconName } from "./editor-icons";
import { segmented, swatches, uiButton } from "./editor-ui";
import { imageTextKey } from "./image-editor-controls";
import { shortcutTitle } from "./shortcuts";
import { effectKind, effectNames, node, shortClock } from "./video-types";
import type { Clip, DrawTool, Effect, EffectKind, EffectStyle, VideoState } from "./video-types";
import type { VideoThumbnails } from "./video-thumbnails";

export type ColorProperty = "background" | "strokeColor" | "fillColor";
type Target = { state: VideoState; clips: Clip[]; effect?: Effect; style: EffectStyle; crop: boolean };
type Actions = {
  style(style: EffectStyle): void;
  color(property: ColorProperty, value: string): void;
  pick(property: ColorProperty): void;
  speed(value: number): void;
  leave(): void;
  fonts(): Promise<string[]>;
};
type NumberField = { label: string; unit?: string; style?: keyof EffectStyle; act?: string; min: number; max?: number; step?: number };

export const effectIcons: Record<EffectKind, IconName> = {
  Rectangle: "rectangle", Ellipse: "ellipse", Line: "line", Arrow: "arrow", Text: "text", Mosaic: "mosaic", Blur: "blur",
};
// 색은 프로젝트와 같은 #AARRGGBB이며 빨강은 도형의 기본 선색과 같습니다.
const colors = [
  ["빨강", "#FFFF453A"], ["노랑", "#FFF5D90A"], ["초록", "#FF30A46C"], ["파랑", "#FF0090FF"], ["흰색", "#FFFFFFFF"], ["검정", "#FF000000"],
] as const;
const transparent = "#00FFFFFF";
const rounded = (value: number): number => Math.round(value * 1000) / 1000;

// 고른 클립·효과·도구의 설정을 한 곳에 보이고 같은 대상이면 칸을 다시 만들지 않고 값만 맞춥니다.
export class VideoProperties {
  private readonly host: HTMLElement;
  private readonly thumbnails: VideoThumbnails;
  private readonly actions: Actions;
  private key = "";
  private updates: ((target: Target) => void)[] = [];

  // 값을 읽는 일만 맡고 실제 변경은 편집 창에 전달합니다.
  constructor(host: HTMLElement, thumbnails: VideoThumbnails, actions: Actions) {
    this.host = host; this.thumbnails = thumbnails; this.actions = actions;
  }

  // 대상이 바뀐 때만 내용을 새로 만들고 입력 중인 칸은 건드리지 않습니다.
  show(state: VideoState, tool: DrawTool, effect: Effect | undefined, style: EffectStyle, crop: boolean): void {
    const clips = state.sourceMode ? [] : state.clips.filter(clip => state.selection.clipIds.includes(clip.id));
    const target: Target = { state, clips, effect, style: effect?.style ?? style, crop };
    const key = state.sourceMode ? `source:${state.sourceAsset}` : effect ? `effect:${effect.id}` : tool ? `tool:${tool}` :
      clips.length ? `clips:${clips.map(clip => clip.id).join()}` : "canvas";
    if (key !== this.key) {
      const focused = this.host.contains(document.activeElement);
      this.key = key; this.updates = [];
      this.host.replaceChildren(...(state.sourceMode ? this.source(target) : effect || tool ? this.effect(effect ? effectKind(effect) : tool!, effect) :
        clips.length ? this.clips(target) : this.canvas()));
      this.host.scrollTop = 0;
      if (focused) this.actions.leave();
    }
    for (const update of this.updates) update(target);
  }

  // 원본을 보는 동안에는 바꿀 값이 없으므로 원본 정보만 보입니다.
  private source({ state }: Target): Node[] {
    const asset = state.assets.find(item => item.id === state.sourceAsset);
    if (!asset) return [this.head("film", "원본")];
    const fps = Math.round(asset.frameRateNumerator / asset.frameRateDenominator * 100) / 100;
    return [this.head("film", "원본"), this.scene(asset.id, asset.name, `${asset.width} × ${asset.height}`), node("hr"),
      this.row("프레임률", node("span", "", `${fps} fps`)), this.row("길이", node("span", "", shortClock(asset.duration))),
      this.row("소리", node("span", "", asset.hasAudio ? "있음" : "없음"))];
  }

  // 아무것도 고르지 않았을 때는 편집본 전체의 설정을 보입니다.
  private canvas(): Node[] {
    const size = uiButton({ label: "", css: "eu-filled", title: "캔버스 해상도 설정" }), rate = uiButton({ label: "", css: "eu-filled", title: "편집본 프레임률 설정" });
    size.dataset.act = "resolution"; rate.dataset.act = "project";
    this.updates.push(({ state }) => {
      size.disabled = !state.canvas.width;
      size.firstElementChild!.textContent = state.canvas.width ? `${state.canvas.width} × ${state.canvas.height}` : "빈 캔버스";
      rate.firstElementChild!.textContent = `${Math.round(state.settings.frameRateNumerator / state.settings.frameRateDenominator * 100) / 100} fps`;
    });
    return [this.head("canvas", "캔버스"), this.row("해상도", size), this.row("프레임률", rate),
      this.row("배경색", this.color("background", "배경색", target => target.state.backgroundColor)),
      node("p", "v-hint", "클립이나 효과를 누르면 그 속성이 여기에 나옵니다.")];
  }

  // 고른 클립의 배속·길이·화면 배치를 모으고 값이 서로 다르면 빈 칸에 알립니다.
  private clips({ state, clips }: Target): Node[] {
    const several = clips.length > 1, asset = state.assets.find(item => item.id === clips[0]!.assetId);
    const time = this.head("film", several ? `영상 클립 ${clips.length}개` : "영상 클립", target => several ? "" : this.range(target.clips[0]!));
    const speed = node("span", "v-inline");
    // 여러 클립의 값이 모두 같을 때만 하나의 값으로 보입니다.
    const common = (target: Target, read: (clip: Clip) => number): number | undefined => {
      const values = new Set(target.clips.map(clip => rounded(read(clip))));
      return values.size === 1 ? values.values().next().value : undefined;
    };
    speed.append(
      this.number({ label: "배속", unit: "×", act: "speed", min: .01, step: .1 }, target => common(target, clip => clip.playbackSpeed)),
      this.group(target => String(common(target, clip => clip.playbackSpeed) ?? ""), value => segmented("배속 고르기",
        [.5, 1, 2].map(item => ({ value: String(item), label: `${item}×` })), value, next => this.actions.speed(Number(next)))));
    const aspect = this.check("크기를 바꿀 때 비율 유지", target => {
      const primary = target.clips.find(clip => clip.id === target.state.selection.primary?.id) ?? target.clips[0];
      return target.state.placements.find(item => item.id === primary?.placementId)?.preserveAspect ?? target.state.preserveAspect ?? true;
    });
    aspect.querySelector("input")!.dataset.act = "aspect";
    const reset = uiButton({ label: "원본 크기", css: "eu-filled" }), crop = uiButton({ label: "영상 자르기", icon: "crop", css: "eu-filled" });
    reset.dataset.act = "resetPlacement"; crop.dataset.act = "crop";
    this.updates.push(target => crop.setAttribute("aria-pressed", String(target.crop)));
    const buttons = node("div", "v-inline");
    buttons.append(reset, crop);
    return [time, ...(several ? [] : [this.scene(clips[0]!.assetId, asset?.name ?? "원본 없음", asset ? `${asset.width} × ${asset.height}` : "")]), node("hr"),
      this.row("배속", speed),
      this.row("목표 길이", this.number({ label: "목표 길이 (초)", unit: "초", act: "duration", min: .01, step: .1 }, target => common(target, clip => clip.end - clip.start))),
      node("hr"), aspect, buttons];
  }

  // 종류마다 필요한 항목만 보이고 도구만 켰을 때는 새로 그릴 모양으로 표시합니다.
  private effect(kind: EffectKind, effect?: Effect): Node[] {
    const rows: Node[] = [this.head(effectIcons[kind], effectNames[kind], target => target.effect ? this.range(target.effect) : "새로 그릴 모양")];
    if (kind === "Text") {
      if (effect) rows.push(this.text());
      rows.push(this.row("글꼴", this.font()),
        this.row("크기", this.number({ label: "글자 크기", unit: "px", style: "fontSize", min: 1, max: 1000 }, target => target.style.fontSize ?? 32)),
        this.row("색", this.color("strokeColor", "글자색", target => target.style.strokeColor ?? colors[0][1])),
        this.row("정렬", this.group(target => target.style.textAlignment ?? "Left", value => segmented("텍스트 정렬", [
          { value: "Left", label: "왼쪽 정렬", icon: "alignLeft" }, { value: "Center", label: "가운데 정렬", icon: "alignCenter" },
          { value: "Right", label: "오른쪽 정렬", icon: "alignRight" }], value, next => this.actions.style({ textAlignment: next })))));
    } else if (kind === "Mosaic" || kind === "Blur") {
      rows.push(this.row("강도", this.number({ label: "강도", style: "strength", min: 1, max: 256 }, target => target.style.strength ?? 16)));
    } else {
      rows.push(this.row("선색", this.color("strokeColor", "선색", target => target.style.strokeColor ?? colors[0][1])));
      if (kind === "Rectangle" || kind === "Ellipse")
        rows.push(this.row("채움색", this.color("fillColor", "채움색", target => target.style.fillColor ?? transparent, transparent)));
      rows.push(this.row("선 굵기", this.number({ label: "선 굵기", unit: "px", style: "strokeWidth", min: 0, max: 1000 }, target => target.style.strokeWidth ?? 4)));
      if (kind === "Arrow") {
        const ends = node("span", "v-inline"), start = this.check("시작", target => target.style.arrowAtStart ?? false), end = this.check("끝", target => target.style.arrowAtEnd ?? true);
        for (const [item, style, label] of [[start, "arrowAtStart", "시작 화살표"], [end, "arrowAtEnd", "끝 화살표"]] as const) {
          const input = item.querySelector("input")!;
          input.dataset.style = style; input.setAttribute("aria-label", label);
        }
        ends.append(start, end);
        rows.push(this.row("화살표", ends));
      }
    }
    rows.push(this.row("불투명도", this.opacity()));
    return rows;
  }

  // 제목 오른쪽에는 시간 범위처럼 계속 바뀌는 짧은 정보만 둡니다.
  private head(image: IconName, title: string, note?: (target: Target) => string): HTMLElement {
    const head = node("h3"), small = node("small");
    head.append(icon(image), node("span", "", title), small);
    if (note) this.updates.push(target => { small.textContent = note(target); });
    return head;
  }

  // 시작과 끝을 0.1초 단위로 짧게 적습니다.
  private range(item: { start: number; end: number }): string { return `${shortClock(item.start, 1)} – ${shortClock(item.end, 1)}`; }

  // 원본 장면과 이름을 함께 보이고 장면은 받은 뒤에 채웁니다.
  private scene(id: string, name: string, size: string): HTMLElement {
    const box = node("div", "v-scene"), thumb = node("span", "v-thumb"), text = node("span");
    thumb.append(icon("film", 22));
    void this.thumbnails.load(id).then(url => {
      if (!url || !thumb.isConnected) return;
      const image = node("img");
      image.alt = ""; image.draggable = false; image.src = url;
      thumb.replaceChildren(image);
    });
    const title = node("strong", "", name);
    title.title = name;
    text.append(title, node("small", "", size));
    box.append(thumb, text);
    return box;
  }

  // 이름과 입력을 같은 간격의 한 줄로 놓습니다.
  private row(label: string, control: HTMLElement): HTMLElement {
    const row = node("div", "v-property");
    row.append(node("span", "", label), control);
    return row;
  }

  // 숫자 칸은 끌어서 바꿀 수 있고 서로 다른 값은 빈 칸에 안내합니다.
  private number(field: NumberField, read: (target: Target) => number | undefined): HTMLElement {
    const box = node("label", "eu-number"), input = node("input");
    input.type = "number"; input.min = String(field.min); input.step = String(field.step ?? 1);
    if (field.max !== undefined) input.max = String(field.max);
    if (field.style) input.dataset.style = field.style;
    if (field.act) input.dataset.act = field.act;
    input.setAttribute("aria-label", field.label);
    box.append(input);
    if (field.style && field.style !== "opacity") box.title = shortcutTitle("video", "size.drag");
    if (field.unit) box.append(node("i", "", field.unit));
    this.updates.push(target => {
      if (document.activeElement === input || input.classList.contains("v-dragging-number")) return;
      const value = read(target);
      input.placeholder = value === undefined ? "여러 값" : "";
      input.value = value === undefined ? "" : String(rounded(value));
    });
    return box;
  }

  // 단추 묶음은 값이 바뀌거나 방금 눌렀을 때만 다시 만들고 안에 있던 초점은 고른 단추로 돌려줍니다.
  private group(read: (target: Target) => string, make: (value: string) => HTMLElement): HTMLElement {
    const box = node("span", "v-group");
    let shown: string | undefined;
    box.addEventListener("click", () => { shown = undefined; }, { capture: true });
    this.updates.push(target => {
      const value = read(target);
      if (value === shown) return;
      const focused = box.contains(document.activeElement);
      shown = value;
      box.replaceChildren(make(value));
      if (focused) box.querySelector<HTMLElement>("[tabindex='0']")?.focus({ preventScroll: true });
    });
    return box;
  }

  // 자주 쓰는 색은 바로 바꾸고 나머지는 기존 색상 창에서 고릅니다.
  private color(property: ColorProperty, label: string, read: (target: Target) => string, none?: string): HTMLElement {
    return this.group(read, value => swatches({ label, value, colors, none, css: code => `#${code.slice(3)}${code.slice(1, 3)}`,
      change: next => this.actions.color(property, next), custom: () => this.actions.pick(property) }));
  }

  // 확인란과 이름을 한 번에 누를 수 있게 묶습니다.
  private check(label: string, read: (target: Target) => boolean): HTMLElement {
    const box = node("label", "v-check"), input = node("input");
    input.type = "checkbox";
    box.append(input, node("span", "", label));
    this.updates.push(target => { input.checked = read(target); });
    return box;
  }

  // 불투명도는 막대로 바로 보며 바꾸고 정확한 값은 숫자 칸에 적습니다.
  private opacity(): HTMLElement {
    const box = node("span", "v-opacity"), range = node("input");
    const number = this.number({ label: "불투명도", unit: "%", style: "opacity", min: 0, max: 100 }, target => (target.style.opacity ?? 1) * 100);
    const input = number.querySelector("input")!;
    range.type = "range"; range.min = "0"; range.max = "100"; range.step = "1"; range.dataset.style = "opacity";
    range.setAttribute("aria-label", "불투명도 막대");
    range.addEventListener("input", () => { input.value = range.value; });
    input.addEventListener("input", () => { if (Number.isFinite(input.valueAsNumber)) range.value = input.value; });
    this.updates.push(target => { if (document.activeElement !== range) range.value = String(Math.round((target.style.opacity ?? 1) * 100)); });
    box.append(range, number);
    return box;
  }

  // 글은 화면 위 입력과 같은 키로 확정하고 취소하면 처음 글로 돌아갑니다.
  private text(): HTMLElement {
    const area = node("textarea", "v-text");
    let before = "";
    area.dataset.style = "text"; area.rows = 3; area.spellcheck = false;
    area.title = "Enter: 확정 · Shift+Enter: 줄바꿈 · Esc: 취소";
    area.setAttribute("aria-label", "텍스트 내용");
    area.addEventListener("focus", () => { before = area.value; });
    area.addEventListener("keydown", event => {
      const command = imageTextKey(event.key, event.shiftKey, event.isComposing || event.keyCode === 229);
      if (!command) return;
      event.preventDefault(); event.stopPropagation();
      if (command === "cancel") area.value = before;
      this.actions.leave();
    });
    this.updates.push(target => { if (document.activeElement !== area) area.value = target.style.text ?? ""; });
    return area;
  }

  // 설치된 글꼴을 한 번만 받아 이름순으로 보이고 이 PC에 없는 글꼴도 지금 값으로 남깁니다.
  private font(): HTMLElement {
    const select = node("select", "eu-select");
    let names: string[] = [], current = "";
    select.dataset.style = "fontFamily"; select.setAttribute("aria-label", "글꼴");
    // 글꼴 목록과 지금 값이 바뀐 때만 항목을 다시 만듭니다.
    const fill = (): void => {
      const list = names.includes(current) ? names : [current, ...names];
      if (list.length !== select.options.length || list[0] !== select.options[0]?.value)
        select.replaceChildren(...list.map(name => new Option(name, name)));
      select.value = current;
    };
    this.updates.push(target => { current = target.style.fontFamily || "Noto Sans KR"; fill(); });
    void this.actions.fonts().then(list => { names = list; if (select.isConnected) fill(); });
    return select;
  }
}
