use super::*;

// 원본 색 설정의 부드러운 휘도 경계에 작은 시드 지터를 더해 스텐실 마스크를 합성합니다.
pub(super) fn stencil(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let threshold = number(args, "threshold", 140.0).clamp(0.0, 255.0) / 255.0;
    let feather = 0.02 + 0.13 * number(args, "feather_radius", 8.0).clamp(0.0, 30.0) / 30.0;
    let strength = percent(args, "edge_strength", 70.0);
    let dim = percent(args, "background_dim", 35.0);
    if strength <= 0.0 && dim <= 0.0 {
        return Ok(source.clone());
    }
    let invert = args["invert_mask"].as_bool().unwrap_or(false);
    let [a, r, g, b] = argb(args, "stencil_color", 0xdc000000)
        .to_be_bytes()
        .map(|c| c as f32 / 255.0);
    map(source, cancel, |p, x, y| {
        let jitter = (hash(x as i32, y as i32, 1337 ^ 0xcafe) * 2.0 - 1.0) * 0.003;
        let alpha = smooth(
            threshold - feather + jitter,
            threshold + feather + jitter,
            luminance(p) / 255.0,
        );
        let mix = (if invert { 1.0 - alpha } else { alpha }) * (a * strength);
        let channels: [u8; 3] = std::array::from_fn(|i| {
            byte(lerp((p[i] as f32 / 255.0) * (1.0 - dim), [r, g, b][i], mix) * 255.0)
        });
        [channels[0], channels[1], channels[2], p[3]]
    })
}

// 설정된 중앙 플래시와 따뜻한 주변부 빛 번짐을 원본 사진 색에 적용합니다.
pub(super) fn flash(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let strength = percent(args, "flash_strength", 70.0);
    let radius = number(args, "flash_radius", 68.0).clamp(20.0, 100.0) / 100.0;
    let edge = percent(args, "edge_burn", 45.0);
    let warmth = number(args, "warmth", 35.0).clamp(0.0, 100.0);
    let grain = percent(args, "grain", 20.0);
    if strength <= 0.0001 && edge <= 0.0001 && grain <= 0.0001 {
        return Ok(source.clone());
    }
    let right = (source.width - 1).max(1) as f32;
    let bottom = (source.height - 1).max(1) as f32;
    let cx = percent(args, "center_x", 50.0) * right;
    let cy = percent(args, "center_y", 50.0) * bottom;
    let iw = 1.0 / right;
    let ih = 1.0 / bottom;
    let sigma = 0.06 + radius * 0.38;
    let inverse = 1.0 / (2.0 * sigma * sigma).max(0.0001_f32);
    map(source, cancel, |p, x, y| {
        let [mut r, mut g, mut b, a] = p.map(f32::from);
        let dx = (x as f32 - cx) * iw;
        let dy = (y as f32 - cy) * ih;
        let distance = (dx * dx + dy * dy).sqrt();
        let flash = strength * (-(distance * distance) * inverse).exp();
        if flash > 0.0001 {
            let shoulder = flash.powf(0.72);
            r = lerp(r, 255.0, shoulder);
            g = lerp(g, 242.0 + warmth * 0.10, shoulder * 0.94);
            b = lerp(b, 218.0 - warmth * 0.08, shoulder * 0.82);
        }
        if edge > 0.0001 {
            let ring = smooth(0.54, 1.05, distance);
            if ring > 0.0001 {
                let na = hash((x as f32 * 0.12) as i32, (y as f32 * 0.12) as i32, 611);
                let nb = hash((x as f32 * 0.032) as i32, (y as f32 * 0.032) as i32, 1201);
                let burn = ring * edge * (0.68 + 0.32 * (na * 0.6 + nb * 0.4));
                r = lerp(r, 220.0 + warmth * 0.22, burn * 0.44);
                g = lerp(g, 98.0 + warmth * 0.18, burn * 0.38);
                b = lerp(b, 36.0 + warmth * 0.12, burn * 0.30);
                let dark = burn * 0.45;
                r *= 1.0 - dark * 0.60;
                g *= 1.0 - dark * 0.68;
                b *= 1.0 - dark * 0.78;
            }
        }
        if grain > 0.0001 {
            let noise = (hash(x as i32, y as i32, 1703) * 2.0 - 1.0) * grain * 18.0;
            r += noise * 1.05;
            g += noise;
            b += noise * 0.9;
        }
        [byte(r), byte(g), byte(b), byte(a)]
    })
}

// 원본 절차 보조의 격자 잡음을 오중 완화곡선으로 보간합니다.
fn value_noise(x: f32, y: f32, seed: i32) -> f32 {
    let ix = x.floor();
    let iy = y.floor();
    let fade = |t: f32| t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    let (tx, ty) = (fade(x - ix), fade(y - iy));
    let (ix, iy) = (ix as i32, iy as i32);
    let a = lerp(hash(ix, iy, seed), hash(ix + 1, iy, seed), tx);
    let b = lerp(hash(ix, iy + 1, seed), hash(ix + 1, iy + 1, seed), tx);
    lerp(a, b, ty)
}

// 주파수와 진폭을 지정된 횟수만큼 합산해 원본과 같은 정규 잡음을 생성합니다.
pub(super) fn fractal(x: f32, y: f32, octaves: i32, lacunarity: f32, gain: f32, seed: i32) -> f32 {
    let (mut value, mut normalization, mut amplitude, mut frequency) = (0.0, 0.0, 1.0, 1.0);
    for i in 0..octaves {
        value += value_noise(x * frequency, y * frequency, seed.wrapping_add(i * 1619)) * amplitude;
        normalization += amplitude;
        amplitude *= gain;
        frequency *= lacunarity;
    }
    if normalization > 0.0 {
        value / normalization
    } else {
        0.0
    }
}

// 농도층과 휘어진 잡음층을 결합해 원본의 흐르는 연기를 얹습니다.
pub(super) fn smoke(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let density = percent(args, "density", 42.0);
    if density <= 0.0001 {
        return Ok(source.clone());
    }
    let scale = percent(args, "scale", 68.0);
    let drift = number(args, "drift", 18.0).clamp(-100.0, 100.0) / 100.0;
    let softness = percent(args, "softness", 55.0);
    let contrast = percent(args, "contrast", 48.0);
    let coarse_freq = 0.012 + (1.0 - scale) * 0.035;
    let medium_freq = coarse_freq * 2.2;
    let fine_freq = coarse_freq * 4.4;
    map(source, cancel, |p, x, y| {
        let (x, y) = (x as f32, y as f32);
        let nx = (x + drift * y * 0.014) * coarse_freq;
        let ny = y * coarse_freq;
        let warp_x = (fractal(nx * 0.85 + 7.2, ny * 0.85 - 3.1, 3, 2.05, 0.56, 911) * 2.0 - 1.0)
            * (0.75 + scale * 1.45);
        let warp_y = (fractal(nx * 0.9 - 5.4, ny * 0.9 + 11.8, 3, 2.0, 0.56, 1201) * 2.0 - 1.0)
            * (0.60 + scale * 1.15);
        let sx = nx + warp_x;
        let sy = ny + warp_y;
        let coarse = fractal(sx, sy, 4, 2.0, 0.55, 1559);
        let medium = fractal(
            sx * (medium_freq / coarse_freq) + 13.1,
            sy * (medium_freq / coarse_freq) - 7.6,
            3,
            2.10,
            0.52,
            2081,
        );
        let fine = fractal(
            sx * (fine_freq / coarse_freq) - 9.4,
            sy * (fine_freq / coarse_freq) + 4.7,
            2,
            2.20,
            0.58,
            2593,
        );
        let wisps = 1.0 - (medium * 2.0 - 1.0).abs();
        let flow_a = (x * coarse_freq * 16.0 + y * coarse_freq * 6.0 + 0.7).sin();
        let flow_b = (x * coarse_freq * 9.0 - y * coarse_freq * 13.0 - 1.4).cos();
        let smoke = (coarse * 0.58 + wisps * 0.24 + fine * 0.18 + flow_a * 0.08 + flow_b * 0.06)
            .clamp(0.0, 1.0);
        let smoke = ((smoke - 0.5) * (0.92 + contrast * 1.5) + 0.5).clamp(0.0, 1.0);
        let alpha = smooth(0.44 - density * 0.16, 0.96, smoke).powf(1.55 - softness * 1.10)
            * density
            * 0.68;
        let [r, g, b] = [0.82 + smoke * 0.1, 0.84 + smoke * 0.1, 0.86 + smoke * 0.12];
        [
            byte(lerp(p[0] as f32 / 255.0, r, alpha) * 255.0),
            byte(lerp(p[1] as f32 / 255.0, g, alpha) * 255.0),
            byte(lerp(p[2] as f32 / 255.0, b, alpha) * 255.0),
            p[3],
        ]
    })
}

// 행 흔들림과 색 번짐, 드롭아웃 및 주사선을 원본 VHS 위치에 적용합니다.
pub(super) fn vhs(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let distortion = percent(args, "distortion", 55.0);
    let noise = percent(args, "noise", 28.0);
    let bleed = percent(args, "color_bleed", 30.0);
    let tracking = percent(args, "tracking", 24.0);
    let scanlines = percent(args, "scanlines", 48.0);
    if [distortion, noise, bleed, tracking, scanlines]
        .into_iter()
        .all(|v| v <= 0.0001)
    {
        return Ok(source.clone());
    }
    map(source, cancel, |_, x, y| {
        let (xi, yi) = (x as i32, y as i32);
        let (x, y) = (x as f32, y as f32);
        let row_noise = hash(yi, 0, 1703) * 2.0 - 1.0;
        let shift =
            ((y * 0.085 + 0.7).sin() * 0.55 + (y * 0.024 - 1.6).cos() * 0.45 + row_noise * 0.65)
                * distortion
                * 10.0;
        let dropout = if hash(yi / 3, 4, 4201) > 0.987 {
            0.35 + tracking * 0.45
        } else {
            0.0
        };
        let wave = (y * 0.022 + 1.1).sin().max(0.0).powf(10.0) * tracking;
        let scan = 1.0 - scanlines * 0.18 * (0.5 + 0.5 * (y * PI).sin());
        let px = x + shift;
        let bleed = 0.5 + bleed * 4.5;
        let r = bilinear(source, px + bleed, y);
        let g = bilinear(source, px, y);
        let b = bilinear(source, px - bleed, y);
        let line = (hash(xi, yi, 6113) * 2.0 - 1.0) * noise * 28.0;
        let mut color = [
            r[0] as f32 + line * 1.05,
            g[1] as f32 + line,
            b[2] as f32 + line * 0.95,
        ];
        if wave > 0.0001 {
            color[0] = lerp(color[0], 255.0, wave * 0.18);
            color[1] += wave * 42.0 * 0.22;
            color[2] += wave * 42.0 * 0.30;
        }
        if dropout > 0.0001 && hash(xi / 4, yi, 7001) > 0.35 {
            color[0] *= 1.0 - dropout;
            color[1] *= 1.0 - dropout * 0.95;
            color[2] *= 1.0 - dropout * 0.90;
        }
        let [r, green, b] = color.map(|v| byte(v * scan));
        [r, green, b, g[3]]
    })
}

// 부드러운 명암 대비를 원본 AnalogEffectHelper의 중간 회색 기준으로 바꿉니다.
fn contrast(value: f32, amount: f32) -> f32 {
    ((value - 0.5) * amount + 0.5).clamp(0.0, 1.0)
}

// 두 색의 스크린 결합을 원본 보조기의 범위 제한으로 구합니다.
fn screen(base: f32, blend: f32) -> f32 {
    1.0 - (1.0 - base.clamp(0.0, 1.0)) * (1.0 - blend.clamp(0.0, 1.0))
}

// 콜로디온의 조색, 화학 얼룩, 스크래치 및 주변 은층을 실제 픽셀에 반영합니다.
pub(super) fn wet_plate(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let adjustment = number(args, "contrast", 132.0).clamp(50.0, 200.0) / 100.0;
    let stains = percent(args, "plate_stains", 34.0);
    let scratches = percent(args, "scratches", 24.0);
    let silvering = percent(args, "silvering", 36.0);
    let vignette = percent(args, "vignette", 58.0);
    let (cx, cy) = (
        (source.width - 1) as f32 * 0.5,
        (source.height - 1) as f32 * 0.5,
    );
    let limit = (cx * cx + cy * cy).sqrt().max(1.0);
    let seed = 1855;
    map(source, cancel, |p, x, y| {
        let lum = contrast(luminance(p) / 255.0, adjustment);
        let (xi, yi) = (x as i32, y as i32);
        let (fx, fy) = (x as f32, y as f32);
        let tone: [f32; 3] = std::array::from_fn(|i| {
            byte(lerp(
                [20.0, 16.0, 18.0][i],
                [220.0, 213.0, 202.0][i],
                lum.powf(0.88),
            )) as f32
                / 255.0
        });
        let chemical = fractal(fx * 0.008, fy * 0.008, 5, 2.05, 0.52, seed);
        let streak = fractal(fx * 0.024, fy * 0.0026, 4, 2.2, 0.48, seed ^ 337);
        let stain =
            smooth(0.54, 0.92, chemical) * stains + (streak - 0.72).max(0.0) * stains * 0.45;
        let edge = x
            .min(source.width - 1 - x)
            .min(y.min(source.height - 1 - y)) as f32;
        let edge =
            1.0 - (edge / (source.width.min(source.height) as f32 * 0.16).max(1.0)).clamp(0.0, 1.0);
        let silver = silvering * edge * lum.max(0.02).powf(0.55);
        let radial = ((fx - cx).powf(2.0) + (fy - cy).powf(2.0)).sqrt() / limit;
        let vig = (1.0 - vignette * radial.powf(1.95) * 0.78).clamp(0.0, 1.0);
        let mut scratch = 0.0;
        if hash(xi / 3, yi, seed ^ 173) > 0.9975 {
            scratch += scratches * 0.55;
        }
        if hash(xi, yi / 5, seed ^ 811) > 0.9984 {
            scratch += scratches * 0.35;
        }
        let c: [u8; 3] = std::array::from_fn(|i| {
            let t = lerp(
                tone[i],
                [0.88, 0.84, 0.92][i],
                silver * [0.34, 0.30, 0.38][i],
            );
            byte(((t - stain * [0.10, 0.08, 0.06][i] + scratch) * vig).clamp(0.0, 1.0) * 255.0)
        });
        [c[0], c[1], c[2], p[3]]
    })
}

// 밝은 점의 양쪽 표본을 네 방향으로 누적해 원본 스타 필터를 만듭니다.
pub(super) fn star(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let threshold = percent(args, "threshold", 74.0);
    let length = number(args, "length", 40.0).clamp(4.0, 80.0);
    let strength = percent(args, "strength", 58.0);
    let warmth = percent(args, "warmth", 48.0);
    if strength <= 0.0001 {
        return Ok(source.clone());
    }
    let count = (length / 4.0).round_ties_even().clamp(3.0, 18.0) as i32;
    let step = (length / count as f32).max(1.0);
    let angle = number(args, "rotation", 0.0) * (PI / 180.0);
    let axes = [(0.0, 1.0), (0.5, 1.0), (0.25, 0.68), (0.75, 0.68)].map(|(shift, weight)| {
        let theta = angle + PI * shift;
        (theta.cos(), theta.sin(), weight)
    });
    map(source, cancel, |p, x, y| {
        let mut streak = 0.0;
        for (dx, dy, weight) in axes {
            for i in 1..=count {
                let falloff = 1.0 - i as f32 / (count + 1) as f32;
                let offset = i as f32 * step;
                let a = bilinear(source, x as f32 + dx * offset, y as f32 + dy * offset);
                let b = bilinear(source, x as f32 - dx * offset, y as f32 - dy * offset);
                let lum =
                    |p| (luminance(p) / 255.0 - threshold).max(0.0) / (1.0 - threshold).max(0.0001);
                let (a, b) = (lum(a), lum(b));
                streak += (a * a + b * b) * falloff * weight;
            }
        }
        let star = strength * (streak / (count as f32 * 3.6));
        let c: [u8; 3] = std::array::from_fn(|i| {
            byte(
                screen(
                    p[i] as f32 / 255.0,
                    star * [
                        0.90 + warmth * 0.18,
                        0.74 + warmth * 0.08,
                        0.52 - warmth * 0.16,
                    ][i],
                ) * 255.0,
            )
        });
        [c[0], c[1], c[2], p[3]]
    })
}

// 가장자리를 원본과 동일하게 연장한 뒤 투명 경계 Skia 흐림과 내부 잘라내기를 적용합니다.
pub(super) fn blur_extended(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    radius: f32,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    if radius <= 0.01 {
        return Ok(source.clone());
    }
    let pad = (radius * 2.0).ceil().max(2.0) as u32;
    let (w, h) = (source.width + pad * 2, source.height + pad * 2);
    let mut data = zeroes(crate::image::skia::size(w, h)?)?;
    for (y, row) in data.chunks_exact_mut(w as usize * 4).enumerate() {
        cancel.check()?;
        let sy = (y as i32 - pad as i32).clamp(0, source.height as i32 - 1) as usize;
        for (x, pixel) in row.chunks_exact_mut(4).enumerate() {
            let sx = (x as i32 - pad as i32).clamp(0, source.width as i32 - 1) as usize;
            let start = (sy * source.width as usize + sx) * 4;
            pixel.copy_from_slice(&source.bytes[start..start + 4]);
        }
    }
    let extended = Bitmap::new(w, h, data)?;
    let blurred = Surface::blur_with_edge(
        graphics,
        &extended,
        (radius / 3.0).max(0.001),
        false,
        cancel,
    )?;
    let mut output = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    output.draw_blend_image(
        &blurred,
        source.bounds().offset(pad as f32, pad as f32),
        source.bounds(),
        255,
        4,
        3,
    )?;
    output.into_bitmap()
}

// 원본의 확산형 하이라이트, 대비 완화와 따뜻한 잔광을 실제 채널에 적용합니다.
pub(super) fn diffusion(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let amount = percent(args, "amount", 52.0);
    if amount <= 0.0001 {
        return Ok(source.clone());
    }
    let radius = number(args, "radius", 12.0).clamp(0.0, 30.0);
    let bloom = percent(args, "highlight_bloom", 40.0);
    let softness = percent(args, "contrast_softening", 28.0);
    let warmth = percent(args, "warmth", 22.0);
    let blur = blur_extended(graphics, source, radius.max(0.1), cancel)?;
    let post = 1.0 - softness * 0.28;
    map(source, cancel, |src, x, y| {
        let filtered = color_at(&blur, x as i32, y as i32);
        let lum = luminance(filtered) / 255.0;
        let bloom_mask = 0.45 + bloom * lum.powf(1.7) * 0.85;
        let mut c: [f32; 3] = std::array::from_fn(|i| {
            let original = src[i] as f32 / 255.0;
            let diffuse = screen(
                original,
                filtered[i] as f32 / 255.0
                    * bloom_mask
                    * [1.02 + warmth * 0.08, 0.96, 0.92 - warmth * 0.06][i],
            );
            contrast(lerp(original, diffuse, amount), post)
        });
        if warmth > 0.0001 {
            let warm = warmth * lum.powf(1.35) * 0.22;
            c[0] = screen(c[0], warm);
            c[1] = screen(c[1], warm * 0.55);
            c[2] = lerp(c[2], (c[2] - warm * 0.12).max(0.0), warm);
        }
        [
            byte(c[0] * 255.0),
            byte(c[1] * 255.0),
            byte(c[2] * 255.0),
            src[3],
        ]
    })
}
