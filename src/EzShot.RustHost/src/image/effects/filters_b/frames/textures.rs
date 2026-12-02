use super::super::analog::fractal;
use super::*;

const TAU: f32 = std::f32::consts::TAU;

// 대리석의 교란된 사인 결, 선택 베벨과 안쪽 외곽선을 그립니다.
pub(super) fn marble(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let f = Frame::new(source, integer(args, "border_size", 50).clamp(2, 300));
    let stone = rgba(argb(args, "base_color", 0xffeb_e6dc));
    let vein = rgba(argb(args, "vein_color", 0xff5a_5046));
    let strength = percent(args, "vein_strength", 60.);
    let frequency = number(args, "vein_scale", 30.).clamp(5., 100.) / 1000.;
    let bevel = check(args, "inner_bevel");
    let mut canvas = f.texture(graphics, cancel, |x, y, _| {
        let noise = fractal(x as f32 * frequency, y as f32 * frequency, 6, 2., 0.5, 42);
        let profile = ((((x + y) as f32 * frequency * 2. + strength * noise * 20.).sin() + 1.)
            * 0.5)
            .powf(1.5);
        let inner = f.inner();
        let (x, y) = (x as f32, y as f32);
        let gap_x = if x < inner.left {
            inner.left - x
        } else if x >= inner.right {
            x - (inner.right - 1.)
        } else {
            f32::MAX
        };
        let gap_y = if y < inner.top {
            inner.top - y
        } else if y >= inner.bottom {
            y - (inner.bottom - 1.)
        } else {
            f32::MAX
        };
        let dark = if bevel {
            smooth(
                0.,
                1.,
                1. - (gap_x.min(gap_y) / (f.border as f32 * 0.4)).clamp(0., 1.),
            ) * 63.75
        } else {
            0.
        };
        let [r, g, b] = std::array::from_fn(|i| {
            byte(f32::from(byte(lerp(stone[i] as f32, vein[i] as f32, profile))) - dark)
        });
        [r, g, b, 255]
    })?;
    f.photo(&mut canvas, source)?;
    canvas.rectangle(f.inner().inflate(0.75), 0., stroke(shade(vein, -0.30), 1.5))?;
    canvas.into_bitmap()
}

// 도자기 타일을 세계 격자에 배치하고 줄눈·끝 음영·미세 노이즈를 적용합니다.
pub(super) fn mosaic(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let f = Frame::new(source, integer(args, "border_size", 48).clamp(12, 300));
    let tile = number(args, "tile_size", 14.).clamp(4., 60.);
    let grout = number(args, "grout_width", 2.).clamp(0.5, 8.);
    let half = grout * 0.5;
    let variety = percent(args, "color_variety", 70.);
    let saturation = number(args, "saturation", 85.).clamp(0., 100.);
    let color = argb(args, "grout_color", 0xffd2_cdc3);
    let mut canvas = f.texture(graphics, cancel, |x, y, _| {
        let u = (x as f32) % tile;
        let v = (y as f32) % tile;
        if u < half || v < half || u > tile - half || v > tile - half {
            return rgba(color);
        }
        let col = (x as f32 / tile).floor() as i32;
        let row = (y as f32 / tile).floor() as i32;
        let hue = hash(col, row, 5923) * 360. * variety;
        let brightness = 55. + hash(col ^ 0x55, row ^ 0xaa, 5923 ^ 0x17) * 40.;
        let edge = (u - half)
            .min(tile - half - u)
            .min((v - half).min(tile - half - v));
        let bevel = smooth(tile * 0.15, 0., edge) * 0.2;
        let noise = (hash(x, y, 5923 ^ 0x99) - 0.5) * 0.06;
        rgba(shade(hsv(hue, saturation, brightness), noise - bevel))
    })?;
    f.photo(&mut canvas, source)?;
    canvas.aliased_rect(f.inner().inflate(half), color, grout)?;
    canvas.into_bitmap()
}

// 액자 바깥 둘레의 진행 위치에 맞춰 무지개와 밝기 감쇠를 생성합니다.
pub(super) fn rainbow(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let f = Frame::new(source, integer(args, "border_size", 24).clamp(2, 300));
    let saturation = number(args, "saturation", 100.).clamp(0., 100.);
    let brightness = number(args, "brightness", 95.).clamp(0., 100.);
    let hue_shift = number(args, "hue_offset", 0.) % 360.;
    let glow = percent(args, "glow_strength", 40.);
    let (w, h, b) = (f.width as f32, f.height as f32, f.border as f32);
    let total = 2. * (w + h - 4.);
    let mut canvas = f.texture(graphics, cancel, |x, y, _| {
        let (x, y) = (x as f32, y as f32);
        let (right, bottom) = (w - 1. - x, h - 1. - y);
        let nearest = x.min(y).min(right.min(bottom));
        let distance = if nearest == y {
            x
        } else if nearest == right {
            w + y
        } else if nearest == bottom {
            w + h + right
        } else {
            w + h + w - 1. + bottom
        };
        let hue = (distance / total * 360. + hue_shift) % 360.;
        let dx = x - x.clamp(b, w - b - 1.);
        let dy = y - y.clamp(b, h - b - 1.);
        let cross = (dx.hypot(dy) / b).clamp(0., 1.);
        hsv(
            hue,
            saturation,
            brightness * (1. - smooth(0.6, 1., cross) * glow * 0.5),
        )
    })?;
    f.photo(&mut canvas, source)?;
    if check(args, "inner_line") {
        canvas.rectangle(f.inner().inflate(0.75), 0., stroke(0x78ff_ffff, 1.5))?;
    }
    canvas.into_bitmap()
}

// 각 테두리 밴드에 세 가닥의 꼬인 단면과 독립적인 섬유 표면을 생성합니다.
pub(super) fn rope(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let f = Frame::new(source, integer(args, "border_size", 40).clamp(12, 200));
    let frequency = number(args, "twist_density", 50.).clamp(10., 100.) / 1000.;
    let fiber = percent(args, "fiber_detail", 55.);
    let color = rgba(argb(args, "rope_color", 0xffb4_915a));
    let background = rgba(argb(args, "bg_color", 0xff3c_2d1e));
    let half = f.border as f32 * 0.5;
    let rope = f.border as f32 * 0.42;
    let radius = rope * 0.38;
    let mut canvas = f.texture(graphics, cancel, |x, y, side| {
        let (along, across, seed) = match side {
            Side::Top => (x as f32, y as f32 - half, 8271 ^ 0x1a),
            Side::Bottom => (
                (f.width - x) as f32,
                half - (y - (f.height - f.border)) as f32,
                8271 ^ 0x2b,
            ),
            Side::Left => ((f.height - y) as f32, x as f32 - half, 8271 ^ 0x3c),
            Side::Right => (
                y as f32,
                half - (x - (f.width - f.border)) as f32,
                8271 ^ 0x4d,
            ),
        };
        let base = along * frequency * TAU;
        let distance = (0..3)
            .map(|s| (across - (base + s as f32 * TAU / 3.).sin() * rope * 0.45).abs())
            .fold(f32::MAX, f32::min);
        if distance >= radius {
            return background;
        }
        let noise =
            (hash((along * 1.5) as i32, (across * 3.) as i32, seed) * 2. - 1.) * fiber * 0.18;
        let light = (1. - (distance / radius).powi(2)) * 0.35 + base.cos() * 0.08 + noise;
        [
            byte(color[0] as f32 + light * 255.),
            byte(color[1] as f32 + light * 204.),
            byte(color[2] as f32 + light * 127.5),
            255,
        ]
    })?;
    f.photo(&mut canvas, source)?;
    canvas.into_bitmap()
}

// 성운의 다중 프랙탈과 고정 시드의 미세별, 가우시안 밝은 별을 함께 그립니다.
pub(super) fn starfield(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let f = Frame::new(source, integer(args, "border_size", 60).clamp(12, 300));
    let density = number(args, "star_density", 65.).clamp(10., 100.) / 100.;
    let nebula = percent(args, "nebula_intensity", 45.);
    let background = rgba(argb(args, "bg_color", 0xff05_0512));
    let tint = rgba(argb(args, "nebula_color", 0xff28_0a50));
    let mut canvas = f.texture(graphics, cancel, |x, y, _| {
        let (u, v) = (x as f32 * 0.012, y as f32 * 0.012);
        let a = fractal(u, v, 4, 2., 0.5, 4207);
        let b = fractal(u * 0.7 + 300., v * 0.7 + 500., 3, 2., 0.5, 4207 ^ 0x33);
        let m = ((a + 0.3) * 0.7).clamp(0., 1.) * nebula;
        let n = ((b + 0.2) * 0.5).clamp(0., 1.) * nebula * 0.5;
        let threshold = 1. - density * 0.015;
        let dot = hash(x, y, 4207 ^ 0xaa);
        let star = ((dot - threshold).max(0.) / (1. - threshold)).powi(2);
        let tint_shift = hash(x ^ 0x55, y ^ 0x33, 4207 ^ 0xbb);
        let strengths = [0.7 + tint_shift * 0.3, 0.7 + (1. - tint_shift) * 0.3, 0.9];
        let [r, g, b] = std::array::from_fn(|i| {
            byte(
                background[i] as f32
                    + tint[i] as f32 * m
                    + 255. * ([0.1, 0.15, 0.25][i] * n + strengths[i] * star),
            )
        });
        [r, g, b, 255]
    })?;
    if check(args, "bright_stars") {
        let inner = f.inner();
        for i in 0..((f.width + f.height) as f32 * 0.15 * density) as i32 {
            cancel.check()?;
            let p = Point::new(
                hash(i, 0, 4207 ^ 0xde) * f.width as f32,
                hash(0, i, 4207 ^ 0xef) * f.height as f32,
            );
            if p.x >= inner.left && p.x < inner.right && p.y >= inner.top && p.y < inner.bottom {
                continue;
            }
            let b = hash(i, i, 4207 ^ 0xf1);
            let t = hash(i ^ 0x77, i ^ 0x99, 4207 ^ 0xf2);
            let c = packed([
                byte(200. + 55. * b),
                byte(190. + 55. * b * (0.9 + t * 0.1)),
                byte(180. + 75. * b * (0.5 + t * 0.5)),
                byte(160. + 95. * b),
            ]);
            let radius = 0.8 + b * 2.5;
            canvas.draw_blurred_circle(p, radius * 2.5, alpha(c, ((c >> 24) as u8) / 2), 3.)?;
            canvas.draw_blend_circle(p, radius, c, 3)?;
        }
    }
    f.photo(&mut canvas, source)?;
    canvas.into_bitmap()
}

// 수채 가장자리의 침투 길이와 종이 섬유를 원본 색·알파와 함께 계산합니다.
pub(super) fn watercolor(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let border = integer(args, "border_size", 60).clamp(10, 300);
    let f = Frame::new(source, border);
    let rough = percent(args, "edge_roughness", 65.);
    let bleed = (border as f32 * percent(args, "bleed_amount", 40.) * 0.5) as i32;
    let opacity = number(args, "opacity", 90.).clamp(10., 100.) / 100.;
    let paper = rgba(argb(args, "wash_color", 0xffb9_a082));
    let mut bytes = zeroes(size(f.width as u32, f.height as u32)?)?;
    for (y, row) in bytes.chunks_exact_mut(f.width as usize * 4).enumerate() {
        cancel.check()?;
        let y = y as i32;
        for (x, pixel) in row.chunks_exact_mut(4).enumerate() {
            let x = x as i32;
            let (u, v) = (x - border, y - border);
            let distance = (border - x + bleed)
                .max(border - y + bleed)
                .max(x - (border + f.source_width - 1 - bleed))
                .max(y - (border + f.source_height - 1 - bleed));
            if distance <= 0 {
                let i = ((v * f.source_width + u) * 4) as usize;
                pixel.copy_from_slice(&source.bytes[i..i + 4]);
                continue;
            }
            let cross = (distance as f32 / (border + bleed) as f32).clamp(0., 1.);
            let noise = fractal(x as f32 * 0.015, y as f32 * 0.015, 4, 2., 0.55, 37);
            let transition = (cross + rough * (noise * 2. - 1.) * 0.35).clamp(0., 1.);
            let fibers = fractal(x as f32 * 0.04, y as f32 * 0.04, 3, 2., 0.40, 99);
            let wash =
                (smooth(0., 0.7, transition) * opacity * (0.85 + fibers * 0.3)).clamp(0., 1.);
            let in_photo = (0..f.source_width).contains(&u) && (0..f.source_height).contains(&v);
            let result = if wash < 0.999 && in_photo {
                let photo = color_at(source, u, v);
                let shade = (fibers * 0.10 - 0.05) * 255.;
                let [r, g, b] = std::array::from_fn(|i| {
                    byte(lerp(photo[i] as f32, paper[i] as f32 + shade, wash))
                });
                [r, g, b, byte(photo[3] as f32 * (1. - wash) + wash * 255.)]
            } else {
                let shade = (fibers * 0.12 - 0.06) * 255.;
                [
                    byte(paper[0] as f32 + shade),
                    byte(paper[1] as f32 + shade),
                    byte(paper[2] as f32 + shade),
                    if wash >= 0.999 {
                        255
                    } else {
                        byte(wash * 255.)
                    },
                ]
            };
            write_rgba(pixel, result);
        }
    }
    Bitmap::new(f.width as u32, f.height as u32, bytes)
}

// 네 판재의 독립적인 나뭇결·베벨·45도 맞댄 이음매를 원본식으로 계산합니다.
pub(super) fn wood(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let f = Frame::new(source, integer(args, "frame_width", 48).clamp(2, 300));
    let grain_strength = percent(args, "grain_strength", 60.);
    let bevel = percent(args, "bevel_strength", 65.);
    let color = rgba(argb(args, "wood_color", 0xff8b_5e3c));
    let b = f.border as f32;
    let mut canvas = f.texture(graphics, cancel, |x, y, side| {
        let (ix, iy) = (x, y);
        let (x, y, w, h) = (x as f32, y as f32, f.width as f32, f.height as f32);
        let (along, across, outer, inner, seed, lighting) = match side {
            Side::Top => (x, y, y, b - 1. - y, 1649 ^ 0x1c3, [0.24, -0.28, 0.12]),
            Side::Bottom => (
                x,
                y - (h - b),
                h - 1. - y,
                y - (h - b),
                1649 ^ 0x29b,
                [-0.26, 0.10, -0.12],
            ),
            Side::Left => (y, x, x, b - 1. - x, 1649 ^ 0x35f, [0.18, -0.22, 0.10]),
            Side::Right => (
                y,
                x - (w - b),
                w - 1. - x,
                x - (w - b),
                1649 ^ 0x41d,
                [-0.20, 0.08, -0.08],
            ),
        };
        let noise = |sx: f32, sy: f32, key: i32| {
            hash((along * sx) as i32, (across * sy) as i32, seed ^ key) * 2. - 1.
        };
        let coarse = noise(0.20, 0.08, 0);
        let medium = noise(0.55, 0.16, 0x57);
        let fine = noise(1.30, 0.42, 0xa1);
        let wave1 = (along * 0.075 + coarse * 5.6 + across * 0.028).sin();
        let wave2 = (along * 0.19 - medium * 3.1 + across * 0.012).sin();
        let ridge = wave1.signum() * wave1.abs().powf(1.75);
        let grain = (ridge * 0.20
            + wave2 * 0.08
            + fine * 0.12
            + (across * 0.55 + coarse * 2.2).sin() * 0.04)
            * grain_strength;
        let span = (b * (0.16 + 0.10 * bevel)).max(2.);
        let shade_outer = (1. - smooth(0., span, outer)) * lighting[0];
        let shade_inner = (1. - smooth(0., span, inner)) * lighting[1];
        let slope = (0.5 - across / (b - 1.).max(1.)) * lighting[2];
        let shade = (hash(seed, f.border, 1649) * 2. - 1.) * 0.06
            + (shade_outer + shade_inner + slope) * bevel
            - miter(f, ix, iy);
        [
            byte(color[0] as f32 * (1. + grain + shade + 0.03)),
            byte(color[1] as f32 * (1. + grain * 0.82 + shade)),
            byte(color[2] as f32 * (1. + grain * 0.48 + shade - 0.03)),
            255,
        ]
    })?;
    f.photo(&mut canvas, source)?;
    canvas.into_bitmap()
}

// 네 모서리에서 원래 맞댄 판재 이음새 거리만큼 그림자를 감산합니다.
fn miter(f: Frame, x: i32, y: i32) -> f32 {
    let (x, y) = (x.min(f.width - 1 - x), y.min(f.height - 1 - y));
    if x >= f.border || y >= f.border {
        return 0.;
    }
    let diagonal = ((x + y) - (f.border - 1)).abs() as f32;
    (1. - smooth(0., (f.border as f32 * 0.08).max(1.5), diagonal)) * 0.10
}

// 투명도를 보존한 채 절차적 패널의 RGB 밝기를 이동합니다.
fn shade([r, g, b, a]: Rgba, amount: f32) -> u32 {
    packed([
        byte(r as f32 + amount * 255.),
        byte(g as f32 + amount * 255.),
        byte(b as f32 + amount * 255.),
        a,
    ])
}
