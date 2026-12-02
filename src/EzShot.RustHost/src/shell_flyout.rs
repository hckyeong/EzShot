use crate::{protocol::{Cancellation, HostResult}, win};
use std::time::Duration;
use windows::{core::BOOL, Win32::{
    Foundation::{HWND, LPARAM},
    Graphics::Dwm::{DwmFlush, DwmGetWindowAttribute, DWMWA_CLOAKED},
    UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
}};

// 기존 앱처럼 시작 메뉴·검색·셸 팝업 프로세스만 닫기 대상으로 인정합니다.
fn is_shell_name(name: &str) -> bool {
    ["StartMenuExperienceHost.exe", "SearchHost.exe", "ShellExperienceHost.exe"]
        .iter().any(|candidate| name.eq_ignore_ascii_case(candidate))
}

// 창의 소유 프로세스가 명시한 Windows 셸 팝업인지 확인합니다.
fn is_shell_window(window: HWND) -> bool {
    let mut pid = 0;
    unsafe { GetWindowThreadProcessId(window, Some(&mut pid)); }
    win::process_image(pid).and_then(|path| path.file_name().map(|name| name.to_string_lossy().into_owned()))
        .is_some_and(|name| is_shell_name(&name))
}

// 숨기거나 다른 바탕화면에 가려진 창은 팝업 닫기 대상으로 세지 않습니다.
unsafe extern "system" fn visible_shell(window: HWND, context: LPARAM) -> BOOL {
    if !unsafe { IsWindowVisible(window) }.as_bool() { return BOOL(1); }
    let mut cloaked = 0u32;
    if unsafe { DwmGetWindowAttribute(window, DWMWA_CLOAKED, (&mut cloaked as *mut u32).cast(), 4) }.is_ok() && cloaked != 0 {
        return BOOL(1);
    }
    if is_shell_window(window) {
        unsafe { *(context.0 as *mut bool) = true; }
        return BOOL(0);
    }
    BOOL(1)
}

// 가시 셸 팝업 탐색 상태를 한 번의 동기 열거 동안만 빌려줍니다.
fn has_visible_shell() -> bool {
    let mut found = false;
    unsafe { let _ = EnumWindows(Some(visible_shell), LPARAM((&mut found as *mut bool) as isize)); }
    found
}

// 영역 선택 전에 열린 셸 팝업만 Esc로 닫고 데스크톱 합성이 안정될 때까지 기다립니다.
pub(crate) fn dismiss(cancel: &Cancellation) -> HostResult<()> {
    cancel.check()?;
    if !is_shell_window(unsafe { GetForegroundWindow() }) && !has_visible_shell() { return Ok(()); }
    let key = |flags| INPUT { r#type: INPUT_KEYBOARD, Anonymous: INPUT_0 { ki: KEYBDINPUT { wVk: VK_ESCAPE, dwFlags: flags, ..Default::default() } } };
    let inputs = [key(KEYBD_EVENT_FLAGS(0)), key(KEYEVENTF_KEYUP)];
    if unsafe { SendInput(&inputs, std::mem::size_of::<INPUT>() as i32) } != inputs.len() as u32 {
        return Err(format!("시작 메뉴를 닫기 위한 입력을 전송하지 못했습니다. {}", std::io::Error::last_os_error()));
    }
    for _ in 0..50 {
        cancel.check()?;
        unsafe { DwmFlush() }.map_err(|error| format!("시작 메뉴 닫기 후 화면 합성 대기 중 실패했습니다. {error}"))?;
        if !has_visible_shell() {
            std::thread::sleep(Duration::from_millis(80));
            cancel.check()?;
            unsafe { DwmFlush() }.map_err(|error| format!("시작 메뉴 닫기 후 화면 합성 대기 중 실패했습니다. {error}"))?;
            return Ok(());
        }
        std::thread::sleep(Duration::from_millis(16));
    }
    Err("시작 메뉴가 제한 시간 안에 닫히지 않았습니다.".into())
}

#[cfg(test)]
mod tests {
    use super::is_shell_name;
    // 일반 앱이나 비슷한 이름은 닫지 않고 세 Windows 셸 프로세스만 허용합니다.
    #[test]
    fn only_known_shell_flyouts_are_dismissed() {
        assert!(is_shell_name("startmenuexperiencehost.EXE"));
        assert!(is_shell_name("SearchHost.exe"));
        assert!(is_shell_name("ShellExperienceHost.exe"));
        assert!(!is_shell_name("explorer.exe"));
        assert!(!is_shell_name("SearchHost-helper.exe"));
    }
}
