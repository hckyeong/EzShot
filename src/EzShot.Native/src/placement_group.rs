use crate::{
    ALLOCATION, INVALID, boundary,
    geometry::{Rect, direction, max, with_size},
};
use std::collections::HashSet;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Item {
    pub id: [u8; 16],
    pub rect: Rect,
}
#[repr(C)]
pub struct Transformed {
    pub index: usize,
    pub rect: Rect,
}

// 구조체 포인터의 널과 정렬을 확인합니다.
pub(crate) fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 호출 범위에서 사용할 배열의 바이트 한계를 검증합니다.
pub(crate) unsafe fn slice<'a, T>(pointer: *const T, count: usize) -> Result<&'a [T], i32> {
    if count == 0 {
        return Ok(&[]);
    }
    if !aligned(pointer) || count > isize::MAX as usize / size_of::<T>() {
        return Err(INVALID);
    }
    Ok(unsafe { std::slice::from_raw_parts(pointer, count) })
}

// 기존 열거형 최소값의 NaN과 같은 값 순서를 유지합니다.
fn sequence_min(a: f64, b: f64) -> f64 {
    if b.is_nan() || b < a { b } else { a }
}

// 기존 열거형 최대값처럼 숫자가 있으면 NaN을 제외합니다.
fn sequence_max(a: f64, b: f64) -> f64 {
    if a.is_nan() || b > a { b } else { a }
}

// 선택 묶음의 전체 사각형을 원본 순서에서 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_group_bounds(
    input: *const Item,
    count: usize,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let items = unsafe { slice(input, count)? };
        let first = items.first().ok_or(INVALID)?.rect;
        let (mut x, mut y, mut right, mut bottom) = (
            first.x,
            first.y,
            first.x + first.width,
            first.y + first.height,
        );
        for item in &items[1..] {
            x = sequence_min(x, item.rect.x);
            y = sequence_min(y, item.rect.y);
            right = sequence_max(right, item.rect.x + item.rect.width);
            bottom = sequence_max(bottom, item.rect.y + item.rect.height);
        }
        unsafe {
            *output = Rect {
                x,
                y,
                width: right - x,
                height: bottom - y,
            };
        }
        Ok(())
    })
}

// 가장 작은 자식도 1픽셀 이상이 되도록 묶음 전체의 배율을 제한합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_group_constrain(
    input: *const Item,
    count: usize,
    original: Rect,
    target: Rect,
    handle: i32,
    preserve: u32,
    shift: u32,
    centered: u32,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if !aligned(output) || preserve > 1 || shift > 1 || centered > 1 {
            return Err(INVALID);
        }
        let (x, y) = direction(handle)?;
        let items = unsafe { slice(input, count)? };
        let first = items.first().ok_or(INVALID)?.rect;
        let (mut min_x, mut min_y) = (1. / first.width, 1. / first.height);
        for item in &items[1..] {
            min_x = sequence_max(min_x, 1. / item.rect.width);
            min_y = sequence_max(min_y, 1. / item.rect.height);
        }
        let (mut sx, mut sy) = (
            target.width / original.width,
            target.height / original.height,
        );
        if x != 0. && y != 0. && (preserve != 0 || shift != 0) {
            sx = max(max(sx, sy), max(min_x, min_y));
            sy = sx;
        } else {
            if x != 0. {
                sx = max(sx, min_x);
            }
            if y != 0. {
                sy = max(sy, min_y);
            }
        }
        unsafe {
            *output = with_size(
                original,
                handle,
                original.width * sx,
                original.height * sy,
                centered != 0,
            )?;
        }
        Ok(())
    })
}

// 중복 배치를 한 번만 변환하고 원본 인덱스로 편집 속성을 연결하게 합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_group_apply(
    input: *const Item,
    count: usize,
    original: Rect,
    target: Rect,
    resize: u32,
    output: *mut Transformed,
    capacity: usize,
    written: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(written) || resize > 1 || capacity < count || (count != 0 && !aligned(output)) {
            return Err(INVALID);
        }
        let items = unsafe { slice(input, count)? };
        let (sx, sy) = if resize != 0 {
            (
                target.width / original.width,
                target.height / original.height,
            )
        } else {
            (1., 1.)
        };
        let mut seen = HashSet::new();
        seen.try_reserve(items.len()).map_err(|_| ALLOCATION)?;
        let mut total = 0;
        for (index, item) in items.iter().enumerate() {
            if !seen.insert(item.id) {
                continue;
            }
            let rect = Rect {
                x: target.x + (item.rect.x - original.x) * sx,
                y: target.y + (item.rect.y - original.y) * sy,
                width: item.rect.width * sx,
                height: item.rect.height * sy,
            };
            unsafe {
                output.add(total).write(Transformed { index, rect });
            }
            total += 1;
        }
        unsafe {
            *written = total;
        }
        Ok(())
    })
}
