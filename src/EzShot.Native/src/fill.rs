use crate::{ALLOCATION, Cancel, INVALID, boundary, buffer_length, check_cancel};

#[derive(Clone, Copy)]
struct Run {
    left: usize,
    right: usize,
    y: usize,
}

// BGRA 사전 곱셈 색을 원래 RGB와 알파로 복원합니다.
fn color(pixels: &[u8], i: usize) -> [u8; 4] {
    let a = pixels[i + 3] as u32;
    if a == 0 {
        return [0; 4];
    }
    [
        ((pixels[i] as u32 * 255 + a / 2) / a).min(255) as u8,
        ((pixels[i + 1] as u32 * 255 + a / 2) / a).min(255) as u8,
        ((pixels[i + 2] as u32 * 255 + a / 2) / a).min(255) as u8,
        a as u8,
    ]
}

// 원래 픽셀과 색 차이·선택 마스크를 함께 검사합니다.
#[expect(
    clippy::too_many_arguments,
    reason = "원본 채우기 연산의 버퍼·좌표·취소 계약을 직접 대조할 수 있도록 유지합니다."
)]
fn matches(
    p: &[u8],
    mask: &[u8],
    stride: usize,
    mask_stride: usize,
    x: usize,
    y: usize,
    seed: [u8; 4],
    tolerance: u8,
) -> bool {
    if mask[y * mask_stride + x] == 0 {
        return false;
    }
    let i = y * stride + x * 4;
    let a = p[i + 3];
    if seed[3] == 0 || a == 0 {
        return seed[3] == a;
    }
    if a.abs_diff(seed[3]) > tolerance {
        return false;
    }
    let candidate = color(p, i);
    (0..3).all(|c| candidate[c].abs_diff(seed[c]) <= tolerance)
}

// 원본과 같은 정수 반올림으로 색을 합성하고 실제 변경 여부를 반환합니다.
fn paint(p: &mut [u8], i: usize, fill: [u8; 4]) -> u64 {
    let a = fill[3] as u32;
    let inverse = 255 - a;
    let result = [
        ((fill[0] as u32 * a + p[i] as u32 * inverse + 127) / 255) as u8,
        ((fill[1] as u32 * a + p[i + 1] as u32 * inverse + 127) / 255) as u8,
        ((fill[2] as u32 * a + p[i + 2] as u32 * inverse + 127) / 255) as u8,
        (a + (p[i + 3] as u32 * inverse + 127) / 255) as u8,
    ];
    let changed = u64::from(p[i..i + 4] != result);
    p[i..i + 4].copy_from_slice(&result);
    changed
}

// 가로 연결 구간을 한 번만 방문하여 재귀와 중복 채우기를 피합니다.
#[expect(
    clippy::too_many_arguments,
    reason = "원본 채우기 연산의 버퍼·좌표·취소 계약을 직접 대조할 수 있도록 유지합니다."
)]
fn visit(
    p: &mut [u8],
    mask: &mut [u8],
    width: usize,
    stride: usize,
    mask_stride: usize,
    x: usize,
    y: usize,
    seed: [u8; 4],
    tolerance: u8,
    fill: [u8; 4],
    changed: &mut u64,
) -> Run {
    let mut left = x;
    let mut right = x;
    while left > 0 && matches(p, mask, stride, mask_stride, left - 1, y, seed, tolerance) {
        left -= 1;
    }
    while right + 1 < width && matches(p, mask, stride, mask_stride, right + 1, y, seed, tolerance)
    {
        right += 1;
    }
    for column in left..=right {
        mask[y * mask_stride + column] = 0;
        *changed += paint(p, y * stride + column * 4, fill);
    }
    Run { left, right, y }
}

// 검증된 픽셀·마스크의 전체 또는 연결 영역을 원본 알고리듬과 같은 순서로 채웁니다.
#[expect(
    clippy::too_many_arguments,
    reason = "원본 채우기 연산의 버퍼·좌표·취소 계약을 직접 대조할 수 있도록 유지합니다."
)]
pub(crate) fn apply(
    p: &mut [u8],
    mask: &mut [u8],
    width: usize,
    height: usize,
    stride: usize,
    mask_stride: usize,
    x: usize,
    y: usize,
    fill: [u8; 4],
    tolerance: u8,
    contiguous: bool,
    cancel: Cancel,
    context: usize,
    changed: &mut u64,
) -> Result<(), i32> {
    check_cancel(cancel, context)?;
    if fill[3] == 0 || mask[y * mask_stride + x] == 0 {
        return Ok(());
    }
    let seed = color(p, y * stride + x * 4);
    if !contiguous {
        for row in 0..height {
            check_cancel(cancel, context)?;
            for column in 0..width {
                if matches(p, mask, stride, mask_stride, column, row, seed, tolerance) {
                    *changed += paint(p, row * stride + column * 4, fill);
                }
            }
        }
        return Ok(());
    }
    let mut pending = Vec::new();
    pending.try_reserve(1).map_err(|_| ALLOCATION)?;
    pending.push(visit(
        p,
        mask,
        width,
        stride,
        mask_stride,
        x,
        y,
        seed,
        tolerance,
        fill,
        changed,
    ));
    while let Some(run) = pending.pop() {
        check_cancel(cancel, context)?;
        for row in [
            run.y.checked_sub(1),
            run.y.checked_add(1).filter(|v| *v < height),
        ]
        .into_iter()
        .flatten()
        {
            let mut column = run.left;
            while column <= run.right {
                if !matches(p, mask, stride, mask_stride, column, row, seed, tolerance) {
                    column += 1;
                    continue;
                }
                let next = visit(
                    p,
                    mask,
                    width,
                    stride,
                    mask_stride,
                    column,
                    row,
                    seed,
                    tolerance,
                    fill,
                    changed,
                );
                if 12u64 * width as u64 * height as u64 + 24 * (pending.len() as u64 + 1)
                    > 512 * 1024 * 1024
                {
                    return Err(5);
                }
                pending.try_reserve(1).map_err(|_| ALLOCATION)?;
                pending.push(next);
                column = next.right + 1;
            }
        }
    }
    Ok(())
}

// 호출자 소유 BGRA·마스크를 동기적으로 빌리고 길이·겹침·출력 포인터를 검사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_bucket_fill(
    pixels: *mut u8,
    pixel_len: usize,
    mask: *mut u8,
    mask_len: usize,
    width: u32,
    height: u32,
    stride: u32,
    mask_stride: u32,
    x: u32,
    y: u32,
    bgra: u32,
    tolerance: u32,
    contiguous: u32,
    cancel: Cancel,
    context: usize,
    changed: *mut u64,
) -> i32 {
    boundary(|| {
        if pixels.is_null()
            || mask.is_null()
            || changed.is_null()
            || !(changed as usize).is_multiple_of(align_of::<u64>())
            || tolerance > 255
            || contiguous > 1
            || x >= width
            || y >= height
        {
            return Err(INVALID);
        }
        let required = buffer_length(width as usize, height as usize, stride as usize, 4)?;
        let mask_required =
            buffer_length(width as usize, height as usize, mask_stride as usize, 1)?;
        if pixel_len < required || mask_len < mask_required {
            return Err(INVALID);
        }
        let p_end = (pixels as usize).checked_add(required).ok_or(INVALID)?;
        let m_end = (mask as usize).checked_add(mask_required).ok_or(INVALID)?;
        if (pixels as usize) < m_end && (mask as usize) < p_end {
            return Err(INVALID);
        }
        let c = changed as usize;
        let c_end = c.checked_add(size_of::<u64>()).ok_or(INVALID)?;
        if (c < p_end && (pixels as usize) < c_end) || (c < m_end && (mask as usize) < c_end) {
            return Err(INVALID);
        }
        let mut count = 0;
        // 길이와 포인터의 비중첩을 확인했고 호출 동안만 가변 슬라이스를 사용합니다.
        let result = unsafe {
            apply(
                std::slice::from_raw_parts_mut(pixels, required),
                std::slice::from_raw_parts_mut(mask, mask_required),
                width as usize,
                height as usize,
                stride as usize,
                mask_stride as usize,
                x as usize,
                y as usize,
                bgra.to_le_bytes(),
                tolerance as u8,
                contiguous != 0,
                cancel,
                context,
                &mut count,
            )
        };
        unsafe {
            *changed = count;
        }
        result
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 불연결된 동일 색은 연결 모드에서 보존하고 전체 모드에서 함께 채웁니다.
    #[test]
    fn connected_and_global() {
        for contiguous in [false, true] {
            let mut pixels = vec![0u8; 3 * 4];
            pixels[4..8].copy_from_slice(&[255, 255, 255, 255]);
            let mut mask = vec![255; 3];
            let mut changed = 0;
            apply(
                &mut pixels,
                &mut mask,
                3,
                1,
                12,
                3,
                0,
                0,
                [0, 0, 255, 255],
                0,
                contiguous,
                None,
                0,
                &mut changed,
            )
            .unwrap();
            assert_eq!(changed, if contiguous { 1 } else { 2 });
            assert_eq!(&pixels[4..8], &[255, 255, 255, 255]);
        }
    }

    // 취소된 호출은 픽셀을 변경하기 전에 중단합니다.
    #[test]
    fn cancellation_keeps_pixels() {
        // 검사 호출에서 항상 취소 상태를 반환합니다.
        extern "C" fn cancelled(_: usize) -> i32 {
            1
        }
        let mut pixels = vec![0; 4];
        let mut mask = vec![255];
        let mut changed = 0;
        assert_eq!(
            apply(
                &mut pixels,
                &mut mask,
                1,
                1,
                4,
                1,
                0,
                0,
                [0, 0, 255, 255],
                0,
                true,
                Some(cancelled),
                0,
                &mut changed
            ),
            Err(crate::CANCELLED)
        );
        assert_eq!(pixels, [0; 4]);
    }
}
