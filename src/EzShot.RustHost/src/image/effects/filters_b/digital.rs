use super::{byte, color_at, hash, integer, luminance, packed, percent};
use crate::{
    image::skia::{Align, Bitmap, Graphics, Point, Surface, TextStyle},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

const MATRIX_CHARACTERS: &str = r"01<>[]{}*+-/\=#$%&";

// 행 거리의 화면 순환과 원래 글리프 꼬리 감쇠를 계산합니다.
fn trail_strength(row: i32, head: f32, rows: i32, length: f32) -> f32 {
    let mut distance = row as f32 - head;
    if distance < 0.0 {
        distance += rows as f32;
    }
    if distance < 0.0 || distance > length {
        return 0.0;
    }
    1.0 - distance / length.max(1.0)
}

// 한 글자 셀의 평균 휘도와 불투명도를 원본 RGB에서 가져옵니다.
fn cell_luma(source: &Bitmap, x: i32, y: i32, cell: i32) -> (f32, u8) {
    let (end_x, end_y) = (
        (x + cell).min(source.width as i32),
        (y + cell).min(source.height as i32),
    );
    let (mut light, mut alpha) = (0.0, 0.0);
    for sy in y..end_y {
        for sx in x..end_x {
            let px = color_at(source, sx, sy);
            light += luminance(px) / 255.0;
            alpha += px[3] as f32;
        }
    }
    let inverse = 1.0 / ((end_x - x) * (end_y - y)) as f32;
    (light * inverse, byte(alpha * inverse))
}

// 휘도와 고정 시드에 따라 열마다 글리프와 마스크 흐림 후광을 그립니다.
pub(super) fn matrix(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let cell = integer(args, "cell_size", 12).clamp(6, 24);
    let density = percent(args, "density", 85.0);
    let trail = integer(args, "trail_length", 12).clamp(3, 50) as f32;
    let glow = percent(args, "glow_amount", 40.0);
    let blend = percent(args, "source_blend", 22.0);
    let offset = percent(args, "rain_offset", 0.0);
    let influence = percent(args, "luminance_influence", 65.0);
    let mut chars = args["character_set"]
        .as_str()
        .map(str::trim)
        .filter(|value| !value.is_empty())
        .unwrap_or(MATRIX_CHARACTERS)
        .encode_utf16()
        .collect::<Vec<_>>();
    if chars.len() == 1 {
        chars.push('0' as u16);
    }
    let count = chars.len() as f32;
    let (width, height) = (source.width as i32, source.height as i32);
    let (columns, rows) = ((width + cell - 1) / cell, (height + cell - 1) / cell);
    let seed = 1337;
    let mut result = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    result.clear(0xff00_0c00);
    if blend > 0.0 {
        result.draw_blend_image(
            source,
            source.bounds(),
            source.bounds(),
            byte(blend * 255.0),
            4,
            3,
        )?;
    }
    let mut style = TextStyle {
        font: "Consolas".to_owned(),
        size: cell as f32 * 1.02,
        color: 0,
        wrap: None,
        align: Align::Left,
        bold: false,
    };
    let baseline = cell as f32 * 0.88;
    for col in 0..columns {
        cancel.check()?;
        let head = ((hash(col, seed, seed ^ 9) + offset) % 1.0) * rows as f32;
        let second = ((hash(col, seed ^ 37, seed ^ 101) + offset * 0.63) % 1.0) * rows as f32;
        for row in 0..rows {
            let (x, y) = (col * cell, row * cell);
            let (light, alpha) = cell_luma(source, x, y, cell);
            let chance = density * (0.35 + 0.65 * (influence * light + (1.0 - influence)));
            if hash(col, row, seed ^ 503) > chance {
                continue;
            }
            let strength = trail_strength(row, head, rows, trail).max(trail_strength(
                row,
                second,
                rows,
                trail * 0.75,
            ));
            let base = light * influence + 0.35 * (1.0 - influence);
            let intensity = (base * 0.55 + strength * 0.9).clamp(0.0, 1.2);
            if intensity <= 0.03 {
                continue;
            }
            let index = (((light * count + row as f32 * 0.61 + col as f32 * 0.17) % count)
                .floor()
                .abs() as usize)
                .min(chars.len() - 1);
            let mut char_buf = [0u8; 4];
            let glyph = char::from_u32(u32::from(chars[index]))
                .unwrap_or(char::REPLACEMENT_CHARACTER)
                .encode_utf8(&mut char_buf);
            let position = Point::new(x as f32, y as f32 + baseline);
            let halo = glow * (intensity - 0.35).max(0.0);
            if halo > 0.0 {
                style.color = packed([
                    byte(56.0 + intensity * 72.0),
                    byte(180.0 + intensity * 60.0),
                    byte(56.0 + intensity * 70.0),
                    byte(halo * 180.0),
                ]);
                result.baseline_text_blurred(position, glyph, &style, 2.2 + glow * 3.4)?;
            }
            let green = byte(28.0 + intensity * 118.0);
            style.color = packed([green, byte(120.0 + intensity * 135.0), green, alpha]);
            result.baseline_text(position, glyph, &style)?;
        }
    }
    result.into_bitmap()
}
