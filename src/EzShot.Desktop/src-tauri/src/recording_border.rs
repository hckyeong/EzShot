use crate::host::Result;
use std::{cell::{Cell, RefCell}, ptr::null_mut};
use tauri::{AppHandle, WebviewWindow};
use windows_sys::Win32::{
    Foundation::HWND,
    UI::{
        Accessibility::{HWINEVENTHOOK, SetWinEventHook, UnhookWinEvent},
        WindowsAndMessaging::*,
    },
};

thread_local! {
    static BORDER: RefCell<Option<BorderGuard>> = const { RefCell::new(None) };
}

const RAISE_FLAGS: SET_WINDOW_POS_FLAGS = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;

struct BorderGuard {
    window: HWND,
    hooks: Vec<HWINEVENTHOOK>,
    known_above: Cell<HWND>,
}
impl Drop for BorderGuard {
    // 녹화 표시 창이 닫히면 같은 스레드에서 모든 창 감시를 해제합니다.
    fn drop(&mut self) {
        for hook in self.hooks.drain(..) {
            unsafe { UnhookWinEvent(hook) };
        }
    }
}

// 녹화 표시 창의 UI 스레드에서 비활성 표시와 최상위 유지 감시를 함께 연결합니다.
pub async fn attach(app: &AppHandle, window: &WebviewWindow) -> Result<()> {
    let handle = window.hwnd().map_err(|error| format!("녹화 테두리 창을 확인할 수 없습니다. {error}"))?.0 as usize;
    let (send, receive) = tokio::sync::oneshot::channel();
    app.run_on_main_thread(move || {
        let _ = send.send(watch(handle as HWND));
    }).map_err(|error| format!("녹화 테두리 감시를 시작할 수 없습니다. {error}"))?;
    receive.await.map_err(|_| "녹화 테두리 감시가 시작되기 전에 창이 종료되었습니다.".to_owned())?
}

// 숨겨진 테두리를 활성화 없이 표시하고 앞창·겹침 순서 변경만 감시합니다.
fn watch(window: HWND) -> Result<()> {
    if unsafe { IsWindow(window) } == 0 {
        return Err("녹화 테두리 창이 종료되었습니다.".into());
    }
    let mut guard = BorderGuard { window, hooks: Vec::new(), known_above: Cell::new(null_mut()) };
    for (first, last) in [
        (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND),
        (EVENT_OBJECT_SHOW, EVENT_OBJECT_REORDER),
    ] {
        let hook = unsafe { SetWinEventHook(first, last, null_mut(), Some(changed), 0, 0, WINEVENT_OUTOFCONTEXT) };
        if hook.is_null() {
            return Err(format!("녹화 테두리의 최상위 감시를 등록할 수 없습니다. {}", std::io::Error::last_os_error()));
        }
        guard.hooks.push(hook);
    }
    // 일반 창의 show()는 활성화하므로 비활성 표시와 최상위 배치를 한 번에 적용합니다.
    if unsafe { SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, RAISE_FLAGS | SWP_SHOWWINDOW) } == 0 {
        return Err(format!("녹화 테두리를 표시할 수 없습니다. {}", std::io::Error::last_os_error()));
    }
    guard.known_above.set(visible_above(window));
    BORDER.with(|slot| *slot.borrow_mut() = Some(guard));
    Ok(())
}

// 표시 창의 수명이 끝나면 감시 훅도 함께 정리합니다.
pub fn clear() {
    BORDER.with(|slot| { slot.borrow_mut().take(); });
}

// 키 입력·커서 변화는 무시하고 창 표시와 데스크톱 자식의 겹침 순서만 받습니다.
fn relevant(event: u32, window: HWND, own: HWND, object: i32, child: i32) -> bool {
    !window.is_null() && window != own && (event == EVENT_SYSTEM_FOREGROUND || child == 0 && (
        matches!(event, EVENT_OBJECT_SHOW | EVENT_OBJECT_REORDER) && object == OBJID_WINDOW ||
        event == EVENT_OBJECT_REORDER && object == OBJID_CLIENT && window == unsafe { GetDesktopWindow() }))
}

// 녹화 테두리 바로 위에 있는 표시 창을 찾아 실제 순서 변화를 구분합니다.
fn visible_above(window: HWND) -> HWND {
    unsafe {
        let mut above = GetWindow(window, GW_HWNDPREV);
        while !above.is_null() {
            if IsWindowVisible(above) != 0 { return above; }
            above = GetWindow(above, GW_HWNDPREV);
        }
        null_mut()
    }
}

// 포커스·크기·좌표·소유 창 순서는 그대로 두고 빨간선의 겹침 순서만 올립니다.
fn raise(window: HWND) -> Result<()> {
    if unsafe { SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, RAISE_FLAGS) } == 0 {
        Err(format!("녹화 테두리를 최상위로 유지할 수 없습니다. {}", std::io::Error::last_os_error()))
    } else { Ok(()) }
}

// 다른 창이 위에 표시된 경우에만 녹화 테두리 순서를 복구합니다.
unsafe extern "system" fn changed(_hook: HWINEVENTHOOK, event: u32, window: HWND, object: i32, child: i32, _thread: u32, _time: u32) {
    BORDER.with(|slot| {
        let Ok(slot) = slot.try_borrow() else { return; };
        let Some(guard) = slot.as_ref() else { return; };
        if !relevant(event, window, guard.window, object, child) || unsafe { IsWindowVisible(guard.window) } == 0 { return; }
        let above = visible_above(guard.window);
        let topmost = unsafe { GetWindowLongPtrW(guard.window, GWL_EXSTYLE) } & WS_EX_TOPMOST as isize != 0;
        if (!topmost || !above.is_null() && above != guard.known_above.get()) && raise(guard.window).is_err() {
            return;
        }
        // Windows가 일반 창보다 위에 두는 시스템 창과 자신의 재배치 알림에 반복 반응하지 않습니다.
        guard.known_above.set(visible_above(guard.window));
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{Duration, Instant};
    use windows_sys::Win32::Foundation::RECT;

    // 자신의 순서 변경과 커서·자식 요소 이벤트는 반복 재표시로 이어지지 않습니다.
    #[test]
    fn border_filters_unrelated_events() {
        let own = 1usize as HWND;
        let other = 2usize as HWND;
        assert!(relevant(EVENT_SYSTEM_FOREGROUND, other, own, 0, 0));
        assert!(relevant(EVENT_OBJECT_SHOW, other, own, OBJID_WINDOW, 0));
        assert!(relevant(EVENT_OBJECT_REORDER, other, own, OBJID_WINDOW, 0));
        assert!(!relevant(EVENT_OBJECT_SHOW, own, own, OBJID_WINDOW, 0));
        assert!(!relevant(EVENT_OBJECT_SHOW, other, own, OBJID_CARET, 0));
        assert!(!relevant(EVENT_OBJECT_SHOW, other, own, OBJID_WINDOW, 1));
        assert!(!relevant(EVENT_OBJECT_LOCATIONCHANGE, other, own, OBJID_WINDOW, 0));
        assert!(relevant(EVENT_OBJECT_REORDER, unsafe { GetDesktopWindow() }, own, OBJID_CLIENT, 0));
        assert!(!relevant(EVENT_OBJECT_REORDER, other, own, OBJID_CLIENT, 0));
        assert_ne!(RAISE_FLAGS & SWP_NOACTIVATE, 0);
    }

    struct TestWindow(HWND);
    impl Drop for TestWindow {
        // 검사에서 만든 화면 밖 창만 파괴합니다.
        fn drop(&mut self) { unsafe { DestroyWindow(self.0) }; }
    }
    // 가상 데스크톱 바깥에 포커스를 받지 않는 작은 검사 창을 만듭니다.
    fn offscreen() -> TestWindow {
        unsafe {
            let x = GetSystemMetrics(SM_XVIRTUALSCREEN) + GetSystemMetrics(SM_CXVIRTUALSCREEN) + 4096;
            let class: Vec<u16> = "STATIC\0".encode_utf16().collect();
            let window = TestWindow(CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, class.as_ptr(), class.as_ptr(), WS_POPUP,
                x, 0, 8, 8, null_mut(), null_mut(), null_mut(), null_mut()));
            assert!(!window.0.is_null());
            let mut rect = RECT::default();
            assert_ne!(GetWindowRect(window.0, &mut rect), 0);
            assert_eq!(rect.left, x);
            window
        }
    }
    // 검사 스레드의 창 알림만 처리하며 실제 키보드나 마우스 입력은 보내지 않습니다.
    fn pump_until(mut condition: impl FnMut() -> bool) {
        let start = Instant::now();
        loop {
            unsafe {
                let mut message = MSG::default();
                while PeekMessageW(&mut message, null_mut(), 0, 0, PM_REMOVE) != 0 {
                    assert!(start.elapsed() < Duration::from_secs(2), "창 순서 알림이 반복됩니다.");
                    TranslateMessage(&message); DispatchMessageW(&message);
                }
            }
            if condition() { return; }
            assert!(start.elapsed() < Duration::from_secs(2), "녹화 테두리 순서가 복구되지 않았습니다.");
            std::thread::sleep(Duration::from_millis(10));
        }
    }
    // Windows 시스템 표시 계층과 무관하게 검사 창 두 개의 상대 순서만 비교합니다.
    fn ahead(first: HWND, second: HWND) -> bool {
        unsafe {
            let mut previous = GetWindow(second, GW_HWNDPREV);
            while !previous.is_null() {
                if previous == first { return true; }
                previous = GetWindow(previous, GW_HWNDPREV);
            }
            false
        }
    }

    // 최초 표시부터 비활성을 유지하고 다른 최상위 창의 표시·재배치를 복구하며 감시를 회수합니다.
    #[test]
    fn border_restores_z_order_without_foreground_activation() {
        let border = offscreen();
        let other = offscreen();
        assert_eq!(unsafe { IsWindowVisible(border.0) }, 0);
        assert_ne!(unsafe { GetForegroundWindow() }, border.0);
        watch(border.0).unwrap();
        assert_ne!(unsafe { IsWindowVisible(border.0) }, 0);
        assert_ne!(unsafe { GetForegroundWindow() }, border.0);
        assert_ne!(unsafe { windows_sys::Win32::UI::Input::KeyboardAndMouse::GetActiveWindow() }, border.0);
        assert_ne!(unsafe { GetWindowLongPtrW(border.0, GWL_EXSTYLE) } & WS_EX_NOACTIVATE as isize, 0);
        unsafe { SetWindowPos(other.0, HWND_TOPMOST, 0, 0, 0, 0, RAISE_FLAGS | SWP_SHOWWINDOW) };
        pump_until(|| ahead(border.0, other.0));
        unsafe { SetWindowPos(other.0, HWND_TOPMOST, 0, 0, 0, 0, RAISE_FLAGS) };
        pump_until(|| ahead(border.0, other.0));
        assert_ne!(unsafe { GetForegroundWindow() }, border.0);
        clear();
        unsafe { SetWindowPos(other.0, HWND_TOPMOST, 0, 0, 0, 0, RAISE_FLAGS) };
        assert!(ahead(other.0, border.0));
    }
}
