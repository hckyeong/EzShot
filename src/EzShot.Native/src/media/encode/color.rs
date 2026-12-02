use crate::{CANCELLED, INVALID};
use std::sync::atomic::{AtomicBool, Ordering};

// 위에서 아래로 저장한 BGRA를 제한 범위 BT.601 NV12로 변환하고 2×2 색차를 평균합니다.
pub(crate) fn nv12(
    bgra: &[u8],
    width: usize,
    height: usize,
    output: &mut [u8],
    cancel: &AtomicBool,
) -> Result<(), i32> {
    let area = width.checked_mul(height).ok_or(INVALID)?;
    if width == 0
        || height == 0
        || !width.is_multiple_of(2)
        || !height.is_multiple_of(2)
        || bgra.len() != area * 4
        || output.len() != area * 3 / 2
    {
        return Err(INVALID);
    }
    let (luma, chroma) = output.split_at_mut(area);
    crate::work_pool::rows_mut(luma, width, |row, line| {
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        let input = &bgra[row * width * 4..(row + 1) * width * 4];
        for (pixel, y) in input.as_chunks::<4>().0.iter().zip(line) {
            let b = i32::from(pixel[0]);
            let g = i32::from(pixel[1]);
            let r = i32::from(pixel[2]);
            *y = ((16829 * r + 33039 * g + 6416 * b + 32768) >> 16)
                .saturating_add(16)
                .clamp(16, 235) as u8;
        }
        Ok(())
    })?;
    crate::work_pool::rows_mut(chroma, width, |row, line| {
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        for (column, uv) in line.as_chunks_mut::<2>().0.iter_mut().enumerate() {
            let mut r = 0;
            let mut g = 0;
            let mut b = 0;
            for y in 0..2 {
                for x in 0..2 {
                    let at = ((row * 2 + y) * width + column * 2 + x) * 4;
                    b += i32::from(bgra[at]);
                    g += i32::from(bgra[at + 1]);
                    r += i32::from(bgra[at + 2]);
                }
            }
            uv[0] =
                (((-9714 * r - 19071 * g + 28784 * b + 131072) >> 18) + 128).clamp(16, 240) as u8;
            uv[1] =
                (((28784 * r - 24103 * g - 4681 * b + 131072) >> 18) + 128).clamp(16, 240) as u8;
        }
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    // 기본색의 제한 범위 값과 상하 방향을 외부 코덱 없이 확인합니다.
    #[test]
    fn primary_colors_and_orientation() {
        let cancel = AtomicBool::new(false);
        for (rgb, expected) in [
            ([0, 0, 0, 255], [16, 128, 128]),
            ([255, 255, 255, 255], [235, 128, 128]),
            ([0, 0, 255, 255], [81, 90, 240]),
            ([0, 255, 0, 255], [145, 54, 34]),
            ([255, 0, 0, 255], [41, 240, 110]),
        ] {
            let input = rgb.repeat(4);
            let mut output = [0; 6];
            nv12(&input, 2, 2, &mut output, &cancel).unwrap();
            assert_eq!(
                output,
                [
                    expected[0],
                    expected[0],
                    expected[0],
                    expected[0],
                    expected[1],
                    expected[2]
                ]
            );
        }
        let input = [[0, 0, 255, 255].repeat(4), [255, 0, 0, 255].repeat(4)].concat();
        let mut output = [0; 12];
        nv12(&input, 2, 4, &mut output, &cancel).unwrap();
        assert_eq!(&output[..4], &[81; 4]);
        assert_eq!(&output[4..8], &[41; 4]);
    }
}
