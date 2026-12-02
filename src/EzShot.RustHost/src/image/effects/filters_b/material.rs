use super::{Rgba, analog::fractal, byte, color_at, lerp, luminance, map, number, percent, smooth};
use crate::{
    image::skia::Bitmap,
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;

// 이웃 픽셀의 휘도에서 두 축의 기울기를 계산합니다.
pub(super) fn gradient(source: &Bitmap, x: i32, y: i32) -> (f32, f32) {
    let l = luminance(color_at(source, x - 1, y)) / 255.0;
    let r = luminance(color_at(source, x + 1, y)) / 255.0;
    let t = luminance(color_at(source, x, y - 1)) / 255.0;
    let b = luminance(color_at(source, x, y + 1)) / 255.0;
    (r - l, b - t)
}

// 원본 수은의 환경 반사용 삼각파 합성입니다.
fn environment(u: f32, v: f32) -> f32 {
    let a = (u * 11.5 + v * 2.1 + 0.7).sin();
    let b = (u * 18.5 - v * 8.2 - 1.1).cos();
    let c = ((u * 0.82 + v * 1.28) * 12.0 + 2.6).sin();
    (a * 0.42 + b * 0.36 + c * 0.22) * 0.5 + 0.5
}

// 밝기 기울기의 법선으로 반사 환경과 은색 하이라이트를 합성합니다.
pub(super) fn mercury(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let reflection = percent(args, "reflection", 78.0);
    let ripple = percent(args, "ripple", 42.0);
    let shine = percent(args, "shine", 82.0);
    let fluidity = percent(args, "fluidity", 55.0);
    let depth = percent(args, "depth", 65.0);
    let inv_width = 1.0 / source.width.saturating_sub(1).max(1) as f32;
    let inv_height = 1.0 / source.height.saturating_sub(1).max(1) as f32;
    map(source, cancel, |pixel, x, y| {
        let (gx, gy) = gradient(source, x as i32, y as i32);
        let (u, v) = (x as f32 * inv_width, y as f32 * inv_height);
        let a = (u * 12.0 + v * 6.5 + 0.8).sin();
        let b = (u * 7.5 - v * 14.0 - 1.4).cos();
        let field = (a * 0.6 + b * 0.4) * ripple;
        let normal_x = -gx * (1.35 + depth * 3.8) + field * 0.45;
        let normal_y = -gy * (1.35 + depth * 3.8) + field * 0.22;
        let nz = 1.0 / (normal_x * normal_x + normal_y * normal_y + 1.0).sqrt();
        let (nx, ny) = (normal_x * nz, normal_y * nz);
        let env = environment(
            u + nx * (0.55 + fluidity * 0.55) + b * fluidity * 0.05,
            v - ny * (0.85 + fluidity * 0.45) + a * fluidity * 0.03,
        );
        let diffuse = (nz * 0.65 + 0.15).clamp(0.0, 1.0);
        let fresnel = (1.0 - nz.clamp(0.0, 1.0)).powf(2.7);
        let specular = (nx * -0.22 + ny * -0.32 + nz * 0.92)
            .clamp(0.0, 1.0)
            .powf(12.0 + shine * 42.0);
        let metal =
            (luminance(pixel) / 255.0 * 0.20 + diffuse * 0.26 + env * (0.32 + reflection * 0.42))
                .clamp(0.0, 1.0);
        let metal = ((metal - 0.5) * (1.15 + depth * 1.55) + 0.5).clamp(0.0, 1.0);
        let silver = lerp(0.06, 0.94, metal);
        let silver = lerp(silver, 1.0, specular * (0.34 + shine * 0.46));
        let silver = lerp(silver, 1.0, fresnel * (0.20 + reflection * 0.22));
        let shift = 0.01 + env * 0.03;
        [
            byte((silver - shift) * 255.0),
            byte(silver * 255.0),
            byte((silver + shift * 1.25) * 255.0),
            pixel[3],
        ]
    })
}

// 원본 간섭 효과의 정규화된 HSV를 세 색 채널로 바꿉니다.
pub(super) fn hsv(h: f32, s: f32, v: f32) -> [f32; 3] {
    let scaled = h * 6.0;
    let sector = scaled.floor();
    let fraction = scaled - sector;
    let p = v * (1.0 - s);
    let q = v * (1.0 - s * fraction);
    let t = v * (1.0 - s * (1.0 - fraction));
    match sector as i32 {
        0 => [v, t, p],
        1 => [q, v, p],
        2 => [p, v, t],
        3 => [p, q, v],
        4 => [t, p, v],
        _ => [v, p, q],
    }
}

// 간섭파의 색과 광택을 어두워진 원본 위에 스크린 합성합니다.
pub(super) fn oil_slick(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let intensity = percent(args, "intensity", 58.0);
    if intensity <= 0.0001 {
        return Ok(source.clone());
    }
    let inv_scale = 1.0 / (24.0 + percent(args, "scale", 70.0) * 180.0);
    let darkness = percent(args, "darkness", 45.0);
    let gloss = percent(args, "gloss", 60.0);
    let shift = number(args, "shift", 0.0).clamp(0.0, 360.0) / 360.0;
    map(source, cancel, |[r, g, b, a], x, y| {
        let [r, g, b] = [r, g, b].map(|v| v as f32 / 255.0);
        let lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        let (gx, gy) = gradient(source, x as i32, y as i32);
        let edge = ((gx.abs() + gy.abs()) * 1.2).clamp(0.0, 1.0);
        let (u, v) = (x as f32 * inv_scale, y as f32 * inv_scale);
        let wave_a = (u * 2.7 + v * 1.6 + 0.7).sin();
        let wave_b = (u * 4.4 - v * 2.8 - 1.1).cos();
        let wave_c = ((u + v) * 3.6 + 1.9).sin();
        let bands = (wave_a * 0.40 + wave_b * 0.34 + wave_c * 0.26) * 0.5 + 0.5;
        let hue = shift + bands * 0.32 + u * 0.06 + v * 0.03;
        let iridescent = hsv(hue - hue.floor(), 0.84, 0.92 + gloss * 0.08);
        let mask = (intensity * ((1.0 - lum) * 0.45 + edge * 0.30 + bands * 0.25)).clamp(0.0, 1.0);
        let light = gloss * smooth(0.58, 0.96, bands);
        let dark = [r, g, b];
        let mut out = [0, 0, 0, a];
        for (i, (attenuation, highlight)) in [(0.58, 0.24), (0.60, 0.20), (0.66, 0.28)]
            .into_iter()
            .enumerate()
        {
            let base = dark[i] * (1.0 - darkness * attenuation);
            let overlay = (iridescent[i] * mask + light * highlight).clamp(0.0, 1.0);
            out[i] = byte((1.0 - (1.0 - base) * (1.0 - overlay)) * 255.0);
        }
        out
    })
}

// 여러 주파수의 왜곡과 줄무늬, 휘도 경계로 원본 부식 얼룩을 그립니다.
pub(super) fn corrosion(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let corrosion = percent(args, "corrosion", 58.0);
    if corrosion <= 0.0001 {
        return Ok(source.clone());
    }
    let pitting = percent(args, "pitting", 44.0);
    let streaks = percent(args, "streaks", 36.0);
    let dirt = percent(args, "dirt", 26.0);
    let edge_wear = percent(args, "edge_wear", 52.0);
    let height = source.height.saturating_sub(1).max(1) as f32;
    map(source, cancel, |[r, g, b, a], x, y| {
        let (gx, gy) = gradient(source, x as i32, y as i32);
        let edge = ((gx.abs() + gy.abs()) * 1.1).clamp(0.0, 1.0);
        let (x, y) = (x as f32, y as f32);
        let warp = 3.5 + corrosion * 12.0;
        let sx = x + (fractal(x * 0.010, y * 0.010, 3, 2.05, 0.55, 541) * 2.0 - 1.0) * warp;
        let sy = y
            + (fractal((x + 91.7) * 0.010, (y - 63.4) * 0.010, 3, 2.00, 0.55, 887) * 2.0 - 1.0)
                * warp
                * 0.75;
        let coarse = fractal(sx * 0.016, sy * 0.016, 3, 2.0, 0.56, 701);
        let medium = fractal(sx * 0.040, sy * 0.040, 3, 2.15, 0.52, 1301);
        let fine = fractal(sx * 0.105, sy * 0.105, 2, 2.30, 0.60, 1907);
        let streak = fractal(x * 0.012 + 17.2, y * 0.0035 + 4.1, 3, 2.00, 0.58, 2203);
        let streak = smooth(0.70 - streaks * 0.08, 0.98, streak)
            * streaks
            * (y / height)
            * (0.42 + 0.58 * fractal((x - 41.3) * 0.022, (y + 18.7) * 0.060, 2, 2.20, 0.62, 3251));
        let coverage = smooth(
            0.48 - corrosion * 0.18,
            0.94,
            coarse * 0.52 + medium * 0.32 + fine * 0.16,
        )
        .max(edge * edge_wear * 0.72);
        let coverage = (coverage * corrosion + streak).clamp(0.0, 1.0);
        let mut rgb = [r as f32, g as f32, b as f32];
        if coverage > 0.0001 {
            let tone = coarse * 0.56 + medium * 0.32 + fine * 0.12;
            let warmth = fractal(
                (sx + 37.1) * 0.030,
                (sy - 22.4) * 0.030,
                2,
                2.10,
                0.60,
                4783,
            );
            let rust = [
                lerp(126.0, 214.0, tone * 0.72 + warmth * 0.28),
                lerp(44.0, 108.0, tone),
                lerp(12.0, 40.0, tone * 0.88),
            ];
            let pit = smooth(
                0.72,
                0.96,
                fractal(sx * 0.150, sy * 0.150, 2, 2.35, 0.58, 6121),
            ) * pitting
                * coverage;
            for (i, (strength, shade)) in [(0.86, 0.26), (0.82, 0.34), (0.78, 0.38)]
                .into_iter()
                .enumerate()
            {
                rgb[i] = lerp(rgb[i], rust[i], coverage * strength) * (1.0 - pit * shade);
            }
        }
        if dirt > 0.0001 {
            let grime =
                (fractal(x * 0.028, y * 0.028, 3, 2.20, 0.55, 4021) * 2.0 - 1.0) * dirt * 14.0;
            rgb[0] += grime * 0.80;
            rgb[1] += grime * 0.70;
            rgb[2] += grime * 0.55;
        }
        let [r, g, b] = rgb.map(byte);
        let output: Rgba = [r, g, b, a];
        output
    })
}
