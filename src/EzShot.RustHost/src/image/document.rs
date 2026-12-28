mod eraser;
mod frame;
pub(super) mod operations;
mod pointer;

use super::{
    input::{catalog, parameter, point_json, rect_json, tool, unpremul, validate},
    scene::{self, Scene, Shape},
    skia::{Bitmap, Graphics, Point, Rect},
};
use crate::protocol::{Cancellation, HostResult};
use serde_json::{Value, json};
use std::{
    collections::{HashSet, VecDeque},
    sync::Arc,
};

const HISTORY_BYTES: usize = 384 * 1024 * 1024;

#[derive(Clone, Copy)]
enum Grip {
    Move,
    Corner(usize),
    Rotate,
}

// 이미지 본문 이동의 시작 임계값과 마지막 스냅 가이드를 보관합니다.
#[derive(Clone, Default)]
struct ImageMove {
    active: bool,
    vertical: Value,
    horizontal: Value,
}

#[derive(Clone)]
enum Draft {
    Draw(Shape),
    Erase(eraser::EraserDraft),
    // 순서 번호가 없으면 원래 개체를 두고 새 복제본을 맨 위에서 옮기는 중입니다.
    Edit {
        index: Option<usize>,
        origin: Shape,
        shape: Shape,
        pressed: Point,
        grip: Grip,
        movement: Option<ImageMove>,
    },
    Crop {
        pressed: Point,
        bounds: Rect,
    },
    Select {
        pressed: Point,
        lasso: bool,
    },
}

struct Inline {
    version: u64,
    input: Shape,
    replace: Option<usize>,
}

struct Transform {
    background: Bitmap,
    image: Bitmap,
    bounds: Rect,
    angle: f32,
    id: u64,
    drag: Option<(Grip, Point, Rect, f32)>,
}

#[derive(Default)]
struct Presentation {
    mode: i32,
    version: u64,
    subject: u64,
    bounds: Rect,
    point_count: usize,
    // 가리기 도구를 다시 계산할 때 읽는, 편집 중인 항목 아래쪽의 합성 결과입니다.
    below: Option<Bitmap>,
}

// 장면과 그 장면에서 선택한 객체를 함께 복원합니다.
struct HistoryEntry {
    scene: Scene,
    selected: Option<usize>,
    // 초기화로 처음부터 다시 매긴 단계 번호만 함께 되돌립니다.
    number: Option<u32>,
}

pub(super) struct Document {
    pub original: Bitmap,
    pub id: String,
    pub name: Option<String>,
    pub empty: bool,
    pub stored_version: u64,
    pub content_version: u64,
    graphics: Arc<Graphics>,
    scene: Scene,
    undo: VecDeque<HistoryEntry>,
    redo: Vec<HistoryEntry>,
    options: Value,
    option_origin: Option<(Scene, Value)>,
    tool: String,
    selected: Option<usize>,
    draft: Option<Draft>,
    inline: Option<Inline>,
    polygon: Vec<Point>,
    transform: Option<Transform>,
    region: Option<Rect>,
    zoom: f32,
    show_original: bool,
    revision: u64,
    serial: u64,
    restored: bool,
    presented: Presentation,
    rendered: Option<(u64, Bitmap)>,
    next_number: u32,
    // 초기화 직후의 실행 취소 단계 수이며 빈 캔버스를 다시 첫 이미지에 맞추는 기준입니다.
    cleared: Option<usize>,
    // 이어서 누르는 방향키를 같은 이력으로 합칠 마지막 이동의 콘텐츠 버전과 선택입니다.
    nudged: Option<(u64, usize)>,
}

impl Document {
    // 원본과 편집본이 이미 존재하면 픽셀 공유로 같은 초기 편집 상태를 만듭니다.
    pub fn new(
        graphics: Arc<Graphics>,
        original: Bitmap,
        edited: Option<Bitmap>,
        id: String,
        name: Option<String>,
        empty: bool,
        options: Value,
    ) -> Self {
        let restored = edited.is_some();
        let base = edited.unwrap_or_else(|| original.clone());
        let source_bounds = base.bounds();
        Self {
            original,
            id,
            name,
            empty,
            stored_version: 0,
            content_version: 0,
            graphics,
            scene: Scene {
                base,
                source_bounds,
                origin: Point::default(),
                shapes: Vec::new(),
            },
            undo: VecDeque::new(),
            redo: Vec::new(),
            options,
            option_origin: None,
            tool: "Select".into(),
            selected: None,
            draft: None,
            inline: None,
            polygon: Vec::new(),
            transform: None,
            region: None,
            zoom: 1.,
            show_original: false,
            revision: 0,
            serial: 0,
            restored,
            presented: Presentation::default(),
            rendered: None,
            next_number: 1,
            cleared: None,
            nudged: None,
        }
    }

    // 새 캔버스 초기 붙여넣기 조건은 원본·편집·이력 변경 여부와 초기화 직후인지를 확인합니다.
    pub fn awaiting(&self) -> bool {
        let untouched = !self.restored && self.undo.is_empty();
        self.empty && !self.has_changes() && (untouched || self.cleared == Some(self.undo.len()))
    }

    // 원본과 공유하는 픽셀 및 독립 객체의 생성을 변경으로 표시합니다.
    pub fn has_changes(&self) -> bool {
        !Arc::ptr_eq(&self.scene.base.bytes, &self.original.bytes) || !self.scene.shapes.is_empty()
    }

    // 작은 화면 상태만 JSON으로 전송하고 이미지 픽셀은 별도 binary 요청에서만 반환합니다.
    pub fn state(&self, generation: u64) -> Value {
        let selected = self.selected.and_then(|index| self.scene.shapes.get(index));
        let property = if self.tool == "Select" {
            selected.map_or("Select", |selected| if selected.rasterized { "Select" } else { selected.tool.as_str() })
        } else {
            &self.tool
        };
        let property = if property == "Raster" {
            "Select"
        } else {
            property
        };
        let inline = self.inline.as_ref().map(|inline| {
            let shape = &inline.input;
            let font = shape.text_style(None);
            // 다시 여는 글은 입력 상자가 원래 글을 모두 덮도록 지금 크기를 함께 알립니다.
            let size = inline.replace.map(|_| {
                let rect = shape.bounds();
                json!({"width":rect.width(),"height":rect.height()})
            });
            json!({"version":inline.version,"tool":shape.tool,"point":point_json(shape.from),"content":shape.text,
                "family":font.font,"fontSize":font.size,"bold":font.bold,"size":size})
        });
        let options = if self.tool == "Select" {
            selected.map_or(&self.options, |shape| &shape.options)
        } else {
            &self.options
        };
        let pixel_handles = self
            .transform
            .as_ref()
            .map(|transform| transform.handles(self.zoom));
        let current = self.draft.as_ref().and_then(|draft| match draft {
            Draft::Edit { shape, .. } => Some(shape),
            _ => None,
        });
        let points = if self.show_original {
            Vec::new()
        } else if let Some(points) = pixel_handles {
            points
        } else if let Some(shape) = current.or(selected) {
            handles(shape.bounds(), shape.rotation, self.zoom)
        } else {
            Vec::new()
        };
        let dimensions = if self.show_original {
            &self.original
        } else {
            &self.scene.base
        };
        let floating = self.transform.as_ref().map(
            |transform| json!({"bounds":rect_json(transform.bounds),"rotation":transform.angle}),
        );
        let region = self.region.or_else(|| match self.draft {
            Some(Draft::Crop { bounds, .. }) => Some(bounds),
            _ => None,
        });
        let movement = self.move_overlay();
        json!({"generation":generation,"id":self.id,"name":self.name,"width":self.scene.base.width,"height":self.scene.base.height,
            "revision":self.revision,"contentVersion":self.content_version,"toolId":self.tool,"propertyTool":property,
            "options":options,"canUndo":!self.undo.is_empty(),"canRedo":!self.redo.is_empty(),"hasChanges":self.has_changes(),
            "isAwaitingFirstImage":self.awaiting(),"showOriginal":self.show_original,"selection":selected.is_some(),
            "handles":points.into_iter().map(point_json).collect::<Vec<_>>(),"pixelSelection":self.polygon.iter().copied().map(point_json).collect::<Vec<_>>(),
            "pixelTransform":self.transform.is_some(),"floating":floating,"region":region.map(rect_json),"inline":inline,"move":movement,
            "compositionBounds":self.composition_preview().map(rect_json),
            "origin":point_json(if self.show_original { Point::default() } else { self.scene.origin }),
            "originalSize":{"width":dimensions.width,"height":dimensions.height}})
    }

    // 도구 전환은 픽셀 변형을 먼저 확정하고 선택·영역·채우기의 선택만 보존합니다.
    pub fn select_tool(&mut self, id: &str, cancel: &Cancellation) -> HostResult<()> {
        if !tool(id) {
            return Err("알 수 없는 이미지 도구입니다.".into());
        }
        self.commit_pixels(false, cancel)?;
        self.cancel_draft();
        if !matches!(
            id,
            "Select" | "MarqueeSelection" | "LassoSelection" | "BucketFill"
        ) {
            self.polygon.clear();
        }
        self.selected = None;
        self.tool = id.into();
        self.region = None;
        self.revision += 1;
        Ok(())
    }

    // 현재 배율을 원본 선택 손잡이의 크기 기준으로 유지합니다.
    pub fn zoom(&mut self, zoom: f64) -> HostResult<()> {
        if !zoom.is_finite() || !(0.005..=32.).contains(&zoom) {
            return Err("이미지 배율이 올바르지 않습니다.".into());
        }
        self.zoom = zoom as f32;
        Ok(())
    }

    // 선택 개체 속성을 원래 엔진과 같이 드래그 한 번으로 기록합니다.
    pub fn option_interaction(&mut self, begin: bool) {
        if begin && self.selected.is_some() && self.option_origin.is_none() {
            self.option_origin = Some((self.scene.clone(), self.options.clone()));
        }
        if !begin && let Some((previous, _)) = self.option_origin.take() {
            self.remember(previous);
        }
    }

    // 속성을 끌다가 취소하면 시작할 때의 장면과 도구 설정으로 되돌리고 편집 기록은 남기지 않습니다.
    pub fn cancel_options(&mut self) {
        if let Some((scene, options)) = self.option_origin.take() {
            self.scene = scene;
            self.options = options;
            self.changed();
        }
    }

    // 도구값은 검증 후 조판·스티커·선택 속성에 실제로 적용합니다.
    pub fn option(&mut self, key: &str, value: &Value) -> HostResult<()> {
        let selected_tool = self
            .selected
            .and_then(|index| self.scene.shapes.get(index))
            .map(|shape| shape.tool.as_str());
        let definition = parameter(&self.tool, key)
            .or_else(|| selected_tool.and_then(|tool| parameter(tool, key)))
            .ok_or("알 수 없는 이미지 도구 설정입니다.")?;
        validate(definition, value)?;
        self.options[key] = value.clone();
        if self.tool != "Select" {
            self.revision += 1;
            return Ok(());
        }
        if let Some(index) = self.selected {
            let previous = self
                .scene
                .shapes
                .get(index)
                .ok_or("선택한 주석이 없습니다.")?;
            if previous.options[key] == *value {
                return Ok(());
            }
            let mut shape = previous.clone();
            shape.options[key] = value.clone();
            if matches!(
                key,
                "fontSize" | "Text.fontFamily" | "SpeechBalloon.fontFamily"
            ) && matches!(shape.tool.as_str(), "Text" | "SpeechBalloon")
            {
                shape.fit_text(&self.graphics)?;
            }
            if shape.tool == "Step" && key == "Step.number" {
                shape.number = value.as_f64().unwrap_or(1.).round() as u32;
            }
            scene::sticker(&mut shape)?;
            let previous = self.scene.clone();
            self.scene.shapes[index] = shape;
            self.changed();
            if self.option_origin.is_none() {
                self.remember(previous);
            }
        } else {
            self.revision += 1;
        }
        Ok(())
    }

    // 편집 전 원본 보기는 출력 장면을 분리하며 값이 다른 경우만 다시 그립니다.
    pub fn show_original(&mut self, show: bool, cancel: &Cancellation) -> HostResult<()> {
        self.finish_interaction(cancel)?;
        if self.show_original != show {
            self.presented.mode = 0;
        }
        self.show_original = show;
        Ok(())
    }

    // 전체 픽셀을 반복 복제하지 않는 이력 스냅샷과 실제 콘텐츠 버전을 관리합니다.
    fn remember(&mut self, scene: Scene) {
        if Arc::ptr_eq(&scene.base.bytes, &self.scene.base.bytes)
            && scene.shapes.is_empty()
            && self.scene.shapes.is_empty()
        {
            return;
        }
        let selected = self.selected.filter(|index| *index < scene.shapes.len());
        self.undo.push_back(HistoryEntry {
            scene,
            selected,
            number: None,
        });
        self.redo.clear();
        while self.undo.len() > 64 || self.undo.len() > 1 && self.history_cost() > HISTORY_BYTES {
            self.undo.pop_front();
        }
    }

    // 히스토리 용량 계산은 같은 Arc 픽셀과 점 목록을 한 번씩만 셉니다.
    fn history_cost(&self) -> usize {
        let mut seen = HashSet::new();
        let mut bytes = 0usize;
        for entry in self.undo.iter().chain(self.redo.iter()) {
            let scene = &entry.scene;
            if seen.insert(Arc::as_ptr(&scene.base.bytes) as usize) {
                bytes = bytes.saturating_add(scene.base.bytes.len());
            }
            for shape in &scene.shapes {
                if let Some(image) = &shape.image
                    && seen.insert(Arc::as_ptr(&image.bytes) as usize)
                {
                    bytes = bytes.saturating_add(image.bytes.len());
                }
                if seen.insert(Arc::as_ptr(&shape.points) as usize) {
                    bytes =
                        bytes.saturating_add(shape.points.len().saturating_mul(size_of::<Point>()));
                }
            }
        }
        bytes
    }

    // 새 콘텐츠 버전은 정지 합성만 무효화하고 화면 픽셀 소유권은 건드리지 않습니다.
    fn changed(&mut self) {
        self.content_version += 1;
        self.revision += 1;
        self.rendered = None;
    }

    // 새 장면을 성공적으로 만든 다음 원래 장면을 한 번만 이력으로 기록합니다.
    fn install(&mut self, scene: Scene) {
        let previous = std::mem::replace(&mut self.scene, scene);
        self.remember(previous);
        self.changed();
    }

    // 그리기·지우개와 픽셀 변형의 미확정 입력을 출력 전에 한 번만 완료합니다.
    pub fn finish_interaction(&mut self, cancel: &Cancellation) -> HostResult<()> {
        if matches!(self.draft, Some(Draft::Draw(_) | Draft::Erase(_) | Draft::Edit { .. })) {
            self.commit_draft(cancel)?;
        }
        self.commit_pixels(false, cancel)?;
        self.option_interaction(false);
        Ok(())
    }

    // 취소는 미완성 상호작용만 버리고 확정된 편집을 바꾸지 않습니다.
    fn cancel_draft(&mut self) {
        self.draft = None;
        self.inline = None;
        self.region = None;
        self.revision += 1;
    }

    // 원본과 다른 표시 전용 모드에 영향을 받지 않는 현재 확정 문서를 렌더링합니다.
    pub fn bitmap(&mut self, cancel: &Cancellation) -> HostResult<Bitmap> {
        if let Some((version, bitmap)) = &self.rendered
            && *version == self.content_version
        {
            return Ok(bitmap.clone());
        }
        if self.scene.shapes.is_empty() {
            return Ok(self.scene.base.clone());
        }
        let bitmap = scene::render(&self.graphics, &self.scene, cancel)?;
        self.rendered = Some((self.content_version, bitmap.clone()));
        Ok(bitmap)
    }

    // 픽셀 선택·자유 변형 복사와 전체 원본/편집본 복사를 구분합니다.
    pub fn copy(&mut self, all: bool, cancel: &Cancellation) -> HostResult<Bitmap> {
        if !all && !self.show_original {
            if self.transform.is_some() {
                return self.transformed_pixels(cancel);
            }
            if self.polygon.len() >= 3 {
                return self.copy_polygon(cancel);
            }
        }
        self.output(cancel)
    }

    // 원본 보기 여부와 무관하게 현재 편집 결과를 실제 해상도로 출력합니다.
    pub fn output(&mut self, cancel: &Cancellation) -> HostResult<Bitmap> {
        self.finish_interaction(cancel)?;
        self.bitmap(cancel)
    }

    // 표시 중인 원본 또는 실제 합성 픽셀의 색과 알파를 샘플링합니다.
    pub fn sample(&mut self, point: Point, cancel: &Cancellation) -> HostResult<String> {
        let bitmap = if self.show_original {
            self.original.clone()
        } else {
            self.bitmap(cancel)?
        };
        let x = point.x.floor() as i32;
        let y = point.y.floor() as i32;
        if x < 0 || y < 0 || x as u32 >= bitmap.width || y as u32 >= bitmap.height {
            return Err("이미지 안의 색을 선택하세요.".into());
        }
        let index = (y as usize * bitmap.width as usize + x as usize) * 4;
        let p = &bitmap.bytes[index..index + 4];
        let a = p[3];
        Ok(format!(
            "#{a:02X}{:02X}{:02X}{:02X}",
            unpremul(p[2], a),
            unpremul(p[1], a),
            unpremul(p[0], a)
        ))
    }

    // 붙여넣기·도형 생성 과정에서 겹치지 않는 작업 식별자를 만듭니다.
    fn next_id(&mut self) -> u64 {
        self.serial += 1;
        self.serial
    }
}

// 현재 사각형과 회전의 여덟 조절점, 화면 거리 고정 회전 손잡이를 나타냅니다.
fn handles(rect: Rect, angle: f32, zoom: f32) -> Vec<Point> {
    let center = rect.center();
    [
        (rect.left, rect.top),
        (center.x, rect.top),
        (rect.right, rect.top),
        (rect.right, center.y),
        (rect.right, rect.bottom),
        (center.x, rect.bottom),
        (rect.left, rect.bottom),
        (rect.left, center.y),
        (center.x, rect.top - 24. / zoom),
    ]
    .into_iter()
    .map(|(x, y)| rotate(Point::new(x, y), center, angle))
    .collect()
}

// 원래 중심을 기준으로 화면 손잡이와 픽셀 조작을 회전합니다.
fn rotate(point: Point, center: Point, angle: f32) -> Point {
    let (sin, cos) = angle.to_radians().sin_cos();
    let (x, y) = (point.x - center.x, point.y - center.y);
    Point::new(center.x + x * cos - y * sin, center.y + x * sin + y * cos)
}

impl Transform {
    // 자유 픽셀 변형도 같은 9개 조절점의 화면 크기를 유지합니다.
    fn handles(&self, zoom: f32) -> Vec<Point> {
        handles(self.bounds, self.angle, zoom)
    }
}

// 렌더링 도구 목록은 기존 카탈로그의 도구만 사용합니다.
pub(super) fn supports(id: &str) -> bool {
    catalog()["tools"]
        .as_array()
        .is_some_and(|tools| tools.iter().any(|item| item["id"] == id))
}
