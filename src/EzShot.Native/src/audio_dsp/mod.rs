mod dot;
mod fft;
pub(crate) mod limiter;
mod limiter_ffi;
#[cfg(test)]
mod limiter_tests;
pub(crate) mod mix;
pub(crate) mod resample;
pub(crate) mod stereo;
mod stereo_ffi;
pub(crate) mod tempo;
mod tempo_ffi;
#[cfg(test)]
mod tempo_tests;
#[cfg(test)]
mod tests;
pub(crate) mod wave_write;
mod wave_write_ffi;
use crate::{Cancel, INVALID, boundary};
use resample::{Progress, Resampler};
use std::sync::Mutex;

// 유효한 정렬·길이를 가진 호출자 버퍼만 FFI 경계에서 허용합니다.
fn valid<T>(pointer: *const T, length: usize) -> bool {
    length <= 16 * 1024 * 1024
        && (length == 0
            || (!pointer.is_null() && (pointer as usize).is_multiple_of(std::mem::align_of::<T>())))
        && length
            .checked_mul(std::mem::size_of::<T>())
            .and_then(|bytes| (pointer as usize).checked_add(bytes))
            .is_some()
}

// 읽기·쓰기 범위가 겹쳐 Rust의 참조 규약을 위반하는 입력을 거절합니다.
fn overlap(a: usize, a_size: usize, b: usize, b_size: usize) -> bool {
    a_size != 0 && b_size != 0 && a < b.saturating_add(b_size) && b < a.saturating_add(a_size)
}

// 운영체제 코덱 없이 동작하는 독립 스트리밍 표본률 변환기를 만듭니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_resampler_create(
    input_rate: u32,
    output_rate: u32,
    channels: u32,
    output: *mut *mut Mutex<Resampler>,
) -> i32 {
    boundary(|| {
        if !valid(output, 1) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let resampler = Resampler::new(input_rate, output_rate, channels)?;
        unsafe {
            *output = Box::into_raw(Box::new(Mutex::new(resampler)));
        }
        Ok(())
    })
}

// 입력·출력을 복사하지 않고 처리하며 반환 개수는 채널을 묶은 표본 프레임 수입니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_resampler_process(
    handle: *mut Mutex<Resampler>,
    input: *const f32,
    input_count: usize,
    output: *mut f32,
    output_count: usize,
    finish: u32,
    progress: *mut Progress,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(handle, 1)
            || !valid(input, input_count)
            || !valid(output, output_count)
            || !valid(progress, 1)
            || finish > 1
            || overlap(
                input as usize,
                input_count * 4,
                output as usize,
                output_count * 4,
            )
            || overlap(
                progress as usize,
                std::mem::size_of::<Progress>(),
                input as usize,
                input_count * 4,
            )
            || overlap(
                progress as usize,
                std::mem::size_of::<Progress>(),
                output as usize,
                output_count * 4,
            )
        {
            return Err(INVALID);
        }
        unsafe {
            *progress = Progress::default();
        }
        let input = if input_count == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(input, input_count) }
        };
        let output = if output_count == 0 {
            &mut []
        } else {
            unsafe { std::slice::from_raw_parts_mut(output, output_count) }
        };
        let mut state = unsafe { &*handle }.lock().map_err(|_| INVALID)?;
        let result = state.process(input, output, finish != 0, cancel, context)?;
        unsafe {
            *progress = result;
        }
        Ok(())
    })
}

// 같은 필터로 새 입력을 처리하거나 취소된 처리기를 초기 상태로 돌립니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_resampler_reset(handle: *mut Mutex<Resampler>) -> i32 {
    boundary(|| {
        if !valid(handle, 1) {
            return Err(INVALID);
        }
        unsafe { &*handle }.lock().map_err(|_| INVALID)?.reset();
        Ok(())
    })
}

// 호출자가 소유한 변환기와 제한된 필터·입력 버퍼를 최종 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_resampler_destroy(handle: *mut Mutex<Resampler>) -> i32 {
    boundary(|| {
        if !valid(handle, 1) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(handle) });
        Ok(())
    })
}
