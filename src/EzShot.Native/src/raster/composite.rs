use super::{Layout, distinct};
use crate::{Cancel, INVALID, boundary, check_cancel};

// 기존 PNG의 단정밀도 정규화·알파 나눗셈 순서를 보존하며 제자리 독립 알파로 변환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_unpremultiply(
    pixels: *mut u8,
    capacity: usize,
    layout: Layout,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        let length = layout.length()?;
        if pixels.is_null() || capacity < length || layout.alpha != 1 {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let pixels = unsafe { std::slice::from_raw_parts_mut(pixels, length) };
        crate::work_pool::rows_mut(pixels, layout.stride as usize, |_, row| {
            check_cancel(cancel, context)?;
            for pixel in row[..layout.width as usize * 4].as_chunks_mut::<4>().0 {
                let a = pixel[3] as f32 * (1.0 / 255.0);
                let inverse = if a == 0.0 { 0.0 } else { 1.0 / a };
                for value in &mut pixel[..3] {
                    let normalized = (*value as f32 * (1.0 / 255.0) * inverse).min(1.0);
                    *value = (normalized * 255.0 + 0.5) as u8;
                }
            }
            Ok(())
        })
    })
}

// 프레임 전체를 지정한 미리 곱한 BGRA 배경으로 채우며 행 패딩은 보존합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_clear(
    output: *mut u8,
    capacity: usize,
    layout: Layout,
    bgra: u32,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        let length = layout.length()?;
        let color = bgra.to_le_bytes();
        if output.is_null()
            || capacity < length
            || layout.alpha != 1
            || color[..3].iter().any(|v| *v > color[3])
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let output = unsafe { std::slice::from_raw_parts_mut(output, length) };
        crate::work_pool::rows_mut(output, layout.stride as usize, |_, row| {
            check_cancel(cancel, context)?;
            for pixel in row[..layout.width as usize * 4].as_chunks_mut::<4>().0 {
                pixel.copy_from_slice(&color);
            }
            Ok(())
        })
    })
}

// 원본을 정수 위치에 미리 곱한 알파로 합성하고 캔버스 바깥은 추가 버퍼 없이 잘라냅니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_raster_overlay(
    source: *const u8,
    source_capacity: usize,
    source_layout: Layout,
    output: *mut u8,
    output_capacity: usize,
    output_layout: Layout,
    x: i32,
    y: i32,
    opacity: u32,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        let source_length = source_layout.length()?;
        let output_length = output_layout.length()?;
        if source_capacity < source_length
            || output_capacity < output_length
            || source_layout.alpha != 1
            || output_layout.alpha != 1
            || opacity > 255
        {
            return Err(INVALID);
        }
        distinct(source, source_length, output, output_length)?;
        check_cancel(cancel, context)?;
        let left = (x as i64).max(0).min(output_layout.width as i64) as usize;
        let top = (y as i64).max(0).min(output_layout.height as i64) as usize;
        let right = (x as i64 + source_layout.width as i64)
            .max(0)
            .min(output_layout.width as i64) as usize;
        let bottom = (y as i64 + source_layout.height as i64)
            .max(0)
            .min(output_layout.height as i64) as usize;
        if left >= right || top >= bottom || opacity == 0 {
            return Ok(());
        }
        let source = unsafe { std::slice::from_raw_parts(source, source_length) };
        let output = unsafe { std::slice::from_raw_parts_mut(output, output_length) };
        let stride = output_layout.stride as usize;
        crate::work_pool::rows_mut(
            &mut output[top * stride..bottom * stride],
            stride,
            |row_index, row| {
                check_cancel(cancel, context)?;
                let sy = (top as i64 + row_index as i64 - y as i64) as usize;
                let sx = (left as i64 - x as i64) as usize;
                let offset = sy * source_layout.stride as usize + sx * 4;
                for (src, dst) in source[offset..offset + (right - left) * 4]
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .zip(row[left * 4..right * 4].as_chunks_mut::<4>().0)
                {
                    let alpha = (src[3] as u32 * opacity + 127) / 255;
                    if alpha == 0 {
                        continue;
                    }
                    let inverse = 255 - alpha;
                    for c in 0..4 {
                        let foreground = (src[c].min(src[3]) as u32 * opacity + 127) / 255;
                        dst[c] =
                            (foreground + (dst[c] as u32 * inverse + 127) / 255).min(255) as u8;
                    }
                }
                Ok(())
            },
        )
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    // 반올림 경계·투명색·패딩·잘못된 용량을 검사해 제자리 변환의 버퍼 계약을 보존합니다.
    #[test]
    fn unpremultiply_validates_buffer_and_preserves_padding() {
        let layout = Layout {
            width: 3,
            height: 1,
            stride: 15,
            alpha: 1,
        };
        let mut pixels = [65, 41, 10, 102, 14, 10, 84, 84, 9, 13, 20, 0, 91, 92, 93];
        let previous = pixels;
        assert_eq!(
            unsafe { ezshot_raster_unpremultiply(pixels.as_mut_ptr(), 14, layout, None, 0) },
            INVALID
        );
        assert_eq!(pixels, previous);
        assert_eq!(
            unsafe { ezshot_raster_unpremultiply(pixels.as_mut_ptr(), 15, layout, None, 0) },
            0
        );
        assert_eq!(
            pixels,
            [163, 102, 25, 102, 43, 30, 255, 84, 0, 0, 0, 0, 91, 92, 93]
        );
    }

    // 정상·음수·범위 밖 배치의 알파 합성과 행 패딩을 확인합니다.
    #[test]
    fn clipped_overlay_and_clear_preserve_padding() {
        let layout = Layout {
            width: 3,
            height: 2,
            stride: 15,
            alpha: 1,
        };
        let mut output = vec![99; 30];
        assert_eq!(
            unsafe { ezshot_raster_clear(output.as_mut_ptr(), 30, layout, 0xff204080, None, 0) },
            0
        );
        assert_eq!(&output[..4], &[128, 64, 32, 255]);
        assert_eq!(&output[12..15], &[99; 3]);
        let source = [0, 0, 128, 128].repeat(4);
        let source_layout = Layout {
            width: 2,
            height: 2,
            stride: 8,
            alpha: 1,
        };
        assert_eq!(
            unsafe {
                ezshot_raster_overlay(
                    source.as_ptr(),
                    16,
                    source_layout,
                    output.as_mut_ptr(),
                    30,
                    layout,
                    -1,
                    1,
                    255,
                    None,
                    0,
                )
            },
            0
        );
        assert_eq!(&output[15..19], &[64, 32, 144, 255]);
        assert_eq!(&output[19..23], &[128, 64, 32, 255]);
        assert_eq!(&output[27..30], &[99; 3]);
        let previous = output.clone();
        assert_eq!(
            unsafe {
                ezshot_raster_overlay(
                    source.as_ptr(),
                    16,
                    source_layout,
                    output.as_mut_ptr(),
                    30,
                    layout,
                    i32::MAX,
                    i32::MIN,
                    255,
                    None,
                    0,
                )
            },
            0
        );
        assert_eq!(output, previous);
        assert_eq!(
            unsafe {
                ezshot_raster_overlay(
                    output.as_ptr(),
                    30,
                    layout,
                    output.as_mut_ptr(),
                    30,
                    layout,
                    0,
                    0,
                    255,
                    None,
                    0,
                )
            },
            INVALID
        );
        assert_eq!(output, previous);
    }

    // 반투명 배경과 전역 불투명도는 독립적인 부동소수점 기준식과 한 단계 이내로 일치합니다.
    #[test]
    fn alpha_over_matches_reference() {
        let layout = Layout {
            width: 1,
            height: 1,
            stride: 4,
            alpha: 1,
        };
        for alpha in [0u8, 1, 63, 128, 254, 255] {
            for opacity in [0u32, 1, 127, 255] {
                let source = [alpha / 3, alpha / 2, alpha, alpha];
                let mut output = [13u8, 35, 78, 91];
                let expected = std::array::from_fn::<_, 4, _>(|c| {
                    let foreground = source[c] as f64 * opacity as f64 / 255.;
                    let coverage = alpha as f64 * opacity as f64 / 255. / 255.;
                    (foreground + output[c] as f64 * (1. - coverage)).round() as u8
                });
                assert_eq!(
                    unsafe {
                        ezshot_raster_overlay(
                            source.as_ptr(),
                            4,
                            layout,
                            output.as_mut_ptr(),
                            4,
                            layout,
                            0,
                            0,
                            opacity,
                            None,
                            0,
                        )
                    },
                    0
                );
                for c in 0..4 {
                    assert!(output[c].abs_diff(expected[c]) <= 1);
                }
                assert!(output[..3].iter().all(|v| *v <= output[3]));
            }
        }
    }
}
