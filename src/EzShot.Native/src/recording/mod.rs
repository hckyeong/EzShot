mod loopback;
mod wave;
mod wave_ffi;

use crate::{Cancel, INVALID, boundary, check_cancel};
use std::os::windows::ffi::OsStringExt;
use std::path::PathBuf;

type Started = Option<extern "C" fn(i64, usize) -> i32>;

// 녹음 경로의 길이·정렬·널 문자를 확인하고 호출자 메모리와 분리합니다.
unsafe fn path(pointer: *const u16, length: usize) -> Result<PathBuf, i32> {
    if pointer.is_null() || !(pointer as usize).is_multiple_of(2) || !(1..=32767).contains(&length)
    {
        return Err(INVALID);
    }
    let units = unsafe { std::slice::from_raw_parts(pointer, length) };
    if units.contains(&0) {
        return Err(INVALID);
    }
    Ok(PathBuf::from(std::ffi::OsString::from_wide(units)))
}

// 시작 시각을 한 번 알리고 중지 후 WAV 확정·장치 해제까지 같은 호출에서 완료합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_loopback_record(
    file: *const u16,
    length: usize,
    started: Started,
    stop: Cancel,
    context: usize,
    bytes: *mut u64,
) -> i32 {
    boundary(|| {
        if bytes.is_null()
            || !(bytes as usize).is_multiple_of(8)
            || started.is_none()
            || stop.is_none()
        {
            return Err(INVALID);
        }
        unsafe {
            *bytes = 0;
        }
        check_cancel(stop, context)?;
        let file = unsafe { path(file, length)? };
        let result = loopback::record(&file, started.unwrap(), stop, context)?;
        unsafe {
            *bytes = result;
        }
        Ok(())
    })
}
