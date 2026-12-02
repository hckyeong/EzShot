// ShareX.ImageEditor의 GPL-2.0-or-later 필터를 기존 Rust 이미지 처리에 연결합니다.
// 원본과 저작권 고지는 third_party/sharex-image-editor에 있습니다.
use super::{map, premul};
use crate::{
    image::{
        input::{parse_color, unpremul},
        skia::{Bitmap, Graphics, Point, Rect, Style, Surface, zeroes},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::{f32::consts::PI, sync::Arc};

mod analog;
mod atmosphere;
mod color;
mod digital;
mod focus;
mod frames;
mod material;
mod mosaic;
mod noise;
mod print;
mod shape;
mod spatial;
mod styled;

type Rgba = [u8; 4];

// 원본 카탈로그 식별자로 이 모듈에 연결된 실제 필터만 실행합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    id: &str,
    args: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    Some(match id {
        "luminance_contour_lines" => color::contour(source, args, cancel),
        "mean_removal" | "smooth" | "sharpen" => {
            spatial::convolution(graphics, source, id, args, cancel)
        }
        "median_filter" => spatial::median(source, args, cancel),
        "motion_blur" => spatial::motion(source, args, cancel),
        "night_vision" => color::night(source, args, cancel),
        "oil_paint" => spatial::oil(source, args, cancel),
        "palette_map" => color::palette(source, args, cancel),
        "pixelate" => spatial::pixelate(graphics, source, args, cancel),
        "rgb_split" => spatial::rgb_split(source, args, cancel),
        "scanline" => color::scanline(graphics, source, args, cancel),
        "sobel_edge" => spatial::sobel(source, args, cancel),
        "spin_blur" | "zoom_blur" => {
            spatial::radial_sample(source, id == "spin_blur", args, cancel)
        }
        "stripe_overlay" => color::stripe(graphics, source, args, cancel),
        "surface_blur" => spatial::surface_blur(source, args, cancel),
        "thermal_vision" => color::thermal(source, args, cancel),
        "tv_static" => color::tv(source, args, cancel),
        "unsharp_mask" => spatial::unsharp(graphics, source, args, cancel),
        "vignette" => color::vignette(source, args, cancel),
        "wind_streaks" => spatial::wind(source, args, cancel),
        "x_ray_scan" => color::xray(source, args, cancel),
        "old_camera_flash_burn" => analog::flash(source, args, cancel),
        "paper_stencil_mask" => analog::stencil(source, args, cancel),
        "pointillism" => styled::pointillism(graphics, source, args, cancel),
        "pop_art_grid" => styled::pop_art(graphics, source, args, cancel),
        "retro_sunset" => styled::sunset(graphics, source, args, cancel),
        "shadow" => styled::shadow(graphics, source, args, cancel),
        "slice" => styled::slice(graphics, source, args, cancel),
        "smoke_overlay" => analog::smoke(source, args, cancel),
        "soft_diffusion" => analog::diffusion(graphics, source, args, cancel),
        "star_filter" => analog::star(source, args, cancel),
        "triangle_pixelate" => styled::triangle(graphics, source, args, cancel),
        "vhs_tape_damage" => analog::vhs(source, args, cancel),
        "wet_plate_collodion" => analog::wet_plate(source, args, cancel),
        "liquid_mercury" => material::mercury(source, args, cancel),
        "oil_slick_interference" => material::oil_slick(source, args, cancel),
        "rust_corrosion" => material::corrosion(source, args, cancel),
        "reflection" => shape::reflection(graphics, source, args, cancel),
        "outline" => shape::outline(graphics, source, args, cancel),
        "tilt_shift" => focus::tilt(graphics, source, args, cancel),
        "pencil_sketch" => focus::pencil(source, args, cancel),
        "neon_edge_glow" => focus::neon(graphics, source, args, cancel),
        "miniature" => focus::miniature(graphics, source, args, cancel),
        "radial_rainbow" => focus::radial_rainbow(source, args, cancel),
        "perlin_noise" => noise::perlin(source, args, cancel),
        "pixel_sorting" => noise::pixel_sort(source, args, cancel),
        "wave_edge" => shape::wave(graphics, source, args, cancel),
        "torn_edge" => shape::torn(graphics, source, args, cancel),
        "rainy_window" => atmosphere::rainy_window(source, args, cancel),
        "plasma_energy_arcs" => atmosphere::plasma(source, args, cancel),
        "nebula_starfield" => atmosphere::nebula(source, args, cancel),
        "snowfall_depth_fog" => atmosphere::snow(source, args, cancel),
        "matrix_digital_rain" => digital::matrix(graphics, source, args, cancel),
        "mosaic_polygon" => mosaic::polygon(graphics, source, args, cancel),
        "stained_glass" => mosaic::stained_glass(source, args, cancel),
        "voronoi_mosaic" => mosaic::voronoi(source, args, cancel),
        "riso_print" => print::riso(source, args, cancel),
        "vintage_print_damage" => print::vintage(source, args, cancel),
        "watercolor_kuwahara" => print::watercolor(source, args, cancel),
        "woodcut_print" => print::woodcut(source, args, cancel),
        _ => return frames::apply(graphics, source, id, args, cancel),
    })
}

// 정규화된 카탈로그의 실수 매개변수를 원본 정밀도로 읽습니다.
fn number(args: &Value, key: &str, default: f32) -> f32 {
    args[key].as_f64().map_or(default, |value| value as f32)
}

// 정규화된 카탈로그의 정수 매개변수를 읽습니다.
fn integer(args: &Value, key: &str, default: i32) -> i32 {
    args[key].as_i64().map_or(default, |value| value as i32)
}

// 원본 비율 슬라이더의 백분율을 0과 1 사이로 제한합니다.
fn percent(args: &Value, key: &str, default: f32) -> f32 {
    number(args, key, default).clamp(0.0, 100.0) / 100.0
}

// 기존 원본과 같은 ARGB 색상값을 카탈로그에서 읽습니다.
fn argb(args: &Value, key: &str, default: u32) -> u32 {
    args[key]
        .as_str()
        .and_then(|value| parse_color(value))
        .unwrap_or(default)
}

// BGRA 미리 곱한 색에서 독립 채널의 원본 픽셀 값을 얻습니다.
fn color_at(source: &Bitmap, x: i32, y: i32) -> Rgba {
    let x = x.clamp(0, source.width as i32 - 1) as usize;
    let y = y.clamp(0, source.height as i32 - 1) as usize;
    let at = (y * source.width as usize + x) * 4;
    let [b, g, r, a]: [u8; 4] = source.bytes[at..at + 4]
        .try_into()
        .expect("정확한 BGRA 픽셀");
    [unpremul(r, a), unpremul(g, a), unpremul(b, a), a]
}

// 사방의 독립 알파 픽셀을 원본 Helper와 같은 순서로 보간합니다.
fn bilinear(source: &Bitmap, x: f32, y: f32) -> Rgba {
    let x = x.clamp(0.0, (source.width - 1) as f32);
    let y = y.clamp(0.0, (source.height - 1) as f32);
    let ix = x.floor() as i32;
    let iy = y.floor() as i32;
    let [a, b, c, d] = [
        color_at(source, ix, iy),
        color_at(source, ix + 1, iy),
        color_at(source, ix, iy + 1),
        color_at(source, ix + 1, iy + 1),
    ];
    let u = x - ix as f32;
    let v = y - iy as f32;
    std::array::from_fn(|i| {
        byte(lerp(
            lerp(a[i] as f32, b[i] as f32, u),
            lerp(c[i] as f32, d[i] as f32, u),
            v,
        ))
    })
}

// 절차적 효과 보조의 C# MathF 반올림과 8비트 포화를 유지합니다.
fn byte(value: f32) -> u8 {
    value.clamp(0.0, 255.0).round_ties_even() as u8
}

// 두 색조 사이를 원래 부동 연산 순서로 보간합니다.
fn lerp(a: f32, b: f32, weight: f32) -> f32 {
    a + (b - a) * weight
}

// 원본의 부드러운 경계 곡선을 구합니다.
fn smooth(a: f32, b: f32, value: f32) -> f32 {
    if (b - a).abs() < 0.000001 {
        return f32::from(value >= b);
    }
    let t = ((value - a) / (b - a)).clamp(0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

// 기존 픽셀과 시드에서 동일한 원본 절차적 난수를 구합니다.
fn hash(x: i32, y: i32, seed: i32) -> f32 {
    let mut h = 2166136261u32;
    for part in [x, y, seed] {
        h = (h ^ part as u32).wrapping_mul(16777619);
    }
    h ^= h >> 13;
    h = h.wrapping_mul(1274126177);
    h ^= h >> 16;
    (h & 0x00ff_ffff) as f32 / 16777215.0
}

// 원본 컬러 영상의 채널 가중 휘도를 0~255 범위에서 구합니다.
fn luminance([r, g, b, _]: Rgba) -> f32 {
    0.2126 * r as f32 + 0.7152 * g as f32 + 0.0722 * b as f32
}

// 독립 RGBA 값을 이미지 표면의 실제 BGRA 미리 곱한 형식으로 저장합니다.
fn write_rgba(pixel: &mut [u8], [r, g, b, a]: Rgba) {
    pixel.copy_from_slice(&[premul(b, a), premul(g, a), premul(r, a), a]);
}

// 스키아에 전달할 투명도 포함 ARGB 값으로 변환합니다.
fn packed([r, g, b, a]: Rgba) -> u32 {
    u32::from_be_bytes([a, r, g, b])
}
