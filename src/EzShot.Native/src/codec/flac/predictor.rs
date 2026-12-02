use crate::container::{Error, Result};
use std::sync::atomic::{AtomicBool, Ordering};

// 원본 비트 수와 실행 CPU에 맞는 정확한 정수 예측 복원을 선택합니다.
pub(super) fn restore(
    output: &mut [i64],
    coefficients: &[i64],
    shift: u32,
    depth: u32,
    cancel: &AtomicBool,
) -> Result<()> {
    #[cfg(target_arch = "x86_64")]
    if depth <= 32 && coefficients.len() >= 16 && std::is_x86_feature_detected!("avx2") {
        return unsafe { vector(output, coefficients, shift, depth, cancel) };
    }
    scalar(output, coefficients, shift, depth, cancel)
}

// 33비트 차분 채널과 벡터 명령이 없는 CPU에서도 같은 64비트 정수 결과를 냅니다.
fn scalar(
    output: &mut [i64],
    coefficients: &[i64],
    shift: u32,
    depth: u32,
    cancel: &AtomicBool,
) -> Result<()> {
    let order = coefficients.len();
    let limit = 1i64 << (depth - 1);
    for index in order..output.len() {
        if index.is_multiple_of(4096) && cancel.load(Ordering::Relaxed) {
            return Err(Error::Cancelled);
        }
        let mut sum = 0;
        for prior in 0..order {
            sum += coefficients[prior] * output[index - prior - 1];
        }
        let value = output[index] + (sum >> shift);
        if value < -limit || value >= limit {
            return Err(Error::Invalid("FLAC 예측 표본 범위"));
        }
        output[index] = value;
    }
    Ok(())
}

// 연속된 네 표본의 부호 있는 32비트 곱을 64비트로 합해 예측 정밀도를 보존합니다.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn vector(
    output: &mut [i64],
    coefficients: &[i64],
    shift: u32,
    depth: u32,
    cancel: &AtomicBool,
) -> Result<()> {
    use std::arch::x86_64::*;
    let order = coefficients.len();
    let groups = order / 4;
    let limit = 1i64 << (depth - 1);
    let mut reversed = [0i64; 32];
    for index in 0..order {
        reversed[index] = coefficients[order - index - 1];
    }
    for index in order..output.len() {
        if index.is_multiple_of(4096) && cancel.load(Ordering::Relaxed) {
            return Err(Error::Cancelled);
        }
        let previous = &output[index - order..index];
        let mut accumulator = _mm256_setzero_si256();
        for group in 0..groups {
            // 각 묶음은 이전 표본과 최대 32개 계수 배열의 경계 안에 있습니다.
            let (samples, coefficients) = unsafe {
                (
                    _mm256_loadu_si256(previous.as_ptr().add(group * 4).cast()),
                    _mm256_loadu_si256(reversed.as_ptr().add(group * 4).cast()),
                )
            };
            accumulator = _mm256_add_epi64(accumulator, _mm256_mul_epi32(samples, coefficients));
        }
        let halves = _mm_add_epi64(
            _mm256_castsi256_si128(accumulator),
            _mm256_extracti128_si256::<1>(accumulator),
        );
        let mut sum = _mm_cvtsi128_si64(halves) + _mm_extract_epi64::<1>(halves);
        for tail in groups * 4..order {
            sum += previous[tail] * reversed[tail];
        }
        let value = output[index] + (sum >> shift);
        if value < -limit || value >= limit {
            return Err(Error::Invalid("FLAC 예측 표본 범위"));
        }
        output[index] = value;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    // 벡터 묶음·나머지·33비트 경로를 같은 독립 표본 시퀀스와 대조합니다.
    #[test]
    fn reconstruction_matches_known_sequence() {
        for order in [1, 4, 8, 11, 12, 24, 31, 32] {
            for depth in [24, 32, 33] {
                let expected: Vec<i64> = (0..1001)
                    .map(|index| ((index * 7919) % 100003) as i64 - 50001)
                    .collect();
                let coefficients: Vec<i64> = (0..order).map(|index| index as i64 % 5 - 2).collect();
                let mut input = expected.clone();
                for index in order..input.len() {
                    let sum: i64 = (0..order)
                        .map(|prior| expected[index - prior - 1] * coefficients[prior])
                        .sum();
                    input[index] -= sum >> 5;
                }
                let mut baseline = input.clone();
                scalar(
                    &mut baseline,
                    &coefficients,
                    5,
                    depth,
                    &AtomicBool::new(false),
                )
                .unwrap();
                restore(&mut input, &coefficients, 5, depth, &AtomicBool::new(false)).unwrap();
                assert_eq!(expected, baseline);
                assert_eq!(expected, input);
            }
        }
    }
}
