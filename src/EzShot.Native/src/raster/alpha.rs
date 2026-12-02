use super::{Geometry, Layout, RowCache, Transform, axis::Axis};
use crate::{Cancel, INVALID, check_cancel};

pub(super) struct AlphaPlan {
    geometry: Geometry,
    horizontal: Axis,
    vertical: Axis,
    cache: RowCache,
}
impl AlphaPlan {
    // 영상 알파를 색상과 별도 평면으로 보간해 독립 알파 출력 규약을 유지합니다.
    pub fn new(source: Layout, request: Transform) -> Result<Self, i32> {
        let geometry = Geometry::new(source, request)?;
        let horizontal = Axis::video_precision(geometry.width, request.width as usize, 14)?;
        let vertical = Axis::video_precision(geometry.height, request.height as usize, 12)?;
        let count = vertical
            .ranges
            .iter()
            .map(|range| range.len())
            .max()
            .unwrap_or(1)
            .min(64);
        let cache = RowCache::new(request.width as usize, count)?;
        Ok(Self {
            geometry,
            horizontal,
            vertical,
            cache,
        })
    }
    // 제한된 수평 행 캐시를 재사용하고 세로 필터 마지막에만 알파를 8비트로 반올림합니다.
    pub fn render(
        &mut self,
        source: &[u8],
        output: &mut [u8],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        let g = &self.geometry;
        let w = g.output.width as usize;
        if source.len() < g.source.length()? || output.len() < g.output.length()? {
            return Err(INVALID);
        }
        self.cache.keys.fill(usize::MAX);
        if g.width == w && g.height == g.output.height as usize {
            for y in 0..g.output.height as usize {
                check_cancel(cancel, context)?;
                for x in 0..w {
                    output[y * g.output.stride as usize + x * 4 + 3] = source[g.offset(x, y) + 3];
                }
            }
            return Ok(());
        }
        for y in 0..g.output.height as usize {
            check_cancel(cancel, context)?;
            self.cache.sum.fill(0);
            for tap in self.vertical.at(y) {
                check_cancel(cancel, context)?;
                let slot = tap.index % self.cache.keys.len();
                let row = &mut self.cache.rows[slot * w * 4..(slot + 1) * w * 4];
                if self.cache.keys[slot] != tap.index {
                    for x in 0..w {
                        let sum: u32 = self
                            .horizontal
                            .at(x)
                            .iter()
                            .map(|h| {
                                let alpha = source[g.offset(h.index, tap.index) + 3] as u32;
                                ((alpha << 6) | (alpha >> 2)) * h.weight
                            })
                            .sum();
                        row[x * 4] = sum >> 13;
                    }
                    self.cache.keys[slot] = tap.index;
                }
                for x in 0..w {
                    self.cache.sum[x * 4] += row[x * 4] as u64 * tap.weight as u64;
                }
            }
            for x in 0..w {
                output[y * g.output.stride as usize + x * 4 + 3] =
                    ((self.cache.sum[x * 4] + (1 << 18)) >> 19).min(255) as u8;
            }
        }
        Ok(())
    }
}
