// ShareX.ImageEditor, Copyright (c) 2007–2026 ShareX Team.
// GPL-2.0-or-later 원본 Filters 효과에서 옮겼습니다. 원본과 고지는 third_party/sharex-image-editor에 있습니다.
use super::{map, premul};
use crate::{
    image::{
        input::unpremul,
        skia::{Bitmap, Graphics, Point, Rect, Style, Surface, zeroes},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

type Color = [u8; 4];

// 원본 카탈로그 ID마다 해당 효과의 실제 계산을 선택합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    id: &str,
    args: &Value,
    token: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    Some(match id {
        "add_noise" => add_noise(source, args, token),
        "anaglyph_3d" => anaglyph(source, args, token),
        "block_glitch" => block_glitch(source, args, token),
        "blur" => blur(graphics, source, n(args, "radius", 10.), token),
        "color_depth" => depth(source, args, token),
        "color_splash" => splash(source, args, token),
        "convolution_matrix" | "edge_detect" | "emboss" => {
            convolution(graphics, source, id, args, token)
        }
        "diamond_pixelate" | "hexagonal_pixelate" => {
            tessellate(graphics, source, id == "hexagonal_pixelate", args, token)
        }
        "dream_glow" => dream(graphics, source, args, token),
        "film_grain" => grain(source, args, token),
        "frosted_glass" => frost(source, args, token),
        "gaussian_blur" => blur(graphics, source, n(args, "radius", 15.) / 3., token),
        "ghost_trail" => trail(graphics, source, args, token),
        "glitch_shift" => bands(source, args, token),
        "glow" => glow(graphics, source, args, token),
        "heat_map" => heat(source, token),
        "light_leak" => leak(graphics, source, args, token),
        "chromatic_aberration" => chromatic(source, args, token),
        "crt" => crt(source, args, token),
        "cyanotype" => cyanotype(source, args, token),
        "double_exposure" => double(graphics, source, args, token),
        "disposable_camera" => disposable(graphics, source, args, token),
        "edge_feather" => feather(graphics, source, args, token),
        "crosshatch" => crosshatch(source, args, token),
        "dot_matrix" => dots(graphics, source, args, token),
        "color_halftone" => color_halftone(graphics, source, args, token),
        "engraving" => engraving(graphics, source, args, token),
        "etched_glass" => etched(source, args, token),

        "anamorphic_lens_flare" => anamorphic(source, args, token),
        "anime_speed_lines" => anime(source, args, token),
        "blueprint_drawing" => blueprint(source, args, token),
        "chalk_drawing" => chalk(source, args, token),
        "datamosh_smear" => datamosh(source, args, token),

        "crystalize_shards" => shards(source, args, token),
        "crystal_prism" => prism(source, args, token),
        "frosted_glass_ice_edges" => ice_glass(source, args, token),
        "heat_haze_refraction" => heat_haze(graphics, source, args, token),
        "lens_blur" => lens(source, args, token),
        "liquid_glass" => liquid_glass(source, args, token),

        "bloom" | "halation" => bloom(graphics, source, args, id == "halation", token),
        "cartoon_sticker_cutout" => cartoon(source, args, token),
        "gradient_fade_border" => gradient_border(graphics, source, args, token),
        "brick_wall_border" => brick(graphics, source, args, token),
        "film_strip_frame" => film_strip(graphics, source, args, token),
        "inner_shadow" => inner_shadow(graphics, source, args, token),

        "infrared_false_color" => infrared(graphics, source, args, token),
        "halftone" => halftone(source, args, token),
        "hologram_scan" => hologram(source, args, token),
        "holographic_foil_shimmer" => foil(source, args, token),
        "bevel" => bevel(source, args, token),
        "claymation_texture" => clay(source, args, token),

        "ascii_art" => ascii(graphics, source, args, token),
        "dithering" => dithering(source, args, token),
        "embroidery" => embroidery(graphics, source, args, token),
        "glare" => glare(graphics, source, args, token),
        "jpeg_artifact" => jpeg_artifact(source, args, token),

        "clouds" => clouds(source, args, token),
        "ink_splatter_drips" | "blood_splash" => {
            splash_overlay(source, args, id == "blood_splash", token)
        }

        "art_deco_border" => art_deco(graphics, source, args, token),
        "celtic_knot_border" => celtic(graphics, source, args, token),
        "chain_link_border" => chain(graphics, source, args, token),

        "chrome_metallic_border" => chrome(graphics, source, args, token),
        "frost_ice_border" => frost_border(graphics, source, args, token),
        "lava_molten_border" => lava(graphics, source, args, token),

        "circuit_board_border" => circuit(graphics, source, args, token),
        "crimson_border" => crimson(graphics, source, args, token),
        "golden_border" => golden(graphics, source, args, token),

        _ => return None,
    })
}

// 카탈로그 정규화 이후 부동 및 정수 매개변수를 읽습니다.
fn n(args: &Value, key: &str, default: f32) -> f32 {
    args[key].as_f64().map_or(default, |value| value as f32)
}

// 원본의 픽셀 수·선택 열거형을 정수로 얻습니다.
fn i(args: &Value, key: &str, default: i32) -> i32 {
    n(args, key, default as f32) as i32
}

// 카탈로그 불리언이 빠진 경우 기존 기본값을 유지합니다.
fn b(args: &Value, key: &str, default: bool) -> bool {
    args[key].as_bool().unwrap_or(default)
}

// 스키아 채널 순서에 맞는 색상 값을 읽습니다.
fn argb(args: &Value, key: &str, value: u32) -> u32 {
    let Some(s) = args[key].as_str() else {
        return value;
    };
    let text = s.trim_start_matches('#');
    u32::from_str_radix(text, 16)
        .ok()
        .filter(|_| matches!(text.len(), 6 | 8))
        .map_or(value, |argb| {
            if text.len() == 6 {
                argb | 0xff00_0000
            } else {
                argb
            }
        })
}

// Skia 원본 미리 곱한 알파에서 개별 RGBA 값을 읽습니다.
fn rgba(bytes: &[u8]) -> Color {
    let a = bytes[3];
    [
        unpremul(bytes[2], a),
        unpremul(bytes[1], a),
        unpremul(bytes[0], a),
        a,
    ]
}

// 경계 바깥 표본은 기존 필터 보조기의 방식대로 가장 가까운 픽셀에 고정합니다.
fn get(source: &Bitmap, x: i32, y: i32) -> Color {
    let x = x.clamp(0, source.width as i32 - 1) as usize;
    let y = y.clamp(0, source.height as i32 - 1) as usize;
    rgba(&source.bytes[(y * source.width as usize + x) * 4..][..4])
}

// 기존 채널 이동 효과의 두 축 선형 표본을 가져옵니다.
fn sample(source: &Bitmap, x: f32, y: f32) -> Color {
    let px = x.floor() as i32;
    let py = y.floor() as i32;
    let t = x - px as f32;
    let u = y - py as f32;
    let [a, b, c, d] = [
        get(source, px, py),
        get(source, px + 1, py),
        get(source, px, py + 1),
        get(source, px + 1, py + 1),
    ];
    std::array::from_fn(|i| {
        byte(lerp(
            lerp(a[i] as f32, b[i] as f32, t),
            lerp(c[i] as f32, d[i] as f32, t),
            u,
        ))
    })
}

// 색상 표본은 출력에 게시하기 전에 원본 미리 곱한 알파 형식으로 변환합니다.
fn put(bytes: &mut [u8], width: usize, x: usize, y: usize, color: Color) {
    let a = color[3];
    let pixel = &mut bytes[(y * width + x) * 4..][..4];
    pixel.copy_from_slice(&[
        premul(color[2], a),
        premul(color[1], a),
        premul(color[0], a),
        a,
    ]);
}

// 원본 필터의 보간 함수와 부호·범위를 유지합니다.
fn lerp(a: f32, b: f32, t: f32) -> f32 {
    a + (b - a) * t
}

// 유효한 8비트 채널로 포화시킵니다.
fn byte(value: f32) -> u8 {
    value.clamp(0., 255.).round_ties_even() as u8
}

// 원본 앱의 RGB 휘도를 계산합니다.
fn luminance(color: Color) -> f32 {
    (0.2126 * color[0] as f32 + 0.7152 * color[1] as f32 + 0.0722 * color[2] as f32) / 255.
}

// 좌표 사각형을 동일 픽셀 경계로 스키아에 넘깁니다.
fn circle(point: Point, radius: f32) -> Rect {
    Rect::new(
        point.x - radius,
        point.y - radius,
        point.x + radius,
        point.y + radius,
    )
}

// 지정된 원본 시드로 만든 절차적 픽셀 값은 효과 재호출에도 안정적으로 유지합니다.
fn hash(mut value: u32) -> u32 {
    value ^= value >> 16;
    value = value.wrapping_mul(0x7feb352d);
    value ^= value >> 15;
    value = value.wrapping_mul(0x846ca68b);
    value ^ (value >> 16)
}

// 고정 시드로 RGB 채널 각각에 다른 양의 잡음을 추가합니다.
fn add_noise(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let amplitude = (n(args, "amount", 8.).clamp(0., 100.) * 1.27).round_ties_even() as i32;
    if amplitude == 0 {
        return Ok(source.clone());
    }
    let initial = 1337u32.wrapping_mul(747796405);
    map(source, token, |mut pixel, x, y| {
        let red = hash((y * source.width + x) ^ initial);
        let green = hash(red ^ 0x9e3779b9);
        let blue = hash(green ^ 0x85ebca6b);
        for (channel, value) in pixel[..3].iter_mut().zip([red, green, blue]) {
            let noise = ((value & 255) as i32 - 128) * amplitude / 128;
            *channel = (i32::from(*channel) + noise).clamp(0, 255) as u8;
        }
        pixel
    })
}

// 두 평면을 이동해 적·청록, 황·청색 또는 녹·자홍 입체 채널을 만듭니다.
fn anaglyph(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let dx = n(args, "separation_x", 10.) * 0.5;
    let dy = n(args, "separation_y", 0.) * 0.5;
    if dx == 0. && dy == 0. {
        return Ok(source.clone());
    }
    let strength = (n(args, "ghost_reduction", 45.) / 100.).clamp(0., 1.);
    let kind = i(args, "mode", 0);
    map(source, token, |_, x, y| {
        let x = x as f32;
        let y = y as f32;
        let left = sample(source, x - dx, y - dy);
        let right = sample(source, x + dx, y + dy);
        let left_y = luminance(left) * 255.;
        let right_y = luminance(right) * 255.;
        let blend_left =
            |channel: usize, amount| byte(lerp(left[channel] as f32, left_y, strength * amount));
        let blend_right =
            |channel: usize, amount| byte(lerp(right[channel] as f32, right_y, strength * amount));
        let color = match kind {
            1 => [blend_left(0, 0.85), blend_left(1, 0.5), blend_right(2, 1.)],
            2 => [
                blend_right(0, 0.85),
                blend_left(1, 1.),
                blend_right(2, 0.85),
            ],
            _ => [blend_left(0, 1.), blend_right(1, 0.9), blend_right(2, 1.)],
        };
        [
            color[0],
            color[1],
            color[2],
            ((u16::from(left[3]) + u16::from(right[3])) / 2) as u8,
        ]
    })
}

// 한 채널당 선택한 비트 수의 대표 색으로 근사합니다.
fn depth(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let bits = i(args, "bitsPerChannel", 4).clamp(1, 8);
    if bits == 8 {
        return Ok(source.clone());
    }
    let interval = 255.0_f64 / ((1 << bits) - 1) as f64;
    map(source, token, |mut color, _, _| {
        for channel in &mut color[..3] {
            *channel =
                ((*channel as f64 / interval).round_ties_even() * interval).round_ties_even() as u8;
        }
        color
    })
}

// 현재 색의 채도와 원 위의 색상 차이로 보존할 픽셀을 선택합니다.
fn splash(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let target = n(args, "hue", 0.);
    let tolerance = n(args, "tolerance", 30.);
    map(source, token, |color, _, _| {
        let [r, g, b, a] = color;
        let [r, g, b] = [r as f32 / 255., g as f32 / 255., b as f32 / 255.];
        let max = r.max(g).max(b);
        let min = r.min(g).min(b);
        let delta = max - min;
        let lum = (max + min) * 0.5;
        if delta > 0. {
            let base = if max == r {
                ((g - b) / delta).rem_euclid(6.)
            } else if max == g {
                (b - r) / delta + 2.
            } else {
                (r - g) / delta + 4.
            };
            let d = (base * 60. - target).abs();
            let sat = delta / (1. - (2. * lum - 1.).abs());
            if d.min(360. - d) <= tolerance && sat > 0.05 {
                return color;
            }
        }
        let gray = (luminance(color) * 255.) as u8;
        [gray, gray, gray, a]
    })
}

// 원본 3×3 스키아 커널로 윤곽·엠보싱 또는 사용자 행렬을 적용합니다.
fn convolution(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    id: &str,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let (kernel, gain, bias) = match id {
        "edge_detect" => ([-1., -1., -1., 0., 0., 0., 1., 1., 1.], 1., 127.),
        "emboss" => ([-1., 0., -1., 0., 4., 0., -1., 0., -1.], 1., 127.),
        _ => {
            let keys = [
                "x0y0", "x1y0", "x2y0", "x0y1", "x1y1", "x2y1", "x0y2", "x1y2", "x2y2",
            ];
            (
                std::array::from_fn(|index| n(args, keys[index], if index == 4 { 1. } else { 0. })),
                1. / n(args, "factor", 1.).max(0.01),
                n(args, "offset", 0.),
            )
        }
    };
    token.check()?;
    let output = Surface::convolution(graphics, source, &kernel, gain, bias)?;
    token.check()?;
    Ok(output)
}

// 고정 시드를 쓴 원본 .NET 난수의 56칸 감산 생성기를 호환합니다.
pub(super) struct Seeded {
    state: [i32; 56],
    left: usize,
    right: usize,
}
impl Seeded {
    // 같은 원본 시드로 정수 필터의 픽셀 배치를 재현합니다.
    pub(super) fn new(seed: i32) -> Self {
        let mut state = [0i32; 56];
        let mut prev = 161803398 - seed.saturating_abs();
        let mut next = 1;
        state[55] = prev;
        let mut at = 0;
        for _ in 1..55 {
            at = (at + 21) % 55;
            state[at] = next;
            next = prev.wrapping_sub(next);
            if next < 0 {
                next += i32::MAX;
            }
            prev = state[at];
        }
        for _ in 0..4 {
            for i in 1..56 {
                state[i] = state[i].wrapping_sub(state[1 + (i + 30) % 55]);
                if state[i] < 0 {
                    state[i] += i32::MAX;
                }
            }
        }
        Self {
            state,
            left: 0,
            right: 21,
        }
    }

    // 레거시 범위 변경 없이 [0,1)의 난수를 만듭니다.
    pub(super) fn unit(&mut self) -> f64 {
        self.left = self.left % 55 + 1;
        self.right = self.right % 55 + 1;
        let mut value = self.state[self.left] - self.state[self.right];
        if value == i32::MAX {
            value -= 1;
        }
        if value < 0 {
            value += i32::MAX;
        }
        self.state[self.left] = value;
        value as f64 / i32::MAX as f64
    }

    // 이전 난수 스트림과 같은 소비 순서로 한 픽셀 범위를 선택합니다.
    pub(super) fn next(&mut self, min: i32, max: i32) -> i32 {
        (self.unit() * f64::from(max - min)) as i32 + min
    }
}

// 필름 입자의 채널별 또는 흑백 잡음을 원본 시드로 얹습니다.
fn grain(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let mut random = Seeded::new(42);
    let size = (n(args, "amount", 30.) * 2.55) as i32;
    let mono = b(args, "monochrome", true);
    map(source, token, |mut color, _, _| {
        let noise = random.next(-size, size + 1);
        for (index, channel) in color[..3].iter_mut().enumerate() {
            let amount = if mono || index == 0 {
                noise
            } else {
                random.next(-size, size + 1)
            };
            *channel = (i32::from(*channel) + amount).clamp(0, 255) as u8;
        }
        color
    })
}

// 고정 반경의 임의 인접 픽셀을 선택해 서리 유리의 표본을 구성합니다.
fn frost(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let radius = i(args, "radius", 5).max(1);
    let mut random = Seeded::new(42);
    map(source, token, |_, x, y| {
        let sx = x as i32 + random.next(-radius, radius + 1);
        let sy = y as i32 + random.next(-radius, radius + 1);
        get(source, sx, sy)
    })
}

// 원본 휘도의 구간별 가색 표시를 생성합니다.
fn heat(source: &Bitmap, token: &Cancellation) -> HostResult<Bitmap> {
    map(source, token, |color, _, _| {
        let lum = luminance(color);
        let step = (lum * 5.) as usize;
        let t = (lum * 5. - step.min(4) as f32).clamp(0., 1.);
        let u = (t * 255.) as u8;
        let v = ((1. - t) * 255.) as u8;
        let rgb = match step {
            0 => [0, 0, u],
            1 => [0, u, 255],
            2 => [0, 255, v],
            3 => [u, 255, 0],
            _ => [255, v, u],
        };
        [rgb[0], rgb[1], rgb[2], color[3]]
    })
}

// 가장자리 픽셀과 기존 표준 편차로 원본과 같은 크기의 스키아 흐림을 적용합니다.
pub(super) fn blur(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    sigma: f32,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    if sigma <= 0. {
        return Ok(source.clone());
    }
    Surface::blur_with_edge(graphics, source, sigma, true, token)
}

// 흐린 복제본은 원본의 스크린 합성 방식으로 섞습니다.
fn dream(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let alpha = (n(args, "opacity", 50.).clamp(0., 100.) * 2.55) as u8;
    let radius = n(args, "radius", 15.);
    if alpha == 0 || radius <= 0. {
        return Ok(source.clone());
    }
    let filtered = Surface::blur_with_edge(graphics, source, radius, false, token)?;
    let mut canvas = Surface::bgra(
        graphics.clone(),
        source.width,
        source.height,
        Some(&source.bytes),
    )?;
    canvas.draw_blend_image(&filtered, filtered.bounds(), source.bounds(), alpha, 4, 14)?;
    canvas.into_bitmap()
}

// 여러 반투명 사본을 먼 위치부터 그린 뒤 원본을 덮습니다.
fn trail(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let copies = i(args, "copies", 3).max(1);
    let dx = n(args, "offset_x", 15.);
    let dy = n(args, "offset_y", 5.);
    let base = 1. - (n(args, "fade", 50.) / 100.).clamp(0.1, 0.9);
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    for index in (1..=copies).rev() {
        token.check()?;
        canvas.image(
            source,
            source.bounds(),
            source.bounds().offset(dx * index as f32, dy * index as f32),
            (255. * base.powi(index)) as u8,
        )?;
    }
    canvas.image(source, source.bounds(), source.bounds(), 255)?;
    canvas.into_bitmap()
}

// 폭·높이 및 상하 인접 행을 유지하면서 지정된 가로 띠를 이동합니다.
fn bands(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let intensity = i(args, "intensity", 30).max(0);
    if intensity == 0 {
        return Ok(source.clone());
    }
    let width = source.width as i32;
    let height = source.height as i32;
    let mut pixels = source.bytes.as_ref().clone();
    let mut random = Seeded::new(42);
    let max = width * intensity / 100;
    let count = i(args, "bands", 12).max(2);
    for _ in 0..count {
        let start = random.next(0, height);
        let span = random.next(2, (height / count).max(3));
        let shift = random.next(-max, max + 1);
        for y in start..(start + span).min(height) {
            token.check()?;
            let stride = width as usize * 4;
            let offset = y as usize * stride;
            for x in 0..width {
                let from = x - shift;
                let at = offset + x as usize * 4;
                if (0..width).contains(&from) {
                    let from = offset + from as usize * 4;
                    pixels[at..at + 4].copy_from_slice(&source.bytes[from..from + 4]);
                } else {
                    pixels[at..at + 4].copy_from_slice(&[0, 0, 0, 255]);
                }
            }
        }
    }
    Bitmap::new(source.width, source.height, pixels)
}

// 선택 영역마다 원본 위치와 채널을 다른 양으로 이동하고 잡음을 섞습니다.
fn block_glitch(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let width = source.width as i32;
    let height = source.height as i32;
    let count = i(args, "block_count", 36).clamp(1, 240);
    let min_w = i(args, "min_block_width", 24).clamp(4, 400);
    let max_w = i(args, "max_block_width", 200).clamp(min_w, 900);
    let min_h = i(args, "min_block_height", 6).clamp(2, 200);
    let max_h = i(args, "max_block_height", 50).clamp(min_h, 500);
    let max_shift = i(args, "max_displacement", 50).clamp(0, 500);
    let channel = i(args, "channel_shift", 4).clamp(0, 64);
    let noise = n(args, "noise_amount", 10.).clamp(0., 100.) / 100. * 48.;
    let mut pixels = source.bytes.as_ref().clone();
    let mut random = Seeded::new(1945);
    for _ in 0..count {
        let sw = random.next(min_w, max_w + 1);
        let sh = random.next(min_h, max_h + 1);
        let sx = random.next(0, (width - 1).max(1));
        let sy = random.next(0, (height - 1).max(1));
        let dx = random.next(-max_shift, max_shift + 1);
        let dy = random.next(-(max_shift / 6).max(1), (max_shift / 6 + 1).max(2));
        let red = random.next(-channel, channel + 1);
        let blue = random.next(-channel, channel + 1);
        for y in sy..(sy + sh).min(height) {
            token.check()?;
            for x in sx..(sx + sw).min(width) {
                let bx = (x + dx).clamp(0, width - 1);
                let by = (y + dy).clamp(0, height - 1);
                let main = get(source, bx, by);
                let mut rgb = [
                    get(source, bx + red, by)[0],
                    main[1],
                    get(source, bx - blue, by)[2],
                    main[3],
                ];
                if noise > 0. {
                    for ch in &mut rgb[..3] {
                        *ch = byte(*ch as f32 + (random.unit() as f32 * 2. - 1.) * noise);
                    }
                }
                put(&mut pixels, width as usize, x as usize, y as usize, rgb);
            }
        }
    }
    Bitmap::new(source.width, source.height, pixels)
}

// 마름모와 육각형 표본 중심에 원본 픽셀을 배치합니다.
fn tessellate(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    hex: bool,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let size = i(args, "size", 16).max(4);
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    if hex {
        let h = size as f32 * 3.0f32.sqrt();
        let w = size as f32 * 2.;
        for row in -1..((source.height as f32 + h) / (h / 2.)).ceil() as i32 {
            token.check()?;
            let y = row as f32 * h / 2.;
            let offset = if row % 2 == 0 { 0. } else { size as f32 * 1.5 };
            for column in -1..((source.width as f32 + w) / (w * 0.75)).ceil() as i32 {
                let x = column as f32 * size as f32 * 3. + offset;
                let points: [Point; 6] = std::array::from_fn(|index| {
                    let theta =
                        index as f32 * std::f32::consts::FRAC_PI_3 - std::f32::consts::FRAC_PI_6;
                    Point::new(x + size as f32 * theta.cos(), y + size as f32 * theta.sin())
                });
                let [r, g, b, a] = get(source, x as i32, y as i32);
                canvas.draw_aliased_polygon(&points, u32::from_le_bytes([b, g, r, a]))?;
            }
        }
    } else {
        let half = size / 2;
        for y in (0..source.height as i32 + size).step_by(half as usize) {
            token.check()?;
            let offset = if (y / half) % 2 == 0 { 0 } else { half };
            for x in (0..source.width as i32 + size).step_by(size as usize) {
                let x = x + offset;
                let points = [
                    Point::new(x as f32, (y - half) as f32),
                    Point::new((x + half) as f32, y as f32),
                    Point::new(x as f32, (y + half) as f32),
                    Point::new((x - half) as f32, y as f32),
                ];
                let [r, g, b, a] = get(source, x, y);
                canvas.draw_aliased_polygon(&points, u32::from_le_bytes([b, g, r, a]))?;
            }
        }
    }
    canvas.into_bitmap()
}

// 외곽 광채의 크기·색·이동 및 자동 확장을 원본 규칙으로 적용합니다.
fn glow(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let size = i(args, "size", 20).max(1);
    let dx = i(args, "offset_x", 0);
    let dy = i(args, "offset_y", 0);
    let resized = b(args, "auto_resize", true);
    let left = if resized { size + (-dx).max(0) } else { 0 };
    let top = if resized { size + (-dy).max(0) } else { 0 };
    let right = if resized { size + dx.max(0) } else { 0 };
    let bottom = if resized { size + dy.max(0) } else { 0 };
    let width = source.width + (left + right) as u32;
    let height = source.height + (top + bottom) as u32;
    let color = argb(args, "color", 0xffff_ffff) & 0xff_ffff
        | (((n(args, "strength", 80.).clamp(0., 100.) * 2.55) as u32) << 24);
    let mut base = Surface::bgra(graphics.clone(), width, height, None)?;
    base.draw_color_blur(
        source,
        source
            .bounds()
            .offset((left + dx) as f32, (top + dy) as f32),
        color,
        size as f32,
    )?;
    token.check()?;
    base.image(
        source,
        source.bounds(),
        source.bounds().offset(left as f32, top as f32),
        255,
    )?;
    base.into_bitmap()
}

// 스크린 합성된 원형 빛샘을 원래 여섯 위치 중 하나에 그립니다.
fn leak(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let alpha = (n(args, "intensity", 50.).clamp(0., 100.) * 2.55) as u32;
    if alpha == 0 {
        return Ok(source.clone());
    }
    let w = source.width as f32;
    let h = source.height as f32;
    let center = match i(args, "position", 1) {
        0 => Point::new(0., 0.),
        2 => Point::new(0., h),
        3 => Point::new(w, h),
        4 => Point::new(0., h / 2.),
        5 => Point::new(w, h / 2.),
        _ => Point::new(w, 0.),
    };
    let color = (argb(args, "color", 0xffff_a032) & 0xff_ffff) | alpha << 24;
    let mut canvas = Surface::bgra(
        graphics.clone(),
        source.width,
        source.height,
        Some(&source.bytes),
    )?;
    token.check()?;
    canvas.draw_radial(
        source.bounds(),
        center,
        w.hypot(h) * 0.8,
        &[color, 0],
        &[0., 1.],
        14,
    )?;
    canvas.into_bitmap()
}

// 원본 좌표에 고정된 24비트 절차적 난수를 계산합니다.
fn random_xy(x: i32, y: i32, seed: i32) -> f32 {
    let mut hash = 2166136261u32;
    for value in [x, y, seed] {
        hash = (hash ^ value as u32).wrapping_mul(16777619);
    }
    hash ^= hash >> 13;
    hash = hash.wrapping_mul(1274126177);
    hash ^= hash >> 16;
    (hash & 0xff_ffff) as f32 / 16_777_215.
}

// 모서리에서 부드럽게 이어지는 세제곱 스텝을 계산합니다.
fn smooth(from: f32, to: f32, value: f32) -> f32 {
    if (to - from).abs() < 0.000001 {
        return f32::from(u8::from(value >= to));
    }
    let t = ((value - from) / (to - from)).clamp(0., 1.);
    t * t * (3. - 2. * t)
}

// 이차원 격자 난수의 좌우·상하 값에 5차 페이드 곡선을 적용합니다.
fn noise(x: f32, y: f32, seed: i32) -> f32 {
    let xx = x.floor() as i32;
    let yy = y.floor() as i32;
    let fade = |t: f32| t * t * t * (t * (t * 6. - 15.) + 10.);
    let tx = fade(x - xx as f32);
    let ty = fade(y - yy as f32);
    lerp(
        lerp(random_xy(xx, yy, seed), random_xy(xx + 1, yy, seed), tx),
        lerp(
            random_xy(xx, yy + 1, seed),
            random_xy(xx + 1, yy + 1, seed),
            tx,
        ),
        ty,
    )
}

// 주파수와 가중치를 바꿔 누적한 원본 다중 옥타브 질감을 얻습니다.
fn fractal(x: f32, y: f32, octaves: usize, lacunarity: f32, gain: f32, seed: i32) -> f32 {
    let mut sum = 0.;
    let mut weight = 0.;
    let mut a = 1.;
    let mut frequency = 1.;
    for octave in 0..octaves {
        sum += noise(
            x * frequency,
            y * frequency,
            seed.wrapping_add(octave as i32 * 1619),
        ) * a;
        weight += a;
        a *= gain;
        frequency *= lacunarity;
    }
    if weight > 0. { sum / weight } else { 0. }
}

// 테두리 효과의 원형·가로세로 대각 좌표를 스케일합니다.
fn center(source: &Bitmap) -> (f32, f32) {
    (
        (source.width - 1) as f32 * 0.5,
        (source.height - 1) as f32 * 0.5,
    )
}

// 색상 또는 휘도의 기존 대비 곡선을 적용합니다.
fn contrast(value: f32, factor: f32) -> f32 {
    ((value - 0.5) * factor + 0.5).clamp(0., 1.)
}

// 복제 노출에 사용하는 스크린 합성 색 한 채널을 계산합니다.
fn screen(a: f32, b: f32) -> f32 {
    1. - (1. - a) * (1. - b)
}

// 색수차에 실제 원본의 반대 방향 적색·청색 표본을 결합합니다.
fn chromatic(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let amount = n(args, "amount", 8.).clamp(0., 40.);
    let edge = n(args, "edgeStart", 0.2).clamp(0., 0.95);
    let strength = n(args, "strength", 75.).clamp(0., 100.) / 100.;
    let (cx, cy) = center(source);
    if amount == 0. || strength == 0. {
        return Ok(source.clone());
    }
    map(source, token, |original, x, y| {
        let x = x as f32;
        let y = y as f32;
        let dx = if cx > 0. { (x - cx) / cx } else { 0. };
        let dy = if cy > 0. { (y - cy) / cy } else { 0. };
        let distance = dx.hypot(dy);
        let radial = smooth(edge, 1., distance * std::f32::consts::FRAC_1_SQRT_2);
        let mix = radial * strength;
        if mix <= 0.0001 {
            return original;
        }
        let scale = if distance > 0.0001 {
            amount * radial / distance
        } else {
            0.
        };
        let red = sample(source, x + dx * scale, y + dy * scale);
        let blue = sample(source, x - dx * scale, y - dy * scale);
        let boost =
            mix * (0.85 + 1.35 * smooth(0.01, 0.30, (luminance(red) - luminance(blue)).abs()));
        [
            byte(
                lerp(original[0] as f32, red[0] as f32, mix)
                    + (red[0] as f32 - original[0] as f32) * boost,
            ),
            byte(lerp(
                original[1] as f32,
                (red[1] as f32 + original[1] as f32 + blue[1] as f32) / 3.,
                mix * 0.06,
            )),
            byte(
                lerp(original[2] as f32, blue[2] as f32, mix)
                    + (blue[2] as f32 - original[2] as f32) * boost,
            ),
            byte(lerp(
                original[3] as f32,
                (red[3] as f32 + original[3] as f32 + blue[3] as f32) / 3.,
                mix,
            )),
        ]
    })
}

// CRT의 스캔라인, RGB 이동, 색 마스크와 잡음·비네트를 각 픽셀에 더합니다.
fn crt(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let scan = n(args, "scanlineStrength", 35.).clamp(0., 100.) / 100.;
    let shift = i(args, "rgbShift", 1).clamp(0, 8);
    let noise = (n(args, "noiseAmount", 8.).clamp(0., 100.) * 0.6).round_ties_even() as i32;
    let vignette = n(args, "vignetteStrength", 18.).clamp(0., 100.) / 100.;
    if scan == 0. && shift == 0 && noise == 0 && vignette == 0. {
        return Ok(source.clone());
    }
    let (cx, cy) = center(source);
    let seed = 1337u32.wrapping_mul(747796405);
    map(source, token, |mid, x, y| {
        let dx = (x as f32 - cx) / if cx > 0. { cx } else { 1. };
        let dy = (y as f32 - cy) / if cy > 0. { cy } else { 1. };
        let line = 1. - scan * if y.is_multiple_of(2) { 0.62 } else { 0.18 };
        let brightness = line
            * (1. - vignette * smooth(0.55, 1., dx.hypot(dy) * std::f32::consts::FRAC_1_SQRT_2));
        let mask = [[1.06, 0.97, 0.93], [0.93, 1.06, 0.97], [0.97, 0.93, 1.06]][x as usize % 3];
        let red = hash((y * source.width + x) ^ seed);
        let green = hash(red ^ 0x9e3779b9);
        let blue = hash(green ^ 0x85ebca6b);
        let pixels = [
            get(source, x as i32 + shift, y as i32)[0],
            mid[1],
            get(source, x as i32 - shift, y as i32)[2],
        ];
        let [r, g, b] = std::array::from_fn(|i| {
            let random = ((([red, green, blue][i] & 255) as i32) - 128) * noise / 128;
            byte((pixels[i] as f32 * mask[i] * brightness).round_ties_even() + random as f32)
        });
        [r, g, b, mid[3]]
    })
}

// 청사진 종이의 깊은 청색과 질감·얼룩·비네트를 원본 휘도에 대응시킵니다.
fn cyanotype(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let c = n(args, "contrast", 118.).clamp(50., 200.) / 100.;
    let paper = n(args, "paper_texture", 34.).clamp(0., 100.) / 100.;
    let stain = n(args, "stain", 28.).clamp(0., 100.) / 100.;
    let grain = n(args, "grain", 12.).clamp(0., 100.) / 100.;
    let vignette = n(args, "vignette", 20.).clamp(0., 100.) / 100.;
    let (cx, cy) = center(source);
    let maximum = cx.hypot(cy).max(1.);
    map(source, token, |pixel, xx, yy| {
        let x = xx as f32;
        let y = yy as f32;
        let ink = 1. - contrast(luminance(pixel), c);
        let (lo, hi, t) = if ink < 0.36 {
            ([241., 236., 220.], [87., 136., 170.], ink / 0.36)
        } else {
            ([87., 136., 170.], [11., 45., 92.], (ink - 0.36) / 0.64)
        };
        let paper_noise = (fractal(x * 0.022, y * 0.022, 4, 2.1, 0.55, 1842) - 0.5) * paper;
        let stain_noise = smooth(
            0.56,
            0.92,
            fractal(x * 0.006, y * 0.006, 5, 2., 0.5, 1842 ^ 901),
        ) * stain;
        let grain_noise = (random_xy(xx as i32, yy as i32, 1842 ^ 2111) * 2. - 1.) * grain * 0.08;
        let radial = (x - cx).hypot(y - cy) / maximum;
        let mask = (1. - vignette * radial.powf(1.7) * 0.24).clamp(0., 1.);
        let [r, g, b] = std::array::from_fn(|index| {
            let tone = byte(lerp(lo[index], hi[index], t)) as f32;
            byte(
                (tone
                    + 255.
                        * (paper_noise * [0.08, 0.10, 0.14][index]
                            + stain_noise * [0.06, 0.08, 0.10][index]
                            + grain_noise))
                    * mask,
            )
        });
        [r, g, b, pixel[3]]
    })
}

// 흐린 두 번째 출력의 중첩·이동·하이라이트 설정으로 이중 노출을 만듭니다.
fn double(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let strength = n(args, "blend_amount", 62.).clamp(0., 100.) / 100.;
    let radius = n(args, "ghost_blur", 8.).clamp(0., 30.);
    let light = n(args, "highlight_bias", 55.).clamp(0., 100.) / 100.;
    let c = n(args, "contrast", 112.).clamp(50., 200.) / 100.;
    let (dx, dy) = (n(args, "offset_x", 22.), n(args, "offset_y", -14.));
    if strength <= 0.0001 && radius <= 0.0001 && dx == 0. && dy == 0. {
        return Ok(source.clone());
    }
    let ghost = if radius > 0.01 {
        blur(graphics, source, radius, token)?
    } else {
        source.clone()
    };
    map(source, token, |p, x, y| {
        let q = sample(&ghost, x as f32 - dx, y as f32 - dy);
        let l = luminance(q);
        let lum = [l * (1.12 + light * 0.48), l * 0.95, l * 0.82];
        let blend = strength * (0.55 + l * 0.45);
        let [r, g, b] = std::array::from_fn(|i| {
            let a = p[i] as f32 / 255.;
            let a2 = contrast(lerp(q[i] as f32 / 255., lum[i], [0.68, 0.78, 0.84][i]), c);
            byte(lerp(a, screen(a, a2), blend * [1., 0.92, 0.88][i]) * 255.)
        });
        [r, g, b, p[3]]
    })
}

// 고정 플래시 중심, 작은 색온도 변화와 입자·비네트를 적용합니다.
fn disposable(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let percent = |key, fallback| n(args, key, fallback).clamp(0., 100.) / 100.;
    let (flash, grain, vignette, warm) = (
        percent("flash", 55.),
        percent("grain", 24.),
        percent("vignette", 34.),
        percent("warmth", 42.),
    );
    let soft = n(args, "softness", 8.).clamp(0., 24.);
    if [flash, grain, vignette, warm, soft]
        .into_iter()
        .all(|value| value <= 0.0001)
    {
        return Ok(source.clone());
    }
    let blurred = if soft > 0.01 {
        blur(graphics, source, soft, token)?
    } else {
        source.clone()
    };
    let (cx, cy) = center(source);
    let (fx, fy) = (cx * 1.12, cy * 0.88);
    let max = fx.hypot(fy).max(1.);
    let sigma = (2. * (0.22 + flash * 0.20).powi(2)).max(0.0001).recip();
    let c = 1.08 + flash * 0.16 + warm * 0.08;
    map(source, token, |p, x, y| {
        let q = get(&blurred, x as i32, y as i32);
        let dx = (x as f32 - fx) / (source.width - 1).max(1) as f32;
        let dy = (y as f32 - fy) / (source.height - 1).max(1) as f32;
        let mask = flash * (-(dx * dx + dy * dy) * sigma).exp();
        let dim = (1. - vignette * ((x as f32 - cx).hypot(y as f32 - cy) / max).powf(1.85) * 0.62)
            .clamp(0., 1.);
        let noise = (random_xy(x as i32, y as i32, 1996) * 2. - 1.) * grain * 0.11;
        let [r, g, b] = std::array::from_fn(|i| {
            let mut current = contrast(lerp(p[i] as f32, q[i] as f32, soft / 24. * 0.34) / 255., c);
            current = screen(
                current,
                mask * [0.22 + warm * 0.10, 0.18, 0.11 - warm * 0.02][i],
            );
            let balance = (current + [0.22, 0.10, -0.05][i]).clamp(0., 1.);
            current = lerp(
                current,
                balance,
                warm * (0.14 + mask * 0.30) * [1., 0.75, 0.70][i],
            );
            byte((current * dim + noise * [1.02, 1., 0.92][i]) * 255.)
        });
        [r, g, b, p[3]]
    })
}

// 전경 알파 마스크를 흐려 반투명 테두리를 만듭니다.
fn feather(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let radius = n(args, "radius", 12.).clamp(0., 100.);
    if radius <= 0.01 {
        return Ok(source.clone());
    }
    let mask = map(source, token, |p, _, _| {
        [255, 255, 255, if p[3] > 16 { 255 } else { 0 }]
    })?;
    let blur = Surface::blur_with_edge(graphics, &mask, (radius / 3.).max(0.001), false, token)?;
    map(source, token, |mut p, x, y| {
        p[3] =
            byte(p[3] as f32 * blur.bytes[((y * source.width + x) * 4 + 3) as usize] as f32 / 255.);
        p
    })
}

// 휘도가 낮은 영역에서 서로 다른 방향의 최대 6개 해칭을 출력합니다.
fn crosshatch(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let spacing = n(args, "lineSpacing", 8.).clamp(4., 24.);
    let thickness = n(args, "lineThickness", 1.2).clamp(0.5, 4.) * 0.5;
    let c = n(args, "contrast", 120.).clamp(50., 200.) / 100.;
    let layers = i(args, "layerCount", 4).clamp(1, 6) as usize;
    let limits = [0.14, 0.28, 0.42, 0.58, 0.74, 0.88];
    map(source, token, |p, x, y| {
        let lum = contrast(luminance(p), c);
        let (x, y) = (x as f32, y as f32);
        let positions = [
            ((x + y) * 0.7071).abs(),
            ((x - y) * 0.7071).abs(),
            y,
            x,
            x * 0.5 + y,
            x * 0.5 - y,
        ];
        let ink = positions[..layers]
            .iter()
            .zip(limits)
            .filter(|(value, limit)| {
                let p = value.rem_euclid(spacing);
                1. - lum > *limit && p.min(spacing - p) <= thickness
            })
            .count() as f32
            / layers as f32;
        let gray = byte(lum * (1. - ink * 0.94) * 255.);
        [gray, gray, gray, p[3]]
    })
}

// 잉크 계열 효과에서 공통으로 사용하는 스키아 채움 브러시를 만듭니다.
fn fill(color: u32) -> Style {
    Style {
        stroke: 0,
        fill: Some(color),
        width: 0.,
    }
}

// 닫힌 셀 평균값을 종이 위의 흑백 또는 컬러 잉크 점으로 만듭니다.
fn dots(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let size = i(args, "cell_size", 8).clamp(2, 100);
    let max = n(args, "dot_scale", 0.85).clamp(0.05, 1.) * size as f32 * 0.5;
    let ink = argb(args, "dot_color", 0xff14_1414);
    let use_color = b(args, "color_mode", false);
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    canvas.clear(argb(args, "paper_color", 0xfffa_f5eb));
    let w = source.width as i32;
    let h = source.height as i32;
    for y in (0..h).step_by(size as usize) {
        token.check()?;
        for x in (0..w).step_by(size as usize) {
            let mut total = [0u32; 3];
            let right = (x + size).min(w);
            let bottom = (y + size).min(h);
            for v in y..bottom {
                for u in x..right {
                    let p = get(source, u, v);
                    for i in 0..3 {
                        total[i] += u32::from(p[i]);
                    }
                }
            }
            let count = ((right - x) * (bottom - y)) as u32;
            let [r, g, b] = total.map(|value| (value / count) as u8);
            let lum = (0.299 * r as f32 + 0.587 * g as f32 + 0.114 * b as f32) / 255.;
            let radius = (1. - lum) * max;
            if radius >= 0.3 {
                let color = if use_color {
                    u32::from_le_bytes([b, g, r, 255])
                } else {
                    ink
                };
                canvas.ellipse(
                    circle(
                        Point::new(x as f32 + size as f32 * 0.5, y as f32 + size as f32 * 0.5),
                        radius,
                    ),
                    fill(color),
                )?;
            }
        }
    }
    canvas.into_bitmap()
}

// CMYK 채널의 원본 어두운 성분만 색상별 Multiply 인쇄 점으로 합칩니다.
fn color_halftone(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let size = i(args, "size", 8).max(4);
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    canvas.clear(0xffff_ffff);
    for (ch, color) in [0xff00_ffff, 0xffff_00ff, 0xffff_ff00, 0xff00_0000]
        .into_iter()
        .enumerate()
    {
        for y in (-size..source.height as i32 + size * 2).step_by(size as usize) {
            token.check()?;
            for x in (-size..source.width as i32 + size * 2).step_by(size as usize) {
                let sample = get(source, x, y);
                let amount = if ch == 3 {
                    luminance(sample)
                } else {
                    sample[ch] as f32 / 255.
                };
                let radius = size as f32 * 0.5 * (1. - amount);
                if radius > 0.5 {
                    canvas.draw_blend_circle(Point::new(x as f32, y as f32), radius, color, 24)?;
                }
            }
        }
    }
    canvas.into_bitmap()
}

// 각도 방향의 가변 두께 선을 원래 휘도로 조각합니다.
fn engraving(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let spacing = n(args, "line_spacing", 5.).clamp(1., 50.);
    let max = n(args, "line_width_max", 2.5).clamp(0.1, 20.);
    let (sin, cos) = n(args, "angle", 45.).to_radians().sin_cos();
    let ink = argb(args, "line_color", 0xff14_1428);
    let (w, h) = (source.width as f32, source.height as f32);
    let d = w.hypot(h);
    let count = (d / spacing).ceil() as i32 + 1;
    let steps = (d * 2. / spacing) as usize + 1;
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    canvas.clear(argb(args, "paper_color", 0xfff5_f0e6));
    for line in -count..=count {
        token.check()?;
        let (x, y) = (
            w * 0.5 + cos * line as f32 * spacing,
            h * 0.5 + sin * line as f32 * spacing,
        );
        let start = Point::new(x - sin * d, y + cos * d);
        let end = Point::new(x + sin * d, y - cos * d);
        let mut before = start;
        for at in 1..=steps {
            let t = at as f32 / steps as f32;
            let p = Point::new(lerp(start.x, end.x, t), lerp(start.y, end.y, t));
            let (x, y) = (p.x.round_ties_even(), p.y.round_ties_even());
            if (0.0..w).contains(&x) && (0.0..h).contains(&y) {
                let [r, g, b, _] = get(source, x as i32, y as i32);
                let width =
                    (1. - (0.299 * r as f32 + 0.587 * g as f32 + 0.114 * b as f32) / 255.) * max;
                if width > 0.05 {
                    canvas.line(
                        before,
                        p,
                        Style {
                            stroke: ink,
                            fill: None,
                            width,
                        },
                    )?;
                }
            }
            before = p;
        }
    }
    canvas.into_bitmap()
}

// 유리 굴절·서리와 원본의 조각된 경계 하이라이트를 함께 계산합니다.
fn etched(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let value = |key, default| n(args, key, default).clamp(0., 100.) / 100.;
    let (frost, engrave, refraction, highlight, fade) = (
        value("frost", 48.),
        value("engrave", 68.),
        value("refraction", 18.),
        value("highlight", 42.),
        value("background_fade", 38.),
    );
    let amount = 0.6 + refraction * 5.4;
    map(source, token, |src, x, y| {
        let (x, y) = (x as i32, y as i32);
        let dx = (random_xy(x / 3, y / 3, 2011) * 2. - 1.) * amount;
        let dy = (random_xy(x / 3, y / 3, 3001) * 2. - 1.) * amount;
        let gray = luminance(sample(source, x as f32 + dx, y as f32 + dy)) * 0.88 + 0.07;
        let neighbors = [
            src,
            get(source, x - 2, y),
            get(source, x + 2, y),
            get(source, x, y - 2),
            get(source, x, y + 2),
        ];
        let edge = ((luminance(get(source, x + 1, y)) - luminance(get(source, x - 1, y))).abs()
            + (luminance(get(source, x, y + 1)) - luminance(get(source, x, y - 1))).abs())
            * 1.25;
        let edge = edge.clamp(0., 1.);
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            let avg = byte(neighbors.iter().map(|value| value[i] as f32).sum::<f32>() / 5.) as f32;
            let bg = lerp(src[i] as f32, avg, fade * 0.72) / 255.;
            let glass = lerp(
                bg,
                gray + [0.07, 0.08, 0.10][i],
                frost * [0.58, 0.60, 0.64][i],
            ) * (1. - edge * engrave * [0.36, 0.38, 0.40][i]);
            byte(lerp(glass, 1., edge * highlight * [0.16, 0.18, 0.22][i]) * 255.)
        });
        [rgb[0], rgb[1], rgb[2], src[3]]
    })
}

// 0~100 슬라이더 값은 원본의 비율로 읽습니다.
fn percent(args: &Value, key: &str, default: f32) -> f32 {
    n(args, key, default).clamp(0., 100.) / 100.
}

// 밝은 부분의 가로 번짐·고스트와 원래 채널 색온도를 합성합니다.
fn anamorphic(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let intensity = percent(args, "intensity", 60.);
    if intensity <= 0.0001 {
        return Ok(source.clone());
    }
    let threshold = percent(args, "threshold", 72.);
    let length = percent(args, "streak_length", 55.);
    let warm = percent(args, "warmth", 45.);
    let ghost = percent(args, "ghosting", 35.);
    let (cx, cy) = center(source);
    let sigma = 0.14 + length * 0.22;
    let inverse = (2. * sigma * sigma).max(0.0001).recip();
    let radius = 10. + length * 120.;
    let steps = 5 + (length * 4.).round_ties_even() as i32;
    let glow = [1., lerp(1., 0.86, warm), lerp(1., 0.58, warm)];
    let light = [lerp(0.88, 1., warm), 0.82, lerp(1., 0.74, warm)];
    let bright = |p: Color, threshold: f32| {
        ((luminance(p) - threshold) / (1. - threshold).max(0.0001)).clamp(0., 1.)
    };
    map(source, token, |p, x, y| {
        let (x, y) = (x as f32, y as f32);
        let d = (y - cy) / (source.height - 1).max(1) as f32;
        let profile = 0.62 + 0.38 * (-d * d * inverse).exp();
        let mut flare = 0.;
        for i in -steps..=steps {
            let at = x + i as f32 * radius / steps as f32;
            flare += bright(sample(source, at, y), threshold) / (1. + i.abs() as f32 * 0.7);
        }
        let position = (source.width - 1) as f32 - x + (x - cx) * (0.40 + ghost * 0.85);
        let reflected = bright(sample(source, position, y), threshold * 0.82)
            * intensity
            * ghost
            * 0.55
            * profile;
        let flare = flare * intensity * 0.12 * profile;
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            byte(
                screen(
                    p[i] as f32 / 255.,
                    (flare * glow[i] + reflected * light[i]).clamp(0., 1.),
                ) * 255.,
            )
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 중심에 가까운 영역은 보존하면서 방사형 만화선의 밝고 어두운 부분을 합성합니다.
fn anime(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let strength = percent(args, "strength", 65.);
    if strength <= 0.0001 {
        return Ok(source.clone());
    }
    let density = n(args, "density", 70.).clamp(10., 100.) / 100.;
    let center = (
        percent(args, "center_x", 50.) * (source.width - 1) as f32,
        percent(args, "center_y", 50.) * (source.height - 1) as f32,
    );
    let small = source.width.min(source.height) as f32;
    let focus = n(args, "focus_radius", 18.).clamp(0., 80.) / 100. * small;
    let fade = (small * 0.22).max(8.);
    let frequency = 40. + density * 180.;
    let strip = 0.25 + percent(args, "contrast", 35.) * 0.45;
    map(source, token, |p, x, y| {
        let dx = x as f32 - center.0;
        let dy = y as f32 - center.1;
        let dist = dx.hypot(dy);
        let theta = dy.atan2(dx);
        let phase =
            dist * 0.018 + random_xy((dist * 0.12) as i32, (theta * 160.) as i32, 9911) * 0.85;
        let stripe = 0.5 + 0.5 * (theta * frequency + phase).sin();
        let mask = smooth(focus, focus + fade, dist) * strength;
        let gray = luminance(p) * 255.;
        let bright = stripe.powf(36.) * mask * 0.92;
        let dark = (1. - stripe).powf(30.) * mask * 0.58;
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            byte(lerp(lerp(p[i] as f32, gray, strip), 255., bright) * (1. - dark))
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 양옆 원본 휘도 차를 반환해 여러 효과의 경계 계산에서 사용합니다.
fn edge(source: &Bitmap, x: i32, y: i32) -> f32 {
    (luminance(get(source, x + 1, y)) - luminance(get(source, x - 1, y))).abs()
        + (luminance(get(source, x, y + 1)) - luminance(get(source, x, y - 1))).abs()
}

// 청사진의 격자·종이 질감과 원본 윤곽을 독립 색 채널로 그립니다.
fn blueprint(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let line = percent(args, "line_strength", 75.);
    let detail = percent(args, "detail", 45.);
    let grid = percent(args, "grid_intensity", 30.);
    let texture = percent(args, "texture", 25.);
    let glow = percent(args, "glow", 35.);
    let seed = (uuid::Uuid::new_v4().as_u128() & 0x7fff_ffff) as i32;
    let (cx, cy) = center(source);
    let inv = 1. / (10. + (1. - detail) * 20.);
    map(source, token, |p, x, y| {
        let edges = (edge(source, x as i32, y as i32) * (1.7 + line * 2.4)).clamp(0., 1.);
        let tonal = (1. - luminance(p)).powf(0.65 + (1. - detail) * 1.5) * (0.2 + detail * 0.35);
        let strength = (edges * (0.72 + line * 0.75) + tonal).clamp(0., 1.);
        let (x, y) = (x as f32, y as f32);
        let w = (source.width - 1).max(1) as f32;
        let h = (source.height - 1).max(1) as f32;
        let shade = 0.42 + 0.38 * (1. - smooth(0.35, 0.95, ((x - cx) / w).hypot((y - cy) / h)));
        let spacing = |a: f32| 1. - ((a * inv) - (a * inv).round_ties_even()).abs() * 18.;
        let grid = spacing(x).max(spacing(y)).clamp(0., 1.) * grid * 0.45;
        let (nx, ny) = (x / w, y / h);
        let paper1 =
            (random_xy((nx * 1024.) as i32, (ny * 1024.) as i32, seed) * 2. - 1.) * texture;
        let paper2 = (random_xy((nx * 320.) as i32, (ny * 320.) as i32, seed ^ 431) * 2. - 1.)
            * texture
            * 0.6;
        let paper = (paper1 + paper2) * 12.;
        let mix = strength * (0.55 + glow * 0.45);
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            let base = [10., 52., 122.][i]
                + [12., 46., 88.][i] * shade
                + [16., 28., 46.][i] * grid
                + paper;
            byte(lerp(
                lerp(base, [230., 242., 255.][i], mix),
                [136., 224., 255.][i],
                strength * glow * 0.28,
            ))
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 소벨 윤곽의 최대 크기를 기준으로 칠판 질감과 원본 명암을 섞습니다.
fn chalk(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let detail = percent(args, "detail", 50.);
    let rough = percent(args, "roughness", 40.);
    let board = argb(args, "board_color", 0xff1e_3228).to_be_bytes();
    let chalk = argb(args, "chalk_color", 0xffff_ffff).to_be_bytes();
    let width = source.width as i32;
    let height = source.height as i32;
    let gradient = |x: i32, y: i32| {
        if x <= 0 || y <= 0 || x >= width - 1 || y >= height - 1 {
            return 0.;
        }
        let l = |dx, dy| {
            let [r, g, b, _] = get(source, x + dx, y + dy);
            (r as f32 * 0.299 + g as f32 * 0.587 + b as f32 * 0.114) / 255.
        };
        let gx = l(1, -1) - l(-1, -1) + 2. * (l(1, 0) - l(-1, 0)) + l(1, 1) - l(-1, 1);
        let gy = l(-1, 1) + 2. * l(0, 1) + l(1, 1) - l(-1, -1) - 2. * l(0, -1) - l(1, -1);
        gx.hypot(gy)
    };
    let mut max = 0f32;
    for y in 1..height - 1 {
        token.check()?;
        for x in 1..width - 1 {
            max = max.max(gradient(x, y));
        }
    }
    let inv = if max > 0. { max.recip() } else { 0. };
    let mut random = 12345i32;
    map(source, token, |p, x, y| {
        random ^= random << 13;
        random ^= random >> 17;
        random ^= random << 5;
        let noise = (random & 0x7fff_ffff) as f32 / i32::MAX as f32;
        let lum = (p[0] as f32 * 0.299 + p[1] as f32 * 0.587 + p[2] as f32 * 0.114) / 255.;
        let edge = 0.3 + detail * 0.7;
        let t = (gradient(x as i32, y as i32) * inv * edge + lum * (1. - edge * 0.5)).clamp(0., 1.)
            * (1. - rough * (1. - noise) * 0.6)
            * lum.sqrt();
        [
            byte(lerp(board[1] as f32, chalk[1] as f32, t)),
            byte(lerp(board[2] as f32, chalk[2] as f32, t)),
            byte(lerp(board[3] as f32, chalk[3] as f32, t)),
            p[3],
        ]
    })
}

// 코덱 블록의 횡단 누적 잔상과 적·청 채널 변위를 계산합니다.
fn datamosh(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let smear = percent(args, "smear_amount", 58.);
    let corruption = percent(args, "corruption", 36.);
    let block = i(args, "block_size", 12).clamp(4, 64);
    let drift = n(args, "drift", 24.).clamp(-100., 100.);
    let split = percent(args, "channel_split", 25.) * 7.;
    if smear <= 0.0001 && corruption <= 0.0001 && drift.abs() <= 0.0001 {
        return Ok(source.clone());
    }
    let vertical = i(args, "direction", 0) == 1;
    let (w, h) = (source.width as i32, source.height as i32);
    let (count, span) = if vertical { (w, h) } else { (h, w) };
    let mut bytes = zeroes(source.bytes.len())?;
    let seed = 9011;
    let distance = smear * block as f32 * 5.5;
    for line in 0..count {
        token.check()?;
        let t = line as f32;
        let random = |a, b, d| random_xy(a, b, seed ^ d) * 2. - 1.;
        let offset = if vertical {
            ((t * 0.07 + 1.1).cos() + random(line / block, 11, 0) * 1.20) * drift * 0.34
        } else {
            ((t * 0.09 + 0.4).sin() + random(line / block, 7, 0) * 1.15) * drift * 0.34
        };
        let mut carry = 0.;
        for section in (0..span).step_by(block as usize) {
            let index = section / block;
            let (trigger, sign) = if vertical {
                (
                    random_xy(line / block, index, seed ^ 919),
                    random(line, index, 1597),
                )
            } else {
                (
                    random_xy(index, line / block, seed ^ 313),
                    random(index, line, 743),
                )
            };
            if trigger > 1. - corruption * 0.78 {
                carry += sign * distance * (0.35 + trigger);
            } else {
                carry *= 0.82;
            }
            for pos in section..(section + block).min(span) {
                let v = pos as f32 - carry - offset;
                let read = |coord| {
                    if vertical {
                        sample(source, t, coord)
                    } else {
                        sample(source, coord, t)
                    }
                };
                let [red, green, blue] = [read(v + split), read(v), read(v - split)];
                let (x, y) = if vertical { (line, pos) } else { (pos, line) };
                put(
                    &mut bytes,
                    w as usize,
                    x as usize,
                    y as usize,
                    [red[0], green[1], blue[2], green[3]],
                );
            }
        }
    }
    Bitmap::new(source.width, source.height, bytes)
}

// 최근접 두 Voronoi 점의 거리 차로 수정 조각의 윤곽과 광택을 만듭니다.
fn shards(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let size = n(args, "shardSize", 22.).clamp(6., 80.);
    let jitter = percent(args, "jitter", 65.);
    let strength = percent(args, "edgeStrength", 75.);
    let shine = percent(args, "shine", 30.);
    let seed = 4242;
    map(source, token, |_, x, y| {
        let (x, y) = (x as f32, y as f32);
        let (cx, cy) = ((x / size).floor() as i32, (y / size).floor() as i32);
        let mut closest = (f32::MAX, x, y, cx, cy);
        let mut second = f32::MAX;
        for yy in cy - 1..=cy + 1 {
            for xx in cx - 1..=cx + 1 {
                let at = |value: i32, seed| {
                    (value as f32 + 0.5 + (random_xy(xx, yy, seed) * 2. - 1.) * 0.45 * jitter)
                        * size
                };
                let (px, py) = (at(xx, seed), at(yy, seed ^ 911));
                let dist = (px - x).powi(2) + (py - y).powi(2);
                if dist < closest.0 {
                    second = closest.0;
                    closest = (dist, px, py, xx, yy);
                } else {
                    second = second.min(dist);
                }
            }
        }
        let (near, px, py, xx, yy) = closest;
        let p = sample(source, px, py);
        let edge = (1. - smooth(0., size * 0.12, second.sqrt() - near.sqrt())) * strength;
        let noise = random_xy(xx, yy, seed ^ 1777);
        let shade = 1. + (noise - 0.5) * 0.25 + (1. - (near.sqrt() / size).min(1.)) * shine * 0.45;
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            let value = p[i] as f32 * shade;
            if edge > 0.001 {
                byte(
                    lerp(value, value * [0.22, 0.26, 0.34][i], edge * 0.78)
                        + [38., 52., 80.][i] * edge * (0.20 + noise * 0.25),
                )
            } else {
                byte(value)
            }
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 격자별 프리즘 방향 및 RGB 광 분산과 경계 반짝임을 원본에 합성합니다.
fn prism(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let size = i(args, "facetSize", 24).clamp(6, 96);
    let refract = n(args, "refraction", 8.).clamp(0., 30.);
    let disperse = n(args, "dispersion", 4.).clamp(0., 20.);
    let sparkle = percent(args, "sparkle", 25.);
    if refract == 0. && disperse == 0. && sparkle == 0. {
        return Ok(source.clone());
    }
    let mix = 0.58 + 0.25 * refract / 30.;
    map(source, token, |p, xx, yy| {
        let (x, y) = (xx as i32, yy as i32);
        let (cx, cy) = (x / size, y / size);
        let hash = |offset| random_xy(cx, cy, 4771 ^ offset);
        let center_x = (cx as f32 + 0.20 + 0.60 * hash(0)) * size as f32;
        let center_y = (cy as f32 + 0.20 + 0.60 * hash(149)) * size as f32;
        let radial = 1.
            - ((x as f32 - center_x).hypot(y as f32 - center_y) / (size as f32 * 0.85))
                .clamp(0., 1.);
        let (dy, dx) = (hash(313) * std::f32::consts::TAU).sin_cos();
        let radius = refract * (0.30 + 0.70 * radial);
        let (x1, y1) = (x as f32 + dx * radius, y as f32 + dy * radius);
        let split = disperse * (0.25 + 0.75 * radial);
        let [r, g, b] = [
            sample(source, x1 + dy * split, y1 - dx * split)[0],
            sample(source, x1, y1)[1],
            sample(source, x1 - dy * split, y1 + dx * split)[2],
        ];
        let shade = 0.88 + (hash(341) - 0.5) * 0.30;
        let (fx, fy) = (
            (x % size) as f32 / size as f32,
            (y % size) as f32 / size as f32,
        );
        let edge = 1. - smooth(0.04, 0.28, fx.min(1. - fx).min(fy.min(1. - fy)));
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            byte(lerp(
                p[i] as f32,
                [r, g, b][i] as f32 * shade + [0.32, 0.34, 0.38][i] * edge * edge * sparkle * 255.,
                mix,
            ))
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 서리 구간의 표본 왜곡과 인접 흐림에 결정 하이라이트를 더합니다.
fn ice_glass(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let distortion = n(args, "distortion", 10.).clamp(0., 30.);
    let blur = percent(args, "blur", 35.);
    let threshold = n(args, "edge_threshold", 28.).clamp(1., 120.);
    let ice = percent(args, "ice_strength", 75.);
    let tint = percent(args, "tint", 35.);
    let seed = 1337;
    map(source, token, |_, x, y| {
        let (x, y) = (x as i32, y as i32);
        let coarse = |d| random_xy(x / 9, y / 9, seed ^ d) * 2. - 1.;
        let fine = random_xy(x, y, seed ^ 4099) * 2. - 1.;
        let sx = x as f32 + (coarse(0) * 0.75 + fine * 0.25) * distortion;
        let sy = y as f32 + (coarse(977) * 0.75 - fine * 0.25) * distortion;
        let p = sample(source, sx, sy);
        let mut color = p.map(f32::from);
        if blur > 0.001 {
            let cells = [
                sample(source, sx - 1., sy),
                sample(source, sx + 1., sy),
                sample(source, sx, sy - 1.),
                sample(source, sx, sy + 1.),
            ];
            for (i, value) in color.iter_mut().enumerate() {
                let avg = cells.iter().map(|p| p[i] as f32).sum::<f32>() * 0.25;
                *value = lerp(*value, avg, blur * if i == 3 { 0.60 } else { 0.85 });
            }
        }
        let edge = ((edge(source, x, y) * 255. - threshold) / (255. - threshold).max(1.))
            .clamp(0., 1.)
            * ice;
        let cool = tint * 0.45 + edge * 0.55;
        let glow = if edge > 0.001 {
            edge * (0.55 + random_xy(x, y, seed ^ 12345).powf(18.) * edge * 0.8)
        } else {
            0.
        };
        for i in 0..3 {
            color[i] = lerp(
                color[i],
                color[i] * [0.82, 0.95, 1.08][i] + [16., 24., 56.][i],
                cool,
            ) + [120., 142., 175.][i] * glow;
        }
        color.map(byte)
    })
}

// 주파수와 원본 휘도에 비례하는 굴절 및 선택적 흐림을 섞습니다.
fn heat_haze(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let strength = percent(args, "strength", 45.);
    if strength == 0. {
        return Ok(source.clone());
    }
    let frequency = percent(args, "frequency", 40.);
    let radius = n(args, "blur_radius", 10.).clamp(0., 30.);
    let offset = n(args, "offset", 6.).clamp(-200., 200.) * (0.5 + 1.2 * frequency) * strength;
    let influence = percent(args, "luminance_influence", 55.);
    let blurred = if radius > 0.01 && strength > 0.01 {
        Some(Surface::blur_with_edge(
            graphics, source, radius, false, token,
        )?)
    } else {
        None
    };
    let phase = 2026. * 0.017;
    let mix = strength * (0.25 + 0.75 * radius / 30.);
    map(source, token, |p, xx, yy| {
        let (x, y) = (xx as f32, yy as f32);
        let (u, v) = (
            x / (source.width - 1).max(1) as f32,
            y / (source.height - 1).max(1) as f32,
        );
        let wave1 = ((u * 10. + v * 6.) * (0.6 + frequency * 1.8) + phase).sin();
        let wave2 = ((u * 7. - v * 12.) * (0.4 + frequency * 1.7) - phase * 1.23).cos();
        let weight = lerp(1., luminance(p), influence) * offset;
        let q = sample(
            source,
            x + (wave1 * 0.60 + wave2 * 0.40) * weight,
            y + (wave2 * 0.55 - wave1 * 0.45) * weight,
        );
        let faded = blurred.as_ref().map(|b| get(b, xx as i32, yy as i32));
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            let warped = if let Some(value) = faded {
                lerp(q[i] as f32, value[i] as f32, mix)
            } else {
                q[i] as f32
            };
            byte(lerp(p[i] as f32, warped, strength))
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 하이라이트 가중치가 있는 원형 조리개 커널로 렌즈 보케를 계산합니다.
fn lens(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let radius = i(args, "radius", 8).clamp(1, 15);
    let threshold = percent(args, "highlight_threshold", 70.);
    let boost = n(args, "highlight_boost", 85.).clamp(0., 200.) / 100.;
    if radius <= 1 && boost <= 0.01 {
        return Ok(source.clone());
    }
    let inv = (1. - threshold).max(0.0001).recip();
    let mut kernel = Vec::new();
    for y in -radius..=radius {
        for x in -radius..=radius {
            let d = x * x + y * y;
            if d <= radius * radius {
                kernel.push((x, y, 1. - (d as f32).sqrt() / radius as f32 * 0.35));
            }
        }
    }
    map(source, token, |p, x, y| {
        let mut total = [0.; 4];
        let mut weight = 0.;
        for &(dx, dy, base) in &kernel {
            let p = get(source, x as i32 + dx, y as i32 + dy);
            let highlight = if boost > 0.001 {
                (luminance(p) - threshold).max(0.) * inv * boost
            } else {
                0.
            };
            let w = base * (1. + highlight);
            for i in 0..4 {
                total[i] += p[i] as f32 * w;
            }
            weight += w;
        }
        if weight <= 0.0001 {
            p
        } else {
            total.map(|value| byte(value / weight))
        }
    })
}

// 액체 유리의 세 물결과 색수차, 굴절·광택을 같은 원본 표본에서 합성합니다.
fn liquid_glass(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let amount = n(args, "distortion", 9.).clamp(0., 35.);
    let refract = percent(args, "refraction", 45.);
    let chroma = i(args, "chroma_shift", 1).clamp(0, 8) as f32 * 0.75;
    let gloss = percent(args, "gloss", 40.);
    let flow = n(args, "flow_scale", 100.).clamp(40., 220.) / 100.;
    if amount == 0. && refract == 0. && chroma == 0. && gloss == 0. {
        return Ok(source.clone());
    }
    let (fx, fy) = (0.072 / flow, 0.061 / flow);
    map(source, token, |_, xx, yy| {
        let (ix, iy) = (xx as i32, yy as i32);
        let (x, y) = (xx as f32, yy as f32);
        let uncertainty = random_xy(ix / 18, iy / 18, 9421) * 2. - 1.;
        let a = (x * fx + y * fy * 0.45 + uncertainty * 2.4 + 9.421).sin();
        let b = (x * fx * 0.58 - y * fy * 1.12 + uncertainty * 1.7).cos();
        let c = ((x + y) * fx * 0.62 + uncertainty * 3.1).sin();
        let mut dx = amount * (0.52 * a + 0.26 * c);
        let mut dy = amount * (0.46 * b - 0.22 * c);
        if refract > 0. {
            let gx = luminance(get(source, ix + 1, iy)) - luminance(get(source, ix - 1, iy));
            let gy = luminance(get(source, ix, iy + 1)) - luminance(get(source, ix, iy - 1));
            let edge = 1. + gx.hypot(gy) * 3.2 * refract;
            dx = dx * edge + gx * refract * amount * 3.;
            dy = dy * edge + gy * refract * amount * 3.;
        }
        let (x, y) = (x + dx, y + dy);
        let mid = sample(source, x, y);
        let red = if chroma > 0. {
            sample(source, x + chroma, y - chroma * 0.15)[0]
        } else {
            mid[0]
        };
        let blue = if chroma > 0. {
            sample(source, x - chroma, y + chroma * 0.15)[2]
        } else {
            mid[2]
        };
        let mut rgb = [red as f32, mid[1] as f32, blue as f32];
        if refract > 0. {
            let neighbors = [
                sample(source, x + 1., y),
                sample(source, x - 1., y),
                sample(source, x, y + 1.),
                sample(source, x, y - 1.),
            ];
            for (i, value) in rgb.iter_mut().enumerate() {
                *value = lerp(
                    *value,
                    neighbors.iter().map(|p| p[i] as f32).sum::<f32>() * 0.25,
                    0.06 + refract * 0.18,
                );
            }
        }
        let spec = (1. - (a - b).abs() * 1.35).max(0.).powi(6);
        let streak = (1. - c.abs() * 1.55).max(0.).powi(4);
        let lum = (0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2]) / 255.;
        let highlight = gloss * (spec * 0.62 + streak * 0.24 + lum.powf(2.8) * 0.14);
        let tint = (0.04 + 0.10 * refract) * (0.4 + 0.6 * gloss);
        let [r, g, b] = std::array::from_fn(|i| {
            byte(rgb[i] + highlight * [88., 102., 126.][i] + [6., 12., 22.][i] * tint)
        });
        [r, g, b, mid[3]]
    })
}

// 흐린 밝기 마스크에 차가운 Bloom 또는 따뜻한 Halation의 원본 수식을 적용합니다.
fn bloom(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    halo: bool,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let threshold = percent(args, "threshold", if halo { 72. } else { 65. });
    let radius = n(args, "radius", if halo { 18. } else { 24. }).clamp(1., 100.) / 3.;
    let strength = if halo {
        n(args, "strength", 60.).clamp(0., 150.)
    } else {
        n(args, "intensity", 85.).clamp(0., 200.)
    } / 100.;
    if strength <= 0. {
        return Ok(source.clone());
    }
    let knee = percent(args, "soft_knee", 35.);
    let warm = percent(args, "warmth", 70.);
    let (lo, hi) = if halo {
        (threshold - 0.18, threshold + 0.12)
    } else {
        (threshold - knee * 0.5, threshold + knee * 0.5)
    };
    let boost = if halo {
        [
            lerp(1.20, 1.85, warm),
            lerp(0.55, 0.85, warm),
            lerp(0.35, 0.15, warm),
        ]
    } else {
        [1.; 3]
    };
    let mask = map(source, token, |p, _, _| {
        let lum = luminance(p);
        let amount = if halo || knee > 0. {
            smooth(lo.clamp(0., 1.), hi.clamp(0., 1.), lum)
        } else {
            f32::from(u8::from(lum >= threshold))
        };
        let gain = if halo {
            amount * (0.40 + 0.60 * lum.powf(1.4))
        } else {
            amount * (0.35 + 0.65 * lum)
        };
        let rgb: [u8; 3] = std::array::from_fn(|i| byte(p[i] as f32 * gain * boost[i]));
        [
            rgb[0],
            rgb[1],
            rgb[2],
            byte(p[3] as f32 * if halo { amount } else { gain }),
        ]
    })?;
    let blurred = blur(graphics, &mask, radius, token)?;
    map(source, token, |p, x, y| {
        let q = get(&blurred, x as i32, y as i32);
        let color = if halo {
            [1. + warm * 0.5, 0.85 + warm * 0.15, 0.65 - warm * 0.25]
        } else {
            [1.; 3]
        };
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            let light = q[i] as f32 / 255. * strength * color[i];
            byte(
                (screen(p[i] as f32 / 255., light.clamp(0., 1.))
                    + (light - 1.).max(0.) * if halo { 0.35 } else { 0.40 })
                    * 255.,
            )
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 선명도 단계, 원본 채널 차이의 윤곽과 흰 외곽선 마스크를 사용합니다.
fn cartoon(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let step = 255. / (i(args, "colorLevels", 8).clamp(2, 20) - 1) as f32;
    let threshold = i(args, "edgeThreshold", 32).clamp(5, 120);
    let ink = percent(args, "inkStrength", 85.);
    let radius = i(args, "stickerBorder", 3).clamp(0, 10);
    let strength = percent(args, "borderStrength", 90.);
    let rgb = map(source, token, |mut p, _, _| {
        for ch in &mut p[..3] {
            *ch = byte((*ch as f32 / step).round_ties_even() * step);
        }
        p
    })?;
    let mut edges = zeroes(source.width as usize * source.height as usize)?;
    for (y, row) in edges.chunks_exact_mut(source.width as usize).enumerate() {
        token.check()?;
        for (x, value) in row.iter_mut().enumerate() {
            let (x, y) = (x as i32, y as i32);
            let [l, r, u, d] = [
                get(&rgb, x - 1, y),
                get(&rgb, x + 1, y),
                get(&rgb, x, y - 1),
                get(&rgb, x, y + 1),
            ];
            let gradient = (0..3)
                .map(|i| l[i].abs_diff(r[i]) as i32 + u[i].abs_diff(d[i]) as i32)
                .sum::<i32>()
                / 6;
            *value = ((gradient - threshold) * 255 / (255 - threshold).max(1)).clamp(0, 255) as u8;
        }
    }
    let mask = |x: i32, y: i32| {
        edges[y.clamp(0, source.height as i32 - 1) as usize * source.width as usize
            + x.clamp(0, source.width as i32 - 1) as usize]
    };
    let mut area = Vec::new();
    if radius > 0 && strength > 0.001 {
        for y in -radius..=radius {
            for x in -radius..=radius {
                if x * x + y * y <= radius * radius {
                    area.push((x, y));
                }
            }
        }
    }
    map(&rgb, token, |mut p, x, y| {
        let (x, y) = (x as i32, y as i32);
        let edge = mask(x, y) as f32 / 255.;
        let outer = area
            .iter()
            .map(|&(dx, dy)| mask(x + dx, y + dy))
            .max()
            .map_or(0., |m| (m as f32 / 255. - edge * 0.65).max(0.) * strength);
        let inside = edge * ink;
        for c in &mut p[..3] {
            *c = byte(lerp(*c as f32, 255., outer) * (1. - inside));
        }
        p
    })
}

// 테두리만 배경으로 구성하고 실제 원본을 별도 Skia 표본으로 합성합니다.
fn frame_canvas(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    border: u32,
    pixels: Option<&[u8]>,
) -> HostResult<Surface> {
    let w = source.width + border * 2;
    let h = source.height + border * 2;
    let mut canvas = Surface::bgra(graphics.clone(), w, h, pixels)?;
    let offset = border as f32;
    canvas.image(
        source,
        source.bounds(),
        source.bounds().offset(offset, offset),
        255,
    )?;
    Ok(canvas)
}

// 원본의 사각 거리로 바깥·가운데·안쪽 세 색의 테두리를 채웁니다.
fn gradient_border(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let border = i(args, "border_size", 50).clamp(10, 300) as u32;
    let middle = n(args, "mid_position", 50.).clamp(10., 90.) / 100.;
    let colors = [
        argb(args, "inner_color", 0xffb4_50c8),
        argb(args, "mid_color", 0xff3c_1478),
        argb(args, "outer_color", 0xff0a_0a23),
    ];
    let (w, h) = (source.width + 2 * border, source.height + 2 * border);
    let mut pixels = zeroes(crate::image::skia::size(w, h)?)?;
    for y in 0..h {
        token.check()?;
        for x in 0..w {
            let dist = border
                .saturating_sub(x)
                .max(x.saturating_add(1).saturating_sub(w - border))
                .max(border.saturating_sub(y))
                .max(y.saturating_add(1).saturating_sub(h - border));
            if dist == 0 {
                continue;
            }
            let t = (dist as f32 / border as f32).clamp(0., 1.);
            let (at, u) = if t < middle {
                (0, smooth(0., 1., t / middle))
            } else {
                (1, smooth(0., 1., (t - middle) / (1. - middle)))
            };
            let a = colors[at].to_be_bytes();
            let b = colors[at + 1].to_be_bytes();
            let [alpha, r, g, b] = std::array::from_fn(|i| byte(lerp(a[i] as f32, b[i] as f32, u)));
            put(
                &mut pixels,
                w as usize,
                x as usize,
                y as usize,
                [r, g, b, alpha],
            );
        }
    }
    let mut canvas = frame_canvas(graphics, source, border, Some(&pixels))?;
    if b(args, "glow_edge", true) {
        let p = border as f32;
        let rect = Rect::new(p, p, p + source.width as f32, p + source.height as f32);
        canvas.draw_masked_rect(rect, colors[0] & 0xff_ffff | 0x7800_0000, 3., 4.)?;
    }
    canvas.into_bitmap()
}

// 너비별 벽돌 줄눈과 색 무작위 질감·모서리 음영을 생성합니다.
fn brick(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let border = i(args, "border_size", 56).clamp(10, 300) as u32;
    let mortar = n(args, "mortar_thickness", 4.).clamp(1., 20.);
    let variance = percent(args, "color_variation", 40.);
    let bevel = percent(args, "bevel_strength", 50.);
    let brick_h = (border as f32 * 0.45).max(2. * mortar + 4.);
    let brick_w = brick_h * 2.4;
    let base = argb(args, "brick_color", 0xffb2_5a3e).to_be_bytes();
    let grout = argb(args, "mortar_color", 0xffc3_bcaf);
    let [a, r, g, b] = grout.to_be_bytes();
    let (w, h) = (source.width + 2 * border, source.height + 2 * border);
    let mut px = zeroes(crate::image::skia::size(w, h)?)?;
    for y in 0..h {
        token.check()?;
        for x in 0..w {
            let (cx, cy) = match (y < border, y >= h - border, x < border, x >= w - border) {
                (true, _, _, _) => (x, y),
                (_, true, _, _) => (w - 1 - x, h - 1 - y),
                (_, _, true, _) => (y, x),
                (_, _, _, true) => (h - 1 - y, w - 1 - x),
                _ => continue,
            };
            let (cx, cy) = (cx as f32, cy as f32);
            let row = (cy / brick_h) as i32;
            let cx = cx + if row % 2 == 0 { 0. } else { brick_w * 0.5 };
            let col = (cx / brick_w) as i32;
            let rf = cy % brick_h / brick_h;
            let cf = cx % brick_w / brick_w;
            let (rh, cw) = (mortar / brick_h, mortar / brick_w);
            let color = if rf < rh || cf < cw {
                [r, g, b, a]
            } else {
                let red = (random_xy(col, row ^ (row * 31 + 3271), 3271) - 0.5) * variance * 0.5;
                let green = (random_xy(col ^ (col * 13), row, 3271 ^ 0x5a) - 0.5) * variance * 0.25;
                let from = (rf - rh).min(1. - rf).min(cf - cw).min(1. - cf);
                let shade = (1. - smooth(0., 0.18, from)) * bevel * 0.35;
                let noise =
                    random_xy((cx * 2.) as i32, (cy * 2.) as i32, 3271 ^ 0x99) * 0.08 - 0.04;
                [
                    byte(base[1] as f32 + (red + noise - shade) * 255.),
                    byte(base[2] as f32 + (green * 0.5 + noise * 0.4 - shade) * 255.),
                    byte(base[3] as f32 + (-red * 0.2 - shade) * 255.),
                    255,
                ]
            };
            put(&mut px, w as usize, x as usize, y as usize, color);
        }
    }
    let mut canvas = frame_canvas(graphics, source, border, Some(&px))?;
    let start = border as f32 - mortar * 0.5;
    let rect = Rect::new(
        start,
        start,
        start + source.width as f32 + mortar,
        start + source.height as f32 + mortar,
    );
    canvas.rectangle(
        rect,
        0.,
        Style {
            stroke: grout,
            fill: None,
            width: mortar,
        },
    )?;
    canvas.into_bitmap()
}

// 필름 가장자리, 실제 투명 스프로킷 구멍과 원본 스크래치를 그립니다.
fn film_strip(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let border = i(args, "border_size", 40).clamp(10, 120) as u32;
    let (w, h) = (source.width + 2 * border, source.height + 2 * border);
    let frame = argb(args, "frame_color", 0xff0f_0f0f);
    let mut canvas = Surface::bgra(graphics.clone(), w, h, None)?;
    let (w, h, p) = (w as f32, h as f32, border as f32);
    for band in [
        Rect::new(0., 0., w, p),
        Rect::new(0., h - p, w, h),
        Rect::new(0., p, p, h - p),
        Rect::new(w - p, p, w, h - p),
    ] {
        canvas.rectangle(band, 0., fill(frame))?;
    }
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "scratches", true) {
        let mut random = 7391u32;
        for _ in 0..10 {
            token.check()?;
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            let x = (random % w as u32) as f32;
            random = random.wrapping_mul(1664525).wrapping_add(1013904223);
            let alpha = ((random % 100) as f32 / 100. * 0.35 + 0.07) * 255.;
            canvas.draw_aliased_line(
                Point::new(x, 0.),
                Point::new(x, h),
                (alpha as u32) << 24 | 0x8c_8c8c,
                0.7,
            )?;
        }
    }
    let hole = p * n(args, "hole_size", 55.).clamp(20., 80.) / 100.;
    let step = hole * 1.75;
    let margin = (p - hole) * 0.5;
    let cut = |canvas: &mut Surface, x, y| {
        canvas.clear_rounded(Rect::new(x, y, x + hole, y + hole), hole * 0.15)
    };
    let mut x = step * 0.4;
    while x + hole <= w - step * 0.2 {
        token.check()?;
        cut(&mut canvas, x, margin)?;
        cut(&mut canvas, x, h - p + margin)?;
        x += step;
    }
    if b(args, "side_strips", false) {
        let mut y = p + step * 0.4;
        while y + hole <= h - p - step * 0.2 {
            token.check()?;
            cut(&mut canvas, margin, y)?;
            cut(&mut canvas, w - p + margin, y)?;
            y += step;
        }
    }
    let line = Rect::new(p - 0.6, p - 0.6, w - p + 0.6, h - p + 0.6);
    canvas.rectangle(
        line,
        0.,
        Style {
            stroke: 0xff3c_3c3c,
            fill: None,
            width: 1.2,
        },
    )?;
    canvas.into_bitmap()
}

// 원본과 뒤쪽으로 이동한 흐린 알파의 차이를 그림자 피복률로 사용합니다.
fn inner_shadow(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let strength = percent(args, "opacity", 70.);
    let size = n(args, "size", 20.).clamp(0., 300.);
    let (x, y) = (-n(args, "offset_x", 0.), -n(args, "offset_y", 0.));
    let [a, r, g, b] = argb(args, "color", 0xff00_0000).to_be_bytes();
    if strength == 0. || a == 0 || (size == 0. && x == 0. && y == 0.) {
        return Ok(source.clone());
    }
    let mut mask = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    mask.image(source, source.bounds(), source.bounds().offset(x, y), 255)?;
    let mask = mask.into_bitmap()?;
    let mask = if size > 0. {
        Surface::blur_with_edge(graphics, &mask, size / 6., false, token)?
    } else {
        mask
    };
    map(source, token, |mut p, x, y| {
        let alpha = mask.bytes[((y * source.width + x) * 4 + 3) as usize];
        let mix = ((p[3] as f32 - alpha as f32) / 255.).clamp(0., 1.) * strength * a as f32 / 255.;
        for (ch, color) in p[..3].iter_mut().zip([r, g, b]) {
            *ch = byte(lerp(*ch as f32, color as f32, mix));
        }
        p
    })
}

// RGBA에서 원본과 같은 각도·채도·명도의 HSL 값을 얻습니다.
pub(super) fn hsl(p: Color) -> (f32, f32, f32) {
    let [r, g, b, _] = p.map(|c| c as f32 / 255.);
    let max = r.max(g).max(b);
    let min = r.min(g).min(b);
    let c = max - min;
    let l = (max + min) * 0.5;
    if c == 0. {
        return (0., 0., l * 100.);
    }
    let h = (if max == r {
        ((g - b) / c).rem_euclid(6.)
    } else if max == g {
        (b - r) / c + 2.
    } else {
        (r - g) / c + 4.
    }) * 60.;
    (h, c / (1. - (2. * l - 1.).abs()) * 100., l * 100.)
}

// 색도·두 번째 채널·오프셋을 공용 여섯 색 구간으로 조합합니다.
fn hue(h: f32, c: f32, m: f32) -> [f32; 3] {
    let h = h.rem_euclid(6.);
    let z = c * (1. - ((h % 2.) - 1.).abs());
    let p = match h as i32 {
        0 => [c, z, 0.],
        1 => [z, c, 0.],
        2 => [0., c, z],
        3 => [0., z, c],
        4 => [z, 0., c],
        _ => [c, 0., z],
    };
    p.map(|v| v + m)
}

// HSL 편집값을 Skia와 같은 색도와 각도 구간으로 RGB에 역변환합니다.
pub(super) fn from_hsl(hue_degrees: f32, saturation: f32, lightness: f32, alpha: u8) -> [u8; 4] {
    let l = lightness.clamp(0., 100.) / 100.;
    let c = (1. - (2. * l - 1.).abs()) * saturation.clamp(0., 100.) / 100.;
    let [r, g, b] = hue(hue_degrees / 60., c, l - c * 0.5).map(|v| (v.clamp(0., 1.) * 255.) as u8);
    [r, g, b, alpha]
}

// 녹색과 하늘을 서로 다른 HSL 경로로 재매핑하고 원본의 밝은 광채를 합성합니다.
fn infrared(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let strength = percent(args, "intensity", 68.);
    let foliage = percent(args, "foliage_shift", 78.);
    let sky = percent(args, "sky_darkening", 44.);
    let glow = percent(args, "glow", 20.);
    let c = n(args, "contrast", 118.).clamp(50., 200.) / 100.;
    if strength <= 0.0001 {
        return Ok(source.clone());
    }
    let blurred = if glow > 0.01 {
        blur(graphics, source, 6. + glow * 12., token)?
    } else {
        source.clone()
    };
    map(source, token, |pixel, x, y| {
        let (h, s, l) = hsl(pixel);
        let (h, s, l) = if (45.0..=170.).contains(&h) && s >= 18. {
            (
                lerp(h, 8. + l * 0.16, foliage * (0.55 + strength * 0.35)),
                (s * (1. + 0.18 * strength + 0.32 * foliage)).min(100.),
                (l + strength * 14. + foliage * 10.).min(100.),
            )
        } else if (170.0..=260.).contains(&h) && s >= 12. {
            (
                lerp(h, 196., 0.22 + strength * 0.28),
                (s * (1.03 + 0.10 * strength)).min(100.),
                (l * (1. - sky * 0.46)).max(0.),
            )
        } else {
            (
                h + 6. * strength * 0.10,
                (s * (1. + strength * 0.06)).min(100.),
                (l + strength * 3.).clamp(0., 100.),
            )
        };
        let l = l / 100.;
        let chroma = (1. - (2. * l - 1.).abs()) * s / 100.;
        let p = hue(h / 60., chroma, l - chroma * 0.5);
        let mask = ((luminance(get(&blurred, x as i32, y as i32)) - 0.52) / 0.48)
            .max(0.)
            .powf(1.55)
            * glow;
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            byte(
                screen(
                    contrast(byte(p[i] * 255.) as f32 / 255., c),
                    mask * [0.80, 0.18, 0.42][i],
                ) * 255.,
            )
        });
        [rgb[0], rgb[1], rgb[2], pixel[3]]
    })
}

// 각 인쇄 분판의 회전과 점 피복률에 따라 CMYK 색을 출력합니다.
fn halftone(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let cell = n(args, "cell_size", 8.).clamp(3., 24.);
    let softness = 0.01 + percent(args, "dot_softness", 18.) * 0.14;
    let strength = percent(args, "ink_strength", 90.);
    let blend = percent(args, "source_blend", 20.);
    let offset = n(args, "angle_offset", 0.).clamp(-45., 45.);
    let angles = [15., 75., 0., 45.].map(|angle| (angle + offset).to_radians().sin_cos());
    let colors = [[0., 1., 1.], [1., 0., 1.], [1., 1., 0.], [0., 0., 0.]];
    map(source, token, |p, x, y| {
        let [r, g, b, _] = p.map(|v| v as f32 / 255.);
        let max = r.max(g).max(b);
        let cmyk = if max <= 0.0001 {
            [0., 0., 0., 1.]
        } else {
            [(max - r) / max, (max - g) / max, (max - b) / max, 1. - max]
        };
        let (x, y) = (x as f32, y as f32);
        let mut rgb = [1.; 3];
        for (index, (sin, cos)) in angles.into_iter().enumerate() {
            if cmyk[index] <= 0.0001 {
                continue;
            }
            let u = (x * cos + y * sin) / cell;
            let v = (-x * sin + y * cos) / cell;
            let distance = (u - u.floor() - 0.5).hypot(v - v.floor() - 0.5);
            let radius = 0.5 * cmyk[index].clamp(0., 1.).sqrt();
            let coverage =
                (1. - smooth((radius - softness).max(0.), radius + softness, distance)) * strength;
            let alpha = (coverage * if index == 3 { 1.1 } else { 1. }).clamp(0., 1.);
            for (ch, color) in rgb.iter_mut().zip(colors[index]) {
                *ch = lerp(*ch, color, alpha);
            }
        }
        [
            byte(lerp(rgb[0], r, blend) * 255.),
            byte(lerp(rgb[1], g, blend) * 255.),
            byte(lerp(rgb[2], b, blend) * 255.),
            p[3],
        ]
    })
}

// 스캔 행의 글리치와 청록색 RGB 빛을 같은 원본 파형에서 계산합니다.
fn hologram(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let scan = percent(args, "scanline_strength", 45.);
    let glitch = percent(args, "glitch_amount", 25.);
    let chroma = n(args, "chroma_shift", 2.).clamp(0., 12.);
    let glow = percent(args, "glow_amount", 30.);
    if scan == 0. && glitch == 0. && chroma == 0. && glow == 0. {
        return Ok(source.clone());
    }
    let seed = 6006;
    map(source, token, |_, ix, iy| {
        let (x, y) = (ix as f32, iy as f32);
        let band = iy as i32 / 6;
        let noise = random_xy(band, 13, seed);
        let sign = random_xy(band, 31, seed) * 2. - 1.;
        let burst = ((noise - 0.60) / 0.40).max(0.);
        let at = x + burst * glitch * 18. * sign + (y * 0.11 + 6.006).sin() * glitch * 2.5;
        let factor = 1. - scan * (0.30 + 0.70 * (0.5 + 0.5 * (y * std::f32::consts::PI).sin()));
        let p = sample(source, at, y);
        let rgb = [
            sample(source, at + chroma, y)[0],
            p[1],
            sample(source, at - chroma, y)[2],
            p[3],
        ];
        let l = luminance(rgb);
        let pulse = 0.85 + 0.15 * (y * 0.45 + x * 0.03 + 1.8018).sin();
        let glow = glow * l.powf(2.2);
        let sparkle = if noise > 0.92 && random_xy(ix as i32, iy as i32, seed ^ 99) > 0.97 {
            0.35
        } else {
            0.
        };
        let [r, g, b] = std::array::from_fn(|i| {
            byte(
                ((l * [0.18, 0.85, 1.25][i] + rgb[i] as f32 / 255. * [0.20, 0.35, 0.45][i])
                    * factor
                    * pulse
                    + glow * [0.08, 0.25, 0.45][i]
                    + sparkle)
                    * 255.,
            )
        });
        [r, g, b, p[3]]
    })
}

// 무지개 파동·정반사·상세 입자를 원본 명도에 맞춘 스크린 색으로 합성합니다.
fn foil(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let strength = percent(args, "intensity", 65.);
    if strength <= 0.0001 {
        return Ok(source.clone());
    }
    let scale = n(args, "scale", 120.).clamp(40., 300.);
    let phase = n(args, "shift", 0.).clamp(0., 360.).to_radians();
    let spec = percent(args, "specular", 45.);
    let grain = percent(args, "grain", 20.);
    map(source, token, |p, x, y| {
        let (u, v) = (x as f32 / scale, y as f32 / scale);
        let l = luminance(p);
        let wave = (u * 2.7 + v * 1.9 + phase).sin() * 0.45
            + (u * 3.6 - v * 2.2 - phase * 0.7).cos() * 0.35
            + ((u + v) * 4.1 + phase * 1.3).sin() * 0.2;
        let h = wave * 0.5 + 0.5 + u * 0.08 + v * 0.04;
        let saturation = 0.65 + 0.25 * l;
        let value = 0.80 + 0.20 * l;
        let c = value * saturation;
        let rainbow = hue(h * 6., c, value - c);
        let scan = 0.5 + 0.5 * ((u + v * 0.35) * 35. + phase * 2.).sin();
        let shimmer = strength * (scan * 0.55 + 0.45);
        let highlight = (u * 8. - v * 5. + phase * 1.5).sin().max(0.).powi(8) * spec;
        let sparkle = random_xy(x as i32, y as i32, 2026).powi(22) * grain * 1.8;
        let mix = strength * (0.42 + 0.58 * l);
        let rgb: [u8; 3] = std::array::from_fn(|i| {
            let q = p[i] as f32 / 255.;
            let o = rainbow[i] * shimmer
                + highlight * [1., 0.92, 1.08][i]
                + sparkle * [1., 0.95, 1.1][i];
            byte(lerp(q, screen(q, o.min(1.)), mix) * 255.)
        });
        [rgb[0], rgb[1], rgb[2], p[3]]
    })
}

// 네 변의 경사 응답과 투명 형상 외곽을 같은 광원 방향으로 음영 처리합니다.
fn bevel(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let size = i(args, "size", 10).clamp(1, 40);
    let strength = percent(args, "strength", 70.);
    let light = argb(args, "highlight_color", 0xd9ff_ffff).to_be_bytes();
    let shadow = argb(args, "shadow_color", 0xb000_0000).to_be_bytes();
    if strength <= 0. || (light[0] == 0 && shadow[0] == 0) {
        return Ok(source.clone());
    }
    let (dy, dx) = n(args, "light_angle", 225.).to_radians().sin_cos();
    let count = size.clamp(1, 12);
    let mut offsets = Vec::new();
    for i in 1..=count {
        let t = i as f32 / count as f32;
        offsets.push((
            (dx * t * size as f32).round_ties_even() as i32,
            (dy * t * size as f32).round_ties_even() as i32,
            1. - t * 0.72,
        ));
    }
    let total = offsets.iter().map(|v| v.2).sum::<f32>();
    let translucent = source.bytes.iter().skip(3).step_by(4).any(|&a| a != 255);
    let (w, h) = (source.width as i32, source.height as i32);
    map(source, token, |p, xx, yy| {
        if p[3] == 0 {
            return p;
        }
        let (x, y) = (xx as i32, yy as i32);
        let [left, right, top, bottom] = [x, w - 1 - x, y, h - 1 - y]
            .map(|distance| 1. - smooth(0., size as f32, distance as f32));
        let mut response = ((right - left) * dx + (bottom - top) * dy) * 0.95;
        let mut edge = (left.max(right).max(top).max(bottom)
            + (left + right + top + bottom).min(1.) * 0.35)
            .clamp(0., 1.);
        if translucent {
            let mut delta = 0.;
            let mut abs = 0.;
            for &(u, v, weight) in &offsets {
                let d = (get(source, x - u, y - v)[3] as f32 - get(source, x + u, y + v)[3] as f32)
                    / 255.;
                delta += d * weight;
                abs += d.abs() * weight;
            }
            response += delta / total * 1.25;
            edge = edge.max((abs / total * 1.45).clamp(0., 1.));
        }
        let alpha = p[3] as f32 / 255.;
        let high = (response.max(0.) * 1.55 * strength).clamp(0., 1.) * edge * light[0] as f32
            / 255.
            * alpha;
        let low = ((-response).max(0.) * 1.55 * strength).clamp(0., 1.) * edge * shadow[0] as f32
            / 255.
            * alpha;
        let lift = (high - low) * 26. * strength;
        let [r, g, b] = std::array::from_fn(|i| {
            byte(
                lerp(
                    lerp(p[i] as f32, shadow[i + 1] as f32, low),
                    light[i + 1] as f32,
                    high,
                ) + lift,
            )
        });
        [r, g, b, p[3]]
    })
}

// 원본을 덩어리로 평활화하고 굴곡과 작은 점토 입자를 추가합니다.
fn clay(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let chunk = i(args, "chunkSize", 8).clamp(3, 18);
    let softness = percent(args, "smoothness", 55.) * 0.9;
    let relief = percent(args, "relief", 35.);
    let saturation = 1. + n(args, "saturation", 20.).clamp(-100., 100.) / 100.;
    let grain = percent(args, "textureGrain", 30.);
    let radius = (chunk / 4).clamp(1, 4);
    let cell = chunk as f32 * 1.85;
    let step = 255. / ((20 - chunk).clamp(5, 18) - 1) as f32;
    let seed = (uuid::Uuid::new_v4().as_u128() & 0x7fff_ffff) as i32;
    map(source, token, |p, x, y| {
        let (x, y) = (x as i32, y as i32);
        let neighbors = [
            get(source, x, y - radius),
            get(source, x, y + radius),
            get(source, x - radius, y),
            get(source, x + radius, y),
        ];
        let nw = get(source, x - radius, y - radius);
        let se = get(source, x + radius, y + radius);
        let (fx, fy) = (x as f32 / cell, y as f32 / cell);
        let (cx, cy) = (fx.floor() as i32, fy.floor() as i32);
        let (dx, dy) = (fx - cx as f32, fy - cy as f32);
        let coarse = lerp(
            lerp(random_xy(cx, cy, seed), random_xy(cx + 1, cy, seed), dx),
            lerp(
                random_xy(cx, cy + 1, seed),
                random_xy(cx + 1, cy + 1, seed),
                dx,
            ),
            dy,
        );
        let ridge = ((x as f32 + coarse * 13.) / cell * std::f32::consts::TAU).sin()
            * ((y as f32 - coarse * 11.) / cell * std::f32::consts::TAU).cos();
        let fine = (random_xy(x, y, seed ^ 919) * 2. - 1.) * grain;
        let offset =
            ((coarse - 0.5) * 2. + ridge * 0.65) * relief * 23. + fine * (4. + relief * 7.);
        let rgb: [f32; 3] = std::array::from_fn(|i| {
            let avg = (p[i] as f32 * 3.
                + neighbors.iter().map(|p| p[i] as f32).sum::<f32>() * 1.5
                + nw[i] as f32
                + se[i] as f32)
                / 10.;
            (lerp(p[i] as f32, avg, softness) / step).round_ties_even() * step
                + offset
                + relief * [2., 0., -2.5][i]
        });
        let gray = 0.2126 * rgb[0] + 0.7152 * rgb[1] + 0.0722 * rgb[2];
        let [r, g, b] = rgb.map(|value| byte(gray + (value - gray) * saturation));
        [r, g, b, p[3]]
    })
}

// 사각형 셀의 픽셀 평균은 문자·자수의 원본 채널 표본을 공유합니다.
fn average(source: &Bitmap, x: i32, y: i32, right: i32, bottom: i32) -> [f32; 4] {
    let mut total = [0u32; 4];
    for row in y..bottom {
        for col in x..right {
            for (slot, channel) in total.iter_mut().zip(get(source, col, row)) {
                *slot += u32::from(channel);
            }
        }
    }
    let count = ((right - x) * (bottom - y)).max(1) as f32;
    total.map(|value| value as f32 / count)
}

// 원본 밝기로 문자 밀도와 색을 고르고 동일 글리프 마스크를 셀끼리 공유합니다.
fn ascii(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    use crate::image::skia::{Align, TextStyle};
    let size = i(args, "cell_size", 8).clamp(4, 24);
    let c = n(args, "contrast", 110.).clamp(50., 200.) / 100.;
    let charset = args["character_set"]
        .as_str()
        .filter(|s| !s.is_empty())
        .unwrap_or("@%#*+=-:. ");
    let mut seen = std::collections::HashSet::new();
    let mut chars: Vec<_> = charset.chars().filter(|ch| seen.insert(*ch)).collect();
    if chars.len() == 1 {
        chars.push(' ');
    }
    let dark = b(args, "dark_background", true);
    let source_color = b(args, "use_source_color", true);
    let invert = b(args, "invert", false);
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    canvas.clear(if dark { 0xff0c_0c0c } else { u32::MAX });
    let (w, h) = (source.width as i32, source.height as i32);
    let style = TextStyle {
        font: "Consolas".into(),
        size: size as f32 * 1.02,
        color: u32::MAX,
        wrap: None,
        align: Align::Left,
        bold: false,
    };
    let mut cache = std::collections::HashMap::new();
    for y in (0..h).step_by(size as usize) {
        token.check()?;
        for x in (0..w).step_by(size as usize) {
            let [r, g, b, a] = average(source, x, y, (x + size).min(w), (y + size).min(h));
            let lum = contrast((0.2126 * r + 0.7152 * g + 0.0722 * b) / 255., c);
            let lum = if invert { 1. - lum } else { lum };
            let ch = chars[(lum * (chars.len() - 1) as f32).round_ties_even() as usize];
            if ch.is_whitespace() {
                continue;
            }
            let gray = byte(
                (if dark {
                    0.80 + 0.20 * lum
                } else {
                    0.10 + 0.55 * (1. - lum)
                }) * 255.,
            );
            let color = if source_color {
                u32::from_le_bytes([byte(b), byte(g), byte(r), byte(a)])
            } else {
                u32::from_le_bytes([gray, gray, gray, byte(a)])
            };
            if !cache.contains_key(&ch) {
                if cache.len() >= 4096 {
                    cache.clear();
                }
                let mut glyph =
                    Surface::bgra(graphics.clone(), size as u32 + 2, size as u32 + 2, None)?;
                let mut utf8 = [0; 4];
                glyph.text(Point::default(), ch.encode_utf8(&mut utf8), &style)?;
                cache.insert(ch, glyph.into_bitmap()?);
            }
            let mask = &cache[&ch];
            canvas.draw_color_sprite(mask, mask.bounds().offset(x as f32, y as f32), color)?;
        }
    }
    canvas.into_bitmap()
}

// 선택한 팔레트의 균일한 채널 계단에 반올림합니다.
fn quantize(value: f32, levels: i32) -> u8 {
    let steps = (levels - 1) as f32;
    byte((value.clamp(0., 255.) / 255. * steps).round_ties_even() / steps * 255.)
}

// 흑백·웹세이프·RGB332·4단계 회색 팔레트의 원래 선택을 적용합니다.
fn palette(color: [f32; 3], kind: i32) -> [u8; 3] {
    let [r, g, b] = color;
    let lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
    match kind {
        0 => [if lum >= 128. { 255 } else { 0 }; 3],
        1 => [quantize(r, 6), quantize(g, 6), quantize(b, 6)],
        2 => [quantize(r, 8), quantize(g, 8), quantize(b, 4)],
        _ => [quantize(lum, 4); 3],
    }
}

// Bayer 행렬 또는 Floyd-Steinberg 뱀형 순서로 색상 양자화 오차를 분산시킵니다.
fn dithering(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let strength = percent(args, "strength", 100.);
    if strength == 0. {
        return Ok(source.clone());
    }
    let kind = i(args, "palette", 0);
    let mix = |p: Color, q: [u8; 3]| {
        [
            byte(lerp(p[0] as f32, q[0] as f32, strength)),
            byte(lerp(p[1] as f32, q[1] as f32, strength)),
            byte(lerp(p[2] as f32, q[2] as f32, strength)),
            p[3],
        ]
    };
    if i(args, "method", 0) == 1 {
        let matrix = [[0, 8, 2, 10], [12, 4, 14, 6], [3, 11, 1, 9], [15, 7, 13, 5]];
        return map(source, token, |p, x, y| {
            let bias = (matrix[(y & 3) as usize][(x & 3) as usize] as f32 / 16. - 0.5) * 36.;
            mix(
                p,
                palette(
                    [p[0] as f32 + bias, p[1] as f32 + bias, p[2] as f32 + bias],
                    kind,
                ),
            )
        });
    }
    let w = source.width as usize;
    let h = source.height as usize;
    let mut result = zeroes(source.bytes.len())?;
    let initial = |y: usize| {
        (0..w)
            .map(|x| {
                let p = get(source, x as i32, y as i32);
                [p[0] as f32, p[1] as f32, p[2] as f32]
            })
            .collect::<Vec<_>>()
    };
    let mut current = initial(0);
    let mut next = initial(1.min(h - 1));
    let serpentine = b(args, "serpentine", true);
    for y in 0..h {
        token.check()?;
        let direction = if serpentine && y % 2 == 1 { -1 } else { 1 };
        for x in 0..w {
            let x = if direction < 0 { w - 1 - x } else { x };
            let p = get(source, x as i32, y as i32);
            let color = current[x];
            let quant = palette(color, kind);
            put(&mut result, w, x, y, mix(p, quant));
            for (dx, dy, weight) in [
                (direction, 0, 7.),
                (-direction, 1, 3.),
                (0, 1, 5.),
                (direction, 1, 1.),
            ] {
                let offset = x as i32 + dx;
                if offset < 0 || offset >= w as i32 || y + dy >= h {
                    continue;
                }
                let target = if dy == 0 {
                    &mut current[offset as usize]
                } else {
                    &mut next[offset as usize]
                };
                for i in 0..3 {
                    target[i] =
                        (target[i] + (color[i] - quant[i] as f32) * weight / 16.).clamp(0., 255.);
                }
            }
        }
        std::mem::swap(&mut current, &mut next);
        if y + 2 < h {
            for (x, value) in next.iter_mut().enumerate() {
                let p = get(source, x as i32, (y + 2) as i32);
                *value = [p[0] as f32, p[1] as f32, p[2] as f32];
            }
        }
    }
    Bitmap::new(source.width, source.height, result)
}

// 원본 셀의 대표색으로 두 방향의 자수와 천 격자를 그립니다.
fn embroidery(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let size = i(args, "stitch_size", 10).clamp(2, 100);
    let colors = (n(args, "color_count", 16.)
        .clamp(2., 256.)
        .powf(1. / 3.)
        .ceil() as i32)
        .max(2);
    let fabric = argb(args, "fabric_color", 0xfff0_ebdc);
    let mut canvas = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    canvas.clear(fabric);
    let (w, h) = (source.width as i32, source.height as i32);
    let inset = size as f32 * 0.1;
    let thick = (size as f32 * 0.15).max(1.);
    for y in (0..h).step_by(size as usize) {
        token.check()?;
        for x in (0..w).step_by(size as usize) {
            let (right, bottom) = ((x + size).min(w), (y + size).min(h));
            let [r, g, b, _] = average(source, x, y, right, bottom);
            let [r, g, b] = [r, g, b].map(|v| quantize(v.floor(), colors));
            let style = Style {
                stroke: u32::from_le_bytes([b, g, r, 255]),
                fill: None,
                width: thick,
            };
            let (left, top, right, bottom) = (
                x as f32 + inset,
                y as f32 + inset,
                right as f32 - inset,
                bottom as f32 - inset,
            );
            canvas.line(Point::new(left, top), Point::new(right, bottom), style)?;
            canvas.line(Point::new(left, bottom), Point::new(right, top), style)?;
        }
    }
    if b(args, "show_grid", true) {
        let [_, r, g, b] = fabric.to_be_bytes();
        let grid = u32::from_be_bytes([
            80,
            r.saturating_sub(30),
            g.saturating_sub(30),
            b.saturating_sub(30),
        ]);
        for index in 0..=(w + size - 1) / size {
            let x = (index * size).min(w - 1) as f32;
            canvas.draw_aliased_line(Point::new(x, 0.), Point::new(x, h as f32), grid, 1.)?;
        }
        for index in 0..=(h + size - 1) / size {
            let y = (index * size).min(h - 1) as f32;
            canvas.draw_aliased_line(Point::new(0., y), Point::new(w as f32, y), grid, 1.)?;
        }
    }
    canvas.into_bitmap()
}

// 밝은 중심과 길이·개수를 지정할 수 있는 방사형 광선을 Screen 색으로 합성합니다.
fn glare(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let intensity = percent(args, "intensity", 80.);
    if intensity <= 0. {
        return Ok(source.clone());
    }
    let (w, h) = (source.width as f32, source.height as f32);
    let p = Point::new(
        w * percent(args, "position_x", 50.),
        h * percent(args, "position_y", 30.),
    );
    let r = w.hypot(h) * n(args, "radius", 30.).clamp(5., 100.) / 200.;
    let distance = w.hypot(h) * percent(args, "ray_length", 50.) * 0.5;
    let base = argb(args, "color", u32::MAX) & 0x00ff_ffff;
    let alpha = (intensity * 255.) as u32;
    let core = base | alpha << 24;
    let fade = base | ((alpha as f32 * 0.4) as u32) << 24;
    let mut canvas = Surface::bgra(
        graphics.clone(),
        source.width,
        source.height,
        Some(&source.bytes),
    )?;
    canvas.draw_radial(
        source.bounds(),
        p,
        r,
        &[core, fade, base],
        &[0., 0.4, 1.],
        14,
    )?;
    let count = i(args, "ray_count", 6).clamp(0, 12);
    if distance > 1. {
        for index in 0..count {
            token.check()?;
            let (dy, dx) = (index as f32 / count as f32 * std::f32::consts::TAU).sin_cos();
            let end = Point::new(p.x + dx * distance, p.y + dy * distance);
            canvas.draw_gradient_line(p, end, [core, base], r * 0.15, 14)?;
        }
    }
    canvas.into_bitmap()
}

// 원본 JPEG 효과의 루마·색차를 구합니다.
fn ycbcr(p: Color) -> [f32; 3] {
    let [r, g, b, _] = p.map(f32::from);
    [
        0.299 * r + 0.587 * g + 0.114 * b,
        128. - 0.168736 * r - 0.331264 * g + 0.5 * b,
        128. + 0.5 * r - 0.418688 * g - 0.081312 * b,
    ]
}

// 블록별 색차 번짐·양자화와 경계 링잉을 독립적으로 적용합니다.
fn jpeg_artifact(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let amount = percent(args, "compression", 62.);
    let bleed = percent(args, "chroma_bleed", 45.);
    let ringing = percent(args, "ringing", 28.);
    if amount <= 0.0001 && ringing <= 0.0001 {
        return Ok(source.clone());
    }
    let size = i(args, "block_size", 8).clamp(4, 32);
    let (w, h) = (source.width as i32, source.height as i32);
    let steps = [1. + amount * 22., 2. + amount * 38., 2. + amount * 38.];
    let weights = [
        amount * 0.16,
        0.15 + bleed * 0.70 + amount * 0.08,
        0.15 + bleed * 0.70 + amount * 0.08,
    ];
    let mut pixels = zeroes(source.bytes.len())?;
    for y in (0..h).step_by(size as usize) {
        token.check()?;
        for x in (0..w).step_by(size as usize) {
            let (right, bottom) = ((x + size).min(w), (y + size).min(h));
            let mut sum = [0.; 3];
            for sy in y..bottom {
                for sx in x..right {
                    for (at, ch) in sum.iter_mut().zip(ycbcr(get(source, sx, sy))) {
                        *at += ch;
                    }
                }
            }
            let scale = 1. / ((right - x) * (bottom - y)) as f32;
            for sy in y..bottom {
                for sx in x..right {
                    let p = get(source, sx, sy);
                    let current = ycbcr(p);
                    let [y, cb, cr] = std::array::from_fn(|i| {
                        (lerp(current[i], sum[i] * scale, weights[i]) / steps[i]).round_ties_even()
                            * steps[i]
                    });
                    let rgb = [
                        byte(y + 1.402 * (cr - 128.)),
                        byte(y - 0.344136 * (cb - 128.) - 0.714136 * (cr - 128.)),
                        byte(y + 1.772 * (cb - 128.)),
                        p[3],
                    ];
                    put(&mut pixels, w as usize, sx as usize, sy as usize, rgb);
                }
            }
        }
    }
    let compressed = Bitmap::new(source.width, source.height, pixels)?;
    if ringing <= 0.0001 {
        return Ok(compressed);
    }
    map(&compressed, token, |p, x, y| {
        let (x, y) = (x as i32, y as i32);
        if ![x % size, y % size]
            .into_iter()
            .any(|v| v <= 1 || v >= size - 2)
        {
            return p;
        }
        let l = |dx, dy| luminance(get(&compressed, x + dx, y + dy)) * 255.;
        let edge = (l(1, 0) - l(-1, 0) + l(0, 1) - l(0, -1)) * 0.25;
        let wave = ((x + y) as f32 * 0.82 + (x / size + y / size) as f32 * 1.7).sin();
        let strength = edge * wave * ringing * 0.32;
        [
            byte(p[0] as f32 + strength * 1.05),
            byte(p[1] as f32 + strength * 0.86),
            byte(p[2] as f32 - strength * 0.30),
            p[3],
        ]
    })
}

// 두 좌표에 대응하는 구름 덩어리의 밀도·빛·바닥 그림자를 누적합니다.
fn cloud_puff(x: f32, y: f32, cx: f32, cy: f32, radius: f32, layer: &mut [f32; 3]) {
    let dx = (x - cx) / (radius * 1.18);
    let raw = y - cy;
    let dy = raw / (radius * if raw < 0. { 0.96 } else { 0.70 });
    let d = dx.hypot(dy);
    if d >= 1. {
        return;
    }
    let puff = 1. - smooth(0.10, 1., d);
    let light = (0.72 - dx * 0.34 - dy * 0.58).clamp(0., 1.);
    let underside = (dy * 0.90 + 0.12).clamp(0., 1.);
    layer[0] = 1. - (1. - layer[0]) * (1. - puff);
    layer[1] = layer[1].max(puff * light);
    layer[2] = layer[2].max(puff * (1. - light) * underside);
}

// 주변 격자에서 본체와 위성 구름의 실제 하위 마스크만 수집합니다.
fn cloud_layer(x: f32, y: f32, size: f32, threshold: f32, seed: i32) -> [f32; 3] {
    let (cx, cy) = ((x / size).floor() as i32, (y / size).floor() as i32);
    let mut layer = [0.; 3];
    for yy in cy - 1..=cy + 1 {
        for xx in cx - 1..=cx + 1 {
            let hash = |d| random_xy(xx, yy, seed ^ d);
            if hash(0) < threshold {
                continue;
            }
            let px = (xx as f32 + 0.18 + hash(0x0713) * 0.64) * size;
            let py = (yy as f32 + 0.22 + hash(0x1731) * 0.52) * size;
            let radius = size * (0.28 + hash(0x2a51) * 0.20);
            cloud_puff(x, y, px, py, radius, &mut layer);
            if hash(0x3c17) > 0.32 {
                let (s, c) = (hash(0x49d3) * std::f32::consts::TAU).sin_cos();
                let offset = radius * (0.35 + hash(0x5123) * 0.40);
                cloud_puff(
                    x,
                    y,
                    px + c * offset,
                    py + s * offset * 0.72,
                    radius * (0.42 + hash(0x6891) * 0.28),
                    &mut layer,
                );
            }
        }
    }
    layer
}

// 원본 두 구름층과 고도, 햇빛·부드러움·침식 강도를 합성합니다.
fn clouds(source: &Bitmap, args: &Value, token: &Cancellation) -> HostResult<Bitmap> {
    let coverage = percent(args, "coverage", 55.);
    if coverage <= 0.0001 {
        return Ok(source.clone());
    }
    let scale = percent(args, "scale", 72.);
    let height = percent(args, "heightBias", 62.);
    let softness = percent(args, "softness", 64.);
    let sun = percent(args, "sunlight", 38.);
    let cell = 36. + scale * 140.;
    let detail = (cell * 0.52).max(18.);
    let warp = 0.0045 + (1. - scale) * 0.012;
    let amplitude = 10. + scale * 40.;
    let erosion = 0.010 + (1. - scale) * 0.020;
    let spawn = 0.82 - coverage * 0.45;
    map(source, token, |p, x, y| {
        let (x, y) = (x as f32, y as f32);
        let u = if source.width > 1 {
            x / (source.width - 1) as f32
        } else {
            0.
        };
        let v = if source.height > 1 {
            y / (source.height - 1) as f32
        } else {
            0.
        };
        let vertical = 1. - smooth(0.20 + height * 0.55, 1., v);
        let sx = x
            + (fractal(x * warp + 4.7, y * warp * 0.92 - 2.1, 3, 2.02, 0.56, 1411) * 2. - 1.)
                * amplitude;
        let sy = y
            + (fractal(x * warp * 0.88 - 6.4, y * warp + 3.6, 3, 2.10, 0.54, 2311) * 2. - 1.)
                * amplitude
                * 0.65;
        let [m, ml, ms] = cloud_layer(sx, sy, cell, spawn, 3571);
        let [d, dl, ds] = cloud_layer(
            sx + cell * 0.24,
            sy - cell * 0.15,
            detail,
            spawn + 0.08,
            5171,
        );
        let field = 1. - (1. - m) * (1. - d * 0.72);
        let breakup = 1.
            - (fractal(sx * erosion - 3.2, sy * erosion + 5.9, 3, 2., 0.56, 6211) * 2. - 1.).abs();
        let curls = fractal(
            sx * erosion * 2.2 + 11.3,
            sy * erosion * 1.9 - 7.6,
            2,
            2.12,
            0.58,
            7351,
        );
        let bank = 0.5 + 0.5 * (u * 5.6 + v * 1.7 + 0.8).sin();
        let shape = (field * (0.72 + 0.22 * breakup + 0.10 * curls) + bank * 0.07).clamp(0., 1.);
        let threshold = 0.30 - coverage * 0.18 - vertical * 0.08;
        let mask =
            smooth(threshold, 0.84, shape * (0.70 + 0.30 * vertical)).powf(1.45 - softness * 0.95);
        let bias = (0.68 + (0.78 - u) * 0.42 + (0.40 - v) * 0.74).clamp(0., 1.);
        let lighter = sun * mask * (0.18 + 0.34 * ml.max(dl * 0.88) + 0.18 * bias);
        let shade = mask * (0.08 + 0.22 * ms.max(ds * 0.92)) * (0.90 - sun * 0.20);
        let body = 0.79 + 0.12 * shape + 0.05 * breakup;
        let haze = coverage * vertical * (0.006 + 0.016 * shape);
        let blend = mask * (0.52 + coverage * 0.34);
        let [r, g, b] = std::array::from_fn(|i| {
            let cloud = (body + [0., 0.03, 0.08][i] - shade * [1., 0.94, 0.84][i]
                + lighter * [1.06, 1., 0.82][i])
                .clamp(0., 1.);
            byte(
                lerp(
                    lerp(p[i] as f32 / 255., [0.84, 0.89, 0.95][i], haze),
                    cloud,
                    blend,
                ) * 255.,
            )
        });
        [r, g, b, p[3]]
    })
}

// 한 물감 방울의 불규칙한 원형 피복률을 반환합니다.
fn droplet(x: f32, y: f32, cx: f32, cy: f32, radius: f32, seed: i32) -> f32 {
    let edge = random_xy((cx * 0.25) as i32, (cy * 0.25) as i32, seed);
    let radius = radius * (0.78 + edge * 0.34);
    1. - smooth(radius * 0.22, radius, (x - cx).hypot(y - cy))
}

// 서로 다른 격자 형태의 잉크 분무·미스트·주요 날림 영역을 계산합니다.
fn splat(x: f32, y: f32, size: f32, radius: f32, density: f32, seed: i32, kind: u8) -> f32 {
    let (cx, cy) = ((x / size).floor() as i32, (y / size).floor() as i32);
    let mut best = 0f32;
    for yy in cy - 1..=cy + 1 {
        for xx in cx - 1..=cx + 1 {
            let hash = |d| random_xy(xx, yy, seed ^ d);
            if hash(0) > density {
                continue;
            }
            let (ox, oy, scale, variance) = match kind {
                0 => (177, 571, 0.42, 0.95),
                1 => (157, 389, 0.48, 0.92),
                _ => (223, 521, 0.65, 0.90),
            };
            let (px, py) = ((xx as f32 + hash(ox)) * size, (yy as f32 + hash(oy)) * size);
            let radius = radius * (scale + hash([887, 701, 883][kind as usize]) * variance);
            if kind == 0 {
                best = best.max(1. - smooth(radius * 0.28, radius, (x - px).hypot(y - py)));
            } else {
                best = best.max(droplet(
                    x,
                    y,
                    px,
                    py,
                    radius,
                    seed ^ if kind == 1 { 911 } else { 1291 },
                ));
            }
            if kind == 1 {
                for k in 0..3 {
                    let chance = random_xy(xx * 17 + k, yy * 19 - k, seed ^ 1237);
                    if chance > 0.82 {
                        continue;
                    }
                    let (dy, dx) = (random_xy(xx * 23 + k, yy * 29 + k, seed ^ 1601)
                        * std::f32::consts::TAU)
                        .sin_cos();
                    let dist =
                        radius * (0.32 + random_xy(xx * 31 + k, yy * 37 + k, seed ^ 1907) * 1.12);
                    best = best.max(droplet(
                        x,
                        y,
                        px + dx * dist,
                        py + dy * dist * (0.72 + chance * 0.55),
                        radius * (0.16 + chance * 0.32),
                        seed ^ (2401 + k),
                    ));
                }
            }
        }
    }
    best
}

// 세로 잉크의 머리와 꼬리, 고인 끝을 원래 거리 비율로 구성합니다.
fn drips(
    x: f32,
    y: f32,
    height: f32,
    cell: f32,
    probability: f32,
    length: f32,
    spread: f32,
    seed: i32,
    blood: bool,
) -> f32 {
    if length < 0. {
        return 0.;
    }
    let col = (x / cell).floor() as i32;
    let support = if blood { 2 } else { 1 };
    let mut best = 0f32;
    for c in col - support..=col + support {
        let hash = |i, d| random_xy(c, i, seed ^ d);
        if hash(0, 0) > probability {
            continue;
        }
        let (base, start, len, w) = if blood {
            (
                (c as f32 + hash(1, 191)) * cell,
                hash(2, 487) * height * 0.58,
                (0.12 + length * 0.9) * (0.36 + hash(3, 761) * 0.88) * height,
                (1.15 + spread * 3.8) * (0.68 + hash(4, 1033) * 0.85),
            )
        } else {
            (
                (c as f32 + hash(1, 211)) * cell,
                hash(2, 419) * height * 0.75,
                (0.08 + length * 0.85) * (0.4 + hash(3, 677) * 0.9) * height,
                (0.9 + spread * 3.2) * (0.65 + hash(4, 991) * 0.95),
            )
        };
        let dy = y - start;
        if dy < 0. || dy > len {
            continue;
        }
        let sway = (hash(5, 1327) * 2. - 1.) * spread * 5.5;
        let lane = if blood {
            base + (dy * (0.012 + hash(6, 1607) * 0.035) + hash(7, 1931) * std::f32::consts::TAU)
                .sin()
                * sway
                + dy * sway * 0.018
        } else {
            base
        };
        let dx = (x - lane).abs();
        let line = 1. - smooth(w * 0.45, w, dx);
        if line <= 0. {
            continue;
        }
        let fade = 1. - smooth(0., len, dy);
        let (core, tip) = if blood {
            (
                line * (0.48 + 0.52 * fade),
                (1. - smooth(w * 0.24, w * 1.75, dx.hypot((dy - len) * 0.52f32.sqrt()))) * 0.92,
            )
        } else {
            (
                line * (0.55 + 0.45 * fade),
                (1. - smooth(w * 0.20, w * 1.6, dx.hypot((dy - len) * 0.55f32.sqrt()))) * 0.90,
            )
        };
        let shoulder = if blood {
            (1. - smooth(w * 0.20, w * 1.9, (x - base).hypot(dy * 0.7f32.sqrt()))) * 0.38
        } else {
            0.
        };
        best = best.max(core.max(tip).max(shoulder));
    }
    best
}

// 잉크 번짐과 종이색 희미해짐을 일반·적색 효과의 기존 옵션으로 분리합니다.
fn splash_overlay(
    source: &Bitmap,
    args: &Value,
    blood: bool,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let amount = percent(
        args,
        if blood { "splash_amount" } else { "ink_amount" },
        if blood { 52. } else { 55. },
    );
    let length = percent(args, "drip_length", if blood { 48. } else { 45. });
    let spread = percent(args, "spread", if blood { 42. } else { 35. });
    let paper = if blood {
        0.
    } else {
        percent(args, "paper_fade", 20.)
    };
    let darkness = percent(args, "darkness", 58.);
    let wet = percent(args, "wet_shine", 30.);
    if amount <= 0.0001 && paper <= 0.0001 {
        return Ok(source.clone());
    }
    let seed = (uuid::Uuid::new_v4().as_u128() & 0x7fff_ffff) as i32;
    map(source, token, |p, ix, iy| {
        let (x, y) = (ix as f32, iy as f32);
        let mut rgb = [p[0] as f32, p[1] as f32, p[2] as f32];
        if blood {
            let splash = splat(
                x,
                y,
                18. + (1. - spread) * 20.,
                5.5 + spread * 15.5,
                0.025 + amount * 0.16,
                seed ^ 991,
                1,
            );
            let spray = splat(
                x,
                y,
                10. + (1. - spread) * 10.,
                0.85 + spread * 2.5,
                0.035 + amount * 0.22,
                seed ^ 2081,
                2,
            );
            let drip = drips(
                x,
                y,
                source.height as f32,
                16. + (1. - spread) * 18.,
                0.08 + amount * 0.26,
                length,
                spread,
                seed ^ 4201,
                true,
            );
            let mist = random_xy(ix as i32, iy as i32, seed ^ 6311).powi(24)
                * amount
                * (0.18 + spread * 0.45);
            let mask = (splash * 0.98 + spray * 0.58 + drip * 0.88 + mist * 0.32).clamp(0., 1.)
                * (0.52 + amount * 0.48);
            if mask > 0.0001 {
                let pooled = ((splash - 0.32).max(0.) * (0.85 + darkness * 0.35)).max(drip * 0.28);
                let dark_mix = (darkness * 0.72 + pooled * 0.55).clamp(0., 1.);
                let coverage = (mask + splash * 0.12).clamp(0., 1.);
                let absorb = (pooled * 0.24 + darkness * mask * 0.16).clamp(0., 0.42);
                let glow = smooth(
                    0.76,
                    0.985,
                    random_xy((x * 0.28) as i32, (y * 0.28) as i32, seed ^ 7607),
                ) * smooth(0.22, 0.82, splash.max(drip))
                    * wet
                    * (0.25 + 0.75 * splash.max(drip));
                for i in 0..3 {
                    let target = lerp([198., 24., 26.][i], [78., 6., 10.][i], dark_mix);
                    let absorbed =
                        lerp(rgb[i], target, coverage) * (1. - absorb * [0.18, 0.34, 0.38][i]);
                    rgb[i] = lerp(
                        absorbed,
                        [255., 132., 122.][i],
                        glow * [0.24, 0.20, 0.14][i],
                    );
                }
            }
        } else {
            if paper > 0.0001 {
                let grain = (random_xy(ix as i32, iy as i32, seed ^ 131) * 2. - 1.) * paper * 8.;
                let target = luminance(p) * 255. + 9. * paper + grain;
                for i in 0..3 {
                    rgb[i] = lerp(rgb[i], target + if i == 2 { 4. } else { 0. }, paper * 0.48);
                }
            }
            let splash = splat(
                x,
                y,
                14. + (1. - spread) * 16.,
                3.6 + spread * 11.5,
                0.04 + amount * 0.25,
                seed ^ 991,
                0,
            );
            let drip = drips(
                x,
                y,
                source.height as f32,
                12. + (1. - spread) * 24.,
                0.12 + amount * 0.42,
                length,
                spread,
                seed ^ 3701,
                false,
            );
            let speckle = random_xy(ix as i32, iy as i32, seed ^ 5239).powi(26) * amount * 0.85;
            let mask = (splash * 0.9 + drip * 0.85 + speckle).clamp(0., 1.) * amount;
            if mask > 0.0001 {
                let bleed = (splash - 0.25).max(0.) * 0.3;
                for i in 0..3 {
                    rgb[i] = lerp(rgb[i], [11., 11., 15.][i] + bleed * [10., 8., 12.][i], mask);
                }
            }
        }
        [byte(rgb[0]), byte(rgb[1]), byte(rgb[2]), p[3]]
    })
}

// 장식 테두리의 네 연속 띠를 같은 캔버스 좌표로 구성합니다.
fn strips(width: f32, height: f32, pad: f32) -> [Rect; 4] {
    [
        Rect::new(0., 0., width, pad),
        Rect::new(0., height - pad, width, height),
        Rect::new(0., pad, pad, height - pad),
        Rect::new(width - pad, pad, width, height - pad),
    ]
}

// 같은 스키아 원본 위에 테두리 선을 그리는 스트로크를 준비합니다.
fn outline(color: u32, width: f32) -> Style {
    Style {
        stroke: color,
        fill: None,
        width,
    }
}

// 채널에 동일 밝기 비율을 적용하면서 원래 투명도를 보존합니다.
fn tone(color: u32, value: f32, light: bool) -> u32 {
    let [a, r, g, b] = color.to_be_bytes();
    let map = |x| {
        if light {
            byte(lerp(f32::from(x), 255., value))
        } else {
            byte(f32::from(x) * (1. - value))
        }
    };
    u32::from_be_bytes([a, map(r), map(g), map(b)])
}

// 원본 장식 부채를 네 방향의 반원과 방사선으로 그립니다.
fn deco_fan(
    canvas: &mut Surface,
    p: Point,
    start: f32,
    radius: f32,
    rays: i32,
    accent: u32,
) -> HostResult<()> {
    let arc: Vec<_> = (0..=36)
        .map(|s| {
            let (dy, dx) = (start + std::f32::consts::PI * s as f32 / 36.).sin_cos();
            Point::new(p.x + dx * radius, p.y + dy * radius)
        })
        .collect();
    canvas.polyline(&arc, true, fill(accent & 0x00ff_ffff | 0x2800_0000))?;
    canvas.polyline(&arc, false, outline(accent, 1.5))?;
    for index in 0..=rays {
        let (dy, dx) = (start + std::f32::consts::PI * index as f32 / rays as f32).sin_cos();
        canvas.line(
            p,
            Point::new(p.x + dx * radius, p.y + dy * radius),
            outline(accent, 1.5),
        )?;
    }
    Ok(())
}

// 황금색 아르데코 부채와 원래의 바깥·안쪽 직선 장식을 적용합니다.
fn art_deco(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 64).clamp(20, 300) as u32;
    let (width, height) = (source.width + pad * 2, source.height + pad * 2);
    let (w, h, p) = (width as f32, height as f32, pad as f32);
    let space = n(args, "fan_spacing", 80.).clamp(30., 200.);
    let rays = i(args, "fan_rays", 7).clamp(3, 12);
    let accent = argb(args, "accent_color", 0xffd4_af37);
    let bg = argb(args, "bg_color", 0xff0f_0f19);
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    canvas.clear(bg);
    let mut x = p;
    while x <= w - p {
        token.check()?;
        deco_fan(
            &mut canvas,
            Point::new(x, p * 0.5),
            std::f32::consts::PI,
            p * 0.65,
            rays,
            accent,
        )?;
        deco_fan(
            &mut canvas,
            Point::new(x, h - p * 0.5),
            0.,
            p * 0.65,
            rays,
            accent,
        )?;
        x += space;
    }
    let mut y = p;
    while y <= h - p {
        token.check()?;
        deco_fan(
            &mut canvas,
            Point::new(p * 0.5, y),
            std::f32::consts::FRAC_PI_2,
            p * 0.65,
            rays,
            accent,
        )?;
        deco_fan(
            &mut canvas,
            Point::new(w - p * 0.5, y),
            -std::f32::consts::FRAC_PI_2,
            p * 0.65,
            rays,
            accent,
        )?;
        y += space;
    }
    for d in [2., 6., p - 2.] {
        canvas.rectangle(Rect::new(d, d, w - d, h - d), 0., outline(accent, 2.))?;
    }
    if b(args, "inner_lines", true) {
        for d in [p * 0.25, p * 0.75] {
            canvas.rectangle(
                Rect::new(d, d, w - d, h - d),
                0.,
                outline(accent & 0xff_ffff | 0x6400_0000, 1.),
            )?;
        }
    }
    let d = p * 0.3;
    for (x, y) in [(4., 4.), (w - 4., 4.), (4., h - 4.), (w - 4., h - 4.)] {
        canvas.polyline(
            &[
                Point::new(x, y - d),
                Point::new(x + d, y),
                Point::new(x, y + d),
                Point::new(x - d, y),
            ],
            true,
            outline(accent, 1.5),
        )?;
    }
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    canvas.into_bitmap()
}

// 두 위상차 사인 모양의 끈을 실제 테두리 띠 안에서만 교차시킵니다.
fn celtic(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 52).clamp(16, 200) as u32;
    let (width, height) = (source.width + pad * 2, source.height + pad * 2);
    let (w, h, p) = (width as f32, height as f32, pad as f32);
    let strand = p * n(args, "strand_width", 35.).clamp(10., 80.) / 100.;
    let knot = argb(args, "knot_color", 0xffb4_8c3c);
    let bg = argb(args, "bg_color", 0xff23_3719);
    let draw_outline = b(args, "outline_strands", true);
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    for (index, band) in strips(w, h, p).into_iter().enumerate() {
        token.check()?;
        canvas.rectangle(band, 0., fill(bg))?;
        let horizontal = index < 2;
        let length = if horizontal {
            band.width()
        } else {
            band.height()
        };
        let center = band.center();
        let cell = p * 1.2;
        let segments = ((length / cell) as usize + 1).max(2) * 8;
        canvas.clip(band, |canvas| -> HostResult<()> {
            for line in 0..2 {
                let points: Vec<_> = (0..=segments)
                    .map(|index| {
                        let x = index as f32 * length / segments as f32;
                        let y = (x / cell * std::f32::consts::TAU
                            + line as f32 * std::f32::consts::PI)
                            .sin()
                            * p
                            * 0.25;
                        if horizontal {
                            Point::new(band.left + x, center.y + y)
                        } else {
                            Point::new(center.x + y, band.top + x)
                        }
                    })
                    .collect();
                if draw_outline {
                    canvas.polyline(&points, false, outline(tone(bg, 0.3, false), strand + 3.))?;
                }
                canvas.polyline(&points, false, outline(knot, strand))?;
            }
            Ok(())
        })?;
    }
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "inner_line", true) {
        let d = p - 1.25;
        canvas.rectangle(Rect::new(d, d, w - d, h - d), 0., outline(knot, 2.5))?;
    }
    canvas.rectangle(Rect::new(1., 1., w - 1., h - 1.), 0., outline(knot, 2.))?;
    canvas.into_bitmap()
}

// 철사 마름모의 반복 셀과 선택적 윗면 하이라이트를 네 면에 그립니다.
fn chain(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 52).clamp(16, 250) as u32;
    let (width, height) = (source.width + pad * 2, source.height + pad * 2);
    let (w, h, p) = (width as f32, height as f32, pad as f32);
    let cell = n(args, "cell_size", 20.).clamp(8., 60.);
    let half = cell * 0.5;
    let thickness = n(args, "wire_width", 2.5).clamp(1., 8.);
    let wire = argb(args, "wire_color", 0xffaa_afb4);
    let high = b(args, "highlight", true);
    let light = tone(wire, 0.4, true);
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    canvas.clear(argb(args, "bg_color", 0xff23_2830));
    for band in strips(w, h, p) {
        canvas.clip(band, |canvas| -> HostResult<()> {
            let mut y = band.top - 2. * cell;
            while y <= band.bottom + 2. * cell {
                token.check()?;
                let mut x = band.left - 2. * cell;
                while x <= band.right + 2. * cell {
                    let points = [
                        Point::new(x - half, y),
                        Point::new(x, y - half),
                        Point::new(x + half, y),
                        Point::new(x, y + half),
                    ];
                    canvas.polyline(&points, true, outline(wire, thickness))?;
                    if high {
                        canvas.polyline(&points[..3], false, outline(light, thickness * 0.5))?;
                    }
                    x += cell;
                }
                y += cell;
            }
            Ok(())
        })?;
    }
    let d = p - 1.;
    canvas.rectangle(
        Rect::new(d, d, w - d, h - d),
        0.,
        outline(tone(wire, 0.3, false), thickness * 1.5),
    )?;
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    canvas.into_bitmap()
}

// 큰 원본의 안쪽 영역은 건너뛰고 실제 장식 테두리 픽셀만 계산합니다.
fn procedural_border(
    g: &Arc<Graphics>,
    source: &Bitmap,
    pad: u32,
    token: &Cancellation,
    paint: impl Fn(u32, u32, u32, u32) -> Color,
) -> HostResult<Surface> {
    let (w, h) = (source.width + 2 * pad, source.height + 2 * pad);
    let mut bytes = zeroes(crate::image::skia::size(w, h)?)?;
    for y in 0..h {
        token.check()?;
        let full = y < pad || y >= h - pad;
        let ranges = if full {
            [0..w, 0..0]
        } else {
            [0..pad, w - pad..w]
        };
        for range in ranges {
            for x in range {
                put(
                    &mut bytes,
                    w as usize,
                    x as usize,
                    y as usize,
                    paint(x, y, w, h),
                );
            }
        }
    }
    Surface::bgra(g.clone(), w, h, Some(&bytes))
}

// 바깥 픽셀부터 원본 영역의 가장 가까운 점까지의 상대 거리를 구합니다.
fn border_ratio(x: u32, y: u32, w: u32, h: u32, pad: u32) -> f32 {
    let distance =
        |point, max| point as f32 - (point as f32).clamp(pad as f32, (max - pad - 1) as f32);
    (distance(x, w).hypot(distance(y, h)) / pad as f32).clamp(0., 1.)
}

// 금속의 아홉 밝기 구간과 베벨 방향에 따라 원본 크롬 표면을 생성합니다.
fn chrome(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 36).clamp(4, 300) as u32;
    let reflect = percent(args, "reflectivity", 80.);
    let bevel = percent(args, "bevel_strength", 70.);
    let tint = argb(args, "tint_color", 0xffc8_cdd2).to_be_bytes();
    let stops = [
        (0., 0.15),
        (0.10, 0.80),
        (0.22, 0.48),
        (0.38, 0.12),
        (0.52, 0.72),
        (0.68, 0.90),
        (0.80, 0.55),
        (0.90, 0.22),
        (1., 0.35),
    ];
    let mut canvas = procedural_border(g, source, pad, token, |x, y, w, h| {
        let t = border_ratio(x, y, w, h, pad);
        let v = stops
            .windows(2)
            .find(|pair| t <= pair[1].0)
            .map_or(0.5, |pair| {
                let [(p, a), (q, b)] = [pair[0], pair[1]];
                lerp(0.5, lerp(a, b, (t - p) / (q - p)), reflect)
            });
        let inside_x = (pad..w - pad).contains(&x);
        let inside_y = (pad..h - pad).contains(&y);
        let edge = if inside_x && y < pad {
            0.5
        } else if inside_x && y >= h - pad {
            -0.4
        } else if inside_y && x < pad {
            0.2
        } else if inside_y && x >= w - pad {
            -0.2
        } else {
            0.
        };
        let brightness = (v + edge * bevel * 0.12).clamp(0., 1.) * 255. / 200.;
        [
            byte(tint[1] as f32 * brightness),
            byte(tint[2] as f32 * brightness),
            byte(tint[3] as f32 * brightness),
            255,
        ]
    })?;
    let p = pad as f32;
    let (w, h) = (source.width as f32 + 2. * p, source.height as f32 + 2. * p);
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "inner_line", true) {
        let d = p - 0.5;
        canvas.rectangle(Rect::new(d, d, w - d, h - d), 0., outline(0xff28_282d, 1.))?;
    }
    if b(args, "outer_line", true) {
        canvas.rectangle(
            Rect::new(0.75, 0.75, w - 0.75, h - 0.75),
            0.,
            outline(0xff14_1416, 1.5),
        )?;
    }
    canvas.into_bitmap()
}

// 두 원본 결정 주파수와 맑은 알파, 선택적 광점으로 얼음 테두리를 만듭니다.
fn frost_border(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 55).clamp(10, 300) as u32;
    let crystal = percent(args, "crystallization", 65.);
    let transparency = n(args, "transparency", 25.).clamp(0., 80.) / 100.;
    let ice = argb(args, "ice_color", 0xffc8_e1ff).to_be_bytes();
    let seed = 4519;
    let mut canvas = procedural_border(g, source, pad, token, |x, y, w, h| {
        let t = border_ratio(x, y, w, h, pad);
        let (x, y) = (x as f32, y as f32);
        let body = fractal(x * 0.02, y * 0.02, 4, 2.5, 0.45, seed)
            + fractal(x * 0.08, y * 0.08, 3, 2., 0.5, seed ^ 0x3f) * 0.5;
        let facets = if crystal > 0. {
            body.clamp(0., 1.).powf(1. - crystal * 0.7)
        } else {
            body
        };
        let spec = smooth(0.55, 0.75, facets);
        let vein = smooth(0.2, 0.35, body);
        let [r, g, b] = std::array::from_fn(|i| {
            byte(
                lerp(ice[i + 1] as f32, 255., spec * [0.6, 0.5, 0.35][i])
                    - vein * [0.12, 0.06, 0.][i] * 255.,
            )
        });
        let alpha = lerp(1. - transparency, 1., smooth(0., 0.5, t)) * (0.85 + facets * 0.15);
        [r, g, b, byte(alpha * 255.)]
    })?;
    let (w, h) = (source.width + pad * 2, source.height + pad * 2);
    let p = pad as f32;
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "sparkle", true) {
        for i in 0..((w + h) / 12) as i32 {
            token.check()?;
            let x = (random_xy(i, seed ^ 0xaa, seed) * w as f32) as u32;
            let y = (random_xy(i, seed ^ 0xbb, seed ^ 0x11) * h as f32) as u32;
            if (pad..w - pad).contains(&x) && (pad..h - pad).contains(&y) {
                continue;
            }
            let t = random_xy(i, seed ^ 0xcc, seed ^ 0x22);
            let (x, y) = (x as f32, y as f32);
            let rad = 0.8 + t * 2.2;
            canvas.ellipse(
                circle(Point::new(x, y), rad),
                fill(0xff_ffff | (((140. + t * 115.) as u32) << 24)),
            )?;
            if t > 0.5 {
                let p = rad * 2.5;
                let brush = outline(0xff_ffff | (((80. + t * 80.) as u32) << 24), 0.5);
                canvas.line(Point::new(x - p, y), Point::new(x + p, y), brush)?;
                canvas.line(Point::new(x, y - p), Point::new(x, y + p), brush)?;
            }
        }
    }
    canvas.into_bitmap()
}

// 용암 균열·암석 안료와 색을 낸 스키아 잔불을 테두리에 추가합니다.
fn lava(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 56).clamp(12, 300) as u32;
    let density = n(args, "crack_density", 60.).clamp(10., 100.) / 100.;
    let glow = n(args, "glow_intensity", 70.).clamp(10., 100.) / 100.;
    let rock = argb(args, "rock_color", 0xff1e_1916).to_be_bytes();
    let flame = argb(args, "lava_color", 0xffff_500a);
    let lava = flame.to_be_bytes();
    let scale = 0.04 + density * 0.06;
    let seed = 8371;
    let mut canvas = procedural_border(g, source, pad, token, |xx, yy, _, _| {
        let (x, y) = (xx as f32 * scale, yy as f32 * scale);
        let n = fractal(x, y, 4, 2., 0.5, seed)
            .abs()
            .min(fractal(x * 1.7 + 100., y * 1.7 + 200., 3, 2., 0.5, seed ^ 0x55).abs());
        let crack = 1. - smooth(0., 0.08 + density * 0.12, n);
        let noise = (random_xy(xx as i32, yy as i32, seed ^ 0x77) * 0.15 - 0.075) * 255.;
        let light = (crack - 0.7).max(0.) / 0.3 * glow * 255.;
        let [r, g, b] = std::array::from_fn(|i| {
            byte(
                lerp(rock[i + 1] as f32 + noise, lava[i + 1] as f32, crack * glow)
                    + light * [0.6, 0.3, 0.05][i],
            )
        });
        [r, g, b, 255]
    })?;
    let (w, h) = (source.width + pad * 2, source.height + pad * 2);
    if b(args, "ember_sparks", true) {
        for i in 0..((w + h) / 8) as i32 {
            token.check()?;
            let x = random_xy(i, 0, seed ^ 0xab) * w as f32;
            let y = random_xy(0, i, seed ^ 0xcd) * h as f32;
            if (pad as f32..(w - pad) as f32).contains(&x)
                && (pad as f32..(h - pad) as f32).contains(&y)
            {
                continue;
            }
            if fractal(x * scale, y * scale, 4, 2., 0.5, seed).abs() > 0.15 {
                continue;
            }
            let v = random_xy(i, i, seed ^ 0xef);
            let color = u32::from_be_bytes([
                byte(150. + 100. * v),
                byte(255. * (0.8 + v * 0.2)),
                byte(180. * v),
                byte(40. * v),
            ]);
            canvas.draw_blurred_circle(Point::new(x, y), 1. + 2. * v, color, 2.)?;
        }
    }
    let p = pad as f32;
    let target = source.bounds().offset(p, p);
    canvas.draw_masked_rect(
        target,
        flame & 0xff_ffff | (((60. * glow) as u32) << 24),
        4.,
        6.,
    )?;
    canvas.image(source, source.bounds(), target, 255)?;
    canvas.into_bitmap()
}

// 정해진 알파를 덧붙이고 RGB는 테두리 색의 원본 값을 보존합니다.
fn alpha(color: u32, value: f32) -> u32 {
    color & 0xff_ffff | ((value.clamp(0., 255.) as u32) << 24)
}

// 원본 회로판의 한 면에 신호선·분기·스루홀과 부드러운 광채를 그립니다.
fn circuit(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "border_size", 64).clamp(20, 300) as u32;
    let (width, height) = (source.width + 2 * pad, source.height + 2 * pad);
    let (w, h, p) = (width as f32, height as f32, pad as f32);
    let density = n(args, "trace_density", 55.).clamp(10., 100.) / 100.;
    let board = argb(args, "board_color", 0xff0c_3a20);
    let copper = argb(args, "trace_color", 0xffb8_7333);
    let glow = b(args, "glow", true);
    let trace = (p * 0.045).max(1.5);
    let radius = trace * 1.8;
    let grid = (p * 0.22).max(6.).floor();
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    for (index, band) in strips(w, h, p).into_iter().enumerate() {
        canvas.rectangle(band, 0., fill(board))?;
        let horizontal = index < 2;
        let (length, cross) = if horizontal {
            (band.width(), band.height())
        } else {
            (band.height(), band.width())
        };
        let seed = 8157 ^ [0x1a, 0x2b, 0x3c, 0x4d][index];
        let point = |a, c| {
            if horizontal {
                Point::new(band.left + a, band.top + c)
            } else {
                Point::new(band.left + c, band.top + a)
            }
        };
        canvas.clip(band, |canvas| -> HostResult<()> {
            for t in 0..(length / grid * density) as i32 + 1 {
                token.check()?;
                let (r, s, u) = (
                    random_xy(t, seed, seed ^ 0x7f),
                    random_xy(t, seed ^ 0x13, seed),
                    random_xy(t, seed ^ 0x31, seed ^ 0x55),
                );
                let a = r * length;
                let c = s * cross * 0.85 + cross * 0.05;
                let l = (0.15 + u * 0.65) * length * 0.5;
                let start = point(a, c);
                let finish = point((a + l).min(length - 1.), c);
                if glow {
                    canvas.draw_masked_line(
                        start,
                        finish,
                        alpha(copper, 45.),
                        trace * 3.5,
                        trace * 1.5,
                    )?;
                }
                canvas.line(start, finish, outline(copper, trace))?;
                canvas.ellipse(circle(start, radius), fill(copper))?;
                canvas.ellipse(circle(finish, radius * 0.85 * 1.5), fill(copper))?;
                canvas.ellipse(circle(finish, radius * 0.85 * 0.65), fill(board))?;
                let fourth = random_xy(t, seed ^ 0x9a, seed ^ 0xcf);
                if fourth < 0.4 && l > grid * 1.5 {
                    let a = a + l * 0.5;
                    let end = point(
                        a,
                        c + if fourth < 0.2 { -1. } else { 1. } * grid * (0.5 + u * 0.8),
                    );
                    canvas.line(point(a, c), end, outline(copper, trace))?;
                    canvas.ellipse(circle(end, radius * 0.9), fill(copper))?;
                }
            }
            Ok(())
        })?;
    }
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "inner_line", true) {
        let d = p - trace * 0.4;
        canvas.rectangle(
            Rect::new(d, d, w - d, h - d),
            0.,
            outline(alpha(copper, 200.), trace * 0.8),
        )?;
    }
    canvas.into_bitmap()
}

// 붉은 프레임의 방향별 광택과 양 끝 선을 서로 독립적으로 표시합니다.
fn crimson(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "size", 12).clamp(2, 60) as u32;
    let (width, height) = (source.width + 2 * pad, source.height + 2 * pad);
    let (w, h, p) = (width as f32, height as f32, pad as f32);
    let color = argb(args, "color", 0xff99_0012);
    let dark = tone(color, 0.5, false);
    let light = tone(color, 0.3, true);
    let glow = percent(args, "glow_strength", 50.);
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    canvas.clear(color);
    if glow > 0. {
        let d = p * 0.7;
        let inside = p * 0.4;
        let transparent = alpha(color, 0.);
        let gradients = [
            (
                Rect::new(0., 0., w, d),
                Point::new(0., 0.),
                Point::new(0., d),
                alpha(dark, 200. * glow),
            ),
            (
                Rect::new(0., h - d, w, h),
                Point::new(0., h),
                Point::new(0., h - d),
                alpha(dark, 200. * glow),
            ),
            (
                Rect::new(0., 0., d, h),
                Point::new(0., 0.),
                Point::new(d, 0.),
                alpha(dark, 180. * glow),
            ),
            (
                Rect::new(w - d, 0., w, h),
                Point::new(w, 0.),
                Point::new(w - d, 0.),
                alpha(dark, 180. * glow),
            ),
            (
                Rect::new(p, p - inside, w - p, p),
                Point::new(0., p),
                Point::new(0., p - inside),
                alpha(light, 120. * glow),
            ),
            (
                Rect::new(p, h - p, w - p, h - p + inside),
                Point::new(0., h - p),
                Point::new(0., h - p + inside),
                alpha(light, 120. * glow),
            ),
        ];
        for (rect, a, b, start) in gradients {
            token.check()?;
            canvas.draw_linear(rect, a, b, &[start, transparent], &[0., 1.], 3)?;
        }
    }
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "inner_line", true) {
        let d = p - 0.5;
        canvas.rectangle(
            Rect::new(d, d, w - d, h - d),
            0.,
            outline(alpha(light, 180.), 1.),
        )?;
    }
    if b(args, "outer_line", true) {
        canvas.rectangle(
            Rect::new(0.5, 0.5, w - 0.5, h - 0.5),
            0.,
            outline(dark, 1.5),
        )?;
    }
    canvas.into_bitmap()
}

// 금빛 바깥 경사와 안쪽 홈, 두 선택 테두리 선을 Skia로 구성합니다.
fn golden(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    token: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = i(args, "size", 25).clamp(5, 80) as u32;
    let (width, height) = (source.width + 2 * pad, source.height + 2 * pad);
    let (w, h, p) = (width as f32, height as f32, pad as f32);
    let color = argb(args, "color", 0xffd4_af37);
    let dark = tone(color, 0.55, false);
    let light = tone(color, 0.35, true);
    let bright = tone(color, 0.60, true);
    let bevel = percent(args, "bevel_strength", 60.);
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    for r in [
        Rect::new(0., 0., w, p),
        Rect::new(0., h - p, w, h),
        Rect::new(0., 0., p, h),
        Rect::new(w - p, 0., w, h),
    ] {
        canvas.rectangle(r, 0., fill(color))?;
    }
    if bevel > 0. {
        let d = p * 0.35 * bevel;
        let a = p * 0.25 * bevel;
        let hue = |color, opacity| alpha(color, opacity * bevel);
        let stops = [
            (
                Rect::new(0., 0., w, d),
                Point::new(0., 0.),
                Point::new(0., d),
                hue(bright, 200.),
            ),
            (
                Rect::new(0., 0., d, h),
                Point::new(0., 0.),
                Point::new(d, 0.),
                hue(bright, 180.),
            ),
            (
                Rect::new(0., h - d, w, h),
                Point::new(0., h),
                Point::new(0., h - d),
                hue(dark, 200.),
            ),
            (
                Rect::new(w - d, 0., w, h),
                Point::new(w, 0.),
                Point::new(w - d, 0.),
                hue(dark, 200.),
            ),
            (
                Rect::new(p, p - a, w - p, p),
                Point::new(0., p),
                Point::new(0., p - a),
                hue(dark, 160.),
            ),
            (
                Rect::new(p - a, p, p, h - p),
                Point::new(p, 0.),
                Point::new(p - a, 0.),
                hue(dark, 140.),
            ),
            (
                Rect::new(p, h - p, w - p, h - p + a),
                Point::new(0., h - p),
                Point::new(0., h - p + a),
                hue(light, 140.),
            ),
            (
                Rect::new(w - p, p, w - p + a, h - p),
                Point::new(w - p, 0.),
                Point::new(w - p + a, 0.),
                hue(light, 140.),
            ),
        ];
        for (rect, from, to, c) in stops {
            token.check()?;
            canvas.draw_linear(rect, from, to, &[c, alpha(color, 0.)], &[0., 1.], 3)?;
        }
        for (offset, ink) in [(0., hue(dark, 120.)), (1., hue(bright, 80.))] {
            let (near, far) = (p * 0.5 + offset, p * 0.5 - offset);
            let style = outline(ink, 1.);
            canvas.line(Point::new(0., near), Point::new(w, near), style)?;
            canvas.line(Point::new(0., h - far), Point::new(w, h - far), style)?;
            canvas.line(Point::new(near, 0.), Point::new(near, h), style)?;
            canvas.line(Point::new(w - far, 0.), Point::new(w - far, h), style)?;
        }
    }
    canvas.image(source, source.bounds(), source.bounds().offset(p, p), 255)?;
    if b(args, "inner_border", true) {
        let d = p - 1.;
        canvas.rectangle(Rect::new(d, d, w - d, h - d), 0., outline(dark, 1.5))?;
    }
    if b(args, "outer_border", true) {
        canvas.rectangle(
            Rect::new(0.5, 0.5, w - 0.5, h - 0.5),
            0.,
            outline(dark, 1.5),
        )?;
    }
    canvas.into_bitmap()
}
