use super::{Geometry, Layout, RowCache, Transform, axis::Axis};
use crate::media::color::ColorTransform;
use crate::{ALLOCATION, CANCELLED, INVALID};
use std::sync::atomic::{AtomicBool, Ordering};

#[cfg(test)]
mod tests;

#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) struct Nv12Source {
    pub width: u32,
    pub height: u32,
    pub stride: usize,
    pub storage_height: usize,
    pub x: usize,
    pub y: usize,
    pub color: ColorTransform,
}
impl Nv12Source {
    // 표시 영역과 UV 평면의 실제 저장 범위를 구분해 검증합니다.
    pub fn length(&self) -> Result<usize, i32> {
        if self.width == 0
            || self.height == 0
            || self.width > 32768
            || self.height > 32768
            || self
                .x
                .checked_add(self.width as usize)
                .ok_or(INVALID)?
                .div_ceil(2)
                .checked_mul(2)
                .ok_or(INVALID)?
                > self.stride
            || self.y.checked_add(self.height as usize).ok_or(INVALID)? > self.storage_height
            || !self.x.is_multiple_of(2)
            || !self.y.is_multiple_of(2)
        {
            return Err(INVALID);
        }
        let length = self
            .stride
            .checked_mul(
                self.storage_height
                    .checked_add(self.storage_height.div_ceil(2))
                    .ok_or(INVALID)?,
            )
            .ok_or(INVALID)?;
        if length > 512 * 1024 * 1024 {
            return Err(INVALID);
        }
        Ok(length)
    }
}

pub(crate) struct Nv12Plan {
    pipeline: Pipeline,
}
enum Pipeline {
    Direct(Box<DirectPlan>),
    Cascade(Box<CascadePlan>),
}
struct CascadePlan {
    first: DirectPlan,
    intermediate: Vec<u8>,
    next: Nv12Plan,
}
impl Nv12Plan {
    // 자른 RGB 영상도 중간 YUV420으로 축소한 뒤 동일한 최종 변환기를 사용합니다.
    pub(super) fn from_rgb(geometry: Geometry) -> Result<Self, i32> {
        let (sw, sh) = (geometry.width, geometry.height);
        let target = geometry.output;
        if sw as u64 * sh as u64 <= 4 * target.width as u64 * target.height as u64 {
            return Err(INVALID);
        }
        let width = ((sw as u64 * target.width as u64) as f64).sqrt() as u32;
        let height = ((sh as u64 * target.height as u64) as f64).sqrt() as u32;
        let source = Nv12Source {
            width,
            height,
            stride: width.div_ceil(2) as usize * 2,
            storage_height: height as usize,
            x: 0,
            y: 0,
            color: ColorTransform::new(2, false)?,
        };
        let mut intermediate = Vec::new();
        let length = source.length()?;
        intermediate
            .try_reserve_exact(length)
            .map_err(|_| ALLOCATION)?;
        intermediate.resize(length, 0);
        let request = Transform {
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
            rotation: 0,
            width: target.width,
            height: target.height,
            stride: target.stride,
        };
        let first = DirectPlan::from_rgb(
            geometry,
            Transform {
                width,
                height,
                stride: width * 4,
                ..request
            },
        )?;
        let next = Self::new(source, request)?;
        Ok(Self {
            pipeline: Pipeline::Cascade(Box::new(CascadePlan {
                first,
                intermediate,
                next,
            })),
        })
    }
    // 큰 축소 필터만 중간 YUV420 단계로 나누고 일반 배치는 한 번에 변환합니다.
    pub fn new(source: Nv12Source, request: Transform) -> Result<Self, i32> {
        let direct = DirectPlan::new(source, request, false)?;
        if !direct.needs_cascade() {
            return Ok(Self {
                pipeline: Pipeline::Direct(Box::new(direct)),
            });
        }
        let (sw, sh) = (direct.luma.width, direct.luma.height);
        if sw as u64 * sh as u64 <= 4 * request.width as u64 * request.height as u64 {
            return Err(INVALID);
        }
        let width = ((sw as u64 * request.width as u64) as f64).sqrt() as u32;
        let height = ((sh as u64 * request.height as u64) as f64).sqrt() as u32;
        if width == sw as u32 && height == sh as u32 {
            return Err(INVALID);
        }
        let intermediate_source = Nv12Source {
            width,
            height,
            stride: width.div_ceil(2) as usize * 2,
            storage_height: height as usize,
            x: 0,
            y: 0,
            color: source.color,
        };
        let length = intermediate_source.length()?;
        let mut intermediate = Vec::new();
        intermediate
            .try_reserve_exact(length)
            .map_err(|_| ALLOCATION)?;
        intermediate.resize(length, 0);
        let first = DirectPlan::new(
            source,
            Transform {
                width,
                height,
                stride: width * 4,
                ..request
            },
            true,
        )?;
        let next = Self::new(
            intermediate_source,
            Transform {
                rotation: 0,
                ..request
            },
        )?;
        Ok(Self {
            pipeline: Pipeline::Cascade(Box::new(CascadePlan {
                first,
                intermediate,
                next,
            })),
        })
    }
    // 중간 평면과 행 캐시는 계획 수명 동안 재사용하고 각 단계에 취소를 전달합니다.
    pub fn render(
        &mut self,
        input: &[u8],
        output: &mut [u8],
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        self.render_with(input, output, &|| cancel.load(Ordering::Relaxed))
    }
    // 호출이 끝날 때까지 유효한 취소 검사를 모든 중간 단계와 작업자로 전달합니다.
    pub(super) fn render_with(
        &mut self,
        input: &[u8],
        output: &mut [u8],
        cancel: &(impl Fn() -> bool + Sync),
    ) -> Result<(), i32> {
        match &mut self.pipeline {
            Pipeline::Direct(plan) => plan.render(input, output, cancel),
            Pipeline::Cascade(plan) => {
                plan.first
                    .render_planes(input, &mut plan.intermediate, cancel)?;
                plan.next.render_with(&plan.intermediate, output, cancel)
            }
        }
    }
}

struct DirectPlan {
    source: Nv12Source,
    luma: Geometry,
    chroma: Geometry,
    hx: Axis,
    hy: Axis,
    cx: Axis,
    cy: Axis,
    caches: Vec<(RowCache, RowCache)>,
    full_chroma: bool,
    identity: bool,
    separate_products: bool,
    planar: bool,
    rgb: Option<(Geometry, bool)>,
    planar_taps: [usize; 2],
}
impl DirectPlan {
    // RGB의 색차는 원본 높이를 유지한 채 출력 YUV420의 가로·세로 격자로 보간합니다.
    fn from_rgb(geometry: Geometry, request: Transform) -> Result<Self, i32> {
        let width = geometry.width as u32;
        let height = geometry.height as u32;
        let source = Nv12Source {
            width,
            height,
            stride: width.div_ceil(2) as usize * 2,
            storage_height: height as usize,
            x: 0,
            y: 0,
            color: ColorTransform::new(2, false)?,
        };
        let mut result = Self::new(source, request, true)?;
        let half = width.is_multiple_of(2) && (request.width / 2 <= width / 2);
        let cw = if half { width / 2 } else { width };
        let output = result.chroma.output;
        result.chroma = Geometry::new(
            Layout {
                width: cw,
                height,
                stride: cw * 4,
                alpha: 2,
            },
            Transform {
                width: output.width,
                height: output.height,
                stride: output.stride,
                ..request
            },
        )?;
        result.cx = Axis::video_precision(cw as usize, output.width as usize, 14)?;
        result.cy = Axis::video_precision(height as usize, output.height as usize, 12)?;
        result.planar_taps[1] = result
            .cy
            .ranges
            .iter()
            .map(|r| r.len())
            .max()
            .unwrap_or(1)
            .div_ceil(2)
            * 2;
        let rows = result
            .cy
            .ranges
            .iter()
            .map(|r| r.len())
            .max()
            .unwrap_or(1)
            .min(64);
        for (_, chroma) in &mut result.caches {
            *chroma = RowCache::new(output.width as usize, rows)?;
        }
        result.rgb = Some((geometry, half));
        Ok(result)
    }
    // RGB 자르기 경로는 실제 BGRA 배치를, NV12 경로는 원본 평면 배치를 검사합니다.
    fn input_length(&self) -> Result<usize, i32> {
        if let Some((geometry, _)) = self.rgb {
            geometry.source.length()
        } else {
            self.source.length()
        }
    }
    // 영상 원본의 Y·UV 평면을 RGB로 바꾸기 전에 축소하여 색상 격자와 범위를 보존합니다.
    fn new(source: Nv12Source, request: Transform, planar: bool) -> Result<Self, i32> {
        source.length()?;
        if request.left != 0.0
            || request.top != 0.0
            || request.right != 1.0
            || request.bottom != 1.0
        {
            return Err(INVALID);
        }
        let luma = Geometry::new(
            Layout {
                width: source.width,
                height: source.height,
                stride: source.width * 4,
                alpha: 2,
            },
            request,
        )?;
        let full_chroma = planar || !request.width.is_multiple_of(2);
        let cw = if planar {
            request.width.div_ceil(2)
        } else if full_chroma {
            request.width
        } else {
            request.width / 2
        };
        let ch = if planar {
            request.height.div_ceil(2)
        } else {
            request.height
        };
        let chroma = Geometry::new(
            Layout {
                width: source.width.div_ceil(2),
                height: source.height.div_ceil(2),
                stride: source.width.div_ceil(2) * 4,
                alpha: 2,
            },
            Transform {
                width: cw,
                height: ch,
                stride: cw * 4,
                ..request
            },
        )?;
        let hx = Axis::video_precision(luma.width, request.width as usize, 14)?;
        let hy = Axis::video_precision(luma.height, request.height as usize, 12)?;
        let cx = Axis::video_precision(chroma.width, cw as usize, 14)?;
        let cy = Axis::video_precision(chroma.height, ch as usize, 12)?;
        let separate_products =
            hy.ranges.iter().any(|r| r.len() > 2) || cy.ranges.iter().any(|r| r.len() > 2);
        let identity =
            luma.width == request.width as usize && luma.height == request.height as usize;
        let count = std::thread::available_parallelism()
            .map_or(1, |v| v.get())
            .min(8)
            .min(request.height as usize);
        let yr = hy.ranges.iter().map(|r| r.len()).max().unwrap_or(1).min(64);
        let cr = cy.ranges.iter().map(|r| r.len()).max().unwrap_or(1).min(64);
        let planar_taps = [
            hy.ranges
                .iter()
                .map(|r| r.len())
                .max()
                .unwrap_or(1)
                .div_ceil(2)
                * 2,
            cy.ranges
                .iter()
                .map(|r| r.len())
                .max()
                .unwrap_or(1)
                .div_ceil(2)
                * 2,
        ];
        let per_job = request.width as usize * (yr * 16 + 32) + cw as usize * (cr * 16 + 32);
        if per_job.checked_mul(count).ok_or(INVALID)? > 512 * 1024 * 1024 {
            return Err(5);
        }
        let mut caches = Vec::new();
        caches.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        for _ in 0..count {
            caches.push((
                RowCache::new(request.width as usize, yr)?,
                RowCache::new(cw as usize, cr)?,
            ));
        }
        Ok(Self {
            source,
            luma,
            chroma,
            hx,
            hy,
            cx,
            cy,
            caches,
            full_chroma,
            identity,
            separate_products,
            planar,
            rgb: None,
            planar_taps,
        })
    }
    // 기존 x64 계수 배열의 256개 한도와 가로·세로 정렬 단위를 검사합니다.
    fn needs_cascade(&self) -> bool {
        [(&self.hx, 4), (&self.cx, 4), (&self.hy, 2), (&self.cy, 2)]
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
            })
    }
    // 중간 YUV420의 평면별 절삭·보정 규칙을 유지하며 재사용 NV12 저장소에 기록합니다.
    fn render_planes(
        &mut self,
        input: &[u8],
        output: &mut [u8],
        cancel: &(impl Fn() -> bool + Sync),
    ) -> Result<(), i32> {
        let w = self.luma.output.width as usize;
        let h = self.luma.output.height as usize;
        let stride = w.div_ceil(2) * 2;
        let length = stride * (h + h.div_ceil(2));
        if !self.planar || input.len() < self.input_length()? || output.len() < length {
            return Err(INVALID);
        }
        if cancel() {
            return Err(CANCELLED);
        }
        let mut workspaces = std::mem::take(&mut self.caches);
        let jobs = workspaces.len();
        let caches = workspaces.as_mut_ptr() as usize;
        let destination = output.as_mut_ptr() as usize;
        let result = crate::work_pool::rows(jobs, |job| {
            // 휘도 행과 짝수 행에 대응하는 색차 행은 작업자끼리 겹치지 않습니다.
            let (lum, chr) = unsafe { &mut *((caches as *mut (RowCache, RowCache)).add(job)) };
            lum.keys.fill(usize::MAX);
            chr.keys.fill(usize::MAX);
            for y in job * h / jobs..(job + 1) * h / jobs {
                self.accumulate(input, y, false, lum, cancel)?;
                let row = unsafe {
                    std::slice::from_raw_parts_mut((destination as *mut u8).add(y * stride), stride)
                };
                let separate = self.planar_separate(y, false);
                for (x, pixel) in row[..w].iter_mut().enumerate() {
                    *pixel = if separate {
                        (lum.sum[x * 4] >> 3).min(255) as u8
                    } else {
                        ((lum.sum[x * 4] + (1 << 18)) >> 19).min(255) as u8
                    };
                }
                row[w..].fill(0);
                if y.is_multiple_of(2) {
                    self.accumulate(input, y / 2, true, chr, cancel)?;
                    let separate = self.planar_separate(y / 2, true);
                    let row = unsafe {
                        std::slice::from_raw_parts_mut(
                            (destination as *mut u8).add(stride * h + y / 2 * stride),
                            stride,
                        )
                    };
                    for (x, pixel) in row.as_chunks_mut::<2>().0.iter_mut().enumerate() {
                        for (c, pixel) in pixel.iter_mut().enumerate() {
                            *pixel = if separate {
                                (chr.sum[x * 4 + c] >> 3).min(255) as u8
                            } else {
                                ((chr.sum[x * 4 + c] + (1 << 18)) >> 19).min(255) as u8
                            };
                        }
                    }
                }
            }
            Ok(())
        });
        self.caches = workspaces;
        result
    }
    // 한 행의 시작 주소·방향을 한 번 계산해 필터 탭마다 나눗셈하는 비용을 없앱니다.
    fn row_address(&self, geometry: &Geometry, y: usize, chroma: bool) -> (isize, isize) {
        let stride = self.source.stride as isize;
        let pixel = if chroma { 2 } else { 1 };
        let origin = if chroma {
            self.source.stride * self.source.storage_height
                + self.source.y / 2 * self.source.stride
                + self.source.x
        } else {
            self.source.y * self.source.stride + self.source.x
        } as isize;
        let w = geometry.source.width as isize;
        let h = geometry.source.height as isize;
        let y = y as isize;
        match geometry.rotation {
            90 => (origin + (h - 1) * stride + y * pixel, -stride),
            180 => (origin + (h - 1 - y) * stride + (w - 1) * pixel, -pixel),
            270 => (origin + (w - 1 - y) * pixel, stride),
            _ => (origin + y * stride, pixel),
        }
    }
    // Y 평면의 가로 보간 결과를 행 캐시에 보관합니다.
    fn luma_row(&self, input: &[u8], source_y: usize, output: &mut [u32]) {
        if let Some((geometry, _)) = self.rgb {
            for (x, pixel) in output.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                let mut value = 0u32;
                for tap in self.hx.at(x) {
                    value += ((super::video::luma(geometry.pixel(input, tap.index, source_y))
                        + 512)
                        >> 10)
                        * tap.weight;
                }
                pixel[0] = value >> 13;
            }
            return;
        }
        let (base, step) = self.row_address(&self.luma, source_y, false);
        for (x, pixel) in output.as_chunks_mut::<4>().0.iter_mut().enumerate() {
            let mut value = 0;
            for tap in self.hx.at(x) {
                value += input[(base + step * tap.index as isize) as usize] as u32 * tap.weight;
            }
            pixel[0] = value >> 7;
        }
    }
    // UV는 휘도와 독립된 원본 크기로 보간하여 RGB 왕복 손실을 피합니다.
    fn chroma_row(&self, input: &[u8], source_y: usize, output: &mut [u32]) {
        if let Some((geometry, half)) = self.rgb {
            for (x, pixel) in output.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                let mut u = 0u32;
                let mut v = 0u32;
                for tap in self.cx.at(x) {
                    let (first, second) = if half {
                        (tap.index * 2, tap.index * 2 + 1)
                    } else {
                        (tap.index, tap.index)
                    };
                    let (uu, vv) = super::video::chroma(
                        geometry.pixel(input, first, source_y),
                        geometry.pixel(input, second, source_y),
                    );
                    u += ((uu + 512) >> 10) * tap.weight;
                    v += ((vv + 512) >> 10) * tap.weight;
                }
                pixel[0] = u >> 13;
                pixel[1] = v >> 13;
            }
            return;
        }
        let (base, step) = self.row_address(&self.chroma, source_y, true);
        for (x, pixel) in output.as_chunks_mut::<4>().0.iter_mut().enumerate() {
            let mut u = 0;
            let mut v = 0;
            for tap in self.cx.at(x) {
                let offset = (base + step * tap.index as isize) as usize;
                u += input[offset] as u32 * tap.weight;
                v += input[offset + 1] as u32 * tap.weight;
            }
            pixel[0] = u >> 7;
            pixel[1] = v >> 7;
        }
    }
    // 중간 평면의 마지막 휘도 두 행은 누적 반올림, 나머지는 성분별 절삭을 사용합니다.
    fn planar_separate(&self, y: usize, chroma: bool) -> bool {
        self.planar
            && (if chroma { y * 2 } else { y }) + 2 < self.luma.output.height as usize
            && (if chroma { &self.cy } else { &self.hy })
                .ranges
                .iter()
                .any(|r| r.len() > 1)
    }
    // 캐시 슬롯을 재사용하고 중간 평면은 필터 길이에 따른 절삭 오차 보정을 적용합니다.
    fn accumulate(
        &self,
        input: &[u8],
        y: usize,
        chroma: bool,
        cache: &mut RowCache,
        cancel: &(impl Fn() -> bool + Sync),
    ) -> Result<(), i32> {
        let planar = self.planar_separate(y, chroma);
        let separate = planar
            || (self.separate_products
                && !self.full_chroma
                && y + 2 < self.luma.output.height as usize);
        let bias = if planar {
            (64 + (self.planar_taps[usize::from(chroma)] - 1) * 8) as u64 >> 4
        } else if separate {
            4
        } else {
            0
        };
        cache.sum.fill(bias);
        let axis = if chroma { &self.cy } else { &self.hy };
        let width = if chroma {
            self.chroma.output.width
        } else {
            self.luma.output.width
        } as usize;
        for tap in axis.at(y) {
            if cancel() {
                return Err(CANCELLED);
            }
            let slot = tap.index % cache.keys.len();
            let row = &mut cache.rows[slot * width * 4..(slot + 1) * width * 4];
            if cache.keys[slot] != tap.index {
                if chroma {
                    self.chroma_row(input, tap.index, row);
                } else {
                    self.luma_row(input, tap.index, row);
                }
                cache.keys[slot] = tap.index;
            }
            for (sum, value) in cache.sum.iter_mut().zip(row.iter()) {
                let product = *value as u64 * tap.weight as u64;
                *sum += if separate { product >> 16 } else { product };
            }
        }
        Ok(())
    }
    // 빌린 원본을 보관하지 않으며 취소 후에도 모든 행 작업을 종료하고 반환합니다.
    pub fn render(
        &mut self,
        input: &[u8],
        output: &mut [u8],
        cancel: &(impl Fn() -> bool + Sync),
    ) -> Result<(), i32> {
        if input.len() < self.source.length()? || output.len() < self.luma.output.length()? {
            return Err(INVALID);
        }
        if cancel() {
            return Err(CANCELLED);
        }
        let mut workspaces = std::mem::take(&mut self.caches);
        let jobs = workspaces.len();
        let caches = workspaces.as_mut_ptr() as usize;
        let destination = output.as_mut_ptr() as usize;
        let result = crate::work_pool::rows(jobs, |job| {
            // 작업 번호별로 서로 다른 캐시와 출력 행만 빌립니다.
            let (lum, chr) = unsafe { &mut *((caches as *mut (RowCache, RowCache)).add(job)) };
            lum.keys.fill(usize::MAX);
            chr.keys.fill(usize::MAX);
            let h = self.luma.output.height as usize;
            let w = self.luma.output.width as usize;
            for y in job * h / jobs..(job + 1) * h / jobs {
                if cancel() {
                    return Err(CANCELLED);
                }
                let row = unsafe {
                    std::slice::from_raw_parts_mut(
                        (destination as *mut u8).add(y * self.luma.output.stride as usize),
                        w * 4,
                    )
                };
                if self.identity {
                    let (yb, ys) = self.row_address(&self.luma, y, false);
                    let (cb, cs) = self.row_address(&self.chroma, y / 2, true);
                    for (x, pixel) in row.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                        let yy = input[(yb + ys * x as isize) as usize] as u32 * 8;
                        let pos = (cb + cs * (x / 2) as isize) as usize;
                        *pixel = self.source.color.pixel_video(
                            yy,
                            input[pos] as u32 * 8,
                            input[pos + 1] as u32 * 8,
                        );
                    }
                } else {
                    self.accumulate(input, y, false, lum, cancel)?;
                    self.accumulate(input, y, true, chr, cancel)?;
                    for (x, pixel) in row.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                        let cx = if self.full_chroma { x } else { x / 2 };
                        if !self.full_chroma && y + 2 < h {
                            let shift = if self.separate_products { 0 } else { 16 };
                            *pixel = self.source.color.pixel_video(
                                (lum.sum[x * 4] >> shift) as u32,
                                (chr.sum[cx * 4] >> shift) as u32,
                                (chr.sum[cx * 4 + 1] >> shift) as u32,
                            );
                        } else if !self.full_chroma {
                            let rounding = if self.separate_products { 1 << 18 } else { 0 };
                            *pixel = self.source.color.pixel_video_tail(
                                ((lum.sum[x * 4] + rounding) >> 19) as u32,
                                ((chr.sum[cx * 4] + rounding) >> 19) as u32,
                                ((chr.sum[cx * 4 + 1] + rounding) >> 19) as u32,
                            );
                        } else {
                            *pixel = self.source.color.pixel_fixed(
                                ((lum.sum[x * 4] + 4) >> 3) as u32,
                                ((chr.sum[cx * 4] + 4) >> 3) as u32,
                                ((chr.sum[cx * 4 + 1] + 4) >> 3) as u32,
                            );
                        }
                    }
                }
            }
            Ok(())
        });
        self.caches = workspaces;
        result
    }
}
