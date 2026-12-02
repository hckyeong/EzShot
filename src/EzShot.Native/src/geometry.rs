use crate::{INVALID, boundary};

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct Rect {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

// 기존 손잡이 번호를 그대로 보존하여 모서리·변 중앙의 방향을 구합니다.
pub(crate) fn direction(handle: i32) -> Result<(f64, f64), i32> {
    match handle {
        0 => Ok((-1., -1.)),
        1 => Ok((1., -1.)),
        2 => Ok((-1., 1.)),
        3 => Ok((1., 1.)),
        4 => Ok((-1., 0.)),
        5 => Ok((1., 0.)),
        6 => Ok((0., -1.)),
        7 => Ok((0., 1.)),
        _ => Err(INVALID),
    }
}

// 관리 엔진의 NaN 전달 규칙과 부호 있는 0을 보존합니다.
pub(crate) fn max(a: f64, b: f64) -> f64 {
    if a.is_nan() {
        a
    } else if b.is_nan() {
        b
    } else if a == 0. && b == 0. {
        if a.is_sign_negative() && b.is_sign_negative() {
            -0.
        } else {
            0.
        }
    } else {
        a.max(b)
    }
}

// 최소값의 NaN 전달과 음의 0 우선 규칙을 관리 엔진과 맞춥니다.
pub(crate) fn min(a: f64, b: f64) -> f64 {
    if a.is_nan() {
        a
    } else if b.is_nan() {
        b
    } else if a == 0. && b == 0. {
        if a.is_sign_negative() || b.is_sign_negative() {
            -0.
        } else {
            0.
        }
    } else {
        a.min(b)
    }
}

// 정해진 손잡이의 모서리 또는 변 중앙 좌표를 계산합니다.
pub(crate) fn handle_position(rect: Rect, handle: i32) -> Result<(f64, f64), i32> {
    let (x, y) = direction(handle)?;
    Ok((
        rect.x + (x + 1.) * rect.width / 2.,
        rect.y + (y + 1.) * rect.height / 2.,
    ))
}

// 반대 변 또는 중심을 고정하여 지정한 크기를 적용합니다.
pub(crate) fn with_size(
    original: Rect,
    handle: i32,
    width: f64,
    height: f64,
    centered: bool,
) -> Result<Rect, i32> {
    let (sx, sy) = direction(handle)?;
    Ok(Rect {
        x: original.x
            + if centered {
                (original.width - width) / 2.
            } else if sx < 0. {
                original.width - width
            } else {
                0.
            },
        y: original.y
            + if centered {
                (original.height - height) / 2.
            } else if sy < 0. {
                original.height - height
            } else {
                0.
            },
        width,
        height,
    })
}

// 호출자에게 손잡이 좌표를 값으로 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_handle_position(
    rect: Rect,
    handle: i32,
    x: *mut f64,
    y: *mut f64,
) -> i32 {
    boundary(|| {
        if x.is_null()
            || y.is_null()
            || !(x as usize).is_multiple_of(align_of::<f64>())
            || !(y as usize).is_multiple_of(align_of::<f64>())
        {
            return Err(INVALID);
        }
        let result = handle_position(rect, handle)?;
        unsafe {
            *x = result.0;
            *y = result.1;
        }
        Ok(())
    })
}

// 호출자가 지정한 크기와 고정점을 검증한 후 좌표로 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_resize_with_size(
    original: Rect,
    handle: i32,
    width: f64,
    height: f64,
    centered: u32,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if output.is_null() || !(output as usize).is_multiple_of(align_of::<Rect>()) || centered > 1
        {
            return Err(INVALID);
        }
        unsafe {
            *output = with_size(original, handle, width, height, centered != 0)?;
        }
        Ok(())
    })
}

// 원래 반대 변 또는 중심을 고정하여 영상 배치 크기를 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_resize(
    original: Rect,
    handle: i32,
    dx: f64,
    dy: f64,
    preserve: u32,
    shift: u32,
    centered: u32,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if output.is_null()
            || !(output as usize).is_multiple_of(align_of::<Rect>())
            || preserve > 1
            || shift > 1
            || centered > 1
        {
            return Err(INVALID);
        }
        let (sx, sy) = direction(handle)?;
        let factor = if centered != 0 { 2. } else { 1. };
        let mut width = max(1., original.width + dx * sx * factor);
        let mut height = max(1., original.height + dy * sy * factor);
        if sx != 0. && sy != 0. && (preserve != 0 || shift != 0) {
            let scale =
                if (width / original.width - 1.).abs() >= (height / original.height - 1.).abs() {
                    width / original.width
                } else {
                    height / original.height
                };
            let scale = max(scale, max(1. / original.width, 1. / original.height));
            width = original.width * scale;
            height = original.height * scale;
        }
        unsafe {
            *output = with_size(original, handle, width, height, centered != 0)?;
        }
        Ok(())
    })
}

// 영상과 효과의 몸통 이동에 Shift 축 고정을 적용하고 크기를 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_placement_move(
    original: Rect,
    mut dx: f64,
    mut dy: f64,
    shift: u32,
    output: *mut Rect,
) -> i32 {
    boundary(|| {
        if output.is_null() || !(output as usize).is_multiple_of(align_of::<Rect>()) || shift > 1 {
            return Err(INVALID);
        }
        if shift != 0 {
            if dx.abs() >= dy.abs() {
                dy = 0.;
            } else {
                dx = 0.;
            }
        }
        unsafe {
            *output = Rect {
                x: original.x + dx,
                y: original.y + dy,
                ..original
            };
        }
        Ok(())
    })
}
