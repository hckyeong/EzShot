use super::limiter::Limiter;
use crate::{CANCELLED, INVALID};
use std::sync::atomic::{AtomicUsize, Ordering};

// 임의 크기의 입력·출력 분할로 지연 보정한 표본을 끝까지 회수합니다.
fn convert(input: &[f32], input_frames: usize, output_frames: usize) -> Vec<f32> {
    let mut state = Limiter::new(48000, 2, 0.95).unwrap();
    let mut result = Vec::new();
    let mut at = 0;
    let mut output = vec![0.0; output_frames * 2];
    loop {
        let end = (at + input_frames * 2).min(input.len());
        let p = state
            .process(&input[at..end], &mut output, end == input.len(), None, 0)
            .unwrap();
        at += p.consumed * 2;
        result.extend_from_slice(&output[..p.produced * 2]);
        if p.finished != 0 {
            break;
        }
        assert!(p.consumed + p.produced > 0);
    }
    assert_eq!(at, input.len());
    assert_eq!(result.len(), input.len());
    result
}

// 미리 읽기 창보다 짧은 입력과 맨 끝 피크도 정확한 시간·길이로 반환합니다.
#[test]
fn latency_length_and_linked_channels() {
    for frames in [0, 1, 17, 239, 240, 241, 4096] {
        let mut input = vec![0.0; frames * 2];
        if frames > 0 {
            input[0] = 0.1;
            input[frames * 2 - 2] = 0.5;
            input[frames * 2 - 1] = -0.25;
        }
        assert_eq!(convert(&input, 13, 17), input);
    }
    let input: Vec<f32> = (0..24000)
        .flat_map(|n| {
            let signal = (n as f64 * 0.077).sin() as f32 * if n % 4000 < 1500 { 2.1 } else { 0.2 };
            [signal, signal * -0.5]
        })
        .collect();
    let whole = convert(&input, 24000, 30000);
    let fragments = convert(&input, 17, 13);
    assert_eq!(whole, fragments);
    assert!(whole.iter().all(|x| x.is_finite() && x.abs() <= 0.950001));
    for pair in whole.as_chunks::<2>().0 {
        assert!((pair[0] * -0.5 - pair[1]).abs() < 1e-6);
    }
}

// 실제 처리 중 취소를 발생시켜 실패 상태의 재사용을 검사합니다.
extern "C" fn cancel_second(context: usize) -> i32 {
    let calls = unsafe { &*(context as *const AtomicUsize) };
    i32::from(calls.fetch_add(1, Ordering::Relaxed) >= 2)
}

// 잘못된 값·중간 취소·초기화·끝난 입력의 재유입 규약을 검증합니다.
#[test]
fn invalid_cancel_reset() {
    for peak in [f64::NAN, 0.0, 1.1] {
        assert!(Limiter::new(48000, 2, peak).is_err());
    }
    let mut state = Limiter::new(48000, 2, 0.95).unwrap();
    let input = vec![0.2; 8192];
    let mut output = vec![0.0; 8192];
    assert_eq!(
        state
            .process(&[f32::INFINITY, 0.0], &mut output, true, None, 0)
            .err(),
        Some(INVALID)
    );
    let calls = AtomicUsize::new(0);
    assert_eq!(
        state
            .process(
                &input,
                &mut output,
                true,
                Some(cancel_second),
                &calls as *const _ as usize
            )
            .err(),
        Some(CANCELLED)
    );
    assert_eq!(
        state.process(&input, &mut output, true, None, 0).err(),
        Some(INVALID)
    );
    state.reset();
    let p = state.process(&input, &mut output, true, None, 0).unwrap();
    assert_eq!(p.produced, 4096);
    assert_eq!(p.finished, 1);
    assert_eq!(input, output);
    assert_eq!(
        state.process(&input, &mut output, true, None, 0).err(),
        Some(INVALID)
    );
}
