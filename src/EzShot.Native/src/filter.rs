use crate::{Cancel, INVALID, boundary, buffer_length, check_cancel};

// 기존 엔진과 같은 8개 작업 상한으로 큰 영역만 병렬 처리합니다.
fn rows(
    count: usize,
    pixels: usize,
    cancel: Cancel,
    context: usize,
    action: impl Fn(usize) + Sync + Send,
) -> Result<(), i32> {
    let cpus = std::thread::available_parallelism().map_or(1, |n| n.get());
    if pixels < 262_144 || cpus < 2 {
        for row in 0..count {
            check_cancel(cancel, context)?;
            action(row);
        }
    } else {
        crate::work_pool::rows(count, |row| {
            check_cancel(cancel, context)?;
            action(row);
            Ok(())
        })?;
    }
    Ok(())
}

// 기존 FFmpeg 호환 재귀 흐림 계수를 같은 단정도 곱셈 순서로 계산합니다.
fn coefficients(sigma: f64) -> (f32, f32, f32) {
    let single = sigma as f32;
    let lambda = (single * single) as f64 / 2.;
    let nu = (1. + 2. * lambda - (1. + 4. * lambda).sqrt()) / (2. * lambda);
    (nu as f32, (1. / (1. - nu)) as f32, (nu / lambda) as f32)
}

// 독점 행 또는 열의 경계를 연장하여 양방향 누적을 수행합니다.
unsafe fn line(plane: *mut f32, start: usize, step: usize, count: usize, nu: f32, boundary: f32) {
    // 호출자는 겹치지 않는 행·열 구간과 유효 길이를 보장합니다.
    unsafe {
        *plane.add(start) *= boundary;
        let end = start + (count - 1) * step;
        for position in 1..count {
            let i = start + position * step;
            *plane.add(i) += nu * *plane.add(i - step);
        }
        *plane.add(end) *= boundary;
        for position in (0..count - 1).rev() {
            let i = start + position * step;
            *plane.add(i) += nu * *plane.add(i + step);
        }
    }
}

// AVX2 가능 CPU에서 인접 8열을 함께 계산하되 FMA를 사용하지 않아 반올림 순서를 보존합니다.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn columns_avx2(
    p: *mut f32,
    width: usize,
    height: usize,
    left: usize,
    right: usize,
    nu: f32,
    boundary: f32,
) {
    use std::arch::x86_64::*;
    // 각 작업은 별도 열 블록을 소유하며 모든 벡터는 검증된 끝 열 안에 있습니다.
    unsafe {
        let end = left + (right - left) / 8 * 8;
        let n = _mm256_set1_ps(nu);
        let b = _mm256_set1_ps(boundary);
        for x in (left..end).step_by(8) {
            _mm256_storeu_ps(p.add(x), _mm256_mul_ps(_mm256_loadu_ps(p.add(x)), b));
        }
        for y in 1..height {
            for x in (left..end).step_by(8) {
                let i = y * width + x;
                _mm256_storeu_ps(
                    p.add(i),
                    _mm256_add_ps(
                        _mm256_loadu_ps(p.add(i)),
                        _mm256_mul_ps(n, _mm256_loadu_ps(p.add(i - width))),
                    ),
                );
            }
        }
        let last = (height - 1) * width;
        for x in (left..end).step_by(8) {
            _mm256_storeu_ps(
                p.add(last + x),
                _mm256_mul_ps(_mm256_loadu_ps(p.add(last + x)), b),
            );
        }
        for y in (0..height - 1).rev() {
            for x in (left..end).step_by(8) {
                let i = y * width + x;
                _mm256_storeu_ps(
                    p.add(i),
                    _mm256_add_ps(
                        _mm256_loadu_ps(p.add(i)),
                        _mm256_mul_ps(n, _mm256_loadu_ps(p.add(i + width))),
                    ),
                );
            }
        }
        for x in end..right {
            line(p, x, width, height, nu, boundary);
        }
    }
}

// 지원하지 않는 CPU에서도 같은 연산 규칙으로 열을 처리합니다.
unsafe fn columns(
    p: *mut f32,
    width: usize,
    height: usize,
    left: usize,
    right: usize,
    nu: f32,
    boundary: f32,
) {
    #[cfg(target_arch = "x86_64")]
    if std::is_x86_feature_detected!("avx2") {
        unsafe {
            columns_avx2(p, width, height, left, right, nu, boundary);
        }
        return;
    }
    for x in left..right {
        unsafe {
            line(p, x, width, height, nu, boundary);
        }
    }
}

// 검증된 별도 입출력 버퍼에서 모자이크·흐림을 처리하고 마스크 알파를 보존합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_video_filter(
    input: *mut u8,
    input_len: usize,
    width: u32,
    height: u32,
    mask: *mut u8,
    mask_len: usize,
    mask_width: u32,
    mask_height: u32,
    mask_stride: u32,
    ox: u32,
    oy: u32,
    kind: u32,
    block_width: u32,
    block_height: u32,
    sigma_x: f64,
    sigma_y: f64,
    scratch: *mut f32,
    scratch_len: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    unsafe {
        filter(
            input,
            input_len,
            width,
            height,
            mask,
            mask_len,
            mask_width,
            mask_height,
            mask_stride,
            ox,
            oy,
            kind,
            block_width,
            block_height,
            sigma_x,
            sigma_y,
            scratch,
            scratch_len,
            cancel,
            context,
            true,
        )
    }
}

// 동일 필터 수식을 이미지의 미리 곱한 알파와 영상의 독립 알파 버퍼에 각각 적용합니다.
#[expect(
    clippy::too_many_arguments,
    reason = "기존 C ABI의 버퍼 검증과 필터 규약을 한 구현으로 공유합니다."
)]
pub(crate) unsafe fn filter(
    input: *mut u8,
    input_len: usize,
    width: u32,
    height: u32,
    mask: *mut u8,
    mask_len: usize,
    mask_width: u32,
    mask_height: u32,
    mask_stride: u32,
    ox: u32,
    oy: u32,
    kind: u32,
    block_width: u32,
    block_height: u32,
    sigma_x: f64,
    sigma_y: f64,
    scratch: *mut f32,
    scratch_len: usize,
    cancel: Cancel,
    context: usize,
    premultiplied: bool,
) -> i32 {
    boundary(|| {
        let w = width as usize;
        let h = height as usize;
        let mw = mask_width as usize;
        let mh = mask_height as usize;
        if input.is_null()
            || mask.is_null()
            || kind > 1
            || !sigma_x.is_finite()
            || !sigma_y.is_finite()
            || !(0.01..=1024.).contains(&sigma_x)
            || !(0.01..=1024.).contains(&sigma_y)
            || !(1..=1024).contains(&block_width)
            || !(1..=1024).contains(&block_height)
            || ox as usize + mw > w
            || oy as usize + mh > h
        {
            return Err(INVALID);
        }
        let required = buffer_length(w, h, w.checked_mul(4).ok_or(INVALID)?, 4)?;
        let mask_required = buffer_length(mw, mh, mask_stride as usize, 4)?;
        if input_len < required || mask_len < mask_required {
            return Err(INVALID);
        }
        if kind == 1
            && (scratch.is_null() || scratch_len < w * h || !(scratch as usize).is_multiple_of(4))
        {
            return Err(INVALID);
        }
        let ip = input as usize;
        let mp = mask as usize;
        let sp = scratch as usize;
        let ie = ip.checked_add(required).ok_or(INVALID)?;
        let me = mp.checked_add(mask_required).ok_or(INVALID)?;
        if ip < me && mp < ie {
            return Err(INVALID);
        }
        if kind == 1 {
            let se = sp.checked_add(w * h * 4).ok_or(INVALID)?;
            if (sp < ie && ip < se) || (sp < me && mp < se) {
                return Err(INVALID);
            }
        }
        // 각 단계의 병렬 작업은 별도 행·블록을 소유하고 종료 후에 다음 단계를 시작합니다.
        if premultiplied {
            rows(h, w * h, cancel, context, |y| unsafe {
                let p = ip as *mut u8;
                for i in (y * w * 4..(y + 1) * w * 4).step_by(4) {
                    let a = *p.add(i + 3) as u32;
                    if a == 0 || a == 255 {
                        continue;
                    }
                    for c in 0..3 {
                        *p.add(i + c) = ((*p.add(i + c) as u32 * 255 + a / 2) / a).min(255) as u8;
                    }
                }
            })?;
        }
        if kind == 0 {
            let bw = block_width as usize;
            let bh = block_height as usize;
            rows(h.div_ceil(bh), w * h, cancel, context, |row| unsafe {
                let p = ip as *mut u8;
                let y = row * bh;
                let bottom = h.min(y + bh);
                for x in (0..w).step_by(bw) {
                    let right = w.min(x + bw);
                    let count = ((bottom - y) * (right - x)) as u32;
                    let mut sum = [0u32; 3];
                    for yy in y..bottom {
                        for xx in x..right {
                            let i = (yy * w + xx) * 4;
                            for (c, value) in sum.iter_mut().enumerate() {
                                *value += *p.add(i + c) as u32;
                            }
                        }
                    }
                    let rgb = sum.map(|v| (v / count) as u8);
                    for yy in y..bottom {
                        for xx in x..right {
                            let i = (yy * w + xx) * 4;
                            for (c, value) in rgb.iter().enumerate() {
                                *p.add(i + c) = *value;
                            }
                        }
                    }
                }
            })?;
        } else {
            let (hn, hb, hs) = coefficients(sigma_x);
            let (vn, vb, vs) = coefficients(sigma_y);
            let scale = hs * vs;
            for c in 0..3 {
                check_cancel(cancel, context)?;
                rows(h, w * h, cancel, context, |y| unsafe {
                    let p = ip as *mut u8;
                    let plane = sp as *mut f32;
                    for i in y * w..(y + 1) * w {
                        *plane.add(i) = *p.add(i * 4 + c) as f32;
                    }
                    line(plane, y * w, 1, w, hn, hb);
                })?;
                rows(w.div_ceil(64), w * h, cancel, context, |block| unsafe {
                    columns(
                        sp as *mut f32,
                        w,
                        h,
                        block * 64,
                        w.min((block + 1) * 64),
                        vn,
                        vb,
                    );
                })?;
                rows(h, w * h, cancel, context, |y| unsafe {
                    let p = ip as *mut u8;
                    let plane = sp as *mut f32;
                    for i in y * w..(y + 1) * w {
                        *p.add(i * 4 + c) =
                            (*plane.add(i) * scale).round_ties_even().clamp(0., 255.) as u8;
                    }
                })?;
            }
        }
        rows(mh, mw * mh, cancel, context, |y| unsafe {
            let p = ip as *mut u8;
            let output = (mp as *mut u8).add(y * mask_stride as usize);
            let start = ((y + oy as usize) * w + ox as usize) * 4;
            for x in 0..mw {
                let i = x * 4;
                let alpha = *output.add(i + 3) as u32;
                for c in 0..3 {
                    *output.add(i + c) = if premultiplied {
                        ((*p.add(start + i + c) as u32 * alpha + 127) / 255) as u8
                    } else {
                        *p.add(start + i + c)
                    };
                }
            }
        })?;
        Ok(())
    })
}
