// ShareX.ImageEditor, Copyright (c) 2007–2026 ShareX Team.
// GPL-2.0-or-later 원본 효과를 Rust로 옮겼습니다. 원본 및 고지는 third_party/sharex-image-editor에 있습니다.
use crate::{
    image::skia::{Align, Bitmap, Graphics, Point, Rect, Style, Surface, TextStyle, size, zeroes},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::{
    collections::HashMap,
    path::{Path, PathBuf},
    sync::Arc,
};
use uuid::Uuid;

type Effect = fn(&Arc<Graphics>, &Bitmap, &Value, &Cancellation) -> HostResult<Bitmap>;

// 원본 카탈로그의 그림 효과 ID만 처리합니다.
pub fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    id: &str,
    values: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    let effect: Effect = match id {
        "draw_background" => background,
        "draw_background_image" => background_image,
        "draw_checkerboard" => checkerboard,
        "draw_image" => image,
        "draw_line" => line,
        "draw_shape" => shape,
        "draw_particles" => particles,
        "draw_text" => text,
        "text_watermark" => watermark,
        "gradient_overlay" => gradient,
        "confetti" => confetti,
        "snowflakes" => snowflakes,
        "fake_cursor" => cursor,
        "border" => border,
        "candy_cane_border" => candy,
        "fake_hair" => hair,
        _ => return None,
    };
    Some(
        cancel
            .check()
            .and_then(|()| effect(graphics, bitmap, values, cancel)),
    )
}

// 기존 JSON에서 정규화된 수치 매개변수를 읽습니다.
fn n(args: &Value, name: &str, fallback: f32) -> f32 {
    args[name]
        .as_f64()
        .filter(|v| v.is_finite())
        .map_or(fallback, |n| n as f32)
}

// 화면의 정수 선택과 좌표 값을 안전한 범위에서 읽습니다.
fn i(args: &Value, name: &str, fallback: i32) -> i32 {
    n(args, name, fallback as f32) as i32
}

// 선택 항목에서 명시된 불리언과 기본값을 구분합니다.
fn b(args: &Value, name: &str, fallback: bool) -> bool {
    args[name].as_bool().unwrap_or(fallback)
}

// 사용자 지정 짧은 문자열을 참조합니다.
fn s<'a>(args: &'a Value, name: &str, fallback: &'a str) -> &'a str {
    args[name].as_str().unwrap_or(fallback)
}

// 원본 카탈로그의 RGB 및 ARGB 색상 형식을 Skia 정수로 읽습니다.
fn color(args: &Value, name: &str, fallback: u32) -> u32 {
    if let Some(value) = args[name]
        .as_u64()
        .and_then(|value| u32::try_from(value).ok())
    {
        return value;
    }
    let text = s(args, name, "").trim_start_matches('#');
    match u32::from_str_radix(text, 16) {
        Ok(value) if text.len() == 8 => value,
        Ok(value) if text.len() == 6 => value | 0xff00_0000,
        _ => fallback,
    }
}

// 이미지 행과 도형에 공통으로 쓰는 단색 브러시를 만듭니다.
fn fill(color: u32) -> Style {
    Style {
        stroke: 0,
        width: 0.,
        fill: Some(color),
    }
}

// 곡선과 직선에 사용하는 Skia 윤곽 브러시를 만듭니다.
fn stroke(color: u32, width: f32) -> Style {
    Style {
        stroke: color,
        width,
        fill: None,
    }
}

// 원본 캔버스 크기를 재사용해 단색이나 사진을 뒤에 깔 수 있게 합니다.
fn surface(graphics: &Arc<Graphics>, bitmap: &Bitmap, preserve: bool) -> HostResult<Surface> {
    Surface::bgra(
        graphics.clone(),
        bitmap.width,
        bitmap.height,
        preserve.then_some(bitmap.bytes.as_slice()),
    )
}

// 지정 오프셋에 원본 스케일과 알파를 유지해 합성합니다.
fn blit(canvas: &mut Surface, bitmap: &Bitmap, origin: Point) -> HostResult<()> {
    canvas.image(
        bitmap,
        bitmap.bounds(),
        bitmap.bounds().offset(origin.x, origin.y),
        255,
    )
}

// 축마다 원본 아홉 위치와 안쪽 여백의 방향을 적용합니다.
fn placement(
    args: &Value,
    bitmap: &Bitmap,
    width: i32,
    height: i32,
    default: i32,
    offset: [i32; 2],
) -> Rect {
    let place = i(args, "placement", default).clamp(0, 8);
    let x = i(args, "offset_x", offset[0]);
    let y = i(args, "offset_y", offset[1]);
    let right = bitmap.width as i32 - width;
    let bottom = bitmap.height as i32 - height;
    let x = match place % 3 {
        1 => (right as f32 / 2.).round_ties_even() as i32,
        2 => right - x,
        _ => x,
    };
    let y = match place / 3 {
        1 => (bottom as f32 / 2.).round_ties_even() as i32,
        2 => bottom - y,
        _ => y,
    };
    Rect::new(x as f32, y as f32, (x + width) as f32, (y + height) as f32)
}

// 범위를 벗어난 효과를 숨기는 원본 옵션을 검사합니다.
fn hidden(bitmap: &Bitmap, args: &Value, rect: Rect) -> bool {
    b(args, "auto_hide", false) && bitmap.bounds().intersect(rect) != rect
}

// 선택한 단색은 투명 픽셀 뒤에 합성합니다.
fn background(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    _: &Cancellation,
) -> HostResult<Bitmap> {
    let mut canvas = surface(g, source, false)?;
    canvas.clear(color(args, "color", 0xff00_0000));
    blit(&mut canvas, source, Point::default())?;
    canvas.into_bitmap()
}

// 바둑판의 두 색을 타일 크기로 교차시키고 원본을 그 위에 그립니다.
fn checkerboard(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let tile = i(args, "size", 10).max(1) as usize;
    let first = premul(color(args, "color", 0xffd3_d3d3));
    let second = premul(color(args, "color2", 0xffff_ffff));
    let mut pixels = zeroes(size(source.width, source.height)?)?;
    for (y, row) in pixels
        .chunks_exact_mut(source.width as usize * 4)
        .enumerate()
    {
        cancel.check()?;
        for (x, pixel) in row.chunks_exact_mut(4).enumerate() {
            pixel.copy_from_slice(if (x / tile + y / tile).is_multiple_of(2) {
                &first
            } else {
                &second
            });
        }
    }
    let mut canvas = Surface::bgra(g.clone(), source.width, source.height, Some(&pixels))?;
    blit(&mut canvas, source, Point::default())?;
    canvas.into_bitmap()
}

// Skia의 premul BGRA 저장 형태에 맞춰 색상 정수 하나를 펼칩니다.
fn premul(color: u32) -> [u8; 4] {
    let [blue, green, red, alpha] = color.to_le_bytes();
    let scale = |value| ((u32::from(value) * u32::from(alpha) + 127) / 255) as u8;
    [scale(blue), scale(green), scale(red), alpha]
}

// 지정된 두 픽셀 좌표 사이에 원본의 둥근 선을 그립니다.
fn line(g: &Arc<Graphics>, source: &Bitmap, args: &Value, _: &Cancellation) -> HostResult<Bitmap> {
    let mut canvas = surface(g, source, true)?;
    canvas.line(
        Point::new(n(args, "start_x", 0.), n(args, "start_y", 0.)),
        Point::new(n(args, "end_x", 200.), n(args, "end_y", 0.)),
        stroke(color(args, "color", 0xffff_ffff), n(args, "thickness", 4.)),
    )?;
    canvas.into_bitmap()
}

// 사각형·둥근 사각형·타원과 두 다각형을 배치합니다.
fn shape(g: &Arc<Graphics>, source: &Bitmap, args: &Value, _: &Cancellation) -> HostResult<Bitmap> {
    let dim = |name, full| {
        let value = i(args, name, 100);
        if value == -1 { full } else { value }
    };
    let rect = placement(
        args,
        source,
        dim("size_width", source.width as i32),
        dim("size_height", source.height as i32),
        0,
        [0, 0],
    );
    if rect.empty() {
        return Ok(source.clone());
    }
    let mut canvas = surface(g, source, true)?;
    let style = fill(color(args, "color", 0xffff_ffff));
    let center = rect.center();
    match i(args, "shape", 0) {
        1 => canvas.rectangle(rect, (rect.width().min(rect.height()) * 0.2).max(1.), style)?,
        2 => canvas.ellipse(rect, style)?,
        3 => canvas.polyline(
            &[
                Point::new(center.x, rect.top),
                Point::new(rect.right, rect.bottom),
                Point::new(rect.left, rect.bottom),
            ],
            true,
            style,
        )?,
        4 => canvas.polyline(
            &[
                Point::new(center.x, rect.top),
                Point::new(rect.right, center.y),
                Point::new(center.x, rect.bottom),
                Point::new(rect.left, center.y),
            ],
            true,
            style,
        )?,
        _ => canvas.rectangle(rect, 0., style)?,
    }
    canvas.into_bitmap()
}

// 원본 각도와 대각선을 이용해 Skia 오버레이 그라데이션을 합성합니다.
fn gradient(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    _: &Cancellation,
) -> HostResult<Bitmap> {
    let opacity = (n(args, "opacity", 50.) / 100.).clamp(0., 1.);
    if opacity == 0. {
        return Ok(source.clone());
    }
    let center = source.bounds().center();
    let (sin, cos) = n(args, "angle", 0.).to_radians().sin_cos();
    let diagonal = center.x.hypot(center.y);
    let start = Point::new(center.x - cos * diagonal, center.y - sin * diagonal);
    let end = Point::new(center.x + cos * diagonal, center.y + sin * diagonal);
    let scale =
        |color: u32| (color & 0xff_ffff) | ((((color >> 24) as f32 * opacity) as u32) << 24);
    let colors = [
        scale(color(args, "color1", 0xffff_0080)),
        scale(color(args, "color2", 0xff00_80ff)),
    ];
    let mut canvas = surface(g, source, true)?;
    canvas.draw_linear_overlay(source.bounds(), start, end, colors)?;
    canvas.into_bitmap()
}

// Windows의 일반 경로 환경 변수만 해당 파일 또는 워터마크 값에 확장합니다.
fn variables(input: &str) -> String {
    let mut result = String::new();
    let mut rest = input;
    while let Some((prefix, suffix)) = rest.split_once('%') {
        result.push_str(prefix);
        if let Some((name, tail)) = suffix.split_once('%')
            && !name.is_empty()
            && name.len() <= 256
            && !name.contains(['=', '\0'])
            && let Ok(value) = std::env::var(name)
        {
            result.push_str(&value);
            rest = tail;
        } else {
            result.push('%');
            rest = suffix;
        }
    }
    result.push_str(rest);
    result
}

// 존재하는 사용자의 로컬 이미지에 대해서만 네이티브 디코더를 엽니다.
fn asset(
    g: &Arc<Graphics>,
    args: &Value,
    key: &str,
    cancel: &Cancellation,
) -> HostResult<Option<Bitmap>> {
    let value = variables(s(args, key, "").trim());
    let path = Path::new(&value);
    if !path.is_file() {
        return Ok(None);
    }
    match g.read(path, cancel) {
        Ok(image) => Ok(Some(image)),
        Err(_) => {
            cancel.check()?;
            Ok(None)
        }
    }
}

// 한 반복 텍스처를 선택한 사각형에만 칠합니다.
fn tile(
    canvas: &mut Surface,
    bitmap: &Bitmap,
    rect: Rect,
    origin: Point,
    alpha: u8,
    sampling: u8,
    copy: bool,
) -> HostResult<()> {
    canvas.draw_tiled_image(bitmap, rect, origin, alpha, sampling, copy)
}

// 사진을 반복하거나 가득 채우고 투명 원본을 앞에 합성합니다.
fn background_image(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let Some(photo) = asset(g, args, "image_file_path", cancel)? else {
        return Ok(source.clone());
    };
    let mut canvas = surface(g, source, false)?;
    let center = b(args, "center", true);
    let position = |width: i32, height: i32| {
        if center {
            Point::new(
                ((source.width as i32 - width) / 2) as f32,
                ((source.height as i32 - height) / 2) as f32,
            )
        } else {
            Point::default()
        }
    };
    if b(args, "tile", false) {
        let p = position(photo.width as i32, photo.height as i32);
        let origin = Point::new(p.x % photo.width as f32, p.y % photo.height as f32);
        tile(&mut canvas, &photo, source.bounds(), origin, 255, 0, false)?;
    } else {
        let aspect = photo.width as f32 / photo.height as f32;
        let mut width = source.width as i32;
        let mut height = (width as f32 / aspect) as i32;
        if height < source.height as i32 {
            height = source.height as i32;
            width = (height as f32 * aspect) as i32;
        }
        let p = position(width, height);
        let rect = Rect::new(p.x, p.y, p.x + width as f32, p.y + height as f32);
        canvas.draw_sampled_image(&photo, photo.bounds(), rect, 255, 0, false)?;
    }
    blit(&mut canvas, source, Point::default())?;
    canvas.into_bitmap()
}

// 회전·뒤집기 순서를 원본 워터마크 옵션과 동일한 정수 픽셀 변환으로 적용합니다.
fn rotate(source: Bitmap, mode: i32, cancel: &Cancellation) -> HostResult<Bitmap> {
    if mode == 0 {
        return Ok(source);
    }
    let angle = match mode {
        1 | 5 | 7 => 1,
        2 => 2,
        3 => 3,
        _ => 0,
    };
    let flip_x = matches!(mode, 4 | 5);
    let flip_y = matches!(mode, 6 | 7);
    let (width, height) = if angle % 2 != 0 {
        (source.height, source.width)
    } else {
        (source.width, source.height)
    };
    let mut pixels = zeroes(size(width, height)?)?;
    for y in 0..source.height {
        cancel.check()?;
        for x in 0..source.width {
            let (mut nx, mut ny) = match angle {
                1 => (source.height - 1 - y, x),
                2 => (source.width - 1 - x, source.height - 1 - y),
                3 => (y, source.width - 1 - x),
                _ => (x, y),
            };
            if flip_x {
                nx = width - 1 - nx;
            }
            if flip_y {
                ny = height - 1 - ny;
            }
            let from = ((y * source.width + x) * 4) as usize;
            let to = ((ny * width + nx) * 4) as usize;
            pixels[to..to + 4].copy_from_slice(&source.bytes[from..from + 4]);
        }
    }
    Bitmap::new(width, height, pixels)
}

// 워터마크의 절대·사진 비례·캔버스 비례 크기를 같은 반올림으로 적용합니다.
fn image_dimensions(
    image: &Bitmap,
    source: &Bitmap,
    mode: i32,
    mut width: i32,
    mut height: i32,
) -> (i32, i32) {
    let percent = |value: i32, reference: u32| {
        (value as f32 / 100. * reference as f32).round_ties_even() as i32
    };
    match mode {
        1 => {
            if width == -1 {
                width = source.width as i32;
            }
            if height == -1 {
                height = source.height as i32;
            }
        }
        2 => {
            width = percent(width, image.width);
            height = percent(height, image.height);
        }
        3 => {
            width = percent(width, source.width);
            height = percent(height, source.height);
        }
        _ => return (image.width as i32, image.height as i32),
    }
    if width == 0 {
        width = (height as f32 / image.height as f32 * image.width as f32).round_ties_even() as i32;
    } else if height == 0 {
        height = (width as f32 / image.width as f32 * image.height as f32).round_ties_even() as i32;
    }
    (width, height)
}

// 사용자 파일에서 이미지 워터마크를 읽고 위치·보간·투명도 옵션으로 합성합니다.
fn image(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let opacity = i(args, "opacity", 100);
    let mode = i(args, "size_mode", 0);
    let requested_width = i(args, "size_width", 0);
    let requested_height = i(args, "size_height", 0);
    if opacity < 1 || (mode != 0 && requested_width <= 0 && requested_height <= 0) {
        return Ok(source.clone());
    }
    let Some(photo) = asset(g, args, "image_location", cancel)? else {
        return Ok(source.clone());
    };
    let photo = rotate(photo, i(args, "rotate_flip", 0), cancel)?;
    let (width, height) = image_dimensions(&photo, source, mode, requested_width, requested_height);
    if width <= 0 || height <= 0 {
        return Ok(source.clone());
    }
    let rect = placement(args, source, width, height, 0, [0, 0]);
    if hidden(source, args, rect) {
        return Ok(source.clone());
    }
    let alpha = (255. * opacity.clamp(0, 100) as f32 / 100.).round_ties_even() as u8;
    let sampling = i(args, "interpolation_mode", 0).clamp(0, 4) as u8;
    let copy = i(args, "compositing_mode", 0) == 1;
    let mut canvas = surface(g, source, true)?;
    if b(args, "tile", false) {
        tile(
            &mut canvas,
            &photo,
            rect,
            Point::new(rect.left, rect.top),
            alpha,
            sampling,
            copy,
        )?;
    } else {
        canvas.draw_sampled_image(&photo, photo.bounds(), rect, alpha, sampling, copy)?;
    }
    canvas.into_bitmap()
}

// 난수 장식 효과의 독립 작업마다 가벼운 시드를 사용합니다.
struct Random(u64);
impl Random {
    // 기존 uuid의 Windows 난수 시드로 장식 배치를 서로 독립시킵니다.
    fn new() -> Self {
        Self((Uuid::new_v4().as_u128() as u64) | 1)
    }

    // 장식 배치의 단위 난수만 계산합니다.
    fn unit(&mut self) -> f32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 >> 40) as f32 / 16_777_216.
    }

    // 원본 가변 치수의 [최소, 최대) 또는 고정값을 구합니다.
    fn int(&mut self, min: i32, max: i32) -> i32 {
        min.min(max) + (self.unit() * min.abs_diff(max) as f32) as i32
    }

    // 조각의 회전·크기에서 교차된 범위도 처리합니다.
    fn float(&mut self, min: f32, max: f32) -> f32 {
        min.min(max) + self.unit() * (max - min).abs()
    }
}

// 점이나 원형 도형의 중심점을 둘러싼 실제 바운드를 만듭니다.
fn circle(center: Point, radius: f32) -> Rect {
    Rect::new(
        center.x - radius,
        center.y - radius,
        center.x + radius,
        center.y + radius,
    )
}

// 선택한 폴더의 PNG·JPEG를 원래 크기 또는 임의 배율·각도로 배치합니다.
fn particles(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let location = variables(s(args, "image_folder", "").trim());
    if !Path::new(&location).is_dir() {
        return Ok(source.clone());
    }
    let mut files = Vec::<PathBuf>::new();
    for entry in std::fs::read_dir(location).map_err(crate::paths::io_error)? {
        cancel.check()?;
        let path = entry.map_err(crate::paths::io_error)?.path();
        let extension = path
            .extension()
            .and_then(std::ffi::OsStr::to_str)
            .unwrap_or("");
        if ["jpg", "jpeg", "png"]
            .iter()
            .any(|kind| extension.eq_ignore_ascii_case(kind))
            && path.is_file()
        {
            files.push(path);
        }
    }
    if files.is_empty() {
        return Ok(source.clone());
    }
    let background = b(args, "background", false);
    let mut canvas = surface(g, source, !background)?;
    let mut random = Random::new();
    let mut cache = HashMap::<usize, Bitmap>::new();
    let mut cached_bytes = 0usize;
    let mut used = Vec::<Rect>::new();
    for _ in 0..i(args, "image_count", 1).clamp(1, 1000) {
        cancel.check()?;
        let index = (random.unit() * files.len() as f32) as usize;
        let index = index.min(files.len() - 1);
        let bitmap = if let Some(bitmap) = cache.get(&index) {
            bitmap.clone()
        } else {
            let Ok(bitmap) = g.read(&files[index], cancel) else {
                cancel.check()?;
                continue;
            };
            if cached_bytes + bitmap.bytes.len() > 64 * 1024 * 1024 {
                cache.clear();
                cached_bytes = 0;
            }
            if bitmap.bytes.len() <= 64 * 1024 * 1024 {
                cached_bytes += bitmap.bytes.len();
                cache.insert(index, bitmap.clone());
            }
            bitmap
        };
        let mut width = bitmap.width as i32;
        let mut height = bitmap.height as i32;
        if b(args, "random_size", false) {
            let size = random.int(
                i(args, "random_size_min", 64),
                i(args, "random_size_max", 128),
            );
            let ratio = size as f64 / width.max(height) as f64;
            width = (width as f64 * ratio).round_ties_even() as i32;
            height = (height as f64 * ratio).round_ties_even() as i32;
        }
        if width < 1 || height < 1 {
            continue;
        }
        let edge = b(args, "edge_overlap", false);
        let (min_x, max_x) = if edge {
            (1 - width, source.width as i32 - 1)
        } else {
            (0, source.width as i32 - width - 1)
        };
        let (min_y, max_y) = if edge {
            (1 - height, source.height as i32 - 1)
        } else {
            (0, source.height as i32 - height - 1)
        };
        let mut position = None;
        let no_overlap = b(args, "no_overlap", false);
        let padding = n(args, "no_overlap_offset", 0.);
        for _ in 0..1000 {
            cancel.check()?;
            let x = random.int(min_x, max_x) as f32;
            let y = random.int(min_y, max_y) as f32;
            let rect = Rect::new(x, y, x + width as f32, y + height as f32);
            if no_overlap
                && used
                    .iter()
                    .any(|past| !past.intersect(rect.inflate(padding)).empty())
            {
                continue;
            }
            position = Some(rect);
            break;
        }
        let Some(rect) = position else {
            continue;
        };
        used.push(rect);
        let opacity = if b(args, "random_opacity", false) {
            random.int(
                i(args, "random_opacity_min", 0),
                i(args, "random_opacity_max", 100),
            )
        } else {
            100
        };
        let alpha = (opacity.clamp(0, 100) as f32 * 2.55).round_ties_even() as u8;
        let angle = if b(args, "random_angle", false) {
            random.int(
                i(args, "random_angle_min", 0),
                i(args, "random_angle_max", 360),
            ) as f32
        } else {
            0.
        };
        canvas.transform(
            Point::default(),
            rect.center(),
            angle,
            Point::new(1., 1.),
            |canvas| canvas.draw_sampled_image(&bitmap, bitmap.bounds(), rect, alpha, 0, false),
        )?;
    }
    if background {
        blit(&mut canvas, source, Point::default())?;
    }
    canvas.into_bitmap()
}

// 원본 세 모양의 색종이를 회전해 임의 위치에 합성합니다.
fn confetti(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let count = i(args, "count", 150).clamp(0, 1000);
    let alpha = (n(args, "opacity", 90.).clamp(0., 100.) * 2.55) as u32;
    if count == 0 || alpha == 0 {
        return Ok(source.clone());
    }
    let min = i(args, "min_size", 4).min(i(args, "max_size", 12)).max(2);
    let max = i(args, "max_size", 12).clamp(min, 10000);
    let colors = [
        0xff38_60, 0xffa5_00, 0xffd7_00, 0x00c8_53, 0x00b0_ff, 0x9c27_b0, 0xff40_81, 0x00e6_76,
        0xffea_00, 0x1de9_b6,
    ];
    let background = b(args, "background", false);
    let mut canvas = surface(g, source, !background)?;
    let mut random = Random::new();
    for _ in 0..count {
        cancel.check()?;
        let p = Point::new(
            random.int(0, source.width as i32) as f32,
            random.int(0, source.height as i32) as f32,
        );
        let width = random.int(min, max + 1) as f32;
        let height = random.int(min, max + 1) as f32;
        let angle = random.int(0, 360) as f32;
        let style = fill((alpha << 24) | colors[random.int(0, colors.len() as i32) as usize]);
        canvas.transform(
            p,
            Point::default(),
            angle,
            Point::new(1., 1.),
            |canvas| match random.int(0, 3) {
                0 => canvas.rectangle(
                    Rect::new(-width / 2., -height / 2., width / 2., height / 2.),
                    0.,
                    style,
                ),
                1 => canvas.ellipse(Rect::new(0., 0., width / 2., height / 2.), style),
                _ => canvas.polyline(
                    &[
                        Point::new(0., -height / 2.),
                        Point::new(width / 2., height / 2.),
                        Point::new(-width / 2., height / 2.),
                    ],
                    true,
                    style,
                ),
            },
        )?;
    }
    if background {
        blit(&mut canvas, source, Point::default())?;
    }
    canvas.into_bitmap()
}

// 원본의 여섯 가지와 작은 분기·광채를 각각 스키아로 그립니다.
fn snowflakes(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let opacity = (n(args, "opacity", 85.) / 100.).clamp(0., 1.);
    let count = i(args, "count", 80).clamp(0, 1000);
    if count == 0 || opacity == 0. {
        return Ok(source.clone());
    }
    let background = b(args, "background", false);
    let mut canvas = surface(g, source, !background)?;
    let mut random = Random::new();
    let max = i(args, "max_size", 14).max(2);
    let min = i(args, "min_size", 3).clamp(2, max);
    for _ in 0..count {
        cancel.check()?;
        let p = Point::new(
            random.int(0, source.width as i32) as f32,
            random.int(0, source.height as i32) as f32,
        );
        let size = random.int(min, max + 1) as f32;
        let alpha = (255. * opacity * random.float(0.5, 1.)) as u32;
        let angle = if b(args, "random_angle", true) {
            random.float(0., 360.)
        } else {
            0.
        };
        canvas.transform(p, Point::default(), angle, Point::new(1., 1.), |canvas| {
            let center = Point::default();
            canvas.draw_blurred_circle(
                center,
                size * 0.6,
                (((alpha as f32 * 0.3) as u32) << 24) | 0xc8_dcff,
                size * 0.4,
            )?;
            let brush = stroke((alpha << 24) | 0xf0_f8ff, (size * 0.1).max(1.));
            for branch in 0..6 {
                let direction = branch as f32 * std::f32::consts::FRAC_PI_3;
                let (sin, cos) = direction.sin_cos();
                let half = size / 2.;
                canvas.line(center, Point::new(cos * half, sin * half), brush)?;
                if size >= 6. {
                    let mid = Point::new(cos * half * 0.55, sin * half * 0.55);
                    for side in [-1., 1.] {
                        let (sin_side, cos_side) =
                            (direction + side * std::f32::consts::FRAC_PI_3).sin_cos();
                        canvas.line(
                            mid,
                            Point::new(
                                mid.x + cos_side * half * 0.35,
                                mid.y + sin_side * half * 0.35,
                            ),
                            brush,
                        )?;
                    }
                }
            }
            canvas.ellipse(
                circle(center, (size * 0.08).max(1.)),
                fill((alpha << 24) | 0xff_ffff),
            )
        })?;
    }
    if background {
        blit(&mut canvas, source, Point::default())?;
    }
    canvas.into_bitmap()
}

// 포인터 다각형을 지정한 색·배율·방향으로 원본 위에 그립니다.
fn cursor(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    const POINTS: &[(f32, f32)] = &[
        (0., 0.),
        (0., 20.4),
        (5.7, 15.6),
        (9.6, 23.4),
        (12.6, 22.2),
        (8.7, 14.4),
        (15.3, 14.4),
    ];
    let mut canvas = surface(g, source, true)?;
    let mut random = Random::new();
    for _ in 0..i(args, "count", 1).clamp(1, 200) {
        cancel.check()?;
        let scale = if b(args, "random_size", false) {
            random.float(
                n(args, "random_size_min", 0.5),
                n(args, "random_size_max", 2.),
            )
        } else {
            n(args, "scale", 1.)
        };
        let scale = scale.clamp(0.5, 5.);
        let width = 15.3 * scale;
        let height = 23.4 * scale;
        let x = random.int(0, (source.width as i32 - width as i32).max(1)) as f32;
        let y = random.int(0, (source.height as i32 - height as i32).max(1)) as f32;
        let angle = if b(args, "random_angle", false) {
            let left = i(args, "random_angle_min", 0);
            let right = i(args, "random_angle_max", 360);
            random.int(left.min(right), left.max(right) + 1) as f32
        } else {
            0.
        };
        let points: Vec<_> = POINTS
            .iter()
            .map(|&(x, y)| Point::new(x * scale, y * scale))
            .collect();
        canvas.transform(
            Point::new(x, y),
            Point::new(width / 2., height / 2.),
            angle,
            Point::new(1., 1.),
            |canvas| {
                canvas.polyline(
                    &points,
                    true,
                    stroke(color(args, "border_color", 0xff00_0000), 1.5 * scale),
                )?;
                canvas.polyline(&points, true, fill(color(args, "fill_color", 0xffff_ffff)))
            },
        )?;
    }
    canvas.into_bitmap()
}

// SKPaint의 안쪽·바깥쪽 테두리와 원본 획 간격을 합성합니다.
fn border(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    _: &Cancellation,
) -> HostResult<Bitmap> {
    let size = i(args, "size", 5).max(0) as u32;
    if size == 0 {
        return Ok(source.clone());
    }
    let outside = i(args, "type", 0) == 0;
    let offset = if outside { size } else { 0 };
    let width = source.width + offset * 2;
    let height = source.height + offset * 2;
    let mut canvas = Surface::bgra(g.clone(), width, height, None)?;
    blit(
        &mut canvas,
        source,
        Point::new(offset as f32, offset as f32),
    )?;
    let thickness = size as f32;
    let half = thickness / 2.;
    let brush = color(args, "color", 0xff00_0000);
    let rect = Rect::new(half, half, width as f32 - half, height as f32 - half);
    let segments = match i(args, "dash_style", 0) {
        1 => vec![thickness * 3., thickness],
        2 => vec![thickness, thickness],
        3 => vec![thickness * 3., thickness, thickness, thickness],
        _ => Vec::new(),
    };
    if segments.is_empty() {
        canvas.rectangle(rect, 0., stroke(brush, thickness))?;
    } else {
        canvas.draw_dashed_rectangle(rect, brush, thickness, &segments)?;
    }
    canvas.into_bitmap()
}

// 원본 사탕 테두리의 안쪽 둘레 위치, 광택과 둥근 모서리를 계산합니다.
fn candy(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let thickness = i(args, "border_width", 10).clamp(1, 500) as u32;
    let stripe = n(args, "stripe_width", 12.).clamp(1., 200.);
    let gloss = n(args, "gloss", 50.).clamp(0., 100.) / 100.;
    let width = source.width + thickness * 2;
    let height = source.height + thickness * 2;
    let mut bytes = zeroes(size(width, height)?)?;
    let radius = if b(args, "rounded_corners", true) {
        thickness as f32 * 0.4
    } else {
        0.
    };
    let first = color(args, "color_a", 0xffdc_1414).to_le_bytes();
    let second = color(args, "color_b", 0xffff_ffff).to_le_bytes();
    let inner_a = thickness as f32;
    let inner_x = (thickness + source.width - 1) as f32;
    let inner_y = (thickness + source.height - 1) as f32;
    let src_w = source.width as f32;
    let src_h = source.height as f32;
    for (y, row) in bytes.chunks_exact_mut(width as usize * 4).enumerate() {
        cancel.check()?;
        let y = y as f32;
        let cy = y.clamp(inner_a, inner_y);
        for (x, pixel) in row.chunks_exact_mut(4).enumerate() {
            let x = x as f32;
            let cx = x.clamp(inner_a, inner_x);
            if x == cx && y == cy {
                continue;
            }
            if radius > 0. {
                let rx = x.clamp(radius, width as f32 - 1. - radius);
                let ry = y.clamp(radius, height as f32 - 1. - radius);
                if x != rx && y != ry && (x - rx).hypot(y - ry) > radius {
                    continue;
                }
            }
            let cross = ((x - cx).hypot(y - cy) / thickness as f32).clamp(0., 1.);
            let along = if cy == inner_a && cx > inner_a {
                cx - inner_a
            } else if cx == inner_x && cy > inner_a {
                src_w + cy - inner_a
            } else if cy == inner_y && cx < inner_x {
                src_w + src_h + inner_x - cx
            } else if cx == inner_a && cy < inner_y {
                src_w * 2. + src_h + inner_y - cy
            } else if cx == inner_x && cy == inner_a {
                src_w
            } else if cx == inner_x && cy == inner_y {
                src_w + src_h
            } else if cx == inner_a && cy == inner_y {
                src_w * 2. + src_h
            } else {
                0.
            };
            let t = (((along + cross * thickness as f32) / stripe * std::f32::consts::TAU).sin()
                + 1.)
                * 0.5;
            let t = if t < 0.5 {
                smooth(0.15, 0.45, t)
            } else {
                1. - smooth(0.55, 0.85, 1. - t)
            };
            let center = (cross - 0.5) * 2.;
            let highlight = (-3. * center * center).exp();
            let gain = if gloss > 0.001 {
                1. - 0.15 * (1. - highlight) + highlight * 0.25 * gloss
            } else {
                1.
            };
            for ch in 0..3 {
                let channel = (first[ch] as f32 * (1. - t) + second[ch] as f32 * t) * gain;
                pixel[ch] = channel.clamp(0., 255.).round_ties_even() as u8;
            }
            pixel[3] = 255;
        }
    }
    let mut canvas = Surface::bgra(g.clone(), width, height, Some(&bytes))?;
    blit(&mut canvas, source, Point::new(inner_a, inner_a))?;
    canvas.into_bitmap()
}

// 절차적 테두리 원본의 삼차 평활 보간을 적용합니다.
fn smooth(min: f32, max: f32, value: f32) -> f32 {
    let value = ((value - min) / (max - min)).clamp(0., 1.);
    value * value * (3. - 2. * value)
}

// 원본의 임의 길이·두께·굽은 선과 작은 하이라이트를 그립니다.
fn hair(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let count = i(args, "count", 1).clamp(0, 1000);
    if count == 0 {
        return Ok(source.clone());
    }
    let length = n(args, "length", 180.).clamp(5., 2000.);
    let thickness = n(args, "thickness", 1.).clamp(0.2, 20.);
    let curl = n(args, "curliness", 30.).clamp(0., 100.) * 0.0035;
    let [blue, green, red, _] = color(args, "hair_color", 0xdc14_0f0a).to_le_bytes();
    let mut canvas = surface(g, source, true)?;
    let mut random = Random::new();
    for _ in 0..count {
        cancel.check()?;
        let mut p = Point::new(
            random.unit() * source.width as f32,
            random.unit() * source.height as f32,
        );
        let mut angle = random.unit() * std::f32::consts::TAU;
        let v = 1. + (random.unit() - 0.5) * 0.3;
        let channel = |color: u8| (color as f32 * v).clamp(0., 255.).round_ties_even() as u8;
        let (r, g, b) = (channel(red), channel(green), channel(blue));
        let a = (180. + random.unit() * 75.).round_ties_even() as u8;
        let width = thickness * random.float(0.6, 1.4);
        let length = length * random.float(0.5, 1.2);
        let segments = ((length / 6.) as usize).max(8);
        let step = length / segments as f32;
        let mut points = Vec::with_capacity(segments + 1);
        points.push(p);
        for _ in 0..segments {
            angle += random.float(-curl, curl);
            let (sin, cos) = angle.sin_cos();
            p = Point::new(p.x + cos * step, p.y + sin * step);
            points.push(p);
        }
        canvas.polyline(
            &points,
            false,
            stroke(u32::from_le_bytes([b, g, r, a]), width),
        )?;
        if width > 0.8 {
            let sheen = u32::from_le_bytes([
                b.saturating_add(40),
                g.saturating_add(50),
                r.saturating_add(60),
                a / 4,
            ]);
            canvas.transform(
                Point::new(0.3, -0.3),
                Point::default(),
                0.,
                Point::new(1., 1.),
                |canvas| canvas.polyline(&points, false, stroke(sheen, width * 0.3)),
            )?;
        }
    }
    canvas.into_bitmap()
}

// 기존 텍스트와 워터마크가 같은 한글 조판·폰트 설정을 사용합니다.
fn text_style(args: &Value, name: &str, size: f32, default_color: u32) -> TextStyle {
    TextStyle {
        font: s(args, "font_family", "Arial").into(),
        size: n(args, "font_size", size),
        color: color(args, name, default_color),
        wrap: None,
        align: Align::Left,
        bold: b(args, "bold", false),
    }
}

// 회전된 실제 외곽으로 배치하고 글자 방향·그림자·윤곽선을 같은 글리프로 그립니다.
fn text(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let value = s(args, "text", "Text");
    let style = text_style(args, "color", 36., 0xffeb_ebeb);
    if value.trim().is_empty() || style.size < 1. {
        return Ok(source.clone());
    }
    let italic = b(args, "italic", false);
    let angle = n(args, "angle", 0.);
    let bounds = g.measure_rotated_ink(value, &style, italic, angle)?;
    if bounds.empty() {
        return Ok(source.clone());
    }
    let rect = placement(
        args,
        source,
        bounds.width().ceil() as i32 + 1,
        bounds.height().ceil() as i32 + 1,
        0,
        [0, 0],
    );
    if hidden(source, args, rect) {
        return Ok(source.clone());
    }
    let mut canvas = surface(g, source, true)?;
    let at = Point::new(rect.left - bounds.left, rect.top - bounds.top);
    let outline = if b(args, "outline", false) {
        n(args, "outline_size", 5.).max(0.)
    } else {
        0.
    };
    if b(args, "shadow", false) {
        let shadow = TextStyle {
            color: color(args, "shadow_color", 0x7d00_0000),
            ..style.clone()
        };
        let offset = Point::new(
            at.x + n(args, "shadow_offset_x", 0.),
            at.y + n(args, "shadow_offset_y", 5.),
        );
        cancel.check()?;
        canvas.transform(
            offset,
            Point::default(),
            angle,
            Point::new(1., 1.),
            |canvas| canvas.text_effect(Point::default(), value, &shadow, italic, outline),
        )?;
    }
    cancel.check()?;
    canvas.transform(
        at,
        Point::default(),
        angle,
        Point::new(1., 1.),
        |canvas| -> HostResult<()> {
            if outline > 0. {
                let outline_style = TextStyle {
                    color: color(args, "outline_color", 0xffeb_0000),
                    ..style.clone()
                };
                canvas.text_effect(Point::default(), value, &outline_style, italic, outline)?;
            }
            canvas.text_effect(Point::default(), value, &style, italic, 0.)?;
            Ok(())
        },
    )?;
    canvas.into_bitmap()
}

// 기존 토큰이 날짜와 작성 환경의 표시값으로 확장됩니다.
fn watermark_text(value: &str, source: &Bitmap) -> String {
    use windows::{
        Win32::{
            Foundation::SYSTEMTIME,
            Globalization::{ENUM_DATE_FORMATS_FLAGS, GetDateFormatEx},
            System::SystemInformation::GetLocalTime,
        },
        core::{PCWSTR, w},
    };
    // 현재 Windows 표시 지역의 날짜 이름과 불변 로캘 이름을 가져옵니다.
    fn date_name(date: &SYSTEMTIME, pattern: PCWSTR, locale: PCWSTR) -> String {
        let mut utf16 = [0u16; 128];
        let length = unsafe {
            GetDateFormatEx(
                locale,
                ENUM_DATE_FORMATS_FLAGS(0),
                Some(date),
                pattern,
                Some(&mut utf16),
                PCWSTR::null(),
            )
        };
        if length <= 1 {
            String::new()
        } else {
            String::from_utf16_lossy(&utf16[..length as usize - 1])
        }
    }
    let now = unsafe { GetLocalTime() };
    let mut result = variables(value);
    let twelve = result.to_ascii_lowercase().contains("%pm");
    let hour = if twelve {
        (now.wHour + 11) % 12 + 1
    } else {
        now.wHour
    };
    let unix = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map_or(0, |value| value.as_secs());
    let parts = [
        ("%width", source.width.to_string()),
        ("%height", source.height.to_string()),
        ("%unix", unix.to_string()),
        ("%mon2", date_name(&now, w!("MMMM"), w!("en-US"))),
        ("%mon", date_name(&now, w!("MMMM"), PCWSTR::null())),
        ("%yy", format!("{:02}", now.wYear % 100)),
        ("%y", now.wYear.to_string()),
        ("%mo", format!("{:02}", now.wMonth)),
        ("%mi", format!("{:02}", now.wMinute)),
        ("%ms", format!("{:03}", now.wMilliseconds)),
        (
            "%pm",
            if now.wHour >= 12 {
                "PM".into()
            } else {
                "AM".into()
            },
        ),
        ("%w2", date_name(&now, w!("dddd"), w!("en-US"))),
        ("%w", date_name(&now, w!("dddd"), PCWSTR::null())),
        ("%d", format!("{:02}", now.wDay)),
        ("%h", format!("{hour:02}")),
        ("%s", format!("{:02}", now.wSecond)),
        ("%un", std::env::var("USERNAME").unwrap_or_default()),
        ("%uln", std::env::var("USERDOMAIN").unwrap_or_default()),
        ("%cn", std::env::var("COMPUTERNAME").unwrap_or_default()),
        ("%n", "\r\n".into()),
    ];
    for (token, value) in parts {
        result = replace_token(&result, token, &value);
    }
    result
}

// 토큰은 .NET과 같이 대소문자와 관계없이 찾아 해당 부분만 바꿉니다.
fn replace_token(text: &str, token: &str, value: &str) -> String {
    let lower = text.to_ascii_lowercase();
    let mut result = String::new();
    let mut offset = 0;
    for (at, _) in lower.match_indices(token) {
        result.push_str(&text[offset..at]);
        result.push_str(value);
        offset = at + token.len();
    }
    result.push_str(&text[offset..]);
    result
}

// 가변 토큰·안쪽 여백·배경·테두리·그림자를 갖는 원본 워터마크를 그립니다.
fn watermark(
    g: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let value = watermark_text(s(args, "text", "Text watermark"), source);
    let style = text_style(args, "text_color", 15., 0xffeb_ebeb);
    if value.trim().is_empty() || style.size < 1. {
        return Ok(source.clone());
    }
    let italic = b(args, "italic", false);
    let text_bounds = g.measure_effect(&value, &style, italic)?;
    let padding = |key| n(args, key, 5.).max(0.);
    let left = padding("padding_left");
    let top = padding("padding_top");
    let width = (text_bounds.width() + left + padding("padding_right")).ceil() as i32;
    let height = (text_bounds.height() + top + padding("padding_bottom")).ceil() as i32;
    if width <= 0 || height <= 0 {
        return Ok(source.clone());
    }
    let rect = placement(args, source, width, height, 8, [5, 5]);
    if hidden(source, args, rect) {
        return Ok(source.clone());
    }
    let mut canvas = surface(g, source, true)?;
    let radius = n(args, "corner_radius", 4.).clamp(0., rect.width().min(rect.height()) / 2.);
    if b(args, "draw_background", true) {
        canvas.rectangle(
            rect,
            radius,
            fill(color(args, "background_color", 0xff2a_2f38)),
        )?;
    }
    if b(args, "draw_border", true) {
        canvas.rectangle(
            rect,
            radius,
            stroke(
                color(args, "border_color", 0xff00_0000),
                n(args, "border_size", 1.).max(1.),
            ),
        )?;
    }
    let at = Point::new(rect.left + left, rect.top + top);
    if b(args, "draw_text_shadow", false) {
        let shadow = TextStyle {
            color: color(args, "text_shadow_color", 0xff00_0000),
            ..style.clone()
        };
        let offset = Point::new(
            at.x + n(args, "text_shadow_offset_x", -1.),
            at.y + n(args, "text_shadow_offset_y", -1.),
        );
        canvas.text_effect(offset, &value, &shadow, italic, 0.)?;
    }
    cancel.check()?;
    canvas.text_effect(at, &value, &style, italic, 0.)?;
    canvas.into_bitmap()
}
