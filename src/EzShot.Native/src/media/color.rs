use crate::{CANCELLED, INVALID};

use std::sync::atomic::{AtomicBool, Ordering};

#[derive(Clone, Copy, PartialEq, Eq)]
pub(crate) struct ColorTransform {
    y_offset: i32,
    y_scale: i32,
    red_v: i32,
    blue_u: i32,
    green_u: i32,
    green_v: i32,
}
impl ColorTransform {
    // 보간된 세 평면을 마지막에 색 변환하며 범위 밖 신호도 기존 출력과 동일하게 제한합니다.
    pub(crate) fn pixel_planar_fixed(&self, y: i64, u: i64, v: i64) -> [u8; 4] {
        let coefficient = |value: i32| (value as i64 + 4) >> 3;
        let y = (y - ((self.y_offset as i64) << 9)) * coefficient(self.y_scale) + (1 << 21);
        let u = u - (128 << 9);
        let v = v - (128 << 9);
        let value = |value: i64| ((value as i32).clamp(0, (1 << 30) - 1) >> 22) as u8;
        [
            value(y + u * coefficient(self.blue_u)),
            value(y + u * coefficient(-self.green_u) + v * coefficient(-self.green_v)),
            value(y + v * coefficient(self.red_v)),
            255,
        ]
    }
    // 원본의 색 행렬과 범위를 고정소수점 계수로 준비하며 미지정 행렬은 기존 BT.601 기준을 씁니다.
    pub(crate) fn new(matrix: u32, full_range: bool) -> Result<Self, i32> {
        let (kr, kb) = match matrix {
            0 | 2 => (0.299, 0.114),
            1 => (0.2126, 0.0722),
            3 => (0.212, 0.087),
            4 | 5 => (0.2627, 0.0593),
            _ => return Err(INVALID),
        };
        let kg = 1.0 - kr - kb;
        let chroma_scale = if full_range { 1.0 } else { 255.0 / 224.0 };
        let fixed = |value: f64| (value * 65536.0).round() as i32;
        Ok(Self {
            y_offset: if full_range { 0 } else { 16 },
            y_scale: fixed(if full_range { 1.0 } else { 255.0 / 219.0 }),
            red_v: fixed(2.0 * (1.0 - kr) * chroma_scale),
            blue_u: fixed(2.0 * (1.0 - kb) * chroma_scale),
            green_u: fixed(2.0 * kb * (1.0 - kb) / kg * chroma_scale),
            green_v: fixed(2.0 * kr * (1.0 - kr) / kg * chroma_scale),
        })
    }

    // 축소한 YUV의 소수 정밀도를 유지한 채 마지막 단계에서만 8비트 BGRA로 반올림합니다.
    pub(crate) fn pixel_fixed(&self, y: u32, u: u32, v: u32) -> [u8; 4] {
        let l = (y as i64 - self.y_offset as i64 * 65536) * self.y_scale as i64 + (1 << 31);
        let u = u as i64 - 128 * 65536;
        let v = v as i64 - 128 * 65536;
        [
            ((l + u * self.blue_u as i64) >> 32).clamp(0, 255) as u8,
            ((l - u * self.green_u as i64 - v * self.green_v as i64) >> 32).clamp(0, 255) as u8,
            ((l + v * self.red_v as i64) >> 32).clamp(0, 255) as u8,
            255,
        ]
    }
    // 기존 영상 정수 경로처럼 3비트 입력과 13비트 색 계수의 곱을 성분별로 절삭합니다.
    pub(crate) fn pixel_video(&self, y: u32, u: u32, v: u32) -> [u8; 4] {
        let coefficient = |value: i32| ((value as i64 + 4) >> 3) as i32;
        let l = ((y as i32 - self.y_offset * 8) * coefficient(self.y_scale)) >> 16;
        let u = u as i32 - 128 * 8;
        let v = v as i32 - 128 * 8;
        [
            (l + ((u * coefficient(self.blue_u)) >> 16)).clamp(0, 255) as u8,
            (l + ((u * coefficient(-self.green_u)) >> 16)
                + ((v * coefficient(-self.green_v)) >> 16))
                .clamp(0, 255) as u8,
            (l + ((v * coefficient(self.red_v)) >> 16)).clamp(0, 255) as u8,
            255,
        ]
    }
    // 기존 마지막 행의 정수 색 표와 같은 색차 오프셋·휘도 반올림을 계산합니다.
    pub(crate) fn pixel_video_tail(&self, y: u32, u: u32, v: u32) -> [u8; 4] {
        self.pixel_planar_tail(y as i64, u.min(255) as i64, v.min(255) as i64)
    }
    // 삼차 보간의 범위 밖 색차도 마지막 색 포화 전에 보존하여 테두리 색을 유지합니다.
    pub(crate) fn pixel_planar_tail(&self, y: i64, u: i64, v: i64) -> [u8; 4] {
        let cy = self.y_scale as i64;
        let offset = |coefficient: i32, value: i64| {
            let step = (coefficient as i64 * 65536 + 32768) / cy;
            ((value.min(255) * step) >> 16) - (step >> 9)
        };
        let origin = if self.y_offset == 0 { 384 } else { 326 };
        let value = |delta: i64| {
            (((y + delta + origin) * cy - (384 + self.y_offset as i64) * 65536 + 32768) >> 16)
                .clamp(0, 255) as u8
        };
        [
            value(offset(self.blue_u, u)),
            value(offset(-self.green_u, u) + offset(-self.green_v, v)),
            value(offset(self.red_v, v)),
            255,
        ]
    }
    // NV12 표시 영역을 기존 무배율 영상의 성분별 절삭 규칙으로 변환하며 행마다 취소를 확인합니다.
    #[expect(
        clippy::too_many_arguments,
        reason = "픽셀 저장 크기와 표시 영역을 복사 없이 명시합니다."
    )]
    pub(super) fn convert(
        &self,
        input: &[u8],
        output: &mut [u8],
        width: usize,
        height: usize,
        stride: usize,
        storage_height: usize,
        x: usize,
        y: usize,
        cancelled: &AtomicBool,
    ) -> Result<(), i32> {
        let uv_start = stride.checked_mul(storage_height).ok_or(INVALID)?;
        let required = uv_start
            .checked_add(
                stride
                    .checked_mul(storage_height.div_ceil(2))
                    .ok_or(INVALID)?,
            )
            .ok_or(INVALID)?;
        if stride == 0
            || width == 0
            || height == 0
            || input.len() < required
            || output.len()
                != width
                    .checked_mul(height)
                    .and_then(|n| n.checked_mul(4))
                    .ok_or(INVALID)?
            || x.checked_add(width).ok_or(INVALID)?.div_ceil(2) * 2 > stride
            || y.checked_add(height).ok_or(INVALID)? > storage_height
        {
            return Err(INVALID);
        }
        let convert_row = |row: usize, pixels: &mut [u8]| -> Result<(), i32> {
            if cancelled.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            let luma = &input[(row + y) * stride + x..][..width];
            let uv = &input[uv_start + ((row + y) / 2) * stride..][..stride];
            for (column, pixel) in pixels.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                let offset = ((column + x) / 2) * 2;
                *pixel = self.pixel_video(
                    u32::from(luma[column]) * 8,
                    u32::from(uv[offset]) * 8,
                    u32::from(uv[offset + 1]) * 8,
                );
            }
            Ok(())
        };
        if width * height >= 262_144 {
            crate::work_pool::rows_mut(output, width * 4, convert_row)?;
        } else {
            for (row, pixels) in output.chunks_mut(width * 4).enumerate() {
                convert_row(row, pixels)?;
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // 제한·전체 범위의 검정·흰색과 행 패딩·표시 영역을 확인합니다.
    #[test]
    fn neutral_range_and_crop() {
        for full in [false, true] {
            let (black, white) = if full { (0, 255) } else { (16, 235) };
            let input = [1, black, white, 1, 1, black, white, 1, 128, 128, 128, 128];
            let mut output = [0; 16];
            ColorTransform::new(0, full)
                .unwrap()
                .convert(
                    &input,
                    &mut output,
                    2,
                    2,
                    4,
                    2,
                    1,
                    0,
                    &AtomicBool::new(false),
                )
                .unwrap();
            assert_eq!(
                output,
                [
                    0, 0, 0, 255, 255, 255, 255, 255, 0, 0, 0, 255, 255, 255, 255, 255
                ]
            );
        }
    }

    // 짧은 UV 평면과 취소 요청은 범위 밖 읽기나 픽셀 변경 없이 종료합니다.
    #[test]
    fn invalid_and_cancelled_input() {
        let transform = ColorTransform::new(2, false).unwrap();
        let mut output = [7; 16];
        assert_eq!(
            transform.convert(
                &[0; 5],
                &mut output,
                2,
                2,
                2,
                2,
                0,
                0,
                &AtomicBool::new(false)
            ),
            Err(INVALID)
        );
        assert_eq!(
            transform.convert(
                &[0; 6],
                &mut output,
                2,
                2,
                2,
                2,
                0,
                0,
                &AtomicBool::new(true)
            ),
            Err(CANCELLED)
        );
        assert_eq!(output, [7; 16]);
    }
}
