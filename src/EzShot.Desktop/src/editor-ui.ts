import "./editor-ui.css";
import { icon } from "./editor-icons";
import type { IconName } from "./editor-icons";

export type MenuItem = {
  label: string; run: () => void; icon?: IconName; key?: string; checked?: boolean; disabled?: boolean; danger?: boolean;
} | null;
export type Choice = { value: string; label: string; icon?: IconName };

// 버튼의 이름과 설명을 함께 정하고 아이콘만 있는 버튼도 화면 낭독기에 같은 이름을 알립니다.
export function uiButton(
  options: { label: string; title?: string; icon?: IconName; css?: string; iconOnly?: boolean; run?: () => void }
): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = `eu-button ${options.iconOnly ? "eu-icon-button " : ""}${options.css ?? ""}`.trim();
  if (options.icon) button.append(icon(options.icon));
  if (options.iconOnly) button.setAttribute("aria-label", options.label);
  else {
    const label = document.createElement("span");
    label.textContent = options.label; button.append(label);
  }
  button.title = options.title ?? (options.iconOnly ? options.label : "");
  if (options.run) button.addEventListener("click", options.run);
  return button;
}

// 안내와 오류를 한 줄로 보이고 다 들어가지 않으면 eu-open을 지울 때까지 펼쳐 둡니다.
export function showStatus(line: HTMLElement, message: string): void {
  line.classList.remove("eu-open");
  line.textContent = line.title = message;
  line.classList.toggle("eu-open", line.scrollWidth > line.clientWidth + 1);
}

// 메뉴를 단추의 아래에 왼쪽·오른쪽을 맞춰 놓거나 왼쪽 도구 줄의 단추 옆에 놓습니다.
export type MenuAlign = "left" | "right" | "side";

// 버튼 하나의 메뉴를 화면 안에 띄우고 키보드 이동과 바깥 클릭 닫기를 함께 처리합니다.
export class EditorMenu {
  private readonly host: HTMLElement;
  private panel: HTMLElement | null = null;
  private anchor: HTMLElement | null = null;

  // 창 루트와 수명을 받아 바깥 입력과 창 크기 변경에서 열린 메뉴를 닫습니다.
  constructor(host: HTMLElement, signal: AbortSignal) {
    this.host = host;
    window.addEventListener("pointerdown", event => {
      const target = event.target as Node | null;
      // data-menu-group으로 묶인 단추는 스스로 메뉴를 여닫으므로 누르는 순간에는 닫지 않습니다.
      const group = this.anchor?.closest("[data-menu-group]") ?? this.anchor;
      if (this.panel && !this.panel.contains(target) && !group?.contains(target)) this.close();
    }, { capture: true, signal });
    window.addEventListener("resize", () => this.close(), { signal });
    window.addEventListener("blur", () => this.close(), { signal });
    signal.addEventListener("abort", () => this.close(), { once: true });
  }

  // 메뉴가 열려 있으면 Esc 같은 입력을 메뉴가 먼저 사용합니다.
  get opened(): boolean { return !!this.panel; }

  // 같은 버튼을 다시 누르면 닫고 다른 버튼이면 새 메뉴로 바꿉니다.
  toggle(anchor: HTMLElement, items: readonly MenuItem[], align: MenuAlign = "left"): void {
    const same = this.anchor === anchor;
    this.close();
    if (!same) this.open(anchor, items, align);
  }

  // 항목을 만들고 버튼 아래나 옆에 놓되 자리가 없으면 창 안으로 옮깁니다.
  open(anchor: HTMLElement, items: readonly MenuItem[], align: MenuAlign = "left"): void {
    this.close();
    const panel = document.createElement("div");
    panel.className = "eu-menu";
    panel.role = "menu";
    panel.setAttribute("aria-label", anchor.getAttribute("aria-label") ?? anchor.textContent?.trim() ?? "");
    for (const item of items) {
      if (!item) { const line = document.createElement("hr"); line.role = "separator"; panel.append(line); continue; }
      const button = uiButton({ label: item.label, icon: item.icon, css: item.danger ? "eu-danger" : "" });
      button.role = item.checked === undefined ? "menuitem" : "menuitemradio";
      if (item.checked !== undefined) button.setAttribute("aria-checked", String(item.checked));
      button.tabIndex = -1;
      button.disabled = !!item.disabled;
      if (item.key) {
        const key = document.createElement("kbd");
        key.textContent = item.key; button.append(key);
      }
      button.addEventListener("click", event => { event.stopPropagation(); this.close(true); item.run(); });
      panel.append(button);
    }
    panel.addEventListener("keydown", event => this.key(event));
    this.host.append(panel);
    this.panel = panel; this.anchor = anchor;
    anchor.setAttribute("aria-expanded", "true");
    const at = anchor.getBoundingClientRect(), width = panel.offsetWidth, height = panel.offsetHeight;
    const left = { left: at.left, right: at.right - width, side: at.right + 6 }[align];
    const below = at.bottom + 4 + height <= window.innerHeight - 6 || at.top < height + 10;
    const top = align === "side" ? at.top : below ? at.bottom + 4 : at.top - height - 4;
    panel.style.left = `${Math.max(6, Math.min(left, window.innerWidth - width - 6))}px`;
    panel.style.top = `${Math.max(6, Math.min(top, window.innerHeight - height - 6))}px`;
    (panel.querySelector<HTMLElement>("[aria-checked=true]") ?? this.buttons()[0])?.focus({ preventScroll: true });
  }

  // 메뉴를 닫고 키보드로 고른 경우에는 원래 버튼으로 초점을 돌려줍니다.
  close(restore = false): boolean {
    if (!this.panel) return false;
    const anchor = this.anchor;
    const focused = this.panel.contains(document.activeElement);
    this.panel.remove();
    this.panel = null; this.anchor = null;
    anchor?.setAttribute("aria-expanded", "false");
    if ((restore || focused) && anchor?.isConnected) anchor.focus({ preventScroll: true });
    return true;
  }

  // 쓸 수 있는 항목만 순서대로 이동합니다.
  private buttons(): HTMLButtonElement[] {
    return [...this.panel?.querySelectorAll<HTMLButtonElement>("button:not(:disabled)") ?? []];
  }

  // 메뉴가 열린 동안 편집 단축키가 함께 실행되지 않게 키 입력을 메뉴 안에서 끝냅니다.
  private key(event: KeyboardEvent): void {
    event.stopPropagation();
    const buttons = this.buttons(), index = buttons.indexOf(document.activeElement as HTMLButtonElement);
    const target = { ArrowDown: index + 1, ArrowUp: index - 1 + buttons.length, Home: 0, End: buttons.length - 1 }[event.key];
    if (event.key === "Escape" || event.key === "Tab") { event.preventDefault(); this.close(true); }
    else if (target !== undefined && buttons.length) { event.preventDefault(); buttons[target % buttons.length]!.focus(); }
  }
}

// 방향키로 옮기는 묶음에서는 고른 항목 하나만 탭 순서에 넣습니다.
export function rovingFocus(group: HTMLElement, selector: string, pick?: (item: HTMLElement) => void): void {
  group.addEventListener("keydown", event => {
    const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
    if (!step || event.ctrlKey || event.altKey || event.shiftKey) return;
    const items = [...group.querySelectorAll<HTMLElement>(selector)].filter(item => !(item as HTMLButtonElement).disabled);
    const index = items.indexOf(event.target as HTMLElement);
    if (index < 0) return;
    event.preventDefault(); event.stopPropagation();
    const next = items[(index + step + items.length) % items.length]!;
    for (const item of items) item.tabIndex = item === next ? 0 : -1;
    next.focus({ preventScroll: true });
    pick?.(next);
  });
}

// 선택지가 몇 개뿐인 값을 펼치지 않고 바로 고르는 버튼 묶음으로 만듭니다.
export function segmented(label: string, choices: readonly Choice[], value: string, change: (value: string) => void): HTMLElement {
  const group = document.createElement("span");
  group.className = "eu-segmented";
  group.role = "radiogroup";
  group.setAttribute("aria-label", label);
  // 고른 버튼만 눌린 상태와 탭 순서를 갖게 합니다.
  const show = (selected: string): void => {
    for (const item of group.querySelectorAll<HTMLButtonElement>("button")) {
      const on = item.dataset.value === selected;
      item.setAttribute("aria-checked", String(on));
      item.tabIndex = on ? 0 : -1;
    }
  };
  for (const choice of choices) {
    const button = document.createElement("button");
    button.type = "button"; button.role = "radio"; button.dataset.value = choice.value;
    button.title = choice.label;
    if (choice.icon) { button.append(icon(choice.icon, 16)); button.setAttribute("aria-label", choice.label); }
    else button.textContent = choice.label;
    button.addEventListener("click", () => { show(choice.value); change(choice.value); });
    group.append(button);
  }
  show(value);
  if (!group.querySelector("[tabindex='0']")) group.querySelector("button")?.setAttribute("tabindex", "0");
  rovingFocus(group, "button", item => item.click());
  return group;
}

// 마우스로 고른 단추와 화면에는 초점 테두리를 보이지 않고 Tab이나 방향키로 옮겨 다닐 때만 보입니다.
export function bindFocusRing(root: HTMLElement, signal: AbortSignal): void {
  root.classList.add("eu-pointed");
  window.addEventListener("pointerdown", () => root.classList.add("eu-pointed"), { signal, capture: true });
  window.addEventListener("keydown", event => {
    if (event.key === "Tab" || event.key.startsWith("Arrow") && event.target instanceof HTMLButtonElement) root.classList.remove("eu-pointed");
  }, { signal, capture: true });
}

// 숫자 칸을 처음 누르면 숫자를 모두 골라 바로 새 값을 적게 합니다. 다시 누르면 누른 자리에 적고 끌어서 바꾼 뒤에는 고르지 않습니다.
export function bindNumbers(root: HTMLElement, signal: AbortSignal): void {
  let input: HTMLInputElement | null = null, value = "";
  root.addEventListener("pointerdown", event => {
    const found = (event.target as Element).closest(".eu-number")?.querySelector("input");
    input = found && found !== document.activeElement ? found : null;
    value = input?.value ?? "";
  }, { signal, capture: true });
  // 단위를 누르면 이름표의 클릭 뒤에 숫자 칸의 클릭이 한 번 더 오므로 초점이 온 때 고릅니다.
  root.addEventListener("click", () => {
    if (!input || input !== document.activeElement) return;
    if (input.value === value) input.select();
    input = null;
  }, { signal });
}

// 자주 쓰는 색은 바로 누르고 나머지는 원래 색상 창에서 고르게 합니다.
export function swatches(options: {
  label: string; value: string; colors: readonly (readonly [name: string, value: string])[];
  css: (value: string) => string; change: (value: string) => void; custom: () => void; none?: string;
}): HTMLElement {
  const group = document.createElement("span");
  group.className = "eu-swatches";
  group.role = "radiogroup";
  group.setAttribute("aria-label", options.label);
  const same = (value: string): boolean => value.toUpperCase() === options.value.toUpperCase();
  // 색 단추의 이름과 선택 상태를 같은 규칙으로 만듭니다.
  const add = (name: string, value: string, run: () => void, checked: boolean, css = ""): HTMLButtonElement => {
    const button = document.createElement("button");
    button.type = "button"; button.role = "radio"; button.className = css; button.title = name;
    button.setAttribute("aria-label", name);
    button.setAttribute("aria-checked", String(checked));
    button.tabIndex = checked ? 0 : -1;
    if (value) button.style.setProperty("--eu-sample", options.css(value));
    button.addEventListener("click", run);
    group.append(button);
    return button;
  };
  if (options.none !== undefined) add("없음", "", () => options.change(options.none!), same(options.none), "eu-none");
  for (const [name, value] of options.colors) add(name, value, () => options.change(value), same(value));
  const own = !options.colors.some(([, value]) => same(value)) && !(options.none !== undefined && same(options.none));
  add(own ? `직접 고른 색 ${options.value}` : "직접 고르기", own ? options.value : "", options.custom, own, own ? "eu-own" : "eu-pick");
  if (!group.querySelector("[tabindex='0']")) group.querySelector("button")?.setAttribute("tabindex", "0");
  rovingFocus(group, "button");
  return group;
}

// 오른쪽 탭의 선택 표시와 방향키 이동을 두 창에서 같게 처리합니다.
export function bindTabs(list: HTMLElement, select: (name: string) => void, signal: AbortSignal): (name: string) => void {
  const tabs = (): HTMLElement[] => [...list.querySelectorAll<HTMLElement>("[role='tab']")];
  // 보이는 탭과 연결된 내용만 함께 바꿉니다.
  const show = (name: string): void => {
    for (const tab of tabs()) {
      const on = tab.dataset.tab === name;
      tab.setAttribute("aria-selected", String(on));
      tab.tabIndex = on ? 0 : -1;
      const panel = document.getElementById(tab.getAttribute("aria-controls") ?? "");
      if (panel) panel.hidden = !on;
    }
  };
  list.addEventListener("click", event => {
    const tab = (event.target as Element).closest<HTMLElement>("[role='tab']");
    if (tab?.dataset.tab) select(tab.dataset.tab);
  }, { signal });
  rovingFocus(list, "[role='tab']", item => select(item.dataset.tab!));
  return show;
}
