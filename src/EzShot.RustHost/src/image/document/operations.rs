use super::{
    Document, HistoryEntry, Transform,
    pointer::{polygon_bounds, snap},
};
use crate::{
    image::{
        effects,
        input::{choice, number, parse_color, point, point_json, rect_json, unpremul},
        scene::{self, Scene},
        skia::{Bitmap, Point, Rect, Style, Surface, size, zeroes},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;


impl Document {
    // 여러 사진의 미확정 배치와 돌출 경계를 실제 삽입과 같은 순서로 계산합니다.
    pub fn drop_preview(&self, args: &Value) -> HostResult<Value> {
        let at = point(args)?;
        let fallback = vec![serde_json::json!({"width": args["width"], "height": args["height"]})];
        let items = args["items"].as_array().unwrap_or(&fallback);
        if items.is_empty() || items.len() > 1024 { return Err("배치할 이미지 수가 올바르지 않습니다.".into()); }
        let mut next = self.scene.clone();
        let first = self.awaiting();
        if first { next.source_bounds = Rect::default(); }
        let mut placements = Vec::with_capacity(items.len());
        let mut guides = (Value::Null, Value::Null);
        for (index, item) in items.iter().enumerate() {
            let width = number(item, "width", 0.);
            let height = number(item, "height", 0.);
            if !width.is_finite() || !height.is_finite() || !(1. ..=32768.).contains(&width) || !(1. ..=32768.).contains(&height) {
                return Err("배치할 이미지 크기가 올바르지 않습니다.".into());
            }
            let step = 24. * index as f32 / self.zoom;
            let origin = Point::new(at.x + step, at.y + step);
            let mut shape = scene::Shape::new(u64::MAX - index as u64, "Image", origin, Value::Null);
            shape.to = Point::new(origin.x + width as f32, origin.y + height as f32);
            let (offset, vertical, horizontal) = if first { (Point::default(), Value::Null, Value::Null) }
                else { snap(&next, shape.id, shape.bounds(), self.zoom) };
            shape.reposition(shape.bounds().offset(offset.x, offset.y));
            if index == 0 { guides = (vertical, horizontal); }
            placements.push(point_json(shape.from));
            next.shapes.push(shape);
        }
        Ok(serde_json::json!({"position": placements[0], "positions": placements,
            "canvas": rect_json(composition_bounds(&next)), "vertical": guides.0, "horizontal": guides.1}))
    }

    // 사진 이동·크기 조절 중에는 실제 캔버스 대신 확정 예정 경계만 제공합니다.
    pub(super) fn composition_preview(&self) -> Option<Rect> {
        let super::Draft::Edit { index, shape, .. } = self.draft.as_ref()? else { return None; };
        if shape.tool != "Image" { return None; }
        let mut next = self.scene.clone();
        match index {
            Some(index) => next.shapes[*index] = shape.clone(),
            None => next.shapes.push(shape.clone()),
        }
        Some(composition_bounds(&next))
    }

    // 실제 도형·픽셀·문서 조작을 기존 실행 취소/다시 실행 경로에 연결합니다.
    pub fn command(&mut self, action: &str, cancel: &Cancellation) -> HostResult<()> {
        self.option_interaction(false);
        match action {
            "undo" | "redo" => {
                self.cancel_draft();
                self.polygon.clear();
                self.transform = None;
                let next = if action == "undo" {
                    self.undo.pop_back()
                } else {
                    self.redo.pop()
                };
                if let Some(next) = next {
                    let previous = HistoryEntry {
                        scene: std::mem::replace(&mut self.scene, next.scene),
                        selected: self.selected,
                        number: next
                            .number
                            .map(|number| std::mem::replace(&mut self.next_number, number)),
                    };
                    self.selected = next.selected;
                    if action == "undo" {
                        self.redo.push(previous);
                    } else {
                        self.undo.push_back(previous);
                    }
                    self.changed();
                }
            }
            "reset" => {
                self.cancel_draft();
                self.polygon.clear();
                self.transform = None;
                if self.has_changes() {
                    self.install(Scene {
                        base: self.original.clone(),
                        source_bounds: self.original.bounds(),
                        origin: Point::default(),
                        shapes: Vec::new(),
                    });
                    let number = std::mem::replace(&mut self.next_number, 1);
                    if let Some(entry) = self.undo.back_mut() {
                        entry.number = Some(number);
                    }
                    self.cleared = Some(self.undo.len());
                }
                self.selected = None;
            }
            "cancel" => {
                self.cancel_draft();
                self.polygon.clear();
                self.transform = None;
            }
            "selectAll" => {
                self.commit_pixels(false, cancel)?;
                self.cancel_draft();
                self.selected = None;
                if !matches!(
                    self.tool.as_str(),
                    "Select" | "MarqueeSelection" | "LassoSelection" | "BucketFill"
                ) {
                    self.tool = "Select".into();
                }
                let area = self.scene.base.bounds();
                self.polygon = vec![
                    Point::new(area.left, area.top),
                    Point::new(area.right, area.top),
                    Point::new(area.right, area.bottom),
                    Point::new(area.left, area.bottom),
                ];
            }
            "deselect" => {
                self.selected = None;
                self.transform = None;
                self.polygon.clear();
                self.revision += 1;
            }
            "duplicate" => {
                if let Some(index) = self.selected {
                    let mut scene = self.scene.clone();
                    if let Some(selected) = scene.shapes.get(index) {
                        let mut duplicate = selected.clone();
                        duplicate.id = self.next_id();
                        duplicate.reposition(duplicate.bounds().offset(10., 10.));
                        scene.shapes.push(duplicate);
                        self.fit_composition(&mut scene, cancel)?;
                        let selected = scene.shapes.len() - 1;
                        self.install(scene);
                        self.selected = Some(selected);
                    }
                }
            }
            "delete" => self.delete(cancel)?,
            "front" | "back" | "forward" | "backward" => self.z_order(action),
            "pixelTransform" => self.begin_pixels(cancel)?,
            "pixelApply" => self.commit_pixels(false, cancel)?,
            "pixelCancel" => {
                self.transform = None;
                self.polygon.clear();
                self.revision += 1;
            }
            "Crop" | "CutOut" | "Rotate" | "Flip" | "Resize" | "CanvasSize" | "AutoCrop" => {
                self.finish_interaction(cancel)?;
                let (output, shift) = self.transform_bitmap(action, cancel)?;
                self.flatten(output, shift);
            }
            _ => return Err("알 수 없는 이미지 편집 명령입니다.".into()),
        }
        Ok(())
    }

    // 픽셀이나 사진이 움직이면 원본 좌표와 기존 캔버스 맞춤 경계를 유지합니다.
    // 키를 누르고 있는 동안의 이동은 첫 이동과 같은 실행 취소 단계로 합칩니다.
    pub fn nudge(&mut self, delta: Point, repeat: bool, cancel: &Cancellation) -> HostResult<()> {
        if let Some(transform) = &mut self.transform {
            transform.bounds = transform.bounds.offset(delta.x, delta.y);
            self.revision += 1;
        } else if let Some(index) = self.selected {
            let mut next = self.scene.clone();
            let shape = next
                .shapes
                .get_mut(index)
                .ok_or("선택한 이미지 개체가 없습니다.")?;
            shape.reposition(shape.bounds().offset(delta.x, delta.y));
            if shape.tool == "Image" {
                self.fit_composition(&mut next, cancel)?;
            }
            if repeat && self.nudged == Some((self.content_version, index)) {
                self.scene = next;
                self.changed();
            } else {
                self.install(next);
            }
            self.nudged = Some((self.content_version, index));
        }
        Ok(())
    }

    // 같은 원본·편집 객체의 겹침 순서를 한 개의 이력으로 바꿉니다.
    fn z_order(&mut self, kind: &str) {
        let Some(index) = self.selected else {
            return;
        };
        let count = self.scene.shapes.len();
        if index >= count {
            return;
        }
        let to = match kind {
            "front" => count - 1,
            "back" => 0,
            "forward" => (index + 1).min(count - 1),
            _ => index.saturating_sub(1),
        };
        if to == index {
            return;
        }
        let mut next = self.scene.clone();
        let shape = next.shapes.remove(index);
        next.shapes.insert(to, shape);
        self.install(next);
        self.selected = Some(to);
    }

    // 선택한 영역이 있으면 실제 픽셀부터 지우고 그 외에는 선택한 주석만 제거합니다.
    fn delete(&mut self, cancel: &Cancellation) -> HostResult<()> {
        if self.transform.is_some() {
            return self.commit_pixels(true, cancel);
        }
        if self.polygon.len() >= 3 {
            let bitmap = self.bitmap(cancel)?;
            let mut surface = Surface::bgra(
                self.graphics.clone(),
                bitmap.width,
                bitmap.height,
                Some(&bitmap.bytes),
            )?;
            surface.erase_polygon(&self.polygon)?;
            cancel.check()?;
            self.polygon.clear();
            self.flatten(surface.into_bitmap()?, Point::default());
            return Ok(());
        }
        if let Some(index) = self.selected {
            let mut next = self.scene.clone();
            next.shapes.remove(index);
            if self
                .scene
                .shapes
                .get(index)
                .is_some_and(|shape| shape.tool == "Image")
            {
                self.fit_composition(&mut next, cancel)?;
            }
            self.install(next);
            self.selected = None;
        }
        Ok(())
    }

    // 새 사진은 원래 크기와 놓은 위치를 사용하고 첫 빈 문서만 사진 크기로 맞춥니다.
    pub fn insert(
        &mut self,
        bitmaps: Vec<Bitmap>,
        at: Option<Point>,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        if self.show_original {
            return Err("원본 보기에서 벗어난 뒤 이미지를 삽입하세요.".into());
        }
        if bitmaps.is_empty() {
            return Err("클립보드에 붙여넣을 이미지가 없습니다.".into());
        }
        let first = self.awaiting();
        self.finish_interaction(cancel)?;
        let mut scene = self.scene.clone();
        if first {
            scene.source_bounds = Rect::default();
        }
        let width = if first {
            bitmaps[0].width
        } else {
            scene.base.width
        };
        let height = if first {
            bitmaps[0].height
        } else {
            scene.base.height
        };
        for (index, bitmap) in bitmaps.into_iter().enumerate() {
            cancel.check()?;
            let offset = 24. * index as f32 / self.zoom;
            let mut p = at.unwrap_or(Point::new(
                ((width as f32 - bitmap.width as f32) / 2.).floor(),
                ((height as f32 - bitmap.height as f32) / 2.).floor(),
            ));
            p = Point::new(p.x + offset, p.y + offset);
            let id = self.next_id();
            let mut shape = scene::image_shape(id, bitmap, p);
            if at.is_some() && !first {
                let delta = snap(&scene, id, shape.bounds(), self.zoom).0;
                shape.reposition(shape.bounds().offset(delta.x, delta.y));
            }
            scene.shapes.push(shape);
        }
        self.fit_composition(&mut scene, cancel)?;
        let selected = scene.shapes.len() - 1;
        self.install(scene);
        self.polygon.clear();
        self.inline = None;
        self.tool = "Select".into();
        self.selected = Some(selected);
        Ok(())
    }

    // 사진·삽입 객체의 실제 경계만 합치며 수동 확장된 배경 경계는 항상 포함합니다.
    pub(super) fn fit_composition(
        &self,
        next: &mut Scene,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        let bounds = composition_bounds(next);
        if bounds.empty() {
            return Ok(());
        }
        let left = bounds.left.floor();
        let top = bounds.top.floor();
        let w = (bounds.right.ceil() - left) as u32;
        let h = (bounds.bottom.ceil() - top) as u32;
        if left == 0. && top == 0. && w == next.base.width && h == next.base.height {
            return Ok(());
        }
        cancel.check()?;
        let mut surface = Surface::bgra(self.graphics.clone(), w, h, None)?;
        if !next.source_bounds.empty() {
            let part = next.source_bounds.intersect(next.base.bounds());
            surface.image(&next.base, part, part.offset(-left, -top), 255)?;
        }
        next.base = surface.into_bitmap()?;
        for shape in &mut next.shapes {
            shape.reposition(shape.bounds().offset(-left, -top));
        }
        if !next.source_bounds.empty() {
            next.source_bounds = next.source_bounds.offset(-left, -top);
        }
        next.origin = Point::new(next.origin.x - left, next.origin.y - top);
        Ok(())
    }

    // 붓기 마스크와 영역의 실제 알파를 기존 Rust 버킷 채우기로 처리합니다.
    pub(super) fn bucket(&mut self, p: Point, cancel: &Cancellation) -> HostResult<()> {
        let bitmap = self.bitmap(cancel)?;
        let x = p.x.floor() as i32;
        let y = p.y.floor() as i32;
        if x < 0 || y < 0 || x as u32 >= bitmap.width || y as u32 >= bitmap.height {
            return Ok(());
        }
        let mut pixels = bitmap.bytes.as_ref().clone();
        let len = bitmap.width as usize * bitmap.height as usize;
        let mut mask = zeroes(len)?;
        if self.polygon.len() >= 3 {
            let mut selection =
                Surface::bgra(self.graphics.clone(), bitmap.width, bitmap.height, None)?;
            selection.polyline(
                &self.polygon,
                true,
                Style {
                    stroke: 0xffffffff,
                    fill: Some(0xffffffff),
                    width: 0.,
                },
            )?;
            for (mask, pixel) in mask.iter_mut().zip(selection.pixels().chunks_exact(4)) {
                *mask = if pixel[3] > 0 { 255 } else { 0 };
            }
        } else {
            mask.fill(255);
        }
        let color = parse_color(choice(&self.options, "BucketFill.color", "#FFFFFFFF"))
            .unwrap_or(0xffff_ffff);
        let alpha = ((color >> 24) as f64 * number(&self.options, "BucketFill.opacity", 100.)
            / 100.)
            .round() as u32;
        let color = (color & 0x00ff_ffff) | (alpha << 24);
        let tolerance = number(&self.options, "BucketFill.tolerance", 32.).clamp(0., 255.) as u32;
        let contiguous = choice(&self.options, "BucketFill.region", "인접 영역") != "같은 색 전체";
        let mut changed = 0;
        let (test, context) = cancel.native_parts();
        let status = unsafe {
            ezshot_native::fill::ezshot_bucket_fill(
                pixels.as_mut_ptr(),
                pixels.len(),
                mask.as_mut_ptr(),
                mask.len(),
                bitmap.width,
                bitmap.height,
                bitmap.width * 4,
                bitmap.width,
                x as u32,
                y as u32,
                color,
                tolerance,
                u32::from(contiguous),
                test,
                context,
                &mut changed,
            )
        };
        if status != 0 {
            cancel.check()?;
            return Err(format!("채우기에 실패했습니다. ({status})"));
        }
        if changed > 0 {
            self.flatten(
                Bitmap::new(bitmap.width, bitmap.height, pixels)?,
                Point::default(),
            );
        }
        Ok(())
    }

    // 올가미 안의 원래 픽셀을 투명 바탕으로 계산합니다.
    pub(super) fn copy_polygon(&mut self, cancel: &Cancellation) -> HostResult<Bitmap> {
        let bitmap = self.bitmap(cancel)?;
        let area = scene::integer_bounds(polygon_bounds(&self.polygon), &bitmap)?
            .ok_or("픽셀이 포함된 영역을 선택하세요.")?;
        let mut output = Surface::bgra(
            self.graphics.clone(),
            area.width() as u32,
            area.height() as u32,
            None,
        )?;
        output.transform(
            Point::new(-area.left, -area.top),
            Point::default(),
            0.,
            Point::new(1., 1.),
            |out| out.clip_polygon(&self.polygon, |out| out.image(&bitmap, area, area, 255)),
        )??;
        output.into_bitmap()
    }

    // 원래 선택 픽셀과 그 자리를 지운 합성 배경을 별도 소유합니다.
    pub(super) fn begin_pixels(&mut self, cancel: &Cancellation) -> HostResult<()> {
        if self.transform.is_some() {
            return Ok(());
        }
        if self.polygon.len() < 3 {
            return Err("사각형 선택(M) 또는 올가미(L)로 영역을 먼저 선택하세요.".into());
        }
        let bitmap = self.bitmap(cancel)?;
        let bounds = scene::integer_bounds(polygon_bounds(&self.polygon), &bitmap)?
            .ok_or("픽셀이 포함된 영역을 선택하세요.")?;
        let image = self.copy_polygon(cancel)?;
        if !image.bytes.chunks_exact(4).any(|pixel| pixel[3] != 0) {
            return Err("선택 영역에 이동할 픽셀이 없습니다.".into());
        }
        let mut background = Surface::bgra(
            self.graphics.clone(),
            bitmap.width,
            bitmap.height,
            Some(&bitmap.bytes),
        )?;
        background.erase_polygon(&self.polygon)?;
        let id = self.next_id();
        self.transform = Some(Transform {
            background: background.into_bitmap()?,
            image,
            bounds,
            angle: 0.,
            id,
            drag: None,
        });
        self.revision += 1;
        Ok(())
    }

    // 변형된 전경만 투명 출력 크기로 렌더링해 클립보드 복사를 지원합니다.
    pub(super) fn transformed_pixels(&self, cancel: &Cancellation) -> HostResult<Bitmap> {
        let transform = self.transform.as_ref().ok_or("변형할 픽셀이 없습니다.")?;
        let area = scene::rotate_bounds(transform.bounds, transform.angle);
        let left = area.left.floor();
        let top = area.top.floor();
        let mut output = Surface::bgra(
            self.graphics.clone(),
            (area.right.ceil() - left) as u32,
            (area.bottom.ceil() - top) as u32,
            None,
        )?;
        cancel.check()?;
        output.transform(
            Point::new(-left, -top),
            transform.bounds.center(),
            transform.angle,
            Point::new(1., 1.),
            |output| {
                output.image(
                    &transform.image,
                    transform.image.bounds(),
                    transform.bounds,
                    255,
                )
            },
        )?;
        output.into_bitmap()
    }

    // 픽셀 변형 또는 삭제를 한 번만 확정하며 오류가 나면 미완성 선택을 보존합니다.
    pub(super) fn commit_pixels(&mut self, delete: bool, cancel: &Cancellation) -> HostResult<()> {
        let Some(transform) = &self.transform else {
            return Ok(());
        };
        let original = scene::integer_bounds(polygon_bounds(&self.polygon), &transform.background)?;
        if !delete && original == Some(transform.bounds) && transform.angle == 0. {
            self.transform = None;
            self.polygon.clear();
            return Ok(());
        }
        let output = if delete {
            transform.background.clone()
        } else {
            let mut surface = Surface::bgra(
                self.graphics.clone(),
                transform.background.width,
                transform.background.height,
                Some(&transform.background.bytes),
            )?;
            surface.transform(
                Point::default(),
                transform.bounds.center(),
                transform.angle,
                Point::new(1., 1.),
                |surface| {
                    surface.image(
                        &transform.image,
                        transform.image.bounds(),
                        transform.bounds,
                        255,
                    )
                },
            )?;
            surface.into_bitmap()?
        };
        cancel.check()?;
        self.transform = None;
        self.polygon.clear();
        self.flatten(output, Point::default());
        Ok(())
    }

    // 수동 확장한 원본 영역을 다음 사진 자동 맞춤에서도 유지합니다.
    pub fn expand(&mut self, margins: [u32; 4], cancel: &Cancellation) -> HostResult<()> {
        if margins == [0; 4] {
            return Ok(());
        }
        self.finish_interaction(cancel)?;
        let bitmap = self.bitmap(cancel)?;
        let output = self.padding(&bitmap, margins, 0)?;
        self.flatten(output, Point::new(margins[0] as f32, margins[1] as f32));
        Ok(())
    }

    // 미리보기의 별도 비트맵은 편집 이력이나 원본을 바꾸지 않습니다.
    pub fn effect(
        &mut self,
        id: &str,
        values: &Value,
        apply: bool,
        cancel: &Cancellation,
    ) -> HostResult<Bitmap> {
        if apply {
            self.finish_interaction(cancel)?;
        }
        let output = if id.is_empty() {
            self.transform_bitmap(&self.tool.clone(), cancel)?.0
        } else {
            let bitmap = self.bitmap(cancel)?;
            effects::apply(&self.graphics, &bitmap, id, values, cancel)?
        };
        if apply {
            self.flatten(output.clone(), Point::default());
            self.select_tool("Select", cancel)?;
        }
        Ok(output)
    }

    // 기존 변형 명령을 실제 캔버스의 배경 또는 픽셀 계산에 연결하고, 잘라 낸 만큼 그림이 옮겨진 거리를 함께 돌려줍니다.
    fn transform_bitmap(
        &mut self,
        action: &str,
        cancel: &Cancellation,
    ) -> HostResult<(Bitmap, Point)> {
        let image = self.bitmap(cancel)?;
        let options = &self.options;
        let w = image.width;
        let h = image.height;
        let mut shift = Point::default();
        let output = match action {
            "Crop" => {
                let region = self.region.ok_or("자르기 영역을 선택하세요.")?;
                shift = Point::new(-region.left.floor().max(0.), -region.top.floor().max(0.));
                scene::crop(&image, region, cancel)
            }
            "CutOut" => cut(
                &image,
                self.region.ok_or("제거 영역을 선택하세요.")?,
                choice(options, "CutOut.direction", "가로 구간") == "세로 구간",
                cancel,
            ),
            "Rotate" => turn(
                &image,
                match choice(options, "Rotate.angle", "오른쪽 90°") {
                    "왼쪽 90°" => 8,
                    "180°" => 3,
                    _ => 6,
                },
                cancel,
            ),
            "Flip" => turn(
                &image,
                if choice(options, "Flip.direction", "좌우") == "상하" {
                    4
                } else {
                    2
                },
                cancel,
            ),
            "Resize" => {
                let mut width = number(options, "Resize.width", w as f64) as u32;
                let mut height = number(options, "Resize.height", h as f64) as u32;
                if choice(options, "Resize.ratio", "원본 비율 유지") != "자유" {
                    let scale = (width as f64 / w as f64).max(height as f64 / h as f64);
                    width = (scale * w as f64).round().max(1.) as u32;
                    height = (scale * h as f64).round().max(1.) as u32;
                }
                scene::resize(&self.graphics, &image, width, height)
            }
            "CanvasSize" => {
                let width = number(options, "CanvasSize.width", w as f64) as u32;
                let height = number(options, "CanvasSize.height", h as f64) as u32;
                let mut out = Surface::bgra(self.graphics.clone(), width, height, None)?;
                out.image(&image, image.bounds(), image.bounds(), 255)?;
                out.into_bitmap()
            }
            "AutoCrop" => {
                let bounds = auto_crop(&image, number(options, "AutoCrop.tolerance", 10.), cancel)?;
                match bounds {
                    Some(bounds) => {
                        shift = Point::new(-bounds.left, -bounds.top);
                        scene::crop(&image, bounds, cancel)
                    }
                    None => Bitmap::new(1, 1, vec![0; 4]),
                }
            }
            "Background" => self.background(&image, cancel),
            "Padding" => self.padding(
                &image,
                [number(options, "Padding.padding", 24.) as u32; 4],
                0,
            ),
            "RoundedCorners" => effects::rounded(
                &self.graphics,
                &image,
                number(options, "RoundedCorners.radius", 16.) as f32,
            ),
            "Shadow" => effects::shadow(
                &self.graphics,
                &image,
                number(options, "Shadow.blur", 24.) as u32,
                number(options, "Shadow.opacity", 40.) / 100.,
                cancel,
            ),
            _ => Err("현재 이미지에 적용할 효과를 선택하세요.".into()),
        }?;
        Ok((output, shift))
    }

    // 합성한 전체 결과가 새 원본 편집면이 되며 복원용 원본은 공유 상태로 남습니다. shift는 기존 그림이 새 캔버스에서 옮겨진 거리입니다.
    fn flatten(&mut self, bitmap: Bitmap, shift: Point) {
        let origin = self.scene.origin;
        let scene = Scene {
            source_bounds: bitmap.bounds(),
            origin: Point::new(origin.x + shift.x, origin.y + shift.y),
            base: bitmap,
            shapes: Vec::new(),
        };
        self.install(scene);
        self.selected = None;
        self.region = None;
    }

    // 실제 끝단에 투명 또는 단색 여유를 더합니다.
    fn padding(&self, image: &Bitmap, margins: [u32; 4], background: u32) -> HostResult<Bitmap> {
        let [l, t, r, b] = margins;
        let width = image
            .width
            .checked_add(l)
            .and_then(|value| value.checked_add(r))
            .ok_or("캔버스 너비를 계산할 수 없습니다.")?;
        let height = image
            .height
            .checked_add(t)
            .and_then(|value| value.checked_add(b))
            .ok_or("캔버스 높이를 계산할 수 없습니다.")?;
        let mut surface = Surface::bgra(self.graphics.clone(), width, height, None)?;
        surface.clear(background);
        surface.image(
            image,
            image.bounds(),
            image.bounds().offset(l as f32, t as f32),
            255,
        )?;
        surface.into_bitmap()
    }

    // 이전과 같은 색상·투명·대각선 배경 뒤에 실제 원본 합성을 얹습니다.
    fn background(&self, image: &Bitmap, cancel: &Cancellation) -> HostResult<Bitmap> {
        let mode = choice(&self.options, "Background.background", "단색");
        if mode == "투명" {
            return Ok(image.clone());
        }
        let color = parse_color(choice(&self.options, "Background.color", "#FFFFFFFF"))
            .unwrap_or(0xffff_ffff);
        let mut surface = if mode == "그라데이션" {
            let color2 = parse_color(choice(&self.options, "Background.color2", "#FFFFFFFF"))
                .unwrap_or(0xffff_ffff);
            let mut output = zeroes(size(image.width, image.height)?)?;
            let width = image.width as f64;
            let height = image.height as f64;
            for y in 0..image.height {
                cancel.check()?;
                for x in 0..image.width {
                    let value = ((x as f64 * width + y as f64 * height)
                        / (width * width + height * height))
                        .clamp(0., 1.);
                    let mut channels = [0; 4];
                    for (i, channel) in channels.iter_mut().enumerate() {
                        let a = ((color >> (i * 8)) & 255) as f64;
                        let b = ((color2 >> (i * 8)) & 255) as f64;
                        *channel = (a + (b - a) * value).round() as u8;
                    }
                    for i in 0..3 {
                        channels[i] = ((channels[i] as u32 * channels[3] as u32 + 127) / 255) as u8;
                    }
                    let index = (y as usize * image.width as usize + x as usize) * 4;
                    output[index..index + 4].copy_from_slice(&channels);
                }
            }
            Surface::bgra(
                self.graphics.clone(),
                image.width,
                image.height,
                Some(&output),
            )?
        } else {
            let mut surface =
                Surface::bgra(self.graphics.clone(), image.width, image.height, None)?;
            surface.clear(color);
            surface
        };
        surface.image(image, image.bounds(), image.bounds(), 255)?;
        surface.into_bitmap()
    }
}

// 자를 띠를 제외한 양쪽 실제 픽셀을 끊김 없이 이어 붙입니다.
fn cut(image: &Bitmap, target: Rect, vertical: bool, cancel: &Cancellation) -> HostResult<Bitmap> {
    let area = scene::integer_bounds(target, image)?.ok_or("제거할 구간이 유효하지 않습니다.")?;
    let first = if vertical { area.left } else { area.top } as u32;
    let end = if vertical { area.right } else { area.bottom } as u32;
    let (w, h) = if vertical {
        (image.width - (end - first), image.height)
    } else {
        (image.width, image.height - (end - first))
    };
    let mut output = zeroes(size(w, h)?)?;
    for y in 0..h {
        cancel.check()?;
        for x in 0..w {
            let source = if vertical {
                (if x >= first { x + end - first } else { x }, y)
            } else {
                (x, if y >= first { y + end - first } else { y })
            };
            let index = (y as usize * w as usize + x as usize) * 4;
            let other = (source.1 as usize * image.width as usize + source.0 as usize) * 4;
            output[index..index + 4].copy_from_slice(&image.bytes[other..other + 4]);
        }
    }
    Bitmap::new(w, h, output)
}

// 직각 회전·뒤집기는 보간하지 않고 원래 픽셀을 정확한 대상 위치로 옮깁니다.
pub(in crate::image) fn turn(
    image: &Bitmap,
    origin: i32,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let (w, h) = if origin > 4 {
        (image.height, image.width)
    } else {
        (image.width, image.height)
    };
    let mut output = zeroes(size(w, h)?)?;
    for y in 0..image.height {
        cancel.check()?;
        for x in 0..image.width {
            let (dx, dy) = match origin {
                2 => (image.width - 1 - x, y),
                3 => (image.width - 1 - x, image.height - 1 - y),
                4 => (x, image.height - 1 - y),
                6 => (image.height - 1 - y, x),
                8 => (y, image.width - 1 - x),
                _ => (x, y),
            };
            let input = (y as usize * image.width as usize + x as usize) * 4;
            let dest = (dy as usize * w as usize + dx as usize) * 4;
            output[dest..dest + 4].copy_from_slice(&image.bytes[input..input + 4]);
        }
    }
    Bitmap::new(w, h, output)
}

// 비선곱 색상에서 원래 허용치를 비교하고 단색 이미지에는 내용 없음으로 반환합니다.
fn auto_crop(image: &Bitmap, tolerance: f64, cancel: &Cancellation) -> HostResult<Option<Rect>> {
    let threshold = tolerance.clamp(0., 255.).round() as i32;
    let corner = &image.bytes[..4];
    let (mut left, mut top, mut right, mut bottom) = (image.width, image.height, 0, 0);
    for y in 0..image.height {
        cancel.check()?;
        for x in 0..image.width {
            let index = (y as usize * image.width as usize + x as usize) * 4;
            if image.bytes[index..index + 4]
                .iter()
                .zip(corner)
                .enumerate()
                .any(|(channel, (a, b))| {
                    let a = if channel < 3 { unpremul(*a, image.bytes[index + 3]) } else { *a };
                    let b = if channel < 3 { unpremul(*b, corner[3]) } else { *b };
                    (i32::from(a) - i32::from(b)).abs() > threshold
                })
            {
                left = left.min(x);
                right = right.max(x + 1);
                top = top.min(y);
                bottom = bottom.max(y + 1);
            }
        }
    }
    Ok(if right > left && bottom > top {
        Some(Rect::new(left as f32, top as f32, right as f32, bottom as f32))
    } else {
        None
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 자동 자르기는 원색 허용치 경계와 투명 단색의 빈 결과를 보존합니다.
    #[test]
    fn auto_crop_preserves_channel_tolerance() {
        let cancel = Cancellation::new();
        for (alpha, channel) in [(255, 20), (128, 10)] {
            let image = Bitmap::new(3, 1, vec![0, 0, 0, alpha, channel, 0, 0, alpha, 0, 0, 0, alpha]).unwrap();
            assert_eq!(auto_crop(&image, 10., &cancel).unwrap(), Some(Rect::new(1., 0., 2., 1.)));
        }
        let image = Bitmap::new(2, 1, vec![0; 8]).unwrap();
        assert_eq!(auto_crop(&image, 10., &cancel).unwrap(), None);
    }
}

// 실제 사진과 보존할 주석을 같은 바깥쪽 정수 경계로 합칩니다.
fn composition_bounds(next: &Scene) -> Rect {
    let mut bounds = next.source_bounds;
    for shape in &next.shapes {
        let rect = if shape.tool == "Image" { scene::rotate_bounds(shape.bounds(), shape.rotation) }
            else { shape.visual().intersect(next.base.bounds()) };
        if !rect.empty() { bounds = bounds.union(rect); }
    }
    if bounds.empty() { bounds } else { Rect::new(bounds.left.floor(), bounds.top.floor(), bounds.right.ceil(), bounds.bottom.ceil()) }
}
