use super::tempo::Tempo;
use crate::{CANCELLED, INVALID};
use std::sync::atomic::{AtomicUsize, Ordering};

// 실제 부분 소비와 출력 배출을 반복해 어떤 블록 크기에서도 같은 결과를 수집합니다.
fn convert(
    source: &[f32],
    channels: usize,
    speed: f64,
    input_frames: usize,
    output_frames: usize,
) -> Vec<f32> {
    let mut state = Tempo::new(48000, channels as u32, speed).unwrap();
    let mut output = vec![0.0; output_frames * channels];
    let mut result = Vec::new();
    let mut offset = 0;
    loop {
        let end = (offset + input_frames * channels).min(source.len());
        let p = state
            .process(
                &source[offset..end],
                &mut output,
                end == source.len(),
                None,
                0,
            )
            .unwrap();
        offset += p.consumed * channels;
        result.extend_from_slice(&output[..p.produced * channels]);
        if p.finished != 0 {
            break;
        }
        assert!(
            p.consumed + p.produced > 0,
            "배속 {speed}, 원본 위치 {offset}"
        );
    }
    assert_eq!(offset, source.len());
    assert_eq!(
        result.len(),
        ((source.len() / channels) as f64 / speed).round() as usize * channels
    );
    result
}

// 작은 입력·출력 및 여러 배속 단계에서도 출력 길이와 좌우 위상을 보존합니다.
#[test]
fn lengths_chunks_and_stereo_phase() {
    let mut source = Vec::new();
    for n in 0..10007 {
        let v = (n as f32 * 0.071).sin() * 0.3;
        source.extend_from_slice(&[v, -v]);
    }
    for speed in [0.1, 0.3, 0.5, 0.999, 1.0, 1.37, 2.0, 4.0, 12.5] {
        let whole = convert(&source, 2, speed, 10007, 32768);
        let tiny = convert(&source, 2, speed, 17, 13);
        assert_eq!(whole, tiny, "배속 {speed}");
        assert!(
            whole
                .as_chunks::<2>()
                .0
                .iter()
                .all(|p| (p[0] + p[1]).abs() < 1e-7 && p[0].is_finite())
        );
    }
    assert_eq!(source, convert(&source, 2, 1.0, 11, 7));
    for frames in [0, 1, 7, 1023, 2047] {
        for speed in [0.3, 2.0, 4.0] {
            convert(&source[..frames * 2], 2, speed, 3, 7);
        }
    }
}

// 양의 영교차로 음높이를 측정하고 음 시작점의 시간축 이동을 확인합니다.
#[test]
fn pitch_and_event_sync() {
    let source: Vec<f32> = (0..192000)
        .map(|i| {
            if i < 96000 {
                0.0
            } else {
                (std::f64::consts::TAU * 440.0 * i as f64 / 48000.0).sin() as f32 * 0.5
            }
        })
        .collect();
    for speed in [0.3, 0.6, 1.37, 2.0, 4.0] {
        let result = convert(&source, 1, speed, 4096, 4096);
        let expected = 2.0 / speed;
        let onset = result.iter().position(|x| x.abs() > 0.03).unwrap() as f64 / 48000.0;
        assert!(
            (onset - expected).abs() < 1.0 / 30.0 + 0.020,
            "배속 {speed}, 시작 {onset}, 예상 {expected}"
        );
        let start = ((expected + 0.12) * 48000.0) as usize;
        let end = ((4.0 / speed - 0.08) * 48000.0) as usize;
        let mut crossings = Vec::new();
        for n in start.max(1)..end {
            if result[n - 1] <= 0.0 && result[n] > 0.0 {
                crossings.push(
                    n as f64
                        - 1.0
                        - f64::from(result[n - 1]) / f64::from(result[n] - result[n - 1]),
                );
            }
        }
        let frequency = (crossings.len() - 1) as f64 * 48000.0
            / (crossings[crossings.len() - 1] - crossings[0]);
        assert!(
            (frequency - 440.0).abs() < 4.4,
            "배속 {speed}, 음높이 {frequency}"
        );
    }
}

// 두 번째 실제 처리 경계에서 취소를 발생시킵니다.
extern "C" fn cancel_third(context: usize) -> i32 {
    let calls = unsafe { &*(context as *const AtomicUsize) };
    i32::from(calls.fetch_add(1, Ordering::Relaxed) >= 2)
}

// 오류·취소 뒤 묵시적으로 이어 처리하지 않고 명시적 초기화 뒤 정상 시작합니다.
#[test]
fn validation_cancellation_and_reset() {
    for speed in [0.0, -1.0, f64::INFINITY, f64::NAN] {
        assert!(Tempo::new(48000, 2, speed).is_err());
    }
    assert!(Tempo::new(48000, 3, 1.0).is_err());
    let mut state = Tempo::new(48000, 2, 1.37).unwrap();
    let source = vec![0.25; 32768];
    let mut target = vec![0.0; 32768];
    assert_eq!(
        state
            .process(&[f32::NAN, 0.0], &mut target, true, None, 0)
            .err(),
        Some(INVALID)
    );
    let calls = AtomicUsize::new(0);
    assert_eq!(
        state
            .process(
                &source,
                &mut target,
                true,
                Some(cancel_third),
                &calls as *const _ as usize
            )
            .err(),
        Some(CANCELLED)
    );
    assert_eq!(
        state.process(&source, &mut target, true, None, 0).err(),
        Some(INVALID)
    );
    state.reset();
    let p = state.process(&source, &mut target, true, None, 0).unwrap();
    assert!(p.produced > 0);
}
