import { icon } from "./editor-icons";
import { rovingFocus, uiButton } from "./editor-ui";
import type { ImageParameter, ImageValue } from "./image-editor-controls";
import { ImageField } from "./image-fields";
import type { ImageFieldActions } from "./image-fields";
import { imageToolLook } from "./image-tools";
import type { ImageTool } from "./image-tools";
import { node } from "./video-types";

export type ImageEffect = { id: string; name: string; category: string; parameters: ImageParameter[] };
// 효과 탭이 편집 창에 부탁하는 일입니다. 배경·여백 같은 도구의 속성은 창이 기억하는 도구 설정을 그대로 씁니다.
export type ImageEffectActions = ImageFieldActions & {
  tool(id: string): void;
  preview(): void;
  parameters(tool: ImageTool): readonly ImageParameter[];
  option(parameter: ImageParameter): ImageValue;
  setOption(key: string, value: ImageValue): void;
  setFavorites(ids: string): void;
};

const all = "전체", starred = "즐겨찾기";

// 오른쪽 효과 탭입니다. 효과를 찾아 고르는 목록과 지금 고른 효과나 배경 도구의 설정을 보여 줍니다.
export class ImageEffects {
  private readonly browser: HTMLElement;
  private readonly kinds: HTMLElement;
  private readonly search: HTMLInputElement;
  private readonly chips: HTMLElement;
  private readonly list: HTMLElement;
  private readonly settings: HTMLElement;
  private readonly favorites: Set<string>;
  private fields: ImageField[] = [];
  private category = all;
  private tool?: ImageTool;
  private effect: ImageEffect | null = null;
  private values: Record<string, ImageValue> = {};
  private signature = "";

  // 고정된 틀에 종류·분류 단추와 전체 목록을 채웁니다.
  constructor(private readonly root: HTMLElement, tools: readonly ImageTool[], private readonly effects: readonly ImageEffect[],
    favorites: string, private readonly actions: ImageEffectActions) {
    this.browser = this.get(".ie-effect-browser");
    this.kinds = this.get(".ie-effect-kinds");
    this.search = this.get<HTMLInputElement>(".ie-search input");
    this.chips = this.get(".ie-chips");
    this.list = this.get(".ie-effect-list");
    this.settings = this.get(".ie-effect-settings");
    this.favorites = new Set(favorites.split(",").filter(id => effects.some(effect => effect.id === id)));
    for (const tool of tools) {
      const look = imageToolLook(tool);
      const button = uiButton({ label: look.short, title: tool.description, icon: look.icon, run: () => actions.tool(tool.id) });
      button.role = "radio"; button.dataset.kind = tool.id;
      this.kinds.append(button);
    }
    rovingFocus(this.kinds, "button", item => { actions.tool(item.dataset.kind!); item.focus({ preventScroll: true }); });
    this.search.addEventListener("input", () => { if (this.search.value.trim()) this.category = all; this.show(); });
    this.search.addEventListener("keydown", event => this.searchKey(event));
    rovingFocus(this.chips, "button", item => item.click());
    rovingFocus(this.list, ".ie-effect", item => { item.scrollIntoView({ block: "nearest" }); this.pick(item.dataset.effect!); });
    this.show();
  }

  // 목록에서 효과를 아직 고르지 않았으면 미리 보거나 적용할 것이 없습니다.
  get ready(): boolean { return !!this.effect || !!this.tool && this.tool.id !== "Effects"; }

  // 미리보기와 적용에 같은 효과와 값을 보냅니다. 배경 도구는 빈 이름으로 도구 설정을 쓰게 합니다.
  get request(): { id: string; values: Record<string, ImageValue> } { return { id: this.effect?.id ?? "", values: this.values }; }

  // 단축키로 색을 찍을 때 쓸 첫 색 칸입니다.
  get color(): ImageField | undefined { return this.fields.find(field => field.parameter.kind === "color"); }

  // 다른 도구나 문서로 넘어갈 때 고른 효과와 값을 비웁니다.
  reset(): void { this.effect = null; this.values = {}; }

  // 지금 도구에 맞는 설정을 보이고 바깥에서 바뀐 도구 설정만 다시 채웁니다.
  update(tool: ImageTool, busy: boolean): void {
    this.tool = tool;
    for (const button of this.kinds.querySelectorAll<HTMLButtonElement>("button")) {
      const on = button.dataset.kind === tool.id;
      button.setAttribute("aria-checked", String(on));
      button.tabIndex = on ? 0 : -1;
    }
    this.browser.hidden = tool.id !== "Effects";
    const signature = `${tool.id}:${this.effect?.id ?? ""}`;
    if (signature !== this.signature) { this.signature = signature; this.build(tool); this.mark(); }
    else if (!this.effect) for (const field of this.fields) field.show(this.actions.option(field.parameter));
    this.settings.hidden = !this.ready;
    this.root.classList.toggle("ie-chosen", !!this.effect);
    this.root.inert = busy;
  }

  // 효과를 고르면 기본값으로 바로 미리 보입니다. 단축키로 열면 Enter로 적용할 수 있게 적용 단추로 갑니다.
  pick(id: string | null, focus = false): void {
    if (!this.tool || id === this.effect?.id && !focus) return;
    if (id !== this.effect?.id) {
      this.reset();
      this.effect = this.effects.find(effect => effect.id === id) ?? null;
      this.update(this.tool, false);
      this.actions.preview();
    }
    if (!focus) return;
    if (!this.list.querySelector(`[data-effect="${id}"]`)) { this.search.value = ""; this.category = all; this.show(); }
    this.list.querySelector(".ie-effect[aria-pressed=true]")?.scrollIntoView({ block: "nearest" });
    this.get('[data-action="effect.apply"]').focus({ preventScroll: true });
  }

  // 탭 안에서 같은 이름의 요소만 찾습니다.
  private get<T extends HTMLElement = HTMLElement>(selector: string): T {
    const element = this.root.querySelector<T>(selector);
    if (!element) throw new Error("효과 탭의 화면 요소가 없습니다.");
    return element;
  }

  // 고른 효과나 배경 도구의 이름과 설명, 속성을 새로 만듭니다.
  private build(tool: ImageTool): void {
    const { effect } = this;
    this.get(".ie-effect-settings strong").textContent = effect?.name ?? tool.title;
    this.get(".ie-effect-settings p").textContent = effect ? effect.category : tool.description;
    this.fields = effect
      ? effect.parameters.map(item => new ImageField(item, item.value, next => { this.values[item.key] = next; this.actions.preview(); }, this.actions))
      : this.actions.parameters(tool).map(item => new ImageField(item, this.actions.option(item), next => this.actions.setOption(item.key, next), this.actions));
    const panel = this.get(".ie-effect-properties");
    panel.replaceChildren(...this.fields.map(field => field.element));
    panel.hidden = !this.fields.length;
    panel.scrollTop = 0;
  }

  // 검색어와 분류에 맞는 효과를 목록에 있던 순서대로 보입니다.
  private show(): void {
    const query = this.search.value.trim().toLocaleLowerCase();
    const found = this.effects.filter(effect => (this.category === all || (this.category === starred ? this.favorites.has(effect.id) : effect.category === this.category)) &&
      `${effect.name} ${effect.category}`.toLocaleLowerCase().includes(query));
    this.list.replaceChildren(...found.map(effect => this.row(effect)));
    if (!found.length) this.list.append(node("p", "ie-empty", query ? "이름이 맞는 효과가 없습니다." : "자주 쓰는 효과의 별을 누르면 여기에 모입니다."));
    this.showChips();
    this.mark();
  }

  // 분류 단추를 다시 만들고 초점이 있었으면 고른 분류로 돌려줍니다. 개수는 목록이 좁아지지 않게 설명에만 적습니다.
  private showChips(): void {
    const held = this.chips.contains(document.activeElement);
    const counts = new Map([[all, this.effects.length], [starred, this.favorites.size]]);
    for (const { category } of this.effects) counts.set(category, (counts.get(category) ?? 0) + 1);
    this.chips.replaceChildren(...[...counts].map(([name, count]) => {
      const button = node("button", "", name), on = name === this.category;
      button.type = "button"; button.role = "radio"; button.title = `효과 ${count}개`;
      button.setAttribute("aria-checked", String(on));
      button.tabIndex = on ? 0 : -1;
      button.addEventListener("click", () => { this.category = name; this.show(); this.list.scrollTop = 0; });
      return button;
    }));
    if (held) this.chips.querySelector<HTMLElement>("[aria-checked=true]")?.focus({ preventScroll: true });
  }

  // 이름을 누르면 고르고 별을 누르면 즐겨찾기만 바꿉니다.
  private row(effect: ImageEffect): HTMLElement {
    const row = node("div", "ie-effect-row"), name = node("button", "ie-effect", effect.name), star = node("button", "ie-star");
    row.role = "listitem";
    name.type = star.type = "button";
    name.dataset.effect = effect.id; name.title = effect.category;
    name.addEventListener("click", () => this.pick(effect.id));
    star.append(icon("star", 15));
    star.title = "즐겨찾기";
    star.setAttribute("aria-label", `${effect.name} 즐겨찾기`);
    star.setAttribute("aria-pressed", String(this.favorites.has(effect.id)));
    star.addEventListener("click", () => this.favor(effect, star));
    row.append(name, star);
    return row;
  }

  // 즐겨찾기를 저장하고 즐겨찾기 분류를 보는 중이면 빠진 효과를 바로 지웁니다.
  private favor(effect: ImageEffect, star: HTMLElement): void {
    const on = !this.favorites.delete(effect.id);
    if (on) this.favorites.add(effect.id);
    star.setAttribute("aria-pressed", String(on));
    this.actions.setFavorites([...this.favorites].join(","));
    if (this.category === starred) this.show(); else this.showChips();
  }

  // 고른 효과 하나만 눌린 상태로 두고 방향키로 들어갈 자리를 정합니다.
  private mark(): void {
    const names = [...this.list.querySelectorAll<HTMLElement>(".ie-effect")];
    const at = Math.max(0, names.findIndex(name => name.dataset.effect === this.effect?.id));
    for (const [index, name] of names.entries()) {
      name.setAttribute("aria-pressed", String(name.dataset.effect === this.effect?.id));
      name.tabIndex = index === at ? 0 : -1;
    }
  }

  // 검색 칸에서 바로 첫 결과를 고르거나 목록으로 내려가고 Esc는 적은 글자를 먼저 지웁니다.
  private searchKey(event: KeyboardEvent): void {
    if (event.isComposing) return;
    const first = this.list.querySelector<HTMLElement>(".ie-effect");
    if (event.key === "Escape" && this.search.value) { this.search.value = ""; this.show(); }
    else if (event.key === "Enter" && first) this.pick(first.dataset.effect!);
    else if (event.key === "ArrowDown" && first) first.focus();
    else return;
    event.preventDefault(); event.stopPropagation();
  }
}
