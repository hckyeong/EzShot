use crate::{ALLOCATION, INVALID};

#[cfg(test)]
const UNIT: u32 = 65536;

pub(super) struct Tap {
    pub index: usize,
    pub weight: u32,
}
pub(super) struct Axis {
    pub ranges: Vec<std::ops::Range<usize>>,
    pub taps: Vec<Tap>,
}
impl Axis {
    // 이미지의 픽셀 중심 삼각 필터는 경계 픽셀을 연장해 투명도 보간을 보존합니다.
    pub fn new(source: usize, target: usize) -> Result<Self, i32> {
        Self::build(source, target, false, 16)
    }
    // 기존 영상 격자 정밀도와 작은 원본의 유한 필터 범위를 보존합니다.
    pub fn video(source: usize, target: usize) -> Result<Self, i32> {
        Self::build(source, target, true, 16)
    }
    // 원본 영상 평면의 가로 14비트·세로 12비트 계수 정밀도를 유지합니다.
    pub fn video_precision(source: usize, target: usize, bits: u32) -> Result<Self, i32> {
        if !matches!(bits, 12 | 14) {
            return Err(INVALID);
        }
        Self::build(source, target, true, bits)
    }
    // 영상·이미지의 지지 범위만 구분하고 같은 경계 처리·정수 계수 정규화를 사용합니다.
    fn build(source: usize, target: usize, video: bool, bits: u32) -> Result<Self, i32> {
        let unit = 1u32 << bits;
        if source == 0 || target == 0 || source > 32768 || target > 32768 {
            return Err(INVALID);
        }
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
            .try_reserve_exact(2 * (source + target))
            .map_err(|_| ALLOCATION)?;
        let scale = source as f64 / target as f64;
        let radius = scale.max(1.0);
        let increment = ((source as i64 * 65536) + (target as i64 / 2)) / target as i64;
        let support = if increment <= 65536 {
            3
        } else {
            1 + (2 * source).div_ceil(target)
        };
        let support = support.min(source.saturating_sub(2)).max(1);
        for x in 0..target {
            if video && (increment - 65536).abs() < 10 {
                let start = result.taps.len();
                result.taps.push(Tap {
                    index: x.min(source - 1),
                    weight: unit,
                });
                result.ranges.push(start..start + 1);
                continue;
            }
            let center = if video {
                ((2 * x as i64 + 1) * increment - 65536) as f64 / 131072.0
            } else {
                (x as f64 + 0.5) * scale - 0.5
            };
            let (first, last) = if video {
                let first = (center - (support as f64 - 2.0) / 2.0).trunc() as i64;
                (first, first + support as i64 - 1)
            } else {
                (
                    (center - radius).floor() as i64 + 1,
                    (center + radius).ceil() as i64 - 1,
                )
            };
            let weight = |i: i64| (1.0 - (i as f64 - center).abs() / radius).max(0.0);
            let total: f64 = (first..=last).map(weight).sum();
            if total <= 0.0 {
                return Err(INVALID);
            }
            let start = result.taps.len();
            let mut sum = 0.0;
            let mut quantized = 0;
            for i in first..=last {
                sum += weight(i);
                let next = ((sum / total * unit as f64).round() as u32).min(unit);
                let coefficient = next - quantized;
                quantized = next;
                if coefficient == 0 {
                    continue;
                }
                let index = i.clamp(0, source as i64 - 1) as usize;
                if result.taps.len() > start && result.taps.last().unwrap().index == index {
                    result.taps.last_mut().unwrap().weight += coefficient;
                } else {
                    result.taps.push(Tap {
                        index,
                        weight: coefficient,
                    });
                }
            }
            result.ranges.push(start..result.taps.len());
        }
        Ok(result)
    } // 특정 출력 픽셀에 필요한 원본 위치와 합이 1인 고정소수점 계수를 반환합니다.
    pub fn at(&self, output: usize) -> &[Tap] {
        &self.taps[self.ranges[output].clone()]
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    // 극단적인 확대·축소·홀수 크기에서도 상수 색과 원본 경계를 보존합니다.
    #[test]
    fn normalized_and_bounded_weights() {
        for (source, target) in [(1, 32768), (32768, 1), (13, 7), (7, 13), (3, 3)] {
            let axis = Axis::new(source, target).unwrap();
            for x in 0..target {
                assert_eq!(axis.at(x).iter().map(|tap| tap.weight).sum::<u32>(), UNIT);
                assert!(axis.at(x).iter().all(|tap| tap.index < source));
            }
        }
    }
}
