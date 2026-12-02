mod alpha;
mod axis;
mod composite;
pub use composite::ezshot_raster_unpremultiply;
pub(crate) mod nv12;
pub(crate) mod planar;
#[cfg(test)]
mod tests;
mod video;

use crate::{ALLOCATION, Cancel, INVALID, boundary, buffer_length, check_cancel};
use axis::Axis;

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct Layout {
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    // 0은 독립 알파, 1은 미리 곱한 알파, 2는 불투명 BGRA입니다.
    pub alpha: u32,
}
impl Layout {
    // 행 간격과 알파 규약을 검증해 실제 접근 가능한 바이트 범위를 계산합니다.
    fn length(self) -> Result<usize, i32> {
        if self.alpha > 2 {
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

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Transform {
    pub left: f64,
    pub top: f64,
    pub right: f64,
    pub bottom: f64,
    pub rotation: u32,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
}

#[derive(Clone, Copy)]
struct Geometry {
    source: Layout,
    output: Layout,
    rotation: u32,
    left: usize,
    top: usize,
    width: usize,
    height: usize,
}
impl Geometry {
    // 회전된 표시 좌표에서 기존 영상 자르기와 같은 경계 반올림을 적용합니다.
    fn new(source: Layout, request: Transform) -> Result<Self, i32> {
        source.length()?;
        let output = Layout {
            width: request.width,
            height: request.height,
            stride: request.stride,
            alpha: 1,
        };
        output.length()?;
        if !matches!(request.rotation, 0 | 90 | 180 | 270)
            || [request.left, request.top, request.right, request.bottom]
                .iter()
                .any(|v| !v.is_finite() || !(0.0..=1.0).contains(v))
            || request.left >= request.right
            || request.top >= request.bottom
        {
            return Err(INVALID);
        }
        let (w, h) = if request.rotation.is_multiple_of(180) {
            (source.width, source.height)
        } else {
            (source.height, source.width)
        };
        let left = (w as f64 * request.left).round() as usize;
        let top = (h as f64 * request.top).round() as usize;
        let width = ((w as f64 * request.right).round() as usize - left).max(1);
        let height = ((h as f64 * request.bottom).round() as usize - top).max(1);
        Ok(Self {
            source,
            output,
            rotation: request.rotation,
            left: left.min(w as usize - width),
            top: top.min(h as usize - height),
            width,
            height,
        })
    }
    // 시계 방향으로 바로잡은 표시 좌표를 원본 BGRA 위치로 역변환합니다.
    fn offset(&self, x: usize, y: usize) -> usize {
        let (x, y) = (x + self.left, y + self.top);
        let (x, y) = match self.rotation {
            90 => (y, self.source.height as usize - 1 - x),
            180 => (
                self.source.width as usize - 1 - x,
                self.source.height as usize - 1 - y,
            ),
            270 => (self.source.width as usize - 1 - y, x),
            _ => (x, y),
        };
        y * self.source.stride as usize + x * 4
    }
    // 입력의 알파 형식을 한 번 정규화해 투명 경계의 숨은 색이 확대 시 번지지 않게 합니다.
    fn pixel(&self, source: &[u8], x: usize, y: usize) -> [u32; 4] {
        let offset = self.offset(x, y);
        let p = &source[offset..offset + 4];
        let a = if self.source.alpha == 2 {
            255
        } else {
            p[3] as u32
        };
        let channel = |v: u8| {
            if self.source.alpha == 0 {
                (v as u32 * a + 127) / 255
            } else {
                (v as u32).min(a)
            }
        };
        [channel(p[0]), channel(p[1]), channel(p[2]), a]
    }
}

struct RowCache {
    keys: Vec<usize>,
    rows: Vec<u32>,
    sum: Vec<u64>,
}
impl RowCache {
    // 출력 행에 필요한 원본 행만 보관하며 프레임 전체 중간 이미지를 만들지 않습니다.
    fn new(width: usize, count: usize) -> Result<Self, i32> {
        let mut keys = Vec::new();
        let mut rows = Vec::new();
        let mut sum = Vec::new();
        keys.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        rows.try_reserve_exact(width * count * 4)
            .map_err(|_| ALLOCATION)?;
        sum.try_reserve_exact(width * 4).map_err(|_| ALLOCATION)?;
        keys.resize(count, usize::MAX);
        rows.resize(width * count * 4, 0);
        sum.resize(width * 4, 0);
        Ok(Self { keys, rows, sum })
    }
}

pub struct RasterPlan {
    geometry: Geometry,
    horizontal_axis: Axis,
    vertical_axis: Axis,
    row_caches: Vec<RowCache>,
    chroma_axis: Option<Axis>,
    cascade: Option<nv12::Nv12Plan>,
    alpha: Option<alpha::AlphaPlan>,
}
impl RasterPlan {
    // 필터와 제한된 행 캐시만 보관해 다음 프레임의 메모리 할당을 줄입니다.
    fn new(source: Layout, request: Transform) -> Result<Self, i32> {
        Self::build(source, request, false)
    }
    // 불투명 영상은 기존 색상 샘플링·필터 경계 규칙으로 계획을 생성합니다.
    pub(crate) fn video(source: Layout, request: Transform) -> Result<Self, i32> {
        if source.alpha != 2 {
            return Err(INVALID);
        }
        Self::build(source, request, true)
    }
    // 독립 알파 영상의 색은 기존 불투명 영상 경로로 계산하고 알파를 별도 필터로 보존합니다.
    pub(crate) fn video_with_alpha(source: Layout, request: Transform) -> Result<Self, i32> {
        let alpha = alpha::AlphaPlan::new(source, request)?;
        let mut plan = Self::video(Layout { alpha: 2, ..source }, request)?;
        plan.alpha = Some(alpha);
        Ok(plan)
    }
    // 수치 규약을 분리하면서 버퍼와 작업자 수명은 공통으로 관리합니다.
    fn build(source: Layout, request: Transform, video: bool) -> Result<Self, i32> {
        let geometry = Geometry::new(source, request)?;
        let axis = if video { Axis::video } else { Axis::new };
        let horizontal_axis = axis(geometry.width, request.width as usize)?;
        let vertical_axis = axis(geometry.height, request.height as usize)?;
        let chroma_axis = if video
            && geometry.width.is_multiple_of(2)
            && request.width as usize <= geometry.width / 2
        {
            Some(Axis::video(geometry.width / 2, request.width as usize)?)
        } else {
            None
        };
        let needs_cascade = video
            && [(&horizontal_axis, 4), (&vertical_axis, 2)]
                .iter()
                .any(|(axis, align)| {
                    axis.ranges
                        .iter()
                        .map(|r| r.len())
                        .max()
                        .unwrap_or(1)
                        .div_ceil(*align)
                        * align
                        >= 256
                });
        let cascade = if needs_cascade {
            Some(nv12::Nv12Plan::from_rgb(geometry)?)
        } else {
            None
        };
        let identity_size =
            geometry.width == request.width as usize && geometry.height == request.height as usize;
        let jobs = if identity_size {
            0
        } else {
            std::thread::available_parallelism()
                .map_or(1, |v| v.get())
                .min(8)
                .min(request.height as usize)
        };
        let cache_rows = vertical_axis
            .ranges
            .iter()
            .map(|range| range.len())
            .max()
            .unwrap_or(1)
            .min(64);
        let bytes = jobs
            .checked_mul(request.width as usize)
            .and_then(|n| n.checked_mul(cache_rows * 16 + 32))
            .ok_or(INVALID)?;
        if bytes > 512 * 1024 * 1024 {
            return Err(5);
        }
        let mut row_caches = Vec::new();
        row_caches.try_reserve_exact(jobs).map_err(|_| ALLOCATION)?;
        for _ in 0..jobs {
            row_caches.push(RowCache::new(request.width as usize, cache_rows)?);
        }
        Ok(Self {
            geometry,
            horizontal_axis,
            vertical_axis,
            row_caches,
            chroma_axis,
            cascade,
            alpha: None,
        })
    }
    // 작업별 행 캐시를 재사용하고 취소·실패에서도 모든 작업자를 기다린 뒤 반환합니다.
    pub(crate) fn render(
        &mut self,
        source: &[u8],
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        let g = &self.geometry;
        if source.len() < g.source.length()? || output.len() < g.output.length()? {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        if let Some(cascade) = &mut self.cascade {
            cascade.render_with(source, output, &|| {
                cancel.is_some_and(|callback| callback(context) != 0)
            })?;
            return self.render_alpha(source, output, cancel, context);
        }
        let w = g.output.width as usize;
        let output = &mut output[..g.output.length()?];
        if self.row_caches.is_empty() {
            crate::work_pool::rows_mut(output, g.output.stride as usize, |y, row| {
                check_cancel(cancel, context)?;
                for x in 0..w {
                    let p = g.pixel(source, x, y);
                    for c in 0..4 {
                        row[x * 4 + c] = p[c] as u8;
                    }
                }
                Ok(())
            })?;
            return self.render_alpha(source, output, cancel, context);
        }
        let horizontal = &self.horizontal_axis;
        let vertical = &self.vertical_axis;
        let chroma = &self.chroma_axis;
        let jobs = self.row_caches.len();
        let caches = self.row_caches.as_mut_ptr() as usize;
        let destination = output.as_mut_ptr() as usize;
        crate::work_pool::rows(jobs, |job| {
            // 각 작업 번호는 다른 캐시와 연속 출력 행 범위를 소유합니다.
            let cache = unsafe { &mut *((caches as *mut RowCache).add(job)) };
            cache.keys.fill(usize::MAX);
            let first = job * g.output.height as usize / jobs;
            let end = (job + 1) * g.output.height as usize / jobs;
            for y in first..end {
                check_cancel(cancel, context)?;
                cache.sum.fill(0);
                for v in vertical.at(y) {
                    check_cancel(cancel, context)?;
                    let slot = v.index % cache.keys.len();
                    let row = &mut cache.rows[slot * w * 4..(slot + 1) * w * 4];
                    if cache.keys[slot] != v.index {
                        if let Some(chroma) = chroma {
                            video::horizontal(source, g, v.index, horizontal, chroma, row);
                        } else {
                            for x in 0..w {
                                let mut sum = [0u32; 4];
                                for h in horizontal.at(x) {
                                    let p = g.pixel(source, h.index, v.index);
                                    for c in 0..4 {
                                        sum[c] += p[c] * h.weight;
                                    }
                                }
                                row[x * 4..x * 4 + 4].copy_from_slice(&sum);
                            }
                        }
                        cache.keys[slot] = v.index;
                    }
                    for (sum, value) in cache.sum.iter_mut().zip(row.iter()) {
                        *sum += *value as u64 * v.weight as u64;
                    }
                }
                // 패딩을 제외한 실제 픽셀만 쓰고 호출이 끝날 때까지 목적지 대여를 유지합니다.
                let row = unsafe {
                    std::slice::from_raw_parts_mut(
                        (destination as *mut u8).add(y * g.output.stride as usize),
                        w * 4,
                    )
                };
                if chroma.is_some() {
                    video::finish(&cache.sum, row);
                } else {
                    for (pixel, sum) in row.iter_mut().zip(&cache.sum) {
                        *pixel = ((sum + (1 << 31)) >> 32).min(255) as u8;
                    }
                }
            }
            Ok(())
        })?;
        self.render_alpha(source, output, cancel, context)
    }
    // 색 변환 완료 후에만 알파를 기록해 실패·취소된 부분 결과를 호출자가 폐기하게 합니다.
    fn render_alpha(
        &mut self,
        source: &[u8],
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        if let Some(alpha) = &mut self.alpha {
            alpha.render(source, output, cancel, context)
        } else {
            Ok(())
        }
    }
}
// 입력과 출력의 유효 범위가 겹치면 Rust의 독점 대여 전에 거절합니다.
fn distinct(a: *const u8, a_length: usize, b: *const u8, b_length: usize) -> Result<(), i32> {
    if a.is_null() || b.is_null() {
        return Err(INVALID);
    }
    let a_end = (a as usize).checked_add(a_length).ok_or(INVALID)?;
    let b_end = (b as usize).checked_add(b_length).ok_or(INVALID)?;
    if (a as usize) < b_end && (b as usize) < a_end {
        return Err(INVALID);
    }
    Ok(())
}

// 호출자는 반환된 계획을 한 번 해제하며 같은 계획의 렌더·해제 호출을 직렬화합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_create(
    source: Layout,
    transform: Transform,
    output: *mut *mut RasterPlan,
) -> i32 {
    create(source, transform, output, false)
}

// 영상 전용 규약을 추가하며 기존 이미지 변환 ABI는 변경하지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_create_video(
    source: Layout,
    transform: Transform,
    output: *mut *mut RasterPlan,
) -> i32 {
    create(source, transform, output, true)
}

// 두 생성 진입점의 출력 포인터 검증과 소유권 전달을 공유합니다.
fn create(source: Layout, transform: Transform, output: *mut *mut RasterPlan, video: bool) -> i32 {
    boundary(|| {
        if output.is_null()
            || !(output as usize).is_multiple_of(std::mem::align_of::<*mut RasterPlan>())
        {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let plan = if video {
            RasterPlan::video(source, transform)?
        } else {
            RasterPlan::new(source, transform)?
        };
        unsafe {
            *output = Box::into_raw(Box::new(plan));
        }
        Ok(())
    })
}

// 계획 생성 시 검증한 크기로만 고정 버퍼를 빌리며 외부 포인터를 반환 후 보관하지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_render(
    plan: *mut RasterPlan,
    source: *const u8,
    source_length: usize,
    output: *mut u8,
    output_length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if plan.is_null() {
            return Err(INVALID);
        }
        let plan = unsafe { &mut *plan };
        let required_source = plan.geometry.source.length()?;
        let required_output = plan.geometry.output.length()?;
        if source_length < required_source || output_length < required_output {
            return Err(INVALID);
        }
        distinct(source, required_source, output, required_output)?;
        let source = unsafe { std::slice::from_raw_parts(source, required_source) };
        let output = unsafe { std::slice::from_raw_parts_mut(output, required_output) };
        plan.render(source, output, cancel, context)
    })
}

// 마지막 렌더가 반환된 뒤 필터·중간 버퍼를 함께 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_destroy(plan: *mut RasterPlan) {
    if !plan.is_null() {
        drop(unsafe { Box::from_raw(plan) });
    }
}
