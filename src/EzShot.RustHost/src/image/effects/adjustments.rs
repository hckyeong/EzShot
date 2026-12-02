use super::map;
use crate::{
    image::{
        input::{choice, number, parse_color, unpremul},
        skia::{Bitmap, Graphics, Point, Surface},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

type Matrix = [f32; 20];

const IDENTITY: Matrix = [
    1., 0., 0., 0., 0., 0., 1., 0., 0., 0., 0., 0., 1., 0., 0., 0., 0., 0., 1., 0.,
];
const GRAY: Matrix = [
    0.2126, 0.7152, 0.0722, 0., 0., 0.2126, 0.7152, 0.0722, 0., 0., 0.2126, 0.7152, 0.0722, 0., 0.,
    0., 0., 0., 1., 0.,
];
const SEPIA: Matrix = [
    0.393, 0.769, 0.189, 0., 0., 0.349, 0.686, 0.168, 0., 0., 0.272, 0.534, 0.131, 0., 0., 0., 0.,
    0., 1., 0.,
];
const CROSS: Matrix = [
    1.2, 0.1, -0.1, 0., 0.05, -0.1, 1.3, 0., 0., 0.02, -0.1, 0., 0.8, 0., 0.1, 0., 0., 0., 1., 0.,
];
const LOMO: Matrix = [
    1.3, 0.05, -0.05, 0., 0.02, -0.02, 1.1, -0.02, 0., 0.01, -0.05, 0., 0.9, 0., -0.02, 0., 0., 0.,
    1., 0.,
];
const POLAROID: Matrix = [
    1.438, -0.062, -0.062, 0., 0., -0.122, 1.378, -0.122, 0., 0., -0.016, -0.016, 1.483, 0., 0.,
    0., 0., 0., 1., 0.,
];

// C# MathF.Round과 같은 경계 반올림으로 8비트 색을 만듭니다.
fn byte(value: f32) -> u8 {
    value.round_ties_even().clamp(0., 255.) as u8
}

// 한 픽셀의 비선곱 RGB에 가중치를 적용합니다.
fn luminance([r, g, b]: [f32; 3], weights: [f32; 3]) -> f32 {
    r * weights[0] + g * weights[1] + b * weights[2]
}

// 효과를 섞을 때 Skia 행렬의 각 계수에 동일한 강도를 적용합니다.
fn interpolate(matrix: Matrix, strength: f32) -> Matrix {
    std::array::from_fn(|i| IDENTITY[i] * (1. - strength) + matrix[i] * strength)
}

// 기존 행렬 조정과 원래 개별 픽셀 조정의 계열을 각각 실행합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    id: &str,
    values: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    let n = |key: &str| number(values, key, 0.) as f32;
    let color = |key: &str| parse_color(choice(values, key, "#00000000")).unwrap_or(0);
    let strength = n("strength") / 100.;
    let amount = n("amount");
    let matrix = match id {
        "alpha" => {
            let mut m = IDENTITY;
            m[18] = amount / 100.;
            Some(m)
        }
        "brightness" => {
            let mut m = IDENTITY;
            for i in [4, 9, 14] {
                m[i] = amount / 100.;
            }
            Some(m)
        }
        "contrast" => {
            let factor = ((100. + amount) / 100.).powi(2);
            let mut m = IDENTITY;
            for i in [0, 6, 12] {
                m[i] = factor;
                m[i + 4] = (1. - factor) * 0.5;
            }
            Some(m)
        }
        "invert" => Some([
            -1., 0., 0., 0., 1., 0., -1., 0., 0., 1., 0., 0., -1., 0., 1., 0., 0., 0., 1., 0.,
        ]),
        "grayscale" => Some(interpolate(GRAY, strength)),
        "sepia" => Some(interpolate(SEPIA, strength)),
        "cross_process" => Some(interpolate(CROSS, strength)),
        "polaroid" => Some(POLAROID),
        "saturation" => {
            let saturation = 1. + amount / 100.;
            let [r, g, b] = [0.3086, 0.6094, 0.0820].map(|v| v * (1. - saturation));
            Some([
                r + saturation,
                g,
                b,
                0.,
                0.,
                r,
                g + saturation,
                b,
                0.,
                0.,
                r,
                g,
                b + saturation,
                0.,
                0.,
                0.,
                0.,
                0.,
                1.,
                0.,
            ])
        }
        "hue" => {
            let (s, c) = amount.to_radians().sin_cos();
            Some([
                0.213 + c * 0.787 - s * 0.213,
                0.715 - c * 0.715 - s * 0.715,
                0.072 - c * 0.072 + s * 0.928,
                0.,
                0.,
                0.213 - c * 0.213 + s * 0.143,
                0.715 + c * 0.285 + s * 0.140,
                0.072 - c * 0.072 - s * 0.283,
                0.,
                0.,
                0.213 - c * 0.213 - s * 0.787,
                0.715 - c * 0.715 + s * 0.715,
                0.072 + c * 0.928 + s * 0.072,
                0.,
                0.,
                0.,
                0.,
                0.,
                1.,
                0.,
            ])
        }
        "color_matrix" => Some([
            n("rr"),
            n("rg"),
            n("rb"),
            n("ra"),
            n("ro"),
            n("gr"),
            n("gg"),
            n("gb"),
            n("ga"),
            n("go"),
            n("br"),
            n("bg"),
            n("bb"),
            n("ba"),
            n("bo"),
            n("ar"),
            n("ag"),
            n("ab"),
            n("aa"),
            n("ao"),
        ]),
        _ => None,
    };
    if let Some(matrix) = matrix {
        return Some(if matrix == IDENTITY {
            Ok(bitmap.clone())
        } else {
            Surface::color_matrix(graphics, bitmap, &matrix)
        });
    }
    Some(match id {
        "gamma" => {
            if amount == 1. {
                return Some(Ok(bitmap.clone()));
            }
            let table = std::array::from_fn(|i| {
                (((i as f32 / 255.).powf(1. / amount)).clamp(0., 1.) * 255.) as u8
            });
            Surface::rgb_table(graphics, bitmap, &table)
        }
        "colorize" => Surface::colorize(
            graphics,
            bitmap,
            &GRAY,
            color("color"),
            (255. * strength) as u8,
        ),
        "lomo" => lomo(graphics, bitmap, strength),
        "auto_contrast" => auto_contrast(bitmap, n("clip_percent"), cancel),
        "clarity" => clarity(graphics, bitmap, amount / 100., cancel),
        "dehaze" => dehaze(bitmap, amount / 100., cancel),
        "film_emulation" => film(bitmap, values, cancel),
        "black_and_white" => map(bitmap, cancel, |p, _, _| {
            let color = if luminance(
                [p[0] as f32, p[1] as f32, p[2] as f32],
                [0.2126, 0.7152, 0.0722],
            ) > 127.
            {
                255
            } else {
                0
            };
            [color, color, color, 255]
        }),
        "threshold" => {
            let cutoff = n("value") as u32;
            map(bitmap, cancel, |[r, g, b, a], _, _| {
                let luma = (u32::from(r) * 77 + u32::from(g) * 150 + u32::from(b) * 29) >> 8;
                let color = if luma >= cutoff { 255 } else { 0 };
                [color, color, color, a]
            })
        }
        "exposure" => {
            let gain = 2f32.powf(amount);
            rgb(bitmap, cancel, |p| p.map(|v| v * gain))
        }
        "solarize" => {
            let cutoff = n("threshold");
            rgb(bitmap, cancel, |p| {
                p.map(|v| if v > cutoff { 255. - v } else { v })
            })
        }
        "posterize" => {
            let scale = n("levels") - 1.;
            rgb(bitmap, cancel, |p| {
                p.map(|v| (v * scale / 255.).round_ties_even() * 255. / scale)
            })
        }
        "levels" => {
            let black = n("input_black");
            let white = n("input_white").max((black + 1.).min(255.));
            let low = n("output_black").min(n("output_white"));
            let high = n("output_black").max(n("output_white"));
            let gamma = n("gamma");
            rgb(bitmap, cancel, |p| {
                p.map(|v| {
                    let value = (v - black) / (white - black);
                    low + value.clamp(0., 1.).powf(gamma) * (high - low)
                })
            })
        }
        "channel_swap" => {
            let mode = n("mode") as u8;
            map(bitmap, cancel, |[r, g, b, a], _, _| match mode {
                0 => [g, r, b, a],
                1 => [b, g, r, a],
                2 => [r, b, g, a],
                3 => [b, r, g, a],
                4 => [g, b, r, a],
                _ => [r, g, b, a],
            })
        }
        "replace_color" => {
            let [a, r, g, b] = color("target_color").to_be_bytes();
            let target = [r, g, b, a];
            let [a, r, g, b] = color("replace_color").to_be_bytes();
            let replacement = [r, g, b, a];
            let tolerance = (n("tolerance") * 2.55) as u8;
            map(bitmap, cancel, |p, _, _| {
                if (0..4).all(|i| p[i].abs_diff(target[i]) <= tolerance) {
                    replacement
                } else {
                    p
                }
            })
        }
        "temperature_tint" => {
            let temperature = n("temperature") * 0.64;
            let tint = n("tint") * 0.64;
            rgb(bitmap, cancel, |[r, g, b]| {
                [
                    r + temperature - tint * 0.25,
                    g + tint,
                    b - temperature - tint * 0.25,
                ]
            })
        }
        "shadows_highlights" => {
            let shadows = n("shadows") / 100.;
            let highlights = n("highlights") / 100.;
            rgb(bitmap, cancel, |p| {
                let l = luminance(p, [0.2126, 0.7152, 0.0722]) / 255.;
                let delta = (shadows * (1. - l).powi(2) - highlights * l.powi(2)) * 255.;
                p.map(|v| v + delta)
            })
        }
        "vibrance" => rgb(bitmap, cancel, |[r, g, b]| {
            let gray = (r + g + b) / 3.;
            let saturation = (r.max(g.max(b)) - r.min(g.min(b))) / 255.;
            let factor = 1. + amount / 100. * if amount >= 0. { 1. - saturation } else { 1. };
            [r, g, b].map(|v| gray + (v - gray) * factor)
        }),
        "color_balance" => {
            let shifts = ["shadow", "mid", "highlight"].map(|range| {
                ["cyan_red", "magenta_green", "yellow_blue"]
                    .map(|channel| n(&format!("{range}_{channel}")) * 1.275)
            });
            rgb(bitmap, cancel, |p| {
                let lum = luminance(p, [0.299, 0.587, 0.114]) / 255.;
                let shadow = (1. - lum * 4.).clamp(0., 1.);
                let highlight = ((lum - 0.75) * 4.).clamp(0., 1.);
                let mid = (1. - shadow - highlight).max(0.);
                std::array::from_fn(|i| {
                    p[i] + shifts[0][i] * shadow + shifts[1][i] * mid + shifts[2][i] * highlight
                })
            })
        }
        "duotone_gradient_map" => {
            let [shadow, mid, high] = ["shadow_color", "midtone_color", "highlight_color"]
                .map(|key| color(key).to_be_bytes());
            let contrast = n("contrast") / 100.;
            let gamma = n("gamma");
            let blend = n("blend") / 100.;
            rgb(bitmap, cancel, |p| {
                let lum = luminance(p, [0.2126, 0.7152, 0.0722]) / 255.;
                let lum = ((lum - 0.5) * contrast + 0.5)
                    .clamp(0., 1.)
                    .powf(1. / gamma);
                let (a, b, t) = if lum <= 0.5 {
                    (shadow, mid, lum * 2.)
                } else {
                    (mid, high, (lum - 0.5) * 2.)
                };
                std::array::from_fn(|i| {
                    let mapped = byte(lerp(f32::from(a[i + 1]), f32::from(b[i + 1]), t));
                    lerp(p[i], f32::from(mapped), blend)
                })
            })
        }
        "split_toning" => {
            let [shadow, high] =
                ["shadow_tint", "highlight_tint"].map(|key| color(key).to_be_bytes());
            let balance = n("balance") / 200. + 0.5;
            rgb(bitmap, cancel, |p| {
                let p = p.map(|v| v / 255.);
                let lum = luminance(p, [0.299, 0.587, 0.114]);
                let left = 1. - smooth(0., balance, lum);
                let right = smooth(balance, 1., lum);
                std::array::from_fn(|i| {
                    let tint =
                        (f32::from(shadow[i + 1]) * left + f32::from(high[i + 1]) * right) / 255.;
                    let v = p[i];
                    lerp(v, (1. - 2. * tint) * v * v + 2. * tint * v, strength) * 255.
                })
            })
        }
        _ => return None,
    })
}

// 색 변화만 적용하는 효과는 원본 알파를 그대로 보존합니다.
fn rgb(
    bitmap: &Bitmap,
    cancel: &Cancellation,
    filter: impl Fn([f32; 3]) -> [f32; 3],
) -> HostResult<Bitmap> {
    map(bitmap, cancel, |[r, g, b, a], _, _| {
        let [r, g, b] = filter([r as f32, g as f32, b as f32]).map(byte);
        [r, g, b, a]
    })
}

// 기존 소프트 라이트 톤의 부드러운 지역 전환을 계산합니다.
fn smooth(a: f32, b: f32, x: f32) -> f32 {
    if b <= a {
        return if x >= b { 1. } else { 0. };
    }
    let t = ((x - a) / (b - a)).clamp(0., 1.);
    t * t * (3. - 2. * t)
}

// 두 원래 효과 값을 지정된 강도로 섞습니다.
fn lerp(a: f32, b: f32, t: f32) -> f32 {
    a + (b - a) * t
}

// 로모의 색보정 후 캔버스 전체에 원래 방사형 비네트를 그립니다.
fn lomo(graphics: &Arc<Graphics>, bitmap: &Bitmap, strength: f32) -> HostResult<Bitmap> {
    if strength <= 0. {
        return Ok(bitmap.clone());
    }
    let result = Surface::color_matrix(graphics, bitmap, &interpolate(LOMO, strength))?;
    let mut canvas = Surface::bgra(
        graphics.clone(),
        bitmap.width,
        bitmap.height,
        Some(&result.bytes),
    )?;
    let (w, h) = (bitmap.width as f32, bitmap.height as f32);
    canvas.radial_overlay(
        Point::new(w / 2., h / 2.),
        w.hypot(h) / 2.,
        ((180. * strength) as u32) << 24,
    )?;
    canvas.into_bitmap()
}

// 채널별 히스토그램 범위를 기존 잘라내기 비율로 늘립니다.
fn auto_contrast(bitmap: &Bitmap, percent: f32, cancel: &Cancellation) -> HostResult<Bitmap> {
    let mut histogram = [[0u32; 256]; 3];
    scan(bitmap, cancel, |p| {
        for i in 0..3 {
            histogram[i][p[i] as usize] += 1;
        }
    })?;
    let skip = ((bitmap.width * bitmap.height) as f32 * percent / 100.).round_ties_even() as u32;
    let limits = histogram.map(|counts| {
        let mut sum = 0;
        let first = (0..256)
            .find(|&i| {
                sum += counts[i];
                sum > skip
            })
            .unwrap_or(0);
        sum = 0;
        let last = (0..256)
            .rev()
            .find(|&i| {
                sum += counts[i];
                sum > skip
            })
            .unwrap_or(255);
        (first as f32, last as f32)
    });
    rgb(bitmap, cancel, |p| {
        std::array::from_fn(|i| {
            let (low, high) = limits[i];
            if high <= low {
                p[i]
            } else {
                (p[i] - low) * 255. / (high - low)
            }
        })
    })
}

// Skia 저주파와 원본 차이를 중간톤 가중치만큼 더해 선명도를 조절합니다.
fn clarity(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    amount: f32,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    if amount.abs() < 0.001 {
        return Ok(bitmap.clone());
    }
    let blurred = Surface::blur(
        graphics,
        bitmap,
        (bitmap.width.max(bitmap.height) as f32 * 0.02).max(3.),
        cancel,
    )?;
    map(bitmap, cancel, |[r, g, b, a], x, y| {
        let p = [r as f32, g as f32, b as f32];
        let lum = luminance(p, [0.299, 0.587, 0.114]) / 255.;
        let strength = amount * (-8. * (lum - 0.5).powi(2)).exp() * 1.5;
        let smooth = read(&blurred.bytes[((y * bitmap.width + x) * 4) as usize..]);
        let [r, g, b] =
            std::array::from_fn(|i| byte(p[i] + (p[i] - f32::from(smooth[i])) * strength));
        [r, g, b, a]
    })
}

// 밝기 상위 구간의 대기광을 구하며 0~765 정수 밝기 히스토그램으로 정렬을 대신합니다.
fn dehaze(bitmap: &Bitmap, amount: f32, cancel: &Cancellation) -> HostResult<Bitmap> {
    if amount.abs() < 0.001 {
        return Ok(bitmap.clone());
    }
    let mut counts = [0u32; 766];
    let mut sums = [[0u64; 3]; 766];
    scan(bitmap, cancel, |p| {
        let bin = p.iter().map(|&v| v as usize).sum::<usize>();
        counts[bin] += 1;
        for i in 0..3 {
            sums[bin][i] += u64::from(p[i]);
        }
    })?;
    let target = (bitmap.width * bitmap.height / 1000).max(1);
    let mut total = 0;
    let mut light = [0u64; 3];
    for i in (0..766).rev() {
        total += counts[i];
        for (dst, value) in light.iter_mut().zip(sums[i]) {
            *dst += value;
        }
        if total >= target {
            break;
        }
    }
    let atmosphere = light.map(|v| v as f32 / total.max(1) as f32);
    rgb(bitmap, cancel, |p| {
        if amount < 0. {
            return std::array::from_fn(|i| lerp(p[i], atmosphere[i], -amount));
        }
        let dark = (0..3)
            .map(|i| p[i] / atmosphere[i].max(f32::EPSILON))
            .fold(f32::INFINITY, f32::min);
        let transmission = (1. - amount * dark).max(0.1);
        std::array::from_fn(|i| (p[i] - atmosphere[i] * (1. - transmission)) / transmission)
    })
}

// 이미지의 비선곱 색을 읽으며 효과 전처리도 행 단위로 취소할 수 있게 합니다.
fn scan(bitmap: &Bitmap, cancel: &Cancellation, mut visit: impl FnMut([u8; 3])) -> HostResult<()> {
    for row in bitmap.bytes.chunks_exact(bitmap.width as usize * 4) {
        cancel.check()?;
        for p in row.chunks_exact(4) {
            visit(read(p));
        }
    }
    Ok(())
}

// Skia 픽셀에서 원래 조정식에 필요한 비선곱 RGB를 얻습니다.
fn read(p: &[u8]) -> [u8; 3] {
    [
        unpremul(p[2], p[3]),
        unpremul(p[1], p[3]),
        unpremul(p[0], p[3]),
    ]
}

// 필름 프리셋의 색조, 페이드, 대비, 채널별 고정 시드 그레인을 적용합니다.
fn film(bitmap: &Bitmap, values: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let n = |key: &str| number(values, key, 0.) as f32;
    let preset = n("preset") as u8;
    let tone = n("tone_strength") / 100.;
    let grain = n("grain_amount") / 100.;
    let fade = n("fade_amount") / 100.;
    let contrast = n("contrast_amount") / 100.;
    map(bitmap, cancel, |[r, g, b, a], x, y| {
        let [r, g, b] = [r as f32 / 255., g as f32 / 255., b as f32 / 255.];
        let target = match preset {
            1 => [r * 1.1 + g * 0.015, g * 1.04, b * 0.88 + r * 0.01],
            2 => [r * 0.94 + b * 0.02, g * 1.01 + b * 0.01, b * 1.1 + g * 0.01],
            3 => {
                let l = luminance([r, g, b], [0.2126, 0.7152, 0.0722]);
                [
                    lerp(r, l + 0.04, 0.22),
                    lerp(g, l + 0.03, 0.18),
                    lerp(b, l - 0.01, 0.26),
                ]
            }
            4 => [
                r.max(0.0001).powf(0.88) * 1.08,
                g.max(0.0001).powf(1.05) * 0.98,
                b.max(0.0001).powf(0.82) * 1.12,
            ],
            _ => [
                r * 1.05 + g * 0.02,
                g * 1.02 + r * 0.01,
                b * 0.94 + g * 0.02,
            ],
        };
        let input = [r, g, b];
        let [r, g, b] = std::array::from_fn(|i| {
            let v = (lerp(input[i], target[i].clamp(0., 1.), tone) - 0.5) * contrast + 0.5;
            let v = v * (1. - fade * 0.35) + fade * 0.06;
            let noise = (hash(x, y, 1977 ^ [0, 117, 911][i]) * 2. - 1.) * grain * 0.1;
            byte((v + noise) * 255.)
        });
        [r, g, b, a]
    })
}

// 기존 필름 효과의 좌표별 재현 가능한 해시입니다.
fn hash(x: u32, y: u32, seed: u32) -> f32 {
    let mut h = 2166136261u32;
    for value in [x, y, seed] {
        h = (h ^ value).wrapping_mul(16777619);
    }
    h ^= h >> 13;
    h = h.wrapping_mul(1274126177);
    h ^= h >> 16;
    (h & 0x00ff_ffff) as f32 / 16777215.
}
