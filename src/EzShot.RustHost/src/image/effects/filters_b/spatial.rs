use super::*;

// 원본의 평균 제거, 평활화 및 알파 포함 선명화 커널을 Skia에 그대로 전달합니다.
pub(super) fn convolution(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    id: &str,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let (kernel, alpha) = match id {
        "mean_removal" => ([-1.0, -1.0, -1.0, -1.0, 9.0, -1.0, -1.0, -1.0, -1.0], false),
        "smooth" => ([1.0 / 9.0; 9], false),
        _ => {
            let s = percent(args, "strength", 50.0);
            if s <= 0.0 {
                return Ok(source.clone());
            }
            ([0.0, -s, 0.0, -s, 1.0 + 4.0 * s, -s, 0.0, -s, 0.0], true)
        }
    };
    cancel.check()?;
    let result = Surface::convolution_with_alpha(graphics, source, &kernel, 1.0, 0.0, alpha)?;
    cancel.check()?;
    Ok(result)
}

// 각 주변 창에서 독립 RGBA 채널별 중간값을 선택합니다.
pub(super) fn median(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let radius = integer(args, "radius", 1).clamp(1, 5);
    let size = ((radius * 2 + 1) * (radius * 2 + 1)) as usize;
    let mut channels = [[0u8; 121]; 4];
    map(source, cancel, |_, x, y| {
        let mut sample = 0;
        for dy in -radius..=radius {
            for dx in -radius..=radius {
                let rgba = color_at(source, x as i32 + dx, y as i32 + dy);
                for (channel, value) in channels.iter_mut().zip(rgba) {
                    channel[sample] = value;
                }
                sample += 1;
            }
        }
        std::array::from_fn(|i| *channels[i][..size].select_nth_unstable(size / 2).1)
    })
}

// 지정 거리와 각도에서 고정된 원본 픽셀 줄을 평균냅니다.
pub(super) fn motion(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let distance = integer(args, "distance", 12).clamp(1, 200);
    if distance <= 1 {
        return Ok(source.clone());
    }
    let theta = number(args, "angle", 0.0) * (PI / 180.0);
    let (sin, cos) = theta.sin_cos();
    let from = -((distance - 1) / 2);
    let to = distance / 2;
    map(source, cancel, |_, x, y| {
        let mut sums = [0u32; 4];
        for i in from..=to {
            let x = (x as f32 + i as f32 * cos).round_ties_even() as i32;
            let y = (y as f32 + i as f32 * sin).round_ties_even() as i32;
            for (sum, value) in sums.iter_mut().zip(color_at(source, x, y)) {
                *sum += u32::from(value);
            }
        }
        sums.map(|sum| (sum / distance as u32) as u8)
    })
}

// 주변 픽셀 중 가장 많은 밝기 등급의 평균으로 유화 색상을 만듭니다.
pub(super) fn oil(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let radius = integer(args, "radius", 3).clamp(1, 6);
    let levels = integer(args, "levels", 24).clamp(8, 64) as usize;
    map(source, cancel, |_, x, y| {
        let mut counts = [0u32; 64];
        let mut sums = [[0u32; 4]; 64];
        for dy in -radius..=radius {
            for dx in -radius..=radius {
                let rgba = color_at(source, x as i32 + dx, y as i32 + dy);
                let level = rgba[..3].iter().map(|&v| v as usize).sum::<usize>() * levels / 768;
                counts[level] += 1;
                for (sum, value) in sums[level].iter_mut().zip(rgba) {
                    *sum += u32::from(value);
                }
            }
        }
        let mut best = 0;
        for i in 1..levels {
            if counts[i] > counts[best] {
                best = i;
            }
        }
        sums[best].map(|sum| (sum / counts[best].max(1)) as u8)
    })
}

// Skia 원본과 같이 작은 격자로 축소한 뒤 최근접 표본으로 확대합니다.
pub(super) fn pixelate(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let size = integer(args, "size", 10).max(1) as u32;
    if size <= 1 {
        return Ok(source.clone());
    }
    let (w, h) = ((source.width / size).max(1), (source.height / size).max(1));
    let mut small = Surface::bgra(graphics.clone(), w, h, None)?;
    small.draw_blend_image(source, source.bounds(), Rect::image(w, h), 255, 4, 3)?;
    let small = small.into_bitmap()?;
    cancel.check()?;
    let mut output = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    output.draw_blend_image(&small, small.bounds(), source.bounds(), 255, 4, 3)?;
    output.into_bitmap()
}

// 채널별 정수 위치 이동, 채널 알파 적용 및 새 평균 알파를 원본과 같이 계산합니다.
pub(super) fn rgb_split(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let dx = [
        integer(args, "offset_red_x", -5),
        integer(args, "offset_green_x", 0),
        integer(args, "offset_blue_x", 5),
    ];
    let dy = [
        integer(args, "offset_red_y", 0),
        integer(args, "offset_green_y", 0),
        integer(args, "offset_blue_y", 0),
    ];
    map(source, cancel, |_, x, y| {
        let r = color_at(source, x as i32 - dx[0], y as i32 - dy[0]);
        let g = color_at(source, x as i32 - dx[1], y as i32 - dy[1]);
        let b = color_at(source, x as i32 - dx[2], y as i32 - dy[2]);
        let term =
            |pixel: Rgba, index: usize| (u16::from(pixel[index]) * u16::from(pixel[3]) / 255) as u8;
        [
            term(r, 0),
            term(g, 1),
            term(b, 2),
            ((u16::from(r[3]) + u16::from(g[3]) + u16::from(b[3])) / 3) as u8,
        ]
    })
}

// 경계에 가장 가까운 픽셀을 반복하면서 정수 휘도의 소벨 경사를 구합니다.
pub(super) fn sobel(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let strength = number(args, "strength", 1.0).clamp(0.1, 5.0);
    let threshold = integer(args, "threshold", 0).clamp(0, 255) as f32;
    map(source, cancel, |p, x, y| {
        let l = |dx, dy| {
            let [r, g, b, _] = color_at(source, x as i32 + dx, y as i32 + dy);
            (i32::from(r) * 77 + i32::from(g) * 150 + i32::from(b) * 29) >> 8
        };
        let [a, b, c, d, f, g, h, i] = [
            l(-1, -1),
            l(0, -1),
            l(1, -1),
            l(-1, 0),
            l(1, 0),
            l(-1, 1),
            l(0, 1),
            l(1, 1),
        ];
        let gx = (-a + c) + (-2 * d + 2 * f) + (-g + i);
        let gy = (-a - 2 * b - c) + (g + 2 * h + i);
        let value = ((gx * gx + gy * gy) as f32).sqrt() * strength;
        let edge = if value >= threshold { byte(value) } else { 0 };
        [edge, edge, edge, p[3]]
    })
}

// 원본의 회전 또는 방사 중심에서 보간한 여러 이동 표본을 가중 평균합니다.
pub(super) fn radial_sample(
    source: &Bitmap,
    spin: bool,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let amount = if spin {
        number(args, "angle", 20.0).clamp(0.0, 180.0)
    } else {
        percent(args, "strength", 35.0)
    };
    if amount <= if spin { 0.001 } else { 0.0001 } {
        return Ok(source.clone());
    }
    let count = integer(args, "samples", 24).clamp(4, 64);
    let cx = percent(args, "center_x", 50.0) * (source.width - 1) as f32;
    let cy = percent(args, "center_y", 50.0) * (source.height - 1) as f32;
    let half = (count - 1) as f32 * 0.5;
    let factors: Vec<_> = (0..count)
        .map(|i| {
            if spin {
                let t = (i as f32 - half) * (1.0 / half);
                let theta = t * (amount * (PI / 180.0));
                (theta.sin(), theta.cos(), 1.0 - t.abs() * 0.7)
            } else {
                let t = i as f32 * (1.0 / (count - 1) as f32);
                (0.0, 1.0 - t * amount, 1.0 - t * 0.6)
            }
        })
        .collect();
    map(source, cancel, |p, x, y| {
        let dx = x as f32 - cx;
        let dy = y as f32 - cy;
        if spin && dx * dx + dy * dy < 0.25 {
            return p;
        }
        let mut sum = [0.0; 4];
        let mut weights = 0.0;
        for &(sin, cos, weight) in &factors {
            let x = cx + (dx * cos - dy * sin);
            let y = cy + (dx * sin + dy * cos);
            for (total, value) in sum.iter_mut().zip(bilinear(source, x, y)) {
                *total += value as f32 * weight;
            }
            weights += weight;
        }
        sum.map(|value| byte(value * (1.0 / weights.max(0.0001))))
    })
}

// 밝기 차이가 허용 범위인 주변 색만 원본 표면 흐림에 포함합니다.
pub(super) fn surface_blur(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let radius = integer(args, "radius", 3).clamp(1, 8);
    let threshold = integer(args, "threshold", 24).clamp(1, 100) * 3;
    let factor = 0.65 / threshold as f32;
    map(source, cancel, |p, x, y| {
        let mut sum = p.map(f32::from);
        let mut weights = 1.0;
        for dy in -radius..=radius {
            for dx in -radius..=radius {
                if dx == 0 && dy == 0 {
                    continue;
                }
                let q = color_at(source, x as i32 + dx, y as i32 + dy);
                let delta = q[..3]
                    .iter()
                    .zip(&p[..3])
                    .map(|(&a, &b)| i32::from(a.abs_diff(b)))
                    .sum::<i32>();
                if delta > threshold {
                    continue;
                }
                let weight = 1.0 - delta as f32 * factor;
                for (total, value) in sum.iter_mut().zip(q) {
                    *total += value as f32 * weight;
                }
                weights += weight;
            }
        }
        sum.map(|value| byte(value * (1.0 / weights.max(0.0001))))
    })
}

// Skia 흐림과 원본 채널의 차이를 문턱 이상에서만 더해 선명도를 높입니다.
pub(super) fn unsharp(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let radius = number(args, "radius", 5.0).clamp(1.0, 100.0);
    let amount = number(args, "amount", 150.0).clamp(0.0, 500.0) / 100.0;
    let threshold = integer(args, "threshold", 0).clamp(0, 255);
    if amount <= 0.0 {
        return Ok(source.clone());
    }
    let blurred = Surface::blur_with_edge(graphics, source, radius / 3.0, false, cancel)?;
    map(source, cancel, |mut p, x, y| {
        let q = color_at(&blurred, x as i32, y as i32);
        for (channel, filtered) in p[..3].iter_mut().zip(q) {
            let change = i32::from(*channel) - i32::from(filtered);
            if change.abs() >= threshold {
                *channel = byte(f32::from(*channel) + change as f32 * amount);
            }
        }
        p
    })
}

// 밝은 픽셀의 잔상을 왼쪽 또는 오른쪽에 원본 누적 순서 그대로 합성합니다.
pub(super) fn wind(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let width = source.width as i32;
    let max_length = integer(args, "length", 30).max(1);
    let threshold = integer(args, "threshold", 200) as f32;
    let strength = percent(args, "opacity", 40.0);
    let direction = if integer(args, "direction", 1) == 1 {
        1
    } else {
        -1
    };
    let mut output = zeroes(source.bytes.len())?;
    let mut row = vec![[0; 4]; width as usize];
    for (y, target) in output.chunks_exact_mut(width as usize * 4).enumerate() {
        cancel.check()?;
        for (x, pixel) in row.iter_mut().enumerate() {
            *pixel = color_at(source, x as i32, y as i32);
        }
        for x in 0..width {
            let color = color_at(source, x, y as i32);
            let lum = luminance(color);
            if lum < threshold {
                continue;
            }
            let opacity = strength * ((lum - threshold) / (255.0 - threshold));
            for length in 1..=max_length {
                let at = x + length * direction;
                if !(0..width).contains(&at) {
                    break;
                }
                let blend = opacity * (1.0 - length as f32 / max_length as f32);
                for (dst, src) in row[at as usize][..3].iter_mut().zip(color) {
                    *dst = lerp(*dst as f32, src as f32, blend) as u8;
                }
            }
        }
        for (target, &pixel) in target.chunks_exact_mut(4).zip(&row) {
            write_rgba(target, pixel);
        }
    }
    Bitmap::new(source.width, source.height, output)
}
