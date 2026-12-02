use super::*;

// macOS와 Windows 11 창의 크롬, 그림자, 제목, 조절 버튼을 실제 캔버스에 그립니다.
pub(super) fn desktop(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    mac: bool,
) -> HostResult<Bitmap> {
    let radius = integer(args, "corner_radius", if mac { 10 } else { 8 })
        .clamp(0, if mac { 30 } else { 16 }) as f32;
    let shadow = integer(args, "shadow_size", if mac { 20 } else { 16 }).clamp(0, 60);
    let padding = integer(args, "padding", 20).clamp(0, 100);
    let dark = check(args, "dark_mode");
    let title = args["title"].as_str().unwrap_or("");
    let margin = padding + shadow;
    let bar = if mac { 38 } else { 32 };
    let (w, h) = (source.width, source.height + bar);
    let mut canvas = Surface::bgra(
        graphics.clone(),
        w + margin as u32 * 2,
        h + margin as u32 * 2,
        None,
    )?;
    let x = margin as f32;
    let y = x;
    let frame = box_xy(x, y, w as f32, h as f32);
    let bar_bounds = box_xy(x, y, w as f32, bar as f32);
    let photo = box_xy(x, y + bar as f32, source.width as f32, source.height as f32);
    let (background, separator, border) = match (mac, dark) {
        (true, true) => (0xff38_3739, 0xff2d_2c2e, 0xb446_4646),
        (true, false) => (0xffe8_e8e8, 0xffd0_d0d0, 0xb4b4_b4b4),
        (false, true) => (0xff20_2020, 0xff32_3232, 0xa03c_3c3c),
        (false, false) => (0xfff3_f3f3, 0xffe5_e5e5, 0xa0c8_c8c8),
    };
    if shadow > 0 {
        let (color, factor) = if mac {
            (0x3c00_0000, 2.)
        } else {
            (0x2800_0000, 2.5)
        };
        canvas.draw_masked_rounded_rect(frame, radius, color, shadow as f32 / factor)?;
    }
    canvas.clip_rounded(frame, radius, |canvas| -> HostResult<()> {
        canvas.rectangle(bar_bounds, 0., fill(background))?;
        canvas.line(
            Point::new(x, bar_bounds.bottom),
            Point::new(frame.right, bar_bounds.bottom),
            stroke(separator, 1.),
        )?;
        if mac {
            mac_buttons(canvas, x, y + bar as f32 / 2.)?;
        } else {
            windows_buttons(
                canvas,
                frame.right,
                y,
                background,
                if dark { 0xffc8_c8c8 } else { 0xff5a_5a5a },
            )?;
        }
        if !title.trim().is_empty() {
            let color = if dark {
                0xffdc_dcdc
            } else if mac {
                0xff4a_4a4a
            } else {
                0xff32_3232
            };
            let size = if mac { 13. } else { 12. };
            let tx = if mac { frame.center().x } else { x + 12. };
            let family = if mac { "San Francisco" } else { "Segoe UI" };
            let align = if mac { Align::Center } else { Align::Left };
            canvas.baseline_text(
                Point::new(tx, y + bar as f32 / 2. + size / 3.),
                title,
                &font(family, size, color, align),
            )?;
        }
        canvas.draw_sampled_image(source, source.bounds(), photo, 255, 4, false)
    })??;
    canvas.rectangle(frame, radius, stroke(border, 1.))?;
    if !mac && !dark {
        let highlight = box_xy(x, y, w as f32, 2.);
        canvas.clip_rounded(frame, radius, |canvas| {
            canvas.draw_linear(
                highlight,
                Point::new(x, y),
                Point::new(x, y + 2.),
                &[0x50ff_ffff, 0x00ff_ffff],
                &[0., 1.],
                3,
            )
        })??;
    }
    canvas.into_bitmap()
}

// macOS의 빨강·노랑·초록 신호등을 기존 간격과 경계색으로 배치합니다.
fn mac_buttons(canvas: &mut Surface, x: f32, y: f32) -> HostResult<()> {
    for (index, color) in [0xffff_5f57u32, 0xffff_bd2e, 0xff27_c93f]
        .into_iter()
        .enumerate()
    {
        let bx = x + 20. + index as f32 * 20.;
        let area = box_xy(bx - 6., y - 6., 12., 12.);
        let [r, g, b, _] = rgba(color);
        let outline = packed([
            (r as f32 * 0.8) as u8,
            (g as f32 * 0.8) as u8,
            (b as f32 * 0.8) as u8,
            200,
        ]);
        canvas.ellipse(area, fill(color))?;
        canvas.ellipse(area, stroke(outline, 0.5))?;
    }
    Ok(())
}

// Windows 11의 최소화·최대화·닫기 아이콘을 오른쪽에 같은 버튼 크기로 그립니다.
fn windows_buttons(
    canvas: &mut Surface,
    right: f32,
    top: f32,
    background: u32,
    color: u32,
) -> HostResult<()> {
    for index in 0..3 {
        let x = right - (index + 1) as f32 * 46.;
        let (cx, cy) = (x + 23., top + 16.);
        canvas.rectangle(
            box_xy(x, top, 46., 32.),
            0.,
            fill(if index == 0 { 0xffc4_2b1c } else { background }),
        )?;
        match index {
            0 => {
                canvas.line(
                    Point::new(cx - 5., cy - 5.),
                    Point::new(cx + 5., cy + 5.),
                    stroke(0xffff_ffff, 1.),
                )?;
                canvas.line(
                    Point::new(cx + 5., cy - 5.),
                    Point::new(cx - 5., cy + 5.),
                    stroke(0xffff_ffff, 1.),
                )?;
            }
            1 => canvas.rectangle(box_xy(cx - 5., cy - 5., 10., 10.), 0., stroke(color, 1.))?,
            _ => canvas.line(
                Point::new(cx - 5., cy),
                Point::new(cx + 5., cy),
                stroke(color, 1.),
            )?,
        }
    }
    Ok(())
}

// 인화지의 회전 후 전체 경계, 캡션, 앞뒤 얇은 선과 흐린 그림자를 합성합니다.
pub(super) fn polaroid(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
) -> HostResult<Bitmap> {
    let border = integer(args, "border_size", 30).clamp(5, 100) as f32;
    let bottom = integer(args, "bottom_size", 80).clamp(20, 200) as f32;
    let shadow = integer(args, "shadow_size", 15).clamp(0, 60) as f32;
    let rotation = number(args, "rotation", 0.).clamp(-30., 30.);
    let color = argb(args, "frame_color", 0xfffa_f9f5);
    let caption = args["caption"].as_str().unwrap_or("");
    let sw = source.width as f32;
    let sh = source.height as f32;
    let w = sw + 2. * border;
    let h = sh + border + bottom;
    let (s, c) = rotation.abs().to_radians().sin_cos();
    let ow = (w * c + h * s).ceil().max(w) + shadow * 2. + 20.;
    let oh = (w * s + h * c).ceil().max(h) + shadow * 2. + 20.;
    let mut canvas = Surface::bgra(graphics.clone(), ow as u32, oh as u32, None)?;
    let frame = box_xy(0., 0., w, h);
    let photo = box_xy(border, border, sw, sh);
    canvas.transform(
        Point::new((ow - w) / 2., (oh - h) / 2.),
        frame.center(),
        rotation,
        Point::new(1., 1.),
        |canvas| -> HostResult<()> {
            if shadow > 0. {
                canvas.draw_masked_rect(frame, 0x3200_0000, 0., shadow / 2.)?;
            }
            canvas.rectangle(frame, 0., fill(color))?;
            canvas.rectangle(frame, 0., stroke(0xffc8_c6be, 1.))?;
            canvas.draw_sampled_image(source, source.bounds(), photo, 255, 4, false)?;
            canvas.rectangle(photo, 0., stroke(0x64b4_afa5, 1.))?;
            if !caption.trim().is_empty() {
                let size = (bottom * 0.3).max(12.);
                let baseline = Point::new(w / 2., sh + border + bottom / 2. + size / 3.);
                canvas.baseline_text(
                    baseline,
                    caption,
                    &font("Segoe Script", size, 0xff3c_3732, Align::Center),
                )?;
            }
            Ok(())
        },
    )?;
    canvas.into_bitmap()
}
