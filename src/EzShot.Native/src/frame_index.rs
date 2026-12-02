use crate::{ALLOCATION, INVALID, boundary};
use std::collections::HashMap;
use std::sync::Mutex;

pub struct FrameIndex(Mutex<HashMap<i64, [u64; 64]>>);
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct FrameRange {
    start: i64,
    end: i64,
}

// 프레임 페이지의 소유 상태를 생성하고 호출자에게 불투명 핸들을 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_index_create(output: *mut *mut FrameIndex) -> i32 {
    boundary(|| {
        if output.is_null() || !(output as usize).is_multiple_of(align_of::<*mut FrameIndex>()) {
            return Err(INVALID);
        }
        // 할당 실패는 프로세스를 종료하지 않고 호출자에게 반환합니다.
        let pointer = unsafe { std::alloc::alloc(std::alloc::Layout::new::<FrameIndex>()) }
            as *mut FrameIndex;
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(FrameIndex(Mutex::new(HashMap::new())));
            *output = pointer;
        }
        Ok(())
    })
}

// 연결 계층의 SafeHandle이 마지막 참조를 반환한 뒤 상태를 한 번 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_index_destroy(handle: *mut FrameIndex) -> i32 {
    boundary(|| {
        if !handle.is_null() {
            unsafe {
                drop(Box::from_raw(handle));
            }
        }
        Ok(())
    })
}

// 해당 프레임 비트만 변경하고 마지막 비트가 지워진 페이지를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_index_change(handle: *mut FrameIndex, frame: i64, add: u32) -> i32 {
    boundary(|| {
        if handle.is_null() || add > 1 || (add == 1 && frame < 0) {
            return Err(INVALID);
        }
        let mut pages = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let key = frame >> 12;
        let word = ((frame & 4095) >> 6) as usize;
        let bit = 1u64 << (frame & 63);
        if add == 1 {
            if !pages.contains_key(&key) {
                pages.try_reserve(1).map_err(|_| ALLOCATION)?;
            }
            pages.entry(key).or_insert([0; 64])[word] |= bit;
        } else if let Some(bits) = pages.get_mut(&key) {
            bits[word] &= !bit;
            if bits.iter().all(|&v| v == 0) {
                pages.remove(&key);
            }
        }
        Ok(())
    })
}

// 페이지 수 또는 첫 미완성 프레임을 워드 단위로 검색합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_index_query(
    handle: *mut FrameIndex,
    kind: u32,
    start: i64,
    end: i64,
    output: *mut i64,
) -> i32 {
    boundary(|| {
        if handle.is_null()
            || output.is_null()
            || !(output as usize).is_multiple_of(8)
            || kind > 1
            || (kind == 1 && start < 0)
        {
            return Err(INVALID);
        }
        let pages = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        if kind == 0 {
            unsafe {
                *output = pages.len() as i64;
            }
            return Ok(());
        }
        let mut cursor = start;
        let mut result = end;
        while cursor < end {
            let Some(bits) = pages.get(&(cursor >> 12)) else {
                result = cursor;
                break;
            };
            let missing = !bits[((cursor & 4095) >> 6) as usize] & (u64::MAX << (cursor & 63));
            if missing != 0 {
                result = end.min((cursor & !63) + missing.trailing_zeros() as i64);
                break;
            }
            if cursor > i64::MAX - 64 {
                break;
            }
            cursor = (cursor & !63) + 64;
        }
        unsafe {
            *output = result;
        }
        Ok(())
    })
}

// 관리 측에서 확보한 페이지 배열에 잠금 시점의 독립 복사본을 기록합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_index_capture(
    handle: *mut FrameIndex,
    keys: *mut i64,
    bits: *mut u64,
    capacity: usize,
) -> i32 {
    boundary(|| {
        if handle.is_null() {
            return Err(INVALID);
        }
        let pages = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        if pages.len() != capacity || capacity > 16_777_216 {
            return Err(INVALID);
        }
        if capacity == 0 {
            return Ok(());
        }
        if keys.is_null()
            || bits.is_null()
            || !(keys as usize).is_multiple_of(8)
            || !(bits as usize).is_multiple_of(8)
        {
            return Err(INVALID);
        }
        let kp = keys as usize;
        let bp = bits as usize;
        let ke = kp.checked_add(capacity * 8).ok_or(INVALID)?;
        let be = bp.checked_add(capacity * 512).ok_or(INVALID)?;
        if kp < be && bp < ke {
            return Err(INVALID);
        }
        for (i, (key, words)) in pages.iter().enumerate() {
            unsafe {
                *keys.add(i) = *key;
                std::ptr::copy_nonoverlapping(words.as_ptr(), bits.add(i * 64), 64);
            }
        }
        Ok(())
    })
}

// 정렬된 페이지의 연속 비트를 합쳐 출력 개수 또는 실제 구간 배열을 만듭니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_index_merge(
    keys: *const i64,
    words: *const u64,
    count: usize,
    output: *mut FrameRange,
    capacity: usize,
    written: *mut usize,
) -> i32 {
    boundary(|| {
        if written.is_null()
            || !(written as usize).is_multiple_of(align_of::<usize>())
            || count > 16_777_216
        {
            return Err(INVALID);
        }
        if count == 0 {
            unsafe {
                *written = 0;
            }
            return Ok(());
        }
        if keys.is_null()
            || words.is_null()
            || !(keys as usize).is_multiple_of(8)
            || !(words as usize).is_multiple_of(8)
            || (!output.is_null() && !(output as usize).is_multiple_of(8))
        {
            return Err(INVALID);
        }
        let keys = unsafe { std::slice::from_raw_parts(keys, count) };
        let words = unsafe { std::slice::from_raw_parts(words, count * 64) };
        let mut order = Vec::new();
        order.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        order.extend(0..count);
        order.sort_unstable_by_key(|&i| keys[i]);
        let mut start = -1i64;
        let mut end = -1i64;
        let mut length = 0usize;
        // 호출자는 출력과 입력을 겹치지 않는 독립 배열로 전달합니다.
        let mut emit = |start: i64, end: i64| -> Result<(), i32> {
            if !output.is_null() {
                if length >= capacity {
                    return Err(INVALID);
                }
                unsafe {
                    *output.add(length) = FrameRange { start, end };
                }
            }
            length += 1;
            Ok(())
        };
        for page in order {
            for word in 0..64 {
                let mut bits = words[page * 64 + word];
                while bits != 0 {
                    let offset = bits.trailing_zeros();
                    let run = (!(bits >> offset)).trailing_zeros();
                    let frame = keys[page]
                        .wrapping_shl(12)
                        .wrapping_add((word * 64) as i64)
                        .wrapping_add(offset as i64);
                    let next = offset + run;
                    bits = if next >= 64 {
                        0
                    } else {
                        bits & (u64::MAX << next)
                    };
                    if frame == end {
                        end = end.wrapping_add(run as i64);
                        continue;
                    }
                    if start >= 0 {
                        emit(start, end)?;
                    }
                    start = frame;
                    end = frame.wrapping_add(run as i64);
                }
            }
        }
        if start >= 0 {
            emit(start, end)?;
        }
        unsafe {
            *written = length;
        }
        Ok(())
    })
}
