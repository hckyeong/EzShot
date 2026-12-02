use crate::{ALLOCATION, CANCELLED, Cancel, INVALID, PANIC, boundary, check_cancel};
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
    mpsc,
};
use windows::{
    Win32::{Graphics::Imaging::*, System::Com::*, UI::Shell::SHCreateStreamOnFileEx},
    core::PCWSTR,
};

// 기존 파일을 덮어쓰지 않는 스트림으로 독립 알파 BGRA를 PNG에 기록합니다.
fn encode(
    path: &[u16],
    width: u32,
    height: u32,
    pixels: &[u8],
    cancel: &AtomicBool,
) -> Result<(), i32> {
    unsafe {
        CoInitializeEx(None, COINIT_MULTITHREADED)
            .ok()
            .map_err(|e| e.code().0)?;
        let _apartment = super::Apartment;
        let factory: IWICImagingFactory =
            CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER)
                .map_err(|e| e.code().0)?;
        let stream = SHCreateStreamOnFileEx(
            PCWSTR(path.as_ptr()),
            (STGM_READWRITE | STGM_SHARE_EXCLUSIVE | STGM_FAILIFTHERE).0,
            0,
            true,
            None,
        )
        .map_err(|e| e.code().0)?;
        let encoder = factory
            .CreateEncoder(&GUID_ContainerFormatPng, std::ptr::null())
            .map_err(|e| e.code().0)?;
        encoder
            .Initialize(&stream, WICBitmapEncoderNoCache)
            .map_err(|e| e.code().0)?;
        let mut frame = None;
        encoder
            .CreateNewFrame(&mut frame, std::ptr::null_mut())
            .map_err(|e| e.code().0)?;
        let frame = frame.ok_or(INVALID)?;
        frame.Initialize(None).map_err(|e| e.code().0)?;
        frame.SetSize(width, height).map_err(|e| e.code().0)?;
        frame.SetResolution(96., 96.).map_err(|e| e.code().0)?;
        let mut format = GUID_WICPixelFormat32bppBGRA;
        frame.SetPixelFormat(&mut format).map_err(|e| e.code().0)?;
        if format != GUID_WICPixelFormat32bppBGRA {
            return Err(INVALID);
        }
        for y in (0..height).step_by(64) {
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            let rows = (height - y).min(64);
            let start = y as usize * width as usize * 4;
            frame
                .WritePixels(
                    rows,
                    width * 4,
                    &pixels[start..start + rows as usize * width as usize * 4],
                )
                .map_err(|e| e.code().0)?;
        }
        frame.Commit().map_err(|e| e.code().0)?;
        encoder.Commit().map_err(|e| e.code().0)?;
        stream.Commit(STGC_DEFAULT).map_err(|e| e.code().0)?;
        Ok(())
    }
}

// PNG 저장은 별도 MTA에서 수행하고 입력 픽셀은 작업 종료까지 빌립니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_png_write(
    path: *const u16,
    path_length: usize,
    width: u32,
    height: u32,
    pixels: *const u8,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if width == 0
            || height == 0
            || width > 32768
            || height > 32768
            || u64::from(width) * u64::from(height) * 4 > 256 * 1024 * 1024
            || length != width as usize * height as usize * 4
            || pixels.is_null()
            || (pixels as usize).checked_add(length).is_none()
            || !crate::media::valid(path)
            || !(1..=32767).contains(&path_length)
            || (path as usize).checked_add(path_length * 2).is_none()
        {
            return Err(INVALID);
        }
        let words = unsafe { std::slice::from_raw_parts(path, path_length) };
        if words.contains(&0) {
            return Err(INVALID);
        }
        let text = String::from_utf16(words).map_err(|_| INVALID)?;
        if !std::path::Path::new(&text).is_absolute() {
            return Err(INVALID);
        }
        let mut path = words.to_vec();
        path.push(0);
        let pointer = pixels as usize;
        let cancelled = Arc::new(AtomicBool::new(false));
        let worker_cancel = cancelled.clone();
        let (reply, response) = mpsc::sync_channel(1);
        let worker = std::thread::Builder::new()
            .name("EzShot PNG 저장".into())
            .spawn(move || {
                let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                    let input = unsafe { std::slice::from_raw_parts(pointer as *const u8, length) };
                    encode(&path, width, height, input, &worker_cancel)
                }))
                .unwrap_or(Err(PANIC));
                let _ = reply.send(result);
            })
            .map_err(|_| ALLOCATION)?;
        let result = crate::media::wait(response, &cancelled, cancel, context);
        worker.join().map_err(|_| PANIC)?;
        result
    })
}
