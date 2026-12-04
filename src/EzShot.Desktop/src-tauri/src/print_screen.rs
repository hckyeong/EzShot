use crate::{host::Result, shortcuts};
use std::{cell::RefCell, ptr::null, sync::{Mutex, OnceLock, mpsc}, thread::{self, JoinHandle}};
use tauri::AppHandle;
use tauri_plugin_global_shortcut::{Modifiers, Shortcut};
use windows_sys::Win32::{
    Foundation::{LPARAM, LRESULT, WPARAM},
    System::{LibraryLoader::GetModuleHandleW, Threading::GetCurrentThreadId},
    UI::{Input::KeyboardAndMouse::GetAsyncKeyState, WindowsAndMessaging::*},
};

thread_local! {
    static HOOK: RefCell<Option<KeyboardHook>> = const { RefCell::new(None) };
}

#[derive(Clone, Default)]
struct PressState {
    active: bool,
}
impl PressState {
    // 일치한 첫 눌림만 실행하고 대응하는 키 뗌과 자동 반복을 함께 소비합니다.
    fn route(&mut self, released: bool, matched: bool) -> (bool, bool) {
        if released {
            return (std::mem::take(&mut self.active), false);
        }
        if self.active {
            return (true, false);
        }
        if matched {
            self.active = true;
            return (true, true);
        }
        (false, false)
    }
}

#[derive(Clone, Default)]
struct Routing {
    print: PressState,
    escape: PressState,
    recording: bool,
}
impl Routing {
    // 녹화 Esc는 수식키 일치 여부를 사용하지 않고 두 키의 눌림 수명을 독립 처리합니다.
    fn route(&mut self, key: u32, released: bool, matched: bool) -> (bool, bool) {
        match key {
            0x2c => self.print.route(released, matched),
            0x1b => self.escape.route(released, self.recording),
            _ => (false, false),
        }
    }

    // 녹화 종료 뒤에도 소비한 키를 뗄 때까지 공용 훅을 유지합니다.
    fn needed(&self, has_bindings: bool) -> bool {
        self.recording || has_bindings || self.escape.active || self.print.active
    }
}

struct KeyboardHook {
    handle: HHOOK,
    app: AppHandle,
    bindings: Vec<(Shortcut, String)>,
    routing: Routing,
    session: u64,
}
impl Drop for KeyboardHook {
    // 입력 전용 스레드에서 설치한 저수준 훅을 등록 해제합니다.
    fn drop(&mut self) {
        if !self.handle.is_null() {
            unsafe {
                UnhookWindowsHookEx(self.handle);
            }
        }
    }
}

const WAKE: u32 = WM_APP + 0x43;
static WORKER: OnceLock<Mutex<Option<HookThread>>> = OnceLock::new();
enum Command {
    Configure { app: AppHandle, bindings: Option<Vec<(Shortcut, String)>>, recording: Option<(bool, u64)>, reply: tokio::sync::oneshot::Sender<Result<()>> },
    Quit,
    #[cfg(test)]
    Probe(mpsc::Sender<u32>),
}
struct HookThread { sender: mpsc::Sender<Command>, id: u32, worker: JoinHandle<()> }
impl HookThread {
    // UI·웹뷰 생성과 독립된 스레드에서만 키보드 훅과 Windows 메시지 큐를 소유합니다.
    fn start() -> Result<Self> {
        let (sender, receiver) = mpsc::channel();
        let (ready, started) = mpsc::sync_channel(1);
        let worker = thread::Builder::new().name("ezshot-keyboard".into()).spawn(move || {
            let mut message: MSG = unsafe { std::mem::zeroed() };
            unsafe { PeekMessageW(&mut message, std::ptr::null_mut(), 0, 0, PM_NOREMOVE); }
            let id = unsafe { GetCurrentThreadId() };
            if ready.send(id).is_err() { return; }
            'pump: loop {
                if unsafe { GetMessageW(&mut message, std::ptr::null_mut(), 0, 0) } <= 0 { break; }
                if message.message == WAKE {
                    while let Ok(command) = receiver.try_recv() {
                        match command {
                            Command::Configure { app, bindings, recording, reply } => { let _ = reply.send(apply(app, bindings, recording)); }
                            Command::Quit => break 'pump,
                            #[cfg(test)]
                            Command::Probe(reply) => { let _ = reply.send(id); }
                        }
                    }
                } else { unsafe { TranslateMessage(&message); DispatchMessageW(&message); } }
            }
            HOOK.with(|slot| { slot.borrow_mut().take(); });
        }).map_err(|error| format!("입력 스레드를 시작할 수 없습니다. {error}"))?;
        let id = started.recv().map_err(|_| "입력 스레드가 준비되지 않았습니다.")?;
        Ok(Self { sender, id, worker })
    }
    // 제어 명령만 큐에 넣으며 키보드 입력과 긴 앱 작업을 이 스레드에 적재하지 않습니다.
    fn send(&self, command: Command) -> Result<()> {
        self.sender.send(command).map_err(|_| "입력 스레드가 종료되었습니다.")?;
        if unsafe { PostThreadMessageW(self.id, WAKE, 0, 0) } == 0 {
            return Err(format!("입력 스레드를 깨울 수 없습니다. {}", std::io::Error::last_os_error()));
        }
        Ok(())
    }
    // 종료 명령 처리 후 같은 스레드에서 훅을 해제한 것을 확인합니다.
    fn stop(self) {
        let _ = self.send(Command::Quit);
        let _ = self.worker.join();
    }
}

// PrintScreen 설정만 교체하고 녹화 중 Esc 상태와 진행 중인 눌림은 유지합니다.
pub async fn replace(app: &AppHandle, bindings: Vec<(Shortcut, String)>) -> Result<()> {
    configure(app, Some(bindings), None).await
}

// 해당 촬영 세션의 Esc만 켜거나 끄고 기존 PrintScreen 설정은 유지합니다.
pub async fn recording_escape(app: &AppHandle, enabled: bool, session: u64) -> Result<()> {
    configure(app, None, Some((enabled, session))).await
}

// 창 처리 스레드를 거치지 않고 입력 전용 스레드에 등록 변경을 전달합니다.
async fn configure(app: &AppHandle, bindings: Option<Vec<(Shortcut, String)>>, recording: Option<(bool, u64)>) -> Result<()> {
    let (reply, receive) = tokio::sync::oneshot::channel();
    {
        let mut worker = WORKER.get_or_init(|| Mutex::new(None)).lock().map_err(|_| "입력 스레드 상태가 손상되었습니다.")?;
        if worker.is_none() { *worker = Some(HookThread::start()?); }
        worker.as_ref().unwrap().send(Command::Configure { app: app.clone(), bindings, recording, reply })?;
    }
    receive.await.map_err(|_| "단축키 등록이 완료되기 전에 입력 스레드가 종료되었습니다.")?
}

// 녹화 시작에는 훅 우선순위를 갱신하고 소비 중인 키와 이전 단축키를 보존합니다.
fn apply(app: AppHandle, bindings: Option<Vec<(Shortcut, String)>>, recording: Option<(bool, u64)>) -> Result<()> {
    HOOK.with(|slot| {
            let mut current = slot.borrow_mut();
            let wanted_bindings = bindings.unwrap_or_else(|| {
                current
                    .as_ref()
                    .map(|hook| hook.bindings.clone())
                    .unwrap_or_default()
            });
            let wanted_recording = recording.map(|value| value.0)
                .unwrap_or_else(|| current.as_ref().is_some_and(|hook| hook.routing.recording));
            let wanted = Routing {
                recording: wanted_recording,
                ..current.as_ref().map(|hook| hook.routing.clone()).unwrap_or_default()
            };
            if !wanted.needed(!wanted_bindings.is_empty()) {
                if let Some(hook) = current.as_mut() {
                    if unsafe { UnhookWindowsHookEx(hook.handle) } == 0 {
                        return Err(format!(
                            "입력 훅을 해제할 수 없습니다. {}",
                            std::io::Error::last_os_error()
                        ));
                    }
                    hook.handle = std::ptr::null_mut();
                }
                current.take();
                return Ok(());
            }
            let promote = wanted_recording && current.as_ref().is_some_and(|hook| !hook.routing.recording);
            if !promote {
                if let Some(hook) = current.as_mut() {
                    hook.bindings = wanted_bindings;
                    hook.routing = wanted;
                    if let Some((_, session)) = recording { hook.session = session; }
                    return Ok(());
                }
            }
            let handle = unsafe {
                SetWindowsHookExW(WH_KEYBOARD_LL, Some(callback), GetModuleHandleW(null()), 0)
            };
            if handle.is_null() {
                return Err(format!(
                    "PrintScreen·녹화 Esc 입력 훅을 등록할 수 없습니다. {}",
                    std::io::Error::last_os_error()
                ));
            }
            if let Some(previous) = current.as_mut() {
                if unsafe { UnhookWindowsHookEx(previous.handle) } == 0 {
                    let error = std::io::Error::last_os_error();
                    unsafe { UnhookWindowsHookEx(handle) };
                    return Err(format!("녹화 입력 우선순위를 갱신할 수 없습니다. {error}"));
                }
                previous.handle = std::ptr::null_mut();
            }
            let session = recording.map(|value| value.1).unwrap_or_else(|| current.as_ref().map(|hook| hook.session).unwrap_or(0));
            *current = Some(KeyboardHook {
                handle,
                app,
                bindings: wanted_bindings,
                routing: wanted,
                session,
            });
            Ok(())
        })
}

// 앱 종료 때 전용 스레드와 그 스레드의 훅을 함께 회수합니다.
pub fn clear() {
    if let Some(slot) = WORKER.get() {
        if let Ok(mut current) = slot.lock() {
            if let Some(worker) = current.take() { drop(current); worker.stop(); }
        }
    }
}

// PrintScreen의 현재 수식키만 확인하며 다른 키의 내용은 보관하지 않습니다.
fn modifiers() -> Modifiers {
    let mut mods = Modifiers::empty();
    for (key, flag) in [
        (0x11, Modifiers::CONTROL),
        (0x10, Modifiers::SHIFT),
        (0x12, Modifiers::ALT),
        (0x5b, Modifiers::SUPER),
        (0x5c, Modifiers::SUPER),
    ] {
        if unsafe { GetAsyncKeyState(key) } < 0 {
            mods.insert(flag);
        }
    }
    mods
}

// 등록된 키만 소비하고 녹화 중지는 웹뷰를 통하지 않는 작업자에게 즉시 전달합니다.
unsafe extern "system" fn callback(code: i32, message: WPARAM, data: LPARAM) -> LRESULT {
    if code < 0
        || data == 0
        || !matches!(
            message as u32,
            WM_KEYDOWN | WM_SYSKEYDOWN | WM_KEYUP | WM_SYSKEYUP
        )
    {
        return unsafe { CallNextHookEx(std::ptr::null_mut(), code, message, data) };
    }
    let key = unsafe { &*(data as *const KBDLLHOOKSTRUCT) };
    if !matches!(key.vkCode, 0x2c | 0x1b) {
        return unsafe { CallNextHookEx(std::ptr::null_mut(), code, message, data) };
    }
    let released = matches!(message as u32, WM_KEYUP | WM_SYSKEYUP);
    let handled = HOOK.with(|slot| {
        let Ok(mut slot) = slot.try_borrow_mut() else {
            return false;
        };
        let Some(hook) = slot.as_mut() else {
            return false;
        };
        let action = if key.vkCode == 0x2c {
            let mods = modifiers();
            hook.bindings
                .iter()
                .find(|(key, _)| key.mods == mods)
                .map(|(_, action)| action.clone())
        } else {
            None
        };
        let (handled, dispatch) = hook.routing.route(key.vkCode, released, action.is_some());
        if !hook.routing.needed(!hook.bindings.is_empty()) {
            let app = hook.app.clone();
            tauri::async_runtime::spawn(async move {
                let _ = configure(&app, None, None).await;
            });
        }
        if dispatch {
            let app = hook.app.clone();
            let session = hook.session;
            tauri::async_runtime::spawn(async move {
                if let Some(action) = action {
                    shortcuts::dispatch_action(&app, &action);
                } else {
                    crate::recording_control::escape(&app, session).await;
                }
            });
        }
        handled
    });
    if handled {
        1
    } else {
        unsafe { CallNextHookEx(std::ptr::null_mut(), code, message, data) }
    }
}

#[cfg(test)]
mod tests {
    use super::{PressState, Routing};
    // 일치하지 않은 입력은 통과하고 일치한 눌림·반복·키 뗌은 한 작업으로 묶습니다.
    #[test]
    fn print_screen_consumes_only_matched_press_cycle() {
        let mut state = PressState::default();
        assert_eq!(state.route(false, false), (false, false));
        assert_eq!(state.route(true, false), (false, false));
        assert_eq!(state.route(false, true), (true, true));
        assert_eq!(state.route(false, true), (true, false));
        assert_eq!(state.route(true, false), (true, false));
        assert_eq!(state.route(false, true), (true, true));
    }

    // 녹화 Esc는 수식키 판정과 무관하며 PrintScreen 눌림과 등록 수명을 공유하지 않습니다.
    #[test]
    fn recording_escape_and_print_screen_are_independent() {
        let mut state = Routing::default();
        assert_eq!(state.route(0x1b, false, true), (false, false));
        assert!(!state.needed(false));
        state.recording = true;
        assert!(state.needed(false));
        assert_eq!(state.route(0x1b, false, false), (true, true));
        assert_eq!(state.route(0x2c, false, true), (true, true));
        assert_eq!(state.route(0x1b, false, false), (true, false));
        assert_eq!(state.route(0x2c, false, true), (true, false));
        assert_eq!(state.route(0x1b, true, false), (true, false));
        state.recording = false;
        assert!(state.needed(true));
        assert!(state.needed(false));
        assert_eq!(state.route(0x1b, false, true), (false, false));
        assert_eq!(state.route(0x2c, true, false), (true, false));
        assert!(!state.needed(false));
        assert_eq!(state.route(0x2c, false, true), (true, true));
    }

    // 중지 처리가 끝나도 같은 Esc의 반복과 키 뗌은 다른 앱으로 새지 않습니다.
    #[test]
    fn recording_escape_consumes_release_after_stop() {
        let mut state = Routing { recording: true, ..Default::default() };
        assert_eq!(state.route(0x1b, false, false), (true, true));
        state.recording = false;
        assert!(state.needed(false));
        assert_eq!(state.route(0x1b, false, false), (true, false));
        assert_eq!(state.route(0x1b, true, false), (true, false));
        assert!(!state.needed(false));
        assert_eq!(state.route(0x1b, false, false), (false, false));
        assert_eq!(state.route(0x1b, true, false), (false, false));
    }

    // 녹화 중에도 Esc·PrintScreen 이외의 입력은 가로채지 않습니다.
    #[test]
    fn recording_leaves_other_keys_untouched() {
        let mut state = Routing { recording: true, ..Default::default() };
        for key in [0x0d, 0x41, 0x10, 0x11, 0x12] {
            assert_eq!(state.route(key, false, true), (false, false));
            assert_eq!(state.route(key, true, true), (false, false));
        }
    }

    // 창 스레드가 대기 중이어도 별도 메시지 큐가 처리되고 종료 시 작업자가 회수됩니다.
    #[test]
    fn keyboard_pump_runs_on_independent_thread() {
        let worker = super::HookThread::start().unwrap();
        let (send, receive) = std::sync::mpsc::channel();
        worker.send(super::Command::Probe(send)).unwrap();
        let id = receive.recv_timeout(std::time::Duration::from_millis(500)).unwrap();
        assert_ne!(id, unsafe { windows_sys::Win32::System::Threading::GetCurrentThreadId() });
        worker.stop();
    }

}
