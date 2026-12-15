use crate::{
    protocol::{BINARY_MAX, Cancellation, HostResponse, HostResult},
    shared::{CaptureRecord, Shared},
};
use ezshot_native::media::record_encode::gdi::Capture;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    io::{self, Cursor, Write},
    path::Path,
    sync::{Arc, Mutex},
};
use uuid::Uuid;
use windows::{
    Win32::{
        Foundation::{HWND, LPARAM, POINT, RECT},
        Graphics::{Dwm::*, Gdi::*},
        UI::WindowsAndMessaging::*,
    },
    core::BOOL,
};

#[derive(Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct Rect {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
}

impl Rect {
    // 다양한 DPI와 음수 좌표를 지원하는 물리 화면 경계를 구성합니다.
    pub(crate) fn from_win(rect: RECT) -> Option<Self> {
        let width = rect.right.checked_sub(rect.left)?;
        let height = rect.bottom.checked_sub(rect.top)?;
        (width > 0 && height > 0).then_some(Self {
            x: rect.left,
            y: rect.top,
            width,
            height,
        })
    }

    // 선택이 가상 데스크톱이나 스냅샷을 벗어나지 않는지 검증합니다.
    pub(crate) fn contains(self, other: Self) -> bool {
        other.width > 0
            && other.height > 0
            && other.x >= self.x
            && other.y >= self.y
            && other.x as i64 + other.width as i64 <= self.x as i64 + self.width as i64
            && other.y as i64 + other.height as i64 <= self.y as i64 + self.height as i64
    }

    // 단위 영역 탐색에서 실제 클릭이 후보 창 안에 있는지 확인합니다.
    fn has_point(self, point: POINT) -> bool {
        self.contains(Self {
            x: point.x,
            y: point.y,
            width: 1,
            height: 1,
        })
    }

    // 화면에 보이는 부분을 계산해 가상 바탕 영역 밖의 픽셀을 제외합니다.
    fn intersect(self, other: Self) -> Option<Self> {
        let left = self.x.max(other.x);
        let top = self.y.max(other.y);
        let right = self
            .x
            .checked_add(self.width)?
            .min(other.x.checked_add(other.width)?);
        let bottom = self
            .y
            .checked_add(self.height)?
            .min(other.y.checked_add(other.height)?);
        Self::from_win(RECT {
            left,
            top,
            right,
            bottom,
        })
    }
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Display {
    device_name: String,
    bounds: Rect,
    is_primary: bool,
    label: String,
}

pub struct Frame {
    pub width: usize,
    pub height: usize,
    pub bgra: Vec<u8>,
}

pub struct Platform {
    shared: Arc<Shared>,
    owner: u32,
    snapshot: Mutex<Option<(Rect, Arc<Frame>)>>,
    active: Mutex<Option<Cancellation>>,
    diagnostic: Mutex<Option<String>>,
}

#[derive(Clone, Copy)]
pub struct Target {
    pub root: HWND,
    pub window: HWND,
    pub process: u32,
    pub window_process: u32,
    pub bounds: Rect,
    pub point: POINT,
}

struct Active<'a>(&'a Mutex<Option<Cancellation>>);
impl Drop for Active<'_> {
    // 성공·취소·오류 뒤 다음 캡처가 진행할 수 있게 사용권을 반환합니다.
    fn drop(&mut self) {
        if let Ok(mut active) = self.0.lock() {
            *active = None;
        }
    }
}

impl Platform {
    // 프런트엔드의 오버레이 PID를 기억하고 공유 기록에 연결합니다.
    pub fn new(shared: Arc<Shared>, owner: u32) -> Self {
        Self {
            shared,
            owner,
            snapshot: Mutex::new(None),
            active: Mutex::new(None),
            diagnostic: Mutex::new(None),
        }
    }

    // 모니터·선택·촬영·바이너리 썸네일을 기존 명령 이름으로 제공합니다.
    pub fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        match method {
            "platform.monitors" => Ok(HostResponse::json(json!(monitors()?))),
            "platform.externalEdit" => external_edit(args).map(HostResponse::json),
            "capture.hit" => {
                cancel.check()?;
                let point = read_point(args)?;
                let parent = desktop()?;
                Ok(HostResponse::json(json!(
                    self.hit(point, parent).map(|target| target.bounds)
                )))
            }
            "capture.prepareSelection" => {
                crate::shell_flyout::dismiss(cancel)?;
                Ok(HostResponse::empty())
            }
            "capture.snapshotPrepare" => {
                let bounds = desktop()?;
                let frame = read_frame(bounds, cancel)?;
                *self
                    .snapshot
                    .lock()
                    .map_err(|_| "스냅샷 상태가 손상되었습니다.")? =
                    Some((bounds, Arc::new(frame)));
                Ok(HostResponse::empty())
            }
            "capture.snapshotFrame" => self
                .snapshot_png(read_rect(args)?, cancel, true)
                .map(HostResponse::bytes),
            "capture.snapshotClear" => {
                *self
                    .snapshot
                    .lock()
                    .map_err(|_| "스냅샷 상태가 손상되었습니다.")? = None;
                Ok(HostResponse::empty())
            }
            "capture.take" => self.take(args, cancel).map(HostResponse::json),
            "capture.cancel" => {
                if let Some(token) = self
                    .active
                    .lock()
                    .map_err(|_| "캡처 상태가 손상되었습니다.")?
                    .as_ref()
                {
                    token.cancel();
                }
                Ok(HostResponse::empty())
            }
            "capture.diagnostic" => Ok(HostResponse::json(
                json!({ "message": *self.diagnostic.lock().map_err(|_| "캡처 상태가 손상되었습니다.")? }),
            )),
            "capture.history" => {
                let entries = self
                    .shared
                    .history
                    .lock()
                    .map_err(|_| "캡처 기록을 열 수 없습니다.")?;
                Ok(HostResponse::json(Value::Array(
                    entries.iter().map(record_data).collect(),
                )))
            }
            "capture.historyImage" => {
                let png = self.history_png(args)?;
                thumbnail(&png, cancel).map(HostResponse::bytes)
            }
            "capture.historyCopy" => {
                crate::image::copy_png_with_dib(
                    &self.shared.app_dir,
                    &self.history_png(args)?,
                    cancel,
                )?;
                Ok(HostResponse::empty())
            }
            "capture.historyRemove" => {
                let ids = match args.get("ids") {
                    Some(value) if !value.is_null() => {
                        serde_json::from_value::<Vec<Uuid>>(value.clone())
                            .map_err(|_| "삭제할 캡처 기록이 올바르지 않습니다.")?
                    }
                    _ => Vec::new(),
                };
                let ids: std::collections::HashSet<_> = ids.into_iter().collect();
                self.shared
                    .history
                    .lock()
                    .map_err(|_| "캡처 기록을 열 수 없습니다.")?
                    .retain(|entry| Uuid::parse_str(&entry.id).is_ok_and(|id| !ids.contains(&id)));
                Ok(HostResponse::empty())
            }
            "capture.historyClear" => {
                self.shared
                    .history
                    .lock()
                    .map_err(|_| "캡처 기록을 열 수 없습니다.")?
                    .clear();
                Ok(HostResponse::empty())
            }
            _ => Err("지원하지 않는 캡처 요청입니다.".into()),
        }
    }

    // 녹화와 캡처가 같은 모니터 및 선택 사각형 판단을 공유합니다.
    pub fn bounds(&self, args: &Value) -> HostResult<(Rect, Option<Target>)> {
        let screen = desktop()?;
        let mode = args["mode"]
            .as_str()
            .ok_or("요청에 필요한 캡처 방식이 없습니다.")?;
        match mode {
            "unit" | "scroll" => {
                let target = self
                    .hit(read_point(&args["point"])?, screen)
                    .ok_or("선택 위치에서 캡처할 단위영역을 찾을 수 없습니다.")?;
                Ok((target.bounds, Some(target)))
            }
            "screen" => Ok((screen, None)),
            "monitor" => {
                let name = args["monitor"].as_str().ok_or("모니터 이름이 없습니다.")?;
                let display = monitors()?
                    .into_iter()
                    .find(|display| display.device_name == name)
                    .ok_or("선택한 모니터가 더 이상 연결되어 있지 않습니다.")?;
                Ok((display.bounds, None))
            }
            "area" | "fixed" => {
                let selection = read_rect(&args["rect"])?;
                if !screen.contains(selection) {
                    return Err("선택 영역이 현재 모니터 범위를 벗어났습니다.".into());
                }
                Ok((selection, None))
            }
            _ => Err("지원하지 않는 캡처 영역입니다.".into()),
        }
    }

    // 오버레이의 실제 아래 창에서 가장 가까운 유효한 자식 또는 부모 후보를 찾습니다.
    fn hit(&self, point: POINT, bounds: Rect) -> Option<Target> {
        let mut window = unsafe { WindowFromPoint(point) };
        if window.is_invalid() {
            return None;
        }
        let mut root = root_window(window);
        if window_pid(root) == self.owner {
            let mut candidate = root;
            let mut found = None;
            for _ in 0..2048 {
                let next = unsafe { GetWindow(candidate, GW_HWNDNEXT) }.ok()?;
                if next == candidate || next.is_invalid() {
                    break;
                }
                candidate = next;
                if window_pid(next) != self.owner
                    && selectable(next)
                    && window_bounds(next, bounds).is_some_and(|rect| rect.has_point(point))
                {
                    found = Some(next);
                    break;
                }
            }
            root = found?;
            window = child_at(root, point);
        }
        let process = window_pid(root);
        if process == 0 || process == self.owner || !selectable(root) {
            return None;
        }
        let mut direct = None;
        let mut current = window;
        for _ in 0..64 {
            let pid = window_pid(current);
            let target = window_bounds(current, bounds)
                .filter(|rect| rect.has_point(point) && pid != 0 && pid != self.owner)
                .map(|rect| Target {
                    root,
                    window: current,
                    process,
                    window_process: pid,
                    bounds: rect,
                    point,
                });
            if current == window {
                direct = target;
            }
            if target.is_some_and(|target| target.bounds.width >= 96 && target.bounds.height >= 48)
            {
                return target;
            }
            if current == root {
                return target.or(direct);
            }
            let parent = unsafe { GetAncestor(current, GA_PARENT) };
            if parent.is_invalid() || parent == current || root_window(parent) != root {
                current = root;
            } else {
                current = parent;
            }
        }
        direct
    }

    // 선택 화면만 빠르게 압축하고 최종 캡처는 기존 압축과 원본 픽셀을 유지합니다.
    fn snapshot_png(
        &self,
        rect: Rect,
        cancel: &Cancellation,
        preview: bool,
    ) -> HostResult<Vec<u8>> {
        let (desktop, frame) = self
            .snapshot
            .lock()
            .map_err(|_| "스냅샷 상태가 손상되었습니다.")?
            .as_ref()
            .cloned()
            .ok_or("선택용 화면 스냅샷이 없습니다.")?;
        if !desktop.contains(rect) {
            return Err("선택한 영역이 동결 화면을 벗어났습니다.".into());
        }
        let x = (rect.x - desktop.x) as usize;
        let y = (rect.y - desktop.y) as usize;
        // 고속 스트림 압축의 크기 증가를 고려해 큰 모니터는 기존 전송 예산을 유지합니다.
        let fast = preview
            && (rect.width as usize)
                .checked_mul(rect.height as usize)
                .is_some_and(|pixels| pixels <= BINARY_MAX / 6);
        encode_rgb_with_compression(
            rect.width as usize,
            rect.height as usize,
            cancel,
            if fast {
                png::Compression::Fast
            } else {
                png::Compression::Balanced
            },
            |row, rgb| {
                let start = ((y + row) * frame.width + x) * 4;
                rgb_from_bgra(&frame.bgra[start..start + rgb.len() / 3 * 4], rgb);
            },
        )
    }

    // 스크롤 수집 중단을 요청 취소와 분리하고 완성된 PNG를 기록·편집창에 보존합니다.
    fn take(&self, args: &Value, cancel: &Cancellation) -> HostResult<Value> {
        let mode = args["mode"]
            .as_str()
            .ok_or("요청에 필요한 캡처 방식이 없습니다.")?;
        let stop = if mode == "scroll" {
            Cancellation::new()
        } else {
            cancel.clone()
        };
        {
            let mut pending = self
                .active
                .lock()
                .map_err(|_| "캡처 상태가 손상되었습니다.")?;
            if pending.is_some() {
                return Err("다른 캡처가 진행 중입니다.".into());
            }
            *pending = Some(stop.clone());
        }
        let _active = Active(&self.active);
        let title = match mode {
            "area" => "직접 지정",
            "fixed" => "영역 캡처",
            "unit" => "단위영역 캡처",
            "screen" => "전체 화면 캡처",
            "monitor" => "선택 모니터 캡처",
            "scroll" => "스크롤 캡처",
            _ => return Err("지원하지 않는 캡처 방식입니다.".into()),
        };
        let (rect, target) = self.bounds(args)?;
        let (bytes, mut note) = if let Some(target) = target.filter(|_| mode == "scroll") {
            let result = crate::scroll::take(target, cancel, &stop);
            *self
                .diagnostic
                .lock()
                .map_err(|_| "캡처 상태가 손상되었습니다.")? = Some(
                result
                    .as_ref()
                    .map(|(_, note)| note.clone().unwrap_or_else(|| "스크롤 캡처 완료".into()))
                    .unwrap_or_else(|error| error.clone()),
            );
            result?
        } else if args["frozen"].as_bool() == Some(true) {
            (self.snapshot_png(rect, cancel, false)?, None)
        } else {
            (encode_frame(&read_frame(rect, cancel)?, cancel)?, None)
        };
        let clipboard_copied =
            if self.shared.read_settings()?["copyScreenshotToClipboard"].as_bool() == Some(true) {
                match crate::image::copy_png_with_dib(&self.shared.app_dir, &bytes, cancel) {
                    Ok(()) => true,
                    Err(_) => {
                        cancel.check()?;
                        note.get_or_insert_with(|| {
                            "클립보드 복사에는 실패했지만 기록에 저장되었습니다.".into()
                        });
                        false
                    }
                }
            } else {
                false
            };
        cancel.check()?;
        let record = CaptureRecord {
            id: Uuid::new_v4().to_string(),
            capture_mode: title.into(),
            captured_at: crate::win::utc_now(),
            clipboard_copied,
            png: Arc::from(bytes),
            edited_png: None,
            original_is_empty_canvas: false,
        };
        let mut response = record_data(&record);
        response["note"] = json!(note);
        response["rect"] = json!(rect);
        self.shared
            .history
            .lock()
            .map_err(|_| "캡처 기록에 저장할 수 없습니다.")?
            .insert(0, record);
        Ok(response)
    }

    // 선택한 기록의 최신 편집 PNG 또는 변경되지 않은 원본 참조를 빌립니다.
    fn history_png(&self, args: &Value) -> HostResult<Arc<[u8]>> {
        let id = args["id"]
            .as_str()
            .and_then(|value| Uuid::parse_str(value).ok())
            .ok_or("캡처 기록 식별자가 올바르지 않습니다.")?;
        let entries = self
            .shared
            .history
            .lock()
            .map_err(|_| "캡처 기록을 열 수 없습니다.")?;
        entries
            .iter()
            .find(|entry| Uuid::parse_str(&entry.id) == Ok(id))
            .map(|entry| entry.edited_png.as_ref().unwrap_or(&entry.png).clone())
            .ok_or_else(|| "캡처 기록을 찾을 수 없습니다.".into())
    }
}

// 화면 기록에서 원본 바이트를 제외한 목록 속성만 반환합니다.
fn record_data(entry: &CaptureRecord) -> Value {
    json!({ "id": entry.id, "captureMode": entry.capture_mode, "capturedAt": entry.captured_at, "clipboardCopied": entry.clipboard_copied })
}

// 명령에 포함된 정수 물리 좌표를 읽습니다.
fn read_point(value: &Value) -> HostResult<POINT> {
    let read = |key: &str| {
        value[key]
            .as_i64()
            .and_then(|v| i32::try_from(v).ok())
            .ok_or("화면 좌표가 올바르지 않습니다.")
    };
    Ok(POINT {
        x: read("x")?,
        y: read("y")?,
    })
}

// 화면 선택의 정수 사각형을 기존 JSON 구조로 확인합니다.
fn read_rect(value: &Value) -> HostResult<Rect> {
    serde_json::from_value(value.clone()).map_err(|_| "캡처 사각형이 올바르지 않습니다.".into())
}

// 가상 화면 크기를 물리 좌표로 조회합니다.
fn desktop() -> HostResult<Rect> {
    let rect = unsafe {
        Rect {
            x: GetSystemMetrics(SM_XVIRTUALSCREEN),
            y: GetSystemMetrics(SM_YVIRTUALSCREEN),
            width: GetSystemMetrics(SM_CXVIRTUALSCREEN),
            height: GetSystemMetrics(SM_CYVIRTUALSCREEN),
        }
    };
    if rect.width <= 0 || rect.height <= 0 {
        return Err("사용할 모니터가 없습니다.".into());
    }
    Ok(rect)
}

// Windows 모니터 열거 콜백에서 장치 이름과 표시 경계만 복사합니다.
unsafe extern "system" fn monitor_item(
    handle: HMONITOR,
    _: HDC,
    _: *mut RECT,
    context: LPARAM,
) -> BOOL {
    let entries = unsafe { &mut *(context.0 as *mut Vec<Display>) };
    let mut info = MONITORINFOEXW::default();
    info.monitorInfo.cbSize = std::mem::size_of::<MONITORINFOEXW>() as u32;
    if unsafe { GetMonitorInfoW(handle, &mut info.monitorInfo) }.as_bool() {
        if let Some(bounds) = Rect::from_win(info.monitorInfo.rcMonitor) {
            let name = String::from_utf16_lossy(
                &info.szDevice[..info
                    .szDevice
                    .iter()
                    .position(|unit| *unit == 0)
                    .unwrap_or(info.szDevice.len())],
            );
            let label = format!("{name} ({} × {})", bounds.width, bounds.height);
            entries.push(Display {
                device_name: name,
                bounds,
                is_primary: info.monitorInfo.dwFlags & 1 != 0,
                label,
            });
        }
    }
    BOOL(1)
}

// 작동 중인 모니터를 기존 주 모니터·장치 이름 순서로 반환합니다.
fn monitors() -> HostResult<Vec<Display>> {
    let mut result = Vec::new();
    if !unsafe {
        EnumDisplayMonitors(
            None,
            None,
            Some(monitor_item),
            LPARAM(std::ptr::from_mut(&mut result) as isize),
        )
    }
    .as_bool()
    {
        return Err("모니터 정보를 읽을 수 없습니다.".into());
    }
    result.sort_by(|a: &Display, b: &Display| {
        b.is_primary
            .cmp(&a.is_primary)
            .then_with(|| a.device_name.cmp(&b.device_name))
    });
    Ok(result)
}

// 핸들의 현재 Windows 프로세스 식별자를 조회합니다.
pub fn window_pid(window: HWND) -> u32 {
    let mut process = 0;
    if !window.is_invalid() {
        unsafe {
            GetWindowThreadProcessId(window, Some(&mut process));
        }
    }
    process
}

// 소유 창이 아닌 조상 루트를 구합니다.
pub fn root_window(window: HWND) -> HWND {
    let root = unsafe { GetAncestor(window, GA_ROOT) };
    if root.is_invalid() { window } else { root }
}

// 투명·최소화·가려진 가상 데스크톱 창을 탐색에서 제외합니다.
fn selectable(window: HWND) -> bool {
    let style = unsafe { GetWindowLongW(window, GWL_EXSTYLE) } as u32;
    if unsafe { !IsWindowVisible(window).as_bool() || IsIconic(window).as_bool() }
        || style & WS_EX_TRANSPARENT.0 != 0
    {
        return false;
    }
    // 다른 앱이 화면 전체에 펼쳐 둔 불투명도 0의 오버레이는 보이지 않으므로 후보에서 뺍니다.
    if style & WS_EX_LAYERED.0 != 0 {
        let mut alpha = 0u8;
        let mut flags = LAYERED_WINDOW_ATTRIBUTES_FLAGS(0);
        let read = unsafe {
            GetLayeredWindowAttributes(window, None, Some(&mut alpha), Some(&mut flags))
        };
        if read.is_ok() && flags.contains(LWA_ALPHA) && alpha == 0 {
            return false;
        }
    }
    let mut hidden = 0u32;
    let query = unsafe {
        DwmGetWindowAttribute(
            window,
            DWMWA_CLOAKED,
            std::ptr::from_mut(&mut hidden).cast(),
            4,
        )
    };
    query.is_err() || hidden == 0
}

// 표시 영역은 DWM 외곽과 실제 자식 창 좌표를 기존 순서로 읽습니다.
fn window_bounds(window: HWND, screen: Rect) -> Option<Rect> {
    if unsafe {
        !IsWindowVisible(window).as_bool()
            || window == GetDesktopWindow()
            || GetShellWindow() == window
    } {
        return None;
    }
    let mut raw = RECT::default();
    let reported = unsafe {
        DwmGetWindowAttribute(
            window,
            DWMWA_EXTENDED_FRAME_BOUNDS,
            std::ptr::from_mut(&mut raw).cast(),
            std::mem::size_of::<RECT>() as u32,
        )
    };
    if reported.is_err() || Rect::from_win(raw).is_none() {
        unsafe { GetWindowRect(window, &mut raw) }.ok()?;
    }
    Rect::from_win(raw)?.intersect(screen)
}

// 입력 지점의 표시 가능한 자식으로 내려가며 잘못된 계층을 상한에서 막습니다.
fn child_at(root: HWND, point: POINT) -> HWND {
    let mut current = root;
    for _ in 0..64 {
        let mut local = point;
        if !unsafe { ScreenToClient(current, &mut local) }.as_bool() {
            break;
        }
        let child = unsafe {
            ChildWindowFromPointEx(
                current,
                local,
                CWP_SKIPINVISIBLE | CWP_SKIPDISABLED | CWP_SKIPTRANSPARENT,
            )
        };
        if child.is_invalid() || child == current || root_window(child) != root {
            break;
        }
        current = child;
    }
    current
}

// 확정 대상 창의 핸들·PID·경계를 다시 검증해 스크롤 입력이 다른 앱으로 이동하지 않게 합니다.
pub fn same_target(target: Target) -> bool {
    let (Ok(screen), true) = (
        desktop(),
        window_pid(target.root) == target.process
            && window_pid(target.window) == target.window_process
            && root_window(target.window) == target.root
            && selectable(target.root),
    ) else {
        return false;
    };
    window_bounds(target.window, screen).is_some_and(|bounds| {
        bounds.x == target.bounds.x
            && bounds.y == target.bounds.y
            && bounds.width == target.bounds.width
            && bounds.height == target.bounds.height
    })
}

// 선택된 물리 영역을 기존 네이티브 GDI 캡처로 읽습니다.
pub fn read_frame(rect: Rect, cancel: &Cancellation) -> HostResult<Frame> {
    let width = usize::try_from(rect.width).map_err(|_| "캡처 너비가 올바르지 않습니다.")?;
    let height = usize::try_from(rect.height).map_err(|_| "캡처 높이가 올바르지 않습니다.")?;
    if width * height > 64 * 1024 * 1024 {
        return Err("캡처 영역이 너무 작거나 큽니다.".into());
    }
    cancel.check()?;
    let mut capture = Capture::open_screenshot(rect.x, rect.y, width as u32, height as u32)
        .map_err(|code| format!("Windows 화면 픽셀을 읽을 수 없습니다. 코드 {code}"))?;
    let pixels = capture
        .frame()
        .map_err(|code| format!("Windows 화면 픽셀을 읽을 수 없습니다. 코드 {code}"))?;
    let pitch = width.div_ceil(2) * 8;
    let mut bgra = Vec::new();
    bgra.try_reserve_exact(width * height * 4)
        .map_err(|_| "화면 메모리를 확보할 수 없습니다.")?;
    for row in pixels.chunks_exact(pitch).take(height) {
        cancel.check()?;
        bgra.extend_from_slice(&row[..width * 4]);
    }
    Ok(Frame {
        width,
        height,
        bgra,
    })
}

// Windows BGRA 프레임을 알파가 없는 손실 없는 PNG로 기록합니다.
pub fn encode_frame(frame: &Frame, cancel: &Cancellation) -> HostResult<Vec<u8>> {
    encode_rgb(frame.width, frame.height, cancel, |row, output| {
        let stride = frame.width * 4;
        rgb_from_bgra(&frame.bgra[row * stride..(row + 1) * stride], output);
    })
}

// 저장되는 캡처와 썸네일의 기존 압축 수준을 유지합니다.
fn encode_rgb(
    width: usize,
    height: usize,
    cancel: &Cancellation,
    row: impl FnMut(usize, &mut [u8]),
) -> HostResult<Vec<u8>> {
    encode_rgb_with_compression(width, height, cancel, png::Compression::Balanced, row)
}

// 픽셀은 손실 없이 유지하면서 용도에 맞는 압축 수준으로 행 단위 인코딩합니다.
fn encode_rgb_with_compression(
    width: usize,
    height: usize,
    cancel: &Cancellation,
    compression: png::Compression,
    mut row: impl FnMut(usize, &mut [u8]),
) -> HostResult<Vec<u8>> {
    let mut output = LimitedPng(Vec::new());
    {
        let mut encoder = png::Encoder::new(&mut output, width as u32, height as u32);
        encoder.set_compression(compression);
        encoder.set_color(png::ColorType::Rgb);
        encoder.set_depth(png::BitDepth::Eight);
        let mut writer = encoder
            .write_header()
            .map_err(|error| format!("캡처 PNG를 만들 수 없습니다. {error}"))?;
        let mut stream = writer
            .stream_writer()
            .map_err(|error| format!("캡처 PNG를 만들 수 없습니다. {error}"))?;
        let mut buffer = vec![0u8; width * 3];
        for y in 0..height {
            cancel.check()?;
            row(y, &mut buffer);
            stream.write_all(&buffer).map_err(crate::paths::io_error)?;
        }
        stream
            .finish()
            .map_err(|error| format!("캡처 PNG를 확정할 수 없습니다. {error}"))?;
        writer
            .finish()
            .map_err(|error| format!("캡처 PNG를 확정할 수 없습니다. {error}"))?;
    }
    Ok(output.0)
}

struct LimitedPng(Vec<u8>);
impl Write for LimitedPng {
    // 바이너리 IPC 상한을 넘는 PNG는 메모리에 계속 쌓지 않습니다.
    fn write(&mut self, bytes: &[u8]) -> io::Result<usize> {
        if self.0.len().saturating_add(bytes.len()) > BINARY_MAX {
            return Err(io::Error::other("캡처 PNG가 허용 크기를 초과했습니다."));
        }
        self.0.write(bytes)
    }
    // PNG 버퍼에는 별도 디스크 동기화가 필요하지 않습니다.
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

// 픽셀 알파를 버리고 RGB 채널을 PNG 순서에 맞춥니다.
fn rgb_from_bgra(input: &[u8], output: &mut [u8]) {
    for (source, target) in input.chunks_exact(4).zip(output.chunks_exact_mut(3)) {
        target.copy_from_slice(&[source[2], source[1], source[0]]);
    }
}

// PNG 기록을 최대 240×144 픽셀로 축소해 목록에 게시합니다.
fn thumbnail(bytes: &[u8], cancel: &Cancellation) -> HostResult<Vec<u8>> {
    let mut decoder =
        png::Decoder::new_with_limits(Cursor::new(bytes), png::Limits { bytes: BINARY_MAX });
    decoder.set_transformations(png::Transformations::normalize_to_color8());
    let mut reader = decoder
        .read_info()
        .map_err(|_| "캡처 이미지를 열 수 없습니다.")?;
    let size = reader
        .output_buffer_size()
        .filter(|size| *size <= 512 * 1024 * 1024)
        .ok_or("캡처 기록의 크기가 허용 범위를 초과했습니다.")?;
    cancel.check()?;
    let mut source = vec![0; size];
    let info = reader
        .next_frame(&mut source)
        .map_err(|_| "캡처 이미지를 해석할 수 없습니다.")?;
    let width = info.width as usize;
    let height = info.height as usize;
    let scale = 1.0f64.min(240.0 / width as f64).min(144.0 / height as f64);
    let target_width = ((width as f64 * scale) as usize).max(1);
    let target_height = ((height as f64 * scale) as usize).max(1);
    let channels = info.color_type.samples();
    encode_rgb(target_width, target_height, cancel, |row, output| {
        for (column, pixel) in output.chunks_exact_mut(3).enumerate() {
            let source_x = column * width / target_width;
            let source_y = row * height / target_height;
            let start = source_y * info.line_size + source_x * channels;
            if channels >= 3 {
                pixel.copy_from_slice(&source[start..start + 3]);
            } else {
                pixel.fill(source[start]);
            }
        }
    })
}

// 새 인스턴스와 기존 인스턴스 모두의 외부 파일 편집 활성화 계약을 검증합니다.
fn external_edit(args: &Value) -> HostResult<Value> {
    let arguments = match args.get("arguments") {
        Some(list) if !list.is_null() => list
            .as_array()
            .ok_or("편집할 파일 인수가 올바르지 않습니다.")?,
        _ => return Ok(Value::Null),
    };
    if arguments.is_empty() {
        return Ok(Value::Null);
    }
    if arguments.len() != 2 || arguments[0].as_str() != Some("--edit-file") {
        return Err("편집할 파일 한 개를 --edit-file 뒤에 지정해야 합니다.".into());
    }
    let source = arguments[1]
        .as_str()
        .ok_or("올바른 절대 파일 경로가 필요합니다.")?;
    let path = Path::new(source);
    if source.trim().is_empty()
        || source.encode_utf16().count() > 4096
        || source.chars().any(char::is_control)
        || !path.is_absolute()
        || source.starts_with(r"\\?\")
        || source.starts_with(r"\\.\")
    {
        return Err("올바른 절대 파일 경로가 필요합니다.".into());
    }
    let extension = path
        .extension()
        .and_then(|value| value.to_str())
        .unwrap_or("")
        .to_ascii_lowercase();
    if !matches!(
        extension.as_str(),
        "png" | "jpg" | "jpeg" | "bmp" | "webp" | "mp4"
    ) {
        return Err("PNG, JPG, JPEG, BMP, 정지 WebP 또는 MP4 파일만 편집할 수 있습니다.".into());
    }
    if !path.is_file() {
        return Err("파일이 없거나 접근할 수 없습니다.".into());
    }
    let path = std::path::absolute(path).map_err(crate::paths::io_error)?;
    Ok(json!({ "kind": if extension == "mp4" { "video" } else { "image" }, "path": path }))
}

#[cfg(test)]
mod selection_tests;
