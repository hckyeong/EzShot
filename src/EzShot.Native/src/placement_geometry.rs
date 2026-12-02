use crate::{INVALID, boundary, geometry::Rect};
use std::collections::HashSet;

const CROP: i32 = 10;
const SCALE: i32 = 11;
const PLACEMENT: i32 = 12;
const CANVAS: i32 = 13;
const RESOLUTION: i32 = 14;
const ASPECT: i32 = 15;
const PRESET: i32 = 16;
const SOURCE: i32 = 17;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Crop {
    pub left: f64,
    pub top: f64,
    pub right: f64,
    pub bottom: f64,
}

#[repr(C)]
pub struct Placement {
    pub id: [u8; 16],
    pub rect: Rect,
    pub crop: Crop,
    pub cropped: u32,
    pub reserved: u32,
}

// 공개 입력 포인터의 널과 정렬을 확인합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 바이트 길이를 검증한 호출 범위에서만 배열을 빌립니다.
unsafe fn slice<'a, T>(pointer: *const T, count: usize) -> Result<&'a [T], i32> {
    if count == 0 {
        return Ok(&[]);
    }
    if !aligned(pointer) || count > isize::MAX as usize / size_of::<T>() {
        return Err(INVALID);
    }
    Ok(unsafe { std::slice::from_raw_parts(pointer, count) })
}

// 원본 좌표 비율이 유한한 비어 있지 않은 영역인지 확인합니다.
fn validate(crop: Crop) -> Result<(), i32> {
    if ![crop.left, crop.top, crop.right, crop.bottom]
        .iter()
        .all(|v| v.is_finite())
        || crop.left < 0.
        || crop.top < 0.
        || crop.right > 1.
        || crop.bottom > 1.
        || crop.right <= crop.left
        || crop.bottom <= crop.top
    {
        return Err(CROP);
    }
    Ok(())
}

// 정수 경계의 극소 오차만 기존 짝수 쪽 반올림 규칙으로 안정화합니다.
fn stabilize(value: f64) -> f64 {
    let integer = value.round_ties_even();
    if (value - integer).abs() < 0.000000001 {
        integer
    } else {
        value
    }
}

// 현재 배율을 유지한 원본 전체의 좌표를 복원하고 범위를 확인합니다.
fn full(rect: Rect, crop: Crop) -> Result<Rect, i32> {
    validate(crop)?;
    let width = stabilize(rect.width / (crop.right - crop.left));
    let height = stabilize(rect.height / (crop.bottom - crop.top));
    let x = stabilize(rect.x - crop.left * width);
    let y = stabilize(rect.y - crop.top * height);
    if ![width, height, x, y, x + width, y + height]
        .iter()
        .all(|v| v.is_finite())
        || width <= 0.
        || height <= 0.
    {
        return Err(SCALE);
    }
    Ok(Rect {
        x,
        y,
        width,
        height,
    })
}

// 관리 Clamp와 같이 역전 경계를 거부하고 NaN 입력을 그대로 전달합니다.
fn clamp(value: f64, min: f64, max: f64) -> Result<f64, i32> {
    if min > max {
        return Err(INVALID);
    }
    Ok(if value < min {
        min
    } else if value > max {
        max
    } else {
        value
    })
}

// 호출 경계에서 자르기 비율만 검증합니다.
#[unsafe(no_mangle)]
pub extern "C" fn ezshot_crop_validate(crop: Crop) -> i32 {
    boundary(|| validate(crop))
}

// 원본 전체 위치를 관리 계층으로 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_crop_full(rect: Rect, crop: Crop, output: *mut Rect) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = full(rect, crop)?;
        }
        Ok(())
    })
}

// 손잡이 결과를 원본 안으로 제한하고 가시 경계와 자르기 비율을 함께 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_crop_bounds(
    original: Rect,
    crop: Crop,
    rectangle: Rect,
    output: *mut Rect,
    output_crop: *mut Crop,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(output_crop) {
            return Err(INVALID);
        }
        let entire = full(original, crop)?;
        let minimum_width = original.width.min(1.);
        let minimum_height = original.height.min(1.);
        let left = clamp(
            rectangle.x,
            entire.x,
            entire.x + entire.width - minimum_width,
        )?;
        let top = clamp(
            rectangle.y,
            entire.y,
            entire.y + entire.height - minimum_height,
        )?;
        let right = clamp(
            rectangle.x + rectangle.width,
            left + minimum_width,
            entire.x + entire.width,
        )?;
        let bottom = clamp(
            rectangle.y + rectangle.height,
            top + minimum_height,
            entire.y + entire.height,
        )?;
        let result = Crop {
            left: clamp((left - entire.x) / entire.width, 0., 1.)?,
            top: clamp((top - entire.y) / entire.height, 0., 1.)?,
            right: clamp((right - entire.x) / entire.width, 0., 1.)?,
            bottom: clamp((bottom - entire.y) / entire.height, 0., 1.)?,
        };
        validate(result)?;
        unsafe {
            *output = Rect {
                x: left,
                y: top,
                width: right - left,
                height: bottom - top,
            };
            *output_crop = result;
        }
        Ok(())
    })
}

// 픽셀 합집합의 올림 크기를 출력 가능한 짝수 정수로 변환합니다.
fn even_size(size: f64) -> Result<f64, i32> {
    let value = (size / 2.).ceil() * 2.;
    if !value.is_finite() || value <= 0. || value > f64::from(i32::MAX) {
        return Err(CANVAS);
    }
    Ok(value)
}

// 모든 배치를 검증한 후 실제 클립이 사용하는 배치의 합집합만 캔버스로 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_canvas_bounds(
    placements: *const Placement,
    count: usize,
    referenced: *const [u8; 16],
    referenced_count: usize,
    fallback: Rect,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let placements = unsafe { slice(placements, count)? };
        let references = unsafe { slice(referenced, referenced_count)? };
        let mut ids = HashSet::new();
        ids.try_reserve(references.len())
            .map_err(|_| crate::ALLOCATION)?;
        ids.extend(references.iter().copied());
        let mut bounds: Option<(f64, f64, f64, f64)> = None;
        for placement in placements {
            let rect = placement.rect;
            if placement.reserved != 0 || placement.cropped > 1 {
                return Err(INVALID);
            }
            if ![
                rect.x,
                rect.y,
                rect.width,
                rect.height,
                rect.x + rect.width,
                rect.y + rect.height,
            ]
            .iter()
            .all(|v| v.is_finite())
                || rect.width <= 0.
                || rect.height <= 0.
            {
                return Err(PLACEMENT);
            }
            if placement.cropped != 0 {
                full(rect, placement.crop)?;
            }
            if !ids.contains(&placement.id) {
                continue;
            }
            let right = rect.x + rect.width;
            let bottom = rect.y + rect.height;
            bounds = Some(match bounds {
                None => (rect.x, rect.y, right, bottom),
                // 같은 수치는 앞 배치를 유지하여 기존 열거 순서의 부호 있는 0도 보존합니다.
                Some((x, y, r, b)) => (
                    if rect.x < x { rect.x } else { x },
                    if rect.y < y { rect.y } else { y },
                    if right > r { right } else { r },
                    if bottom > b { bottom } else { b },
                ),
            });
        }
        let result = if let Some((x, y, right, bottom)) = bounds {
            let x = x.floor();
            let y = y.floor();
            Rect {
                x,
                y,
                width: even_size(right.ceil() - x)?,
                height: even_size(bottom.ceil() - y)?,
            }
        } else {
            fallback
        };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}

// 자른 원본 비율을 유지한 실제 영상 사각형을 배치 중앙에 맞춥니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_content_bounds(
    placement: Rect,
    crop: Crop,
    stretch: u32,
    width: i32,
    height: i32,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if !aligned(output) || stretch > 1 {
            return Err(INVALID);
        }
        if width <= 0 || height <= 0 {
            return Err(SOURCE);
        }
        let result = if stretch != 0 {
            placement
        } else {
            let visible_width = f64::from(width) * (crop.right - crop.left);
            let visible_height = f64::from(height) * (crop.bottom - crop.top);
            let sx = placement.width / visible_width;
            let sy = placement.height / visible_height;
            let scale = if sx.is_nan() {
                sx
            } else if sy.is_nan() {
                sy
            } else {
                sx.min(sy)
            };
            let width = visible_width * scale;
            let height = visible_height * scale;
            Rect {
                x: placement.x + (placement.width - width) / 2.,
                y: placement.y + (placement.height - height) / 2.,
                width,
                height,
            }
        };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}

// 수동 해상도를 기존 범위의 가장 가까운 짝수 픽셀로 반올림합니다.
fn even_pixels(value: f64) -> Result<i32, i32> {
    if !value.is_finite() || !(2. ..=8192.).contains(&value) {
        return Err(RESOLUTION);
    }
    Ok(((value / 2.).round() * 2.) as i32)
}

// 한 변과 비율로 짝수 출력 해상도를 계산합니다.
fn dimension(value: f64, is_width: bool, ratio: f64) -> Result<(i32, i32), i32> {
    if !ratio.is_finite() || ratio <= 0. {
        return Err(ASPECT);
    }
    let pixels = even_pixels(value)?;
    Ok(if is_width {
        (pixels, even_pixels(f64::from(pixels) / ratio)?)
    } else {
        (even_pixels(f64::from(pixels) * ratio)?, pixels)
    })
}

// 직접 입력·비율 고정·긴 변 프리셋의 해상도 계산을 같은 규칙으로 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_canvas_resolution(
    mode: u32,
    first: f64,
    second: f64,
    option: i32,
    width: *mut i32,
    height: *mut i32,
) -> i32 {
    boundary(|| {
        if !aligned(width) || !aligned(height) {
            return Err(INVALID);
        }
        let result = match mode {
            0 => {
                let value = even_pixels(first)?;
                (value, value)
            }
            1 if (0..=1).contains(&option) => dimension(first, option != 0, second)?,
            2 => {
                if ![1920, 2880, 3840].contains(&option) {
                    return Err(PRESET);
                }
                even_pixels(first)?;
                even_pixels(second)?;
                dimension(f64::from(option), first >= second, first / second)?
            }
            _ => return Err(INVALID),
        };
        unsafe {
            *width = result.0;
            *height = result.1;
        }
        Ok(())
    })
}
