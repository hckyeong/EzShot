use super::{path, wave::Wave};
use crate::{INVALID, PANIC, boundary};
use std::sync::Mutex;

// 장치 형식을 유지하는 원시 WAV 기록기를 만들며 실패 시 소유권을 넘기지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_wave_open(
    file: *const u16,
    length: usize,
    format: *const u8,
    format_length: usize,
    output: *mut *mut Mutex<Wave>,
) -> i32 {
    boundary(|| {
        if output.is_null()
            || !(output as usize).is_multiple_of(std::mem::align_of::<*mut Mutex<Wave>>())
            || format.is_null()
            || !(18..=65553).contains(&format_length)
        {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let file = unsafe { path(file, length)? };
        let wave = Wave::create(&file, unsafe {
            std::slice::from_raw_parts(format, format_length)
        })?;
        unsafe {
            *output = Box::into_raw(Box::new(Mutex::new(wave)));
        }
        Ok(())
    })
}

// 호출 동안 빌린 데이터 또는 무음 바이트를 기록하고 완료된 기록량을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_wave_write(
    wave: *mut Mutex<Wave>,
    data: *const u8,
    length: usize,
    silent: u32,
    bytes: *mut u64,
) -> i32 {
    boundary(|| {
        if wave.is_null()
            || bytes.is_null()
            || !(bytes as usize).is_multiple_of(8)
            || silent > 1
            || length > 64 * 1024 * 1024
            || (length > 0 && silent == 0 && data.is_null())
        {
            return Err(INVALID);
        }
        let mut wave = unsafe { &*wave }.lock().map_err(|_| PANIC)?;
        if silent == 1 {
            wave.silence(length)?;
        } else if length > 0 {
            wave.write(unsafe { std::slice::from_raw_parts(data, length) })?;
        } else {
            wave.write(&[])?;
        }
        unsafe {
            *bytes = wave.bytes();
        }
        Ok(())
    })
}

// WAV 헤더를 확정하고 이후 쓰기를 거절합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_wave_finish(wave: *mut Mutex<Wave>) -> i32 {
    boundary(|| {
        if wave.is_null() {
            return Err(INVALID);
        }
        unsafe { &*wave }.lock().map_err(|_| PANIC)?.finish()?;
        Ok(())
    })
}

// 기록기와 파일의 단일 소유권을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_wave_close(wave: *mut Mutex<Wave>) -> i32 {
    boundary(|| {
        if !wave.is_null() {
            drop(unsafe { Box::from_raw(wave) });
        }
        Ok(())
    })
}
