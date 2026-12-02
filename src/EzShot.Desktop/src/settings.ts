import { invoke } from "@tauri-apps/api/core";
import { api } from "./api";
import { renderUpdates } from "./updates";
import type { Gesture, HotkeyAction, Settings } from "./types";

const hotkeyGroups: { title: string; actions: [HotkeyAction, string][] }[] = [
  { title: "프로그램", actions: [["showMainWindowHotkey", "EzShot 창 열기"]] },
  {
    title: "캡처", actions: [
      ["directCaptureHotkey", "직접 지정"], ["regionCaptureHotkey", "영역 캡처"],
      ["fullscreenCaptureHotkey", "전체 화면 캡처"], ["monitorCaptureHotkey", "선택 모니터 캡처"],
      ["unitRegionCaptureHotkey", "단위영역 캡처"],
    ],
  },
  {
    title: "녹화", actions: [
      ["areaRecordingHotkey", "영역 녹화"], ["unitRegionRecordingHotkey", "단위영역 녹화"],
      ["monitorRecordingHotkey", "선택 모니터 녹화"],
    ],
  },
  { title: "기록", actions: [["captureHistoryHotkey", "캡처 기록"]] },
];

const none: Gesture = { ctrl: false, shift: false, alt: false, win: false, key: "" };

// 동일 제스처를 설정에 표시하는 기존 수식키 순서를 유지합니다.
function displayGesture(gesture: Gesture): string {
  if (!gesture.key) return "없음";
  return [gesture.ctrl && "Ctrl", gesture.shift && "Shift", gesture.alt && "Alt", gesture.win && "Win", gesture.key].filter(Boolean).join(" + ");
}

// 브라우저의 키를 Windows 전역 단축키 입력 형식으로 변환합니다.
function accelerator(gesture: Gesture): string {
  return [gesture.ctrl && "Ctrl", gesture.shift && "Shift", gesture.alt && "Alt", gesture.win && "Super", gesture.key].filter(Boolean).join("+");
}

// 운영체제에 이미 저장된 설정을 다시 읽을 때 모든 전역 단축키를 연결합니다.
export async function applyShortcuts(settings: Settings): Promise<void> {
  const bindings = hotkeyGroups.flatMap(group => group.actions
    .filter(([key]) => settings[key]?.key)
    .map(([key]) => [key, accelerator(settings[key])]));
  await invoke("set_shortcuts", { bindings });
}

// 엔진 및 운영체제 오류를 현재 화면에 보여줄 짧은 문장으로 만듭니다.
export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

// 기존처럼 키를 누르고 확인하는 작은 설정 대화상자를 표시합니다.
async function chooseGesture(title: string, current: Gesture): Promise<Gesture | null> {
  const dialog = document.createElement("dialog");
  dialog.className = "ez-dialog ez-hotkey-dialog";
  dialog.innerHTML = '<section><h2></h2><p>단축키</p><output tabindex="0"></output><div class="ez-dialog-actions"><button type="button" data-reset>없음으로 설정</button><button type="button" data-cancel>취소</button><button type="button" class="ez-accent" data-accept>저장</button></div></section>';
  dialog.querySelector("h2")!.textContent = "단축키 설정";
  dialog.setAttribute("aria-label", title + " 단축키 설정");
  const output = dialog.querySelector("output")!;
  let pending = current;
  output.textContent = displayGesture(pending);
  document.body.append(dialog);
  let selected: Gesture | null = null;
  const answer = new Promise<Gesture | null>(resolve => {
    dialog.addEventListener("close", () => { dialog.remove(); resolve(selected); }, { once: true });
    dialog.querySelector("[data-reset]")!.addEventListener("click", () => { selected = none; dialog.close(); });
    dialog.querySelector("[data-cancel]")!.addEventListener("click", () => dialog.close());
    dialog.querySelector("[data-accept]")!.addEventListener("click", () => { selected = pending; dialog.close(); });
    const read = (event: KeyboardEvent) => {
      if (event.type === "keyup" && event.key !== "PrintScreen") return;
      if (event.key === "Backspace" || event.key === "Delete") { pending = none; output.textContent = displayGesture(pending); event.preventDefault(); return; }
      if (!/^[a-z0-9]$/i.test(event.key) && event.key !== "PrintScreen") return;
      event.preventDefault();
      pending = {
        key: event.key === "PrintScreen" ? event.key : event.key.toUpperCase(),
        ctrl: event.ctrlKey, alt: event.altKey, shift: event.shiftKey, win: event.metaKey,
      };
      output.textContent = displayGesture(pending);
    };
    dialog.addEventListener("keydown", read);
    dialog.addEventListener("keyup", read);
  });
  dialog.showModal();
  output.focus();
  return answer;
}

// 기존 설정 그룹과 서명된 프로그램 업데이트 확인·설치를 연결합니다.
export function renderSettings(root: HTMLElement, settings: Settings, changed: (value: Settings) => void): void {
  root.innerHTML = '<section class="ez-page ez-settings"><h1>설정</h1><section class="ez-setting-group"><h2>녹화</h2><div class="ez-settings-inner"><label>원본 녹화 FPS<select data-key="recordingFrameRate"><option>15</option><option>24</option><option>30</option><option>60</option></select></label><label>녹화 인코딩 프로필<select data-key="recordingQualityProfile"><option value="0">표준</option><option value="1">게임</option><option value="2">저용량</option><option value="3">고화질</option></select></label><label class="ez-toggle-label">시스템 소리 녹음<input type="checkbox" data-key="includeSystemAudio" /></label></div></section><section class="ez-setting-group"><h2>시스템</h2><div class="ez-settings-inner"><label class="ez-toggle-label">Windows 시작 시 실행<input type="checkbox" data-key="startWithWindows" /></label><p class="ez-caption" data-startup></p></div></section><section class="ez-setting-group"><h2>단축키</h2><div class="ez-settings-inner ez-hotkeys"></div></section><p class="ez-status" role="status"></p></section>';
  const status = root.querySelector<HTMLElement>(".ez-status")!;
  const startup = root.querySelector<HTMLElement>("[data-startup]")!;
  let active = settings;
  // 실패한 저장은 화면에 이전 값과 원인을 다시 표시합니다.
  const setValue = (field: HTMLInputElement | HTMLSelectElement, value: Settings) => {
    const key = field.dataset.key as keyof Settings;
    if (field instanceof HTMLInputElement) field.checked = value[key] === true;
    else field.value = String(value[key]);
  };
  // 현재 실행 파일의 등록 여부를 Windows에서 읽습니다.
  const refreshStartup = async () => {
    try {
      const result = await api.call<{ registered: boolean }>("settings.startupStatus");
      startup.textContent = result.registered ? "Windows 시작프로그램에 등록되어 있습니다." : "";
    } catch (error) { startup.textContent = errorText(error); }
  };
  void refreshStartup();

  for (const field of root.querySelectorAll<HTMLInputElement | HTMLSelectElement>("[data-key]")) {
    setValue(field, active);
    field.addEventListener("change", async () => {
      const key = field.dataset.key as string;
      const value = field instanceof HTMLInputElement ? field.checked : Number(field.value);
      field.disabled = true;
      try {
        active = await api.call<Settings>(key === "startWithWindows" ? "settings.startup" : "settings.update",
          key === "startWithWindows" ? { enabled: value } : { key, value });
        changed(active);
        status.textContent = "설정을 저장했습니다.";
        if (key === "startWithWindows") void refreshStartup();
      } catch (error) { status.textContent = errorText(error); }
      finally { setValue(field, active); field.disabled = false; }
    });
  }

  const hotkeys = root.querySelector<HTMLElement>(".ez-hotkeys")!;
  for (const group of hotkeyGroups) {
    const section = document.createElement("section");
    const heading = document.createElement("h3");
    heading.textContent = group.title;
    section.append(heading);
    const fields = document.createElement("div");
    fields.className = "ez-hotkey-grid";
    for (const [key, title] of group.actions) {
      const label = document.createElement("span");
      const button = document.createElement("button");
      label.textContent = title;
      button.type = "button";
      button.textContent = displayGesture(active[key] ?? none);
      button.addEventListener("click", async () => {
        const update = await chooseGesture(title, active[key] ?? none);
        if (!update) return;
        button.disabled = true;
        try {
          await applyShortcuts({ ...active, [key]: update });
          try {
            active = await api.call<Settings>("settings.update", { key, value: update });
          } catch (error) {
            await applyShortcuts(active).catch(() => undefined);
            throw error;
          }
          changed(active);
          button.textContent = displayGesture(active[key]);
          status.textContent = "단축키를 저장했습니다.";
        } catch (error) { status.textContent = errorText(error); }
        finally { button.disabled = false; }
      });
      fields.append(label, button);
    }
    section.append(fields);
    hotkeys.append(section);
  }
  const notice = document.createElement("p");
  notice.textContent = "PrintScreen 단축키가 Windows 화면 캡처와 충돌하면 Windows 설정의 블루투스 및 장치 > 키보드 > Print screen 키를 사용하여 화면 캡처 열기 옵션을 끄세요.";
  const keyboard = document.createElement("button");
  keyboard.type = "button";
  keyboard.textContent = "Windows PrintScreen 설정 열기";
  keyboard.addEventListener("click", () => api.call("settings.keyboard").catch(error => { status.textContent = errorText(error); }));
  hotkeys.append(notice, keyboard);
  renderUpdates(root.querySelector(".ez-settings")!);
}
