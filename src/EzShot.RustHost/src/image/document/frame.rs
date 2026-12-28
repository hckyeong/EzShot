use super::{Document, Draft, Presentation};
use crate::image::{
    input::unpremul,
    scene::{self, Shape},
    skia::{Bitmap, Graphics, Point, Rect, Surface},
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
            match &self.draft {
                Some(Draft::Erase(_)) => return self.eraser_packet(cancel),
                Some(Draft::Draw(shape)) => return self.draft_packet(None, &shape.clone(), cancel),
                Some(Draft::Edit {
                    index,
                    origin,
                    shape,
                    movement,
                    ..
                }) => {
                    let (index, shape) = (*index, shape.clone());
                    if movement.is_none() {
                        return self.draft_packet(index, &shape, cancel);
                    }
                    if movement.as_ref().is_some_and(|movement| movement.active) {
                        return self.move_packet(index, &origin.clone(), &shape, cancel);
                    }
                }
                _ => {}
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
        self.presented = Presentation {
            mode: 1,
            version: self.content_version,
            ..Presentation::default()
        };
        Ok(output)
    }

    // 지우개는 합성 결과를 조각으로 교체하여 투명해진 부분도 드래그 도중 바로 표시합니다.
    fn eraser_packet(&mut self, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        let (w, h) = (self.scene.base.width, self.scene.base.height);
        let scale = limit(w as f64 * h as f64);
        let committed = self.bitmap(cancel)?;
        let Some(Draft::Erase(eraser)) = &mut self.draft else {
            unreachable!();
        };
        let reset = self.presented.mode != 6 || self.presented.subject != eraser.id;
        let mut parts = Vec::new();
        if reset {
            parts.push(Part {
                layer: 2,
                x: 0,
                y: 0,
                bitmap: scaled(&self.graphics, &committed, scale)?,
            });
        }
        let items: Vec<_> = eraser.scene.ordered().collect();
        parts.extend(replaced(&self.graphics, &eraser.scene.base, &items, eraser.dirty, scale, cancel)?);
        let mode = if reset { 2 } else if parts.is_empty() { 0 } else { 3 };
        let packet = pack(w, h, mode, scale, parts, cancel)?;
        self.presented = Presentation {
            mode: 6,
            subject: eraser.id,
            ..Presentation::default()
        };
        eraser.dirty = Rect::default();
        Ok(packet)
    }

    // 이동 이미지와 전후 정지 레이어를 한 번 보내고 이후에는 배치만 변경합니다.
    fn move_packet(
        &mut self,
        index: Option<usize>,
        origin: &Shape,
        shape: &Shape,
        cancel: &Cancellation,
    ) -> HostResult<Vec<u8>> {
        let base = &self.scene.base;
        let (w, h, canvas) = (base.width, base.height, base.bounds());
        let (below, above) = self.scene.around(index, origin);
        // 위에 놓인 가리기 도구는 사진이 지나갈 때마다 바뀌므로 합성 결과로 교체합니다.
        if above.iter().any(|item| item.samples()) {
            return self.composed_packet(index, shape, Some(origin), cancel);
        }
        if self.presented.mode == 5
            && self.presented.subject == shape.id
            && self.presented.version == self.content_version
        {
            return pack(w, h, 0, 1., vec![], cancel);
        }
        let rect = origin.extent(canvas);
        let scene_pixels = (w as f64 * h as f64) * if above.is_empty() { 1. } else { 2. };
        let scale = limit(scene_pixels + f64::from(rect.width()) * f64::from(rect.height()));
        let bottom = scene::compose(&self.graphics, base, canvas, below, cancel)?.into_bitmap()?;
        let mut parts = vec![
            Part {
                layer: 1,
                x: 0,
                y: 0,
                bitmap: scaled(&self.graphics, &bottom, scale)?,
            },
            detached(&self.graphics, origin, canvas, scale)?,
        ];
        if !above.is_empty() {
            parts.push(overlay(&self.graphics, &above, canvas, scale, cancel)?);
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

    // 가리기 도구가 걸린 편집은 바뀐 영역의 합성 결과로 캔버스를 교체합니다.
    // 옮기는 사진은 캔버스 밖으로 나간 부분만 보이도록 한 번 따로 보냅니다.
    fn composed_packet(
        &mut self,
        index: Option<usize>,
        shape: &Shape,
        moving: Option<&Shape>,
        cancel: &Cancellation,
    ) -> HostResult<Vec<u8>> {
        let committed = self.bitmap(cancel)?;
        let base = &self.scene.base;
        let (w, h, canvas) = (base.width, base.height, base.bounds());
        let (below, above) = self.scene.around(index, shape);
        let reset = self.presented.mode != 7
            || self.presented.subject != shape.id
            || self.presented.version != self.content_version;
        let detail = moving.map_or(Rect::default(), |item| item.extent(canvas));
        let scale =
            limit(w as f64 * h as f64 + f64::from(detail.width()) * f64::from(detail.height()));
        let mut parts = Vec::new();
        let (bottom, previous) = match self.presented.below.take().filter(|_| !reset) {
            Some(bottom) => (bottom, self.presented.bounds),
            None => {
                parts.push(Part {
                    layer: 2,
                    x: 0,
                    y: 0,
                    bitmap: scaled(&self.graphics, &committed, scale)?,
                });
                if let Some(item) = moving {
                    parts.push(detached(&self.graphics, item, canvas, scale)?);
                }
                let origin = index.map(|index| self.scene.shapes[index].extent(canvas));
                let bottom = scene::compose(&self.graphics, base, canvas, below, cancel)?;
                (bottom.into_bitmap()?, origin.unwrap_or_default())
            }
        };
        let extent = shape.extent(canvas);
        let items: Vec<_> = std::iter::once(shape).chain(above).collect();
        let dirty = extent.union(previous);
        parts.extend(replaced(
            &self.graphics,
            &bottom,
            &items,
            dirty,
            scale,
            cancel,
        )?);
        let mode = match (reset, moving.is_some()) {
            (true, true) => 6,
            (true, false) => 2,
            _ if parts.is_empty() => 0,
            _ => 3,
        };
        let packet = pack(w, h, mode, scale, parts, cancel)?;
        self.presented = Presentation {
            mode: 7,
            version: self.content_version,
            subject: shape.id,
            bounds: extent,
            below: Some(bottom),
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
        let committed = self.bitmap(cancel)?;
        let base = &self.scene.base;
        let (w, h, canvas) = (base.width, base.height, base.bounds());
        let (below, above) = self.scene.around(index, shape);
        if shape.samples() || above.iter().any(|item| item.samples()) {
            return self.composed_packet(index, shape, None, cancel);
        }
        let scale = limit(w as f64 * h as f64 * if index.is_some() { 3. } else { 2. });
        let reset = self.presented.mode != 2
            || self.presented.subject != shape.id
            || self.presented.version != self.content_version;
        let mut parts = Vec::new();
        if reset {
            let bottom = if index.is_none() && above.is_empty() {
                committed
            } else {
                scene::compose(&self.graphics, base, canvas, below, cancel)?.into_bitmap()?
            };
            parts.push(Part {
                layer: 1,
                x: 0,
                y: 0,
                bitmap: scaled(&self.graphics, &bottom, scale)?,
            });
            if !above.is_empty() {
                parts.push(overlay(&self.graphics, &above, canvas, scale, cancel)?);
            }
        }
        let extent = shape.extent(canvas);
        let dirty = if reset {
            extent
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
            extent.union(self.presented.bounds)
        };
        let dirty = dirty.intersect(canvas);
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
                        |tile| scene::draw(tile, canvas, shape, None),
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
            bounds: extent,
            point_count: shape.points.len(),
            below: None,
        };
        Ok(packet)
    }
}

// 바뀐 영역을 확정 결과와 같은 방법으로 합성해 표시 배율의 조각 하나로 만듭니다.
fn replaced(
    graphics: &Arc<Graphics>,
    below: &Bitmap,
    items: &[&Shape],
    dirty: Rect,
    scale: f32,
    cancel: &Cancellation,
) -> HostResult<Option<Part>> {
    let canvas = below.bounds();
    let dirty = scene::reach(items, dirty, canvas);
    if dirty.empty() {
        return Ok(None);
    }
    let (width, height) = scaled_size(below.width, below.height, scale);
    let ratio = Point::new(width as f32 / canvas.right, height as f32 / canvas.bottom);
    let tile = scene::outward(Rect::new(
        dirty.left * ratio.x,
        dirty.top * ratio.y,
        dirty.right * ratio.x,
        dirty.bottom * ratio.y,
    ))
    .intersect(Rect::image(width, height));
    // 줄여서 보내는 가장자리 픽셀은 이웃 원본까지 섞으므로 한 픽셀 넓게 합성합니다.
    let source = scene::outward(Rect::new(
        tile.left / ratio.x,
        tile.top / ratio.y,
        tile.right / ratio.x,
        tile.bottom / ratio.y,
    ))
    .inflate(if scale < 1. { 1. } else { 0. });
    let region = scene::reach(items, source.intersect(canvas), canvas);
    let composed = scene::compose(graphics, below, region, items.iter().copied(), cancel)?;
    let composed = composed.into_bitmap()?;
    let mut output = Surface::bgra(
        graphics.clone(),
        tile.width() as u32,
        tile.height() as u32,
        None,
    )?;
    output.transform(
        Point::new(-tile.left, -tile.top),
        Point::default(),
        0.,
        ratio,
        |output| output.image(&composed, composed.bounds(), region, 255),
    )?;
    Ok(Some(Part {
        layer: 2,
        x: tile.left as i32,
        y: tile.top as i32,
        bitmap: output.into_bitmap()?,
    }))
}

// 옮기는 사진만 그려 이후에는 위치만 바꾸며 보여 줄 조각으로 만듭니다.
fn detached(graphics: &Arc<Graphics>, item: &Shape, canvas: Rect, scale: f32) -> HostResult<Part> {
    let rect = item.extent(canvas);
    let (width, height) = scaled_size(rect.width() as u32, rect.height() as u32, scale);
    let mut surface = Surface::bgra(graphics.clone(), width, height, None)?;
    surface.transform(
        Point::new(-rect.left * scale, -rect.top * scale),
        Point::default(),
        0.,
        Point::new(scale, scale),
        |target| scene::draw(target, canvas, item, None),
    )?;
    Ok(Part {
        layer: 4,
        x: (rect.left * scale).round_ties_even() as i32,
        y: (rect.top * scale).round_ties_even() as i32,
        bitmap: surface.into_bitmap()?,
    })
}

// 편집 중인 항목 위에 놓인 항목들을 표시 배율의 조각 하나로 그립니다.
fn overlay(
    graphics: &Arc<Graphics>,
    items: &[&Shape],
    canvas: Rect,
    scale: f32,
    cancel: &Cancellation,
) -> HostResult<Part> {
    let (width, height) = scaled_size(canvas.right as u32, canvas.bottom as u32, scale);
    let mut surface = Surface::bgra(graphics.clone(), width, height, None)?;
    surface.transform(
        Point::default(),
        Point::default(),
        0.,
        Point::new(scale, scale),
        |target| -> HostResult<()> {
            for item in items {
                cancel.check()?;
                scene::draw(target, canvas, item, None)?;
            }
            Ok(())
        },
    )?;
    Ok(Part {
        layer: 3,
        x: 0,
        y: 0,
        bitmap: surface.into_bitmap()?,
    })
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
    graphics: &Arc<Graphics>,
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
