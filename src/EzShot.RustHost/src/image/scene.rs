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
    // 처음 연 그림의 왼쪽 위가 지금 캔버스에서 놓인 자리입니다. 화면이 보던 픽셀을 따라갈 때 씁니다.
    pub origin: Point,
    pub shapes: Vec<Shape>,
}

impl Scene {
    // 전체를 어둡게 하는 스포트라이트를 먼저, 나머지는 쌓인 순서대로 돌려줍니다.
    pub fn ordered(&self) -> impl Iterator<Item = &Shape> {
        let first = |shape: &&Shape| shape.tool == "Spotlight";
        self.shapes
            .iter()
            .filter(first)
            .chain(self.shapes.iter().filter(move |shape| !first(shape)))
    }

    // 편집 중인 항목을 뺀 나머지를 확정될 합성 순서에 따라 아래와 위로 나눕니다.
    pub fn around(&self, index: Option<usize>, active: &Shape) -> (Vec<&Shape>, Vec<&Shape>) {
        let rank = |index: usize, shape: &Shape| (shape.tool != "Spotlight", index);
        let position = rank(index.unwrap_or(usize::MAX), active);
        let mut items: Vec<_> = self
            .shapes
            .iter()
            .enumerate()
            .map(|(index, shape)| (rank(index, shape), shape))
            .filter(|(rank, _)| *rank != position)
            .collect();
        items.sort_by_key(|(rank, _)| *rank);
        let above = items.partition_point(|(rank, _)| *rank < position);
        let mut below: Vec<_> = items.into_iter().map(|(_, shape)| shape).collect();
        let above = below.split_off(above);
        (below, above)
    }
}

// 가리기·확대 도구가 아래 그림에서 미리 만든 픽셀과 그릴 위치입니다.
pub(super) struct Patch {
    bitmap: Bitmap,
    from: Rect,
    to: Rect,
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

    // 아래에 그려진 그림을 읽어 결과를 만드는 도구인지 확인합니다.
    pub fn samples(&self) -> bool {
        !self.rasterized
            && matches!(
                self.tool.as_str(),
                "Blur" | "Pixelate" | "SmartEraser" | "Magnify"
            )
    }

    // 읽거나 바꾸는 픽셀이 모두 들어가는 정수 경계를 구합니다.
    pub fn extent(&self, canvas: Rect) -> Rect {
        let rect = self.bounds();
        outward(
            if self.rasterized || matches!(self.tool.as_str(), "Image" | "Raster") {
                rotate_bounds(rect, self.rotation)
            } else if self.samples() {
                // 회전한 도구도 회전 전 위치의 픽셀을 읽으므로 두 범위를 함께 포함합니다.
                rect.union(rotate_bounds(rect, self.rotation))
            } else {
                match self.tool.as_str() {
                    "Spotlight" => canvas,
                    // 말풍선 꼬리는 본문 아래로 11픽셀 나옵니다.
                    "SpeechBalloon" => rotate_bounds(rect.inflate(12.), self.rotation),
                    _ => self.visual(),
                }
            },
        )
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

    // 실제 글리프 측정으로 텍스트는 글에 딱 맞추고 말풍선은 폭을 두고 모자란 높이만 늘립니다.
    pub fn fit_text(&mut self, graphics: &Graphics) -> HostResult<()> {
        if self.tool == "SpeechBalloon" {
            let rect = self.bounds();
            let style = self.text_style(Some((rect.width() - 16.).max(1.)));
            let size = graphics.measure_text(&self.text, &style)?;
            let bottom = rect.bottom.max(rect.top + size.height().ceil() + 10.);
            self.from = Point::new(rect.left, rect.top);
            self.to = Point::new(rect.right, bottom);
            return Ok(());
        }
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
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let canvas = scene.base.bounds();
    compose(graphics, &scene.base, canvas, scene.ordered(), cancel)?.into_bitmap()
}

// 캔버스의 정수 영역만 주어진 순서로 합성합니다. 걸치는 가리기 도구의 범위는 모두 포함해야 합니다.
pub(super) fn compose<'a>(
    graphics: &Arc<Graphics>,
    base: &Bitmap,
    region: Rect,
    items: impl IntoIterator<Item = &'a Shape>,
    cancel: &Cancellation,
) -> HostResult<Surface> {
    let canvas = base.bounds();
    let (width, height) = (region.width() as u32, region.height() as u32);
    let mut surface = Surface::bgra(graphics.clone(), width, height, None)?;
    let origin = Point::new(-region.left, -region.top);
    surface.image(base, region, region.offset(origin.x, origin.y), 255)?;
    for item in items {
        if item.extent(canvas).intersect(region).empty() {
            continue;
        }
        cancel.check()?;
        let patch = sample(&surface, region, canvas, item, cancel)?;
        surface.transform(
            origin,
            Point::default(),
            0.,
            Point::new(1., 1.),
            |surface| draw(surface, canvas, item, patch.as_ref()),
        )?;
    }
    Ok(surface)
}

// 바뀐 영역에 걸치는 가리기 도구의 범위까지 넓혀 다시 합성할 영역을 정합니다.
pub(super) fn reach(items: &[&Shape], mut area: Rect, canvas: Rect) -> Rect {
    loop {
        let before = area;
        for item in items.iter().filter(|item| item.samples()) {
            let extent = item.extent(canvas);
            if !extent.intersect(area).empty() {
                area = area.union(extent);
            }
        }
        if area == before {
            return area.intersect(canvas);
        }
    }
}

// 지금까지 합성한 그림에서 모자이크·흐림·스마트 지우개·돋보기의 결과를 만듭니다.
pub(super) fn sample(
    surface: &Surface,
    region: Rect,
    canvas: Rect,
    shape: &Shape,
    cancel: &Cancellation,
) -> HostResult<Option<Patch>> {
    let rect = shape.bounds();
    if !shape.samples() || rect.width() < 1. || rect.height() < 1. {
        return Ok(None);
    }
    let area = outward(rect).intersect(canvas).intersect(region);
    if area.empty() {
        return Ok(None);
    }
    let below = surface.part(area.offset(-region.left, -region.top))?;
    let bitmap = match shape.tool.as_str() {
        "Magnify" => {
            let scale = number(&shape.options, "Magnify.scale", 2.).max(1.) as f32;
            let center = rect.center();
            let source = Rect::new(
                center.x - rect.width() / scale / 2.,
                center.y - rect.height() / scale / 2.,
                center.x + rect.width() / scale / 2.,
                center.y + rect.height() / scale / 2.,
            )
            .intersect(canvas);
            return Ok(Some(Patch {
                bitmap: below,
                from: source.offset(-area.left, -area.top),
                to: rect,
            }));
        }
        "SmartEraser" => eraser(&below, below.bounds(), cancel)?,
        "Blur" => filter(
            &below,
            1,
            1,
            number(&shape.options, "Blur.strength", 10.) / 2.,
            cancel,
        )?,
        _ => filter(
            &below,
            0,
            number(&shape.options, "Pixelate.blockSize", 12.) as u32,
            1.,
            cancel,
        )?,
    };
    Ok(Some(Patch {
        from: bitmap.bounds(),
        bitmap,
        to: area,
    }))
}

// 원래 도형이나 부분 지우기로 확정한 비트맵을 같은 순서와 좌표로 그립니다.
pub(super) fn draw(
    surface: &mut Surface,
    canvas: Rect,
    shape: &Shape,
    patch: Option<&Patch>,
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
                let b = canvas;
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
            // 아래 그림이 비치지 않도록 겹치지 않고 그 자리의 픽셀을 바꿉니다.
            "Magnify" | "Blur" | "Pixelate" | "SmartEraser" => patch.map_or(Ok(()), |patch| {
                surface.draw_sampled_image(&patch.bitmap, patch.from, patch.to, 255, 3, true)
            }),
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
        |surface| draw(surface, bitmap.bounds(), &shape, None),
    )?;
    cancel.check()?;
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

// 걸치는 픽셀이 모두 들어가도록 경계를 바깥쪽 정수로 넓힙니다.
pub(super) fn outward(rect: Rect) -> Rect {
    Rect::new(
        rect.left.floor(),
        rect.top.floor(),
        rect.right.ceil(),
        rect.bottom.ceil(),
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
    let area = outward(rect).intersect(bitmap.bounds());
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

// 모자이크·흐림은 색만 섞고 픽셀마다의 투명도는 원본 그대로 둡니다.
fn filter(
    bitmap: &Bitmap,
    kind: u32,
    block: u32,
    sigma: f64,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let mut colors = bitmap.bytes.as_ref().clone();
    if colors.chunks_exact(4).all(|pixel| pixel[3] == 255) {
        return mix(colors, bitmap, kind, block, sigma, cancel);
    }
    // 투명한 픽셀의 빈 색이 번지지 않도록 미리 곱한 색과 투명도를 같은 방법으로 섞어 나눕니다.
    let mut weights = zeroes(colors.len())?;
    for (color, weight) in colors.chunks_exact_mut(4).zip(weights.chunks_exact_mut(4)) {
        weight.copy_from_slice(&[color[3], color[3], color[3], 255]);
        color[3] = 255;
    }
    let colors = mix(colors, bitmap, kind, block, sigma, cancel)?;
    let weights = mix(weights, bitmap, kind, block, sigma, cancel)?;
    let mut output = bitmap.bytes.as_ref().clone();
    let mixed = colors
        .bytes
        .chunks_exact(4)
        .zip(weights.bytes.chunks_exact(4));
    for (pixel, (color, weight)) in output.chunks_exact_mut(4).zip(mixed) {
        let alpha = u32::from(pixel[3]);
        let weight = u32::from(weight[0]).max(1);
        for channel in 0..3 {
            let value = (u32::from(color[channel]) * alpha + weight / 2) / weight;
            pixel[channel] = value.min(alpha) as u8;
        }
    }
    Bitmap::new(bitmap.width, bitmap.height, output)
}

// 불투명하게 다루는 BGRA 픽셀에 기존 Rust 모자이크·흐림을 같은 요청 취소와 함께 적용합니다.
fn mix(
    mut work: Vec<u8>,
    bitmap: &Bitmap,
    kind: u32,
    block: u32,
    sigma: f64,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let pixels = bitmap.width as usize * bitmap.height as usize;
    // 엔진은 결과 버퍼에 있던 알파를 색에 곱하므로 불투명 값으로 채워 넘깁니다.
    let mut output = zeroes(pixels * 4)?;
    output.fill(255);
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
