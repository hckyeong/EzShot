use super::*;

// 원래 두 겹 광채와 선택한 내부 튜브를 배경 및 사진 위에 합성합니다.
pub(super) fn neon(graphics: &Arc<Graphics>, source: &Bitmap, args: &Value) -> HostResult<Bitmap> {
    let frame = Frame::new(source, integer(args, "border_size", 50).clamp(10, 200));
    let strength = number(args, "glow_intensity", 75.).clamp(10., 100.) / 100.;
    let tube = number(args, "tube_width", 4.).clamp(1., 20.);
    let neon = argb(args, "neon_color", 0xff00_ffc8);
    let bg = argb(args, "bg_color", 0xff0a_0a12);
    let mut canvas = frame.surface(graphics)?;
    canvas.clear(bg);
    frame.photo(&mut canvas, source)?;
    let b = frame.border as f32;
    let area = frame.bounds().inflate(-b * 0.5);
    let sigma = b * 0.35 * strength;
    for (width, opacity, blur) in [(5., 120., 1.), (3., 180., 0.35)] {
        canvas.draw_masked_rect(
            area,
            alpha(neon, (opacity * strength) as u8),
            tube * width,
            sigma * blur,
        )?;
    }
    canvas.rectangle(
        area,
        0.,
        stroke(alpha(0xffff_ffff, (220. * strength) as u8), tube),
    )?;
    canvas.rectangle(
        area,
        0.,
        stroke(alpha(neon, (240. * strength) as u8), tube * 1.4),
    )?;
    if check(args, "double_tube") {
        let inner = frame.bounds().inflate(-b * 0.78);
        canvas.draw_masked_rect(
            inner,
            alpha(neon, (100. * strength) as u8),
            tube * 2.5,
            sigma * 0.25,
        )?;
        canvas.rectangle(
            inner,
            0.,
            stroke(alpha(neon, (200. * strength) as u8), tube * 0.8),
        )?;
    }
    canvas.into_bitmap()
}

// 장식 액자의 평행 테두리, 다이아몬드, 모서리 삼차 곡선과 그림자를 재현합니다.
pub(super) fn ornate(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
) -> HostResult<Bitmap> {
    let frame = Frame::new(source, integer(args, "border_size", 48).clamp(10, 200));
    let width = number(args, "line_thickness", 2.).clamp(0.5, 6.);
    let fill_color = argb(args, "frame_color", 0xfff5_f0dc);
    let ornament = argb(args, "ornament_color", 0xffa0_823c);
    let mut canvas = frame.surface(graphics)?;
    let inner = frame.inner();
    let bounds = frame.bounds();
    let b = frame.border as f32;
    if check(args, "shadow") {
        canvas.draw_masked_rect(inner.offset(3., 4.), 0x2800_0000, 0., b * 0.18)?;
    }
    if check(args, "fill_background") {
        canvas.rectangle(bounds, 0., fill(fill_color))?;
    }
    frame.photo(&mut canvas, source)?;
    let p = Point::new(b, b);
    canvas.draw_linear(
        inner,
        p,
        Point::new(b + b * 0.15, b + b * 0.15),
        &[0x2d00_0000, 0],
        &[0., 1.],
        3,
    )?;
    let inset = b * 0.30;
    for (distance, weight) in [
        (width * 0.5, width),
        (inset, width),
        (b * 0.70, width),
        (b * 0.50, width * 0.5),
    ] {
        canvas.rectangle(bounds.inflate(-distance), 0., stroke(ornament, weight))?;
    }
    let (w, h) = (bounds.right, bounds.bottom);
    let size = (b * 0.35).min(18.);
    for (x, y) in [
        (inset, inset),
        (w - inset, inset),
        (inset, h - inset),
        (w - inset, h - inset),
    ] {
        emblem(&mut canvas, Point::new(x, y), size, ornament)?;
    }
    for (x, y) in [
        (w * 0.5, inset),
        (w * 0.5, h - inset),
        (inset, h * 0.5),
        (w - inset, h * 0.5),
    ] {
        emblem(&mut canvas, Point::new(x, y), size * 0.65, ornament)?;
    }
    let edge = width * 0.5;
    for (x, y, sx, sy) in [
        (edge, edge, 1., 1.),
        (w - edge, edge, -1., 1.),
        (edge, h - edge, 1., -1.),
        (w - edge, h - edge, -1., -1.),
    ] {
        scroll(
            &mut canvas,
            Point::new(x, y),
            Point::new(sx, sy),
            b * 0.40,
            ornament,
            width * 0.9,
        )?;
    }
    canvas.into_bitmap()
}

// 다이아몬드와 중앙 점에 원래 채움색을 적용합니다.
fn emblem(canvas: &mut Surface, p: Point, size: f32, color: u32) -> HostResult<()> {
    let dx = size * 0.55;
    canvas.polyline(
        &[
            Point::new(p.x, p.y - size),
            Point::new(p.x + dx, p.y),
            Point::new(p.x, p.y + size),
            Point::new(p.x - dx, p.y),
        ],
        true,
        fill(color),
    )?;
    canvas.draw_blend_circle(p, size * 0.18, color, 3)
}

// 모서리의 좌우 대칭 두 팔을 원본 제어점의 삼차 곡선으로 그립니다.
fn scroll(
    canvas: &mut Surface,
    p: Point,
    sign: Point,
    size: f32,
    color: u32,
    width: f32,
) -> HostResult<()> {
    let at = |x: f32, y: f32| Point::new(p.x + x * sign.x * size, p.y + y * sign.y * size);
    let horizontal = [
        [at(0.4, 0.), at(0.7, 0.2), at(0.8, 0.5)],
        [at(0.85, 0.7), at(0.65, 0.85), at(0.45, 0.75)],
    ];
    let vertical = [
        [at(0., 0.4), at(0.2, 0.7), at(0.5, 0.8)],
        [at(0.7, 0.85), at(0.85, 0.65), at(0.75, 0.45)],
    ];
    canvas.stroke_cubic(p, &horizontal, color, width)?;
    canvas.stroke_cubic(p, &vertical, color, width)
}

struct Glass {
    panel_width: f32,
    lead: f32,
    brightness: f32,
    glow: bool,
}

// 유리 패널과 납선, 패널마다 다른 광채·그라디언트를 기존 재단 영역에 배치합니다.
pub(super) fn stained_glass(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let frame = Frame::new(source, integer(args, "border_size", 60).clamp(20, 300));
    let optics = Glass {
        panel_width: number(args, "panel_width", 40.).clamp(10., 120.),
        lead: number(args, "lead_thickness", 3.5).clamp(1., 12.),
        brightness: number(args, "glass_brightness", 75.).clamp(30., 100.),
        glow: check(args, "glow"),
    };
    let mut canvas = frame.surface(graphics)?;
    let b = frame.border as f32;
    let (w, h, sh) = (
        frame.width as f32,
        frame.height as f32,
        frame.source_height as f32,
    );
    let lead = 0xff0e_0a08;
    let bands = [
        (box_xy(0., 0., w, b), true, 0x1a),
        (box_xy(0., h - b, w, b), true, 0x2b),
        (box_xy(0., b, b, sh), false, 0x3c),
        (box_xy(w - b, b, b, sh), false, 0x4d),
    ];
    for (area, _, _) in bands {
        canvas.aliased_rect(area, lead, 0.)?;
    }
    for (area, horizontal, seed) in bands {
        glass_side(&mut canvas, area, horizontal, seed, &optics, cancel)?;
    }
    frame.photo(&mut canvas, source)?;
    if check(args, "inner_line") {
        canvas.aliased_rect(frame.inner(), lead, optics.lead * 1.5)?;
    }
    canvas.into_bitmap()
}

// 각 가장자리에서 패널의 너비와 보석색을 원래 독립 시드로 선택합니다.
fn glass_side(
    canvas: &mut Surface,
    area: Rect,
    horizontal: bool,
    seed: i32,
    g: &Glass,
    cancel: &Cancellation,
) -> HostResult<()> {
    const JEWELS: [f32; 9] = [0., 30., 60., 120., 180., 210., 270., 300., 340.];
    let (along, cross) = if horizontal {
        (area.width(), area.height())
    } else {
        (area.height(), area.width())
    };
    let rows = (cross / g.panel_width).max(1.);
    let depth = cross / rows;
    let mut panel = 0i32;
    let half = g.lead * 0.5;
    canvas.clip(area, |canvas| -> HostResult<()> {
        for row in 0..rows.ceil() as u32 {
            let start = row as f32 * depth;
            let mut x = 0.;
            while x < along {
                cancel.check()?;
                let next =
                    (x + g.panel_width * (0.65 + hash(panel, seed, seed ^ 0x7f) * 0.75)).min(along);
                let hue = JEWELS[(hash(panel ^ (panel * 7), seed ^ 0x33, seed)
                    * JEWELS.len() as f32) as usize
                    % JEWELS.len()];
                let sat = 70. + hash(panel, seed ^ 0x55, seed) * 30.;
                let rect = if horizontal {
                    Rect::new(
                        area.left + x + half,
                        area.top + start + half,
                        area.left + next - half,
                        area.top + start + depth - half,
                    )
                } else {
                    Rect::new(
                        area.left + start + half,
                        area.top + x + half,
                        area.left + start + depth - half,
                        area.top + next - half,
                    )
                };
                if rect.width() > 1. && rect.height() > 1. {
                    glass_panel(canvas, rect, hsv(hue, sat, g.brightness), g)?;
                }
                panel += 1;
                x = next;
            }
        }
        Ok(())
    })
}

// 납 테두리 안의 유리 광채, 안쪽 선형색, 반경 하이라이트를 더합니다.
fn glass_panel(
    canvas: &mut Surface,
    rect: Rect,
    [r, g, b, _]: Rgba,
    optics: &Glass,
) -> HostResult<()> {
    let base = packed([r, g, b, 60]);
    if optics.glow {
        canvas.draw_masked_rect(rect, base, 0., optics.lead * 1.8)?;
    }
    let light = packed([
        r.saturating_add(63),
        g.saturating_add(63),
        b.saturating_add(63),
        245,
    ]);
    let dark = packed([
        r.saturating_sub(38),
        g.saturating_sub(38),
        b.saturating_sub(38),
        235,
    ]);
    canvas.draw_linear(
        rect,
        Point::new(rect.left, rect.top),
        Point::new(rect.right, rect.bottom),
        &[light, dark],
        &[0., 1.],
        3,
    )?;
    let center = Point::new(
        rect.left + rect.width() * 0.2,
        rect.top + rect.height() * 0.2,
    );
    canvas.draw_radial(
        rect,
        center,
        rect.width().min(rect.height()) * 0.4,
        &[0x5aff_ffff, 0],
        &[0., 1.],
        3,
    )
}

// 안쪽 지그재그 경로로 원본 사진을 자르고 같은 경로에 장식선을 그립니다.
pub(super) fn zigzag(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
) -> HostResult<Bitmap> {
    let frame = Frame::new(source, integer(args, "border_size", 36).clamp(8, 200));
    let teeth_height = number(args, "teeth_height", 40.).clamp(5., 80.);
    let teeth_width = number(args, "teeth_width", 24.).clamp(4., 80.);
    let area = frame.inner();
    let corners = [
        Point::new(area.left, area.top),
        Point::new(area.right, area.top),
        Point::new(area.right, area.bottom),
        Point::new(area.left, area.bottom),
    ];
    let mut path = vec![corners[0]];
    for index in 0..4 {
        tooth_edge(
            &mut path,
            corners[index],
            corners[(index + 1) % 4],
            teeth_height,
            teeth_width,
        );
    }
    let mut canvas = frame.surface(graphics)?;
    canvas.clear(argb(args, "frame_color", 0xff28_2832));
    canvas.clip_polygon_antialiased(&path, |canvas| frame.photo(canvas, source))??;
    if check(args, "accent_stripe") {
        canvas.polyline(
            &path,
            true,
            stroke(
                argb(args, "accent_color", 0xffdc_b43c),
                (frame.border as f32 * 0.1).max(2.),
            ),
        )?;
    }
    canvas.into_bitmap()
}

// 시계 방향 가장자리에서 마지막 짧은 구간도 원래 톱니 중점 규칙으로 처리합니다.
fn tooth_edge(path: &mut Vec<Point>, start: Point, end: Point, height: f32, width: f32) {
    let length = start.distance(end);
    let dir = Point::new((end.x - start.x) / length, (end.y - start.y) / length);
    let at = |along: f32, depth: f32| {
        Point::new(
            start.x + dir.x * along - dir.y * depth,
            start.y + dir.y * along + dir.x * depth,
        )
    };
    let mut current = 0.;
    while current < length {
        let next = (current + width).min(length);
        if current + width * 0.5 < length {
            path.push(at(current + width * 0.5, height));
        }
        path.push(at(next, 0.));
        current = next;
    }
}

// 풀과 흙의 고정 블록, 들쭉날쭉한 첫 줄, 원본 사진과 겹치는 깊이를 적용합니다.
pub(super) fn grass(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let block = integer(args, "block_size", 16).clamp(4, 64);
    let grass_rows = integer(args, "grass_rows", 2).clamp(1, 8);
    let dirt_rows = integer(args, "dirt_rows", 4).clamp(1, 16);
    let rows = grass_rows + dirt_rows;
    let band = rows * block;
    let overlap = integer(args, "overlap", 1).clamp(0, 8) * block;
    let top = check(args, "top_edge");
    let new_height = source.height as i32 + band - overlap;
    if new_height < 1 {
        return Err("풀 테두리 적용 후 이미지 높이가 올바르지 않습니다.".into());
    }
    let grass = rgba(argb(args, "grass_color", 0xff59_b030));
    let dirt = rgba(argb(args, "dirt_color", 0xff86_6043));
    let mut canvas = Surface::bgra(graphics.clone(), source.width, new_height as u32, None)?;
    let image_y = if top { band - overlap } else { 0 };
    canvas.draw_sampled_image(
        source,
        source.bounds(),
        source.bounds().offset(0., image_y as f32),
        255,
        4,
        false,
    )?;
    let w = source.width as i32;
    let cols = (w + block - 1) / block;
    let border_y = source.height as i32 - overlap;
    for col in 0..cols {
        cancel.check()?;
        let x = col * block;
        let width = (w - x).min(block) as f32;
        for row in 0..rows {
            let from_top = if top { rows - 1 - row } else { row };
            if from_top == 0 && hash(col, 0, 42) > 0.5 {
                continue;
            }
            let y = if top {
                band - (row + 1) * block
            } else {
                border_y + row * block
            };
            let v = hash(col, row, 137);
            let [r, g, b] = if from_top < grass_rows {
                let red = (v * 20. - 10.) as i32;
                let green = (v * 30. - 15.) as i32;
                [
                    grass[0] as i32 + red,
                    grass[1] as i32 + green,
                    grass[2] as i32 + red,
                ]
            } else {
                let variation = (v * 24. - 12.) as i32;
                [
                    dirt[0] as i32 + variation,
                    dirt[1] as i32 + variation,
                    dirt[2] as i32 + variation + 4,
                ]
            }
            .map(|c| c.clamp(0, 255) as u8);
            canvas.aliased_rect(
                box_xy(x as f32, y as f32, width, block as f32),
                packed([r, g, b, 255]),
                0.,
            )?;
            if hash(col, row + 100, 271) > 0.6 {
                let speck = (block / 4).max(1) as f32;
                let range = block as f32 - speck;
                let pos = Point::new(
                    x as f32 + hash(col, row, 311) * range,
                    y as f32 + hash(col, row, 419) * range,
                );
                let color = packed([
                    r.saturating_sub(25),
                    g.saturating_sub(20),
                    b.saturating_sub(20),
                    255,
                ]);
                canvas.aliased_rect(box_xy(pos.x, pos.y, speck, speck), color, 0.)?;
            }
        }
    }
    canvas.into_bitmap()
}
