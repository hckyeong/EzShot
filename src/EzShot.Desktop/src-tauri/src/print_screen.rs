use crate::{host::Result, shortcuts};
use std::{cell::RefCell, ptr::null};
use tauri::{AppHandle, Emitter};
use tauri_plugin_global_shortcut::{Modifiers, Shortcut};
use windows_sys::Win32::{
    Foundation::{LPARAM, LRESULT, WPARAM},
    System::LibraryLoader::GetModuleHandleW,
    UI::{Input::KeyboardAndMouse::GetAsyncKeyState, WindowsAndMessaging::*},
};

thread_local! {
    static HOOK: RefCell<Option<KeyboardHook>> = const { RefCell::new(None) };
}

#[derive(Default)]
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

#[derive(Default)]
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
            0x1b => {
                let (_, dispatch) = self.escape.route(released, self.recording);
                (!released && self.recording, dispatch)
            }
            _ => (false, false),
        }
    }

    // 녹화 Esc 또는 PrintScreen 중 하나라도 사용하면 공용 훅을 유지합니다.
    fn needed(&self, has_bindings: bool) -> bool {
        self.recording || has_bindings
    }
}

struct KeyboardHook {
    handle: HHOOK,
    app: AppHandle,
    bindings: Vec<(Shortcut, String)>,
    routing: Routing,
}
impl Drop for KeyboardHook {
    // 해당 UI 스레드에서 설치한 저수준 훅을 등록 해제합니다.
    fn drop(&mut self) {
        if !self.handle.is_null() {
            unsafe {
                UnhookWindowsHookEx(self.handle);
            }
        }
    }
}

// PrintScreen 설정만 교체하고 녹화 중 Esc 상태와 진행 중인 눌림은 유지합니다.
pub async fn replace(app: &AppHandle, bindings: Vec<(Shortcut, String)>) -> Result<()> {
    configure(app, Some(bindings), None).await
}

// 녹화 Esc만 켜거나 끄고 기존 PrintScreen 설정은 그대로 유지합니다.
pub async fn recording_escape(app: &AppHandle, enabled: bool) -> Result<()> {
    configure(app, None, Some(enabled)).await
}

// UI 스레드에서 두 입력의 공용 훅을 교체하며 설치·해제 실패 시 기존 상태를 보존합니다.
async fn configure(
    app: &AppHandle,
    bindings: Option<Vec<(Shortcut, String)>>,
    recording: Option<bool>,
) -> Result<()> {
    let (send, receive) = tokio::sync::oneshot::channel();
    let owner = app.clone();
    app.run_on_main_thread(move || {
        let result = HOOK.with(|slot| {
            let mut current = slot.borrow_mut();
            let wanted_bindings = bindings.unwrap_or_else(|| {
                current
                    .as_ref()
                    .map(|hook| hook.bindings.clone())
                    .unwrap_or_default()
            });
            let wanted_recording = recording
                .unwrap_or_else(|| current.as_ref().is_some_and(|hook| hook.routing.recording));
            let wanted = Routing {
                recording: wanted_recording,
                ..Default::default()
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
            if let Some(hook) = current.as_mut() {
                hook.bindings = wanted_bindings;
                hook.routing.recording = wanted_recording;
                return Ok(());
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
            *current = Some(KeyboardHook {
                handle,
                app: owner,
                bindings: wanted_bindings,
                routing: wanted,
            });
            Ok(())
        });
        let _ = send.send(result);
    })
    .map_err(|error| format!("단축키 등록 스레드에 전달하지 못했습니다. {error}"))?;
    receive
        .await
        .map_err(|_| "단축키 등록이 완료되기 전에 창이 종료되었습니다.")?
}

// 앱 종료 때 입력 훅의 수명을 명시적으로 끝냅니다.
pub fn clear() {
    HOOK.with(|slot| {
        slot.borrow_mut().take();
    });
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

// 등록된 PrintScreen과 녹화 Esc만 판정하고 실행·알림은 훅 콜백 밖으로 전달합니다.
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
        if dispatch {
            let app = hook.app.clone();
            tauri::async_runtime::spawn(async move {
                if let Some(action) = action {
                    shortcuts::dispatch_action(&app, &action);
                } else {
                    let _ = app.emit_to("recording", "ezshot:recording-escape", ());
                    let _ = app.emit_to("main", "ezshot:recording-escape", ());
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
        assert_eq!(state.route(0x1b, true, false), (false, false));
        state.recording = false;
        assert!(state.needed(true));
        assert!(!state.needed(false));
        assert_eq!(state.route(0x1b, false, true), (false, false));
        assert_eq!(state.route(0x2c, true, false), (true, false));
        assert_eq!(state.route(0x2c, false, true), (true, true));
    }
}
