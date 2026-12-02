use super::{overlap, resample::Progress, stereo::Stereo, valid};
use crate::{Cancel, INVALID, boundary};
use std::sync::Mutex;

// 운영체제 코덱 없이 동작하는 독립 스테레오·표본률 변환기를 만듭니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_stereo_create(
    input_rate: u32,
    output_rate: u32,
    channels: u32,
    mask: u32,
    output: *mut *mut Mutex<Stereo>,
) -> i32 {
    boundary(|| {
        if !valid(output, 1) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let stereo = Stereo::new(input_rate, output_rate, channels, mask)?;
        unsafe {
            *output = Box::into_raw(Box::new(Mutex::new(stereo)));
        }
        Ok(())
    })
}

// 입력·출력을 복사하지 않고 처리하며 반환 개수는 채널을 묶은 표본 프레임 수입니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_stereo_process(
    handle: *mut Mutex<Stereo>,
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
pub unsafe extern "C" fn ezshot_stereo_reset(handle: *mut Mutex<Stereo>) -> i32 {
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
pub unsafe extern "C" fn ezshot_stereo_destroy(handle: *mut Mutex<Stereo>) -> i32 {
    boundary(|| {
        if !valid(handle, 1) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(handle) });
        Ok(())
    })
}
