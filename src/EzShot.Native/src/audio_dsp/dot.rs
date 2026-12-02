// 지원 CPU에서만 AVX2를 선택하며 다른 환경은 같은 FIR을 스칼라로 계산합니다.
pub(super) fn available() -> bool {
    #[cfg(target_arch = "x86_64")]
    {
        std::arch::is_x86_feature_detected!("avx2")
    }
    #[cfg(not(target_arch = "x86_64"))]
    {
        false
    }
}

// 연속 입력 창을 채널별로 합산하고 비정수 위상만 두 필터 사이를 보간합니다.
pub(super) fn apply(
    source: &[f32],
    first: &[f32],
    second: &[f32],
    blend: f64,
    output: &mut [f32],
    vector: bool,
) {
    debug_assert_eq!(source.len(), first.len() * output.len());
    debug_assert_eq!(first.len(), second.len());
    #[cfg(target_arch = "x86_64")]
    if vector && blend == 0.0 {
        if output.len() == 1 {
            output[0] = unsafe { mono(source, first) };
            return;
        }
        if output.len() == 2 {
            unsafe { stereo(source, first, output) };
            return;
        }
    }
    let mut sums = [0.0f64; 32];
    for (index, frame) in source.chunks_exact(output.len()).enumerate() {
        let coefficient =
            f64::from(first[index]) + (f64::from(second[index]) - f64::from(first[index])) * blend;
        for (sum, &sample) in sums.iter_mut().zip(frame) {
            *sum += f64::from(sample) * coefficient;
        }
    }
    for (target, sum) in output.iter_mut().zip(sums) {
        *target = sum as f32;
    }
}

// 정렬을 요구하지 않는 여덟 표본 묶음으로 모노 FIR을 계산하고 꼬리는 범위 안에서 처리합니다.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn mono(source: &[f32], coefficients: &[f32]) -> f32 {
    use std::arch::x86_64::*;
    unsafe {
        let mut sum = _mm256_setzero_ps();
        let mut at = 0;
        while at + 8 <= coefficients.len() {
            sum = _mm256_add_ps(
                sum,
                _mm256_mul_ps(
                    _mm256_loadu_ps(source.as_ptr().add(at)),
                    _mm256_loadu_ps(coefficients.as_ptr().add(at)),
                ),
            );
            at += 8;
        }
        let mut merged = _mm_add_ps(_mm256_castps256_ps128(sum), _mm256_extractf128_ps::<1>(sum));
        merged = _mm_hadd_ps(merged, merged);
        merged = _mm_hadd_ps(merged, merged);
        let mut total = f64::from(_mm_cvtss_f32(merged));
        for i in at..coefficients.len() {
            total += f64::from(source[i]) * f64::from(coefficients[i]);
        }
        total as f32
    }
}

// 같은 필터를 좌우에 동시에 적용하며 채널을 섞지 않고 벡터 합계를 줄입니다.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn stereo(source: &[f32], coefficients: &[f32], output: &mut [f32]) {
    use std::arch::x86_64::*;
    unsafe {
        let mut a = _mm256_setzero_ps();
        let mut b = _mm256_setzero_ps();
        let mut at = 0;
        while at + 8 <= coefficients.len() {
            let weight = _mm256_loadu_ps(coefficients.as_ptr().add(at));
            let low = _mm256_unpacklo_ps(weight, weight);
            let high = _mm256_unpackhi_ps(weight, weight);
            let first = _mm256_permute2f128_ps::<0x20>(low, high);
            let second = _mm256_permute2f128_ps::<0x31>(low, high);
            a = _mm256_add_ps(
                a,
                _mm256_mul_ps(_mm256_loadu_ps(source.as_ptr().add(at * 2)), first),
            );
            b = _mm256_add_ps(
                b,
                _mm256_mul_ps(_mm256_loadu_ps(source.as_ptr().add(at * 2 + 8)), second),
            );
            at += 8;
        }
        let sum = _mm256_add_ps(a, b);
        let merged = _mm_add_ps(_mm256_castps256_ps128(sum), _mm256_extractf128_ps::<1>(sum));
        let pair = _mm_add_ps(merged, _mm_movehl_ps(merged, merged));
        let mut left = f64::from(_mm_cvtss_f32(pair));
        let mut right = f64::from(_mm_cvtss_f32(_mm_shuffle_ps::<0x55>(pair, pair)));
        for i in at..coefficients.len() {
            left += f64::from(source[i * 2]) * f64::from(coefficients[i]);
            right += f64::from(source[i * 2 + 1]) * f64::from(coefficients[i]);
        }
        output[0] = left as f32;
        output[1] = right as f32;
    }
}
