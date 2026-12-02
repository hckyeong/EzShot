use super::{Settings, Writer};
use crate::media::valid;
use crate::{Cancel, INVALID, boundary, check_cancel};

// 독립 GIF 기록기 소유권을 호출자에게 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_gif_create(settings: Settings, output: *mut *mut Writer) -> i32 {
    boundary(|| {
        if !valid(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let writer = Writer::new(settings)?;
        unsafe {
            *output = Box::into_raw(Box::new(writer));
        }
        Ok(())
    })
}
// 집계 또는 기록을 수행하는 동안 호출자의 픽셀 버퍼만 빌립니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_gif_frame(
    writer: *const Writer,
    pixels: *const u8,
    length: usize,
    analyze: u32,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if !valid(writer)
            || pixels.is_null()
            || (pixels as usize).checked_add(length).is_none()
            || analyze > 1
        {
            return Err(INVALID);
        }
        let writer = unsafe { &*writer };
        if length != writer.settings.validate()? {
            return Err(INVALID);
        }
        let pixels = unsafe { std::slice::from_raw_parts(pixels, length) };
        if analyze == 1 {
            writer.analyze(pixels, cancel, context)
        } else {
            writer.write(pixels, cancel, context)
        }
    })
}
// 새 절대 경로만 허용하며 기존 출력 파일을 덮어쓰지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_gif_begin(
    writer: *const Writer,
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if !valid(writer)
            || !valid(path)
            || !(1..=32767).contains(&length)
            || (path as usize).checked_add(length * 2).is_none()
        {
            return Err(INVALID);
        }
        let words = unsafe { std::slice::from_raw_parts(path, length) };
        if words.contains(&0) {
            return Err(INVALID);
        }
        let path = String::from_utf16(words).map_err(|_| INVALID)?;
        if !std::path::Path::new(&path).is_absolute() {
            return Err(INVALID);
        }
        unsafe { &*writer }.begin(&path, cancel, context)
    })
}
// 완료한 GIF 파일을 닫고 게시 가능한 상태로 만듭니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_gif_finish(
    writer: *const Writer,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(writer) {
            return Err(INVALID);
        }
        unsafe { &*writer }.finish(cancel, context)
    })
}
// 마지막 호출이 반환된 기록기의 파일·팔레트·색인 버퍼를 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_gif_close(writer: *mut Writer) -> i32 {
    boundary(|| {
        if !valid(writer) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(writer) });
        Ok(())
    })
}
