use super::{
    Rgba, analog::blur_extended, argb, byte, color_at, integer, lerp, luminance, map, number,
    percent, smooth,
};
use crate::{
    image::skia::{Bitmap, Graphics, Surface},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

// 스키아 흐림을 선택 초점의 선형 또는 원형 마스크로 합성합니다.
pub(super) fn tilt(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let radius = number(args, "blur_radius", 12.0).clamp(0.0, 30.0);
    let size = number(args, "focus_size", 30.0).clamp(5.0, 90.0) / 100.0;
    let falloff = number(args, "falloff", 24.0).clamp(1.0, 60.0) / 100.0;
    let saturation = percent(args, "saturation_boost", 35.0);
    let blurred = if radius > 0.01 {
        Surface::blur_with_edge(graphics, source, radius, false, cancel)?
    } else {
        source.clone()
    };
    let radial = integer(args, "mode", 0) == 1;
    let cx = percent(args, "focus_position_x", 50.0) * (source.width - 1) as f32;
    let cy = percent(args, "focus_position_y", 50.0) * (source.height - 1) as f32;
    let dimension = if radial {
        source.width.min(source.height)
    } else {
        source.height
    } as f32;
    let half = dimension * size * 0.5;
    let fade = (dimension * falloff).max(1.0);
    map(source, cancel, |src, x, y| {
        let dy = y as f32 - cy;
        let distance = if radial {
            let dx = x as f32 - cx;
            (dx * dx + dy * dy).sqrt()
        } else {
            dy.abs()
        };
        let mask = smooth(half, half + fade, distance);
        let blur = color_at(&blurred, x as i32, y as i32);
        let [r, g, b] = std::array::from_fn(|i| lerp(src[i] as f32, blur[i] as f32, mask));
        let gray = (r + g + b) / 3.0;
        let factor = 1.0 + saturation * (1.0 - mask * 0.7);
        let [r, g, b] = [r, g, b].map(|v| byte(gray + (v - gray) * factor));
        [r, g, b, src[3]]
    })
}

// 원본 각 행의 독립 알파 RGB로부터 휘도 배열을 만듭니다.
pub(super) fn luma_plane(
    source: &Bitmap,
    convert: impl Fn(Rgba) -> f32,
    cancel: &Cancellation,
) -> HostResult<Vec<f32>> {
    let (width, height) = (source.width as i32, source.height as i32);
    let mut result = Vec::new();
    result
        .try_reserve_exact(width as usize * height as usize)
        .map_err(|error| error.to_string())?;
    for y in 0..height {
        cancel.check()?;
        for x in 0..width {
            result.push(convert(color_at(source, x, y)));
        }
    }
    Ok(result)
}

// 동일 영상의 행과 열에 누적 이동 평균을 각각 적용합니다.
fn box_blur(
    mut values: Vec<f32>,
    width: i32,
    height: i32,
    radius: i32,
    cancel: &Cancellation,
) -> HostResult<Vec<f32>> {
    let mut horizontal = Vec::new();
    horizontal
        .try_reserve_exact(values.len())
        .map_err(|error| error.to_string())?;
    let window = (radius * 2 + 1) as f32;
    let (right, bottom) = (width - 1, height - 1);
    for y in 0..height {
        cancel.check()?;
        let row = (y * width) as usize;
        let sample = |x: i32| values[row + x.clamp(0, right) as usize];
        let mut acc = (-radius..=radius).map(sample).sum::<f32>();
        for x in 0..width {
            horizontal.push(acc / window);
            acc += sample(x + radius + 1) - sample(x - radius);
        }
    }
    for x in 0..width {
        cancel.check()?;
        let sample = |y: i32| horizontal[(y.clamp(0, bottom) * width + x) as usize];
        let mut acc = (-radius..=radius).map(sample).sum::<f32>();
        for y in 0..height {
            values[(y * width + x) as usize] = acc / window;
            acc += sample(y + radius + 1) - sample(y - radius);
        }
    }
    Ok(values)
}

// 지정 좌표의 가장자리 반복 휘도에서 원본 Sobel 크기를 계산합니다.
fn sobel_at(values: &[f32], width: i32, height: i32, x: i32, y: i32) -> f32 {
    let sample = |dx: i32, dy: i32| {
        values[((y + dy).clamp(0, height - 1) * width + (x + dx).clamp(0, width - 1)) as usize]
    };
    let tl = sample(-1, -1);
    let tc = sample(0, -1);
    let tr = sample(1, -1);
    let ml = sample(-1, 0);
    let mr = sample(1, 0);
    let bl = sample(-1, 1);
    let bc = sample(0, 1);
    let br = sample(1, 1);
    let gx = (-tl + tr) + (-2.0 * ml + 2.0 * mr) + (-bl + br);
    let gy = (-tl - 2.0 * tc - tr) + (bl + 2.0 * bc + br);
    (gx * gx + gy * gy).sqrt()
}

// 반전 휘도의 박스 흐림과 컬러 닷지, 종이 감마 및 소벨 선을 합성합니다.
pub(super) fn pencil(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let radius = integer(args, "blur_radius", 8).clamp(1, 24);
    let strength = number(args, "edge_strength", 65.0).clamp(0.0, 160.0) / 100.0;
    let gamma = 1.0 + percent(args, "pencil_darkness", 70.0) * 1.75;
    let paper = number(args, "paper_brightness", 100.0).clamp(40.0, 130.0) / 100.0;
    let (width, height) = (source.width as i32, source.height as i32);
    let gray = luma_plane(source, |p| luminance(p) / 255.0, cancel)?;
    let inverse = luma_plane(source, |p| 1.0 - luminance(p) / 255.0, cancel)?;
    let blurred = box_blur(inverse, width, height, radius, cancel)?;
    map(source, cancel, |pixel, x, y| {
        let i = y as usize * width as usize + x as usize;
        let dodge = gray[i] / (1.0 - blurred[i]).max(0.03);
        let edge = (sobel_at(&gray, width, height, x as i32, y as i32) / 4.0).clamp(0.0, 1.0);
        let value = (dodge.clamp(0.0, 1.0) - edge * strength * 0.85).clamp(0.0, 1.0);
        let value = lerp(value.powf(gamma), 1.0, (paper - 1.0).clamp(0.0, 0.6));
        let value = byte(value * 255.0);
        [value, value, value, pixel[3]]
    })
}

// 임계값 이후의 소벨 선에 색과 알파를 곱해 발광 중심을 구합니다.
fn neon_core(alpha: u8, rgb: [u8; 4], magnitude: f32, threshold: f32) -> Rgba {
    let t = ((magnitude - threshold) / (255.0 - threshold).max(1.0)).clamp(0.0, 1.0);
    let mask = t * t * (3.0 - 2.0 * t) * (rgb[0] as f32 / 255.0);
    [
        byte(rgb[1] as f32 * mask),
        byte(rgb[2] as f32 * mask),
        byte(rgb[3] as f32 * mask),
        byte(alpha as f32 * mask),
    ]
}

// 감쇠한 원본과 색이 입혀진 소벨 중심 및 클램프 흐림을 합성합니다.
pub(super) fn neon(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let strength = number(args, "edge_strength", 2.2).clamp(0.1, 6.0);
    let threshold = integer(args, "threshold", 36).clamp(0, 255) as f32;
    let radius = number(args, "glow_radius", 8.0).clamp(0.0, 40.0);
    let intensity = number(args, "glow_intensity", 120.0).clamp(0.0, 250.0) / 100.0;
    let base = 1.0 - percent(args, "base_dim", 30.0);
    let tint = argb(args, "neon_color", 0xff00_f0ff).to_be_bytes();
    let luma = luma_plane(
        source,
        |[r, g, b, _]| ((r as u32 * 77 + g as u32 * 150 + b as u32 * 29) >> 8) as f32,
        cancel,
    )?;
    let core = |alpha: u8, x: u32, y: u32| {
        let edge = sobel_at(
            &luma,
            source.width as i32,
            source.height as i32,
            x as i32,
            y as i32,
        );
        neon_core(alpha, tint, edge * strength, threshold)
    };
    let edge = map(source, cancel, |pixel, x, y| core(pixel[3], x, y))?;
    let glow = blur_extended(graphics, &edge, radius, cancel)?;
    let core_gain = 0.85 + 0.35 * intensity.min(1.6);
    map(source, cancel, |pixel, x, y| {
        let center = core(pixel[3], x, y);
        let light = color_at(&glow, x as i32, y as i32);
        let [r, g, b] = std::array::from_fn(|i| {
            byte(
                pixel[i] as f32 * base + center[i] as f32 * core_gain + light[i] as f32 * intensity,
            )
        });
        [r, g, b, pixel[3]]
    })
}

// 흐림과 선명한 중앙을 원래 행별 초점 무게로 섞고 장난감처럼 채도를 올립니다.
pub(super) fn miniature(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    use super::super::filters_a::{from_hsl, hsl};
    let radius = integer(args, "blur_radius", 15).max(1) as f32;
    let focus = source.height as f32 * number(args, "focus_position", 50.0) / 100.0;
    let band = source.height as f32 * number(args, "focus_band", 20.0) / 200.0;
    let boost = 1.0 + number(args, "saturation", 20.0) / 100.0;
    let (top, bottom) = (focus - band, focus + band);
    let blur = Surface::blur_with_edge(graphics, source, radius, false, cancel)?;
    map(source, cancel, |pixel, x, y| {
        let soft = color_at(&blur, x as i32, y as i32);
        let y = y as f32;
        let t = if y < top {
            1.0 - ((top - y) / (top + 1.0)).clamp(0.0, 1.0)
        } else if y > bottom {
            1.0 - ((y - bottom) / (source.height as f32 - bottom + 1.0)).clamp(0.0, 1.0)
        } else {
            1.0
        };
        let sharp = t * t * (3.0 - 2.0 * t);
        let [r, g, b] = std::array::from_fn(|i| {
            (pixel[i] as f32 * sharp + soft[i] as f32 * (1.0 - sharp)) as u8
        });
        let (hue, saturation, lightness) = hsl([r, g, b, pixel[3]]);
        from_hsl(
            hue,
            (saturation * boost).clamp(0.0, 100.0),
            lightness,
            pixel[3],
        )
    })
}

// 이미지 중심 기준 위상과 회전 횟수에 따라 원본 명도·채도에서 색상 각도를 이동합니다.
pub(super) fn radial_rainbow(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    use super::super::filters_a::{from_hsl, hsl};
    let strength = percent(args, "strength", 50.0);
    if strength <= 0.0 {
        return Ok(source.clone());
    }
    let rotations = integer(args, "rotations", 1).max(1) as f32;
    let (cx, cy) = (source.width as f32 / 2.0, source.height as f32 / 2.0);
    map(source, cancel, |pixel, x, y| {
        let angle = (y as f32 - cy).atan2(x as f32 - cx);
        let offset = ((angle + std::f32::consts::PI) / std::f32::consts::TAU) * 360.0 * rotations;
        let (hue, sat, light) = hsl(pixel);
        from_hsl(
            (hue + offset * strength).rem_euclid(360.0),
            sat,
            light,
            pixel[3],
        )
    })
}
