use super::{Geometry, Layout, Transform, axis::Axis};
use crate::codec::ffv1::{Frame, Plane};
use crate::media::color::ColorTransform;
use crate::{ALLOCATION, CANCELLED, INVALID};
use std::sync::{
    Mutex,
    atomic::{AtomicBool, Ordering},
};

#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) struct PlanarSource {
    pub width: u32,
    pub height: u32,
    pub bits: u32,
    pub shift_x: u32,
    pub shift_y: u32,
    pub alpha: bool,
    pub rgb: bool,
    pub chroma: bool,
    pub color: ColorTransform,
}

#[cfg(test)]
mod tests {
    use super::*;

    // 얇은 고비트·투명 원본을 회전·축소해도 상수 색과 출력 패딩을 보존합니다.
    #[test]
    fn thin_planes_rotation_padding_and_cancellation() {
        for (width, height) in [(1, 1), (1, 19), (17, 1), (64, 48)] {
            let mut frame = Frame {
                planes: vec![
                    Plane {
                        width,
                        height,
                        pixels: vec![32768; width * height],
                    },
                    Plane {
                        width,
                        height,
                        pixels: vec![16384; width * height],
                    },
                ],
                bits: 16,
                rgb: false,
                chroma: false,
                alpha: true,
                shift_x: 0,
                shift_y: 0,
            };
            let source = PlanarSource {
                width: width as u32,
                height: height as u32,
                bits: 16,
                rgb: false,
                chroma: false,
                alpha: true,
                shift_x: 0,
                shift_y: 0,
                color: ColorTransform::new(0, false).unwrap(),
            };
            for rotation in [0, 90, 180, 270] {
                let request = Transform {
                    left: 0.0,
                    top: 0.0,
                    right: 1.0,
                    bottom: 1.0,
                    rotation,
                    width: 7,
                    height: 5,
                    stride: 32,
                };
                let mut plan = PlanarPlan::new(source, request, false).unwrap();
                let mut pixels = vec![19; 32 * 5 + 11];
                assert_eq!(
                    plan.render(&frame, &mut pixels, &AtomicBool::new(true)),
                    Err(CANCELLED)
                );
                assert!(pixels.iter().all(|v| *v == 19));
                plan.render(&frame, &mut pixels, &AtomicBool::new(false))
                    .unwrap();
                for row in pixels[..160].as_chunks::<32>().0 {
                    assert!(
                        row[..28]
                            .as_chunks::<4>()
                            .0
                            .iter()
                            .all(|v| *v == [128, 128, 128, 64])
                    );
                    assert_eq!(&row[28..], &[19; 4]);
                }
                assert_eq!(&pixels[160..], &[19; 11]);
                let last = frame.planes[1].pixels.pop().unwrap();
                assert_eq!(
                    plan.render(&frame, &mut pixels, &AtomicBool::new(false)),
                    Err(INVALID)
                );
                frame.planes[1].pixels.push(last);
            }
        }
    }
}
struct Filter {
    ranges: Vec<std::ops::Range<usize>>,
    taps: Vec<(usize, i32)>,
}
impl Filter {
    // 기존 삼각 필터를 공유하고 표시 전 색차 확대에는 기본 삼차 필터를 준비합니다.
    fn new(source: usize, target: usize, bits: u32, cubic: bool) -> Result<Self, i32> {
        if !cubic || source == target {
            let axis = Axis::video_precision(source, target, bits)?;
            return Ok(Self {
                ranges: axis.ranges,
                taps: axis
                    .taps
                    .into_iter()
                    .map(|t| (t.index, t.weight as i32))
                    .collect(),
            });
        }
        if source == 0 || target == 0 || source > 32768 || target > 32768 {
            return Err(INVALID);
        }
        let increment = (source as i64 * 65536 + target as i64 / 2) / target as i64;
        let support = if increment <= 65536 {
            5
        } else {
            1 + (4 * source).div_ceil(target)
        };
        let support = support.min(source.saturating_sub(2)).max(1);
        let radius = (source as f64 / target as f64).max(1.0);
        let mut result = Self {
            ranges: Vec::new(),
            taps: Vec::new(),
        };
        result
            .ranges
            .try_reserve_exact(target)
            .map_err(|_| ALLOCATION)?;
        result
            .taps
            .try_reserve_exact(4 * (source + target))
            .map_err(|_| ALLOCATION)?;
        for x in 0..target {
            let center = ((2 * x as i64 + 1) * increment - 65536) as f64 / 131072.0;
            let first = (center - (support as f64 - 2.0) / 2.0).trunc() as i64;
            let weight = |index: i64| {
                let d = ((index as f64 - center) / radius).abs();
                if d < 1.0 {
                    1.4 * d * d * d - 2.4 * d * d + 1.0
                } else if d < 2.0 {
                    -0.6 * d * d * d + 3.0 * d * d - 4.8 * d + 2.4
                } else {
                    0.0
                }
            };
            let total: f64 = (first..first + support as i64).map(weight).sum();
            if total <= 0.0 {
                return Err(INVALID);
            }
            let start = result.taps.len();
            let mut sum = 0.0;
            let mut previous = 0i32;
            for index in first..first + support as i64 {
                sum += weight(index);
                let next = (sum / total * (1u32 << bits) as f64).round() as i32;
                let coefficient = next - previous;
                previous = next;
                if coefficient == 0 {
                    continue;
                }
                let index = index.clamp(0, source as i64 - 1) as usize;
                if result.taps.len() > start && result.taps.last().unwrap().0 == index {
                    result.taps.last_mut().unwrap().1 += coefficient;
                } else {
                    result.taps.push((index, coefficient));
                }
            }
            result.ranges.push(start..result.taps.len());
        }
        Ok(result)
    }
    // 출력 위치에 필요한 부호 있는 보간 계수만 빌려줍니다.
    fn at(&self, index: usize) -> &[(usize, i32)] {
        &self.taps[self.ranges[index].clone()]
    }
}
struct PlanePlan {
    geometry: Geometry,
    horizontal: Filter,
    vertical: Filter,
}
struct Cache {
    keys: Vec<usize>,
    rows: Vec<i32>,
    sums: Vec<i64>,
}
#[derive(Clone, Copy)]
enum VerticalMode {
    Sum,
    Split,
    ShortChroma,
}
impl PlanePlan {
    // 평면별 크기·회전과 가로 14비트·세로 12비트 필터를 고정합니다.
    fn new(width: u32, height: u32, request: Transform, cubic: bool) -> Result<Self, i32> {
        let geometry = Geometry::new(
            Layout {
                width,
                height,
                stride: width * 4,
                alpha: 2,
            },
            request,
        )?;
        Ok(Self {
            horizontal: Filter::new(geometry.width, request.width as usize, 14, cubic)?,
            vertical: Filter::new(geometry.height, request.height as usize, 12, cubic)?,
            geometry,
        })
    }
    // 필요한 행만 보관해 원본 크기의 중간 RGB 프레임을 만들지 않습니다.
    fn cache(&self) -> Result<Cache, i32> {
        let count = self
            .vertical
            .ranges
            .iter()
            .map(|r| r.len())
            .max()
            .unwrap_or(1)
            .min(64);
        let width = self.geometry.output.width as usize;
        let mut keys = Vec::new();
        let mut rows = Vec::new();
        let mut sums = Vec::new();
        keys.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        rows.try_reserve_exact(count * width)
            .map_err(|_| ALLOCATION)?;
        sums.try_reserve_exact(width).map_err(|_| ALLOCATION)?;
        keys.resize(count, usize::MAX);
        rows.resize(count * width, 0);
        sums.resize(width, 0);
        Ok(Cache { keys, rows, sums })
    }
    // 원본 정밀도를 유지한 수평 결과를 재사용하고 선택한 출력 행만 누적합니다.
    fn row(
        &self,
        plane: &Plane,
        bits: u32,
        y: usize,
        mode: VerticalMode,
        cache: &mut Cache,
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        let separate = matches!(mode, VerticalMode::Split);
        cache.sums.fill(if separate { 4 } else { 0 });
        let width = self.geometry.output.width as usize;
        let taps = self.vertical.at(y);
        for (index, &(sy, original_weight)) in taps.iter().enumerate() {
            // 기존 짧은 색차 필터는 앞 행 또는 두 행 평균으로 양자화해 표시 위치를 맞춥니다.
            let weight = if matches!(mode, VerticalMode::ShortChroma) && taps.len() == 2 {
                if taps[1].1 < 2048 {
                    if index == 0 { 4096 } else { 0 }
                } else {
                    2048
                }
            } else {
                original_weight
            };
            if weight == 0 {
                continue;
            }
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            let slot = sy % cache.keys.len();
            let row = &mut cache.rows[slot * width..(slot + 1) * width];
            if cache.keys[slot] != sy {
                for (x, value) in row.iter_mut().enumerate() {
                    let sum: i64 = self
                        .horizontal
                        .at(x)
                        .iter()
                        .map(|&(sx, w)| {
                            i64::from(plane.pixels[self.geometry.offset(sx, sy) / 4]) * i64::from(w)
                        })
                        .sum();
                    *value = (sum >> (bits - 1)).min(32767) as i32;
                }
                cache.keys[slot] = sy;
            }
            for (sum, &value) in cache.sums.iter_mut().zip(row.iter()) {
                let product = i64::from(value) * i64::from(weight);
                *sum += if separate { product >> 16 } else { product };
            }
        }
        Ok(())
    }
}
pub(crate) struct PlanarPlan {
    source: PlanarSource,
    request: Transform,
    luma: PlanePlan,
    chroma: PlanePlan,
    full_chroma: bool,
    separate: bool,
    identity: bool,
    short_vertical: bool,
    caches: Vec<Vec<Cache>>,
}
impl PlanarPlan {
    // 색차 축소·고비트·알파를 원본 평면에서 직접 처리하는 영상 계획을 만듭니다.
    pub fn new(source: PlanarSource, request: Transform, cubic: bool) -> Result<Self, i32> {
        if !(8..=16).contains(&source.bits)
            || source.shift_x > 2
            || source.shift_y > 2
            || request.left != 0.0
            || request.top != 0.0
            || request.right != 1.0
            || request.bottom != 1.0
        {
            return Err(INVALID);
        }
        let luma = PlanePlan::new(source.width, source.height, request, cubic)?;
        let full_chroma = source.rgb
            || !source.chroma
            || !request.width.is_multiple_of(2)
            || (source.shift_x == 0 && source.shift_y == 0);
        let cw = if full_chroma {
            request.width
        } else {
            request.width / 2
        };
        let chroma = PlanePlan::new(
            source.width.div_ceil(1 << source.shift_x),
            source.height.div_ceil(1 << source.shift_y),
            Transform {
                width: cw,
                stride: cw * 4,
                ..request
            },
            cubic,
        )?;
        let separate = luma
            .vertical
            .ranges
            .iter()
            .chain(chroma.vertical.ranges.iter())
            .any(|r| r.len() > 2);
        let identity = !source.rgb
            && source.chroma
            && source.bits == 8
            && source.shift_x == 1
            && source.shift_y <= 1
            && !full_chroma
            && request.height.is_multiple_of(2)
            && luma.geometry.width == request.width as usize
            && luma.geometry.height == request.height as usize;
        let short_vertical = !full_chroma
            && luma.vertical.ranges.iter().all(|r| r.len() == 1)
            && chroma.vertical.ranges.iter().all(|r| r.len() <= 2);
        let count = std::thread::available_parallelism()
            .map_or(1, |n| n.get())
            .min(8)
            .min(request.height as usize);
        let planes = (if source.chroma { 3 } else { 1 }) + usize::from(source.alpha);
        let bytes = count * 64 * request.width as usize * 4 * planes;
        if bytes > 512 * 1024 * 1024 {
            return Err(5);
        }
        let mut caches = Vec::new();
        caches.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        for _ in 0..count {
            let mut values = vec![luma.cache()?];
            if source.chroma {
                values.push(if source.rgb {
                    luma.cache()?
                } else {
                    chroma.cache()?
                });
                values.push(if source.rgb {
                    luma.cache()?
                } else {
                    chroma.cache()?
                });
            }
            if source.alpha {
                values.push(luma.cache()?);
            }
            caches.push(values);
        }
        Ok(Self {
            source,
            request,
            luma,
            chroma,
            full_chroma,
            separate,
            identity,
            short_vertical,
            caches,
        })
    }
    // 출력과 행 캐시를 작업별로 나누고 취소·실패 시에도 모든 대여가 끝난 뒤 반환합니다.
    pub fn render(
        &mut self,
        frame: &Frame,
        output: &mut [u8],
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        let width = self.request.width as usize;
        let height = self.request.height as usize;
        let stride = self.request.stride as usize;
        if frame.rgb != self.source.rgb
            || frame.chroma != self.source.chroma
            || frame.bits != self.source.bits
            || frame.alpha != self.source.alpha
            || frame.shift_x != self.source.shift_x
            || frame.shift_y != self.source.shift_y
            || frame.planes.len() != (if frame.chroma { 3 } else { 1 }) + usize::from(frame.alpha)
            || output.len() < height * stride
        {
            return Err(INVALID);
        }
        for (i, plane) in frame.planes.iter().enumerate() {
            let (w, h) = if !frame.rgb && frame.chroma && (i == 1 || i == 2) {
                (
                    self.source.width.div_ceil(1 << self.source.shift_x),
                    self.source.height.div_ceil(1 << self.source.shift_y),
                )
            } else {
                (self.source.width, self.source.height)
            };
            if plane.width != w as usize
                || plane.height != h as usize
                || plane.pixels.len() != w as usize * h as usize
            {
                return Err(INVALID);
            }
        }
        let count = self.caches.len();
        let per_job = height.div_ceil(count);
        let jobs: Vec<_> = output[..height * stride]
            .chunks_mut(per_job * stride)
            .zip(self.caches.iter_mut())
            .enumerate()
            .map(|(job, (pixels, caches))| Mutex::new((job * per_job, pixels, caches)))
            .collect();
        crate::work_pool::rows(jobs.len(), |job| {
            let mut locked = jobs[job].lock().map_err(|_| crate::PANIC)?;
            let (start, pixels, caches) = &mut *locked;
            for cache in caches.iter_mut() {
                cache.keys.fill(usize::MAX);
            }
            for (row, pixels) in pixels.chunks_mut(stride).enumerate() {
                let y = *start + row;
                if cancel.load(Ordering::Relaxed) {
                    return Err(CANCELLED);
                }
                if self.identity {
                    for (x, pixel) in pixels[..width * 4]
                        .as_chunks_mut::<4>()
                        .0
                        .iter_mut()
                        .enumerate()
                    {
                        let index = self.luma.geometry.offset(x, y) / 4;
                        let sx = index % self.source.width as usize;
                        let sy = index / self.source.width as usize;
                        let chroma =
                            (sy >> frame.shift_y) * frame.planes[1].width + (sx >> frame.shift_x);
                        *pixel = self.source.color.pixel_video(
                            u32::from(frame.planes[0].pixels[index]) * 8,
                            u32::from(frame.planes[1].pixels[chroma]) * 8,
                            u32::from(frame.planes[2].pixels[chroma]) * 8,
                        );
                        if frame.alpha {
                            pixel[3] = frame.planes[3].pixels[index] as u8;
                        }
                    }
                    continue;
                }
                let split = !self.full_chroma && self.separate && y + 2 < height;
                for (p, cache) in caches.iter_mut().enumerate() {
                    let plan = if !frame.rgb && frame.chroma && (p == 1 || p == 2) {
                        &self.chroma
                    } else {
                        &self.luma
                    };
                    let mode = if split {
                        VerticalMode::Split
                    } else if self.short_vertical && y + 2 < height && (p == 1 || p == 2) {
                        VerticalMode::ShortChroma
                    } else {
                        VerticalMode::Sum
                    };
                    plan.row(&frame.planes[p], frame.bits, y, mode, cache, cancel)?;
                }
                for (x, pixel) in pixels[..width * 4]
                    .as_chunks_mut::<4>()
                    .0
                    .iter_mut()
                    .enumerate()
                {
                    let cx = if self.full_chroma { x } else { x / 2 };
                    let yy = caches[0].sums[x];
                    let u = if frame.chroma { caches[1].sums[cx] } else { 0 };
                    let v = if frame.chroma { caches[2].sums[cx] } else { 0 };
                    let channel = |value: i64| ((value + (1 << 18)) >> 19).clamp(0, 255) as u8;
                    *pixel = if frame.rgb {
                        [channel(u), channel(yy), channel(v), 255]
                    } else if !frame.chroma {
                        let value = channel(yy);
                        [value, value, value, 255]
                    } else if self.full_chroma {
                        self.source.color.pixel_planar_fixed(
                            (yy + 512) >> 10,
                            (u + 512) >> 10,
                            (v + 512) >> 10,
                        )
                    } else if y + 2 < height {
                        let shift = if split { 0 } else { 16 };
                        self.source.color.pixel_video(
                            (yy >> shift) as u32,
                            (u >> shift) as u32,
                            (v >> shift) as u32,
                        )
                    } else {
                        let round = if self.separate || self.short_vertical {
                            1 << 18
                        } else {
                            0
                        };
                        self.source.color.pixel_planar_tail(
                            (yy + round) >> 19,
                            (u + round) >> 19,
                            (v + round) >> 19,
                        )
                    };
                    if frame.alpha {
                        let alpha = caches.last().ok_or(INVALID)?.sums[x];
                        pixel[3] = if split {
                            (alpha >> 3).clamp(0, 255) as u8
                        } else if self.short_vertical && y + 2 < height {
                            (alpha >> 19).clamp(0, 255) as u8
                        } else {
                            channel(alpha)
                        };
                    }
                }
            }
            Ok(())
        })
    }
}
