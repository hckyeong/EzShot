use super::*;
use std::sync::atomic::{AtomicUsize, Ordering};

// 임의 입력·출력 블록으로 전량을 처리하고 정지 없는 진행과 정확한 길이를 확인합니다.
fn convert(
    input: &[f32],
    rate: u32,
    target: u32,
    channels: u32,
    input_block: usize,
    output_block: usize,
) -> Vec<f32> {
    let mut resampler = Resampler::new(rate, target, channels).unwrap();
    let channels = channels as usize;
    let mut offset = 0;
    let mut result = Vec::new();
    let mut output = vec![0.0; output_block * channels];
    loop {
        let end = (offset + input_block * channels).min(input.len());
        let progress = resampler
            .process(
                &input[offset..end],
                &mut output,
                end == input.len(),
                None,
                0,
            )
            .unwrap();
        offset += progress.consumed * channels;
        result.extend_from_slice(&output[..progress.produced * channels]);
        if progress.finished != 0 {
            break;
        }
        assert!(progress.consumed + progress.produced > 0);
    }
    assert_eq!(offset, input.len());
    assert!(
        result.len()
            <= (input.len() / channels * target as usize).div_ceil(rate as usize) * channels
    );
    result
}

// 입출력 블록 경계와 무관하게 같은 위상·표본을 출력하고 같은 표본률은 그대로 복사합니다.
#[test]
fn chunking_and_identity() {
    let source: Vec<f32> = (0..24691)
        .map(|n| ((n as f32 * 0.071).sin()) * 0.5)
        .collect();
    assert_eq!(convert(&source, 48000, 48000, 1, 17, 13), source);
    for (from, to) in [
        (44100, 48000),
        (48000, 44100),
        (96000, 8000),
        (8000, 48000),
        (48001, 48000),
    ] {
        let whole = convert(&source, from, to, 1, source.len(), 65536);
        assert_eq!(convert(&source, from, to, 1, 13, 17), whole);
        assert_eq!(convert(&source, from, to, 1, 4096, 7), whole);
    }
}

// 빈 입력과 매우 짧은 음원도 유효한 유한 출력과 표본 수를 유지합니다.
#[test]
fn short_and_multichannel() {
    for channels in [1, 2, 6, 32] {
        for count in [0, 1, 2, 7, 31, 32, 33, 70] {
            let source = vec![0.25; count * channels as usize];
            let output = convert(&source, 44100, 48000, channels, 3, 2);
            assert!(
                output
                    .iter()
                    .all(|&value| value.is_finite() && (value - 0.25).abs() < 0.00002)
            );
        }
    }
}

// 처리 중 취소는 계속 읽기를 차단하며 초기화 후 새 요청은 정상 결과를 돌려줍니다.
#[test]
fn cancellation_and_reset() {
    let mut resampler = Resampler::new(44100, 48000, 1).unwrap();
    let input = vec![0.25; 8192];
    let mut output = vec![0.0; 8192];
    let calls = AtomicUsize::new(0);
    assert_eq!(
        resampler
            .process(
                &input,
                &mut output,
                true,
                Some(cancel_later),
                &calls as *const _ as usize
            )
            .unwrap_err(),
        crate::CANCELLED
    );
    assert_eq!(
        resampler
            .process(&[], &mut output, true, None, 0)
            .unwrap_err(),
        INVALID
    );
    resampler.reset();
    let progress = resampler
        .process(&input, &mut output, true, None, 0)
        .unwrap();
    assert!(progress.produced > 0);
}

// 입력을 수용한 뒤 첫 출력 구간에서 취소를 재현합니다.
extern "C" fn cancel_later(context: usize) -> i32 {
    i32::from(unsafe { &*(context as *const AtomicUsize) }.fetch_add(1, Ordering::Relaxed) >= 3)
}

// 잘못된 표본률·채널·비유한 표본을 새 상태에 영향을 주기 전에 거절합니다.
#[test]
fn invalid_inputs() {
    for args in [(0, 48000, 2), (48000, 999, 2), (48000, 48000, 33)] {
        assert!(Resampler::new(args.0, args.1, args.2).is_err());
    }
    let mut resampler = Resampler::new(48000, 48000, 2).unwrap();
    let mut output = [0.0; 8];
    assert_eq!(
        resampler
            .process(&[f32::NAN, 0.0], &mut output, false, None, 0)
            .unwrap_err(),
        INVALID
    );
    assert_eq!(
        resampler
            .process(&[0.1, 0.2], &mut output, true, None, 0)
            .unwrap()
            .produced,
        1
    );
}

// 독립 기준의 종료 길이를 고정해 짧은 입력과 특정 축소율의 마지막 한 표본을 회귀 검사합니다.
#[test]
fn reference_end_lengths() {
    for (rate, target, count, expected) in [
        (44100, 48000, 1, 0),
        (44100, 48000, 16, 0),
        (44100, 48000, 31, 34),
        (44100, 48000, 32, 35),
        (44100, 48000, 33, 36),
        (44100, 48000, 70, 77),
        (88200, 48000, 29417, 16009),
        (192000, 48000, 64017, 16004),
        (48000, 44100, 16017, 14715),
    ] {
        assert_eq!(
            convert(&vec![0.25; count], rate, target, 1, 13, 19).len(),
            expected
        );
    }
}

// 스테레오의 통과 대역·억제 대역을 동시에 넣어 채널 분리와 고주파 접힘 억제를 확인합니다.
#[test]
fn antialias_and_channel_separation() {
    let input: Vec<f32> = (0..96000)
        .flat_map(|n| {
            [1000.0, 30000.0].map(|frequency| {
                (0.25 * (2.0 * std::f64::consts::PI * frequency * n as f64 / 96000.0).sin()) as f32
            })
        })
        .collect();
    let output = convert(&input, 96000, 48000, 2, 997, 1013);
    assert_eq!(output.len(), 96000);
    for n in 512..47500 {
        let expected =
            (0.25 * (2.0 * std::f64::consts::PI * 1000.0 * n as f64 / 48000.0).sin()) as f32;
        assert!((output[n * 2] - expected).abs() < 0.00002);
        assert!(output[n * 2 + 1].abs() < 0.00002);
    }
}

// 벡터 경로와 일반 경로의 채널 합산·꼬리·위상 보간을 동일한 독립 입력으로 비교합니다.
#[test]
fn vector_matches_scalar() {
    for channels in [1, 2, 6] {
        for taps in [1, 2, 7, 8, 15, 16, 32, 34, 66, 132] {
            let source: Vec<_> = (0..taps * channels)
                .map(|n| (n as f32 * 0.031).sin())
                .collect();
            let first: Vec<_> = (0..taps).map(|n| (n as f32 * 0.17).cos() * 0.05).collect();
            let second: Vec<_> = first.iter().rev().copied().collect();
            for blend in [0.0, 0.13] {
                let mut scalar = vec![0.0; channels];
                let mut vector = vec![0.0; channels];
                dot::apply(&source, &first, &second, blend, &mut scalar, false);
                dot::apply(
                    &source,
                    &first,
                    &second,
                    blend,
                    &mut vector,
                    dot::available(),
                );
                assert!(
                    scalar
                        .iter()
                        .zip(vector)
                        .all(|(&a, b)| (a - b).abs() < 0.000001)
                );
            }
        }
    }
}

// 잘못된 FFI 포인터·버퍼 중첩은 참조를 만들기 전에 거절하고 생성한 핸들을 해제합니다.
#[test]
fn ffi_rejects_aliases() {
    let mut handle = std::ptr::null_mut();
    unsafe {
        assert_eq!(
            ezshot_resampler_create(44100, 48000, 2, std::ptr::null_mut()),
            INVALID
        );
        assert_eq!(ezshot_resampler_create(44100, 48000, 2, &mut handle), 0);
        let mut samples = [0.0f32; 64];
        let mut progress = Progress::default();
        assert_eq!(
            ezshot_resampler_process(
                handle,
                samples.as_ptr(),
                64,
                samples.as_mut_ptr(),
                64,
                1,
                &mut progress,
                None,
                0
            ),
            INVALID
        );
        assert_eq!(
            ezshot_resampler_process(
                handle,
                std::ptr::null(),
                64,
                samples.as_mut_ptr(),
                64,
                1,
                &mut progress,
                None,
                0
            ),
            INVALID
        );
        assert_eq!(ezshot_resampler_destroy(handle), 0);
    }
}

// 입력 시간이 길어져도 내부 작업 메모리가 생성 시의 제한된 예약량을 넘지 않습니다.
#[test]
fn working_memory_does_not_grow_with_duration() {
    let mut converter = Resampler::new(44100, 48000, 2).unwrap();
    let allocated = converter.allocated_bytes();
    assert!(allocated < 64 * 1024);
    let input = vec![0.25; 8192];
    let mut output = vec![0.0; 16384];
    for _ in 0..1024 {
        let result = converter
            .process(&input, &mut output, false, None, 0)
            .unwrap();
        assert_eq!(result.consumed, 4096);
        assert_eq!(converter.allocated_bytes(), allocated);
    }
    assert!(
        converter
            .process(&[], &mut output, true, None, 0)
            .unwrap()
            .finished
            != 0
    );
    converter.reset();
    assert_eq!(converter.allocated_bytes(), allocated);
}
