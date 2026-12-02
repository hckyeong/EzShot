use super::super::filters_a::Seeded;
use super::*;

// 균일 양자화 단계를 RGB 채널별로 적용합니다.
pub(super) fn palette(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let levels = integer(args, "levels", 6).clamp(2, 32) - 1;
    let step = 255.0 / levels as f32;
    map(source, cancel, |mut p, _, _| {
        for channel in &mut p[..3] {
            let index = (f32::from(*channel) / step)
                .round_ties_even()
                .clamp(0.0, levels as f32);
            *channel = (index * step).clamp(0.0, 255.0) as u8;
        }
        p
    })
}

// 밝기 등급 경계에 부드러운 원본 등고선의 마스크와 색상을 적용합니다.
pub(super) fn contour(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let levels = integer(args, "levels", 12).clamp(2, 64) as f32;
    let background = percent(args, "background_strength", 20.0);
    let line = percent(args, "line_strength", 65.0);
    if background <= 0.0 && line <= 0.0 {
        return Ok(source.clone());
    }
    let bias = number(args, "threshold", 0.0).clamp(0.0, 255.0) / 255.0;
    let feather = 0.04 + 0.22 * (number(args, "line_width", 6.0).clamp(0.0, 200.0) / 200.0);
    let [a, r, g, b] = argb(args, "line_color", 0xff000000)
        .to_be_bytes()
        .map(|channel| channel as f32 / 255.0);
    let invert = args["invert"].as_bool().unwrap_or(false);
    map(source, cancel, |p, _, _| {
        let lum = (luminance(p) / 255.0 + bias).clamp(0.0, 1.0);
        let scaled = lum * levels;
        let index = scaled.floor();
        let frac = scaled - index;
        let quantized = ((index + 0.5) / levels).clamp(0.0, 1.0);
        let mask = (1.0 - smooth(0.0, feather, frac.min(1.0 - frac))).powi(2);
        let base = lerp(lum, quantized, background).clamp(0.0, 1.0);
        let mix = (if invert { 1.0 - mask } else { mask }) * line * a;
        [
            byte(lerp(base, r, mix) * 255.0),
            byte(lerp(base, g, mix) * 255.0),
            byte(lerp(base, b, mix) * 255.0),
            p[3],
        ]
    })
}

// 실제 원본의 휘도와 주변 잔광을 녹색 인광 화면으로 바꿉니다.
pub(super) fn night(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let intensity = percent(args, "intensity", 78.0);
    if intensity <= 0.0001 {
        return Ok(source.clone());
    }
    let glow = percent(args, "glow", 42.0);
    let noise = percent(args, "noise", 18.0);
    let vignette = percent(args, "vignette", 45.0);
    let scanlines = percent(args, "scanlines", 35.0);
    let cx = (source.width - 1) as f32 * 0.5;
    let cy = (source.height - 1) as f32 * 0.5;
    let max_dist = (cx * cx + cy * cy).sqrt().max(1.0);
    map(source, cancel, |p, x, y| {
        let lum = luminance(p) / 255.0;
        let surrounding = four_luminances(source, x, y);
        let mut average = lum;
        for neighbor in surrounding {
            average += neighbor;
        }
        average /= 5.0;
        let phosphor = (lerp(lum, average, glow * 0.45) + lum.powf(0.82) * glow * 0.26)
            * (0.72 + intensity * 0.68);
        let dx = x as f32 - cx;
        let dy = y as f32 - cy;
        let dist = (dx * dx + dy * dy).sqrt() / max_dist;
        let mask = (1.0 - vignette * dist * dist).clamp(0.0, 1.0) * (1.02 - dist * 0.08);
        let scan = scan_weight(y, scanlines);
        let grain = (hash(x as i32, y as i32, 1229) * 2.0 - 1.0) * noise * 0.12;
        let r = (phosphor * 0.12 + grain * 0.35) * mask * scan;
        let g = (phosphor * 1.08 + grain) * mask * scan;
        let b = (phosphor * 0.18 + grain * 0.28) * mask * scan;
        [
            byte(r.clamp(0.0, 1.0) * 255.0),
            byte(g.clamp(0.0, 1.0) * 255.0),
            byte(b.clamp(0.0, 1.0) * 255.0),
            p[3],
        ]
    })
}

// 네 방향에서 원본 휘도를 동일한 경계 처리로 얻습니다.
fn four_luminances(source: &Bitmap, x: u32, y: u32) -> [f32; 4] {
    let (x, y) = (x as i32, y as i32);
    [
        color_at(source, x - 1, y),
        color_at(source, x + 1, y),
        color_at(source, x, y - 1),
        color_at(source, x, y + 1),
    ]
    .map(|p| luminance(p) / 255.0)
}

// 영상 장치 표현의 수평 줄 강도를 원래 사인 위상으로 계산합니다.
fn scan_weight(y: u32, amount: f32) -> f32 {
    1.0 - amount * 0.16 * (0.5 + 0.5 * (y as f32 * PI).sin())
}

// 반전 농도와 윤곽 강조 및 잔광으로 X선 영상 색상을 재현합니다.
pub(super) fn xray(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let contrast = percent(args, "contrast", 70.0);
    let glow = percent(args, "glow", 60.0);
    let edge_boost = percent(args, "edge_boost", 68.0);
    let scanlines = percent(args, "scanlines", 40.0);
    let noise = percent(args, "noise", 14.0);
    map(source, cancel, |p, x, y| {
        let [l, r, t, b] = four_luminances(source, x, y);
        let edge =
            ((f32::abs(r - l) + f32::abs(b - t)) * (0.85 + edge_boost * 1.45)).clamp(0.0, 1.0);
        let density = (1.0 - luminance(p) / 255.0)
            .clamp(0.0, 1.0)
            .powf(1.85 - contrast * 1.25);
        let energy = (density * 0.48 + edge * 0.92).clamp(0.0, 1.0);
        let glow_mask = (edge * (0.25 + glow * 0.95) + energy * glow * 0.18).clamp(0.0, 1.0);
        let grain = (hash(x as i32, y as i32, 8849) * 2.0 - 1.0) * noise * 0.08;
        let scan = scan_weight(y, scanlines);
        let channels =
            [(0.14, 0.08, 0.30), (0.72, 0.16, 0.40), (1.00, 0.26, 0.48)].map(|(e, g, n)| {
                byte(((energy * e + glow_mask * g + grain * n) * scan).clamp(0.0, 1.0) * 255.0)
            });
        [channels[0], channels[1], channels[2], p[3]]
    })
}

// 양자화된 휘도를 원본 열화상 색상표와 밝기 번짐 값으로 표시합니다.
pub(super) fn thermal(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let levels = (integer(args, "levels", 8).clamp(3, 16) - 1) as f32;
    let contrast = number(args, "contrast", 135.0).clamp(50.0, 200.0) / 100.0;
    let glow = percent(args, "glow", 28.0);
    let blend = percent(args, "blend", 100.0);
    let invert = args["invert"].as_bool().unwrap_or(false);
    map(source, cancel, |mut p, _, _| {
        let mut lum = ((luminance(p) / 255.0 - 0.5) * contrast + 0.5).clamp(0.0, 1.0);
        if invert {
            lum = 1.0 - lum;
        }
        let q = (lum * levels).round_ties_even() / levels;
        let (start, width, a, b) = if q <= 0.2 {
            (0.0, 0.2, [0, 0, 52], [0, 34, 170])
        } else if q <= 0.4 {
            (0.2, 0.2, [0, 34, 170], [0, 160, 255])
        } else if q <= 0.6 {
            (0.4, 0.2, [0, 160, 255], [0, 255, 210])
        } else if q <= 0.76 {
            (0.6, 0.16, [0, 255, 210], [255, 255, 0])
        } else if q <= 0.9 {
            (0.76, 0.14, [255, 255, 0], [255, 80, 0])
        } else {
            (0.9, 0.1, [255, 80, 0], [255, 255, 255])
        };
        let boost = glow * q.powf(2.2);
        let t = (q - start) / width;
        for i in 0..3 {
            let thermal = byte(lerp(a[i] as f32, b[i] as f32, t)) as f32;
            let thermal = thermal + thermal * boost * [0.20, 0.25, 0.35][i];
            p[i] = byte(lerp(p[i] as f32, thermal, blend));
        }
        p
    })
}

// 화면 가장자리 거리에서 삼차 완화곡선으로 원본 채널을 어둡게 합니다.
pub(super) fn vignette(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let strength = number(args, "strength", 0.5).clamp(0.0, 1.0);
    let radius = number(args, "radius", 0.75).clamp(0.05, 0.999);
    if strength <= 0.0 {
        return Ok(source.clone());
    }
    let (cx, cy) = (
        (source.width - 1) as f32 * 0.5,
        (source.height - 1) as f32 * 0.5,
    );
    let (ix, iy) = (
        if cx > 0.0 { 1.0 / cx } else { 1.0 },
        if cy > 0.0 { 1.0 / cy } else { 1.0 },
    );
    map(source, cancel, |mut p, x, y| {
        let dx = (x as f32 - cx) * ix;
        let dy = (y as f32 - cy) * iy;
        let dist = (dx * dx + dy * dy).sqrt() * 0.70710678;
        let factor = 1.0 - strength * smooth(radius, 1.0, dist);
        for channel in &mut p[..3] {
            *channel = byte(f32::from(*channel) * factor);
        }
        p
    })
}

// CRT 잡음은 원래의 .NET 고정 시드로 검정부터 하양까지 단색 값을 섞습니다.
pub(super) fn tv(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let amount = percent(args, "amount", 40.0);
    if amount <= 0.0 {
        return Ok(source.clone());
    }
    let mut rng = Seeded::new(42);
    map(source, cancel, |mut p, _, _| {
        let noise = rng.next(0, 256) as f32;
        for channel in &mut p[..3] {
            *channel = lerp(f32::from(*channel), noise, amount) as u8;
        }
        p
    })
}

// 기존 Skia의 에일리어싱 없는 한 픽셀 수평선을 원본 영상에 합성합니다.
pub(super) fn scanline(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let alpha = percent(args, "opacity", 50.0);
    if alpha <= 0.0 {
        return Ok(source.clone());
    }
    let step = integer(args, "spacing", 4).max(2) as usize;
    let argb = ((255.0 * alpha) as u32) << 24;
    let mut surface = Surface::bgra(
        graphics.clone(),
        source.width,
        source.height,
        Some(&source.bytes),
    )?;
    for y in (0..source.height).step_by(step) {
        cancel.check()?;
        surface.draw_aliased_line(
            Point::new(0.0, y as f32),
            Point::new(source.width as f32, y as f32),
            argb,
            1.0,
        )?;
    }
    surface.into_bitmap()
}

// 원본 중앙을 기준으로 같은 주기와 회전각의 색상 줄무늬를 그립니다.
pub(super) fn stripe(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let width = integer(args, "width", 10) as f32;
    let period = width + integer(args, "gap", 10) as f32;
    let alpha = percent(args, "opacity", 40.0);
    if alpha <= 0.0 {
        return Ok(source.clone());
    }
    let angle = integer(args, "angle", 45) as f32;
    let color = argb(args, "color", 0xff000000);
    let paint = Style {
        stroke: 0,
        fill: Some((color & 0x00ffffff) | ((((color >> 24) as f32 * alpha) as u32) << 24)),
        width: 0.0,
    };
    let (w, h) = (source.width as f32, source.height as f32);
    let center = Point::new(w * 0.5, h * 0.5);
    let diagonal = (w * w + h * h).sqrt();
    let start = Point::new(center.x - diagonal * 0.5, center.y - diagonal * 0.5);
    let mut surface = Surface::bgra(
        graphics.clone(),
        source.width,
        source.height,
        Some(&source.bytes),
    )?;
    surface.transform(
        Point::default(),
        center,
        angle,
        Point::new(1.0, 1.0),
        |canvas| -> HostResult<()> {
            for index in 0..((diagonal / period) as i32 + 2) {
                cancel.check()?;
                let x = start.x + index as f32 * period;
                canvas.rectangle(
                    Rect::new(x, start.y, x + width, start.y + diagonal * 2.0),
                    0.0,
                    paint,
                )?;
            }
            Ok(())
        },
    )?;
    surface.into_bitmap()
}
