use super::{
    valid,
    wave_write::{WaveWriter, io_code},
};
use crate::{Cancel, INVALID, boundary, check_cancel};
use std::os::windows::fs::OpenOptionsExt;
use std::{
    fs::{File, OpenOptions},
    io::BufWriter,
    path::Path,
    sync::Mutex,
};

type Writer = Mutex<WaveWriter<BufWriter<File>>>;

// 호출자가 정한 새 임시 경로만 만들며 기존 파일 덮어쓰기와 동시 쓰기·삭제를 막습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pcm_wave_create(
    path: *const u16,
    length: usize,
    rate: u32,
    channels: u32,
    mask: u32,
    bits: u32,
    output: *mut *mut Writer,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(path, length)
            || !(1..=32767).contains(&length)
            || !valid(output, 1)
            || super::overlap(
                path as usize,
                length * 2,
                output as usize,
                std::mem::size_of::<*mut Writer>(),
            )
        {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        WaveWriter::<BufWriter<File>>::validate(rate, channels, mask, bits)?;
        let words = unsafe { std::slice::from_raw_parts(path, length) };
        if words.contains(&0) {
            return Err(INVALID);
        }
        let text = String::from_utf16(words).map_err(|_| INVALID)?;
        let path = Path::new(&text);
        if !path.is_absolute() {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .share_mode(1)
            .open(path)
            .map_err(io_code)?;
        let writer = WaveWriter::new(
            BufWriter::with_capacity(65536, file),
            rate,
            channels,
            mask,
            bits,
        )?;
        unsafe {
            *output = Box::into_raw(Box::new(Mutex::new(writer)));
        }
        Ok(())
    })
}

// 원본 버퍼를 빌려 제한된 블록 단위로 변환·기록합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pcm_wave_write(
    handle: *mut Writer,
    input: *const f32,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(handle, 1) || !valid(input, length) {
            return Err(INVALID);
        }
        let values = if length == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(input, length) }
        };
        unsafe { &*handle }
            .lock()
            .map_err(|_| INVALID)?
            .write(values, cancel, context)
    })
}

// 최종 길이를 저장하고 실제 기록된 채널 프레임 수를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pcm_wave_finish(
    handle: *mut Writer,
    frames: *mut u64,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(handle, 1) || !valid(frames, 1) {
            return Err(INVALID);
        }
        let count = unsafe { &*handle }
            .lock()
            .map_err(|_| INVALID)?
            .finish(cancel, context)?;
        unsafe {
            *frames = count;
        }
        Ok(())
    })
}

// 파일 핸들만 닫고 미완료 파일 삭제·완료 파일 게시 책임은 호출자의 작업 폴더에 둡니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pcm_wave_destroy(handle: *mut Writer) -> i32 {
    boundary(|| {
        if !valid(handle, 1) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(handle) });
        Ok(())
    })
}
