// ShareX 스크롤 합성, Copyright (c) 2007–2026 ShareX Team.
// GPL-2.0-or-later 원본 ScrollingCaptureManager.CombineImages에서 파생했습니다.
// 원본 커밋 df5097520dffbfa1997d6556e38a6a6fb25a9fa5와 고지는 third_party/sharex에 있습니다.

use crate::{
    platform::{Frame, Target, encode_frame, read_frame, same_target},
    protocol::{Cancellation, HostResult},
    scroll_motion::{self, Anchor, Difference},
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

// 화면 수집 중단과 요청 취소를 분리하고 확보한 구간을 긴 PNG로 반환합니다.
pub fn take(
    target: Target,
    cancel: &Cancellation,
    stop: &Cancellation,
) -> HostResult<(Vec<u8>, Option<String>)> {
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
    check_target(target, cancel, stop)?;
    unsafe { SetCursorPos(target.point.x, target.point.y) }.map_err(crate::paths::windows_error)?;
    let content = crate::scroll_target::Content::resolve(target, cancel)?;
    let width = content.rect.width as usize;
    let height = content.rect.height as usize;
    if width * height > MAX_FRAME_PIXELS || width < 2 || height < 4 {
        return Err("스크롤 캡처 영역 크기가 허용 범위를 벗어났습니다.".into());
    }
    let first = read_frame(content.rect, cancel)?;
    let mut notches = 2;
    let (result, mut reason) = collect_frames(first, cancel, |previous, body| {
        content.revalidate(target, cancel)?;
        send_wheel(target, cancel, stop, notches)?;
        let started = Instant::now();
        let step = sample_movement(
            previous,
            body,
            cancel,
            || started.elapsed(),
            |delay| {
                settle(target, cancel, stop, delay)?;
                content.revalidate(target, cancel)?;
                read_frame(content.rect, cancel)
            },
        )?;
        if let Some(step) = &step {
            if let Some(body_height) = scroll_motion::moving_height(&step.anchors, step.shift) {
                notches = next_notches(notches, step.shift, body_height.min(height));
            }
        }
        content.revalidate(target, cancel)?;
        Ok(step)
    })?;
    let final_started = Instant::now();
    let bytes = encode_frame(&result, cancel)?;
    if final_started.elapsed() > Duration::from_secs(30) {
        reason.get_or_insert_with(|| {
            "PNG 생성에 시간이 걸렸지만 확보한 화면은 저장되었습니다.".into()
        });
    }
    Ok((bytes, reason))
}

struct ScrollStep {
    frame: Frame,
    shift: usize,
    anchors: Vec<Anchor>,
}

// 확인된 프레임만 원자적으로 합성하며 중단·이음 실패 시 마지막 완성 구간을 보존합니다.
fn collect_frames(
    mut previous: Frame,
    cancel: &Cancellation,
    mut next: impl FnMut(&Frame, &[Anchor]) -> HostResult<Option<ScrollStep>>,
) -> HostResult<(Frame, Option<String>)> {
    let start = Instant::now();
    let mut result = Frame {
        width: previous.width,
        height: previous.height,
        bgra: previous.bgra.clone(),
    };
    let mut accepted = 1;
    let mut body = Vec::new();
    let mut reason = None;
    while accepted < MAX_FRAMES {
        cancel.check()?;
        let step = (|| -> HostResult<Option<ScrollStep>> {
            if start.elapsed() >= Duration::from_secs(180) {
                return Err("SC-LIMIT · 스크롤 캡처 시간 제한을 초과했습니다.".into());
            }
            let Some(step) = next(&previous, &body)? else {
                if accepted == 1 {
                    return Err("SC-NOMOVE · 스크롤 이동 미확인 · 첫 화면만 촬영되었습니다.".into());
                }
                return Ok(None);
            };
            append(
                &mut result,
                &previous,
                &step.frame,
                step.shift,
                cancel,
                scroll_motion::deadline(),
            )?;
            Ok(Some(step))
        })();
        match step {
            Ok(Some(step)) => {
                previous = step.frame;
                body = step.anchors;
                accepted += 1;
            }
            Ok(None) => break,
            Err(error) => {
                cancel.check()?;
                reason = Some(if error.starts_with("SC-STOP") {
                    "SC-STOP · 스크롤 캡처를 중단하고 확보한 화면까지 저장했습니다.".into()
                } else {
                    error
                });
                break;
            }
        }
    }
    cancel.check()?;
    if accepted == MAX_FRAMES {
        reason = Some("SC-LIMIT · 최대 스크롤 캡처 프레임 수에 도달했습니다.".into());
    }
    Ok((result, reason))
}

// 짧게 표본을 읽고 동일한 본문 이동이 두 번 확인되면 고정 대기를 끝까지 하지 않습니다.
fn sample_movement(
    previous: &Frame,
    body: &[Anchor],
    cancel: &Cancellation,
    mut elapsed: impl FnMut() -> Duration,
    mut sample: impl FnMut(Duration) -> HostResult<Frame>,
) -> HostResult<Option<ScrollStep>> {
    let mut delay = Duration::from_millis(100);
    let mut last_shift = None;
    let mut stationary = false;
    loop {
        let frame = sample(delay)?;
        let difference =
            scroll_motion::compare(previous, &frame, body, cancel, scroll_motion::deadline())?;
        match difference {
            Difference::Moved { shift, anchors } => {
                if last_shift == Some(shift) {
                    return Ok(Some(ScrollStep {
                        frame,
                        shift,
                        anchors,
                    }));
                }
                last_shift = Some(shift);
                stationary = false;
            }
            Difference::Stationary => {
                if stationary && elapsed() >= Duration::from_millis(450) {
                    return Ok(None);
                }
                last_shift = None;
                stationary = true;
            }
            Difference::Uncertain => {
                last_shift = None;
                stationary = false;
            }
        }
        if elapsed() >= Duration::from_secs(1) {
            return Err(
                "SC-OVERLAP · 본문 이동을 검증하지 못해 확보한 화면까지만 촬영합니다.".into(),
            );
        }
        delay = Duration::from_millis(50);
    }
}

// 실제로 움직인 본문 높이의 절반을 목표로 하되 한 번에 두 배까지만 늘려 겹침을 남깁니다.
fn next_notches(current: u32, shift: usize, body_height: usize) -> u32 {
    if shift == 0 {
        return current;
    }
    ((u64::from(current) * body_height as u64 / 2 / shift as u64) as u32)
        .clamp(1, (current * 2).min(8))
}

// 요청 취소는 폐기하고 Esc·중단 요청은 확보한 화면을 보존하며 전경·창 경계도 확인합니다.
fn check_target(target: Target, cancel: &Cancellation, stop: &Cancellation) -> HostResult<()> {
    cancel.check()?;
    if stop.is_cancelled() || unsafe { GetAsyncKeyState(VK_ESCAPE.0 as i32) } < 0 {
        return Err("SC-STOP · 스크롤 캡처를 중단했습니다.".into());
    }
    if unsafe { GetForegroundWindow() } != target.root {
        return Err("SC-FOCUS · 스크롤 캡처 대상이 전경에서 벗어났습니다.".into());
    }
    if !same_target(target) {
        return Err("SC-TARGET · 스크롤 캡처 대상이 변경되었습니다.".into());
    }
    Ok(())
}

// 선택한 창에만 측정된 이동량에 맞춘 휠 입력을 보내고 중단 상태를 확인합니다.
fn send_wheel(
    target: Target,
    cancel: &Cancellation,
    stop: &Cancellation,
    notches: u32,
) -> HostResult<()> {
    check_target(target, cancel, stop)?;
    if [VK_SHIFT, VK_CONTROL, VK_MENU]
        .into_iter()
        .any(|key| unsafe { GetAsyncKeyState(key.0 as i32) } < 0)
    {
        return Err("SC-INPUT · Ctrl, Shift 또는 Alt 키를 놓아주세요.".into());
    }
    unsafe { SetCursorPos(target.point.x, target.point.y) }.map_err(crate::paths::windows_error)?;
    check_target(target, cancel, stop)?;
    if crate::platform::root_window(unsafe { WindowFromPoint(target.point) }) != target.root {
        return Err("SC-TARGET · 스크롤 입력 지점이 대상 창과 달라졌습니다.".into());
    }
    let input = INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT {
                mouseData: (-(notches as i32) * WHEEL_DELTA as i32) as u32,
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

// 짧은 표본 대기 중에도 25ms 간격으로 전경·중단·취소를 확인합니다.
fn settle(
    target: Target,
    cancel: &Cancellation,
    stop: &Cancellation,
    length: Duration,
) -> HostResult<()> {
    let end = Instant::now() + length;
    while let Some(remaining) = end.checked_duration_since(Instant::now()) {
        check_target(target, cancel, stop)?;
        thread::sleep(remaining.min(Duration::from_millis(25)));
    }
    check_target(target, cancel, stop)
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

#[cfg(test)]
mod tests;
