use super::{
    Frame, Plane, check_cancel,
    parameters::Parameters,
    plane::{Entropy, Rows},
    slice::Slice,
};
use crate::container::{Error, Result};
use std::sync::atomic::AtomicBool;

impl Frame {
    // 원본 비트 수와 색 표본 간격을 유지하는 출력 평면만 할당합니다.
    pub(super) fn new(width: usize, height: usize, parameters: &Parameters) -> Result<Self> {
        let mut planes = Vec::new();
        for index in 0..1 + 2 * usize::from(parameters.chroma) + usize::from(parameters.alpha) {
            let subsampled = !parameters.rgb && parameters.chroma && (index == 1 || index == 2);
            let width = if subsampled {
                width.div_ceil(1 << parameters.shift_x)
            } else {
                width
            };
            let height = if subsampled {
                height.div_ceil(1 << parameters.shift_y)
            } else {
                height
            };
            let mut pixels = Vec::new();
            pixels
                .try_reserve_exact(width * height)
                .map_err(|_| Error::Limit)?;
            pixels.resize(width * height, 0);
            planes.push(Plane {
                width,
                height,
                pixels,
            });
        }
        Ok(Self {
            planes,
            rgb: parameters.rgb,
            bits: parameters.bits,
            chroma: parameters.chroma,
            alpha: parameters.alpha,
            shift_x: parameters.shift_x,
            shift_y: parameters.shift_y,
        })
    }

    // 분할 영역의 예측은 독립적으로 복원하되 문맥 상태는 프레임 사이에서 유지합니다.
    pub(super) fn decode_slice(
        &mut self,
        parameters: &Parameters,
        slice: &mut Slice,
        entropy: &mut Entropy<'_, '_>,
        cancel: &AtomicBool,
        origin: (usize, usize),
    ) -> Result<()> {
        if parameters.rgb {
            return self.decode_rgb(parameters, slice, entropy, cancel, origin);
        }
        for (index, plane) in self.planes.iter_mut().enumerate() {
            let chroma = parameters.chroma && (index == 1 || index == 2);
            let context = if index == 0 {
                0
            } else if chroma || !parameters.chroma {
                1
            } else {
                2
            };
            let header = &slice.header;
            let (x, y, width, height) = if chroma {
                (
                    (header.x >> parameters.shift_x) - (origin.0 >> parameters.shift_x),
                    (header.y >> parameters.shift_y) - (origin.1 >> parameters.shift_y),
                    header.width.div_ceil(1 << parameters.shift_x),
                    header.height.div_ceil(1 << parameters.shift_y),
                )
            } else {
                (
                    header.x - origin.0,
                    header.y - origin.1,
                    header.width,
                    header.height,
                )
            };
            if x + width > plane.width || y + height > plane.height {
                return Err(Error::Invalid("FFV1 색 평면 영역"));
            }
            let mut rows = Rows::new(width)?;
            let mut run_index = 0;
            let quant = &parameters.quantization[header.quantization[context]];
            for row in y..y + height {
                check_cancel(cancel)?;
                let values = rows.decode(
                    entropy,
                    &mut slice.contexts[context],
                    quant,
                    parameters.bits,
                    parameters.bits == 16 && parameters.coder != 0,
                    &mut run_index,
                )?;
                for (target, value) in plane.pixels
                    [row * plane.width + x..row * plane.width + x + width]
                    .iter_mut()
                    .zip(values)
                {
                    *target = *value as u16;
                }
            }
        }
        Ok(())
    }

    // 가역 색 변환을 정수로 되돌리고 기존 9~15비트 RGB 예외도 원본 순서로 복원합니다.
    fn decode_rgb(
        &mut self,
        parameters: &Parameters,
        slice: &mut Slice,
        entropy: &mut Entropy<'_, '_>,
        cancel: &AtomicBool,
        origin: (usize, usize),
    ) -> Result<()> {
        let header = &slice.header;
        let width = header.width;
        let mut rows = (0..self.planes.len())
            .map(|_| Rows::new(width))
            .collect::<Result<Vec<_>>>()?;
        let mut run_index = 0;
        let mask = (1i32 << parameters.bits) - 1;
        let swap = parameters.bits > 8 && parameters.bits < 16 && !parameters.alpha;
        for y in header.y - origin.1..header.y - origin.1 + header.height {
            check_cancel(cancel)?;
            let mut decoded = Vec::with_capacity(rows.len());
            for (index, row) in rows.iter_mut().enumerate() {
                let context = index.div_ceil(2);
                let quant = &parameters.quantization[header.quantization[context]];
                decoded.push(row.decode(
                    entropy,
                    &mut slice.contexts[context],
                    quant,
                    parameters.bits + 1,
                    false,
                    &mut run_index,
                )?);
            }
            for x in 0..width {
                let b = decoded[1][x] - (1 << parameters.bits);
                let r = decoded[2][x] - (1 << parameters.bits);
                let g = decoded[0][x] - ((b + r) >> 2);
                let offset = y * self.planes[0].width + header.x - origin.0 + x;
                self.planes[usize::from(swap)].pixels[offset] = (g & mask) as u16;
                self.planes[usize::from(!swap)].pixels[offset] = ((b + g) & mask) as u16;
                self.planes[2].pixels[offset] = ((r + g) & mask) as u16;
                if parameters.alpha {
                    self.planes[3].pixels[offset] = (decoded[3][x] & mask) as u16;
                }
            }
        }
        Ok(())
    }
}
