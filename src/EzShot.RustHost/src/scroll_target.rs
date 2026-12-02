use crate::{
    paths::windows_error,
    platform::{Rect, Target, same_target},
    protocol::{Cancellation, HostResult},
};
use std::time::{Duration, Instant};
use windows::{
    Win32::{
        Foundation::{POINT, RECT},
        Graphics::Gdi::ClientToScreen,
        System::{Com::*, Ole::*, Variant::*},
        UI::{Accessibility::*, WindowsAndMessaging::*},
    },
    core::Error,
};

#[derive(PartialEq)]
enum Source {
    Win32,
    Web { process: i32, runtime: Vec<i32> },
}

pub struct Content {
    pub rect: Rect,
    source: Source,
}

impl Content {
    // 같은 입력점의 네이티브 또는 웹 본문을 확인해 다른 문서 이야기를 이어 붙이지 않습니다.
    pub fn resolve(target: Target, cancel: &Cancellation) -> HostResult<Self> {
        cancel.check()?;
        if !same_target(target) {
            return Err("SC-TARGET · 선택한 창의 신원 또는 경계가 변경되었습니다.".into());
        }
        let (rect, source) = match native_rect(target) {
            Some(rect) => (rect, Source::Win32),
            None => web_rect(target, cancel)?,
        };
        let point = Rect {
            x: target.point.x,
            y: target.point.y,
            width: 1,
            height: 1,
        };
        if !target.bounds.contains(rect) || !rect.contains(point) || !same_target(target) {
            return Err(
                "SC-TARGET · 스크롤 본문이 선택 창 또는 입력 위치와 일치하지 않습니다.".into(),
            );
        }
        cancel.check()?;
        Ok(Self { rect, source })
    }

    // 탭이나 스크롤 컨테이너의 신원·경계가 바뀌면 이음 추가를 중단합니다.
    pub fn revalidate(&self, target: Target, cancel: &Cancellation) -> HostResult<()> {
        let current = Self::resolve(target, cancel)?;
        if self.rect != current.rect || self.source != current.source {
            return Err("SC-TARGET · 선택한 스크롤 본문의 신원 또는 경계가 변경되었습니다.".into());
        }
        Ok(())
    }
}

// 표준 세로 스크롤바가 있는 HWND의 움직일 수 있는 클라이언트 부분만 읽습니다.
fn native_rect(target: Target) -> Option<Rect> {
    if unsafe { GetWindowLongW(target.window, GWL_STYLE) } as u32 & WS_VSCROLL.0 == 0 {
        return None;
    }
    let mut scroll = SCROLLINFO {
        cbSize: std::mem::size_of::<SCROLLINFO>() as u32,
        fMask: SIF_RANGE | SIF_PAGE,
        ..Default::default()
    };
    unsafe { GetScrollInfo(target.window, SB_VERT, &mut scroll) }.ok()?;
    if scroll.nPage == 0
        || i64::from(scroll.nMax) - i64::from(scroll.nMin) + 1 <= i64::from(scroll.nPage)
    {
        return None;
    }
    let mut client = RECT::default();
    unsafe { GetClientRect(target.window, &mut client) }.ok()?;
    let mut start = POINT {
        x: client.left,
        y: client.top,
    };
    let mut end = POINT {
        x: client.right,
        y: client.bottom,
    };
    if !unsafe { ClientToScreen(target.window, &mut start) }.as_bool()
        || !unsafe { ClientToScreen(target.window, &mut end) }.as_bool()
    {
        return None;
    }
    Rect::from_win(RECT {
        left: start.x,
        top: start.y,
        right: end.x,
        bottom: end.y,
    })
}

struct Apartment;
impl Drop for Apartment {
    // 이 요청 스레드의 UI Automation 개체를 닫은 뒤 COM 초기화 권한을 반환합니다.
    fn drop(&mut self) {
        unsafe { CoUninitialize() };
    }
}

struct Budget<'a> {
    end: Instant,
    cancel: &'a Cancellation,
    calls: u32,
}
impl Budget<'_> {
    // 외부 접근성 호출마다 취소 및 전체 조회 한도를 확인합니다.
    fn call<T>(&mut self, operation: impl FnOnce() -> windows::core::Result<T>) -> HostResult<T> {
        self.cancel.check()?;
        self.calls += 1;
        if self.calls > 160 || Instant::now() >= self.end {
            return Err("SC-TARGET · 스크롤 본문 확인 시간이 초과되었습니다.".into());
        }
        operation().map_err(uia_error)
    }
}

// UIA 공급자가 실패할 때 실제 원인은 접두사 뒤에서 전달합니다.
fn uia_error(error: Error) -> String {
    format!(
        "SC-TARGET · 이 창에서 접근성 본문 정보를 확인하지 못했습니다. {}",
        windows_error(error)
    )
}

// 선택점에서 원시 접근성 조상만 따라가며 실제 최상위 웹 본문을 확정합니다.
fn web_rect(target: Target, cancel: &Cancellation) -> HostResult<(Rect, Source)> {
    let mut budget = Budget {
        end: Instant::now() + Duration::from_millis(1500),
        cancel,
        calls: 0,
    };
    budget.call(|| unsafe { CoInitializeEx(None, COINIT_MULTITHREADED).ok() })?;
    let _apartment = Apartment;
    let automation: IUIAutomation2 =
        budget.call(|| unsafe { CoCreateInstance(&CUIAutomation8, None, CLSCTX_INPROC_SERVER) })?;
    budget.call(|| unsafe { automation.SetConnectionTimeout(250) })?;
    budget.call(|| unsafe { automation.SetTransactionTimeout(150) })?;
    if budget.call(|| unsafe { automation.ConnectionTimeout() })? != 250
        || budget.call(|| unsafe { automation.TransactionTimeout() })? != 150
    {
        return Err("SC-TARGET · 접근성 연결 및 요청 제한 시간을 확인하지 못했습니다.".into());
    }
    let walker = budget.call(|| unsafe { automation.RawViewWalker() })?;
    let mut node = budget.call(|| unsafe { automation.ElementFromPoint(target.point) })?;
    let mut document = None;
    for _ in 0..24 {
        let kind = budget.call(|| unsafe { node.CurrentControlType() })?;
        let scrollable = current_bool(&node, UIA_IsScrollPatternAvailablePropertyId, &mut budget)?
            && current_bool(&node, UIA_ScrollVerticallyScrollablePropertyId, &mut budget)?;
        if scrollable && document.is_none() && kind != UIA_DocumentControlTypeId {
            return Err("SC-TARGET · 내부 스크롤 영역의 보이는 경계를 확인할 수 없습니다.".into());
        }
        if kind == UIA_DocumentControlTypeId {
            if document.is_some() {
                return Err("SC-TARGET · 중첩 문서의 스크롤 영역은 아직 지원하지 않습니다.".into());
            }
            let name = budget.call(|| unsafe { node.CurrentClassName() })?;
            if !scrollable || name.to_string() != "RootWebArea" {
                return Err(
                    "SC-TARGET · 세로 스크롤을 지원하는 웹 문서 루트를 확인하지 못했습니다.".into(),
                );
            }
            if budget
                .call(|| unsafe { node.CurrentIsOffscreen() })?
                .as_bool()
            {
                return Err("SC-TARGET · 웹 문서 본문이 화면에 표시되지 않습니다.".into());
            }
            let rect = Rect::from_win(budget.call(|| unsafe { node.CurrentBoundingRectangle() })?)
                .ok_or("SC-TARGET · 웹 문서 본문의 경계가 올바르지 않습니다.")?;
            let runtime = read_runtime(&node, &mut budget)?;
            let process = budget.call(|| unsafe { node.CurrentProcessId() })?;
            document = Some((rect, Source::Web { process, runtime }));
        }
        let handle = budget.call(|| unsafe { node.CurrentNativeWindowHandle() })?;
        if handle == target.window || handle == target.root {
            let id = budget.call(|| unsafe { node.CurrentProcessId() })?;
            let expected = if handle == target.root {
                target.process
            } else {
                target.window_process
            };
            if id as u32 != expected {
                return Err(
                    "SC-TARGET · 선택한 창과 접근성 창의 프로세스가 일치하지 않습니다.".into(),
                );
            }
            return document.ok_or_else(|| {
                "SC-TARGET · 선택한 창에 속한 웹 본문을 확인하지 못했습니다.".into()
            });
        }
        node = budget.call(|| unsafe { walker.GetParentElement(&node) })?;
    }
    Err("SC-TARGET · 선택한 창에 속한 웹 본문을 확인하지 못했습니다.".into())
}

// 기존 UIA 해석대로 명시적인 VT_BOOL의 참 값만 받아들입니다.
fn current_bool(
    node: &IUIAutomationElement,
    property: UIA_PROPERTY_ID,
    budget: &mut Budget<'_>,
) -> HostResult<bool> {
    let mut value = budget.call(|| unsafe { node.GetCurrentPropertyValue(property) })?;
    let enabled = unsafe {
        let inner: &VARIANT_0_0 = &value.Anonymous.Anonymous;
        inner.vt == VT_BOOL && inner.Anonymous.boolVal.0 == -1
    };
    unsafe { VariantClear(&mut value) }.map_err(uia_error)?;
    Ok(enabled)
}

struct RuntimeArray(*mut SAFEARRAY);
impl Drop for RuntimeArray {
    // 접근성 런타임 식별자의 COM 배열을 반환합니다.
    fn drop(&mut self) {
        if !self.0.is_null() {
            let _ = unsafe { SafeArrayDestroy(self.0) };
        }
    }
}

// 런타임 식별자 SAFEARRAY에서 확인된 한 차원의 정수 값만 복사합니다.
fn read_runtime(node: &IUIAutomationElement, budget: &mut Budget<'_>) -> HostResult<Vec<i32>> {
    let array = RuntimeArray(budget.call(|| unsafe { node.GetRuntimeId() })?);
    if array.0.is_null()
        || unsafe { SafeArrayGetDim(array.0) } != 1
        || unsafe { SafeArrayGetElemsize(array.0) } != 4
    {
        return Err("SC-TARGET · 웹 본문의 런타임 식별자가 올바르지 않습니다.".into());
    }
    let low = unsafe { SafeArrayGetLBound(array.0, 1) }.map_err(uia_error)?;
    let high = unsafe { SafeArrayGetUBound(array.0, 1) }.map_err(uia_error)?;
    let length = i64::from(high) - i64::from(low) + 1;
    if !(1..=64).contains(&length) {
        return Err("SC-TARGET · 웹 본문의 런타임 식별자 크기가 올바르지 않습니다.".into());
    }
    let mut values = Vec::with_capacity(length as usize);
    for index in low..=high {
        let mut value = 0i32;
        unsafe { SafeArrayGetElement(array.0, &index, std::ptr::from_mut(&mut value).cast()) }
            .map_err(uia_error)?;
        values.push(value);
    }
    Ok(values)
}
