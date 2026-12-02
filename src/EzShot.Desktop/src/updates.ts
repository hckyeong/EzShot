import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";

type UpdateStatus = { currentVersion: string; availableVersion: string | null; phase: string; message: string; downloaded: number; total: number };
let current: UpdateStatus = { currentVersion: "", availableVersion: null, phase: "idle", message: "업데이트 정보를 읽고 있습니다.", downloaded: 0, total: 0 };
const views = new Map<HTMLElement, () => void>();

// 설정창이 교체되면 구독을 제거하고 살아 있는 업데이트 표시만 갱신합니다.
function update(status: UpdateStatus): void {
  current = status;
  for (const [root, draw] of views) { if (root.isConnected) draw(); else views.delete(root); }
}

// 오류는 해당 설정에만 표시하고 캡처나 편집창의 포커스를 가져오지 않습니다.
async function check(): Promise<void> {
  try { update(await invoke<UpdateStatus>("update_check")); }
  catch (error) { update({ ...current, phase: "error", message: String(error) }); }
}

// 최초 진입 후 및 5분마다 확인하며 자동 설치나 앱 강제 종료는 하지 않습니다.
export async function startUpdates(showSettings: () => void, shell: HTMLElement): Promise<() => void> {
  const notice = document.createElement("button");
  notice.className = "ez-update-notice";
  notice.type = "button";
  notice.hidden = true;
  notice.addEventListener("click", showSettings);
  shell.append(notice);
  // 최신 버전 알림은 데이터가 확인된 경우에만 짧게 표시합니다.
  const draw = () => { notice.hidden = !current.availableVersion; notice.textContent = `새 버전 ${current.availableVersion ?? ""} · 업데이트`; };
  views.set(notice, draw);
  const off = await listen<UpdateStatus>("ezshot:update-status", event => update(event.payload));
  try { update(await invoke<UpdateStatus>("update_status")); }
  catch (error) { update({ ...current, phase: "error", message: String(error) }); }
  const initial = window.setTimeout(() => { void check(); }, 15000);
  const repeat = window.setInterval(() => { if (!["checking", "downloading", "installing"].includes(current.phase)) void check(); }, 300000);
  return () => { clearTimeout(initial); clearInterval(repeat); off(); views.delete(notice); notice.remove(); };
}

// 설정에서 버전 확인·다운로드 진행·사용자가 선택한 설치를 한 그룹으로 제공합니다.
export function renderUpdates(parent: HTMLElement): void {
  const group = document.createElement("section");
  group.className = "ez-setting-group ez-updates";
  group.innerHTML = '<h2>프로그램 업데이트</h2><div class="ez-settings-inner"><p data-version></p><p data-update-state role="status"></p><progress hidden max="100"></progress><div class="ez-update-actions"><button type="button" data-check>업데이트 확인</button><button type="button" data-install hidden>다운로드 · 설치</button></div><p class="ez-caption">새 버전은 자동으로 확인합니다. 설치 전에 진행 중인 캡처·편집 작업을 저장해 주세요.</p></div>';
  parent.append(group);
  const checkButton = group.querySelector<HTMLButtonElement>("[data-check]")!;
  const installButton = group.querySelector<HTMLButtonElement>("[data-install]")!;
  const progress = group.querySelector<HTMLProgressElement>("progress")!;
  // 서버의 버전과 메시지는 HTML로 해석하지 않고 텍스트로만 표시합니다.
  const draw = () => {
    group.querySelector("[data-version]")!.textContent = current.currentVersion ? `현재 버전 ${current.currentVersion}` : "버전 확인 중";
    group.querySelector("[data-update-state]")!.textContent = current.message;
    const busy = ["checking", "downloading", "installing"].includes(current.phase);
    checkButton.disabled = busy;
    installButton.disabled = busy;
    installButton.hidden = !current.availableVersion;
    progress.hidden = current.phase !== "downloading";
    progress.value = current.total ? current.downloaded / current.total * 100 : 0;
  };
  views.set(group, draw); draw();
  checkButton.addEventListener("click", () => { void check(); });
  installButton.addEventListener("click", () => {
    installButton.disabled = true;
    void invoke<UpdateStatus>("update_install").then(update).catch(error => update({ ...current, phase: "error", message: String(error) }));
  });
  void invoke<UpdateStatus>("update_status").then(update).catch(() => undefined);
}
