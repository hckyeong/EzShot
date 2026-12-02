use crate::{ALLOCATION, CANCELLED, Cancel, INVALID, PANIC, boundary, check_cancel};
pub mod write;
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
    mpsc,
};
use windows::Win32::{Foundation::GENERIC_READ, Graphics::Imaging::*, System::Com::*};
use windows::core::PCWSTR;

struct Apartment;
impl Drop for Apartment {
    // 디코더와 픽셀 변환기를 먼저 반환한 뒤 같은 스레드의 COM 참조를 해제합니다.
    fn drop(&mut self) {
        unsafe {
            CoUninitialize();
        }
    }
}

// PNG 마스크 또는 완성 GIF의 크기·프레임 수를 확인하고 첫 화면을 독립 알파 BGRA로 읽습니다.
fn decode(
    path: &[u16],
    width: u32,
    height: u32,
    pixels: &mut [u8],
    cancel: &AtomicBool,
    frames: Option<u32>,
) -> Result<(), i32> {
    unsafe {
        CoInitializeEx(None, COINIT_MULTITHREADED)
            .ok()
            .map_err(|e| e.code().0)?;
        let _apartment = Apartment;
        let factory: IWICImagingFactory =
            CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)
                .map_err(|e| e.code().0)?;
        let decoder = factory
            .CreateDecoderFromFilename(
                PCWSTR(path.as_ptr()),
                None,
                GENERIC_READ,
                WICDecodeMetadataCacheOnDemand,
            )
            .map_err(|e| e.code().0)?;
        let format = if frames.is_some() {
            GUID_ContainerFormatGif
        } else {
            GUID_ContainerFormatPng
        };
        if decoder.GetContainerFormat().map_err(|e| e.code().0)? != format {
            return Err(INVALID);
        }
        if let Some(expected) = frames
            && decoder.GetFrameCount().map_err(|e| e.code().0)? != expected
        {
            return Err(INVALID);
        }
        let frame = decoder.GetFrame(0).map_err(|e| e.code().0)?;
        let (mut actual_width, mut actual_height) = (0, 0);
        frame
            .GetSize(&mut actual_width, &mut actual_height)
            .map_err(|e| e.code().0)?;
        if (width, height) != (actual_width, actual_height) {
            return Err(INVALID);
        }
        let converter = factory.CreateFormatConverter().map_err(|e| e.code().0)?;
        converter
            .Initialize(
                &frame,
                &GUID_WICPixelFormat32bppBGRA,
                WICBitmapDitherTypeNone,
                None,
                0.0,
                WICBitmapPaletteTypeCustom,
            )
            .map_err(|e| e.code().0)?;
        for y in (0..height).step_by(64) {
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            let rows = (height - y).min(64);
            let rect = WICRect {
                X: 0,
                Y: y as i32,
                Width: width as i32,
                Height: rows as i32,
            };
            let start = y as usize * width as usize * 4;
            converter
                .CopyPixels(
                    &rect,
                    width * 4,
                    &mut pixels[start..start + rows as usize * width as usize * 4],
                )
                .map_err(|e| e.code().0)?;
        }
        Ok(())
    }
}

// 호출자 버퍼는 디코딩 완료·취소 응답까지 고정하며 별도 스레드에서만 COM을 사용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_png_read(
    path: *const u16,
    path_length: usize,
    width: u32,
    height: u32,
    pixels: *mut u8,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    unsafe {
        read(
            path,
            path_length,
            (width, height, None),
            pixels,
            length,
            cancel,
            context,
        )
    }
}

// GIF 기록기와 독립적인 Windows 디코더로 전체 프레임 수와 첫 화면을 검증합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_gif_read(
    path: *const u16,
    path_length: usize,
    width: u32,
    height: u32,
    frames: u32,
    pixels: *mut u8,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    if frames == 0 {
        return INVALID;
    }
    unsafe {
        read(
            path,
            path_length,
            (width, height, Some(frames)),
            pixels,
            length,
            cancel,
            context,
        )
    }
}

// 공통 비트맵 읽기는 취소 응답 뒤에도 작업자가 실제 종료될 때까지 버퍼를 보호합니다.
unsafe fn read(
    path: *const u16,
    path_length: usize,
    dimensions: (u32, u32, Option<u32>),
    pixels: *mut u8,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    let (width, height, frames) = dimensions;
    boundary(|| {
        check_cancel(cancel, context)?;
        if width == 0
            || height == 0
            || width > 32768
            || height > 32768
            || pixels.is_null()
            || u64::from(width) * u64::from(height) * 4 > 256 * 1024 * 1024
            || length != width as usize * height as usize * 4
            || (pixels as usize).checked_add(length).is_none()
            || path_length > 32767
            || (path as usize).checked_add(path_length * 2).is_none()
        {
            return Err(INVALID);
        }
        let path = unsafe { super::path_copy(path, path_length)? };
        let pointer = pixels as usize;
        let cancelled = Arc::new(AtomicBool::new(false));
        let worker_cancel = cancelled.clone();
        let (reply, response) = mpsc::sync_channel(1);
        let worker = std::thread::Builder::new()
            .name("EzShot 비트맵 읽기".into())
            .spawn(move || {
                let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                    let output =
                        unsafe { std::slice::from_raw_parts_mut(pointer as *mut u8, length) };
                    decode(&path, width, height, output, &worker_cancel, frames)
                }))
                .unwrap_or(Err(PANIC));
                let _ = reply.send(result);
            })
            .map_err(|_| ALLOCATION)?;
        let result = super::wait(response, &cancelled, cancel, context);
        worker.join().map_err(|_| PANIC)?;
        result
    })
}
