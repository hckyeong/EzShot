use super::resample::{Progress, Resampler};
use crate::{ALLOCATION, Cancel, INVALID, check_cancel};

pub(crate) struct Stereo {
    channels: usize,
    weights: [[f32; 2]; 18],
    resampler: Resampler,
    scratch: Vec<f32>,
    identity: bool,
    mono: bool,
    failed: bool,
}

// 채널 위치가 없는 원본은 기존 도구의 표준 1~8채널 배치를 사용합니다.
pub(crate) fn layout(channels: u32, mask: u32) -> Result<u32, i32> {
    let defaults = [4, 3, 11, 263, 55, 63, 1807, 1599];
    let mask = if mask == 0 {
        *defaults
            .get(channels.wrapping_sub(1) as usize)
            .ok_or(INVALID)?
    } else {
        mask
    };
    if channels == 0 || mask.count_ones() != channels || mask & !0x3ffff != 0 {
        return Err(INVALID);
    }
    // 단일 채널은 위치 이름에 관계없이 기존 경로와 같은 센터 모노로 해석합니다.
    if channels == 1 {
        return Ok(4);
    }
    // 좌우 쌍이 깨진 위치나 전면 기준이 없는 임의 배치를 묵시적으로 재해석하지 않습니다.
    for pair in [3, 0x30, 0xc0, 0x600, 0x5000] {
        if mask & pair != 0 && mask & pair != pair {
            return Err(INVALID);
        }
    }
    if mask & 7 == 0 {
        return Err(INVALID);
    }
    Ok(mask)
}

impl Stereo {
    // 기존 실수 오디오 경로의 채널별 이득과 표본률 변환 상태를 준비합니다.
    pub(crate) fn new(
        input_rate: u32,
        output_rate: u32,
        channels: u32,
        mask: u32,
    ) -> Result<Self, i32> {
        let mask = layout(channels, mask)?;
        let q = std::f32::consts::FRAC_1_SQRT_2;
        let mut weights = [[0.0; 2]; 18];
        let mut index = 0;
        for bit in 0..18 {
            if mask & (1 << bit) == 0 {
                continue;
            }
            weights[index] = match bit {
                0 | 6 => [1.0, 0.0],
                1 | 7 => [0.0, 1.0],
                2 => [q, q],
                4 | 9 => [q, 0.0],
                5 | 10 => [0.0, q],
                8 => [0.5, 0.5],
                12 => [if mask & 1 != 0 { q } else { 1.0 }, 0.0],
                14 => [0.0, if mask & 1 != 0 { q } else { 1.0 }],
                // 기존 기본 스테레오 변환은 LFE·나머지 천장 채널을 합산하지 않습니다.
                _ => [0.0, 0.0],
            };
            index += 1;
        }
        let mut scratch = Vec::new();
        scratch.try_reserve_exact(8192).map_err(|_| ALLOCATION)?;
        scratch.resize(8192, 0.0);
        // 모노는 한 채널만 리샘플한 뒤 좌우로 분배하여 기존 연산 순서를 보존합니다.
        let mono = channels == 1;
        Ok(Self {
            channels: channels as usize,
            weights,
            scratch,
            identity: mask == 3,
            mono,
            failed: false,
            resampler: Resampler::new(input_rate, output_rate, if mono { 1 } else { 2 })?,
        })
    }

    // 입력 프레임 수와 스테레오 출력 프레임 수를 독립적으로 반환합니다.
    pub(crate) fn process(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        if self.failed
            || !input.len().is_multiple_of(self.channels)
            || output.is_empty()
            || !output.len().is_multiple_of(2)
            || input.iter().any(|x| !x.is_finite())
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let result = self.process_inner(input, output, finish, cancel, context);
        if result.is_err() {
            self.failed = true;
        }
        result
    }

    // 최대 4096프레임의 임시 버퍼만 재사용하며 불필요한 전체 음원 복사를 피합니다.
    fn process_inner(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        if self.identity {
            return self
                .resampler
                .process(input, output, finish, cancel, context);
        }
        if self.mono {
            let capacity = (output.len() / 2).min(self.scratch.len());
            let progress = self.resampler.process(
                input,
                &mut self.scratch[..capacity],
                finish,
                cancel,
                context,
            )?;
            for (value, target) in self.scratch[..progress.produced]
                .iter()
                .zip(output.as_chunks_mut::<2>().0.iter_mut())
            {
                target[0] = value * self.weights[0][0];
                target[1] = value * self.weights[0][1];
            }
            return Ok(progress);
        }
        let mut total = Progress::default();
        loop {
            check_cancel(cancel, context)?;
            let frames =
                ((input.len() / self.channels) - total.consumed).min(self.scratch.len() / 2);
            let end = (total.consumed + frames) * self.channels;
            let chunk = &input[total.consumed * self.channels..end];
            for (frame, target) in chunk
                .chunks_exact(self.channels)
                .zip(self.scratch.as_chunks_mut::<2>().0.iter_mut())
            {
                let mut sums = [0.0f32; 2];
                for (&sample, weight) in frame.iter().zip(&self.weights) {
                    sums[0] += sample * weight[0];
                    sums[1] += sample * weight[1];
                }
                target.copy_from_slice(&sums);
            }
            let progress = self.resampler.process(
                &self.scratch[..frames * 2],
                &mut output[total.produced * 2..],
                finish && end == input.len(),
                cancel,
                context,
            )?;
            total.consumed += progress.consumed;
            total.produced += progress.produced;
            total.finished = progress.finished;
            if total.finished != 0
                || total.produced * 2 == output.len()
                || total.consumed * self.channels == input.len()
            {
                return Ok(total);
            }
            if progress.consumed + progress.produced == 0 {
                return Err(INVALID);
            }
        }
    }

    // 필터·작업 버퍼를 유지하면서 원본 위치와 오류 상태를 재설정합니다.
    pub(crate) fn reset(&mut self) {
        self.resampler.reset();
        self.failed = false;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    // 실제 블록 처리 중 세 번째 취소 조회에서 취소를 발생시킵니다.
    extern "C" fn cancel_third(context: usize) -> i32 {
        let calls = unsafe { &*(context as *const AtomicUsize) };
        i32::from(calls.fetch_add(1, Ordering::Relaxed) >= 2)
    }

    // 중간 취소된 소비 위치를 재사용하지 않고 명시적 초기화 뒤 다시 시작합니다.
    #[test]
    fn cancellation_and_fixed_memory() {
        let mut state = Stereo::new(44100, 48000, 6, 63).unwrap();
        let before = state.scratch.capacity() * 4 + state.resampler.allocated_bytes();
        let source = vec![0.25; 4096 * 6];
        let mut output = vec![0.0; 8192 * 2];
        let count = AtomicUsize::new(0);
        assert_eq!(
            state
                .process(
                    &source,
                    &mut output,
                    false,
                    Some(cancel_third),
                    &count as *const _ as usize
                )
                .err(),
            Some(crate::CANCELLED)
        );
        assert!(state.process(&source, &mut output, false, None, 0).is_err());
        state.reset();
        for _ in 0..1024 {
            assert_eq!(
                state
                    .process(&source, &mut output, false, None, 0)
                    .unwrap()
                    .consumed,
                4096
            );
        }
        assert_eq!(
            state.scratch.capacity() * 4 + state.resampler.allocated_bytes(),
            before
        );
        assert!(before < 96 * 1024);
    }

    // 위치별 충격으로 기본 채널 이득·LFE 제외·전체 음량 비정규화를 확인합니다.
    #[test]
    fn matrix() {
        let mut state = Stereo::new(48000, 48000, 6, 63).unwrap();
        let mut source = [0.0; 36];
        for n in 0..6 {
            source[n * 7] = 1.0;
        }
        let mut output = [0.0; 12];
        assert_eq!(
            state
                .process(&source, &mut output, true, None, 0)
                .unwrap()
                .produced,
            6
        );
        let q = std::f32::consts::FRAC_1_SQRT_2;
        assert_eq!(output, [1.0, 0.0, 0.0, 1.0, q, q, 0.0, 0.0, q, 0.0, 0.0, q]);
        state.reset();
        state
            .process(&[1.0; 6], &mut output[..2], true, None, 0)
            .unwrap();
        assert_eq!(output[0], 1.0 + q + q);
    }

    // 잘못된 채널 배치·표본 입력은 처리 전에 거절합니다.
    #[test]
    fn invalid_inputs() {
        for (channels, mask) in [(0, 0), (2, 4), (2, 5), (3, 0x23), (18, 0xffffffff), (9, 0)] {
            assert!(Stereo::new(48000, 48000, channels, mask).is_err());
        }
        let mut state = Stereo::new(44100, 48000, 6, 63).unwrap();
        let mut target = [0.0; 64];
        assert!(
            state
                .process(&[f32::NAN; 6], &mut target, true, None, 0)
                .is_err()
        );
        assert!(
            state
                .process(&[0.0; 5], &mut target, true, None, 0)
                .is_err()
        );
        assert!(state.process(&[0.0; 6], &mut target, true, None, 0).is_ok());
    }

    // 입력 및 출력 분할 크기를 바꿔도 같은 표본을 한 번씩만 소비합니다.
    #[test]
    fn chunk_boundaries() {
        for (channels, mask) in [(1, 4), (2, 3), (6, 63), (18, 0x3ffff)] {
            let input: Vec<f32> = (0..12001 * channels)
                .map(|n| (n as f32 * 0.073).sin() * 0.3)
                .collect();
            let whole = convert(&input, channels, mask, 12001, 32768);
            for (a, b) in [(1, 1), (13, 17), (65536, 1), (7, 32768)] {
                assert_eq!(whole, convert(&input, channels, mask, a, b));
            }
        }
    }

    // 모노·다채널 변환기의 부분 소비와 종료 배출을 실제 호출 순서로 실행합니다.
    fn convert(
        input: &[f32],
        channels: usize,
        mask: u32,
        block: usize,
        capacity: usize,
    ) -> Vec<f32> {
        let mut state = Stereo::new(44100, 48000, channels as u32, mask).unwrap();
        let mut output = vec![0.0; capacity * 2];
        let mut result = Vec::new();
        let mut offset = 0;
        loop {
            let end = (offset + block * channels).min(input.len());
            let p = state
                .process(
                    &input[offset..end],
                    &mut output,
                    end == input.len(),
                    None,
                    0,
                )
                .unwrap();
            offset += p.consumed * channels;
            result.extend_from_slice(&output[..p.produced * 2]);
            if p.finished != 0 {
                break;
            }
            assert!(p.consumed + p.produced > 0);
        }
        assert_eq!(offset, input.len());
        result
    }
}
