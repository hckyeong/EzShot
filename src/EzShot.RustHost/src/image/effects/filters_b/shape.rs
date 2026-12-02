use super::{argb, integer};
use crate::{
    image::skia::{Bitmap, Graphics, Point, Surface},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

// 아래쪽 영상 반전과 그라데이션 알파를 합성하고 선택된 사선만큼 확장합니다.
pub(super) fn reflection(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    cancel.check()?;
    let percentage = integer(args, "percentage", 20);
    if percentage <= 0 {
        return Ok(source.clone());
    }
    let reflection_height = (source.height as f32 * percentage as f32 / 100.0) as u32;
    let top = source.height + integer(args, "offset", 0) as u32;
    let skew = if args["skew"].as_bool().unwrap_or(false) {
        integer(args, "skew_size", 25).max(0) as f32 / 100.0
    } else {
        0.0
    };
    let width = source.width + (reflection_height as f32 * skew) as u32;
    let mut result = Surface::bgra(graphics.clone(), width, top + reflection_height, None)?;
    result.draw_blend_image(source, source.bounds(), source.bounds(), 255, 4, 3)?;
    if reflection_height == 0 {
        return result.into_bitmap();
    }
    let mut flipped = Surface::bgra(graphics.clone(), source.width, reflection_height, None)?;
    flipped.transform(
        Point::new(0.0, source.height as f32),
        Point::new(0.0, 0.0),
        0.0,
        Point::new(1.0, -1.0),
        |surface| surface.draw_blend_image(source, source.bounds(), source.bounds(), 255, 4, 3),
    )?;
    let min = integer(args, "min_alpha", 0) as u32;
    let max = integer(args, "max_alpha", 255) as u32;
    flipped.draw_linear(
        crate::image::skia::Rect::image(source.width, reflection_height),
        Point::new(0.0, 0.0),
        Point::new(0.0, reflection_height as f32),
        &[max << 24 | 0x00ff_ffff, min << 24 | 0x00ff_ffff],
        &[0.0, 1.0],
        6,
    )?;
    let flipped = flipped.into_bitmap()?;
    result.skewed(
        Point::new(0.0, top as f32),
        Point::new(skew, 0.0),
        |surface| {
            surface.draw_blend_image(
                &flipped,
                flipped.bounds(),
                flipped.bounds().offset(0.0, top as f32),
                255,
                4,
                3,
            )
        },
    )?;
    result.into_bitmap()
}

// 실제 알파 실루엣을 스키아에서 팽창한 후 요청된 간격과 내부를 제거합니다.
pub(super) fn outline(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    cancel.check()?;
    let size = integer(args, "size", 3);
    if size <= 0 {
        return Ok(source.clone());
    }
    let padding = integer(args, "padding", 0);
    let expansion = size + padding;
    let width = source.width + expansion as u32 * 2;
    let height = source.height + expansion as u32 * 2;
    let target = source.bounds().offset(expansion as f32, expansion as f32);
    let mut result = Surface::bgra(graphics.clone(), width, height, None)?;
    result.draw_color_dilate(
        source,
        target,
        argb(args, "color", 0xff00_0000),
        expansion as f32,
    )?;
    if padding > 0 {
        let mut gap = Surface::bgra(graphics.clone(), width, height, None)?;
        gap.draw_color_dilate(source, target, 0xffff_ffff, padding as f32)?;
        let gap = gap.into_bitmap()?;
        result.draw_blend_image(&gap, gap.bounds(), gap.bounds(), 255, 4, 8)?;
    }
    let blend = if args["outline_only"].as_bool().unwrap_or(false) {
        8
    } else {
        3
    };
    result.draw_blend_image(source, source.bounds(), target, 255, 4, blend)?;
    result.into_bitmap()
}

// 원본 파동의 픽셀 표본을 반 코사인으로 구합니다.
fn wave_offset(position: i32, wavelength: i32, depth: i32) -> f32 {
    ((1.0 - (position as f64 * std::f64::consts::PI / wavelength as f64).cos()) * depth as f64
        / 2.0) as f32
}

// 선택된 각 이미지 변을 원본 파장과 표본 간격의 안티앨리어싱 경로로 잘라냅니다.
pub(super) fn wave(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    cancel.check()?;
    let depth = integer(args, "depth", 15);
    let range = integer(args, "range", 20);
    let [top, right, bottom, left] =
        ["top", "right", "bottom", "left"].map(|edge| args[edge].as_bool().unwrap_or(true));
    if depth < 1 || range < 1 || !(top || right || bottom || left) {
        return Ok(source.clone());
    }
    let (w, h) = (source.width as i32, source.height as i32);
    let waves = |extent: i32| (((extent / range + 1) / 2 * 2i32).max(2)) - 1;
    let (wx, wy) = (w / waves(w), h / waves(h));
    let step = (range / depth).clamp(1, 10) as usize;
    let (x0, x1) = (
        if left { depth } else { 0 },
        if right { w - depth } else { w },
    );
    let (y0, y1) = (
        if top { depth } else { 0 },
        if bottom { h - depth } else { h },
    );
    let mut points = Vec::new();
    if top {
        points.extend(
            (x0..x1)
                .step_by(step)
                .chain(std::iter::once(x1))
                .map(|x| Point::new(x as f32, wave_offset(x, wx, depth))),
        );
    } else {
        points.push(Point::new(0.0, 0.0));
    }
    if right {
        points.extend(
            (y0..y1)
                .step_by(step)
                .chain(std::iter::once(y1))
                .map(|y| Point::new((w - depth) as f32 + wave_offset(y, wy, depth), y as f32)),
        );
    } else {
        points.push(Point::new(w as f32, points.last().unwrap().y));
    }
    if bottom {
        points.extend(
            (x0..=x1)
                .rev()
                .step_by(step)
                .chain(std::iter::once(x0))
                .map(|x| Point::new(x as f32, (h - depth) as f32 + wave_offset(x, wx, depth))),
        );
    } else {
        points.push(Point::new(points.last().unwrap().x, h as f32));
    }
    if left {
        points.extend(
            (y0..=y1)
                .rev()
                .step_by(step)
                .chain(std::iter::once(y0))
                .map(|y| Point::new(wave_offset(y, wy, depth), y as f32)),
        );
    } else {
        points.push(Point::new(0.0, points.last().unwrap().y));
    }
    if !top {
        points[0] = Point::new(points.last().unwrap().x, 0.0);
    }
    if points.len() <= 2 {
        return Ok(source.clone());
    }
    let mut result = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    result.clip_polygon_antialiased(&points, |surface| {
        surface.draw_blend_image(source, source.bounds(), source.bounds(), 255, 4, 3)
    })??;
    result.into_bitmap()
}

// 원래 간격의 난수 점과 직선 또는 2차 베지어로 찢긴 가장자리만 잘라냅니다.
pub(super) fn torn(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    use super::styled::random_inclusive;
    cancel.check()?;
    let depth = integer(args, "depth", 20);
    let range = integer(args, "range", 20);
    if depth < 1 || range < 1 {
        return Ok(source.clone());
    }
    let (w, h) = (source.width as i32, source.height as i32);
    let [top, right, bottom, left] =
        ["top", "right", "bottom", "left"].map(|edge| args[edge].as_bool().unwrap_or(true));
    if (w / range < 2 && h / range < 2) || !(top || right || bottom || left) {
        return Ok(source.clone());
    }
    let (top, bottom) = (top && w / range > 1, bottom && w / range > 1);
    let (right, left) = (right && h / range > 1, left && h / range > 1);
    let (x0, x1) = (
        if left { depth } else { 0 },
        if right { w - depth } else { w },
    );
    let (y0, y1) = (
        if top { depth } else { 0 },
        if bottom { h - depth } else { h },
    );
    let step = range as usize;
    let mut points = Vec::new();
    if top {
        for x in (x0..x1).step_by(step) {
            points.push(Point::new(x as f32, random_inclusive(0, depth)? as f32));
        }
    } else {
        points.extend([Point::new(0.0, 0.0), Point::new(w as f32, 0.0)]);
    }
    if right {
        for y in (y0..y1).step_by(step) {
            points.push(Point::new(
                (w - depth + random_inclusive(0, depth)?) as f32,
                y as f32,
            ));
        }
    } else {
        points.extend([Point::new(w as f32, 0.0), Point::new(w as f32, h as f32)]);
    }
    if bottom {
        for x in (x0..=x1).rev().step_by(step) {
            points.push(Point::new(
                x as f32,
                (h - depth + random_inclusive(0, depth)?) as f32,
            ));
        }
    } else {
        points.extend([Point::new(w as f32, h as f32), Point::new(0.0, h as f32)]);
    }
    if left {
        for y in (y0..=y1).rev().step_by(step) {
            points.push(Point::new(random_inclusive(0, depth)? as f32, y as f32));
        }
    } else {
        points.extend([Point::new(0.0, h as f32), Point::new(0.0, 0.0)]);
    }
    points.dedup();
    if points.len() > 1 && points.first() == points.last() {
        points.pop();
    }
    let mut result = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    if points.len() > 2 {
        let draw = |surface: &mut Surface| {
            surface.draw_blend_image(source, source.bounds(), source.bounds(), 255, 4, 3)
        };
        if args["curved"].as_bool().unwrap_or(false) {
            result.clip_quadratic_antialiased(&points, draw)??;
        } else {
            result.clip_polygon_antialiased(&points, draw)??;
        }
    }
    result.into_bitmap()
}
