use super::{Document, Draft, Presentation};
use crate::image::{
    input::unpremul,
    scene::{self, Scene, Shape},
    skia::{Bitmap, Point, Surface},
};
use crate::protocol::{BINARY_MAX, Cancellation, HostResult};
use std::sync::Arc;

const TILE: u32 = 256;
const BUDGET: f64 = 48. * 1024. * 1024.;

struct Part {
    layer: i32,
    x: i32,
    y: i32,
    bitmap: Bitmap,
}

impl Document {
    // 원본·확정 장면·포인터 타일·자유변형을 현재 세대의 바이너리 프레임으로 내보냅니다.
    pub fn frame(&mut self, force: bool, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        if force {
            self.presented = Presentation::default();
        }
        let output = self.render_frame(cancel);
        if output.is_err() {
            self.presented = Presentation::default();
        }
        output
    }

    // 텍스트나 효과 미리보기 비트맵을 문서에서 분리해 같은 표시 규약으로 보냅니다.
    pub fn effect_frame(&mut self, image: &Bitmap, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        self.presented = Presentation::default();
        self.base_packet(image, cancel)
    }

    // 이미지 없는 편집창도 기존 24바이트 프레임 헤더로 초기화합니다.
    pub fn empty_frame(cancel: &Cancellation) -> HostResult<Vec<u8>> {
        pack(0, 0, 1, 1., vec![], cancel)
    }

    // 지우개·그리기·정지 장면을 구분해 변경 영역에만 새 픽셀을 싣습니다.
    fn render_frame(&mut self, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        let (w, h) = (self.scene.base.width, self.scene.base.height);
        if !self.show_original
            && let Some(transform) = &self.transform
        {
            let state = &mut self.presented;
            if state.mode == 4 && state.subject == transform.id {
                return pack(w, h, 0, 1., vec![], cancel);
            }
            let pixels =
                w as f64 * h as f64 + transform.image.width as f64 * transform.image.height as f64;
            let scale = limit(pixels);
            let background = scaled(&self.graphics, &transform.background, scale)?;
            let foreground = scaled(&self.graphics, &transform.image, scale)?;
            let packet = pack(
                w,
                h,
                4,
                scale,
                vec![
                    Part {
                        layer: 0,
                        x: 0,
                        y: 0,
                        bitmap: background,
                    },
                    Part {
                        layer: 4,
                        x: 0,
                        y: 0,
                        bitmap: foreground,
                    },
                ],
                cancel,
            )?;
            state.mode = 4;
            state.subject = transform.id;
            return Ok(packet);
        }
        if !self.show_original {
            if matches!(self.draft, Some(Draft::Erase(_))) {
                return self.eraser_packet(cancel);
            }
            if let Some(Draft::Edit {
                index,
                origin,
                movement: Some(movement),
                ..
            }) = &self.draft
                && movement.active
            {
                return self.move_packet(*index, &origin.clone(), cancel);
            }
            let active = match &self.draft {
                Some(Draft::Draw(shape)) => Some((None, shape.clone())),
                Some(Draft::Edit {
                    index,
                    shape,
                    movement: None,
                    ..
                }) => Some((Some(*index), shape.clone())),
                _ => None,
            };
            if let Some((index, shape)) = active {
                return self.draft_packet(index, &shape, cancel);
            }
        }
        if self.presented.mode == 1 && self.presented.version == self.content_version {
            return pack(w, h, 0, 1., vec![], cancel);
        }
        let bitmap = if self.show_original {
            self.original.clone()
        } else {
            self.bitmap(cancel)?
        };
        let output = self.base_packet(&bitmap, cancel)?;
        self.presented.mode = 1;
        self.presented.version = self.content_version;
        Ok(output)
    }

    // 지우개는 합성 결과를 타일로 교체하여 투명해진 부분도 드래그 도중 바로 표시합니다.
    fn eraser_packet(&mut self, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        let (w, h) = (self.scene.base.width, self.scene.base.height);
        let Some(Draft::Erase(eraser)) = &self.draft else { unreachable!(); };
        let reset = self.presented.mode != 6 || self.presented.subject != eraser.id;
        let scale = limit(w as f64 * h as f64);
        let mut parts = Vec::new();
        if reset {
            let base = self.bitmap(cancel)?;
            parts.push(Part { layer: 2, x: 0, y: 0, bitmap: scaled(&self.graphics, &base, scale)? });
        }
        let Some(Draft::Erase(eraser)) = &self.draft else { unreachable!(); };
        let dirty = eraser.dirty.intersect(self.scene.base.bounds());
        if !dirty.empty() {
            let (pw, ph) = scaled_size(w, h, scale);
            let x0 = (dirty.left * scale).floor().max(0.) as u32 / TILE;
            let y0 = (dirty.top * scale).floor().max(0.) as u32 / TILE;
            let x1 = ((dirty.right * scale).ceil() as u32).min(pw).div_ceil(TILE);
            let y1 = ((dirty.bottom * scale).ceil() as u32).min(ph).div_ceil(TILE);
            for ty in y0..y1 {
                for tx in x0..x1 {
                    cancel.check()?;
                    let (x, y) = (tx * TILE, ty * TILE);
                    let (tw, th) = ((pw - x).min(TILE), (ph - y).min(TILE));
                    let mut tile = Surface::bgra(self.graphics.clone(), tw, th, None)?;
                    let region = crate::image::skia::Rect::new(x as f32 / scale, y as f32 / scale,
                        (x + tw) as f32 / scale, (y + th) as f32 / scale);
                    tile.transform(Point::new(-(x as f32), -(y as f32)), Point::default(), 0., Point::new(scale, scale),
                        |target| -> HostResult<()> {
                            let scene = &eraser.scene;
                            target.image(&scene.base, scene.base.bounds(), scene.base.bounds(), 255)?;
                            for shape in scene.shapes.iter().filter(|s| s.tool == "Spotlight")
                                .chain(scene.shapes.iter().filter(|s| s.tool != "Spotlight" && !s.visual().intersect(region).empty())) {
                                cancel.check()?;
                                scene::draw(target, &scene.base, shape, cancel)?;
                            }
                            Ok(())
                        })?;
                    parts.push(Part { layer: 2, x: x as i32, y: y as i32, bitmap: tile.into_bitmap()? });
                }
            }
        }
        let mode = if reset { 2 } else if parts.is_empty() { 0 } else { 3 };
        let packet = pack(w, h, mode, scale, parts, cancel)?;
        self.presented.mode = 6;
        self.presented.subject = eraser.id;
        if let Some(Draft::Erase(eraser)) = &mut self.draft { eraser.dirty = Default::default(); }
        Ok(packet)
    }

    // 이동 이미지와 전후 정지 레이어를 한 번 보내고 이후에는 배치만 변경합니다.
    fn move_packet(
        &mut self,
        index: usize,
        shape: &Shape,
        cancel: &Cancellation,
    ) -> HostResult<Vec<u8>> {
        let (w, h) = (self.scene.base.width, self.scene.base.height);
        if self.presented.mode == 5
            && self.presented.subject == shape.id
            && self.presented.version == self.content_version
        {
            return pack(w, h, 0, 1., vec![], cancel);
        }
        let mut rect = scene::rotate_bounds(shape.bounds(), shape.rotation);
        rect.left = rect.left.floor();
        rect.top = rect.top.floor();
        rect.right = rect.right.ceil();
        rect.bottom = rect.bottom.ceil();
        let above: Vec<_> = self.scene.shapes[index + 1..]
            .iter()
            .filter(|item| item.tool != "Spotlight")
            .collect();
        let scene_pixels = (w as f64 * h as f64) * if above.is_empty() { 1. } else { 2. };
        let scale = limit(scene_pixels + f64::from(rect.width()) * f64::from(rect.height()));
        let (ow, oh) = scaled_size(w, h, scale);
        let (mw, mh) = scaled_size(rect.width() as u32, rect.height() as u32, scale);
        let mut bottom = Surface::bgra(self.graphics.clone(), ow, oh, None)?;
        bottom.transform(
            Point::default(),
            Point::default(),
            0.,
            Point::new(scale, scale),
            |canvas| -> HostResult<()> {
                let base = &self.scene.base;
                canvas.image(base, base.bounds(), base.bounds(), 255)?;
                for item in self
                    .scene
                    .shapes
                    .iter()
                    .filter(|item| item.tool == "Spotlight")
                    .chain(
                        self.scene.shapes[..index]
                            .iter()
                            .filter(|item| item.tool != "Spotlight"),
                    )
                {
                    cancel.check()?;
                    scene::draw(canvas, base, item, cancel)?;
                }
                Ok(())
            },
        )?;
        let mut moving = Surface::bgra(self.graphics.clone(), mw, mh, None)?;
        moving.transform(
            Point::new(-rect.left * scale, -rect.top * scale),
            Point::default(),
            0.,
            Point::new(scale, scale),
            |canvas| scene::draw(canvas, &self.scene.base, shape, cancel),
        )?;
        let mut parts = vec![
            Part {
                layer: 1,
                x: 0,
                y: 0,
                bitmap: bottom.into_bitmap()?,
            },
            Part {
                layer: 4,
                x: (rect.left * scale).round_ties_even() as i32,
                y: (rect.top * scale).round_ties_even() as i32,
                bitmap: moving.into_bitmap()?,
            },
        ];
        if !above.is_empty() {
            let mut top = Surface::bgra(self.graphics.clone(), ow, oh, None)?;
            top.transform(
                Point::default(),
                Point::default(),
                0.,
                Point::new(scale, scale),
                |canvas| -> HostResult<()> {
                    for item in above {
                        cancel.check()?;
                        scene::draw(canvas, &self.scene.base, item, cancel)?;
                    }
                    Ok(())
                },
            )?;
            parts.push(Part {
                layer: 3,
                x: 0,
                y: 0,
                bitmap: top.into_bitmap()?,
            });
        }
        let packet = pack(w, h, 5, scale, parts, cancel)?;
        self.presented = Presentation {
            mode: 5,
            version: self.content_version,
            subject: shape.id,
            ..Presentation::default()
        };
        Ok(packet)
    }

    // 전체 그림 표시에는 원본 크기와 필요할 때만 줄인 전송 픽셀을 사용합니다.
    fn base_packet(&self, image: &Bitmap, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        let scale = limit(image.width as f64 * image.height as f64);
        let bitmap = scaled(&self.graphics, image, scale)?;
        pack(
            image.width,
            image.height,
            1,
            scale,
            vec![Part {
                layer: 0,
                x: 0,
                y: 0,
                bitmap,
            }],
            cancel,
        )
    }

    // 대상 도형과 이전 경계가 영향을 주는 타일만 렌더링합니다.
    fn draft_packet(
        &mut self,
        index: Option<usize>,
        shape: &Shape,
        cancel: &Cancellation,
    ) -> HostResult<Vec<u8>> {
        let (w, h) = (self.scene.base.width, self.scene.base.height);
        let scale = limit(w as f64 * h as f64 * if index.is_some() { 3. } else { 2. });
        let reset = self.presented.mode != 2
            || self.presented.subject != shape.id
            || self.presented.version != self.content_version;
        let mut parts = Vec::new();
        if reset {
            let bottom = if let Some(index) = index {
                let scene = Scene {
                    base: self.scene.base.clone(),
                    source_bounds: self.scene.source_bounds,
                    shapes: self.scene.shapes[..index].to_vec(),
                };
                scene::render(&self.graphics, &scene, None, cancel)?
            } else {
                self.bitmap(cancel)?
            };
            parts.push(Part {
                layer: 1,
                x: 0,
                y: 0,
                bitmap: scaled(&self.graphics, &bottom, scale)?,
            });
            if let Some(index) = index
                && index + 1 < self.scene.shapes.len()
            {
                let (ow, oh) = scaled_size(w, h, scale);
                let mut above = Surface::bgra(self.graphics.clone(), ow, oh, None)?;
                above.transform(
                    Point::default(),
                    Point::default(),
                    0.,
                    Point::new(scale, scale),
                    |target| -> HostResult<()> {
                        for shape in &self.scene.shapes[index + 1..] {
                            cancel.check()?;
                            scene::draw(target, &self.scene.base, shape, cancel)?;
                        }
                        Ok(())
                    },
                )?;
                parts.push(Part {
                    layer: 3,
                    x: 0,
                    y: 0,
                    bitmap: above.into_bitmap()?,
                });
            }
        }
        let visual = if shape.tool == "Spotlight" {
            self.scene.base.bounds()
        } else {
            shape.visual()
        };
        let dirty = if reset {
            visual
        } else if shape.tool == "Pen"
            && self.presented.point_count > 1
            && shape.points.len() >= self.presented.point_count
        {
            if shape.points.len() == self.presented.point_count {
                return pack(w, h, 0, scale, vec![], cancel);
            }
            super::pointer::polygon_bounds(
                &shape.points[self.presented.point_count.saturating_sub(2)..],
            )
            .inflate(shape.style().width + 3.)
        } else {
            visual.union(self.presented.bounds)
        };
        let dirty = dirty.intersect(self.scene.base.bounds());
        if !dirty.empty() {
            let (pw, ph) = scaled_size(w, h, scale);
            let x0 = (dirty.left * scale).floor() as u32 / TILE;
            let y0 = (dirty.top * scale).floor() as u32 / TILE;
            let x1 = ((dirty.right * scale).ceil() as u32).min(pw).div_ceil(TILE);
            let y1 = ((dirty.bottom * scale).ceil() as u32)
                .min(ph)
                .div_ceil(TILE);
            for ty in y0..y1 {
                for tx in x0..x1 {
                    cancel.check()?;
                    let (x, y) = (tx * TILE, ty * TILE);
                    let (tw, th) = ((pw - x).min(TILE), (ph - y).min(TILE));
                    let mut tile = Surface::bgra(self.graphics.clone(), tw, th, None)?;
                    tile.transform(
                        Point::new(-(x as f32), -(y as f32)),
                        Point::default(),
                        0.,
                        Point::new(scale, scale),
                        |tile| scene::draw(tile, &self.scene.base, shape, cancel),
                    )?;
                    parts.push(Part {
                        layer: 2,
                        x: x as i32,
                        y: y as i32,
                        bitmap: tile.into_bitmap()?,
                    });
                }
            }
        }
        let packet = pack(
            w,
            h,
            if reset {
                2
            } else if parts.is_empty() {
                0
            } else {
                3
            },
            scale,
            parts,
            cancel,
        )?;
        self.presented = Presentation {
            mode: 2,
            version: self.content_version,
            subject: shape.id,
            bounds: visual,
            point_count: shape.points.len(),
        };
        Ok(packet)
    }
}

// 호스트 프레임은 실제 UI 기준까지 선명도를 유지하면서 48MiB 표시 예산을 적용합니다.
fn limit(pixels: f64) -> f32 {
    (BUDGET / (4. * pixels)).sqrt().min(1.) as f32
}

// 표시용 픽셀의 올림 경계를 모든 타일에 동일하게 사용합니다.
fn scaled_size(w: u32, h: u32, s: f32) -> (u32, u32) {
    (
        (w as f32 * s).ceil().max(1.) as u32,
        (h as f32 * s).ceil().max(1.) as u32,
    )
}

// 전체 프레임이 전송 예산보다 크면 원본 저장 해상도와 분리하여 축소합니다.
fn scaled(
    graphics: &Arc<crate::image::skia::Graphics>,
    bitmap: &Bitmap,
    scale: f32,
) -> HostResult<Bitmap> {
    if scale >= 1. {
        return Ok(bitmap.clone());
    }
    let (w, h) = scaled_size(bitmap.width, bitmap.height, scale);
    scene::resize(graphics, bitmap, w, h)
}

// 프런트의 ImageData가 요구하는 비선곱 RGBA를 C ABI의 BGRA에서 복원합니다.
fn pack(
    w: u32,
    h: u32,
    mode: i32,
    scale: f32,
    parts: Vec<Part>,
    cancel: &Cancellation,
) -> HostResult<Vec<u8>> {
    let mut length = 24usize;
    for part in &parts {
        length = length
            .checked_add(20 + part.bitmap.bytes.len())
            .ok_or("이미지 프레임이 너무 큽니다.")?;
    }
    if length > BINARY_MAX {
        return Err("이미지 표시 레이어의 전송 용량을 초과했습니다.".into());
    }
    let mut output = Vec::new();
    output
        .try_reserve_exact(length)
        .map_err(|_| "표시 프레임 메모리가 부족합니다.")?;
    output.extend_from_slice(b"EZIM");
    for value in [w as i32, h as i32, mode, parts.len() as i32] {
        output.extend_from_slice(&value.to_le_bytes());
    }
    output.extend_from_slice(&scale.to_le_bytes());
    for part in parts {
        for value in [
            part.layer,
            part.x,
            part.y,
            part.bitmap.width as i32,
            part.bitmap.height as i32,
        ] {
            output.extend_from_slice(&value.to_le_bytes());
        }
        let stride = part.bitmap.width as usize * 4;
        for row in part.bitmap.bytes.chunks_exact(stride) {
            cancel.check()?;
            for source in row.chunks_exact(4) {
                let a = source[3];
                output.extend_from_slice(&[
                    unpremul(source[2], a),
                    unpremul(source[1], a),
                    unpremul(source[0], a),
                    a,
                ]);
            }
        }
    }
    Ok(output)
}
