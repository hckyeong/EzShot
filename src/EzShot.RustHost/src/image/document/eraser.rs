use super::{Document, Draft};
use crate::image::{
    input::{choice, number},
    scene::{self, Scene},
    skia::{Bitmap, Graphics, Point, Rect, Surface},
};
use crate::protocol::{Cancellation, HostResult};
use std::{collections::{HashMap, HashSet}, sync::Arc};

#[derive(Clone)]
struct Raster {
    bounds: Rect,
    bitmap: Bitmap,
}

#[derive(Clone)]
pub(super) struct EraserDraft {
    pub id: u64,
    pub scene: Scene,
    pub dirty: Rect,
    pub changed: bool,
    previous: Point,
    radius: f32,
    whole_stroke: bool,
    background: bool,
    cached: HashMap<u64, Raster>,
    prepared: HashSet<u64>,
}

impl Document {
    // 배경·주석은 공유한 채 독립 초안을 만들고 클릭 한 번도 원형 브러시로 적용합니다.
    pub(super) fn begin_eraser(&mut self, point: Point, cancel: &Cancellation) -> HostResult<()> {
        let mut eraser = EraserDraft {
            id: self.next_id(), scene: self.scene.clone(), dirty: Rect::default(), changed: false,
            previous: point,
            radius: number(&self.options, "Eraser.size", 24.).clamp(1., 512.) as f32 / 2.,
            whole_stroke: choice(&self.options, "Eraser.mode", "획 지우기") == "획 지우기",
            background: self.options["Eraser.background"].as_bool().unwrap_or(false),
            cached: HashMap::new(), prepared: HashSet::new(),
        };
        eraser.segment(&self.graphics, point, point, cancel)?;
        self.selected = None;
        self.polygon.clear();
        self.draft = Some(Draft::Erase(eraser));
        Ok(())
    }
}

impl EraserDraft {
    // 빠른 드래그에서도 표본 사이가 끊기지 않게 두 위치를 잇는 원형 획을 지웁니다.
    pub(super) fn advance(&mut self, graphics: &Arc<Graphics>, at: Point, cancel: &Cancellation) -> HostResult<()> {
        if at == self.previous { return Ok(()); }
        self.segment(graphics, self.previous, at, cancel)?;
        self.previous = at;
        Ok(())
    }

    // 획은 실제 알파 교차로 제거하고 사진·배경은 선택한 경우에만 픽셀을 투명화합니다.
    fn segment(&mut self, graphics: &Arc<Graphics>, from: Point, to: Point, cancel: &Cancellation) -> HostResult<()> {
        let canvas = self.scene.base.bounds();
        let sweep = Rect::between(from, to).inflate(self.radius + 1.).intersect(canvas);
        if sweep.empty() { return Ok(()); }
        if self.background {
            if let Some(dirty) = erase_pixels(&mut self.scene.base, Point::default(), from, to, self.radius, canvas, true, cancel)? {
                self.dirty = self.dirty.union(dirty);
                self.changed = true;
            }
        }
        let mut index = 0;
        while index < self.scene.shapes.len() {
            cancel.check()?;
            let shape = &self.scene.shapes[index];
            let photo = shape.tool == "Image";
            if photo && !self.background || shape.extent(canvas).intersect(sweep).empty() {
                index += 1;
                continue;
            }
            let id = shape.id;
            let erase_whole = self.whole_stroke && !photo;
            if self.prepared.contains(&id) {
                let origin = shape.from;
                let shape = &mut self.scene.shapes[index];
                let image = shape.image.as_mut().ok_or("지우개 주석 픽셀이 없습니다.")?;
                if let Some(dirty) = erase_pixels(image, origin, from, to, self.radius, canvas, true, cancel)? {
                    self.dirty = self.dirty.union(dirty);
                    self.changed = true;
                }
                index += 1;
                continue;
            }
            if !self.cached.contains_key(&id) {
                let raster = rasterize(graphics, &self.scene, index, cancel)?;
                self.cached.insert(id, raster);
            }
            let raster = self.cached.get_mut(&id).ok_or("지우개 판정 픽셀이 없습니다.")?;
            let origin = Point::new(raster.bounds.left, raster.bounds.top);
            let hit = erase_pixels(&mut raster.bitmap, origin, from, to, self.radius, canvas, !erase_whole, cancel)?;
            if let Some(dirty) = hit {
                self.changed = true;
                if erase_whole {
                    self.dirty = self.dirty.union(raster.bounds.intersect(canvas));
                    self.scene.shapes.remove(index);
                    self.cached.remove(&id);
                    continue;
                }
                let raster = self.cached.remove(&id).ok_or("지우개 결과 픽셀이 없습니다.")?;
                let shape = &mut self.scene.shapes[index];
                shape.from = origin;
                shape.to = Point::new(raster.bounds.right, raster.bounds.bottom);
                shape.rotation = 0.;
                shape.points = Arc::new(Vec::new());
                shape.image = Some(raster.bitmap);
                shape.rasterized = true;
                self.prepared.insert(id);
                self.dirty = self.dirty.union(dirty);
            }
            index += 1;
        }
        Ok(())
    }
}

// 도형의 실제 렌더 픽셀을 한 번 보관해 빈 사각 경계에서 획이 삭제되지 않게 합니다.
fn rasterize(
    graphics: &Arc<Graphics>,
    scene: &Scene,
    index: usize,
    cancel: &Cancellation,
) -> HostResult<Raster> {
    let shape = &scene.shapes[index];
    let canvas = scene.base.bounds();
    let bounds = shape.extent(canvas);
    if bounds.empty() || bounds.width() > 32768. || bounds.height() > 32768. {
        return Err("지우개 대상의 크기가 올바르지 않습니다.".into());
    }
    // 가리기 도구의 픽셀은 확정 결과처럼 바로 아래까지 합성한 그림에서 만듭니다.
    let (below, _) = scene.around(Some(index), shape);
    let region = scene::reach(&below, bounds.intersect(canvas), canvas);
    let patch = if shape.samples() && !region.empty() {
        let surface = scene::compose(graphics, &scene.base, region, below, cancel)?;
        scene::sample(&surface, region, canvas, shape, cancel)?
    } else {
        None
    };
    let mut surface = Surface::bgra(graphics.clone(), bounds.width() as u32, bounds.height() as u32, None)?;
    surface.transform(Point::new(-bounds.left, -bounds.top), Point::default(), 0., Point::new(1., 1.),
        |target| scene::draw(target, canvas, shape, patch.as_ref()))?;
    Ok(Raster { bounds, bitmap: surface.into_bitmap()? })
}

// 선분과 픽셀 중심의 거리로 둥근 끝과 한 픽셀의 부드러운 가장자리를 계산합니다.
fn coverage(point: Point, from: Point, to: Point, radius: f32) -> f32 {
    let dx = to.x - from.x;
    let dy = to.y - from.y;
    let length = dx * dx + dy * dy;
    let t = if length > 0. { ((point.x - from.x) * dx + (point.y - from.y) * dy) / length } else { 0. }.clamp(0., 1.);
    let distance = point.distance(Point::new(from.x + dx * t, from.y + dy * t));
    (radius + 0.5 - distance).clamp(0., 1.)
}

// 변경 픽셀이 있을 때만 복사하고 RGB·알파를 함께 줄여 선곱 알파와 투명 PNG를 보존합니다.
fn erase_pixels(bitmap: &mut Bitmap, origin: Point, from: Point, to: Point, radius: f32,
    canvas: Rect, apply: bool, cancel: &Cancellation) -> HostResult<Option<Rect>> {
    let bounds = bitmap.bounds().offset(origin.x, origin.y);
    let dirty = Rect::between(from, to).inflate(radius + 1.).intersect(bounds).intersect(canvas);
    if dirty.empty() { return Ok(None); }
    let x0 = (dirty.left - origin.x).floor().max(0.) as u32;
    let y0 = (dirty.top - origin.y).floor().max(0.) as u32;
    let x1 = ((dirty.right - origin.x).ceil() as u32).min(bitmap.width);
    let y1 = ((dirty.bottom - origin.y).ceil() as u32).min(bitmap.height);
    let mut hit = false;
    'rows: for y in y0..y1 {
        cancel.check()?;
        for x in x0..x1 {
            let index = (y as usize * bitmap.width as usize + x as usize) * 4;
            if bitmap.bytes[index + 3] > 0 && coverage(Point::new(origin.x + x as f32 + 0.5, origin.y + y as f32 + 0.5), from, to, radius) > 0. {
                hit = true;
                break 'rows;
            }
        }
    }
    if !hit { return Ok(None); }
    if apply {
        let pixels = Arc::make_mut(&mut bitmap.bytes);
        for y in y0..y1 {
            cancel.check()?;
            for x in x0..x1 {
                let index = (y as usize * bitmap.width as usize + x as usize) * 4;
                if pixels[index + 3] == 0 { continue; }
                let remain = 1. - coverage(Point::new(origin.x + x as f32 + 0.5, origin.y + y as f32 + 0.5), from, to, radius);
                if remain >= 1. { continue; }
                for channel in &mut pixels[index..index + 4] { *channel = (*channel as f32 * remain).round() as u8; }
            }
        }
    }
    Ok(Some(dirty))
}
