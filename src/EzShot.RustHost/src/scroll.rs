// ShareX 스크롤 합성, Copyright (c) 2007–2026 ShareX Team.
// GPL-2.0-or-later 원본 ScrollingCaptureManager.CombineImages에서 파생했습니다.
// 원본 커밋 df5097520dffbfa1997d6556e38a6a6fb25a9fa5와 고지는 third_party/sharex에 있습니다.

use crate::{
    platform::{Frame, Target, encode_frame, read_frame, same_target},
    protocol::{Cancellation, HostResult},
    scroll_motion::{self, Difference},
};
use std::{
    thread,
    time::{Duration, Instant},
};
use windows::Win32::{
    Foundation::{LPARAM, POINT, WPARAM},
    UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};

const MAX_FRAMES: usize = 120;
const MAX_FRAME_PIXELS: usize = 8_500_000;
const MAX_OUTPUT_PIXELS: usize = 30_000_000;
const MAX_HEIGHT: usize = 60_000;
const MAX_WORKING: usize = 384 * 1024 * 1024;

struct Cursor(POINT);
impl Drop for Cursor {
    // 성공이나 실패 후에는 캡처가 옮긴 마우스 위치를 반환합니다.
    fn drop(&mut self) {
        let _ = unsafe { SetCursorPos(self.0.x, self.0.y) };
    }
}

// 확인된 Windows 창과 본문 이동 근거만 저장해 긴 캡처를 합성합니다.
pub fn take(target: Target, cancel: &Cancellation) -> HostResult<(Vec<u8>, Option<String>)> {
    let start = Instant::now();
    let mut saved = POINT::default();
    unsafe { GetCursorPos(&mut saved) }.map_err(crate::paths::windows_error)?;
    let _cursor = Cursor(saved);
    cancel.check()?;
    if !same_target(target) {
        return Err("SC-TARGET · 스크롤 캡처 대상이 변경되었습니다.".into());
    }
    unsafe {
        let _ = SetForegroundWindow(target.root);
    }
    if unsafe {
        SendMessageTimeoutW(
            target.root,
            WM_NULL,
            WPARAM(0),
            LPARAM(0),
            SMTO_BLOCK | SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT,
            2000,
            None,
        )
    }
    .0 == 0
    {
        return Err("SC-FOCUS · 스크롤 캡처 대상 창이 응답하지 않았습니다.".into());
    }
    check_target(target, cancel)?;
    unsafe { SetCursorPos(target.point.x, target.point.y) }.map_err(crate::paths::windows_error)?;
    let content = crate::scroll_target::Content::resolve(target, cancel)?;
    let width = content.rect.width as usize;
    let height = content.rect.height as usize;
    if width * height > MAX_FRAME_PIXELS || width < 2 || height < 4 {
        return Err("스크롤 캡처 영역 크기가 허용 범위를 벗어났습니다.".into());
    }
    let mut previous = read_frame(content.rect, cancel)?;
    let mut result = Frame {
        width,
        height,
        bgra: previous.bgra.clone(),
    };
    let mut accepted = 1;
    let mut body = Vec::new();
    let mut reason = None;
    while accepted < MAX_FRAMES {
        let step = (|| -> HostResult<Option<Frame>> {
            if start.elapsed() >= Duration::from_secs(180) {
                return Err("SC-LIMIT · 스크롤 캡처 시간 제한을 초과했습니다.".into());
            }
            content.revalidate(target, cancel)?;
            send_wheel(target, cancel)?;
            settle(target, cancel, Duration::from_millis(300))?;
            let mut current = read_frame(content.rect, cancel)?;
            let mut deadline = scroll_motion::deadline();
            let mut difference =
                scroll_motion::compare(&previous, &current, &body, cancel, deadline)?;
            if !matches!(difference, Difference::Moved { .. }) {
                let stationary = matches!(difference, Difference::Stationary);
                settle(target, cancel, Duration::from_millis(150))?;
                current = read_frame(content.rect, cancel)?;
                deadline = scroll_motion::deadline();
                difference = scroll_motion::compare(&previous, &current, &body, cancel, deadline)?;
                if stationary && matches!(difference, Difference::Stationary) {
                    if accepted != 1 {
                        return Ok(None);
                    }
                    return Err("SC-NOMOVE · 스크롤 이동 미확인 · 첫 화면만 촬영되었습니다.".into());
                }
            }
            let Difference::Moved { shift, anchors } = difference else {
                return Err(
                    "SC-OVERLAP · 본문 이동을 검증하지 못해 확보한 화면까지만 촬영합니다.".into(),
                );
            };
            content.revalidate(target, cancel)?;
            append(&mut result, &previous, &current, shift, cancel, deadline)?;
            body = anchors;
            Ok(Some(current))
        })();
        match step {
            Ok(Some(current)) => {
                previous = current;
                accepted += 1;
            }
            Ok(None) => break,
            Err(error) => {
                cancel.check()?;
                if error.starts_with("SC-CANCEL") {
                    return Err(error);
                }
                reason = Some(error);
                break;
            }
        }
    }
    if accepted == MAX_FRAMES {
        reason = Some("SC-LIMIT · 최대 스크롤 캡처 프레임 수에 도달했습니다.".into());
    }
    drop(previous);
    let final_started = Instant::now();
    let bytes = encode_frame(&result, cancel)?;
    if final_started.elapsed() > Duration::from_secs(30) {
        return Err("SC-STITCH-TIMEOUT · PNG 생성 시간 제한을 초과했습니다.".into());
    }
    Ok((bytes, reason))
}

// 전경·대상 프로세스·경계를 검사하고 Esc와 작업 취소를 같은 전이에서 확인합니다.
fn check_target(target: Target, cancel: &Cancellation) -> HostResult<()> {
    cancel.check()?;
    if unsafe { GetAsyncKeyState(VK_ESCAPE.0 as i32) } < 0 {
        return Err("SC-CANCEL · 스크롤 캡처가 취소되었습니다.".into());
    }
    if unsafe { GetForegroundWindow() } != target.root {
        return Err("SC-FOCUS · 스크롤 캡처 대상이 전경에서 벗어났습니다.".into());
    }
    if !same_target(target) {
        return Err("SC-TARGET · 스크롤 캡처 대상이 변경되었습니다.".into());
    }
    Ok(())
}

// 모디파이어가 눌리지 않고 선택한 창 아래에서만 기존 두 칸 휠을 보냅니다.
fn send_wheel(target: Target, cancel: &Cancellation) -> HostResult<()> {
    check_target(target, cancel)?;
    if [VK_SHIFT, VK_CONTROL, VK_MENU]
        .into_iter()
        .any(|key| unsafe { GetAsyncKeyState(key.0 as i32) } < 0)
    {
        return Err("SC-INPUT · Ctrl, Shift 또는 Alt 키를 놓아주세요.".into());
    }
    unsafe { SetCursorPos(target.point.x, target.point.y) }.map_err(crate::paths::windows_error)?;
    check_target(target, cancel)?;
    if crate::platform::root_window(unsafe { WindowFromPoint(target.point) }) != target.root {
        return Err("SC-TARGET · 스크롤 입력 지점이 대상 창과 달라졌습니다.".into());
    }
    let input = INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT {
                mouseData: (-240i32) as u32,
                dwFlags: MOUSEEVENTF_WHEEL,
                ..Default::default()
            },
        },
    };
    if unsafe { SendInput(&[input], std::mem::size_of::<INPUT>() as i32) } != 1 {
        return Err("SC-INPUT · 대상 창으로 스크롤 입력을 보낼 수 없습니다.".into());
    }
    Ok(())
}

// 고정 렌더 대기 중에도 전경과 취소를 검사합니다.
fn settle(target: Target, cancel: &Cancellation, length: Duration) -> HostResult<()> {
    let end = Instant::now() + length;
    while let Some(remaining) = end.checked_duration_since(Instant::now()) {
        check_target(target, cancel)?;
        thread::sleep(remaining.min(Duration::from_millis(25)));
    }
    check_target(target, cancel)
}

// 확정된 원본 본문 이동과 누적 화면을 대조한 뒤 기존 ShareX 행 범위만 추가합니다.
fn append(
    result: &mut Frame,
    previous: &Frame,
    frame: &Frame,
    shift: usize,
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<()> {
    let stride = frame.width * 4;
    let footer = retained_footer(result, frame, cancel)?;
    let added_height = result
        .height
        .checked_add(shift)
        .ok_or("SC-LIMIT · 합성 높이가 허용 범위를 초과했습니다.")?;
    if added_height > MAX_HEIGHT
        || frame.width * added_height > MAX_OUTPUT_PIXELS
        || (result.height + added_height + 2 * frame.height) * stride + 64 * 1024 > MAX_WORKING
    {
        return Err("SC-LIMIT · 스크롤 합성 크기가 허용 범위를 초과했습니다.".into());
    }
    let added_start = frame
        .height
        .checked_sub(shift + footer)
        .ok_or("SC-OVERLAP · 연결 가능한 원본 행이 부족합니다.")?;
    let keep = result.height - footer;
    if !scroll_motion::verify(result, previous, frame, shift, footer, cancel, deadline)? {
        return Err("SC-OVERLAP · 누적 화면의 이음 위치를 확인하지 못했습니다.".into());
    }
    let mut pixels = Vec::<u8>::new();
    pixels
        .try_reserve_exact(added_height * stride)
        .map_err(|_| "SC-LIMIT · 스크롤 합성 메모리를 확보할 수 없습니다.")?;
    for row in result.bgra[..keep * stride]
        .chunks_exact(stride)
        .chain(frame.bgra[added_start * stride..].chunks_exact(stride))
    {
        cancel.check()?;
        pixels.extend_from_slice(row);
    }
    cancel.check()?;
    result.bgra = pixels;
    result.height = added_height;
    Ok(())
}

// ShareX 누적 결과의 비교 범위와 같은 하단 행 여백을 결정합니다.
fn retained_footer(result: &Frame, current: &Frame, cancel: &Cancellation) -> HostResult<usize> {
    let side = (current.width / 20).max(50).min(current.width / 3) * 4;
    let stride = current.width * 4;
    let maximum = current.height / 3;
    let mut footer = (current.height / 10).max(50);
    for row in 0..=maximum {
        cancel.check()?;
        let a = (result.height - 1 - row) * stride;
        let b = (current.height - 1 - row) * stride;
        if result.bgra[a + side..a + stride - side] != current.bgra[b + side..b + stride - side] {
            footer += row;
            break;
        }
    }
    Ok(footer.min(maximum))
}
