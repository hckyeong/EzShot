import "./editor-ui.css";
import { uiButton } from "./editor-ui";
import { shortcuts } from "./shortcuts";
import type { Shortcut, ShortcutWindow } from "./shortcuts";

// 도구 묶음의 글자와 Shift+글자를 한 줄로 합치고 표에 적힌 순서대로 묶습니다.
function rows(window: ShortcutWindow): Map<string, { keys: string[]; label: string }[]> {
  const groups = new Map<string, { keys: string[]; label: string }[]>();
  const heads = new Map<Shortcut["tools"], { keys: string[]; label: string }>();
  for (const item of shortcuts[window]) {
    const keys = item.show ? [item.show] : [...item.keys];
    const head = item.next ? heads.get(item.tools) : undefined;
    if (head) { head.keys.push(...keys); continue; }
    const row = { keys, label: item.label };
    if (item.tools) heads.set(item.tools, row);
    groups.set(item.group, [...groups.get(item.group) ?? [], row]);
  }
  return groups;
}

// 실제 키 처리에 쓰는 표를 그대로 읽어 F1 목록을 보여 주고 닫으면 원래 자리로 초점을 돌려줍니다.
export function showShortcutList(host: HTMLElement, window: ShortcutWindow): void {
  const opened = host.querySelector<HTMLDialogElement>(".eu-shortcuts");
  if (opened) { opened.close(); return; }
  const before = document.activeElement as HTMLElement | null;
  const dialog = document.createElement("dialog");
  dialog.className = "eu-dialog eu-shortcuts";
  dialog.setAttribute("aria-label", "단축키 목록");
  const head = document.createElement("header");
  const title = document.createElement("h2");
  title.textContent = "단축키";
  const close = uiButton({ label: "단축키 목록 닫기", icon: "close", iconOnly: true, run: () => dialog.close() });
  head.append(title, close);
  const body = document.createElement("div");
  body.className = "eu-shortcut-groups";
  body.tabIndex = 0;
  // 스크롤 영역과 단을 나누는 영역을 분리해야 내용이 옆으로 넘치지 않습니다.
  const columns = document.createElement("div");
  columns.className = "eu-shortcut-columns";
  for (const [name, items] of rows(window)) {
    const section = document.createElement("section");
    const heading = document.createElement("h3");
    heading.textContent = name;
    const list = document.createElement("dl");
    for (const item of items) {
      const keys = document.createElement("dt"), label = document.createElement("dd");
      for (const key of item.keys) { const cap = document.createElement("kbd"); cap.textContent = key; keys.append(cap); }
      label.textContent = item.label;
      list.append(keys, label);
    }
    section.append(heading, list);
    columns.append(section);
  }
  body.append(columns);
  dialog.append(head, body);
  dialog.addEventListener("keydown", event => {
    event.stopPropagation();
    if (event.key === "F1") { event.preventDefault(); dialog.close(); }
  });
  dialog.addEventListener("click", event => { if (event.target === dialog) dialog.close(); });
  dialog.addEventListener("close", () => {
    dialog.remove();
    if (before?.isConnected) before.focus({ preventScroll: true });
  }, { once: true });
  host.append(dialog);
  dialog.showModal();
  body.focus({ preventScroll: true });
}
