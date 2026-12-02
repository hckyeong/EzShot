use crate::{ALLOCATION, Cancel, check_cancel};
use std::collections::HashMap;

const BINS: usize = 64 * 64 * 64;
#[derive(Default, Clone, Copy)]
struct Bin {
    count: u64,
    rgb: [u64; 3],
}
pub(super) struct Histogram {
    bins: Vec<Bin>,
    exact: Option<HashMap<u32, u64>>,
}
pub(super) struct Palette {
    pub colors: Vec<[u8; 3]>,
    table: Vec<u8>,
    exact: Option<HashMap<u32, u8>>,
}
struct Point {
    rgb: [f64; 3],
    lab: [f64; 3],
    count: f64,
    bin: usize,
}
struct Region {
    start: usize,
    end: usize,
    axis: usize,
    error: f64,
}

// 색 집계와 색인표는 프레임 수와 무관한 고정 개수의 칸만 사용합니다.
fn allocated<T: Default + Clone>(length: usize) -> Result<Vec<T>, i32> {
    let mut values = Vec::new();
    values.try_reserve_exact(length).map_err(|_| ALLOCATION)?;
    values.resize(length, T::default());
    Ok(values)
}
// BGRA 픽셀에서 순수 RGB 키와 6비트 채널 집계 위치를 구합니다.
fn keys(p: &[u8]) -> (u32, usize) {
    (
        u32::from(p[2]) << 16 | u32::from(p[1]) << 8 | u32::from(p[0]),
        ((p[2] as usize >> 2) << 12) | ((p[1] as usize >> 2) << 6) | (p[0] as usize >> 2),
    )
}
// sRGB의 감마를 풀고 Oklab으로 변환하여 밝기·색상 차이를 함께 비교합니다.
fn lab(rgb: [f64; 3]) -> [f64; 3] {
    let linear = rgb.map(|v| {
        let s = v / 255.;
        if s <= 0.04045 {
            s / 12.92
        } else {
            ((s + 0.055) / 1.055).powf(2.4)
        }
    });
    let [r, g, b] = linear;
    let l = (0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b).cbrt();
    let m = (0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b).cbrt();
    let s = (0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b).cbrt();
    [
        0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
        1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
        0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s,
    ]
}
// 지각 색 공간에서 가장 가까운 팔레트 항목을 결정적으로 선택합니다.
fn nearest(value: [f64; 3], colors: &[[f64; 3]]) -> usize {
    let mut selected = 0;
    let mut distance = f64::INFINITY;
    for (i, color) in colors.iter().enumerate() {
        let d = (value[0] - color[0]).powi(2)
            + (value[1] - color[1]).powi(2)
            + (value[2] - color[2]).powi(2);
        if d < distance {
            distance = d;
            selected = i;
        }
    }
    selected
}
// 출현 횟수로 가중한 RGB 평균을 실제 저장 가능한 팔레트 색으로 반올림합니다.
fn average(points: &[Point]) -> [u8; 3] {
    let mut rgb = [0.; 3];
    let mut count = 0.;
    for p in points {
        count += p.count;
        for (v, channel) in rgb.iter_mut().zip(p.rgb) {
            *v += channel * p.count;
        }
    }
    rgb.map(|v| (v / count).round().clamp(0., 255.) as u8)
}
// 가장 큰 지각 분산 축과 남은 양자화 오차로 다음 분할 우선순위를 정합니다.
fn region(points: &[Point], start: usize, end: usize) -> Region {
    let mut sum = [0.; 3];
    let mut squared = [0.; 3];
    let mut count = 0.;
    for p in &points[start..end] {
        count += p.count;
        for k in 0..3 {
            sum[k] += p.lab[k] * p.count;
            squared[k] += p.lab[k] * p.lab[k] * p.count;
        }
    }
    let variance =
        std::array::from_fn::<_, 3, _>(|k| (squared[k] - sum[k] * sum[k] / count).max(0.));
    let axis = (0..3)
        .max_by(|&a, &b| variance[a].total_cmp(&variance[b]))
        .unwrap();
    Region {
        start,
        end,
        axis,
        error: if end - start > 1 {
            variance.iter().sum()
        } else {
            -1.
        },
    }
}
impl Histogram {
    // 단색·소수 색상은 정확히 보존하고 복잡한 입력은 고정 크기 히스토그램으로 집계합니다.
    pub fn new() -> Result<Self, i32> {
        Ok(Self {
            bins: allocated(BINS)?,
            exact: Some(HashMap::new()),
        })
    }
    // 한 프레임을 집계하며 행 묶음마다 취소를 확인합니다.
    pub fn add(&mut self, pixels: &[u8], cancel: Cancel, context: usize) -> Result<(), i32> {
        for chunk in pixels.chunks(65536) {
            check_cancel(cancel, context)?;
            for p in chunk.as_chunks::<4>().0 {
                let (key, index) = keys(p);
                let bin = &mut self.bins[index];
                bin.count += 1;
                for (sum, c) in bin.rgb.iter_mut().zip([p[2], p[1], p[0]]) {
                    *sum += u64::from(c);
                }
                if let Some(exact) = &mut self.exact {
                    *exact.entry(key).or_default() += 1;
                    if exact.len() > 256 {
                        self.exact = None;
                    }
                }
            }
        }
        Ok(())
    }
    // 전체 시간축의 팔레트를 한 번 만들고 프레임별 조회 표만 남깁니다.
    pub fn build(self, limit: usize, cancel: Cancel, context: usize) -> Result<Palette, i32> {
        check_cancel(cancel, context)?;
        if let Some(exact) = &self.exact
            && exact.len() <= limit
        {
            let mut keys: Vec<_> = exact.keys().copied().collect();
            keys.sort_unstable();
            let colors = keys
                .iter()
                .map(|&k| [(k >> 16) as u8, (k >> 8) as u8, k as u8])
                .collect();
            return Ok(Palette {
                colors,
                table: Vec::new(),
                exact: Some(
                    keys.into_iter()
                        .enumerate()
                        .map(|(i, k)| (k, i as u8))
                        .collect(),
                ),
            });
        }
        let mut points = Vec::new();
        points.try_reserve(BINS).map_err(|_| ALLOCATION)?;
        for (bin, value) in self.bins.iter().enumerate().filter(|(_, v)| v.count > 0) {
            let rgb = value.rgb.map(|v| v as f64 / value.count as f64);
            points.push(Point {
                rgb,
                lab: lab(rgb),
                count: value.count as f64,
                bin,
            });
        }
        let mut regions = vec![region(&points, 0, points.len())];
        while regions.len() < limit {
            check_cancel(cancel, context)?;
            let index = (0..regions.len())
                .max_by(|&a, &b| regions[a].error.total_cmp(&regions[b].error))
                .unwrap();
            if regions[index].error < 0. {
                break;
            }
            let old = regions.swap_remove(index);
            points[old.start..old.end].sort_unstable_by(|a, b| {
                a.lab[old.axis]
                    .total_cmp(&b.lab[old.axis])
                    .then(a.bin.cmp(&b.bin))
            });
            let half = points[old.start..old.end]
                .iter()
                .map(|p| p.count)
                .sum::<f64>()
                / 2.;
            let mut weight = 0.;
            let mut split = old.start + 1;
            for (i, p) in points.iter().enumerate().take(old.end - 1).skip(old.start) {
                weight += p.count;
                split = i + 1;
                if weight >= half {
                    break;
                }
            }
            regions.push(region(&points, old.start, split));
            regions.push(region(&points, split, old.end));
        }
        let mut colors: Vec<_> = regions
            .iter()
            .map(|r| average(&points[r.start..r.end]))
            .collect();
        // 두 번의 가중 재배치로 단순 상자 분할의 경계 오차를 줄입니다.
        for _ in 0..2 {
            let labs: Vec<_> = colors.iter().map(|c| lab(c.map(f64::from))).collect();
            let mut sums = vec![[0.; 4]; colors.len()];
            for chunk in points.chunks(1024) {
                check_cancel(cancel, context)?;
                for p in chunk {
                    let sum = &mut sums[nearest(p.lab, &labs)];
                    sum[3] += p.count;
                    for (v, c) in sum[..3].iter_mut().zip(p.rgb) {
                        *v += c * p.count;
                    }
                }
            }
            for (color, sum) in colors.iter_mut().zip(sums) {
                if sum[3] > 0. {
                    *color =
                        std::array::from_fn(|k| (sum[k] / sum[3]).round().clamp(0., 255.) as u8);
                }
            }
        }
        let labs: Vec<_> = colors.iter().map(|c| lab(c.map(f64::from))).collect();
        let mut table = allocated(BINS)?;
        for chunk in points.chunks(1024) {
            check_cancel(cancel, context)?;
            for p in chunk {
                table[p.bin] = nearest(p.lab, &labs) as u8;
            }
        }
        Ok(Palette {
            colors,
            table,
            exact: None,
        })
    }
}
impl Palette {
    // 전역 팔레트를 같은 조회 표로 적용하므로 정지 영역의 색이 프레임마다 바뀌지 않습니다.
    pub fn map(
        &self,
        pixels: &[u8],
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        for (input, dest) in pixels.chunks(65536).zip(output.chunks_mut(16384)) {
            check_cancel(cancel, context)?;
            for (p, index) in input.as_chunks::<4>().0.iter().zip(dest) {
                let (key, bin) = keys(p);
                *index = if let Some(exact) = &self.exact {
                    *exact.get(&key).ok_or(crate::INVALID)?
                } else {
                    self.table[bin]
                };
            }
        }
        Ok(())
    }
}
