use super::*;

// 원본 배경 비율 위에 무작위 배치의 연속 색 표본을 점으로 그립니다.
pub(super) fn pointillism(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let size = integer(args, "dot_size", 7).clamp(2, 24);
    let density = number(args, "density", 72.0).clamp(10.0, 100.0) / 100.0;
    let jitter = percent(args, "jitter", 65.0);
    let boost = percent(args, "color_boost", 20.0);
    let background = percent(args, "background_mix", 20.0);
    let seed = 2026;
    let mut surface = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    if background > 0.0 {
        surface.draw_blend_image(
            source,
            source.bounds(),
            source.bounds(),
            byte(background * 255.0),
            4,
            3,
        )?;
    }
    let magnitude = jitter * size as f32 * 0.6;
    for y in (0..source.height as i32).step_by(size as usize) {
        cancel.check()?;
        for x in (0..source.width as i32).step_by(size as usize) {
            let (cx, cy) = (x / size, y / size);
            if hash(cx, cy, seed) > density {
                continue;
            }
            let jx = (hash(cx, cy, seed ^ 111) * 2.0 - 1.0) * magnitude;
            let jy = (hash(cx, cy, seed ^ 257) * 2.0 - 1.0) * magnitude;
            let px = (x as f32 + size as f32 * 0.5 + jx).clamp(0.0, (source.width - 1) as f32);
            let py = (y as f32 + size as f32 * 0.5 + jy).clamp(0.0, (source.height - 1) as f32);
            let mut color = bilinear(source, px, py);
            if boost > 0.0 {
                let g = color[..3].iter().map(|&c| c as f32).sum::<f32>() / 3.0;
                for c in &mut color[..3] {
                    *c = byte(g + (*c as f32 - g) * (1.0 + boost));
                }
            }
            let r = (size as f32 * 0.36 * (0.6 + hash(cx, cy, seed ^ 509) * 0.9)).max(1.0);
            let paint = Style {
                stroke: 0,
                fill: Some(packed(color)),
                width: 0.0,
            };
            surface.ellipse(Rect::new(px - r, py - r, px + r, py + r), paint)?;
        }
    }
    surface.into_bitmap()
}

// 원본 행·열의 교대 방향대로 앤티앨리어싱 없는 삼각형 타일을 채웁니다.
pub(super) fn triangle(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let size = integer(args, "size", 24).max(8);
    let half = size as f32 * 0.5;
    let mut surface = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    let rows = (((source.height as i32 + size) as f32) / half).ceil() as i32;
    let cols = (source.width as i32 + size + size - 1) / size;
    for row in 0..rows {
        cancel.check()?;
        let y = row as f32 * half;
        for col in 0..cols {
            let x = (col * size) as f32;
            let (b, t) = if (row + col) % 2 == 0 {
                (y, y + half)
            } else {
                (y + half, y)
            };
            let points = [
                Point::new(x, b),
                Point::new(x + size as f32, b),
                Point::new(x + half, t),
            ];
            let px = ((points[0].x + points[1].x + points[2].x) / 3.0) as i32;
            let py = ((points[0].y + points[1].y + points[2].y) / 3.0) as i32;
            surface.draw_aliased_polygon(&points, packed(color_at(source, px, py)))?;
        }
    }
    surface.into_bitmap()
}

// 원본 회색 행렬과 사분면별 모듈레이트 색을 동일 Skia 합성으로 적용합니다.
pub(super) fn pop_art(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let matrix = [
        0.33, 0.33, 0.33, 0.0, 0.0, 0.33, 0.33, 0.33, 0.0, 0.0, 0.33, 0.33, 0.33, 0.0, 0.0, 0.0,
        0.0, 0.0, 1.0, 0.0,
    ];
    let gray = Surface::color_matrix(graphics, source, &matrix)?;
    let strength = percent(args, "strength", 60.0);
    let alpha = ((255.0 * strength) as u32) << 24;
    let shades = [
        argb(args, "color1", 0xffff3232),
        argb(args, "color2", 0xff32c832),
        argb(args, "color3", 0xff3232ff),
        argb(args, "color4", 0xffffc832),
    ];
    let (w, h) = (source.width as f32, source.height as f32);
    let (ox, oy) = ((source.width / 2) as f32, (source.height / 2) as f32);
    let cells = [
        Rect::new(0.0, 0.0, ox, oy),
        Rect::new(ox, 0.0, w, oy),
        Rect::new(0.0, oy, ox, h),
        Rect::new(ox, oy, w, h),
    ];
    let mut result = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    for (cell, shade) in cells.into_iter().zip(shades) {
        cancel.check()?;
        if cell.empty() {
            continue;
        }
        result.clip(cell, |canvas| -> HostResult<()> {
            canvas.draw_blend_image(&gray, gray.bounds(), cell, 255, 4, 3)?;
            let fill = (shade & 0x00ffffff) | alpha;
            canvas.draw_linear(
                cell,
                Point::new(cell.left, cell.top),
                Point::new(cell.right, cell.bottom),
                &[fill, fill],
                &[0.0, 1.0],
                13,
            )
        })?;
    }
    result.into_bitmap()
}

// 오버레이 모드의 원본 일몰 색 순서와 선택 수평선을 그립니다.
pub(super) fn sunset(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let strength = percent(args, "strength", 50.0);
    if strength <= 0.0 {
        return Ok(source.clone());
    }
    let alpha = ((200.0 * strength) as u32) << 24;
    let mut result = Surface::bgra(
        graphics.clone(),
        source.width,
        source.height,
        Some(&source.bytes),
    )?;
    result.draw_linear(
        source.bounds(),
        Point::default(),
        Point::new(0.0, source.height as f32),
        &[0x007800b4, 0x00dc1450, 0x00ff6400, 0x00ffc800].map(|value| value | alpha),
        &[0.0, 0.33, 0.66, 1.0],
        15,
    )?;
    if args["horizontal_lines"].as_bool().unwrap_or(true) {
        let opacity = ((60.0 * strength) as u32) << 24;
        for y in (0..source.height).step_by((source.height / 80).max(3) as usize) {
            cancel.check()?;
            result.draw_aliased_line(
                Point::new(0.0, y as f32),
                Point::new(source.width as f32, y as f32),
                opacity,
                1.0,
            )?;
        }
    }
    result.into_bitmap()
}

// 원본 알파를 색으로 입히고 포토 캔버스를 기존 그림자 확장값으로 늘립니다.
pub(super) fn shadow(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let size = integer(args, "size", 20).max(0);
    let dx = integer(args, "offset_x", 5);
    let dy = integer(args, "offset_y", 5);
    let expand = args["auto_resize"].as_bool().unwrap_or(true);
    let left = if expand { size + (-dx).max(0) } else { 0 };
    let right = if expand { size + dx.max(0) } else { 0 };
    let top = if expand { size + (-dy).max(0) } else { 0 };
    let bottom = if expand { size + dy.max(0) } else { 0 };
    let mut result = Surface::bgra(
        graphics.clone(),
        source.width + (left + right) as u32,
        source.height + (top + bottom) as u32,
        None,
    )?;
    let alpha = ((255.0 * percent(args, "opacity", 80.0)) as u32) << 24;
    let tint = (argb(args, "color", 0xff000000) & 0x00ffffff) | alpha;
    result.draw_color_blur(
        source,
        source
            .bounds()
            .offset((left + dx) as f32, (top + dy) as f32),
        tint,
        size as f32 / 2.0,
    )?;
    cancel.check()?;
    result.draw_blend_image(
        source,
        source.bounds(),
        source.bounds().offset(left as f32, top as f32),
        255,
        4,
        3,
    )?;
    result.into_bitmap()
}

// 샘플 범위가 균일하도록 Windows 난수의 불완전한 끝 구간을 제외합니다.
pub(super) fn random_inclusive(lo: i32, hi: i32) -> HostResult<i32> {
    use windows::Win32::Security::Cryptography::{
        BCRYPT_USE_SYSTEM_PREFERRED_RNG, BCryptGenRandom,
    };
    let span = (hi - lo + 1) as u32;
    let limit = u32::MAX - (u32::MAX % span);
    loop {
        let mut bytes = [0u8; 4];
        unsafe { BCryptGenRandom(None, &mut bytes, BCRYPT_USE_SYSTEM_PREFERRED_RNG) }
            .ok()
            .map_err(|e| e.to_string())?;
        let value = u32::from_le_bytes(bytes);
        if value < limit {
            return Ok(lo + (value % span) as i32);
        }
    }
}

// 매 호출마다 원본처럼 임의 높이의 수평 조각을 양방향으로 옮깁니다.
pub(super) fn slice(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let min = integer(args, "min_height", 10);
    let max = integer(args, "max_height", 100);
    let start = min.min(max).max(1);
    let end = min.max(max).max(start);
    let shift_a = integer(args, "min_shift", 0).abs();
    let shift_b = integer(args, "max_shift", 10).abs();
    let min_shift = shift_a.min(shift_b);
    let max_shift = shift_a.max(shift_b);
    let mut result = Surface::bgra(
        graphics.clone(),
        source.width + max_shift as u32 * 2,
        source.height,
        None,
    )?;
    let mut y = 0;
    while y < source.height as i32 {
        cancel.check()?;
        let len = random_inclusive(start, end)?.min(source.height as i32 - y);
        let shift = if random_inclusive(0, 1)? == 0 {
            random_inclusive(-max_shift, -min_shift)?
        } else {
            random_inclusive(min_shift, max_shift)?
        };
        let src = Rect::new(0.0, y as f32, source.width as f32, (y + len) as f32);
        result.draw_blend_image(
            source,
            src,
            src.offset((max_shift + shift) as f32, 0.0),
            255,
            4,
            3,
        )?;
        y += len;
    }
    result.into_bitmap()
}
