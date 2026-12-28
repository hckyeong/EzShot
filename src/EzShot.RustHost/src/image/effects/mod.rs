use super::{
    input::{catalog, validate},
    skia::{Bitmap, Graphics, Surface, zeroes},
};
use crate::protocol::{Cancellation, HostResult};
use serde_json::{Map, Value};
use std::sync::Arc;

mod adjustments;
mod drawings;
mod filters;
mod filters_a;
mod filters_b;
mod integer_parameters;
mod manipulations;
mod remove_background;

// 원본 기본값과 정수 옵션의 반올림 규칙을 적용하고 해당 효과 연산을 실행합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    id: &str,
    values: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let effect = catalog()["effects"]
        .as_array()
        .and_then(|effects| {
            effects
                .iter()
                .find(|effect| effect["id"].as_str() == Some(id))
        })
        .ok_or("알 수 없는 이미지 효과입니다.")?;
    let mut effective = Map::new();
    if let Some(parameters) = effect["parameters"].as_array() {
        for definition in parameters {
            let key = definition["key"]
                .as_str()
                .ok_or("이미지 효과 카탈로그의 매개변수가 손상되었습니다.")?;
            let value = values.get(key).unwrap_or(&definition["value"]);
            validate(definition, value)?;
            effective.insert(key.to_owned(), integer_parameters::normalize(id, key, value));
        }
    }
    let values = Value::Object(effective);
    cancel.check()?;
    if let Some(result) = adjustments::apply(graphics, bitmap, id, &values, cancel) {
        return result;
    }
    if let Some(result) = drawings::apply(graphics, bitmap, id, &values, cancel) {
        return result;
    }

    if let Some(result) = manipulations::apply(graphics, bitmap, id, &values, cancel) {
        return result;
    }
    if let Some(result) = filters::apply(graphics, bitmap, id, &values, cancel) {
        return result;
    }
    Err(format!(
        "이미지 효과 '{id}'의 Rust 계산이 아직 연결되지 않았습니다."
    ))
}

// 기존 Skia 둥근 마스크를 사용해 원본 색과 안티앨리어싱을 유지합니다.
pub(super) fn rounded(graphics: &Arc<Graphics>, image: &Bitmap, radius: f32) -> HostResult<Bitmap> {
    if radius <= 0. {
        return Ok(image.clone());
    }
    let mut canvas = Surface::bgra(graphics.clone(), image.width, image.height, None)?;
    canvas.clip_rounded(image.bounds(), radius, |canvas| {
        canvas.image(image, image.bounds(), image.bounds(), 255)
    })??;
    canvas.into_bitmap()
}

// 기존 외곽 효과처럼 실제 원본 알파를 흐리게 하고 그 위에 이미지를 합성합니다.
pub(super) fn shadow(
    graphics: &Arc<Graphics>,
    image: &Bitmap,
    radius: u32,
    opacity: f64,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    // 그림자는 오른쪽 아래로 5픽셀 옮기고 흐려진 가장자리가 잘리지 않게 여백을 둡니다.
    const OFFSET: u32 = 5;
    let pad = radius * 2;
    let (w, h) = (
        image.width + pad * 2 + OFFSET,
        image.height + pad * 2 + OFFSET,
    );
    let mut canvas = Surface::bgra(graphics.clone(), w, h, None)?;
    let from = image.bounds();
    let shift = (pad + OFFSET) as f32;
    let tint = ((opacity.clamp(0., 1.) * 255.).round() as u32) << 24;
    canvas.draw_color_blur(image, from.offset(shift, shift), tint, radius as f32 / 2.)?;
    cancel.check()?;
    canvas.image(image, from, from.offset(pad as f32, pad as f32), 255)?;
    canvas.into_bitmap()
}

// 각 색상 연산 뒤에 실제 Skia 픽셀 표현으로 되돌립니다.
pub(super) fn premul(value: u8, alpha: u8) -> u8 {
    ((u32::from(value) * u32::from(alpha) + 127) / 255) as u8
}

// 원본 해상도를 바꾸지 않고 실제 RGB·알파를 행별로 변환합니다.
pub(super) fn map(
    bitmap: &Bitmap,
    cancel: &Cancellation,
    mut pixel: impl FnMut([u8; 4], u32, u32) -> [u8; 4],
) -> HostResult<Bitmap> {
    use super::input::unpremul;
    let mut output = zeroes(bitmap.bytes.len())?;
    let stride = bitmap.width as usize * 4;
    for (y, (src, dst)) in bitmap
        .bytes
        .chunks_exact(stride)
        .zip(output.chunks_exact_mut(stride))
        .enumerate()
    {
        cancel.check()?;
        for (x, (source, target)) in src.chunks_exact(4).zip(dst.chunks_exact_mut(4)).enumerate() {
            let a = source[3];
            let p = pixel(
                [
                    unpremul(source[2], a),
                    unpremul(source[1], a),
                    unpremul(source[0], a),
                    a,
                ],
                x as u32,
                y as u32,
            );
            target.copy_from_slice(&[
                premul(p[2], p[3]),
                premul(p[1], p[3]),
                premul(p[0], p[3]),
                p[3],
            ]);
        }
    }
    Bitmap::new(bitmap.width, bitmap.height, output)
}
