use super::{MediaInfo, MediaReader, Request, SampleRequest, overlap, path_copy, valid};
use crate::raster::Transform;
use crate::{ALLOCATION, Cancel, INVALID, PANIC, boundary, buffer_length, check_cancel};
use std::collections::{HashMap, HashSet};
use std::sync::Mutex;
use std::sync::atomic::Ordering;
pub mod effects;
#[cfg(test)]
mod tests;

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct Settings {
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub fps_numerator: u32,
    pub fps_denominator: u32,
    pub background_argb: u32,
    pub bounds_x: f64,
    pub bounds_y: f64,
    pub bounds_width: f64,
    pub bounds_height: f64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct VideoLayer {
    pub source: u32,
    pub stretch: u32,
    pub start_frame: i64,
    pub end_frame: i64,
    pub origin_ticks: f64,
    pub speed: f64,
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
    pub left: f64,
    pub top: f64,
    pub right: f64,
    pub bottom: f64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct SourcePath {
    pub path: *const u16,
    pub length: usize,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct PixelRegion {
    pub left: u32,
    pub top: u32,
    pub right: u32,
    pub bottom: u32,
}

impl PixelRegion {
    // 합성 설정으로부터 같은 전역 격자의 전체 래스터 경계를 만듭니다.
    fn full(settings: Settings) -> Self {
        Self {
            left: 0,
            top: 0,
            right: settings.width,
            bottom: settings.height,
        }
    }

    // 경계 사이의 픽셀 수를 반환합니다.
    fn width(self) -> u32 {
        self.right.saturating_sub(self.left)
    }

    // 경계 사이의 행 수를 반환합니다.
    fn height(self) -> u32 {
        self.bottom.saturating_sub(self.top)
    }

    // 두 영역이 공유하는 픽셀을 찾습니다.
    fn intersection(self, other: Self) -> Option<Self> {
        let result = Self {
            left: self.left.max(other.left),
            top: self.top.max(other.top),
            right: self.right.min(other.right),
            bottom: self.bottom.min(other.bottom),
        };
        (result.width() > 0 && result.height() > 0).then_some(result)
    }

    // 요청 영역에 하위 효과가 필요로 하는 픽셀 범위를 포함합니다.
    fn union(self, other: Self) -> Self {
        Self {
            left: self.left.min(other.left),
            top: self.top.min(other.top),
            right: self.right.max(other.right),
            bottom: self.bottom.max(other.bottom),
        }
    }

    // 주요 합성 화면에 겹치는 음수 포함 배치만 디코딩하도록 판단합니다.
    fn overlaps_box(self, (x, y, w, h): (i32, i32, u32, u32)) -> bool {
        let (x, y) = (i64::from(x), i64::from(y));
        x < i64::from(self.right)
            && y < i64::from(self.bottom)
            && x + i64::from(w) > i64::from(self.left)
            && y + i64::from(h) > i64::from(self.top)
    }
}

#[derive(Clone, Copy)]
pub struct InteractionGrid {
    pub x: i64,
    pub y: i64,
    pub sx: f64,
    pub sy: f64,
}

impl InteractionGrid {
    // 조작 그리드 원점과 스케일을 합성 입력 범위에서 확인합니다.
    fn valid(self) -> bool {
        i32::try_from(self.x).is_ok()
            && i32::try_from(self.y).is_ok()
            && self.sx.is_finite()
            && self.sx > 0.
            && self.sy.is_finite()
            && self.sy > 0.
    }
}

struct RenderArea<'a> {
    grid: Option<InteractionGrid>,
    region: PixelRegion,
    stride: u32,
    windows: Option<&'a [Option<effects::Window>]>,
}

impl RenderArea<'_> {
    // 상단 영상·효과는 같은 세계 픽셀의 일부를 지역 버퍼에만 기록합니다.
    fn local_settings(&self, settings: Settings) -> Settings {
        Settings {
            width: self.region.width(),
            height: self.region.height(),
            stride: self.stride,
            ..settings
        }
    }

    // 전체 합성은 기존 필터 영역을, 조작 합성은 후속 합성에 필요한 패치만 사용합니다.
    fn effect_window(
        &self,
        index: usize,
        effect: &effects::Effect,
        frame: i64,
        settings: Settings,
    ) -> Option<effects::Window> {
        self.windows.map_or_else(
            || effect.window(frame, self.region, self.region, settings),
            |windows| windows[index],
        )
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
struct Clock {
    source: u32,
    origin: u64,
    speed: u64,
}

struct Placement {
    x: i32,
    y: i32,
    transform: Transform,
}

#[derive(Default)]
struct PendingBatch(HashMap<Clock, super::PendingRequest>);
impl Drop for PendingBatch {
    // 한 원본의 실패·취소가 남은 원본들에도 즉시 전파된 뒤 각각의 응답을 회수합니다.
    fn drop(&mut self) {
        for pending in self.0.values() {
            pending.cancelled.store(true, Ordering::Relaxed);
        }
    }
}

pub struct Composition(Mutex<Scene>);
impl Composition {
    // 단일 영상 저장도 미리보기와 같은 합성·색 변환·스케일 계획을 사용합니다.
    pub(super) fn single(
        settings: Settings,
        path: Vec<u16>,
        layer: VideoLayer,
    ) -> Result<Self, i32> {
        settings.length()?;
        layer.validate(1, settings)?;
        Ok(Self(Mutex::new(Scene {
            settings,
            paths: vec![path],
            layers: vec![layer],
            readers: HashMap::new(),
            effects: Vec::new(),
            effect_workspace: effects::Workspace::default(),
            region_stage: Vec::new(),
        })))
    }

    // 내부 저장 작업은 검증된 출력 버퍼를 직접 빌려 프레임당 관리 코드 왕복을 없앱니다.
    pub(super) fn render_frame(
        &self,
        frame: i64,
        pixels: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        self.0
            .lock()
            .map_err(|_| PANIC)?
            .render(frame, pixels, cancel, context)
    }
}
struct Scene {
    settings: Settings,
    paths: Vec<Vec<u16>>,
    layers: Vec<VideoLayer>,
    readers: HashMap<Clock, MediaReader>,
    effects: Vec<effects::Effect>,
    effect_workspace: effects::Workspace,
    region_stage: Vec<u8>,
}

impl Drop for Scene {
    // 모든 원본 스레드에 먼저 종료를 알리고 필드 해제 시 각 종료 결과를 기다립니다.
    fn drop(&mut self) {
        for reader in self.readers.values_mut() {
            reader.begin_close();
        }
    }
}

impl Settings {
    // 캔버스·출력 격자와 버퍼 상한을 외부 자원 준비 전에 검증합니다.
    fn length(self) -> Result<usize, i32> {
        if self.fps_numerator == 0
            || self.fps_denominator == 0
            || [
                self.bounds_x,
                self.bounds_y,
                self.bounds_width,
                self.bounds_height,
            ]
            .iter()
            .any(|v| !v.is_finite())
            || self.bounds_width <= 0.0
            || self.bounds_height <= 0.0
        {
            return Err(INVALID);
        }
        buffer_length(
            self.width as usize,
            self.height as usize,
            self.stride as usize,
            4,
        )
    }
}

impl VideoLayer {
    // 시간 범위·배치·자르기와 참조 원본 번호를 검사합니다.
    fn validate(self, sources: usize, settings: Settings) -> Result<(), i32> {
        if self.source as usize >= sources
            || self.stretch > 1
            || self.start_frame < 0
            || self.end_frame <= self.start_frame
            || [self.x, self.y, self.width, self.height]
                .iter()
                .any(|v| !v.is_finite())
            || self.width <= 0.0
            || self.height <= 0.0
        {
            return Err(INVALID);
        }
        self.request(self.start_frame, settings).validate()?;
        self.request(self.end_frame - 1, settings).validate()?;
        super::transform::output_length(Transform {
            left: self.left,
            top: self.top,
            right: self.right,
            bottom: self.bottom,
            rotation: 0,
            width: 1,
            height: 1,
            stride: 4,
        })?;
        self.box_pixels(settings, None)?;
        Ok(())
    }

    // 컷 식별자가 달라도 원본 시계가 같으면 같은 지속 디코더를 사용합니다.
    fn clock(self) -> Clock {
        Clock {
            source: self.source,
            origin: if self.origin_ticks == 0.0 {
                0
            } else {
                self.origin_ticks.to_bits()
            },
            speed: self.speed.to_bits(),
        }
    }

    // 해당 합성 프레임의 원본 선택 요청을 기존 표본 선택기에 전달합니다.
    fn request(self, frame: i64, settings: Settings) -> SampleRequest {
        SampleRequest {
            frame,
            origin_ticks: self.origin_ticks,
            speed: self.speed,
            fps_numerator: settings.fps_numerator,
            fps_denominator: settings.fps_denominator,
        }
    }

    // 음수 위치를 포함한 배치를 기존 미리보기의 중간값 바깥 반올림으로 변환합니다.
    fn box_pixels(
        self,
        settings: Settings,
        grid: Option<InteractionGrid>,
    ) -> Result<(i32, i32, u32, u32), i32> {
        let (x, y, w, h) = if let Some(grid) = grid {
            (
                (self.x * grid.sx).round() - grid.x as f64,
                (self.y * grid.sy).round() - grid.y as f64,
                (self.width * grid.sx).round().max(1.),
                (self.height * grid.sy).round().max(1.),
            )
        } else {
            let x = ((self.x - settings.bounds_x) * settings.width as f64 / settings.bounds_width)
                .round();
            let y = ((self.y - settings.bounds_y) * settings.height as f64
                / settings.bounds_height)
                .round();
            let w = (self.width * settings.width as f64 / settings.bounds_width)
                .round()
                .max(1.);
            let h = (self.height * settings.height as f64 / settings.bounds_height)
                .round()
                .max(1.);
            (x, y, w, h)
        };
        if !x.is_finite()
            || !y.is_finite()
            || x < i32::MIN as f64
            || x > i32::MAX as f64
            || y < i32::MIN as f64
            || y > i32::MAX as f64
            || !w.is_finite()
            || !h.is_finite()
            || w > 32768.0
            || h > 32768.0
        {
            return Err(INVALID);
        }
        buffer_length(w as usize, h as usize, w as usize * 4, 4)?;
        Ok((x as i32, y as i32, w as u32, h as u32))
    }

    // 회전·픽셀 비율·자르기 이후의 표시 비율로 여백과 최종 변환 크기를 계산합니다.
    fn placement(
        self,
        settings: Settings,
        info: MediaInfo,
        grid: Option<InteractionGrid>,
    ) -> Result<Placement, i32> {
        let (x, y, w, h) = self.box_pixels(settings, grid)?;
        let (sw, sh, sar) = if info.rotation.is_multiple_of(180) {
            (
                info.width,
                info.height,
                info.aspect_numerator as f64 / info.aspect_denominator as f64,
            )
        } else {
            (
                info.height,
                info.width,
                info.aspect_denominator as f64 / info.aspect_numerator as f64,
            )
        };
        let cw = ((sw as f64 * self.right).round() - (sw as f64 * self.left).round()).max(1.0);
        let ch = ((sh as f64 * self.bottom).round() - (sh as f64 * self.top).round()).max(1.0);
        let dar = cw * sar / ch;
        if !dar.is_finite() || dar <= 0.0 {
            return Err(INVALID);
        }
        let (width, height) = if self.stretch == 1 {
            (w, h)
        } else {
            (
                (w as f64).min(h as f64 * dar).round().max(1.0) as u32,
                (h as f64).min(w as f64 / dar).round().max(1.0) as u32,
            )
        };
        // 레터박스의 반 픽셀은 조작 버퍼 원점이 바뀌어도 같은 세계 위치로 절삭합니다.
        let (gx, gy) = grid.map_or((0.0, 0.0), |grid| (grid.x as f64, grid.y as f64));
        let x = (gx + x as f64 + (w - width) as f64 / 2.0).trunc() - gx;
        let y = (gy + y as f64 + (h - height) as f64 / 2.0).trunc() - gy;
        if x < i32::MIN as f64 || x > i32::MAX as f64 || y < i32::MIN as f64 || y > i32::MAX as f64
        {
            return Err(INVALID);
        }
        Ok(Placement {
            x: x as i32,
            y: y as i32,
            transform: Transform {
                left: self.left,
                top: self.top,
                right: self.right,
                bottom: self.bottom,
                rotation: info.rotation,
                width,
                height,
                stride: width * 4,
            },
        })
    }
}

impl Scene {
    // 저장 및 일반 재생은 종전처럼 전체 해상도 격자를 합성합니다.
    fn render(
        &mut self,
        frame: i64,
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        let area = RenderArea {
            region: PixelRegion::full(self.settings),
            grid: None,
            stride: self.settings.stride,
            windows: None,
        };
        self.compose(frame, area, output, cancel, context)
    }

    // 뒤에서 앞으로 영향 범위를 구하고 앞에서 뒤로 그린 뒤 최종 타일만 반환합니다.
    fn render_region(
        &mut self,
        frame: i64,
        grid: InteractionGrid,
        canvas: PixelRegion,
        target: PixelRegion,
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        let full = PixelRegion::full(self.settings);
        let stride = target.width() as usize * 4;
        let length = buffer_length(target.width() as usize, target.height() as usize, stride, 4)?;
        if frame < 0
            || !grid.valid()
            || full.intersection(canvas) != Some(canvas)
            || full.intersection(target) != Some(target)
            || output.len() < length
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let output = &mut output[..length];
        let Some(needed) = target.intersection(canvas) else {
            output.fill(0);
            return Ok(());
        };
        let mut work = needed;
        let mut windows = Vec::new();
        windows
            .try_reserve_exact(self.effects.len())
            .map_err(|_| ALLOCATION)?;
        windows.resize(self.effects.len(), None);
        for (index, effect) in self.effects.iter().enumerate().rev() {
            if let Some(window) = effect.window(frame, work, canvas, self.settings) {
                work = work.union(window.input);
                windows[index] = Some(window);
            }
        }
        let area = RenderArea {
            region: work,
            grid: Some(grid),
            stride: work.width() * 4,
            windows: Some(&windows),
        };
        if work == target {
            return self.compose(frame, area, output, cancel, context);
        }
        let mut scratch = std::mem::take(&mut self.region_stage);
        let result = (|| {
            let scratch_stride = area.stride as usize;
            let required = buffer_length(
                work.width() as usize,
                work.height() as usize,
                scratch_stride,
                4,
            )?;
            scratch
                .try_reserve(required.saturating_sub(scratch.len()))
                .map_err(|_| ALLOCATION)?;
            scratch.resize(required, 0);
            self.compose(frame, area, &mut scratch, cancel, context)?;
            output.fill(0);
            let copy_bytes = needed.width() as usize * 4;
            for y in needed.top..needed.bottom {
                check_cancel(cancel, context)?;
                let source = (y - work.top) as usize * scratch_stride
                    + (needed.left - work.left) as usize * 4;
                let destination =
                    (y - target.top) as usize * stride + (needed.left - target.left) as usize * 4;
                output[destination..destination + copy_bytes]
                    .copy_from_slice(&scratch[source..source + copy_bytes]);
            }
            Ok(())
        })();
        self.region_stage = scratch;
        result
    }

    // 고정 원본 표본과 전체 격자 좌표로 요청한 영역 안의 레이어만 합성합니다.
    fn compose(
        &mut self,
        frame: i64,
        area: RenderArea<'_>,
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        let settings = self.settings;
        let local = area.local_settings(settings);
        let length = local.length()?;
        if frame < 0 || output.len() < length {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let output = &mut output[..length];
        let mut clocks = HashSet::new();
        clocks
            .try_reserve(self.layers.len())
            .map_err(|_| ALLOCATION)?;
        let active = |layer: &VideoLayer| layer.start_frame <= frame && frame < layer.end_frame;
        for layer in self.layers.iter().filter(|layer| active(layer)) {
            clocks.insert(layer.clock());
        }
        for (clock, reader) in &mut self.readers {
            if !clocks.contains(clock) {
                reader.begin_close();
            }
        }
        self.readers.retain(|clock, _| clocks.contains(clock));
        let color = settings.background_argb.to_le_bytes();
        crate::work_pool::rows_mut(output, area.stride as usize, |_, row| {
            check_cancel(cancel, context)?;
            for pixel in row[..local.width as usize * 4].as_chunks_mut::<4>().0 {
                *pixel = color;
            }
            Ok(())
        })?;
        let visible = |layer: &VideoLayer| -> Result<bool, i32> {
            Ok(active(layer)
                && (area.windows.is_none()
                    || area
                        .region
                        .overlaps_box(layer.box_pixels(settings, area.grid)?)))
        };
        let mut pending = PendingBatch::default();
        pending
            .0
            .try_reserve(clocks.len())
            .map_err(|_| ALLOCATION)?;
        for layer in &self.layers {
            if !visible(layer)? {
                continue;
            }
            check_cancel(cancel, context)?;
            let clock = layer.clock();
            if !self.readers.contains_key(&clock) {
                self.readers.try_reserve(1).map_err(|_| ALLOCATION)?;
                let path = &self.paths[layer.source as usize];
                let mut owned = Vec::new();
                owned
                    .try_reserve_exact(path.len())
                    .map_err(|_| ALLOCATION)?;
                owned.extend_from_slice(path);
                self.readers.insert(
                    clock,
                    MediaReader::open(owned, true, false, cancel, context)?,
                );
            }
            if let std::collections::hash_map::Entry::Vacant(entry) = pending.0.entry(clock) {
                let reader = self.readers.get(&clock).ok_or(INVALID)?;
                let placement = layer.placement(settings, reader.info, area.grid)?;
                let request = layer.request(frame, settings);
                entry
                    .insert(reader.begin_request(Request::Rendered(request, placement.transform))?);
            }
        }
        let mut next_effect = 0;
        for (index, layer) in self.layers.iter().enumerate() {
            while next_effect < self.effects.len()
                && self.effects[next_effect].before_video() == index
            {
                let effect = &self.effects[next_effect];
                if let Some(window) = area.effect_window(next_effect, effect, frame, settings) {
                    effect.render_window(
                        output,
                        area.region,
                        area.stride,
                        window,
                        cancel,
                        context,
                        &mut self.effect_workspace,
                    )?;
                }
                next_effect += 1;
            }
            if !visible(layer)? {
                continue;
            }
            check_cancel(cancel, context)?;
            let clock = layer.clock();
            let reader = self.readers.get(&clock).ok_or(INVALID)?;
            let mut placement = layer.placement(settings, reader.info, area.grid)?;
            let pixels = if let Some(request) = pending.0.remove(&clock) {
                request.finish(cancel, context)?
            } else {
                reader.request(
                    Request::Rendered(layer.request(frame, settings), placement.transform),
                    cancel,
                    context,
                )?
            };
            if let Some(pixels) = pixels {
                placement.x -= area.region.left as i32;
                placement.y -= area.region.top as i32;
                overlay_video(
                    &pixels.pixels,
                    pixels.alpha,
                    output,
                    local,
                    &placement,
                    cancel,
                    context,
                )?;
            }
        }
        for (index, effect) in self.effects.iter().enumerate().skip(next_effect) {
            if let Some(window) = area.effect_window(index, effect, frame, settings) {
                effect.render_window(
                    output,
                    area.region,
                    area.stride,
                    window,
                    cancel,
                    context,
                    &mut self.effect_workspace,
                )?;
            }
        }
        Ok(())
    }
}

// 화면 밖 영상을 제외하고 불투명 원본은 복사하며 투명 원본만 독립 알파로 합성합니다.
fn overlay_video(
    source: &[u8],
    alpha: bool,
    output: &mut [u8],
    settings: Settings,
    placement: &Placement,
    cancel: Cancel,
    context: usize,
) -> Result<(), i32> {
    let x = placement.x as i64;
    let y = placement.y as i64;
    let left = x.clamp(0, settings.width as i64) as usize;
    let right = (x + placement.transform.width as i64).clamp(0, settings.width as i64) as usize;
    let top = y.clamp(0, settings.height as i64) as usize;
    let bottom = (y + placement.transform.height as i64).clamp(0, settings.height as i64) as usize;
    if left >= right || top >= bottom {
        return Ok(());
    }
    if source.len() != super::transform::output_length(placement.transform)? {
        return Err(INVALID);
    }
    let stride = settings.stride as usize;
    crate::work_pool::rows_mut(
        &mut output[top * stride..bottom * stride],
        stride,
        |row_index, row| {
            check_cancel(cancel, context)?;
            let offset = (top as i64 + row_index as i64 - y) as usize
                * placement.transform.stride as usize
                + (left as i64 - x) as usize * 4;
            let input = &source[offset..offset + (right - left) * 4];
            let output = &mut row[left * 4..right * 4];
            if alpha {
                for (source, destination) in input
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .zip(output.as_chunks_mut::<4>().0)
                {
                    effects::blend(source, destination);
                }
            } else {
                output.copy_from_slice(input);
            }
            Ok(())
        },
    )
}

// 복사한 경로·레이어만 보관하고 첫 표시 요청까지 원본 디코더 준비를 지연합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_composition_create(
    settings: Settings,
    paths: *const SourcePath,
    path_count: usize,
    layers: *const VideoLayer,
    layer_count: usize,
    output: *mut *mut Composition,
) -> i32 {
    boundary(|| {
        settings.length()?;
        if !valid(output)
            || path_count > 16384
            || layer_count > 100_000
            || (path_count > 0 && !valid(paths))
            || (layer_count > 0 && !valid(layers))
            || overlap(
                output as usize,
                size_of::<*mut Composition>(),
                paths as usize,
                path_count * size_of::<SourcePath>(),
            )
            || overlap(
                output as usize,
                size_of::<*mut Composition>(),
                layers as usize,
                layer_count * size_of::<VideoLayer>(),
            )
        {
            return Err(INVALID);
        }
        let source_paths = if path_count == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(paths, path_count) }
        };
        let input_layers = if layer_count == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(layers, layer_count) }
        };
        let mut owned_paths = Vec::new();
        owned_paths
            .try_reserve_exact(path_count)
            .map_err(|_| ALLOCATION)?;
        for path in source_paths {
            if overlap(
                output as usize,
                size_of::<*mut Composition>(),
                path.path as usize,
                path.length.saturating_mul(2),
            ) {
                return Err(INVALID);
            }
            owned_paths.push(unsafe { path_copy(path.path, path.length)? });
        }
        let mut owned_layers = Vec::new();
        owned_layers
            .try_reserve_exact(layer_count)
            .map_err(|_| ALLOCATION)?;
        for layer in input_layers {
            layer.validate(path_count, settings)?;
            owned_layers.push(*layer);
        }
        let pointer = unsafe { std::alloc::alloc(std::alloc::Layout::new::<Composition>()) }
            .cast::<Composition>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(Composition(Mutex::new(Scene {
                settings,
                paths: owned_paths,
                layers: owned_layers,
                readers: HashMap::new(),
                effects: Vec::new(),
                effect_workspace: effects::Workspace::default(),
                region_stage: Vec::new(),
            })));
            output.write(pointer);
        }
        Ok(())
    })
}

// 한 요청 동안만 빌린 픽셀 메모리에 합성하고 동시에 들어온 요청은 장면별로 직렬화합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_composition_render(
    handle: *const Composition,
    frame: i64,
    pixels: *mut u8,
    capacity: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(handle)
            || pixels.is_null()
            || overlap(
                handle as usize,
                size_of::<Composition>(),
                pixels as usize,
                capacity,
            )
        {
            return Err(INVALID);
        }
        let mut scene = unsafe { &*handle }.0.lock().map_err(|_| PANIC)?;
        let required = scene.settings.length()?;
        if capacity < required {
            return Err(INVALID);
        }
        scene.render(
            frame,
            unsafe { std::slice::from_raw_parts_mut(pixels, required) },
            cancel,
            context,
        )
    })
}

// Rust 호스트의 조작 장면은 전역 격자를 유지한 채 한 출력 영역만 렌더합니다.
pub unsafe fn render_interaction_region(
    handle: *const Composition,
    frame: i64,
    grid: InteractionGrid,
    canvas: PixelRegion,
    region: PixelRegion,
    output: &mut [u8],
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(handle)
            || overlap(
                handle as usize,
                size_of::<Composition>(),
                output.as_ptr() as usize,
                output.len(),
            )
        {
            return Err(INVALID);
        }
        let mut scene = unsafe { &*handle }.0.lock().map_err(|_| PANIC)?;
        scene.render_region(frame, grid, canvas, region, output, cancel, context)
    })
}

// 연결 계층에서 진행 중 호출이 끝난 후 모든 디코더 스레드와 원본 자원을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_composition_close(handle: *mut Composition) -> i32 {
    boundary(|| {
        if !valid(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}

// 검증을 끝낸 새 장면에 동일 원본·표본 격자의 디코더만 원자적으로 넘깁니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_composition_reuse_readers(
    destination: *const Composition,
    source: *const Composition,
) -> i32 {
    boundary(|| {
        if !valid(destination)
            || !valid(source)
            || destination == source
            || overlap(
                destination as usize,
                size_of::<Composition>(),
                source as usize,
                size_of::<Composition>(),
            )
        {
            return Err(INVALID);
        }
        let new = &unsafe { &*destination }.0;
        let old = &unsafe { &*source }.0;
        let (mut new, mut old) = if (destination as usize) < (source as usize) {
            let new = new.lock().map_err(|_| PANIC)?;
            let old = old.lock().map_err(|_| PANIC)?;
            (new, old)
        } else {
            let old = old.lock().map_err(|_| PANIC)?;
            let new = new.lock().map_err(|_| PANIC)?;
            (new, old)
        };
        if new.paths == old.paths
            && new.settings.fps_numerator == old.settings.fps_numerator
            && new.settings.fps_denominator == old.settings.fps_denominator
            && new.readers.is_empty()
        {
            std::mem::swap(&mut new.readers, &mut old.readers);
            std::mem::swap(&mut new.effect_workspace, &mut old.effect_workspace);
            std::mem::swap(&mut new.region_stage, &mut old.region_stage);
        }
        Ok(())
    })
}
