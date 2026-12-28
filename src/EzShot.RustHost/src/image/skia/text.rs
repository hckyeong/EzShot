use super::{
    Graphics, Point, Rect, Surface,
    ffi::{FontMetrics, Handle, Ptr, RunBuffer},
    zeroes,
};
use crate::protocol::HostResult;
use std::{
    collections::BTreeSet,
    ffi::{CStr, CString},
    ptr::{null, null_mut},
    sync::Arc,
};

#[derive(Clone, Copy, Default)]
pub(crate) enum Align {
    #[default]
    Left,
    Center,
    Right,
}

#[derive(Clone)]
pub(crate) struct TextStyle {
    pub font: String,
    pub size: f32,
    pub color: u32,
    pub wrap: Option<f32>,
    pub align: Align,
    pub bold: bool,
}

pub(super) struct FontBytes {
    file: Vec<u8>,
    index: u32,
}

struct Font {
    skia: Handle,
    hb: Handle,
    _face: Handle,
    _blob: Handle,
    _source: Arc<FontBytes>,
    ascent: f32,
    descent: f32,
    height: f32,
}

struct Glyph {
    id: u16,
    offset: Point,
    cluster: usize,
    advance: f32,
}
struct Run {
    font: usize,
    glyphs: Vec<Glyph>,
    width: f32,
}
struct Line {
    runs: Vec<Run>,
    width: f32,
}
struct Layout {
    fonts: Vec<Font>,
    lines: Vec<Line>,
    width: f32,
    height: f32,
    baseline: f32,
    step: f32,
}

impl Graphics {
    // 텍스트 도구에서 고를 수 있도록 설치된 글꼴 이름을 Windows 표시 언어로 읽습니다.
    pub(crate) fn families(&self) -> HostResult<Vec<String>> {
        let s = &self.sk;
        let manager = Handle::new(
            unsafe { (s.sk_fontmgr_ref_default)() },
            s.sk_fontmgr_unref,
            "시스템 글꼴 관리자",
        )?;
        let mut names = BTreeSet::new();
        for index in 0..unsafe { (s.sk_fontmgr_count_families)(manager.ptr) } {
            let name = Handle::new(
                unsafe { (s.sk_string_new_empty)() },
                s.sk_string_destructor,
                "글꼴 이름",
            )?;
            let text = unsafe {
                (s.sk_fontmgr_get_family_name)(manager.ptr, index, name.ptr);
                (s.sk_string_get_c_str)(name.ptr)
            };
            if !text.is_null() {
                names.insert(
                    unsafe { CStr::from_ptr(text) }
                        .to_string_lossy()
                        .into_owned(),
                );
            }
        }
        names.remove("");
        Ok(names.into_iter().collect())
    }
}

struct FontSet<'a> {
    graphics: &'a Graphics,
    style: &'a TextStyle,
    italic: bool,
    manager: Handle,
    native_style: Handle,
    fonts: Vec<Font>,
}

impl FontSet<'_> {
    // 설치된 글꼴을 Skia에서 찾으며 없는 글꼴은 시스템 문자별 대체 글꼴에 맡깁니다.
    fn new<'a>(
        graphics: &'a Graphics,
        style: &'a TextStyle,
        italic: bool,
    ) -> HostResult<FontSet<'a>> {
        if !style.size.is_finite()
            || !(1. ..=1024.).contains(&style.size)
            || style
                .wrap
                .is_some_and(|value| !value.is_finite() || value <= 0. || value > 65536.)
        {
            return Err("텍스트 크기 또는 줄 폭이 올바르지 않습니다.".into());
        }
        let s = &graphics.sk;
        let manager = Handle::new(
            unsafe { (s.sk_fontmgr_ref_default)() },
            s.sk_fontmgr_unref,
            "시스템 글꼴 관리자",
        )?;
        let native_style = Handle::new(
            unsafe {
                (s.sk_fontstyle_new)(if style.bold { 700 } else { 400 }, 5, i32::from(italic))
            },
            s.sk_fontstyle_delete,
            "글꼴 스타일",
        )?;
        let family = CString::new(style.font.as_str())
            .map_err(|_| "글꼴 이름에 널 문자를 넣을 수 없습니다.")?;
        let mut face = unsafe {
            (s.sk_fontmgr_match_family_style)(manager.ptr, family.as_ptr(), native_style.ptr)
        };
        if face.is_null() {
            face = unsafe {
                (s.sk_fontmgr_match_family_style)(
                    manager.ptr,
                    c"Segoe UI".as_ptr(),
                    native_style.ptr,
                )
            };
        }
        if face.is_null() {
            face = unsafe {
                (s.sk_fontmgr_match_family_style_character)(
                    manager.ptr,
                    null(),
                    native_style.ptr,
                    null(),
                    0,
                    'A' as i32,
                )
            };
        }
        let face = Handle::new(face, s.sk_typeface_unref, "시스템 글꼴")?;
        let font = font(graphics, face.ptr, style, italic)?;
        Ok(FontSet {
            graphics,
            style,
            italic,
            manager,
            native_style,
            fonts: vec![font],
        })
    }

    // 문자 모양이 실제로 있는 대체 글꼴만 해당 연결 구간에 선택합니다.
    fn covering(&mut self, character: char) -> HostResult<usize> {
        if let Some(index) = self.fonts.iter().position(|font| unsafe {
            (self.graphics.sk.sk_font_unichar_to_glyph)(font.skia.ptr, character as i32) != 0
        }) {
            return Ok(index);
        }
        if self.fonts.len() >= 24 {
            return Ok(0);
        }
        let s = &self.graphics.sk;
        let locale = [c"ko".as_ptr()];
        let face = unsafe {
            (s.sk_fontmgr_match_family_style_character)(
                self.manager.ptr,
                null(),
                self.native_style.ptr,
                locale.as_ptr(),
                locale.len() as i32,
                character as i32,
            )
        };
        if face.is_null() {
            return Ok(0);
        }
        let face = Handle::new(face, s.sk_typeface_unref, "문자 대체 글꼴")?;
        self.fonts
            .push(font(self.graphics, face.ptr, self.style, self.italic)?);
        Ok(self.fonts.len() - 1)
    }

    // 같은 글꼴로 이어진 문자열을 HarfBuzz의 원래 글리프·클러스터 규약으로 조판합니다.
    fn shape(&mut self, line: &str) -> HostResult<Line> {
        let mut boundaries = Vec::<(usize, usize)>::new();
        for (index, character) in line.char_indices() {
            let face = self.covering(character)?;
            if boundaries.last().is_none_or(|(_, font)| *font != face) {
                boundaries.push((index, face));
            }
        }
        let mut width = 0.;
        let mut runs = Vec::with_capacity(boundaries.len());
        for (position, &(start, face)) in boundaries.iter().enumerate() {
            let end = boundaries
                .get(position + 1)
                .map_or(line.len(), |pair| pair.0);
            let run = shape_run(
                self.graphics,
                &self.fonts[face],
                face,
                &line[start..end],
                start,
            )?;
            width += run.width;
            runs.push(run);
        }
        Ok(Line { runs, width })
    }

    // 조판된 클러스터의 실제 폭을 따라 줄을 나누며 한글 음절 바이트를 자르지 않습니다.
    fn wrap(&mut self, paragraph: &str, limit: f32, lines: &mut Vec<Line>) -> HostResult<()> {
        let shaped = self.shape(paragraph)?;
        if paragraph.is_empty() || shaped.width <= limit {
            lines.push(shaped);
            return Ok(());
        }
        let mut edges = vec![0.; paragraph.len() + 1];
        for glyph in shaped.runs.iter().flat_map(|run| &run.glyphs) {
            if let Some(edge) = edges.get_mut(glyph.cluster) {
                *edge += glyph.advance;
            }
        }
        let chars: Vec<_> = paragraph.char_indices().collect();
        let mut first = 0;
        while first < chars.len() {
            let mut width = 0.;
            let mut end = first;
            let mut space = None;
            while end < chars.len() {
                let (byte, character) = chars[end];
                width += edges[byte];
                if width > limit && end > first {
                    break;
                }
                end += 1;
                if character.is_whitespace() {
                    space = Some(end);
                }
            }
            if end < chars.len()
                && let Some(space) = space
                && space > first
            {
                end = space;
            }
            let end_byte = chars.get(end).map_or(paragraph.len(), |pair| pair.0);
            lines.push(self.shape(paragraph[chars[first].0..end_byte].trim_end())?);
            first = end;
            while first < chars.len() && chars[first].1.is_whitespace() {
                first += 1;
            }
        }
        Ok(())
    }
}

// 기존 설치 글꼴의 원본 스트림을 읽고 TTC 색인을 그대로 HarfBuzz에 전달합니다.
fn original_font(
    graphics: &Graphics,
    face: Ptr,
    bold: bool,
    italic: bool,
) -> HostResult<Arc<FontBytes>> {
    let s = &graphics.sk;
    let family = Handle::new(
        unsafe { (s.sk_typeface_get_family_name)(face) },
        s.sk_string_destructor,
        "글꼴 이름",
    )?;
    let address = unsafe { (s.sk_string_get_c_str)(family.ptr) };
    if address.is_null() {
        return Err("글꼴 이름을 읽을 수 없습니다.".into());
    }
    let name = unsafe { CStr::from_ptr(address) }
        .to_string_lossy()
        .into_owned();
    let key = (name, bold, italic);
    let mut cache = graphics
        .fonts
        .lock()
        .map_err(|_| "글꼴 캐시를 읽을 수 없습니다.")?;
    if let Some(bytes) = cache.get(&key) {
        return Ok(bytes.clone());
    }
    let mut index = 0;
    let stream = Handle::new(
        unsafe { (s.sk_typeface_open_stream)(face, &mut index) },
        s.sk_stream_destroy,
        "글꼴 스트림",
    )?;
    let length = unsafe { (s.sk_stream_get_length)(stream.ptr) };
    if length == 0 || length > 64 * 1024 * 1024 || index < 0 {
        return Err("글꼴 스트림 크기가 올바르지 않습니다.".into());
    }
    let mut file = zeroes(length)?;
    let read = unsafe { (s.sk_stream_read)(stream.ptr, file.as_mut_ptr().cast(), file.len()) };
    if read != length {
        return Err("글꼴 데이터를 끝까지 읽을 수 없습니다.".into());
    }
    if cache.values().map(|value| value.file.len()).sum::<usize>() + length > 96 * 1024 * 1024 {
        cache.clear();
    }
    let bytes = Arc::new(FontBytes {
        file,
        index: index as u32,
    });
    cache.insert(key, bytes.clone());
    Ok(bytes)
}

// Skia의 픽셀 글꼴과 HarfBuzz의 조판 글꼴에 같은 원본 크기를 지정합니다.
fn font(graphics: &Graphics, face: Ptr, style: &TextStyle, italic: bool) -> HostResult<Font> {
    let s = &graphics.sk;
    let hb = &graphics.hb;
    let skia = Handle::new(
        unsafe { (s.sk_font_new_with_values)(face, style.size, 1., 0.) },
        s.sk_font_delete,
        "Skia 글꼴",
    )?;
    let mut metrics = FontMetrics::default();
    let height = unsafe {
        (s.sk_font_set_edging)(skia.ptr, 1);
        (s.sk_font_get_metrics)(skia.ptr, &mut metrics)
    };
    let source = original_font(graphics, face, style.bold, italic)?;
    let blob = Handle::new(
        unsafe {
            (hb.hb_blob_create)(
                source.file.as_ptr().cast(),
                source.file.len() as u32,
                1,
                null_mut(),
                None,
            )
        },
        hb.hb_blob_destroy,
        "HarfBuzz 글꼴 데이터",
    )?;
    let face = Handle::new(
        unsafe { (hb.hb_face_create)(blob.ptr, source.index) },
        hb.hb_face_destroy,
        "HarfBuzz 글꼴",
    )?;
    let font = Handle::new(
        unsafe { (hb.hb_font_create)(face.ptr) },
        hb.hb_font_destroy,
        "HarfBuzz 크기 지정 글꼴",
    )?;
    unsafe {
        let scale = (style.size * 64.).round() as i32;
        (hb.hb_ot_font_set_funcs)(font.ptr);
        (hb.hb_font_set_scale)(font.ptr, scale, scale);
    }
    Ok(Font {
        skia,
        hb: font,
        _face: face,
        _blob: blob,
        _source: source,
        ascent: -metrics.ascent,
        descent: metrics.descent,
        height: height
            .max(-metrics.ascent + metrics.descent)
            .max(style.size),
    })
}

// HarfBuzz 글리프의 26.6 값과 UTF-8 클러스터를 캔버스 픽셀로 옮깁니다.
fn shape_run(
    graphics: &Graphics,
    font: &Font,
    index: usize,
    text: &str,
    base: usize,
) -> HostResult<Run> {
    let hb = &graphics.hb;
    let buffer = Handle::new(
        unsafe { (hb.hb_buffer_create)() },
        hb.hb_buffer_destroy,
        "HarfBuzz 글자 버퍼",
    )?;
    let len = i32::try_from(text.len()).map_err(|_| "텍스트가 너무 깁니다.")?;
    let (mut count, mut positions) = (0, 0);
    let (glyphs, advances) = unsafe {
        (hb.hb_buffer_add_utf8)(buffer.ptr, text.as_ptr().cast(), len, 0, len);
        (hb.hb_buffer_guess_segment_properties)(buffer.ptr);
        (hb.hb_shape)(font.hb.ptr, buffer.ptr, null_mut(), 0);
        (
            (hb.hb_buffer_get_glyph_infos)(buffer.ptr, &mut count),
            (hb.hb_buffer_get_glyph_positions)(buffer.ptr, &mut positions),
        )
    };
    if count == 0 {
        return Ok(Run {
            font: index,
            glyphs: Vec::new(),
            width: 0.,
        });
    }
    if count != positions || count > 131072 || glyphs.is_null() || advances.is_null() {
        return Err("글꼴 조판에 실패했습니다.".into());
    }
    let glyphs = unsafe { std::slice::from_raw_parts(glyphs, count as usize) };
    let advances = unsafe { std::slice::from_raw_parts(advances, count as usize) };
    let (mut x, mut y) = (0., 0.);
    let glyphs = glyphs
        .iter()
        .zip(advances)
        .map(|(glyph, position)| {
            let advance = position.x_advance as f32 / 64.;
            let point = Point::new(
                x + position.x_offset as f32 / 64.,
                -y - position.y_offset as f32 / 64.,
            );
            x += advance;
            y += position.y_advance as f32 / 64.;
            Glyph {
                id: (glyph.codepoint & 0xffff) as u16,
                offset: point,
                cluster: base + glyph.cluster as usize,
                advance,
            }
        })
        .collect();
    Ok(Run {
        font: index,
        glyphs,
        width: x,
    })
}

// 측정과 화면 출력은 같은 줄 배치와 한글 대체 글꼴을 사용합니다.
fn layout(graphics: &Graphics, value: &str, style: &TextStyle, italic: bool) -> HostResult<Layout> {
    if value.len() > 131072 {
        return Err("텍스트 길이가 지원 범위를 넘습니다.".into());
    }
    let mut fonts = FontSet::new(graphics, style, italic)?;
    let mut lines = Vec::new();
    for paragraph in value.split('\n') {
        let paragraph = paragraph.trim_end_matches('\r');
        if let Some(limit) = style.wrap {
            fonts.wrap(paragraph, limit, &mut lines)?;
        } else {
            lines.push(fonts.shape(paragraph)?);
        }
    }
    let baseline = fonts
        .fonts
        .iter()
        .map(|font| font.ascent)
        .fold(0., f32::max);
    let descent = fonts
        .fonts
        .iter()
        .map(|font| font.descent)
        .fold(0., f32::max);
    let step = fonts
        .fonts
        .iter()
        .map(|font| font.height)
        .fold(baseline + descent, f32::max);
    let width = lines.iter().map(|line| line.width).fold(0., f32::max);
    let height = step * lines.len().saturating_sub(1) as f32 + baseline + descent;
    Ok(Layout {
        fonts: fonts.fonts,
        lines,
        width,
        height,
        baseline,
        step,
    })
}

impl Graphics {
    // 텍스트 주석의 실제 글리프 줄 너비와 높이를 가로·세로 유효 경계로 반환합니다.
    pub(crate) fn measure_text(&self, value: &str, style: &TextStyle) -> HostResult<Rect> {
        self.measure_effect(value, style, false)
    }

    // 글자 효과의 회전된 실제 외곽을 측정해 폰트 여백 없이 배치·자동 숨김을 판단합니다.
    pub(crate) fn measure_rotated_ink(
        &self,
        value: &str,
        style: &TextStyle,
        italic: bool,
        angle: f32,
    ) -> HostResult<Rect> {
        let formatted = layout(self, value, style, italic)?;
        let (sin, cos) = angle.to_radians().sin_cos();
        let mut bounds: Option<Rect> = None;
        for (row, line) in formatted.lines.iter().enumerate() {
            let mut left = 0.;
            for run in &line.runs {
                let font = &formatted.fonts[run.font];
                for glyph in &run.glyphs {
                    let path = Handle::new(
                        unsafe { (self.sk.sk_path_new)() },
                        self.sk.sk_path_delete,
                        "Skia 글자 외곽",
                    )?;
                    if !unsafe { (self.sk.sk_font_get_path)(font.skia.ptr, glyph.id, path.ptr) } {
                        continue;
                    }
                    let x = left + glyph.offset.x;
                    let y = formatted.baseline + row as f32 * formatted.step + glyph.offset.y;
                    let matrix = [cos, -sin, cos * x - sin * y, sin, cos, sin * x + cos * y, 0., 0., 1.];
                    let mut rect = Rect::default();
                    unsafe {
                        (self.sk.sk_path_transform)(path.ptr, matrix.as_ptr());
                        (self.sk.sk_path_get_bounds)(path.ptr, &mut rect);
                    }
                    if !rect.empty() {
                        bounds = Some(match bounds {
                            Some(previous) => Rect::new(
                                previous.left.min(rect.left),
                                previous.top.min(rect.top),
                                previous.right.max(rect.right),
                                previous.bottom.max(rect.bottom),
                            ),
                            None => rect,
                        });
                    }
                }
                left += run.width;
            }
        }
        Ok(bounds.unwrap_or_default())
    }

    // 효과 설정의 기울임 폰트도 기본 주석과 동일한 HarfBuzz 조판으로 측정합니다.
    pub(crate) fn measure_effect(
        &self,
        value: &str,
        style: &TextStyle,
        italic: bool,
    ) -> HostResult<Rect> {
        let formatted = layout(self, value, style, italic)?;
        Ok(Rect::new(0., 0., formatted.width, formatted.height))
    }
}

impl Surface {
    // 영상과 이미지가 같은 HarfBuzz 글꼴 측정 경로를 사용합니다.
    pub(crate) fn measure_text(&self, value: &str, style: &TextStyle) -> HostResult<Rect> {
        self.graphics.measure_text(value, style)
    }

    // 실제 조판 결과를 위쪽 기준점에 그리며 폭 안에서 동일한 정렬을 적용합니다.
    pub(crate) fn text(
        &mut self,
        origin: Point,
        value: &str,
        style: &TextStyle,
    ) -> HostResult<Rect> {
        self.text_effect(origin, value, style, false, 0.)
    }

    // 일반 채움·기울임·윤곽선 모두 같은 원본 글리프를 그립니다.
    pub(crate) fn text_effect(
        &mut self,
        origin: Point,
        value: &str,
        style: &TextStyle,
        italic: bool,
        stroke: f32,
    ) -> HostResult<Rect> {
        let formatted = layout(&self.graphics, value, style, italic)?;
        self.draw_text_layout(origin, style, stroke, &formatted, 0.)
    }

    // 사진 인화 캡션과 창 제목을 기존 기준선과 좌우 정렬 위치에서 그립니다.
    pub(crate) fn baseline_text(
        &mut self,
        point: Point,
        value: &str,
        style: &TextStyle,
    ) -> HostResult<Rect> {
        let formatted = layout(&self.graphics, value, style, false)?;
        let x = point.x
            - match style.align {
                Align::Left => 0.,
                Align::Center => formatted.width / 2.,
                Align::Right => formatted.width,
            };
        let top = Point::new(x, point.y - formatted.baseline);
        self.draw_text_layout(top, style, 0., &formatted, 0.)
    }

    // 디지털 문자 후광에 같은 정렬과 Skia 마스크 가우시안 흐림을 적용합니다.
    pub(crate) fn baseline_text_blurred(
        &mut self,
        point: Point,
        value: &str,
        style: &TextStyle,
        sigma: f32,
    ) -> HostResult<Rect> {
        let formatted = layout(&self.graphics, value, style, false)?;
        let x = point.x
            - match style.align {
                Align::Left => 0.,
                Align::Center => formatted.width / 2.,
                Align::Right => formatted.width,
            };
        self.draw_text_layout(
            Point::new(x, point.y - formatted.baseline),
            style,
            0.,
            &formatted,
            sigma,
        )
    }

    // 이미 계산한 HarfBuzz 조판을 다시 측정하지 않고 같은 Skia 글리프로 그립니다.
    fn draw_text_layout(
        &mut self,
        origin: Point,
        style: &TextStyle,
        stroke: f32,
        formatted: &Layout,
        sigma: f32,
    ) -> HostResult<Rect> {
        let s = &self.graphics.sk;
        let paint = self.paint(style.color, stroke, 3)?;
        let _filter = if sigma > 0. {
            let blur = Handle::new(
                unsafe { (s.sk_maskfilter_new_blur)(0, sigma) },
                s.sk_maskfilter_unref,
                "Skia 글리프 광채",
            )?;
            unsafe {
                (s.sk_paint_set_maskfilter)(paint.ptr, blur.ptr);
            }
            Some(blur)
        } else {
            None
        };
        let width = style.wrap.unwrap_or(formatted.width);
        for (row, line) in formatted.lines.iter().enumerate() {
            if line.runs.is_empty() {
                continue;
            }
            let builder = Handle::new(
                unsafe { (s.sk_textblob_builder_new)() },
                s.sk_textblob_builder_delete,
                "Skia 글리프 묶음",
            )?;
            let mut left = 0.;
            for run in &line.runs {
                if run.glyphs.is_empty() {
                    continue;
                }
                let font = &formatted.fonts[run.font];
                let mut output = RunBuffer::default();
                unsafe {
                    (s.sk_textblob_builder_alloc_run_pos)(
                        builder.ptr,
                        font.skia.ptr,
                        run.glyphs.len() as i32,
                        null(),
                        &mut output,
                    );
                }
                if output.glyphs.is_null() || output.positions.is_null() {
                    return Err("Skia 글리프 버퍼를 준비할 수 없습니다.".into());
                }
                for (index, glyph) in run.glyphs.iter().enumerate() {
                    unsafe {
                        *output.glyphs.add(index) = glyph.id;
                        *output.positions.add(index) =
                            Point::new(glyph.offset.x + left, glyph.offset.y);
                    }
                }
                left += run.width;
            }
            let blob = Handle::new(
                unsafe { (s.sk_textblob_builder_make)(builder.ptr) },
                s.sk_textblob_unref,
                "Skia 텍스트 결과",
            )?;
            let x = origin.x
                + match style.align {
                    Align::Left => 0.,
                    Align::Center => (width - line.width) / 2.,
                    Align::Right => width - line.width,
                };
            let y = origin.y + formatted.baseline + row as f32 * formatted.step;
            unsafe {
                (s.sk_canvas_draw_text_blob)(self.canvas, blob.ptr, x, y, paint.ptr);
            }
        }
        Ok(Rect::new(
            origin.x,
            origin.y,
            origin.x + formatted.width,
            origin.y + formatted.height,
        ))
    }
}
