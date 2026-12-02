use super::{Rgba, bilinear, byte, hash, lerp, luminance, map, number, percent, smooth};
use crate::{
    image::skia::Bitmap,
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::f32::consts::{PI, TAU};

// 원본 창 효과에서 독립 RGB와 알파를 함께 반올림하여 섞습니다.
fn mix_rgba(a: Rgba, b: Rgba, weight: f32) -> Rgba {
    let weight = weight.clamp(0.0, 1.0);
    std::array::from_fn(|i| byte(lerp(a[i] as f32, b[i] as f32, weight)))
}

// 유리 굴절을 이중 선형 보간하고 기둥 모양 빗줄기와 물방울 반사를 합성합니다.
pub(super) fn rainy_window(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let distortion = number(args, "distortion", 8.0).clamp(0.0, 30.0);
    let streak_density = percent(args, "streak_density", 45.0);
    let mist = percent(args, "mist_amount", 25.0);
    let droplets = percent(args, "droplet_amount", 35.0);
    if distortion <= 0.0 && streak_density <= 0.0 && mist <= 0.0 && droplets <= 0.0 {
        return Ok(source.clone());
    }
    let cell = (30.0 - droplets * 22.0).max(8.0);
    let threshold = 0.93 - 0.55 * droplets;
    let seed = 8723;
    map(source, cancel, |_, x, y| {
        let phase = hash(x as i32 / 8, 3, seed) * TAU;
        let column = hash(x as i32 / 6, 11, seed);
        let (x, y) = (x as f32, y as f32);
        let wave_a = (y * 0.075 + phase).sin();
        let wave_b = (x * 0.022 + y * 0.15 + phase * 0.5).sin();
        let sx = x + distortion * (0.38 * wave_a + 0.18 * wave_b);
        let sy = y + distortion * 0.08 * (x * 0.08 + phase * 1.3).sin();
        let mut pixel = bilinear(source, sx, sy);
        if mist > 0.0 {
            let blurred = [
                bilinear(source, sx - 1.25, sy),
                bilinear(source, sx + 1.25, sy),
                bilinear(source, sx, sy - 1.25),
                bilinear(source, sx, sy + 1.25),
            ];
            let avg = std::array::from_fn(|i| {
                (blurred.iter().map(|p| p[i] as u32).sum::<u32>() / 4) as u8
            });
            pixel = mix_rgba(pixel, avg, mist * 0.45);
        }
        let streak = if column > 1.0 - 0.72 * streak_density {
            (y * 0.09 + column * 18.0).sin().max(0.0).powf(3.0) * streak_density
        } else {
            0.0
        };
        let (cell_x, cell_y) = ((x / cell) as i32, (y / cell) as i32);
        let droplet = if hash(cell_x, cell_y, seed ^ 0x2a31) > threshold {
            let cx = (cell_x as f32 + hash(cell_x, cell_y, seed ^ 193)) * cell;
            let cy = (cell_y as f32 + hash(cell_x, cell_y, seed ^ 431)) * cell;
            let r = cell * (0.12 + 0.24 * hash(cell_x, cell_y, seed ^ 997));
            let (dx, dy) = (x - cx, y - cy);
            1.0 - smooth(0.2, 1.0, (dx * dx + dy * dy).sqrt() / r.max(0.001))
        } else {
            0.0
        };
        let fog = mist * (0.2 + (1.0 - luminance(pixel) / 255.0) * 0.8);
        pixel = mix_rgba(pixel, [186, 196, 206, pixel[3]], fog);
        let wet = 1.0 - (0.08 * mist + 0.06 * streak);
        let bright = droplet * 0.50 + streak * 0.20;
        [
            byte(pixel[0] as f32 * wet + bright * 88.0),
            byte(pixel[1] as f32 * wet + bright * 96.0),
            byte(pixel[2] as f32 * wet + bright * 116.0),
            pixel[3],
        ]
    })
}

// 원본의 교차 삼각파, 분기 마스크, 휘도 경계로 플라스마를 합성합니다.
pub(super) fn plasma(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let energy = percent(args, "energy", 65.0);
    if energy <= 0.0001 {
        return Ok(source.clone());
    }
    let density = percent(args, "arc_density", 46.0);
    let glow = percent(args, "glow", 70.0);
    let turbulence = percent(args, "turbulence", 52.0);
    let thickness = percent(args, "thickness", 38.0);
    let line = 0.020 + (1.0 - thickness) * 0.10;
    let density_freq = 16.0 + density * 18.0;
    let turbulence_freq = 2.0 + turbulence * 6.0;
    let inv_width = 1.0 / (source.width - 1).max(1) as f32;
    let inv_height = 1.0 / (source.height - 1).max(1) as f32;
    map(source, cancel, |mut pixel, x, y| {
        let (u, v) = (x as f32 * inv_width, y as f32 * inv_height);
        let a = (u * density_freq
            + (v * turbulence_freq * 2.4 + 0.7).sin() * (1.8 + turbulence * 4.5)
            + 0.8)
            .sin();
        let b = (v * (density_freq * 0.92)
            - (u * turbulence_freq * 1.6 - 1.1).sin() * (1.4 + turbulence * 4.2)
            - 1.3)
            .cos();
        let c = ((u + v) * (10.0 + density * 12.0) + 2.1).sin();
        let core_field = a * 0.46 + b * 0.34 + c * 0.20;
        let branch_field = a * 0.28 - b * 0.44 + c * 0.28;
        let core = 1.0 - smooth(line, line + 0.08, core_field.abs());
        let branch = 1.0 - smooth(line * 0.70, line * 0.70 + 0.09, branch_field.abs());
        let (gx, gy) = super::material::gradient(source, x as i32, y as i32);
        let edge = ((gx.abs() + gy.abs()) * 1.1).clamp(0.0, 1.0);
        let arc = core.max(branch * 0.72) * (0.72 + edge * 0.28);
        let glow_mask = arc.max(0.0).powf(0.34) * glow;
        let core_mask = arc * energy;
        for (i, (strength, shine, white)) in
            [(0.20, 0.10, 0.18), (0.70, 0.26, 0.22), (1.00, 0.34, 0.28)]
                .into_iter()
                .enumerate()
        {
            let over = (core_mask * strength + glow_mask * shine).clamp(0.0, 1.0);
            let screen = 1.0 - (1.0 - pixel[i] as f32 / 255.0) * (1.0 - over);
            pixel[i] = byte(lerp(screen, 1.0, core_mask * white) * 255.0);
        }
        pixel
    })
}

// 하나의 별 셀의 난수 중심과 위상, 두 축 십자 반짝임을 구합니다.
fn star(x: i32, y: i32, cell: i32, threshold: f32, size: f32, twinkle: f32, phase: f32) -> f32 {
    let seed = 1337;
    let (cx, cy) = (x / cell, y / cell);
    if hash(cx, cy, seed ^ 0x3a17) <= threshold {
        return 0.0;
    }
    let cx_pos = (cx * cell) as f32 + hash(cx, cy, seed ^ 0xbeef) * cell as f32;
    let cy_pos = (cy * cell) as f32 + hash(cx, cy, seed ^ 0xcafe) * cell as f32;
    let (dx, dy) = (x as f32 - cx_pos, y as f32 - cy_pos);
    let wave = 0.5
        + 0.5
            * (hash(cx, cy, seed ^ 0x51a7) * PI * 10.0
                + phase
                + cx as f32 * 0.91
                + cy as f32 * 1.37)
                .sin();
    let pulse = lerp(1.0, 0.82 + wave * 0.70, twinkle);
    let light = lerp(1.0, 0.35 + wave * 1.65, twinkle);
    let distance = (dx * dx + dy * dy).sqrt() / (cell as f32 * 0.5) / pulse.max(0.35);
    let radius = 0.18 + 0.55 * size;
    let feather = (0.05 + 0.10 * size) * lerp(1.0, 1.35, twinkle);
    let mut strength = 1.0 - smooth(radius, radius + feather, distance);
    if twinkle > 0.001 {
        let scale = (cell as f32 * (0.08 + size * 0.20)).max(0.0001);
        let stripe_x = 1.0 - smooth(0.2, 1.45, dx.abs() / scale);
        let stripe_y = 1.0 - smooth(0.2, 1.45, dy.abs() / scale);
        let halo = 1.0 - smooth(radius * 0.7, radius + (1.25 + size), distance);
        let glint = stripe_x.max(stripe_y) * halo;
        strength = strength * light + glint * twinkle * (light - 1.0).max(0.0) * 0.45;
    }
    strength
}

// 고정 시드의 성운 파동, 별 마스크와 비네트를 채널별로 합성합니다.
pub(super) fn nebula(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let intensity = percent(args, "intensity", 70.0);
    if intensity <= 0.0 {
        return Ok(source.clone());
    }
    let scale = percent(args, "scale", 80.0);
    let shift = (number(args, "hue_shift", -15.0).clamp(-180.0, 180.0) + 180.0) * (1.0 / 360.0);
    let density = percent(args, "star_density", 55.0);
    let size = number(args, "star_size", 10.0).clamp(0.0, 200.0) / 200.0;
    let twinkle = percent(args, "twinkle", 40.0);
    let vignette = percent(args, "vignette_strength", 18.0);
    let (w, h) = (source.width as f32, source.height as f32);
    let (cx, cy) = (
        hash(1337, 1, 1337 ^ 31) * (w - 1.0),
        hash(1337, 2, 1337 ^ 47) * (h - 1.0),
    );
    let max_dist = ((w - 1.0) * (w - 1.0) + (h - 1.0) * (h - 1.0))
        .sqrt()
        .max(1.0);
    let color = super::material::hsv(shift - shift.floor(), 0.85, 1.0);
    let cell = ((10.0 - size * 6.0).round_ties_even() as i32).clamp(3, 16);
    let frequency = 0.25 + scale * 2.25;
    let phase = 337.0 * 0.013;
    map(source, cancel, |mut pixel, x, y| {
        let (dx, dy) = (x as f32 - cx, y as f32 - cy);
        let (nx, ny) = (dx / w, dy / h);
        let dist = (nx * nx + ny * ny).sqrt();
        let (u, v) = (x as f32 / (w - 1.0).max(1.0), y as f32 / (h - 1.0).max(1.0));
        let a = (u * frequency * 8.0 + v * frequency * 5.0 + phase).sin();
        let b = (u * frequency * 13.0 - v * frequency * 9.0 + phase * 1.37).sin();
        let c = ((u + v) * frequency * 7.0 + phase * 0.77).sin();
        let noise = (a * 0.45 + b * 0.35 + c * 0.20) * 0.5 + 0.5;
        let falloff = (-(dist * dist) * (2.2 + scale * 3.2)).exp();
        let clouds = intensity * (0.10 + 0.90 * noise) * falloff;
        let sparkle = intensity
            * star(
                x as i32,
                y as i32,
                cell,
                1.0 - density,
                size,
                twinkle,
                phase,
            )
            * (0.25 + 0.75 * size);
        let distance = (dx * dx + dy * dy).sqrt() / max_dist;
        let shade = (1.0 - vignette * distance * distance).clamp(0.0, 1.0);
        let remainder = 1.0 - (clouds + sparkle).min(1.0);
        for i in 0..3 {
            let light =
                pixel[i] as f32 / 255.0 * remainder + color[i] * clouds + color[i] * sparkle;
            pixel[i] = byte(light * shade * 255.0);
        }
        pixel
    })
}

// 양옆 셀을 포함한 눈송이 후보 중 원래의 가장 강한 알파를 선택합니다.
fn flake(x: i32, y: i32, cell: f32, radius: f32, density: f32, wind: f32, seed: i32) -> f32 {
    let (px, py) = (x as f32 + wind, y as f32);
    let (cx, cy) = ((px / cell).floor() as i32, (py / cell).floor() as i32);
    let mut opacity = 0.0f32;
    for oy in -1..=1 {
        for ox in -1..=1 {
            let (nx, ny) = (cx + ox, cy + oy);
            if hash(nx, ny, seed) > density {
                continue;
            }
            let dx = px - (nx as f32 + hash(nx, ny, seed ^ 1777)) * cell;
            let dy = py - (ny as f32 + hash(nx, ny, seed ^ 3907)) * cell;
            let distance = dx * dx + dy * dy;
            let r = radius * (0.6 + hash(nx, ny, seed ^ 727) * 0.9);
            if distance < r * r {
                opacity = opacity.max(1.0 - smooth(r * 0.3, r, distance.sqrt()));
            }
        }
    }
    opacity
}

// 임의 시드의 깊이 안개와 바람에 밀린 두 눈송이 층의 원본 합성을 적용합니다.
pub(super) fn snow(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let snow = percent(args, "snow_amount", 55.0);
    let size = number(args, "flake_size", 5.0).clamp(1.0, 14.0);
    let wind = number(args, "wind", 20.0).clamp(-100.0, 100.0) / 100.0;
    let fog = percent(args, "fog_amount", 40.0);
    let fog_start = 1.0 - number(args, "fog_height", 65.0).clamp(10.0, 100.0) / 100.0;
    if snow <= 0.0001 && fog <= 0.0001 {
        return Ok(source.clone());
    }
    let seed = super::styled::random_inclusive(1, i32::MAX - 1)?;
    let inv_height = 1.0 / (source.height - 1).max(1) as f32;
    let cell = (22.0 - size * 0.9).clamp(8.0, 24.0);
    let second = (cell * 0.58).max(6.0);
    map(source, cancel, |pixel, x, y| {
        let norm = y as f32 * inv_height;
        let depth = 1.0 - norm;
        let mut rgb = [pixel[0] as f32, pixel[1] as f32, pixel[2] as f32];
        if fog > 0.0001 {
            let mask = smooth(fog_start, 1.0, depth);
            if mask > 0.0001 {
                let coarse = hash(
                    (x as f32 * 0.06) as i32,
                    (y as f32 * 0.06) as i32,
                    seed ^ 191,
                );
                let broad = hash(
                    (x as f32 * 0.018) as i32,
                    (y as f32 * 0.018) as i32,
                    seed ^ 379,
                );
                let amount = fog
                    * mask
                    * (0.75 + 0.25 * (coarse * 0.65 + broad * 0.35))
                    * (0.62 + 0.38 * depth);
                for (i, target) in [226.0, 236.0, 248.0].into_iter().enumerate() {
                    rgb[i] = lerp(rgb[i], target, amount);
                }
            }
        }
        if snow > 0.0001 {
            let offset = wind * y as f32 * 0.38;
            let front = flake(
                x as i32,
                y as i32,
                cell,
                0.9 + size * 0.22,
                0.015 + snow * 0.22,
                offset,
                seed ^ 911,
            );
            let back = flake(
                x as i32,
                y as i32,
                second,
                0.55 + size * 0.14,
                0.04 + snow * 0.30,
                offset * 1.3,
                seed ^ 3001,
            );
            let sparkle = hash(x as i32, y as i32, seed ^ 4451).powf(20.0) * snow * 0.9;
            let amount =
                ((front * 0.72 + back * 0.48 + sparkle) * (0.55 + norm * 0.45)).clamp(0.0, 1.0);
            if amount > 0.0001 {
                rgb = rgb.map(|v| lerp(v, 255.0, amount));
            }
        }
        let [r, g, b] = rgb.map(byte);
        [r, g, b, pixel[3]]
    })
}
