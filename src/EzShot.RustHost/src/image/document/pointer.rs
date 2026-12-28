use super::{Document, Draft, Grip, ImageMove, Inline, handles, rotate};
use crate::image::{
    input::{choice, number, point, point_json, string},
    scene::{self, Shape},
    skia::{Point, Rect},
};
use crate::protocol::{Cancellation, HostResult};
use serde_json::{Value, json};
use std::sync::Arc;

impl Document {
    // 브라우저가 보낸 포인터 묶음을 표본 순서와 세대 사용권 그대로 적용합니다.
    pub fn pointer(&mut self, events: &Value, cancel: &Cancellation) -> HostResult<()> {
        let samples = events
            .as_array()
            .filter(|items| items.len() <= 4096)
            .ok_or("이미지 입력 묶음이 올바르지 않습니다.")?;
        if self.show_original {
            return Ok(());
        }
        for sample in samples {
            cancel.check()?;
            let kind = string(sample, "kind", 16)?;
            if kind == "cancel" {
                self.cancel_draft();
                self.polygon.clear();
                self.transform = None;
                continue;
            }
            let position = point(sample)?;
            let shift = sample["shift"].as_bool().unwrap_or(false);
            let alt = sample["alt"].as_bool().unwrap_or(false);
            match kind {
                "down" => self.press(position, alt, cancel)?,
                "move" => self.motion(position, shift, alt, cancel)?,
                "up" => {
                    self.motion(position, shift, alt, cancel)?;
                    if let Some(transform) = &mut self.transform {
                        transform.drag = None;
                    }
                    self.commit_draft(cancel)?;
                }
                "double" => self.double_click(),
                _ => return Err("알 수 없는 캔버스 입력입니다.".into()),
            }
            self.revision += 1;
        }
        Ok(())
    }

    // 실제 원본 경계 안에 있어야 하는 도형 시작과 선택만 제한합니다.
    fn clamp(&self, point: Point) -> Point {
        Point::new(
            point.x.clamp(0., self.scene.base.width as f32),
            point.y.clamp(0., self.scene.base.height as f32),
        )
    }

    // 자유변형·지우개·픽셀 선택·텍스트·그리기의 입력 우선순위를 적용합니다.
    fn press(&mut self, at: Point, alt: bool, cancel: &Cancellation) -> HostResult<()> {
        if self.inline.is_some() {
            return Ok(());
        }
        self.nudged = None;
        if let Some(transform) = &mut self.transform {
            transform.drag = hit_grip(transform.bounds, transform.angle, self.zoom, at, true)
                .map(|grip| (grip, at, transform.bounds, transform.angle));
            return Ok(());
        }
        if self.tool == "Eraser" {
            self.begin_eraser(at, cancel)?;
            return Ok(());
        }
        if self.tool == "BucketFill" {
            if !alt {
                self.bucket(at, cancel)?;
            }
            return Ok(());
        }
        let position = self.clamp(at);
        if matches!(self.tool.as_str(), "MarqueeSelection" | "LassoSelection") {
            self.selected = None;
            self.polygon = vec![position];
            self.draft = Some(Draft::Select {
                pressed: position,
                lasso: self.tool == "LassoSelection",
            });
            return Ok(());
        }
        if self.tool == "Select" && self.polygon.len() >= 3 {
            if inside(&self.polygon, at) {
                self.begin_pixels(cancel)?;
                if let Some(transform) = &mut self.transform {
                    transform.drag = Some((Grip::Move, at, transform.bounds, transform.angle));
                }
            } else {
                self.polygon.clear();
            }
            return Ok(());
        }
        if matches!(self.tool.as_str(), "Select" | "Text" | "SpeechBalloon") {
            let selected = self
                .selected
                .and_then(|index| self.scene.shapes.get(index).map(|shape| (index, shape)))
                .and_then(|(index, shape)| {
                    hit_grip(shape.bounds(), shape.rotation, self.zoom, at, false)
                        .map(|grip| (index, grip))
                });
            let picked = selected.or_else(|| {
                if self.tool == "Select" {
                    self.scene
                        .shapes
                        .iter()
                        .enumerate()
                        .rev()
                        .find(|(_, shape)| shape.visual().contains(at))
                        .map(|(index, _)| (index, Grip::Move))
                } else {
                    None
                }
            });
            if let Some((index, grip)) = picked {
                let mut shape = self.scene.shapes[index].clone();
                self.selected = Some(index);
                let movement =
                    (shape.tool == "Image" && matches!(grip, Grip::Move)).then(ImageMove::default);
                // Alt를 누른 채 본문을 끌면 원래 개체는 두고 복제본을 옮깁니다.
                let copy = alt && self.tool == "Select" && matches!(grip, Grip::Move);
                if copy {
                    shape.id = self.next_id();
                }
                self.draft = Some(Draft::Edit {
                    index: (!copy).then_some(index),
                    origin: shape.clone(),
                    shape,
                    pressed: at,
                    grip,
                    movement,
                });
                return Ok(());
            }
            if self.tool == "Select" {
                self.selected = None;
                return Ok(());
            }
            let id = self.next_id();
            let outline = Shape::new(id, &self.tool, position, self.options.clone());
            self.inline = Some(Inline {
                version: id,
                input: outline,
                replace: None,
            });
            return Ok(());
        }
        if matches!(self.tool.as_str(), "Crop" | "CutOut") {
            self.region = None;
            self.draft = Some(Draft::Crop {
                pressed: position,
                bounds: Rect::between(position, position),
            });
        } else if matches!(
            self.tool.as_str(),
            "Pen"
                | "Rectangle"
                | "Ellipse"
                | "Line"
                | "Arrow"
                | "Step"
                | "Emoji"
                | "Cursor"
                | "Highlight"
                | "Blur"
                | "Pixelate"
                | "Magnify"
                | "Spotlight"
                | "SmartEraser"
        ) {
            let id = self.next_id();
            let mut shape = Shape::new(id, &self.tool, position, self.options.clone());
            shape.number = self
                .next_number
                .max(number(&self.options, "Step.number", 1.) as u32);
            scene::sticker(&mut shape)?;
            self.draft = Some(Draft::Draw(shape));
        }
        Ok(())
    }

    // 현재 드래그의 기하 또는 지우개 초안만 갱신하고 확정 문서는 놓을 때 바꿉니다.
    fn motion(&mut self, at: Point, shift: bool, alt: bool, cancel: &Cancellation) -> HostResult<()> {
        if let Some(Draft::Erase(eraser)) = &mut self.draft {
            return eraser.advance(&self.graphics, at, cancel);
        }
        if let Some(transform) = &mut self.transform
            && let Some((grip, start, bounds, angle)) = transform.drag
        {
            let (target, rotation) = geometry(bounds, angle, start, at, grip, shift, alt, true);
            if target.width() > 32768. || target.height() > 32768. {
                return Err("변형 영역이 최대 이미지 크기를 넘습니다.".into());
            }
            transform.bounds = target;
            transform.angle = rotation;
            return Ok(());
        }
        let point = self.clamp(at);
        let Some(draft) = &mut self.draft else {
            return Ok(());
        };
        match draft {
            Draft::Erase(_) => unreachable!(),
            Draft::Draw(shape) => {
                if shape.tool == "Pen" {
                    let points = Arc::make_mut(&mut shape.points);
                    if points.len() < 1_048_576
                        && points
                            .last()
                            .is_none_or(|previous| previous.distance(point) > 0.01)
                    {
                        points.push(point);
                    }
                    shape.to = point;
                } else if !matches!(shape.tool.as_str(), "Emoji" | "Cursor") {
                    let base = shape.points[0];
                    let (from, to) = constrain(base, point, shape.tool.as_str(), shift, alt);
                    shape.from = from;
                    shape.to = to;
                }
            }
            Draft::Select { pressed, lasso } => {
                if *lasso {
                    if self.polygon.len() < 65535
                        && self
                            .polygon
                            .last()
                            .is_none_or(|prev| prev.distance(point) >= 1. / self.zoom)
                    {
                        self.polygon.push(point);
                    }
                } else {
                    let (from, to) = constrain(*pressed, point, "Rectangle", shift, alt);
                    self.polygon =
                        vec![from, Point::new(to.x, from.y), to, Point::new(from.x, to.y)];
                }
            }
            Draft::Crop { pressed, bounds } => {
                let mut end = point;
                if self.tool == "Crop" {
                    let ratio = match choice(&self.options, "Crop.ratio", "자유") {
                        "원본" => self.scene.base.width as f32 / self.scene.base.height as f32,
                        "1:1" => 1.,
                        "16:9" => 16. / 9.,
                        "4:3" => 4. / 3.,
                        _ => 0.,
                    };
                    let dx = end.x - pressed.x;
                    let dy = end.y - pressed.y;
                    if ratio > 0. {
                        let w = dx.abs().min(dy.abs() * ratio);
                        end = Point::new(
                            pressed.x + dx.signum() * w,
                            pressed.y + dy.signum() * w / ratio,
                        );
                    }
                }
                *bounds = Rect::between(*pressed, end);
                if self.tool == "CutOut" {
                    if choice(&self.options, "CutOut.direction", "가로 구간") == "세로 구간"
                    {
                        bounds.top = 0.;
                        bounds.bottom = self.scene.base.height as f32;
                    } else {
                        bounds.left = 0.;
                        bounds.right = self.scene.base.width as f32;
                    }
                }
            }
            Draft::Edit {
                origin,
                shape,
                pressed,
                grip,
                movement,
                ..
            } => {
                // 누르기만 한 손떨림으로 옮겨지거나 크기가 바뀌거나 복제되지 않게 합니다.
                let near = ((at.x - pressed.x).abs() + (at.y - pressed.y).abs()) * self.zoom < 6.;
                let started = movement.as_ref().map_or(
                    shape.bounds() != origin.bounds() || shape.rotation != origin.rotation,
                    |movement| movement.active,
                );
                if near && !started {
                    return Ok(());
                }
                if let Some(movement) = movement {
                    movement.active = true;
                }
                let (mut bounds, angle) = geometry(
                    origin.bounds(),
                    origin.rotation,
                    *pressed,
                    at,
                    *grip,
                    shift,
                    alt,
                    false,
                );
                if let Some(movement) = movement {
                    let source = origin.bounds();
                    let (offset, vertical, horizontal) = if alt {
                        (Point::default(), Value::Null, Value::Null)
                    } else {
                        snap_axes(
                            &self.scene,
                            shape.id,
                            scene::rotate_bounds(bounds, angle),
                            self.zoom,
                            [
                                !shift || bounds.left != source.left,
                                !shift || bounds.top != source.top,
                            ],
                        )
                    };
                    bounds = bounds.offset(offset.x, offset.y);
                    movement.vertical = vertical;
                    movement.horizontal = horizontal;
                }
                *shape = origin.clone();
                shape.reposition(bounds);
                shape.rotation = angle;
            }
        }
        Ok(())
    }

    // 지우개와 그리기 한 번을 한 단계 이력으로 확정하고 변경 없는 입력은 건너뜁니다.
    pub(super) fn commit_draft(&mut self, cancel: &Cancellation) -> HostResult<()> {
        let Some(draft) = self.draft.take() else {
            return Ok(());
        };
        match draft {
            Draft::Erase(eraser) => {
                if eraser.changed { self.install(eraser.scene); }
                self.selected = None;
            }
            Draft::Crop { bounds, .. } => self.region = (!bounds.empty()).then_some(bounds),
            Draft::Select { .. } => {
                if self.polygon.len() < 3 || polygon_bounds(&self.polygon).empty() {
                    self.polygon.clear();
                }
            }
            Draft::Draw(mut shape) => {
                if shape.tool == "Step" && shape.from == shape.to {
                    let size = number(&shape.options, "fontSize", 24.) as f32;
                    shape.to = Point::new(shape.from.x + size, shape.from.y + size);
                }
                if shape.from == shape.to && shape.points.len() < 2 {
                    return Ok(());
                }
                if matches!(
                    shape.tool.as_str(),
                    "Highlight" | "Blur" | "Pixelate" | "Magnify" | "SmartEraser"
                ) && (shape.bounds().width() < 1. || shape.bounds().height() < 1.)
                {
                    return Ok(());
                }
                if shape.tool == "Step" {
                    self.next_number = (shape.number + 1).min(999);
                }
                let shape = scene::freeze(&self.graphics, &self.scene.base, shape, cancel)?;
                let mut scene = self.scene.clone();
                scene.shapes.push(shape);
                self.install(scene);
                self.selected = None;
            }
            Draft::Edit {
                index,
                origin,
                shape,
                ..
            } => {
                if origin.bounds() == shape.bounds() && origin.rotation == shape.rotation {
                    return Ok(());
                }
                let mut scene = self.scene.clone();
                let photo = shape.tool == "Image";
                let copied = index.is_none();
                match index {
                    Some(index) => scene.shapes[index] = shape,
                    None => scene.shapes.push(shape),
                }
                if photo {
                    self.fit_composition(&mut scene, cancel)?;
                }
                self.install(scene);
                if copied {
                    self.selected = Some(self.scene.shapes.len() - 1);
                }
            }
        }
        Ok(())
    }

    // 픽셀로 확정하지 않은 텍스트만 두 번 클릭으로 내용을 다시 엽니다.
    fn double_click(&mut self) {
        if !matches!(self.tool.as_str(), "Select" | "Text" | "SpeechBalloon") {
            return;
        }
        let Some(index) = self.selected else {
            return;
        };
        let Some(shape) = self.scene.shapes.get(index) else {
            return;
        };
        if shape.rasterized || !matches!(shape.tool.as_str(), "Text" | "SpeechBalloon") {
            return;
        }
        let input = shape.clone();
        let version = self.next_id();
        self.inline = Some(Inline {
            version,
            input,
            replace: Some(index),
        });
    }

    // 확인된 한글 입력의 실제 글리프 경계를 사용하고 구 버전 입력은 무시합니다.
    pub fn accept_text(&mut self, args: &Value) -> HostResult<()> {
        let requested = args["version"].as_u64();
        if self
            .inline
            .as_ref()
            .is_none_or(|current| Some(current.version) != requested)
        {
            return Ok(());
        }
        let text = string(args, "text", 131072)?.trim().to_owned();
        let Inline {
            mut input, replace, ..
        } = self.inline.take().unwrap();
        if text.is_empty() && replace.is_none() {
            return Ok(());
        }
        input.text = text;
        if input.tool == "SpeechBalloon" && replace.is_none() {
            let width = number(args, "width", 120.).clamp(1., self.scene.base.width as f64) as f32;
            let height =
                number(args, "height", 36.).clamp(1., self.scene.base.height as f64) as f32;
            input.to = Point::new(input.from.x + width, input.from.y + height);
        }
        input.fit_text(&self.graphics)?;
        let mut scene = self.scene.clone();
        match replace.filter(|index| *index < scene.shapes.len()) {
            // 글을 모두 지운 텍스트는 보이지 않는 항목으로 남기지 않습니다.
            Some(index) if input.tool == "Text" && input.text.is_empty() => {
                scene.shapes.remove(index);
            }
            Some(index) => scene.shapes[index] = input,
            None => scene.shapes.push(input),
        }
        self.install(scene);
        self.selected = None;
        Ok(())
    }

    // 정지 화면 픽셀은 유지하고 이동 거리와 마지막 정렬 가이드만 보냅니다.
    pub(super) fn move_overlay(&self) -> Value {
        let Some(Draft::Edit {
            origin,
            shape,
            movement: Some(movement),
            ..
        }) = &self.draft
        else {
            return Value::Null;
        };
        if !movement.active {
            return Value::Null;
        }
        let start = origin.bounds();
        let next = shape.bounds();
        json!({"offset":point_json(Point::new(next.left-start.left,next.top-start.top)),
            "vertical":movement.vertical,"horizontal":movement.horizontal})
    }
}

// 사각형과 선의 Shift·Alt 조합을 원본 점 사이에서 계산합니다.
fn constrain(origin: Point, end: Point, tool: &str, shift: bool, alt: bool) -> (Point, Point) {
    let mut delta = Point::new(end.x - origin.x, end.y - origin.y);
    if shift {
        if matches!(tool, "Line" | "Arrow") {
            let length = delta.x.hypot(delta.y);
            let step = std::f32::consts::FRAC_PI_4;
            let angle = (delta.y.atan2(delta.x) / step).round() * step;
            delta = Point::new(length * angle.cos(), length * angle.sin());
        } else if matches!(tool, "Rectangle" | "Ellipse") {
            let edge = delta.x.abs().min(delta.y.abs());
            delta = Point::new(edge * delta.x.signum(), edge * delta.y.signum());
        }
    }
    let start = if alt && matches!(tool, "Rectangle" | "Ellipse" | "Line" | "Arrow") {
        Point::new(origin.x - delta.x, origin.y - delta.y)
    } else {
        origin
    };
    (start, Point::new(origin.x + delta.x, origin.y + delta.y))
}

// 선택 손잡이가 본문보다 먼저 판정되며 회전한 사각형 안쪽만 이동합니다.
fn hit_grip(bounds: Rect, angle: f32, zoom: f32, position: Point, pixel: bool) -> Option<Grip> {
    for (index, point) in handles(bounds, angle, zoom).into_iter().enumerate() {
        if point.distance(position) <= 8. / zoom {
            return Some(if index == 8 {
                Grip::Rotate
            } else {
                Grip::Corner(index)
            });
        }
    }
    let local = rotate(position, bounds.center(), -angle);
    if bounds
        .inflate(if pixel { 0. } else { 5. / zoom })
        .contains(local)
    {
        Some(Grip::Move)
    } else if pixel && bounds.inflate(20. / zoom).contains(local) {
        Some(Grip::Rotate)
    } else {
        None
    }
}

// 포인터 시작 기하를 유지해 이동·비율과 Alt 중심 및 Shift 회전을 적용합니다.
fn geometry(
    bounds: Rect,
    angle: f32,
    start: Point,
    to: Point,
    grip: Grip,
    shift: bool,
    alt: bool,
    pixel: bool,
) -> (Rect, f32) {
    let center = bounds.center();
    match grip {
        Grip::Move => {
            let (mut x, mut y) = (to.x - start.x, to.y - start.y);
            if shift {
                if x.abs() >= y.abs() {
                    y = 0.;
                } else {
                    x = 0.;
                }
            }
            (bounds.offset(x, y), angle)
        }
        Grip::Rotate => {
            let change = ((to.y - center.y).atan2(to.x - center.x)
                - (start.y - center.y).atan2(start.x - center.x))
            .to_degrees();
            let next = if shift {
                ((angle + change) / 15.).round() * 15.
            } else {
                angle + change
            };
            (bounds, next.rem_euclid(360.))
        }
        Grip::Corner(index) => {
            // 손잡이를 조금 벗어난 곳을 잡아도 가장자리가 튀지 않게 움직인 거리만 더합니다.
            let from = rotate(start, center, -angle);
            let p = rotate(to, center, -angle);
            let (x, y) = (p.x - from.x, p.y - from.y);
            let (left, right, top, bottom) = (
                matches!(index, 0 | 6 | 7),
                matches!(index, 2 | 3 | 4),
                matches!(index, 0 | 1 | 2),
                matches!(index, 4 | 5 | 6),
            );
            let mut rect = bounds;
            if left {
                rect.left = (bounds.left + x).min(bounds.right - 1.);
            }
            if right {
                rect.right = (bounds.right + x).max(bounds.left + 1.);
            }
            if top {
                rect.top = (bounds.top + y).min(bounds.bottom - 1.);
            }
            if bottom {
                rect.bottom = (bounds.bottom + y).max(bounds.top + 1.);
            }
            if alt {
                if left {
                    rect.right = center.x + (center.x - rect.left).max(0.5);
                }
                if right {
                    rect.left = center.x - (rect.right - center.x).max(0.5);
                }
                if top {
                    rect.bottom = center.y + (center.y - rect.top).max(0.5);
                }
                if bottom {
                    rect.top = center.y - (rect.bottom - center.y).max(0.5);
                }
            }
            if (left || right) && (top || bottom) && shift != pixel {
                let ratio = bounds.width().max(1.) / bounds.height().max(1.);
                let height = (rect.width() / ratio).max(1.);
                if alt {
                    rect.top = center.y - height / 2.;
                    rect.bottom = center.y + height / 2.;
                } else if top {
                    rect.top = rect.bottom - height;
                } else {
                    rect.bottom = rect.top + height;
                }
            }
            (rect, angle)
        }
    }
}

// 실제 점 목록의 정수 변환 전 원본 바운드를 계산합니다.
pub(super) fn polygon_bounds(points: &[Point]) -> Rect {
    let Some(first) = points.first() else {
        return Rect::default();
    };
    points.iter().fold(Rect::between(*first, *first), |r, p| {
        Rect::new(
            r.left.min(p.x),
            r.top.min(p.y),
            r.right.max(p.x),
            r.bottom.max(p.y),
        )
    })
}

// 원래 홀짝 올가미 선택 영역 안을 테스트합니다.
fn inside(points: &[Point], p: Point) -> bool {
    let mut inside = false;
    for (a, b) in points.iter().zip(points.iter().cycle().skip(1)) {
        if (a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x {
            inside = !inside;
        }
    }
    inside
}

// 기존 8 화면 픽셀의 가장자리와 중심 후보에 이미지 위치를 정렬합니다.
pub(super) fn snap(scene: &scene::Scene, id: u64, rect: Rect, zoom: f32) -> (Point, Value, Value) {
    snap_axes(scene, id, rect, zoom, [true, true])
}

// Shift 축 제한에서 실제로 움직이는 축에만 가이드를 적용합니다.
fn snap_axes(
    scene: &scene::Scene,
    id: u64,
    rect: Rect,
    zoom: f32,
    axes: [bool; 2],
) -> (Point, Value, Value) {
    let current = [
        [rect.left, rect.center().x, rect.right],
        [rect.top, rect.center().y, rect.bottom],
    ];
    let targets = std::iter::once(scene.source_bounds)
        .chain(
            scene
                .shapes
                .iter()
                .filter(|shape| shape.tool == "Image" && shape.id != id)
                .map(|shape| scene::rotate_bounds(shape.bounds(), shape.rotation)),
        )
        .filter(|target| !target.empty());
    let mut best = [(8. / zoom + 0.001, 0., None), (8. / zoom + 0.001, 0., None)];
    for target in targets {
        let values = [
            [target.left, target.center().x, target.right],
            [target.top, target.center().y, target.bottom],
        ];
        for axis in 0..2 {
            if !axes[axis] {
                continue;
            }
            for (i, from) in current[axis].iter().enumerate() {
                for (j, to) in values[axis].iter().enumerate() {
                    if (i == 1) != (j == 1) {
                        continue;
                    }
                    let delta = *to - *from;
                    if delta.abs() < best[axis].0 {
                        best[axis] = (delta.abs(), delta, Some((*to, target)));
                    }
                }
            }
        }
    }
    let off = Point::new(best[0].1, best[1].1);
    let moved = rect.offset(off.x, off.y);
    let vertical=best[0].2.map_or(Value::Null,|(coordinate,target)|json!({"coordinate":coordinate,"start":moved.top.min(target.top),"end":moved.bottom.max(target.bottom)}));
    let horizontal=best[1].2.map_or(Value::Null,|(coordinate,target)|json!({"coordinate":coordinate,"start":moved.left.min(target.left),"end":moved.right.max(target.right)}));
    (off, vertical, horizontal)
}
