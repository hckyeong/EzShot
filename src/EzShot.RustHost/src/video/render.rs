use super::*;
use crate::image::skia::{self, Align, Graphics, Point, Surface, TextStyle};
use ezshot_native::{
    media::composition::{self, effects as overlays},
    preview_time, settings_policy,
};

pub(super) struct Scene {
    handle: *mut composition::Composition,
    pub profile: Profile,
    pub total: i64,
}

// 네이티브 장면은 동기화된 소유 핸들이며 디코더는 Rust 전용 작업 스레드에서 처리합니다.
unsafe impl Send for Scene {}
unsafe impl Sync for Scene {}

impl Drop for Scene {
    // 진행 중 호출이 끝난 장면의 디코더와 도형 마스크를 해제합니다.
    fn drop(&mut self) {
        unsafe { composition::ezshot_composition_close(self.handle) };
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) struct Profile {
    pub width: u32,
    pub height: u32,
    pub numerator: i32,
    pub denominator: i32,
    pub divisor: i32,
}

impl Profile {
    // 기존 미리보기의 출력 크기와 분수 프레임률 상한을 적용합니다.
    pub fn preview(project: &Project, divisor: i32, limit: i32) -> HostResult<Self> {
        let canvas = project.canvas()?;
        let mut size = settings_policy::Size {
            width: 0,
            height: 0,
        };
        check(
            unsafe {
                settings_policy::ezshot_settings_preview_size(
                    canvas.width,
                    canvas.height,
                    divisor,
                    &mut size,
                )
            },
            "영상 미리보기 해상도 계산",
        )?;
        let settings = project.settings;
        let mut limited = 0;
        check(
            unsafe {
                settings_policy::ezshot_settings_preview_limit(
                    settings.frame_rate_numerator,
                    settings.frame_rate_denominator,
                    limit,
                    &mut limited,
                )
            },
            "영상 미리보기 프레임률 계산",
        )?;
        let (numerator, denominator) = if limited != 0 {
            (limit, 1)
        } else {
            (
                settings.frame_rate_numerator,
                settings.frame_rate_denominator,
            )
        };
        Ok(Self {
            width: size.width as u32,
            height: size.height as u32,
            numerator,
            denominator,
            divisor,
        })
    }

    // 프레임과 표시 시각에 네이티브 반올림을 공통 적용합니다.
    pub fn time(self, kind: u32, value: i64) -> HostResult<i64> {
        let mut result = 0;
        check(
            unsafe {
                preview_time::ezshot_preview_time(
                    kind,
                    value,
                    self.numerator,
                    self.denominator,
                    &mut result,
                )
            },
            "영상 프레임 시간 계산",
        )?;
        Ok(result)
    }

    // 같은 크기의 프레임 버퍼 길이를 반환합니다.
    pub fn bytes(self) -> usize {
        self.width as usize * self.height as usize * 4
    }
    // 플레이헤드가 마지막 합성 프레임을 벗어나지 않게 전체 영상·효과 길이로 제한합니다.
    pub fn frame_at(self, project: &Project) -> HostResult<i64> {
        let total = self.frame_count(project)?;
        Ok(self
            .time(0, project.playhead.0)?
            .clamp(0, (total - 1).max(0)))
    }

    // 재생과 조작이 공유하는 타임라인 전체 프레임 수입니다.
    fn frame_count(self, project: &Project) -> HostResult<i64> {
        let mut total = self.time(0, project.duration()?)?;
        for effect in &project.effects {
            total = total.max(self.time(2, effect.end.0)?);
        }
        Ok(total)
    }
}

impl Scene {
    // 프로젝트 스냅샷의 타임라인·배치·레이어 순서를 기존 네이티브 합성 장면에 연결합니다.
    pub fn create(
        input: &MediaInput,
        profile: Profile,
        bounds: Rect,
        graphics: &impl Fn() -> HostResult<Arc<Graphics>>,
        cancel: &Cancellation,
    ) -> HostResult<Self> {
        Self::create_for(input, profile, bounds, None, graphics, cancel)
    }

    // 조작 장면의 효과를 전역 픽셀 위치로 정렬합니다.
    pub fn create_interaction(
        input: &MediaInput,
        profile: Profile,
        bounds: Rect,
        grid: composition::InteractionGrid,
        graphics: &impl Fn() -> HostResult<Arc<Graphics>>,
        cancel: &Cancellation,
    ) -> HostResult<Self> {
        Self::create_for(input, profile, bounds, Some(grid), graphics, cancel)
    }

    // 일반 장면과 조작 장면이 같은 레이어와 네이티브 디코더를 준비합니다.
    fn create_for(
        input: &MediaInput,
        profile: Profile,
        bounds: Rect,
        grid: Option<composition::InteractionGrid>,
        graphics: &impl Fn() -> HostResult<Arc<Graphics>>,
        cancel: &Cancellation,
    ) -> HostResult<Self> {
        let project = &input.project;
        let settings = composition::Settings {
            width: profile.width,
            height: profile.height,
            stride: profile.width * 4,
            fps_numerator: profile.numerator as u32,
            fps_denominator: profile.denominator as u32,
            background_argb: color(&project.background_color)?,
            bounds_x: bounds.x,
            bounds_y: bounds.y,
            bounds_width: bounds.width,
            bounds_height: bounds.height,
        };
        let normalized = project.normalize_clips(false)?;
        let mut paths = Vec::new();
        let mut indices = HashMap::new();
        let mut layers = Vec::new();
        let mut specs = Vec::new();
        let total = profile.frame_count(project)?;
        for id in &project.layer_order {
            cancel.check()?;
            if let Some(track) = project.effect_tracks.iter().find(|t| t.id == *id) {
                if track.is_visible {
                    for effect in project
                        .effects
                        .iter()
                        .filter(|e| e.track_id == *id && e.is_visible && e.style.opacity > 0.0)
                    {
                        if let Some(spec) = effect_spec(
                            effect,
                            layers.len() as u32,
                            profile,
                            bounds,
                            grid,
                            graphics,
                            cancel,
                        )? {
                            specs.push(spec);
                        }
                    }
                }
                continue;
            }
            if !project.track_visible(*id) {
                continue;
            }
            for clip in normalized.iter().filter(|c| c.track_id == *id) {
                let speed = project.settings.playback_speed;
                let start = profile.time(0, clip.at(0, speed, 0)?.ticks)?;
                let end = profile.time(0, clip.at(1, speed, 0)?.ticks)?;
                if start >= end {
                    continue;
                }
                let source = match indices.get(&clip.asset_id).copied() {
                    Some(source) => source,
                    None => {
                        let asset = input
                            .assets
                            .get(&clip.asset_id)
                            .ok_or("합성할 원본을 찾을 수 없습니다.")?;
                        let index = paths.len() as u32;
                        indices.insert(clip.asset_id, index);
                        paths.push(storage::wide(&asset.video_path));
                        index
                    }
                };
                let placement = project
                    .placements
                    .iter()
                    .find(|p| p.id == clip.placement_id)
                    .ok_or("합성할 영상 배치가 없습니다.")?;
                let crop = Crop::native(placement.crop);
                let rect = placement.rect;
                layers.push(composition::VideoLayer {
                    source,
                    stretch: u32::from(placement.stretch),
                    start_frame: start,
                    end_frame: end,
                    origin_ticks: origin(clip.at(5, 1.0, 0)?.origin),
                    speed: clip.at(6, speed, 0)?.speed,
                    x: rect.x,
                    y: rect.y,
                    width: rect.width,
                    height: rect.height,
                    left: crop.left,
                    top: crop.top,
                    right: crop.right,
                    bottom: crop.bottom,
                });
            }
        }
        let paths: Vec<_> = paths
            .iter()
            .map(|path| composition::SourcePath {
                path: path.as_ptr(),
                length: path.len(),
            })
            .collect();
        let mut handle = std::ptr::null_mut();
        check(
            unsafe {
                composition::ezshot_composition_create(
                    settings,
                    paths.as_ptr(),
                    paths.len(),
                    layers.as_ptr(),
                    layers.len(),
                    &mut handle,
                )
            },
            "영상 합성 장면 준비",
        )?;
        let scene = Self {
            handle,
            profile,
            total,
        };
        let effects: Vec<_> = specs
            .iter()
            .map(|(spec, pixels)| overlays::EffectInput {
                spec: *spec,
                pixels: pixels.as_ptr(),
                length: pixels.len(),
            })
            .collect();
        if !effects.is_empty() {
            check(
                unsafe {
                    overlays::ezshot_composition_effects(
                        scene.handle,
                        effects.as_ptr(),
                        effects.len(),
                    )
                },
                "영상 도형 및 마스크 준비",
            )?;
        }
        Ok(scene)
    }

    // 원본 및 디코딩 격자가 같은 이전 장면에서 열린 해독 상태를 이어받습니다.
    pub fn reuse_readers(&self, previous: &Self) -> HostResult<()> {
        check(
            unsafe { composition::ezshot_composition_reuse_readers(self.handle, previous.handle) },
            "영상 초안 디코더 재사용",
        )
    }

    // 현재 시각의 장면을 실제 BGRA 프레임에 렌더링합니다.
    pub fn render(&self, frame: i64, pixels: &mut [u8], cancel: &Cancellation) -> HostResult<()> {
        let (cb, ctx) = cancel.native_parts();
        check(
            unsafe {
                composition::ezshot_composition_render(
                    self.handle,
                    frame,
                    pixels.as_mut_ptr(),
                    pixels.len(),
                    cb,
                    ctx,
                )
            },
            "영상 프레임 합성",
        )
    }

    // 요청 타일의 전역 비율을 유지하면서 하위 픽셀 합성의 필요한 영역만 계산합니다.
    pub fn render_interaction(
        &self,
        frame: i64,
        grid: composition::InteractionGrid,
        canvas: composition::PixelRegion,
        region: composition::PixelRegion,
        pixels: &mut [u8],
        cancel: &Cancellation,
    ) -> HostResult<()> {
        let (callback, context) = cancel.native_parts();
        check(
            unsafe {
                composition::render_interaction_region(
                    self.handle,
                    frame,
                    grid,
                    canvas,
                    region,
                    pixels,
                    callback,
                    context,
                )
            },
            "영상 조작 영역 합성",
        )
    }
}

// 기존 네이티브 엔진이 계산한 96비트 원본 위상을 실수 틱으로 전달합니다.
fn origin(value: ezshot_native::decimal::Bits) -> f64 {
    let magnitude =
        (u128::from(value.high) << 64) | (u128::from(value.middle) << 32) | u128::from(value.low);
    let scale = ((value.flags >> 16) & 0xff) as i32;
    let sign = if value.flags & 0x80000000 != 0 {
        -1.0
    } else {
        1.0
    };
    sign * magnitude as f64 / 10_f64.powi(scale)
}

// 프로젝트와 효과의 ARGB 값을 Rust 합성의 색상 값으로 읽습니다.
fn color(value: &str) -> HostResult<u32> {
    let text = value
        .strip_prefix('#')
        .ok_or("영상 효과 색상 형식이 유효하지 않습니다.")?;
    if !matches!(text.len(), 6 | 8) {
        return Err("영상 효과 색상 형식이 유효하지 않습니다.".into());
    }
    u32::from_str_radix(text, 16)
        .map(|value| {
            if text.len() == 6 {
                0xff000000 | value
            } else {
                value
            }
        })
        .map_err(|_| "영상 효과 색상 형식이 유효하지 않습니다.".into())
}

// 표시 크기에 따라 효과의 실제 래스터 영역과 네이티브 필터 값을 지정합니다.
fn effect_spec(
    effect: &Effect,
    before: u32,
    profile: Profile,
    bounds: Rect,
    grid: Option<composition::InteractionGrid>,
    graphics: &impl Fn() -> HostResult<Arc<Graphics>>,
    cancel: &Cancellation,
) -> HostResult<Option<(overlays::EffectSpec, Vec<u8>)>> {
    let region = matches!(effect.kind, 5 | 6);
    let margin = if region {
        0.0
    } else {
        effect.style.stroke_width * 5.0 + 2.0
    };
    let (sx, sy, ex, ey) = if let Some(grid) = grid {
        (
            grid.sx,
            grid.sy,
            effect.rect.x * grid.sx - grid.x as f64,
            effect.rect.y * grid.sy - grid.y as f64,
        )
    } else {
        let sx = f64::from(profile.width) / bounds.width;
        let sy = f64::from(profile.height) / bounds.height;
        (
            sx,
            sy,
            (effect.rect.x - bounds.x) * sx,
            (effect.rect.y - bounds.y) * sy,
        )
    };
    let x = (ex - margin * sx)
        .floor()
        .clamp(0.0, f64::from(profile.width)) as u32;
    let y = (ey - margin * sy)
        .floor()
        .clamp(0.0, f64::from(profile.height)) as u32;
    let right = (ex + (effect.rect.width + margin) * sx)
        .ceil()
        .clamp(0.0, f64::from(profile.width)) as u32;
    let bottom = (ey + (effect.rect.height + margin) * sy)
        .ceil()
        .clamp(0.0, f64::from(profile.height)) as u32;
    let start = profile.time(2, effect.start.0)?;
    let end = profile.time(2, effect.end.0)?;
    if right <= x || bottom <= y || end <= start {
        return Ok(None);
    }
    let sigma_x = (effect.style.strength * sx).clamp(0.01, 1024.0);
    let sigma_y = (effect.style.strength * sy).clamp(0.01, 1024.0);
    let (width, height) = (right - x, bottom - y);
    let spec = overlays::EffectSpec {
        before_video: before,
        kind: match effect.kind {
            5 => 1,
            6 => 2,
            _ => 0,
        },
        x,
        y,
        width,
        height,
        stride: width * 4,
        block_width: sigma_x.round_ties_even().clamp(1.0, 1024.0) as u32,
        block_height: sigma_y.round_ties_even().clamp(1.0, 1024.0) as u32,
        start_frame: start,
        end_frame: end,
        sigma_x,
        sigma_y,
    };
    let mut surface = Surface::bgra(graphics()?, width, height, None)?;
    surface.transform(
        Point::new((ex - f64::from(x)) as f32, (ey - f64::from(y)) as f32),
        Point::default(),
        0.0,
        Point::new(sx as f32, sy as f32),
        |surface| draw(surface, effect),
    )?;
    let mut pixels = surface.pixels().to_vec();
    if !region {
        let layout = ezshot_native::raster::Layout {
            width,
            height,
            stride: width * 4,
            alpha: 1,
        };
        let (callback, ctx) = cancel.native_parts();
        check(
            unsafe {
                ezshot_native::raster::ezshot_raster_unpremultiply(
                    pixels.as_mut_ptr(),
                    pixels.len(),
                    layout,
                    callback,
                    ctx,
                )
            },
            "영상 효과 알파 변환",
        )?;
    }
    Ok(Some((spec, pixels)))
}

// Skia 글꼴 조판 옵션을 현재 영상 텍스트 스타일에 연결합니다.
fn text_style(effect: &Effect, wrap: bool) -> HostResult<TextStyle> {
    let style = &effect.style;
    let align = match style.text_alignment.as_str() {
        "Center" => Align::Center,
        "Right" => Align::Right,
        _ => Align::Left,
    };
    Ok(TextStyle {
        font: style.font_family.clone(),
        size: style.font_size as f32,
        color: alpha(color(&style.stroke_color)?, style.opacity),
        wrap: wrap.then_some((effect.rect.width as f32 - 8.0).max(1.0)),
        align,
        bold: false,
    })
}

// 기존 텍스트 그리기와 같은 글꼴 조판과 여백으로 영상 효과 크기를 구합니다.
pub(super) fn fit_text(graphics: &Graphics, effect: &mut Effect) -> HostResult<()> {
    let area = graphics.measure_text(&effect.style.text, &text_style(effect, false)?)?;
    effect.rect.width = f64::from((area.width() + 8.0).ceil().max(1.0));
    effect.rect.height = f64::from((area.height() + 8.0).ceil().max(1.0));
    Ok(())
}

// 색상에 영상 효과 전체의 불투명도를 적용합니다.
fn alpha(argb: u32, opacity: f64) -> u32 {
    let value = (f64::from(argb >> 24) * opacity)
        .round_ties_even()
        .clamp(0.0, 255.0) as u32;
    (argb & 0xffffff) | value << 24
}

// 영상과 이미지가 공유하는 Skia로 도형·텍스트 및 필터 영역 마스크를 그립니다.
fn draw(surface: &mut Surface, effect: &Effect) -> HostResult<()> {
    let style = &effect.style;
    let width = effect.rect.width as f32;
    let height = effect.rect.height as f32;
    let rect = skia::Rect::new(0.0, 0.0, width, height);
    if matches!(effect.kind, 5 | 6) {
        let mask = skia::Style {
            stroke: 0,
            fill: Some(alpha(0xffffffff, style.opacity)),
            width: 0.0,
        };
        return if style.ellipse_mask {
            surface.ellipse(rect, mask)
        } else {
            surface.rectangle(rect, 0.0, mask)
        };
    }
    let style_native = skia::Style {
        stroke: alpha(color(&style.stroke_color)?, style.opacity),
        fill: Some(alpha(color(&style.fill_color)?, style.opacity)),
        width: style.stroke_width as f32,
    };
    let mut from = Point::new(
        if effect.flip_x { width } else { 0.0 },
        if effect.flip_y { height } else { 0.0 },
    );
    let mut to = Point::new(
        if effect.flip_x { 0.0 } else { width },
        if effect.flip_y { 0.0 } else { height },
    );
    match effect.kind {
        0 => surface.rectangle(rect, 0.0, style_native),
        1 => surface.ellipse(rect, style_native),
        2 => surface.line(from, to, style_native),
        3 => {
            if !style.arrow_at_start && !style.arrow_at_end {
                return surface.line(from, to, style_native);
            }
            if style.arrow_at_start && !style.arrow_at_end {
                std::mem::swap(&mut from, &mut to);
            }
            surface.arrow(
                from,
                to,
                style_native,
                style.arrow_at_start && style.arrow_at_end,
            )
        }
        4 => surface
            .text(
                Point::new(4.0, 4.0),
                &style.text,
                &text_style(effect, true)?,
            )
            .map(|_| ()),
        _ => Err("영상 효과 종류가 유효하지 않습니다.".into()),
    }
}
