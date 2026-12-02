use super::{argb, byte, color_at, hash, integer, lerp, luminance, map, number, percent, smooth};
use crate::{
    image::skia::Bitmap,
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::f32::consts::PI;

// 셀의 휘도 면적과 좌표 시드로 잉크 망점의 실제 매끄러운 가장자리를 구합니다.
fn ink_dot(x: i32, y: i32, cell: i32, coverage: f32, noise: f32, salt: i32) -> f32 {
    let cx = (x / cell) * cell + cell / 2;
    let cy = (y / cell) * cell + cell / 2;
    let (dx, dy) = ((x - cx) as f32, (y - cy) as f32);
    let distance = (dx * dx + dy * dy).sqrt();
    let jitter = (hash(x, y, 2026 ^ salt) * 2.0 - 1.0) * noise;
    let radius = (cell as f32 * 0.45 * coverage.max(0.0).sqrt()) * (1.0 + 0.25 * jitter);
    let edge = 1.0 + 0.8 * noise;
    1.0 - smooth(radius, radius + edge, distance)
}

// 백지 위에 틀어진 두 잉크 레이어의 반음 망점과 종이 결을 순서대로 합성합니다.
pub(super) fn riso(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let strength = percent(args, "ink_strength", 70.0);
    if strength <= 0.0 {
        return Ok(source.clone());
    }
    let fade = percent(args, "paper_fade", 25.0);
    let scale = percent(args, "dot_scale", 18.0);
    let noise = percent(args, "ink_noise", 35.0);
    let offset = number(args, "offset", 3.0).clamp(-200.0, 200.0) * 0.30;
    let cell = ((4.0 + scale * 20.0).round_ties_even() as i32).clamp(3, 28);
    let [alpha_a, ar, ag, ab] = argb(args, "ink_color_a", 0xffdc_4646)
        .to_be_bytes()
        .map(|v| v as f32 / 255.0);
    let [alpha_b, br, bg, bb] = argb(args, "ink_color_b", 0xff46_c8d2)
        .to_be_bytes()
        .map(|v| v as f32 / 255.0);
    let paper = (1.0 - fade * 0.90).clamp(0.0, 1.0);
    map(source, cancel, |pixel, x, y| {
        let (x, y) = (x as i32, y as i32);
        let coverage = (1.0 - luminance(pixel) / 255.0).clamp(0.0, 1.0);
        let shifted = (x as f32 + offset).round_ties_even() as i32;
        let a = (ink_dot(x, y, cell, coverage, noise, 0xa11) * (alpha_a * strength) * paper)
            .clamp(0.0, 1.0);
        let b = (ink_dot(shifted, y, cell, coverage, noise, 0xb22) * (alpha_b * strength) * paper)
            .clamp(0.0, 1.0);
        let mut rgb: [f32; 3] = std::array::from_fn(|i| {
            let ink = (1.0 - a) + [ar, ag, ab][i] * a;
            ink * (1.0 - b) + [br, bg, bb][i] * b
        });
        if noise > 0.001 {
            let grain = (hash(x, y, 2026 ^ 0x99) * 2.0 - 1.0) * noise * 0.06;
            for (i, factor) in [1.0, 0.92, 1.06].into_iter().enumerate() {
                rgb[i] = (rgb[i] + grain * factor).max(0.0);
            }
        }
        let [r, g, b] = rgb.map(|v| byte(v * 255.0));
        [r, g, b, pixel[3]]
    })
}

// 빈티지 종이의 세피아, 탈색, 입자, 세로 긁힘과 무작위 먼지를 원본 순서로 적용합니다.
pub(super) fn vintage(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let sepia = percent(args, "sepia_amount", 65.0);
    let fade = percent(args, "fade_amount", 30.0);
    let grain = percent(args, "grain_amount", 25.0);
    let scratches = percent(args, "scratch_amount", 25.0);
    let dust = percent(args, "dust_amount", 20.0);
    if sepia <= 0.0 && fade <= 0.0 && grain <= 0.0 && scratches <= 0.0 && dust <= 0.0 {
        return Ok(source.clone());
    }
    let (cx, cy) = (
        (source.width - 1) as f32 * 0.5,
        (source.height - 1) as f32 * 0.5,
    );
    let (inv_x, inv_y) = (
        if cx > 0.0 { 1.0 / cx } else { 1.0 },
        if cy > 0.0 { 1.0 / cy } else { 1.0 },
    );
    let dust_cell = (26.0 - dust * 18.0).max(8.0);
    let contrast = 1.0 - fade * 0.35;
    let lift = fade * 0.045;
    let paper = 0.08 + fade * 0.10;
    let seed = 1947;
    map(source, cancel, |pixel, x, y| {
        let [r, g, b, _] = pixel.map(|v| v as f32 / 255.0);
        let tone = [
            r * 0.393 + g * 0.769 + b * 0.189,
            r * 0.349 + g * 0.686 + b * 0.168,
            r * 0.272 + g * 0.534 + b * 0.131,
        ];
        let mut rgb = [r, g, b];
        for i in 0..3 {
            let adjusted = (lerp(rgb[i], tone[i], sepia) - 0.5) * contrast + 0.5 + lift;
            rgb[i] = lerp(adjusted, [0.93, 0.86, 0.74][i], paper);
        }
        let (xi, yi) = (x as i32, y as i32);
        let (x, y) = (x as f32, y as f32);
        if grain > 0.0 {
            for (i, salt) in [0, 193, 761].into_iter().enumerate() {
                rgb[i] += (hash(xi, yi, seed ^ salt) * 2.0 - 1.0) * (grain * 0.12);
            }
        }
        if scratches > 0.0 {
            let col = xi / 2;
            let chance = hash(col, 0, seed ^ 71);
            if chance > 0.985 - scratches * 0.12 {
                let center = col as f32 * 2.0
                    + (hash(col, 1, seed ^ 97) - 0.5) * 2.0
                    + (y * 0.03 + chance * 12.0).sin() * (0.5 + scratches * 2.0);
                let width = 0.5 + hash(col, 2, seed ^ 131) * 1.8;
                let mask = 1.0 - smooth(0.1, 1.0, (x - center).abs() / width.max(0.001));
                let amount = mask * scratches;
                let tint = if hash(col, 3, seed ^ 173) > 0.55 {
                    [0.25, 0.23, 0.20]
                } else {
                    [-0.22; 3]
                };
                for i in 0..3 {
                    rgb[i] += tint[i] * amount;
                }
            }
        }
        if dust > 0.0 {
            let (gx, gy) = ((x / dust_cell) as i32, (y / dust_cell) as i32);
            let chance = hash(gx, gy, seed ^ 521);
            if chance > 0.988 - dust * 0.23 {
                let sx = (gx as f32 + hash(gx, gy, seed ^ 577)) * dust_cell;
                let sy = (gy as f32 + hash(gx, gy, seed ^ 653)) * dust_cell;
                let radius = dust_cell * (0.10 + 0.24 * hash(gx, gy, seed ^ 997));
                let (dx, dy) = (x - sx, y - sy);
                let radial = (dx * dx + dy * dy).sqrt() / radius.max(0.001);
                let amount = (1.0 - smooth(0.15, 1.0, radial)) * dust;
                let tint = if hash(gx, gy, seed ^ 733) > 0.60 {
                    [0.18, 0.16, 0.14]
                } else {
                    [-0.20, -0.19, -0.18]
                };
                for i in 0..3 {
                    rgb[i] += tint[i] * amount;
                }
            }
        }
        let (dx, dy) = ((x - cx) * inv_x, (y - cy) * inv_y);
        let distance = (dx * dx + dy * dy).sqrt() * 0.70710678;
        let edge = smooth(0.62, 1.0, distance) * (0.10 + fade * 0.32 + scratches * 0.18);
        let [r, g, b] = rgb.map(|v| byte(v * (1.0 - edge) * 255.0));
        [r, g, b, pixel[3]]
    })
}

// 경계 바깥을 계산하지 않는 원본 목판 전용 휘도 소벨 선을 구합니다.
fn wood_sobel(luminance: &[f32], x: usize, y: usize, width: usize, height: usize) -> f32 {
    if x == 0 || y == 0 || x == width - 1 || y == height - 1 {
        return 0.0;
    }
    let i = y * width + x;
    let tl = luminance[i - width - 1];
    let tc = luminance[i - width];
    let tr = luminance[i - width + 1];
    let ml = luminance[i - 1];
    let mr = luminance[i + 1];
    let bl = luminance[i + width - 1];
    let bc = luminance[i + width];
    let br = luminance[i + width + 1];
    let gx = -tl + tr - 2.0 * ml + 2.0 * mr - bl + br;
    let gy = -tl - 2.0 * tc - tr + bl + 2.0 * bc + br;
    (gx * gx + gy * gy).sqrt()
}

// 소벨 선과 목재결로 잉크가 묻는 명암 임계값을 정합니다.
pub(super) fn woodcut(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let threshold = percent(args, "threshold", 50.0);
    let edge = percent(args, "edge_strength", 60.0);
    let grain = percent(args, "grain_amount", 30.0);
    let ink = argb(args, "ink_color", 0xff0f_0a05)
        .to_be_bytes()
        .map(|v| v as f32 / 255.0);
    let paper = argb(args, "paper_color", 0xffeb_e1c8)
        .to_be_bytes()
        .map(|v| v as f32 / 255.0);
    let width = source.width as usize;
    let height = source.height as usize;
    let light = super::focus::luma_plane(
        source,
        |[r, g, b, _]| (0.299 * r as f32 + 0.587 * g as f32 + 0.114 * b as f32) / 255.0,
        cancel,
    )?;
    let phase: Vec<_> = if grain > 0.001 {
        (0..height)
            .scan(7919, |state, _| {
                *state = super::mosaic::voronoi_seed(*state);
                Some((*state & i32::MAX) as f32 / i32::MAX as f32 * PI * 2.0)
            })
            .collect()
    } else {
        Vec::new()
    };
    map(source, cancel, |pixel, x, y| {
        let (x, y) = (x as usize, y as usize);
        let e = wood_sobel(&light, x, y, width, height);
        let texture = phase.get(y).map_or(0.0, |p| {
            let fine = (x as f32 * 0.3 + y as f32 * 0.15 + *p * 2.0).sin() * 0.5 + 0.5;
            let coarse = (x as f32 * 0.08 + *p).sin() * 0.5 + 0.5;
            coarse * 0.6 + fine * 0.4
        });
        let threshold = threshold + (texture - 0.5) * grain * 0.4;
        let score = light[y * width + x] - e * edge;
        let density = if score < threshold - 0.05 {
            1.0
        } else if score > threshold + 0.05 {
            0.0
        } else {
            1.0 - (score - (threshold - 0.05)) / 0.1
        };
        let [r, g, b] = std::array::from_fn(|i| {
            byte((ink[i + 1] * density + paper[i + 1] * (1.0 - density)).clamp(0.0, 1.0) * 255.0)
        });
        [r, g, b, pixel[3]]
    })
}

// RGB, 휘도와 제곱 휘도의 원본 f64 적분 영상을 한 번에 구합니다.
fn integral_colors(source: &Bitmap, cancel: &Cancellation) -> HostResult<Vec<[f64; 5]>> {
    let (width, height) = (source.width as usize, source.height as usize);
    let stride = width + 1;
    let count = stride * (height + 1);
    let mut integral = Vec::new();
    integral
        .try_reserve_exact(count)
        .map_err(|error| error.to_string())?;
    integral.resize(stride, [0.0; 5]);
    for y in 1..=height {
        cancel.check()?;
        integral.push([0.0; 5]);
        let mut running = [0.0; 5];
        for x in 1..=width {
            let [r, g, b, _] = color_at(source, x as i32 - 1, y as i32 - 1).map(f64::from);
            let l = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
            for (sum, value) in running.iter_mut().zip([r, g, b, l, l * l]) {
                *sum += value;
            }
            let above = integral[(y - 1) * stride + x];
            integral.push(std::array::from_fn(|i| above[i] + running[i]));
        }
    }
    Ok(integral)
}

// 2차원 누적합의 네 모서리에서 원본 사분면 채널 평균과 휘도 분산을 계산합니다.
fn quadrant(
    integral: &[[f64; 5]],
    stride: usize,
    left: usize,
    top: usize,
    right: usize,
    bottom: usize,
) -> [f64; 5] {
    let a = integral[top * stride + left];
    let b = integral[top * stride + right];
    let c = integral[bottom * stride + left];
    let d = integral[bottom * stride + right];
    let inverse = 1.0 / ((right - left) * (bottom - top)) as f64;
    std::array::from_fn(|i| (d[i] - b[i] - c[i] + a[i]) * inverse)
}

// 분산이 가장 낮은 원본 Kuwahara 사분면을 택하고 채도와 세부 혼합을 적용합니다.
pub(super) fn watercolor(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let radius = integer(args, "radius", 4).clamp(2, 10) as usize;
    let saturation = percent(args, "saturation_boost", 20.0);
    let detail = percent(args, "detail_blend", 18.0) * 0.55;
    let (width, height) = (source.width as usize, source.height as usize);
    let integral = integral_colors(source, cancel)?;
    map(source, cancel, |pixel, x, y| {
        let (x, y) = (x as usize, y as usize);
        let (left, top) = (x.saturating_sub(radius), y.saturating_sub(radius));
        let (right, bottom) = ((x + radius + 1).min(width), (y + radius + 1).min(height));
        let mut best = f64::MAX;
        let mut color = [0, 0, 0, pixel[3]];
        for (l, t, r, b) in [
            (left, top, x + 1, y + 1),
            (x, top, right, y + 1),
            (left, y, x + 1, bottom),
            (x, y, right, bottom),
        ] {
            let [r, g, b, l, l2] = quadrant(&integral, width + 1, l, t, r, b);
            let variance = l2 - l * l;
            if variance < best {
                best = variance;
                color = [byte(r as f32), byte(g as f32), byte(b as f32), pixel[3]];
            }
        }
        if saturation > 0.0 {
            color = super::mosaic::boost_saturation(color, saturation);
        }
        if detail > 0.0 {
            for i in 0..3 {
                color[i] = byte(lerp(color[i] as f32, pixel[i] as f32, detail));
            }
        }
        color
    })
}
