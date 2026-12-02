import { invoke } from "@tauri-apps/api/core";
import appIcon from "../../EzShot.App/Assets/AppIcon.ico?url";
import { api, createEditorContext } from "./api";
import { mountShell, mountSelection, mountRecordingOverlay } from "./shell";
import { errorText } from "./settings";
import type { WindowInitialization } from "./types";
import "./styles.css";

// 제목 표시줄에서만 창 이동과 최소화·최대화·닫기를 요청합니다.
function addTitleBar(parent: HTMLElement, title: string): void {
  const header = document.createElement("header");
  header.className = "ez-titlebar";
  header.innerHTML = '<div class="ez-title-drag"><img alt="" /><span></span></div><div class="ez-caption-buttons"><button type="button" data-command="minimize" aria-label="최소화" title="최소화">&#xE921;</button><button type="button" data-command="maximize" aria-label="최대화" title="최대화">&#xE922;</button><button type="button" data-command="close" aria-label="닫기" title="닫기">&#xE8BB;</button></div>';
  if (title === "EzShot · 이미지 편집") header.querySelector("img")!.remove();
  else header.querySelector("img")!.src = appIcon;
  header.querySelector("span")!.textContent = title;
  const drag = header.querySelector(".ez-title-drag")!;
  drag.addEventListener("mousedown", (event) => {
    if ((event as MouseEvent).button === 0) void invoke("window_action", { action: "drag" }).catch(() => undefined);
  });
  drag.addEventListener("dblclick", () => { void invoke("window_action", { action: "maximize" }).catch(() => undefined); });
  for (const button of header.querySelectorAll<HTMLButtonElement>("[data-command]"))
    button.addEventListener("click", () => { void invoke("window_action", { action: button.dataset.command }).catch(() => undefined); });
  parent.append(header);
}

// 초기 Esc를 유지한 채 화면을 준비하고 편집기 입력 연결 후에만 기존 단축키로 넘깁니다.
async function start(): Promise<void> {
  const app = document.querySelector<HTMLElement>("#app")!;
  const result = await invoke<WindowInitialization>("window_initialization");
  if (result.kind === "selection") {
    mountSelection(app, result.payload);
    return;
  }
  if (result.kind === "recording") {
    await mountRecordingOverlay(app);
    return;
  }

  const title = result.kind === "image" ? "EzShot · 이미지 편집" :
    result.kind === "video" ? "EzShot - 영상 편집" : "EzShot";
  document.title = title;
  app.classList.add("ez-application");
  addTitleBar(app, title);
  const root = document.createElement("main");
  root.className = "ez-window-body";
  app.append(root);
  let cleanup: (() => void) | undefined;
  if (result.kind === "image") {
    const editor = await import("./image-editor");
    cleanup = await editor.mountImageEditor(root, createEditorContext(result.payload));
  } else if (result.kind === "video") {
    const editor = await import("./video-editor");
    cleanup = await editor.mountVideoEditor(root, createEditorContext(result.payload));
  } else {
    cleanup = await mountShell(root, api);
  }
  window.addEventListener("pagehide", () => cleanup?.(), { once: true });
  if (result.kind === "image" || result.kind === "video") {
    // 초기 포커스가 본문에 남아 있으면 편집기 입력으로 연결한 뒤 네이티브 처리를 넘깁니다.
    if (document.activeElement === document.body || document.activeElement === root)
      root.querySelector<HTMLElement>('[tabindex="0"]')?.focus({ preventScroll: true });
    await invoke("editor_ready");
  }
}

void start().catch(error => {
  const root = document.querySelector<HTMLElement>("#app")!;
  const message = document.createElement("p");
  message.className = "ez-fatal";
  message.textContent = "EzShot 화면을 시작할 수 없습니다. " + errorText(error);
  root.append(message);
});
