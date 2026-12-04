import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { api, type DesktopApi } from "./api";
import { startUpdates } from "./updates";
import { applyShortcuts, errorText, renderSettings } from "./settings";
import type { Display, HotkeyAction, RecordingStatus, Rect, SavedCapture, Settings } from "./types";

type Page = "capture" | "recording" | "settings";
type Mode = "area" | "fixed" | "unit" | "scroll" | "screen" | "monitor";
type Selection = { rect?: Rect; point?: { x: number; y: number }; frozen?: boolean };
type CaptureResult = SavedCapture & { clipboardCopied: boolean; note?: string; rect?: Rect };

const pageMarkup = {
  capture: '<section class="ez-page ez-capture"><div class="ez-page-title"><h1>캡처</h1></div><div class="ez-button-list"><button type="button" data-mode="area">직접 지정</button><button type="button" data-mode="unit">단위영역 캡처</button><button type="button" data-mode="fixed">영역 캡처</button><button type="button" data-mode="scroll">스크롤 캡처</button><button type="button" data-mode="screen">전체 화면 캡처</button><div class="ez-monitor-row"><button type="button" data-mode="monitor">선택 모니터 캡처</button><select aria-label="캡처할 모니터" data-monitors></select></div><button type="button" data-history>기록 보기</button></div><p class="ez-status" role="status"></p></section>',
  recording: '<section class="ez-page ez-recording"><div class="ez-page-title"><h1>녹화</h1><p>녹화할 대상을 선택하세요.</p></div><div class="ez-button-list"><button type="button" data-mode="area">영역 녹화</button><button type="button" data-mode="unit">단위영역 녹화</button><button type="button" data-mode="screen">전체 화면 녹화</button><div class="ez-monitor-row"><button type="button" data-mode="monitor">선택 모니터 녹화</button><select aria-label="녹화할 모니터" data-monitors></select></div><button type="button" data-video-library>영상 캡처 목록 · 편집</button><button type="button" data-video-file>영상 파일 편집</button><button type="button" data-video-folder>저장폴더 열기</button><button type="button" data-stop hidden>녹화 중지</button></div><p class="ez-status" role="status"></p></section>',
};

const shortcuts: Partial<Record<HotkeyAction, [Page, Mode | "history"]>> = {
  directCaptureHotkey: ["capture", "area"], regionCaptureHotkey: ["capture", "fixed"],
  fullscreenCaptureHotkey: ["capture", "screen"], monitorCaptureHotkey: ["capture", "monitor"],
  unitRegionCaptureHotkey: ["capture", "unit"], captureHistoryHotkey: ["capture", "history"],
  areaRecordingHotkey: ["recording", "area"], unitRegionRecordingHotkey: ["recording", "unit"],
  monitorRecordingHotkey: ["recording", "monitor"],
};

// 메인 화면과 캡처 입력을 연결하고 자동 업데이트 알림을 같은 창 수명으로 관리합니다.
export async function mountShell(root: HTMLElement, backend: DesktopApi): Promise<() => void> {
  root.innerHTML = '<div class="ez-shell"><nav class="ez-sidebar" aria-label="EzShot 페이지"><button type="button" data-page="capture" title="캡처" aria-label="캡처">&#xE722;</button><button type="button" data-page="recording" title="녹화" aria-label="녹화">&#xE714;</button><button type="button" data-page="settings" title="설정" aria-label="설정">&#xE713;</button></nav><div class="ez-content"></div></div>';
  const content = root.querySelector<HTMLElement>(".ez-content")!;
  const nav = [...root.querySelectorAll<HTMLButtonElement>("[data-page]")];
  let page: Page = "capture";
  let settings: Settings | undefined;
  let monitors: Display[] = [];
  let captureMonitor = "";
  let recordingMonitor = "";
  let lastArea: Rect | undefined;
  let busy = false;
  let recording = false;
  let recordingBusy = false;
  let startingRecording = false;
  let finishingRecording = false;
  let recordingAttempt = 0;
  let recordingSession = 0;
  let pendingRecordingStop: { session: number; result: RecordingStatus } | undefined;
  let pendingRecordingCancel: number | undefined;
  let recordingCancelled = false;
  let preparingEncoder = false;
  let recordingViewRestore: Promise<void> | undefined;
  let scrollSession = 0;
  let capturingScroll = false;
  let poll: ReturnType<typeof setInterval> | undefined;
  let statusText = "";
  let disposed = false;

  // 페이지를 다시 표시한 뒤에도 현재 처리 상태를 알립니다.
  function status(text: string): void {
    statusText = text;
    const label = content.querySelector<HTMLElement>(".ez-status[role=status]");
    if (label !== null) label.textContent = text;
  }

  // 장치 이름과 해상도는 동적 HTML을 만들지 않고 옵션의 텍스트로 설정합니다.
  function fillMonitors(): void {
    const list = content.querySelector<HTMLSelectElement>("[data-monitors]");
    if (!list) return;
    list.replaceChildren();
    for (const monitor of monitors) list.add(new Option(monitor.label, monitor.deviceName));
    const chosen = page === "recording" ? recordingMonitor : captureMonitor;
    if (monitors.some(monitor => monitor.deviceName === chosen)) list.value = chosen;
    else list.value = monitors.find(monitor => monitor.isPrimary)?.deviceName ?? monitors[0]?.deviceName ?? "";
    list.onchange = () => { if (page === "recording") recordingMonitor = list.value; else captureMonitor = list.value; };
  }

  // 캡처·녹화 버튼이 동일 화면에 겹쳐 시작되지 않도록 처리 상태를 반영합니다.
  function updateControls(): void {
    for (const button of content.querySelectorAll<HTMLButtonElement>("[data-mode]"))
      button.disabled = busy || recording || recordingBusy || startingRecording || finishingRecording;
    const stop = content.querySelector<HTMLButtonElement>("[data-stop]");
    if (stop) stop.hidden = !recording && !recordingBusy;
  }

  // 표시용 내비게이션과 해당 페이지의 실제 버튼을 연결합니다.
  function showPage(next: Page): void {
    page = next;
    for (const item of nav) {
      if (item.dataset.page === page) item.setAttribute("aria-current", "page");
      else item.removeAttribute("aria-current");
    }
    if (page === "settings") {
      if (settings) renderSettings(content, settings, updated => { settings = updated; });
      else {
        content.innerHTML = '<section class="ez-page"><h1>설정</h1><p class="ez-status" role="status">설정을 읽는 중입니다.</p></section>';
      }
      return;
    }
    content.innerHTML = pageMarkup[page];
    fillMonitors();
    status(statusText);
    updateControls();
    const activePage = page;
    for (const button of content.querySelectorAll<HTMLButtonElement>("[data-mode]")) {
      button.onclick = () => { const mode = button.dataset.mode as Mode; void (activePage === "capture" ? takeCapture(mode) : startRecording(mode)); };
    }
    content.querySelector<HTMLButtonElement>("[data-history]")?.addEventListener("click", () => { void backend.openEditor("image", { history: true }).catch(error => status(errorText(error))); });
    content.querySelector<HTMLButtonElement>("[data-video-library]")?.addEventListener("click", () => { void backend.openEditor("video", {}).catch(error => status(errorText(error))); });
    content.querySelector<HTMLButtonElement>("[data-video-file]")?.addEventListener("click", () => { void openVideoFile(); });
    content.querySelector<HTMLButtonElement>("[data-video-folder]")?.addEventListener("click", () => { void backend.call("recording.openFolder").catch(error => status(errorText(error))); });
    content.querySelector<HTMLButtonElement>("[data-stop]")?.addEventListener("click", () => { void stopRecording(); });

  }

  // 다른 탭을 표시하면서 파일을 선택해 기존 영상 편집 창에 전달합니다.
  async function openVideoFile(): Promise<void> {
    try {
      const paths = await backend.openFiles([{ name: "MP4 영상", extensions: ["mp4"] }]);
      if (paths.length > 0) await backend.openEditor("video", { paths, insertIntoEmptyTimeline: true });
    } catch (error) { status(errorText(error)); }
  }

  // 녹화 영역 선택은 준비 단계와 같은 취소 세션을 사용하고 사진 선택은 기존대로 처리합니다.
  async function captureTarget(mode: Mode, isRecording: boolean): Promise<({ mode: Mode; monitor?: string } & Selection) | null> {
    if (mode === "screen") return { mode };
    if (mode === "monitor") {
      const selected = content.querySelector<HTMLSelectElement>("[data-monitors]")?.value;
      const monitor = selected || (isRecording ? recordingMonitor : captureMonitor) ||
        monitors.find(monitor => monitor.isPrimary)?.deviceName || monitors[0]?.deviceName;
      if (!monitor) throw new Error("선택할 모니터가 없습니다.");
      return { mode, monitor };
    }
    const freeze = !isRecording && (mode === "area" || mode === "fixed");
    const selection = await invoke<Selection | null>("select_region", { mode, freeze, recordingSession: isRecording ? recordingSession : undefined, previous: mode === "fixed" ? lastArea : undefined });
    if (!selection) return null;
    if (selection.rect && !isRecording) lastArea = selection.rect;
    return { mode, ...selection, frozen: freeze };
  }

  // 화면을 숨겨 촬영하고 중간에 마무리한 스크롤 결과도 기록과 편집창에 전달합니다.
  async function takeCapture(mode: Mode): Promise<void> {
    if (busy || recording || recordingBusy || startingRecording || finishingRecording) return;
    busy = true;
    updateControls();
    let captured: CaptureResult | undefined;
    try {
      await invoke("capture_visibility", { hidden: true });
      const target = await captureTarget(mode, false);
      if (!target) { status("캡처가 취소되었습니다."); return; }
      capturingScroll = mode === "scroll";
      if (capturingScroll) scrollSession = await invoke<number>("recording_escape", { enabled: true, scroll: true });
      status(mode === "scroll" ? "스크롤 캡처 중입니다. Esc를 누르면 현재까지 캡처한 화면을 보여줍니다." : "화면을 캡처하는 중입니다.");
      captured = await backend.call<CaptureResult>("capture.take", target);
      if (mode === "unit" && captured.rect) lastArea = captured.rect;
      status(captured.note ?? (captured.clipboardCopied
        ? captured.captureMode + " 완료: 클립보드에 복사되었습니다."
        : captured.captureMode + " 완료: 기록에 저장되었습니다."));
    } catch (error) { status(errorText(error)); }
    finally {
      if (capturingScroll) {
        capturingScroll = false;
        await invoke("recording_escape", { enabled: false, session: scrollSession }).catch(() => undefined);
      }
      if (mode === "area" || mode === "fixed") await backend.call("capture.snapshotClear").catch(() => undefined);
      await invoke("capture_visibility", { hidden: false }).catch(() => undefined);
      busy = false;
      updateControls();
    }
    if (captured) {
      try { await backend.openEditor("image", { id: captured.id, captureNote: captured.note }); }
      catch (error) { status(errorText(error)); }
    }
  }

  // 인코더 정리와 별도로 녹화 표시를 닫고 숨겼던 창은 한 번만 복원합니다.
  function restoreRecordingView(): Promise<void> {
    return recordingViewRestore ??= (async () => {
      await invoke("recording_overlay", { show: false }).catch(() => undefined);
      await invoke("capture_visibility", { hidden: false }).catch(() => undefined);
    })();
  }

  // 취소 접수 즉시 시작을 무효화하며 인코더 준비 응답을 기다리지 않고 화면에 반영합니다.
  function acceptRecordingCancel(session: number): void {
    if (capturingScroll) return;
    if (startingRecording && recordingSession === 0) { pendingRecordingCancel = session; return; }
    if (session !== recordingSession || (!recording && !recordingBusy)) return;
    if (!recordingCancelled) { recordingCancelled = true; recordingAttempt++; }
    status(startingRecording ? "녹화 준비를 취소했습니다. 준비 중인 자원을 정리하고 있습니다." : "녹화를 중지하는 중입니다.");
    if (preparingEncoder) void restoreRecordingView();
    updateControls();
  }

  // 완료·실패는 한 번만 정리하고 준비 중인 이전 시작 작업도 무효화합니다.
  async function finishRecording(result: RecordingStatus): Promise<void> {
    if ((!recording && !recordingBusy) || finishingRecording) return;
    if (result.state === "preparing" || result.state === "running" || result.state === "stopping") {
      if (!recordingCancelled) status(result.message);
      return;
    }
    finishingRecording = true;
    const finishedSession = recordingSession;
    recordingAttempt++;
    recording = false;
    recordingBusy = false;
    if (poll !== undefined) { clearInterval(poll); poll = undefined; }
    await invoke("recording_escape", { enabled: false, session: finishedSession }).catch(() => undefined);
    await restoreRecordingView();
    status(result.message);
    updateControls();
    if (result.assetId) {
      try { await backend.openEditor("video", { assetId: result.assetId, insertIntoEmptyTimeline: true }); }
      catch (error) { status(errorText(error)); }
    }
    finishingRecording = false;
    updateControls();
  }

  // 버튼 클릭과 동시에 취소 상태를 열고 훅 등록 전 입력부터 인코더 준비까지 같은 요청으로 취소합니다.
  async function startRecording(mode: Mode): Promise<void> {
    if (busy || recording || recordingBusy || startingRecording || finishingRecording) return;
    recordingBusy = true;
    startingRecording = true;
    const attempt = ++recordingAttempt;
    recordingSession = 0;
    pendingRecordingStop = undefined;
    pendingRecordingCancel = undefined;
    recordingCancelled = false;
    preparingEncoder = false;
    recordingViewRestore = undefined;
    // 등록 응답보다 먼저 도착한 취소도 세션 번호가 확정되면 적용합니다.
    const cancelled = (): boolean => recordingCancelled || attempt !== recordingAttempt || pendingRecordingStop?.session === recordingSession;
    updateControls();
    try {
      recordingSession = await invoke<number>("recording_escape", { enabled: true });
      if (pendingRecordingCancel === recordingSession) acceptRecordingCancel(recordingSession);
      if (cancelled()) { await stopRecording(); return; }
      await invoke("capture_visibility", { hidden: true });
      if (cancelled()) return;
      const target = await captureTarget(mode, true);
      if (cancelled()) return;
      if (!target) { await finishRecording({ state: "idle", message: "녹화 영역 선택이 취소되었습니다." }); return; }
      const rect = await backend.call<Rect>("recording.bounds", target);
      if (attempt !== recordingAttempt) return;
      await invoke("recording_overlay", { show: true, rect });
      if (attempt !== recordingAttempt) { await invoke("recording_overlay", { show: false }); return; }
      status("녹화를 준비하는 중입니다. Esc로 취소할 수 있습니다.");
      preparingEncoder = true;
      const result = await backend.call<RecordingStatus>("recording.start", { ...target, mode: "area", rect, session: recordingSession });
      if (result.state !== "running") { await finishRecording(result); return; }
      if (attempt !== recordingAttempt) { await stopRecording(); return; }
      recording = true;
      recordingBusy = false;
      let checking = false;
      poll = setInterval(async () => {
        if (checking || disposed) return;
        checking = true;
        try { await finishRecording(await backend.call<RecordingStatus>("recording.status")); }
        catch (error) { await finishRecording({ state: "error", message: errorText(error) }); }
        finally { checking = false; }
      }, 450);
      status(result.message);
      updateControls();
    } catch (error) {
      await finishRecording(recordingCancelled
        ? { state: "idle", message: "녹화 준비가 취소되었습니다." }
        : { state: "error", message: errorText(error) });
    }
    finally {
      preparingEncoder = false;
      startingRecording = false;
      const stopped = pendingRecordingStop as { session: number; result: RecordingStatus } | undefined;
      pendingRecordingStop = undefined;
      if (stopped?.session === recordingSession) await finishRecording(stopped.result);
      updateControls();
    }
  }

  // 중간 준비 응답은 완료로 저장하지 않고 실제 종료 결과만 시작 작업과 합쳐 정리합니다.
  async function recordingStopped(payload: { session: number; result: RecordingStatus }): Promise<void> {
    if (capturingScroll) return;
    if (startingRecording && recordingSession === 0) { pendingRecordingStop = payload; return; }
    if (payload.session !== recordingSession) return;
    acceptRecordingCancel(payload.session);
    if (payload.result.state === "preparing" || payload.result.state === "running" || payload.result.state === "stopping") return;
    if (startingRecording) { pendingRecordingStop = payload; return; }
    await finishRecording(payload.result);
  }

  // 등록 전의 취소는 즉시 기억하고 세션 번호가 생긴 뒤 같은 네이티브 중지 경계로 전달합니다.
  async function stopRecording(): Promise<void> {
    if (!recording && !recordingBusy) return;
    if (recordingSession === 0) {
      recordingCancelled = true;
      recordingAttempt++;
      status("녹화 준비가 취소되었습니다.");
      return;
    }
    acceptRecordingCancel(recordingSession);
    try { await recordingStopped({ session: recordingSession, result: await backend.call<RecordingStatus>("recording.stop", { session: recordingSession }) }); }
    catch (error) { await finishRecording({ state: "error", message: errorText(error) }); }
  }

  // 녹화 버튼 직후 전역 훅을 등록하는 짧은 구간의 Esc도 현재 창에서 즉시 받습니다.
  function recordingKey(event: KeyboardEvent): void {
    if (event.key !== "Escape" || (!recording && !recordingBusy && !startingRecording)) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    if (!event.repeat && !recordingCancelled) void stopRecording();
  }
  window.addEventListener("keydown", recordingKey, true);

  showPage("capture");
  for (const item of nav) item.onclick = () => showPage(item.dataset.page as Page);

  const unlisten = await Promise.all([
    listen<HotkeyAction>("ezshot:shortcut", ({ payload }) => {
      const target = shortcuts[payload];
      if (!target || busy || recording || recordingBusy || startingRecording || finishingRecording) return;
      showPage(target[0]);
      if (target[1] === "history") void backend.openEditor("image", { history: true }).catch(error => status(errorText(error)));
      else if (target[0] === "capture") void takeCapture(target[1]);
      else void startRecording(target[1]);
    }),
    listen<{ session: number }>("ezshot:recording-cancel-requested", ({ payload }) => acceptRecordingCancel(payload.session)),
    listen<{ session: number; result: RecordingStatus }>("ezshot:recording-stopped", ({ payload }) => {
      void recordingStopped(payload);
    }),
    listen("ezshot:open-settings", () => showPage("settings")),
    listen<string>("ezshot:activation-error", ({ payload }) => status(payload)),
  ]);
  try {
    [settings, monitors] = await Promise.all([backend.call<Settings>("settings.get"), backend.call<Display[]>("platform.monitors")]);
    showPage(page);
    await applyShortcuts(settings);
  } catch (error) { status(errorText(error)); }
  const stopUpdates = await startUpdates(() => showPage("settings"), root);
  return () => { disposed = true; window.removeEventListener("keydown", recordingKey, true); stopUpdates(); if (poll !== undefined) clearInterval(poll); for (const off of unlisten) off(); };
}

// CSS 좌표를 각 모니터의 물리 좌표로 변환하고 선택 완료 또는 Esc만 전달합니다.
export function mountSelection(root: HTMLElement, source: unknown): void {
  const payload = source as { bounds: Rect; scale: number; mode: Mode; previous?: Rect; frozen?: boolean; virtualBounds?: Rect };
  const { bounds, scale, mode } = payload;
  const pointMode = mode === "unit" || mode === "scroll";
  document.documentElement.classList.add("ez-selection-root");
  root.innerHTML = '<div class="ez-selection-area"><div class="ez-selection-hint"></div><div class="ez-crosshair-x" hidden></div><div class="ez-crosshair-y" hidden></div><div class="ez-selection-rect" hidden></div></div>';
  const area = root.querySelector<HTMLElement>(".ez-selection-area")!;
  const box = root.querySelector<HTMLElement>(".ez-selection-rect")!;
  const crossX = root.querySelector<HTMLElement>(".ez-crosshair-x")!;
  const crossY = root.querySelector<HTMLElement>(".ez-crosshair-y")!;
  root.querySelector<HTMLElement>(".ez-selection-hint")!.textContent =
    pointMode ? "캡처할 단위영역을 클릭하세요. Esc로 취소" : "캡처할 영역을 드래그하세요. Esc로 취소";
  let origin: { x: number; y: number } | null = null;
  let previous = payload.previous;
  let finished = false;
  let ready = !payload.frozen;
  let requestId = 0;
  let queuedRect: Rect | null = null;
  if (payload.frozen) {
    const snapshot = document.createElement("img");
    snapshot.className = "ez-selection-snapshot";
    snapshot.alt = "";
    area.prepend(snapshot);
    area.dataset.frozen = "true";
    void api.bytes("capture.snapshotFrame", bounds).then(bytes => {
      const url = URL.createObjectURL(new Blob([bytes], { type: "image/png" }));
      window.addEventListener("pagehide", () => URL.revokeObjectURL(url), { once: true });
      snapshot.onload = () => { ready = true; };
      snapshot.src = url;
    }).catch(error => { root.querySelector(".ez-selection-hint")!.textContent = errorText(error); });
  }
  let candidate: Rect | null = null;
  let probing = false;
  let hover: { x: number; y: number } | null = null;
  // 표시 사각형은 화면을 포함하는 범위에서만 변경합니다.
  function frame(rect: Rect): void {
    Object.assign(box.style, {
      left: (rect.x - bounds.x) / scale + "px", top: (rect.y - bounds.y) / scale + "px",
      width: rect.width / scale + "px", height: rect.height / scale + "px",
    });
    box.dataset.size = rect.width + " × " + rect.height;
    box.hidden = false;
  }
  // 같은 모니터에 있는 마지막 영역이면 Enter로 다시 선택할 수 있게 표시합니다.
  const desktop = payload.virtualBounds ?? bounds;
  if (previous && previous.x >= desktop.x && previous.y >= desktop.y &&
    previous.x + previous.width <= desktop.x + desktop.width && previous.y + previous.height <= desktop.y + desktop.height) frame(previous);
  else previous = undefined;

  // 선택 창 렌더링과 물리 좌표 계산을 같은 모니터 배율에 맞춥니다.
  const coordinate = (event: PointerEvent) => ({
    x: Math.min(Math.max(desktop.x, bounds.x + Math.round(event.clientX * scale)), desktop.x + desktop.width),
    y: Math.min(Math.max(desktop.y, bounds.y + Math.round(event.clientY * scale)), desktop.y + desktop.height),
  });
  // 두 좌표를 뒤쪽에서 시작한 드래그에서도 같은 사각형으로 만듭니다.
  const rectangle = (a: { x: number; y: number }, b: { x: number; y: number }): Rect => ({
    x: Math.min(a.x, b.x), y: Math.min(a.y, b.y), width: Math.abs(a.x - b.x), height: Math.abs(a.y - b.y),
  });
  // 동시에 다른 모니터를 누르는 경우에도 한 번만 결과를 커밋합니다.
  const commit = (result: Selection | null) => {
    if (finished) return;
    finished = true;
    void invoke("complete_selection", { result }).catch(error => {
      root.querySelector(".ez-selection-hint")!.textContent = errorText(error);
      finished = false;
    });
  };
  // 움직임이 겹치면 가장 최근의 물리 좌표만 다음 단위영역 조회로 보냅니다.
  async function probe(): Promise<void> {
    if (probing || finished) return;
    probing = true;
    try {
      while (hover && !finished) {
        const point = hover;
        hover = null;
        const found = await api.call<Rect | null>("capture.hit", point);
        if (hover || finished) continue;
        candidate = found;
        if (found) frame(found); else box.hidden = true;
      }
    } catch (error) {
      candidate = null;
      box.hidden = true;
      if (!finished) root.querySelector(".ez-selection-hint")!.textContent = errorText(error);
    } finally { probing = false; }
  }

  area.addEventListener("pointerdown", event => {
    if (event.button !== 0 || !ready) return;
    const point = coordinate(event);
    if (pointMode) {
      if (candidate && point.x >= candidate.x && point.y >= candidate.y &&
        point.x < candidate.x + candidate.width && point.y < candidate.y + candidate.height) commit({ point });
      else { hover = point; void probe(); }
      return;
    }
    area.setPointerCapture(event.pointerId);
    origin = point;
  });
  area.addEventListener("pointermove", event => {
    if (!pointMode) {
      crossX.hidden = false; crossY.hidden = false;
      crossX.style.top = event.clientY + "px"; crossY.style.left = event.clientX + "px";
    }
    if (pointMode) { hover = coordinate(event); void probe(); }
    else if (origin) {
      const rect = rectangle(origin, coordinate(event));
      frame(rect);
      queuedRect = rect;
      if (!requestId) requestId = requestAnimationFrame(() => {
        requestId = 0;
        if (queuedRect && !finished) void invoke("selection_preview", { rect: queuedRect }).catch(() => undefined);
      });
    }
  });
  area.addEventListener("pointerup", event => {
    if (!origin) return;
    const rect = rectangle(origin, coordinate(event));
    origin = null;
    if (rect.width >= 8 && rect.height >= 8) commit({ rect });
    else if (previous) commit({ rect: previous });
    else commit(null);
  });
  area.addEventListener("pointercancel", () => { origin = null; });
  area.addEventListener("pointerleave", () => { crossX.hidden = true; crossY.hidden = true; });
  if (!pointMode) void listen<Rect>("ezshot:selection-preview", ({ payload: rect }) => {
    if (!origin && !finished) frame(rect);
  }).then(unlisten => window.addEventListener("pagehide", unlisten, { once: true }));
  window.addEventListener("keydown", event => {
    if (event.key === "Escape") commit(null);
    else if (event.key === "Enter" && previous) commit({ rect: previous });
  });
}

// 입력을 받지 않는 투명 창에 기존 6픽셀 빨간 녹화 테두리를 표시합니다.
export function mountRecordingOverlay(root: HTMLElement): void {
  document.documentElement.classList.add("ez-selection-root");
  const border = document.createElement("div");
  border.className = "ez-recording-border";
  border.style.borderWidth = 6 / devicePixelRatio + "px";
  border.setAttribute("aria-hidden", "true");
  root.append(border);
}
