use crate::timeline_selection::Range;
use crate::{INVALID, boundary, placement_group::aligned};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct App {
    pub recording_fps: i32,
    pub quality: i32,
    pub ram: i32,
    pub divisor: i32,
    pub preview_fps: i32,
}
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Size {
    pub width: i32,
    pub height: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Video {
    pub stroke_width: f64,
    pub opacity: f64,
    pub font_size: f64,
    pub strength: f64,
    pub timeline_height: f64,
    pub export_fps: f64,
    pub export_mbps: f64,
    pub recording_mbps: f64,
    pub export_preset: i32,
    pub export_format: i32,
    pub export_scale: i32,
    pub export_palette: i32,
    pub recording_format: i32,
    pub recording_scale: i32,
    pub recording_palette: i32,
    pub recording_fps: i32,
    pub alignment: u32,
    pub stroke_valid: u32,
    pub fill_valid: u32,
    pub reserved: u32,
}

// 유한한 범위 안의 값은 비트 그대로 보존하고 범위를 벗어나면 기존 기본값을 사용합니다.
fn value_or_default(value: f64, minimum: f64, maximum: f64, default: f64) -> f64 {
    if value.is_finite() && value >= minimum && value <= maximum {
        value
    } else {
        default
    }
}

// 기존 색상 설정에서 허용한 6자리·8자리 ASCII 16진수만 인정합니다.
fn color(value: &[u16]) -> bool {
    matches!(value.len(), 7 | 9)
        && value[0] == u16::from(b'#')
        && value[1..]
            .iter()
            .all(|&c| matches!(c, 48..=57 | 65..=70 | 97..=102))
}

// 영상 설정의 숫자·색상·정렬 정책만 보정하고 이미지 편집 설정은 변경하지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_video(
    input: Video,
    stroke: Range<u16>,
    fill: Range<u16>,
    alignment: Range<u16>,
    output: *mut Video,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let (stroke, fill, alignment) =
            unsafe { (stroke.read()?, fill.read()?, alignment.read()?) };
        let result = Video {
            stroke_width: value_or_default(input.stroke_width, 0., 1000., 4.),
            opacity: value_or_default(input.opacity, 0., 1., 1.),
            font_size: value_or_default(input.font_size, 1., 1000., 32.),
            strength: value_or_default(input.strength, 1., 256., 16.),
            timeline_height: value_or_default(input.timeline_height, 100., 4000., 252.),
            export_fps: value_or_default(input.export_fps, 1., 240., 0.),
            export_mbps: value_or_default(input.export_mbps, 0.1, 200., 8.),
            recording_mbps: value_or_default(input.recording_mbps, 1., 50., 0.),
            export_preset: input.export_preset.clamp(0, 1),
            export_format: input.export_format.clamp(0, 1),
            export_scale: input.export_scale.clamp(0, 2),
            export_palette: input.export_palette.clamp(0, 3),
            recording_format: input.recording_format.clamp(0, 1),
            recording_scale: input.recording_scale.clamp(0, 2),
            recording_palette: input.recording_palette.clamp(0, 2),
            recording_fps: input.recording_fps.clamp(0, 240),
            alignment: if alignment.iter().copied().eq("Center".encode_utf16()) {
                1
            } else if alignment.iter().copied().eq("Right".encode_utf16()) {
                2
            } else {
                0
            },
            stroke_valid: u32::from(color(stroke)),
            fill_valid: u32::from(color(fill)),
            reserved: 0,
        };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}

// 공개 설정의 이전 값·범위 오류를 기존 기본값으로 복원합니다.
fn normalize(kind: u32, value: i32) -> Result<i32, i32> {
    Ok(match kind {
        0 => {
            if matches!(value, 1 | 2 | 4 | 8) {
                value
            } else {
                2
            }
        }
        1 => {
            if (0..=120).contains(&value) {
                value
            } else {
                0
            }
        }
        2 => {
            if value > 0 {
                value
            } else {
                30
            }
        }
        3 => {
            if (0..=3).contains(&value) {
                value
            } else {
                0
            }
        }
        4 => {
            if (1..=100).contains(&value) {
                value
            } else {
                20
            }
        }
        _ => return Err(INVALID),
    })
}
// 개별 미리보기 설정도 앱 설정과 동일한 보정 규칙을 사용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_value(kind: u32, value: i32, output: *mut i32) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let value = normalize(kind, value)?;
        unsafe {
            *output = value;
        }
        Ok(())
    })
}
// 앱의 숫자 설정을 한 번의 호출로 보정합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_app(input: App, output: *mut App) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let result = App {
            recording_fps: normalize(2, input.recording_fps)?,
            quality: normalize(3, input.quality)?,
            ram: normalize(4, input.ram)?,
            divisor: normalize(0, input.divisor)?,
            preview_fps: normalize(1, input.preview_fps)?,
        };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}
// 짝수 BGRA 프레임 크기와 기존 256MiB 한도를 같은 연산 순서로 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_preview_size(
    width: f64,
    height: f64,
    divisor: i32,
    output: *mut Size,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        if !matches!(divisor, 1 | 2 | 4 | 8) {
            return Err(111);
        }
        if !width.is_finite() || !height.is_finite() || width <= 0. || height <= 0. {
            return Err(112);
        }
        let w = ((width / f64::from(divisor) / 2.).floor() * 2.).max(2.);
        let h = ((height / f64::from(divisor) / 2.).floor() * 2.).max(2.);
        if w > f64::from(i32::MAX) || h > f64::from(i32::MAX) || w * h > 256. * 1024. * 1024. / 4. {
            return Err(113);
        }
        unsafe {
            *output = Size {
                width: w as i32,
                height: h as i32,
            };
        }
        Ok(())
    })
}
// 분수 원본 FPS를 보존하고 실제 제한이 필요한 경우만 새 프로젝트를 요청합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_preview_limit(
    numerator: i32,
    denominator: i32,
    limit: i32,
    output: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        if !(0..=120).contains(&limit) {
            return Err(114);
        }
        if numerator <= 0 || denominator <= 0 {
            return Err(115);
        }
        unsafe {
            *output = u32::from(
                limit != 0 && i64::from(limit) * i64::from(denominator) < i64::from(numerator),
            );
        }
        Ok(())
    })
}
// 저장된 논리 창 크기와 DPI의 지원 범위를 확인합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_window_valid(
    width: f64,
    height: f64,
    dpi: u32,
    output: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let valid = width.is_finite()
            && height.is_finite()
            && (100. ..=32768.).contains(&width)
            && (100. ..=32768.).contains(&height)
            && (48..=960).contains(&dpi);
        unsafe {
            *output = u32::from(valid);
        }
        Ok(())
    })
}
// .NET 10의 짝수 반올림·포화 정수 변환을 유지해 현재 모니터 픽셀로 복원합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_window_pixels(
    width: f64,
    height: f64,
    dpi: u32,
    work: Size,
    output: *mut Size,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let width = (width * f64::from(dpi) / 96.).round_ties_even() as i32;
        let height = (height * f64::from(dpi) / 96.).round_ties_even() as i32;
        unsafe {
            *output = Size {
                width: width.clamp(100.min(work.width), work.width),
                height: height.clamp(100.min(work.height), work.height),
            };
        }
        Ok(())
    })
}
// 작업 영역의 최소·최대 제한에서 작은 모니터의 최대 크기를 우선합니다.
fn dimension(value: i32, minimum: i32, maximum: i32) -> i32 {
    if maximum < minimum {
        maximum
    } else {
        value.clamp(minimum, maximum)
    }
}
// 창 종류별 기존 기준 크기와 여백·반올림 규칙으로 첫 창 크기를 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_settings_window_size(
    work: Size,
    kind: u32,
    output: *mut Size,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let (reference, minimum) = match kind {
            0 => ((540., 435.), (540, 435)),
            1 => ((1280., 760.), (1120, 680)),
            2 => ((1360., 620.), (1160, 560)),
            3 => ((440., 180.), (440, 180)),
            _ => return Err(INVALID),
        };
        let scale = (f64::from(work.width) / 2560.).min(f64::from(work.height) / 1440.);
        let result = Size {
            width: dimension(
                (reference.0 * scale).round() as i32,
                minimum.0,
                work.width.wrapping_sub(80).max(1),
            ),
            height: dimension(
                (reference.1 * scale).round() as i32,
                minimum.1,
                work.height.wrapping_sub(80).max(1),
            ),
        };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}
