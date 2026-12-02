use super::rounded;
use crate::{
    image::{
        document::operations::turn,
        input::{choice, number, parse_color, unpremul},
        scene,
        skia::{Bitmap, Graphics, Point, Rect, Surface},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

mod warp;

// 원본 기본 크기·회전·자르기·타일을 연결하고 별도의 위치 왜곡 계열로 이어집니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    id: &str,
    values: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    let n = |key: &str| number(values, key, 0.);
    let flag = |key: &str| values[key].as_bool().unwrap_or(false);
    let w = bitmap.width;
    let h = bitmap.height;
    Some(match id {
        "rotate_180" => turn(bitmap, 3, cancel),
        "rotate_90_clockwise" => turn(bitmap, 6, cancel),
        "rotate_90_counter_clockwise" => turn(bitmap, 8, cancel),
        "rotate_custom_angle" => rotate(
            graphics,
            bitmap,
            n("angle") as f32,
            flag("auto_resize"),
            cancel,
        ),
        "skew" => skew(
            graphics,
            bitmap,
            n("horizontally") as f32,
            n("vertically") as f32,
            flag("auto_resize"),
        ),
        "flip_horizontal" => turn(bitmap, 2, cancel),
        "flip_vertical" => turn(bitmap, 4, cancel),
        "flip" => match (flag("horizontally"), flag("vertically")) {
            (true, true) => turn(bitmap, 3, cancel),
            (true, false) => turn(bitmap, 2, cancel),
            (false, true) => turn(bitmap, 4, cancel),
            _ => Ok(bitmap.clone()),
        },
        "rounded_corners" => rounded(graphics, bitmap, n("corner_radius") as f32),
        "scale" => {
            let x = n("width_percentage") as f32 / 100.;
            let y = n("height_percentage") as f32 / 100.;
            let (mut out_w, mut out_h) = (
                (w as f32 * x).round_ties_even() as u32,
                (h as f32 * y).round_ties_even() as u32,
            );
            if out_w == 0 {
                out_w = (out_h as f32 / h as f32 * w as f32).round_ties_even() as u32;
            } else if out_h == 0 {
                out_h = (out_w as f32 / w as f32 * h as f32).round_ties_even() as u32;
            }
            if out_w == 0 || out_h == 0 {
                Ok(bitmap.clone())
            } else {
                scale(graphics, bitmap, out_w, out_h)
            }
        }
        "resize_image" => {
            let requested_w = n("width") as u32;
            let requested_h = n("height") as u32;
            let (ow, oh) = if flag("maintain_aspect_ratio") {
                let ratio = (requested_w as f64 / w as f64).max(requested_h as f64 / h as f64);
                if ratio <= 0. {
                    (w, h)
                } else {
                    (
                        (w as f64 * ratio).round_ties_even().max(1.) as u32,
                        (h as f64 * ratio).round_ties_even().max(1.) as u32,
                    )
                }
            } else {
                (
                    if requested_w == 0 { w } else { requested_w },
                    if requested_h == 0 { h } else { requested_h },
                )
            };
            scale(graphics, bitmap, ow, oh)
        }
        "crop_image" => {
            let x = (n("x") as u32).min(w);
            let y = (n("y") as u32).min(h);
            let dw = (n("width") as u32).min(w - x);
            let dh = (n("height") as u32).min(h - y);
            if dw == 0 || dh == 0 {
                Ok(bitmap.clone())
            } else {
                scene::crop(
                    bitmap,
                    Rect::new(x as f32, y as f32, (x + dw) as f32, (y + dh) as f32),
                    cancel,
                )
            }
        }
        "auto_crop_image" => auto_crop(bitmap, n("tolerance") as u8, cancel),
        "resize_canvas" => canvas(graphics, bitmap, values),
        "symmetry" => symmetry(graphics, bitmap, n("direction") as u8),
        "tile_repeat" | "tile_shuffle" => {
            tile(graphics, bitmap, values, id == "tile_shuffle", cancel)
        }
        _ => return warp::apply(graphics, bitmap, id, values, cancel),
    })
}

// 기존 효과의 Catmull–Rom 보간으로 지정된 크기에 맞춥니다.
pub(super) fn scale(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    w: u32,
    h: u32,
) -> HostResult<Bitmap> {
    if w == bitmap.width && h == bitmap.height {
        return Ok(bitmap.clone());
    }
    let mut canvas = Surface::bgra(graphics.clone(), w, h, None)?;
    canvas.draw_sampled_image(bitmap, bitmap.bounds(), Rect::image(w, h), 255, 0, false)?;
    canvas.into_bitmap()
}

// 배경 코너와 다른 픽셀만 보존하고 동일한 면은 1픽셀 투명 이미지로 자릅니다.
fn auto_crop(bitmap: &Bitmap, tolerance: u8, cancel: &Cancellation) -> HostResult<Bitmap> {
    let rgb = |p: &[u8]| {
        [
            unpremul(p[0], p[3]),
            unpremul(p[1], p[3]),
            unpremul(p[2], p[3]),
            p[3],
        ]
    };
    let reference = rgb(&bitmap.bytes[..4]);
    let (mut l, mut t, mut r, mut b) = (bitmap.width, bitmap.height, 0, 0);
    let width = bitmap.width as usize * 4;
    for (y, row) in bitmap.bytes.chunks_exact(width).enumerate() {
        cancel.check()?;
        for (x, pixel) in row.chunks_exact(4).enumerate() {
            if rgb(pixel)
                .iter()
                .zip(reference)
                .any(|(a, b)| a.abs_diff(b) > tolerance)
            {
                l = l.min(x as u32);
                r = r.max(x as u32 + 1);
                t = t.min(y as u32);
                b = b.max(y as u32 + 1);
            }
        }
    }
    if r <= l || b <= t {
        return Bitmap::new(1, 1, vec![0; 4]);
    }
    scene::crop(
        bitmap,
        Rect::new(l as f32, t as f32, r as f32, b as f32),
        cancel,
    )
}

// 임의 회전은 가시 범위를 구하고 자동 확장 여부에 따라 중심을 유지합니다.
fn rotate(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    angle: f32,
    expand: bool,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let angle = angle.rem_euclid(360.);
    if angle == 0. {
        return Ok(bitmap.clone());
    }
    if expand {
        match angle {
            90. => return turn(bitmap, 6, cancel),
            180. => return turn(bitmap, 3, cancel),
            270. => return turn(bitmap, 8, cancel),
            _ => {}
        }
    }
    let (w, h) = (bitmap.width as f32, bitmap.height as f32);
    let (sin, cos) = angle.to_radians().sin_cos();
    let (ow, oh) = if expand {
        (
            (w * cos.abs() + h * sin.abs()).ceil() as u32,
            (w * sin.abs() + h * cos.abs()).ceil() as u32,
        )
    } else {
        (bitmap.width, bitmap.height)
    };
    let mut canvas = Surface::bgra(graphics.clone(), ow, oh, None)?;
    let center = Point::new(w / 2., h / 2.);
    let offset = Point::new((ow as f32 - w) / 2., (oh as f32 - h) / 2.);
    canvas.transform(offset, center, angle, Point::new(1., 1.), |target| {
        target.draw_sampled_image(bitmap, bitmap.bounds(), bitmap.bounds(), 255, 4, false)
    })?;
    canvas.into_bitmap()
}

// 두 경사축의 모서리 바운드를 계산하고 원래 Skia 경사 변환을 적용합니다.
fn skew(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    x: f32,
    y: f32,
    expand: bool,
) -> HostResult<Bitmap> {
    if x == 0. && y == 0. {
        return Ok(bitmap.clone());
    }
    let (x, y) = (x.to_radians().tan(), y.to_radians().tan());
    let (w, h) = (bitmap.width as f32, bitmap.height as f32);
    let (ow, oh, offset) = if expand {
        (
            (w + (h * x).abs()).ceil() as u32,
            (h + (w * y).abs()).ceil() as u32,
            Point::new(-(h * x).min(0.), -(w * y).min(0.)),
        )
    } else {
        (bitmap.width, bitmap.height, Point::default())
    };
    let mut canvas = Surface::bgra(graphics.clone(), ow, oh, None)?;
    canvas.skew_image(bitmap, offset, Point::new(x, y))?;
    canvas.into_bitmap()
}

// 캔버스 크기 효과에서 음수 여백은 해당 방향 자르기, 양수 여백은 채움입니다.
fn canvas(graphics: &Arc<Graphics>, bitmap: &Bitmap, values: &Value) -> HostResult<Bitmap> {
    let margins = ["left", "top", "right", "bottom"].map(|key| number(values, key, 0.) as i32);
    let w = bitmap.width as i64 + margins[0] as i64 + margins[2] as i64;
    let h = bitmap.height as i64 + margins[1] as i64 + margins[3] as i64;
    if w < 1 || h < 1 {
        return Ok(bitmap.clone());
    }
    let mut target = Surface::bgra(graphics.clone(), w as u32, h as u32, None)?;
    target.clear(parse_color(choice(values, "background_color", "#00FFFFFF")).unwrap_or(0));
    target.draw_sampled_image(
        bitmap,
        bitmap.bounds(),
        bitmap.bounds().offset(margins[0] as f32, margins[1] as f32),
        255,
        4,
        false,
    )?;
    target.into_bitmap()
}

// 대칭 효과는 기존 바탕 위에서 선택한 절반만 중앙축에 반사합니다.
fn symmetry(graphics: &Arc<Graphics>, bitmap: &Bitmap, direction: u8) -> HostResult<Bitmap> {
    let w = bitmap.width as f32;
    let h = bitmap.height as f32;
    let (bounds, pivot, factor) = match direction {
        0 => (
            Rect::new(0., 0., w / 2., h),
            Point::new(w / 2., 0.),
            Point::new(-1., 1.),
        ),
        1 => (
            Rect::new(w / 2., 0., w, h),
            Point::new(w / 2., 0.),
            Point::new(-1., 1.),
        ),
        2 => (
            Rect::new(0., 0., w, h / 2.),
            Point::new(0., h / 2.),
            Point::new(1., -1.),
        ),
        _ => (
            Rect::new(0., h / 2., w, h),
            Point::new(0., h / 2.),
            Point::new(1., -1.),
        ),
    };
    let mut target = Surface::bgra(
        graphics.clone(),
        bitmap.width,
        bitmap.height,
        Some(&bitmap.bytes),
    )?;
    target.transform(Point::default(), pivot, 0., factor, |target| {
        target.draw_sampled_image(bitmap, bounds, bounds, 255, 4, false)
    })?;
    target.into_bitmap()
}

// 반복 또는 고정 시드 셔플을 원본 타일의 같은 기하로 캔버스에 배치합니다.
fn tile(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    values: &Value,
    shuffle: bool,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let cols = number(values, "columns", 1.) as usize;
    let rows = number(values, "rows", 1.) as usize;
    let gap = if shuffle {
        number(values, "gap", 0.) as f32 / 2.
    } else {
        0.
    };
    let mut order: Vec<_> = (0..cols * rows).collect();
    if shuffle {
        let mut seed = 42i32;
        for i in (1..order.len()).rev() {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            order.swap(i, (seed as usize & 0x7fff_ffff) % (i + 1));
        }
    }
    let mut target = Surface::bgra(graphics.clone(), bitmap.width, bitmap.height, None)?;
    if shuffle {
        target.clear(parse_color(choice(values, "gap_color", "#FF000000")).unwrap_or(0));
    }
    let [width, height] = [
        bitmap.width as f32 / cols as f32,
        bitmap.height as f32 / rows as f32,
    ];
    let area = |index: usize, inset: f32| {
        let (x, y) = (
            (index % cols) as f32 * width,
            (index / cols) as f32 * height,
        );
        Rect::new(x + inset, y + inset, x + width - inset, y + height - inset)
    };
    for (dst, src) in order.into_iter().enumerate() {
        if dst % cols == 0 {
            cancel.check()?;
        }
        let from = if shuffle {
            area(src, 0.)
        } else {
            bitmap.bounds()
        };
        target.draw_sampled_image(bitmap, from, area(dst, gap), 255, 4, false)?;
    }
    target.into_bitmap()
}
