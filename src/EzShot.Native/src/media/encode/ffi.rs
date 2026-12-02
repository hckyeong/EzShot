use super::{Settings, Writer};
use crate::media::valid;
use crate::{Cancel, INVALID, boundary, check_cancel};

// 새 출력 경로는 기존 파일 여부와 별개로 절대 경로·UTF-16·널 문자를 검증합니다.
unsafe fn output_path(path: *const u16, length: usize) -> Result<Vec<u16>, i32> {
    if !valid(path)
        || !(1..=32767).contains(&length)
        || (path as usize).checked_add(length * 2).is_none()
    {
        return Err(INVALID);
    }
    let words = unsafe { std::slice::from_raw_parts(path, length) };
    if words.contains(&0) {
        return Err(INVALID);
    }
    let text = String::from_utf16(words).map_err(|_| INVALID)?;
    if !std::path::Path::new(&text).is_absolute() {
        return Err(INVALID);
    }
    let mut owned = words.to_vec();
    owned.push(0);
    Ok(owned)
}

// 설정과 경로를 복사하고 준비가 성공한 지속 MP4 기록기만 호출자에게 넘깁니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_mp4_open(
    settings: Settings,
    path: *const u16,
    length: usize,
    audio: *const u16,
    audio_length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut *mut Writer,
) -> i32 {
    boundary(|| {
        if !valid(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        check_cancel(cancel, context)?;
        settings.validate()?;
        let path = unsafe { output_path(path, length)? };
        let audio = if audio_length == 0 {
            None
        } else {
            if audio_length > 32767 || (audio as usize).checked_add(audio_length * 2).is_none() {
                return Err(INVALID);
            }
            Some(unsafe { crate::media::path_copy(audio, audio_length)? })
        };
        let writer = Writer::open(settings, path, audio, cancel, context)?;
        unsafe {
            *output = Box::into_raw(Box::new(writer));
        }
        Ok(())
    })
}

// 호출자가 응답까지 소유하는 고정 BGRA 한 장을 변환·인코딩합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_mp4_write(
    writer: *const Writer,
    pixels: *const u8,
    length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if !valid(writer) || pixels.is_null() || (pixels as usize).checked_add(length).is_none() {
            return Err(INVALID);
        }
        let writer = unsafe { &*writer };
        if length != writer.frame_bytes {
            return Err(INVALID);
        }
        writer.request(Some((pixels as usize, length)), cancel, context)
    })
}

// 모든 입력을 받은 인코더를 배출하고 파일을 닫은 뒤 완료를 알립니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_mp4_finish(
    writer: *const Writer,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if !valid(writer) {
            return Err(INVALID);
        }
        unsafe { &*writer }.request(None, cancel, context)
    })
}

// 소유권이 반환된 기록기와 전용 작업 스레드를 함께 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_mp4_close(writer: *mut Writer) -> i32 {
    boundary(|| {
        if !valid(writer) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(writer) });
        Ok(())
    })
}
