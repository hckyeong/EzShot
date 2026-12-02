use crate::INVALID;
use windows::Win32::Graphics::Gdi::*;
use windows::Win32::UI::HiDpi::*;
use windows::Win32::UI::WindowsAndMessaging::*;

pub struct Capture {
    screen: HDC,
    memory: HDC,
    bitmap: HBITMAP,
    old_bitmap: HGDIOBJ,
    old_dpi: DPI_AWARENESS_CONTEXT,
    pixels: *mut u8,
    length: usize,
    left: i32,
    top: i32,
    width: i32,
    height: i32,
    cursor: bool,
}

// 실패한 Windows 호출의 원래 오류를 보존합니다.
fn last_error() -> i32 {
    let code = windows::core::Error::from_thread().code().0;
    if code < 0 { code } else { 0x80004005u32 as i32 }
}

impl Capture {
    // 물리 픽셀 영역과 짝수 패딩 버퍼를 한 번 준비하고 매 프레임 재사용합니다.
    pub(super) fn open(
        left: i32,
        top: i32,
        width: u32,
        height: u32,
        cursor: bool,
    ) -> Result<Self, i32> {
        Self::open_with_limit(left, top, width, height, cursor, 8192)
    }

    // 스크린샷의 기존 16K 축 제한에서 같은 GDI 캡처 자원을 사용합니다.
    pub fn open_screenshot(left: i32, top: i32, width: u32, height: u32) -> Result<Self, i32> {
        if u64::from(width) * u64::from(height) > 64 * 1024 * 1024 {
            return Err(INVALID);
        }
        Self::open_with_limit(left, top, width, height, false, 16384)
    }

    // 촬영 용도에 맞는 크기 상한을 적용하고 공용 화면 장치를 준비합니다.
    fn open_with_limit(
        left: i32, top: i32, width: u32, height: u32, cursor: bool, maximum: u32,
    ) -> Result<Self, i32> {
        if !(1..=maximum).contains(&width) || !(1..=maximum).contains(&height) {
            return Err(INVALID);
        }
        let mut value = Self {
            screen: HDC::default(),
            memory: HDC::default(),
            bitmap: HBITMAP::default(),
            old_bitmap: HGDIOBJ::default(),
            old_dpi: DPI_AWARENESS_CONTEXT::default(),
            pixels: std::ptr::null_mut(),
            length: 0,
            left,
            top,
            width: width as i32,
            height: height as i32,
            cursor,
        };
        unsafe {
            value.old_dpi =
                SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            if value.old_dpi.0.is_null() {
                return Err(last_error());
            }
            let x = GetSystemMetrics(SM_XVIRTUALSCREEN);
            let y = GetSystemMetrics(SM_YVIRTUALSCREEN);
            let w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            let h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            if left < x
                || top < y
                || left as i64 + width as i64 > x as i64 + w as i64
                || top as i64 + height as i64 > y as i64 + h as i64
            {
                return Err(INVALID);
            }
            value.screen = GetDC(None);
            if value.screen.0.is_null() {
                return Err(last_error());
            }
            value.memory = CreateCompatibleDC(Some(value.screen));
            if value.memory.0.is_null() {
                return Err(last_error());
            }
            let padded_width = width.div_ceil(2) * 2;
            let padded_height = height.div_ceil(2) * 2;
            let info = BITMAPINFO {
                bmiHeader: BITMAPINFOHEADER {
                    biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                    biWidth: padded_width as i32,
                    biHeight: -(padded_height as i32),
                    biPlanes: 1,
                    biBitCount: 32,
                    biCompression: BI_RGB.0,
                    ..Default::default()
                },
                ..Default::default()
            };
            let mut pointer = std::ptr::null_mut();
            value.bitmap = CreateDIBSection(
                Some(value.screen),
                &info,
                DIB_RGB_COLORS,
                &mut pointer,
                None,
                0,
            )
            .map_err(|e| e.code().0)?;
            if pointer.is_null() {
                return Err(INVALID);
            }
            value.pixels = pointer.cast();
            value.length = padded_width as usize * padded_height as usize * 4;
            value.old_bitmap = SelectObject(value.memory, value.bitmap.into());
            if value.old_bitmap.0.is_null() || value.old_bitmap.0 as isize == -1 {
                return Err(last_error());
            }
            if IntersectClipRect(value.memory, 0, 0, width as i32, height as i32).0 == ERROR {
                return Err(last_error());
            }
            std::ptr::write_bytes(value.pixels, 0, value.length);
        }
        Ok(value)
    }

    // 화면과 선택적 커서를 같은 DIB에 그린 뒤 GDI 쓰기가 완료된 버퍼만 인코더에 빌려줍니다.
    pub fn frame(&mut self) -> Result<&[u8], i32> {
        unsafe {
            BitBlt(
                self.memory,
                0,
                0,
                self.width,
                self.height,
                Some(self.screen),
                self.left,
                self.top,
                SRCCOPY | CAPTUREBLT,
            )
            .map_err(|e| e.code().0)?;
            if self.cursor {
                self.draw_cursor()?;
            }
            GdiFlush().ok().map_err(|e| e.code().0)?;
            Ok(std::slice::from_raw_parts(self.pixels, self.length))
        }
    }

    // 커서를 숨기거나 이동하지 않고 현재 핫스폿 위치를 캡처 좌표에 합성합니다.
    unsafe fn draw_cursor(&self) -> Result<(), i32> {
        let mut cursor = CURSORINFO {
            cbSize: std::mem::size_of::<CURSORINFO>() as u32,
            ..Default::default()
        };
        unsafe {
            GetCursorInfo(&mut cursor).map_err(|e| e.code().0)?;
        }
        if cursor.flags != CURSOR_SHOWING {
            return Ok(());
        }
        let icon = unsafe { CopyIcon(HICON(cursor.hCursor.0)).map_err(|e| e.code().0)? };
        let mut info = ICONINFO::default();
        let result = unsafe { GetIconInfo(icon, &mut info) }
            .map_err(|e| e.code().0)
            .and_then(|()| {
                let x = cursor.ptScreenPos.x as i64 - self.left as i64 - info.xHotspot as i64;
                let y = cursor.ptScreenPos.y as i64 - self.top as i64 - info.yHotspot as i64;
                let x = i32::try_from(x).map_err(|_| INVALID)?;
                let y = i32::try_from(y).map_err(|_| INVALID)?;
                unsafe { DrawIconEx(self.memory, x, y, icon, 0, 0, 0, None, DI_NORMAL) }
                    .map_err(|e| e.code().0)
            });
        unsafe {
            if !info.hbmMask.0.is_null() {
                let _ = DeleteObject(info.hbmMask.into());
            }
            if !info.hbmColor.0.is_null() {
                let _ = DeleteObject(info.hbmColor.into());
            }
            let _ = DestroyIcon(icon);
        }
        result
    }
}

impl Drop for Capture {
    // 생성한 스레드에서 비트맵·DC를 해제하고 원래 DPI 문맥을 복원합니다.
    fn drop(&mut self) {
        unsafe {
            if !self.old_bitmap.0.is_null() && self.old_bitmap.0 as isize != -1 {
                let _ = SelectObject(self.memory, self.old_bitmap);
            }
            if !self.bitmap.0.is_null() {
                let _ = DeleteObject(self.bitmap.into());
            }
            if !self.memory.0.is_null() {
                let _ = DeleteDC(self.memory);
            }
            if !self.screen.0.is_null() {
                let _ = ReleaseDC(None, self.screen);
            }
            if !self.old_dpi.0.is_null() {
                let _ = SetThreadDpiAwarenessContext(self.old_dpi);
            }
        }
    }
}
