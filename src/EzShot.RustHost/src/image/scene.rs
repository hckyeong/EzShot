// ShareX.ImageEditor, Copyright (c) 2007-2026 ShareX Team. GPL-2.0-or-later.
// 기존 EzShot ShareX 합성 순서와 선택 경계를 Rust에서 같은 Skia 래스터로 연결합니다.
use super::{
    input::{alpha, choice, number, parse_color},
    platform,
    skia::{Align, Bitmap, Graphics, Point, Rect, Style, Surface, TextStyle, size, zeroes},
};
use crate::protocol::{Cancellation, HostResult};
use serde_json::{Value, json};
use std::sync::Arc;

#[derive(Clone)]
pub(super) struct Scene {
    pub base: Bitmap,
    pub source_bounds: Rect,
    pub shapes: Vec<Shape>,
}

#[derive(Clone)]
pub(super) struct Shape {
    pub id: u64,
    pub tool: String,
    pub from: Point,
    pub to: Point,
    pub points: Arc<Vec<Point>>,
    pub options: Value,
    pub rotation: f32,
    pub text: String,
    pub image: Option<Bitmap>,
    pub number: u32,
    pub rasterized: bool,
}

impl Shape {
    // 포인터 시작 시점의 도구값을 복사하고 부분 지우기 비트맵 상태를 초기화합니다.
    pub fn new(id: u64, tool: &str, origin: Point, options: Value) -> Self {
        Self {
            id,
            tool: tool.into(),
            from: origin,
            to: origin,
            points: Arc::new(vec![origin]),
            options,
            rotation: 0.,
            text: String::new(),
            image: None,
            number: 1,
            rasterized: false,
        }
    }

    // 원래 도구에 맞는 표본 범위와 회전된 화면 경계를 반환합니다.
    pub fn bounds(&self) -> Rect {
        if self.tool == "Pen" && self.points.len() > 1 {
            return self
                .points
                .iter()
                .fold(Rect::between(self.from, self.to), |rect, p| {
                    Rect::new(
                        rect.left.min(p.x),
                        rect.top.min(p.y),
                        rect.right.max(p.x),
                        rect.bottom.max(p.y),
                    )
                });
        }
        Rect::between(self.from, self.to)
    }

    // 선택·드래그 중 전체 모양을 충분히 덮는 원본 경계를 계산합니다.
    pub fn visual(&self) -> Rect {
        let rect = self.bounds();
        let rect = if self.rotation != 0. {
            rotate_bounds(rect, self.rotation)
        } else {
            rect
        };
        let thickness = number(&self.options, "thickness", 4.) as f32;
        rect.inflate(thickness * if self.tool == "Arrow" { 5. } else { 0.5 } + 3.)
    }

    // 위치·크기 조작에서 원래 Pen 점도 같은 비율로 갱신합니다.
    pub fn reposition(&mut self, target: Rect) {
        let origin = self.bounds();
        let ax = if origin.width() > 0. {
            target.width() / origin.width()
        } else {
            1.
        };
        let ay = if origin.height() > 0. {
            target.height() / origin.height()
        } else {
            1.
        };
        let project = |point: Point| {
            Point::new(
                target.left + (point.x - origin.left) * ax,
                target.top + (point.y - origin.top) * ay,
            )
        };
        self.from = project(self.from);
        self.to = project(self.to);
        if self.tool == "Pen" {
            self.points = Arc::new(self.points.iter().copied().map(project).collect());
        }
    }

    // 스타일·선택 경계만 바뀐 경우에도 실제 엔진 주석을 독립 데이터로 유지합니다.
    pub fn style(&self) -> Style {
        let color = parse_color(choice(&self.options, "color", "#FFE5484D")).unwrap_or(0xffe5_484d);
        let fill = format!("{}.fill", self.tool);
        Style {
            stroke: color,
            fill: (choice(&self.options, &fill, "없음") == "단색").then_some(color),
            width: number(&self.options, "thickness", 4.).clamp(1., 128.) as f32,
        }
    }

    // 원래 입력값으로 글꼴과 크기, 정렬을 복원합니다.
    pub fn text_style(&self, width: Option<f32>) -> TextStyle {
        let key = format!("{}.fontFamily", self.tool);
        let alignment = format!("{}.alignment", self.tool);
        let align = match choice(&self.options, &alignment, "왼쪽") {
            "가운데" => Align::Center,
            "오른쪽" => Align::Right,
            _ => Align::Left,
        };
        TextStyle {
            font: choice(&self.options, &key, "Noto Sans KR").into(),
            size: number(&self.options, "fontSize", 24.).clamp(1., 512.) as f32,
            color: self.style().stroke,
            wrap: width,
            align,
            bold: false,
        }
    }

    // 렌더링 엔진의 실제 글리프 측정으로 새 텍스트 크기를 정합니다.
    pub fn fit_text(&mut self, graphics: &Graphics) -> HostResult<()> {
        let size = graphics.measure_text(&self.text, &self.text_style(None))?;
        self.to = Point::new(
            self.from.x + size.width().ceil().max(1.),
            self.from.y + size.height().ceil().max(1.),
        );
        Ok(())
    }
}

// 기존 사진·객체를 같은 순서로 합성하고 배경을 변경하지 않습니다.
pub(super) fn render(
    graphics: &Arc<Graphics>,
    scene: &Scene,
    skip: Option<u64>,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let mut surface = Surface::bgra(
        graphics.clone(),
        scene.base.width,
        scene.base.height,
        Some(&scene.base.bytes),
    )?;
    for item in &scene.shapes {
        if Some(item.id) == skip || item.tool != "Spotlight" {
            continue;
        }
        cancel.check()?;
        draw(&mut surface, &scene.base, item, cancel)?;
    }
    for item in &scene.shapes {
        if Some(item.id) != skip && item.tool != "Spotlight" {
            cancel.check()?;
            draw(&mut surface, &scene.base, item, cancel)?;
        }
    }
    surface.into_bitmap()
}

// 원래 도형이나 부분 지우기로 확정한 비트맵을 같은 순서와 좌표로 그립니다.
pub(super) fn draw(
    surface: &mut Surface,
    source: &Bitmap,
    shape: &Shape,
    cancel: &Cancellation,
) -> HostResult<()> {
    let rect = shape.bounds();
    let style = shape.style();
    let pure = |color| Style {
        stroke: color,
        fill: Some(color),
        width: 0.,
    };
    surface.transform(
        Point::default(),
        rect.center(),
        shape.rotation,
        Point::new(1., 1.),
        |surface| {
            if shape.rasterized {
                let image = shape.image.as_ref().ok_or("지운 주석의 픽셀이 없습니다.")?;
                return surface.image(image, image.bounds(), rect, 255);
            }
            match shape.tool.as_str() {
            "Rectangle" => surface.rectangle(rect, 0., style),
            "Ellipse" => surface.ellipse(rect, style),
            "Line" => surface.line(shape.from, shape.to, style),
            "Arrow" => surface.arrow(
                shape.from,
                shape.to,
                style,
                choice(&shape.options, "Arrow.arrowhead", "끝에 표시") == "양쪽에 표시",
            ),
            "Pen" => surface.polyline(&shape.points, false, style),
            "Text" => surface
                .text(
                    shape.from,
                    &shape.text,
                    &shape.text_style(Some(rect.width().max(1.))),
                )
                .map(|_| ()),
            "SpeechBalloon" => {
                surface.rectangle(
                    rect,
                    8.,
                    Style {
                        stroke: 0xff202020,
                        fill: Some(0xffffffff),
                        width: 1.,
                    },
                )?;
                let tip = [
                    Point::new(rect.left + rect.width() * 0.14, rect.bottom - 1.),
                    Point::new(rect.left + rect.width() * 0.24, rect.bottom + 11.),
                    Point::new(rect.left + rect.width() * 0.34, rect.bottom - 1.),
                ];
                surface.polyline(&tip, true, pure(0xffffffff))?;
                surface
                    .text(
                        Point::new(rect.left + 8., rect.top + 5.),
                        &shape.text,
                        &shape.text_style(Some((rect.width() - 16.).max(1.))),
                    )
                    .map(|_| ())
            }
            "Step" => {
                surface.ellipse(rect, pure(style.stroke))?;
                let text = shape.number.to_string();
                let mut font = shape.text_style(Some(rect.width().max(1.)));
                font.color = 0xffffffff;
                font.align = Align::Center;
                font.bold = true;
                font.size = (rect.height() * 0.56).max(1.);
                let bounds = surface.measure_text(&text, &font)?;
                surface
                    .text(
                        Point::new(
                            rect.left,
                            rect.top + ((rect.height() - bounds.height()) / 2.).max(0.),
                        ),
                        &text,
                        &font,
                    )
                    .map(|_| ())
            }
            "Emoji" => {
                let symbol = match choice(&shape.options, "Emoji.emoji", "미소") {
                    "확인" => "✅",
                    "주의" => "⚠️",
                    "별" => "⭐",
                    _ => "🙂",
                };
                let font = TextStyle {
                    font: "Segoe UI Emoji".into(),
                    size: (rect.height() * 0.75).max(1.),
                    color: 0xff000000,
                    wrap: Some(rect.width().max(1.)),
                    align: Align::Center,
                    bold: false,
                };
                let bounds = surface.measure_text(symbol, &font)?;
                surface
                    .text(
                        Point::new(
                            rect.left,
                            rect.top + ((rect.height() - bounds.height()) / 2.).max(0.),
                        ),
                        symbol,
                        &font,
                    )
                    .map(|_| ())
            }
            "Cursor" | "Image" | "Raster" => {
                let image = shape.image.as_ref().ok_or("삽입 이미지 픽셀이 없습니다.")?;
                surface.image(image, image.bounds(), rect, 255)
            }
            "Highlight" => surface.rectangle(
                rect,
                0.,
                pure(alpha(
                    style.stroke | 0xff00_0000,
                    number(&shape.options, "Highlight.opacity", 35.) / 100.,
                )),
            ),
            "Spotlight" => {
                let b = source.bounds();
                let position = rect.intersect(b);
                let dark = pure(alpha(
                    0xff000000,
                    number(&shape.options, "Spotlight.darkness", 60.) / 100.,
                ));
                for outside in [
                    Rect::new(0., 0., b.right, position.top),
                    Rect::new(0., position.bottom, b.right, b.bottom),
                    Rect::new(0., position.top, position.left, position.bottom),
                    Rect::new(position.right, position.top, b.right, position.bottom),
                ] {
                    if !outside.empty() {
                        surface.rectangle(outside, 0., dark)?;
                    }
                }
                Ok(())
            }
            "Magnify" => {
                let scale = number(&shape.options, "Magnify.scale", 2.).max(1.) as f32;
                let center = rect.center();
                let area = Rect::new(
                    center.x - rect.width() / scale / 2.,
                    center.y - rect.height() / scale / 2.,
                    center.x + rect.width() / scale / 2.,
                    center.y + rect.height() / scale / 2.,
                )
                .intersect(source.bounds());
                surface.image(source, area, rect, 255)
            }
            "Blur" | "Pixelate" | "SmartEraser" => {
                if rect.width() < 1. || rect.height() < 1. {
                    return Ok(());
                }
                let area = integer_bounds(rect, source)?;
                let Some(area) = area else {
                    return Ok(());
                };
                let patch = match shape.tool.as_str() {
                    "SmartEraser" => eraser(source, area, cancel)?,
                    "Blur" => filter(
                        &crop(source, area, cancel)?,
                        1,
                        1,
                        number(&shape.options, "Blur.strength", 10.) / 2.,
                        cancel,
                    )?,
                    _ => filter(
                        &crop(source, area, cancel)?,
                        0,
                        number(&shape.options, "Pixelate.blockSize", 12.) as u32,
                        1.,
                        cancel,
                    )?,
                };
                surface.image(&patch, patch.bounds(), area, 255)
            }
            _ => Err("지원하지 않는 이미지 주석입니다.".into()),
            }
        },
    )
}

// 펜과 직선의 확정 결과만 작은 독립 비트맵으로 만들고 오프셋을 보존합니다.
pub(super) fn freeze(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    mut shape: Shape,
    cancel: &Cancellation,
) -> HostResult<Shape> {
    if !matches!(shape.tool.as_str(), "Pen" | "Line") {
        return Ok(shape);
    }
    let Some(bounds) = integer_bounds(shape.visual(), bitmap)? else {
        return Ok(shape);
    };
    let mut surface = Surface::bgra(
        graphics.clone(),
        bounds.width() as u32,
        bounds.height() as u32,
        None,
    )?;
    surface.transform(
        Point::new(-bounds.left, -bounds.top),
        Point::default(),
        0.,
        Point::new(1., 1.),
        |surface| draw(surface, bitmap, &shape, cancel),
    )?;
    shape.image = Some(surface.into_bitmap()?);
    shape.from = Point::new(bounds.left, bounds.top);
    shape.to = Point::new(bounds.right, bounds.bottom);
    shape.points = Arc::new(Vec::new());
    shape.tool = "Raster".into();
    Ok(shape)
}

// 커서 스티커는 사용자의 포인터를 바꾸지 않고 Windows 표준 커서 픽셀을 사용합니다.
pub(super) fn sticker(shape: &mut Shape) -> HostResult<()> {
    if shape.tool == "Cursor" {
        let size = number(&shape.options, "Cursor.size", 48.).clamp(8., 256.) as u32;
        shape.image = Some(platform::cursor_bitmap(
            choice(&shape.options, "Cursor.cursor", "화살표"),
            size,
        )?);
        shape.to = Point::new(shape.from.x + size as f32, shape.from.y + size as f32);
    }
    if shape.tool == "Emoji" {
        let size = number(&shape.options, "Emoji.size", 48.).clamp(8., 256.) as f32;
        shape.to = Point::new(shape.from.x + size, shape.from.y + size);
    }
    Ok(())
}

// 정렬·회전의 원래 중앙을 기준으로 축 정렬된 합성 바운드를 계산합니다.
pub(super) fn rotate_bounds(rect: Rect, degrees: f32) -> Rect {
    let center = rect.center();
    let angle = degrees.to_radians();
    let half_w = (angle.cos().abs() * rect.width() + angle.sin().abs() * rect.height()) / 2.;
    let half_h = (angle.sin().abs() * rect.width() + angle.cos().abs() * rect.height()) / 2.;
    Rect::new(
        center.x - half_w,
        center.y - half_h,
        center.x + half_w,
        center.y + half_h,
    )
}

// 실제 디스크 픽셀과 교차하는 정수 영역을 반환합니다.
pub(super) fn integer_bounds(rect: Rect, bitmap: &Bitmap) -> HostResult<Option<Rect>> {
    if ![rect.left, rect.top, rect.right, rect.bottom]
        .iter()
        .all(|value| value.is_finite())
    {
        return Err("이미지 영역 범위가 올바르지 않습니다.".into());
    }
    let area = Rect::new(
        rect.left.floor(),
        rect.top.floor(),
        rect.right.ceil(),
        rect.bottom.ceil(),
    )
    .intersect(bitmap.bounds());
    Ok((!area.empty()).then_some(area))
}

// 선택한 원본 픽셀 행만 새 비트맵에 그대로 복사합니다.
pub(super) fn crop(bitmap: &Bitmap, area: Rect, cancel: &Cancellation) -> HostResult<Bitmap> {
    let area = integer_bounds(area, bitmap)?.ok_or("선택 영역에 픽셀이 없습니다.")?;
    let (w, h) = (area.width() as u32, area.height() as u32);
    let stride = w as usize * 4;
    let mut bytes = zeroes(size(w, h)?)?;
    for y in 0..h as usize {
        cancel.check()?;
        let start = ((area.top as usize + y) * bitmap.width as usize + area.left as usize) * 4;
        bytes[y * stride..(y + 1) * stride].copy_from_slice(&bitmap.bytes[start..start + stride]);
    }
    Bitmap::new(w, h, bytes)
}

// 원본과 축소 결과를 별도 보관하고 Skia로 스케일합니다.
pub(super) fn resize(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    width: u32,
    height: u32,
) -> HostResult<Bitmap> {
    let mut surface = Surface::bgra(graphics.clone(), width, height, None)?;
    surface.image(bitmap, bitmap.bounds(), Rect::image(width, height), 255)?;
    surface.into_bitmap()
}

// 기존 Rust 미리 곱한 BGRA 모자이크·흐림을 같은 요청 취소와 함께 호출합니다.
pub(super) fn filter(
    bitmap: &Bitmap,
    kind: u32,
    block: u32,
    sigma: f64,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let pixels = bitmap.width as usize * bitmap.height as usize;
    let mut output = zeroes(pixels * 4)?;
    let mut work = bitmap.bytes.as_ref().clone();
    let mut scratch = Vec::<f32>::new();
    if kind == 1 {
        scratch
            .try_reserve_exact(pixels)
            .map_err(|_| "흐림 처리 메모리가 부족합니다.")?;
        scratch.resize(pixels, 0.);
    }
    let (is_cancelled, context) = cancel.native_parts();
    let status = unsafe {
        ezshot_native::filter::ezshot_video_filter(
            work.as_mut_ptr(),
            work.len(),
            bitmap.width,
            bitmap.height,
            output.as_mut_ptr(),
            output.len(),
            bitmap.width,
            bitmap.height,
            bitmap.width * 4,
            0,
            0,
            kind,
            block.clamp(1, 1024),
            block.clamp(1, 1024),
            sigma.clamp(0.01, 100.),
            sigma.clamp(0.01, 100.),
            scratch.as_mut_ptr(),
            scratch.len(),
            is_cancelled,
            context,
        )
    };
    if status != 0 {
        cancel.check()?;
        return Err(format!("이미지 필터에 실패했습니다. ({status})"));
    }
    Bitmap::new(bitmap.width, bitmap.height, output)
}

// 기존 스마트 지우개의 대응 모서리 일치 순서로 열·행 또는 모서리의 실제 픽셀을 펼칩니다.
fn eraser(source: &Bitmap, area: Rect, cancel: &Cancellation) -> HostResult<Bitmap> {
    let (left, top, right, bottom) = (
        area.left as u32,
        area.top as u32,
        area.right as u32 - 1,
        area.bottom as u32 - 1,
    );
    let sample = |x: u32, y: u32| {
        let offset = ((y as usize * source.width as usize) + x as usize) * 4;
        &source.bytes[offset..offset + 4]
    };
    let columns = (top..=bottom).all(|y| sample(left, y) == sample(right, y));
    let rows = !columns && (left..=right).all(|x| sample(x, top) == sample(x, bottom));
    let (w, h) = (area.width() as u32, area.height() as u32);
    let mut output = zeroes(size(w, h)?)?;
    for y in 0..h {
        cancel.check()?;
        for x in 0..w {
            let pixel = sample(
                if rows { left + x } else { left },
                if columns { top + y } else { top },
            );
            let index = (y as usize * w as usize + x as usize) * 4;
            output[index..index + 4].copy_from_slice(pixel);
        }
    }
    Bitmap::new(w, h, output)
}

// 합성에 새 이미지 주석을 넣을 때 원본 픽셀과 앵커를 함께 연결합니다.
pub(super) fn image_shape(id: u64, bitmap: Bitmap, origin: Point) -> Shape {
    let mut shape = Shape::new(id, "Image", origin, json!({}));
    shape.to = Point::new(
        origin.x + bitmap.width as f32,
        origin.y + bitmap.height as f32,
    );
    shape.image = Some(bitmap);
    shape
}
