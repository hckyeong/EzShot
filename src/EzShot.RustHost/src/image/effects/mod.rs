use super::{
    input::{catalog, validate},
    scene,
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
    shadow_options(
        graphics,
        image,
        radius,
        opacity,
        5,
        5,
        0xff00_0000,
        true,
        cancel,
    )
}

// 그림자 크기·오프셋·색상과 캔버스 자동 확장을 같은 원본 알파에서 만듭니다.
pub(super) fn shadow_options(
    graphics: &Arc<Graphics>,
    image: &Bitmap,
    radius: u32,
    opacity: f64,
    dx: i32,
    dy: i32,
    color: u32,
    expand: bool,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let pad = if expand { radius as i32 * 2 } else { 0 };
    let left = if expand { pad.max(pad - dx) } else { 0 };
    let top = if expand { pad.max(pad - dy) } else { 0 };
    let right = if expand { pad.max(pad + dx) } else { 0 };
    let bottom = if expand { pad.max(pad + dy) } else { 0 };
    let w = image.width + left as u32 + right as u32;
    let h = image.height + top as u32 + bottom as u32;
    let mut mask = Surface::bgra(graphics.clone(), w, h, None)?;
    let from = image.bounds();
    mask.image(
        image,
        from,
        from.offset((left + dx) as f32, (top + dy) as f32),
        255,
    )?;
    let mask = mask.into_bitmap()?;
    let mut pixels = zeroes(mask.bytes.len())?;
    let argb = color.to_le_bytes();
    for (source, target) in mask.bytes.chunks_exact(4).zip(pixels.chunks_exact_mut(4)) {
        let a = ((source[3] as f64 * argb[3] as f64 / 255.) * opacity.clamp(0., 1.)).round() as u8;
        target.copy_from_slice(&[
            premul(argb[0], a),
            premul(argb[1], a),
            premul(argb[2], a),
            a,
        ]);
    }
    let painted = Bitmap::new(w, h, pixels)?;
    let shaded = if radius > 0 {
        scene::filter(&painted, 1, 1, radius as f64 / 2., cancel)?
    } else {
        painted
    };
    let mut canvas = Surface::bgra(graphics.clone(), w, h, Some(&shaded.bytes))?;
    canvas.image(image, from, from.offset(left as f32, top as f32), 255)?;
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
