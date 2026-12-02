use super::{Input, WaveRequest, rescale_microseconds};
use crate::audio_dsp::{resample::Resampler, stereo::layout};
use crate::waveform::{Accumulator, Delivery, Emit};
use crate::{Cancel, INVALID, check_cancel};

// 모노 진폭을 먼저 구한 뒤 1kHz로 축소하여 기존 요약 파형의 시간·진폭 규약을 유지합니다.
pub(super) fn analyze(
    mut input: Input,
    request: WaveRequest,
    emit: Emit,
    cancel: Cancel,
    context: usize,
) -> Result<(), i32> {
    let info = input.info();
    let channels = info.channels as usize;
    let mask = layout(info.channels, info.channel_mask)?;
    let mut weights = [0.0f64; 18];
    let q = std::f64::consts::FRAC_1_SQRT_2;
    for (index, bit) in (0..18).filter(|bit| mask & (1 << bit) != 0).enumerate() {
        weights[index] = match bit {
            0 | 1 | 6 | 7 | 8 | 12 | 14 => q,
            2 | 13 => 1.0,
            4 | 5 | 9 | 10 | 15 | 16 | 17 => 0.5,
            _ => 0.0,
        };
    }
    let duration = request.end - request.start;
    let total = rescale_microseconds(duration, info.sample_rate)?;
    let mut lead = (((request.offset - request.start).clamp(0.0, duration) * 1000.0) as f32
        * info.sample_rate as f32
        / 1000.0) as i64;
    let mut seek = Some(rescale_microseconds(
        (request.start - request.offset).max(0.0),
        info.sample_rate,
    )?);
    let mut consumed = 0i64;
    let mut source_done = false;
    let mut input_buffer = Vec::new();
    let mut mono = [0.0f32; 4096];
    let mut converted = [0.0f32; 4096];
    let mut resampler = Resampler::new(info.sample_rate, 1000, 1)?;
    let mut accumulator = Accumulator::new(1, (duration * 1000.0).max(1.0), 0)?;
    let mut delivery = Delivery::new(emit, cancel, context);
    loop {
        check_cancel(cancel, context)?;
        let maximum = ((total - consumed) as usize).min(4096);
        let frames = if lead > 0 {
            let count = maximum.min(lead as usize);
            mono[..count].fill(0.0);
            lead -= count as i64;
            count
        } else if maximum > 0 && !source_done {
            let block = input.read(seek.take(), maximum, &mut input_buffer, cancel, context)?;
            source_done = block.frames == 0;
            for (samples, output) in input_buffer.chunks_exact(channels).zip(mono.iter_mut()) {
                let value = samples
                    .iter()
                    .zip(weights)
                    .map(|(&sample, weight)| f64::from(sample) * weight)
                    .sum::<f64>();
                *output = if value.is_finite() {
                    value.abs() as f32
                } else {
                    0.0
                };
            }
            block.frames as usize
        } else {
            0
        };
        consumed += frames as i64;
        let finish = source_done || consumed == total;
        let mut at = 0;
        loop {
            let progress =
                resampler.process(&mono[at..frames], &mut converted, finish, cancel, context)?;
            at += progress.consumed;
            let bytes = unsafe {
                std::slice::from_raw_parts(converted.as_ptr().cast::<u8>(), progress.produced * 4)
            };
            accumulator.push(bytes, &mut delivery)?;
            if progress.finished != 0 {
                return accumulator.finish(&mut delivery);
            }
            if at == frames && !finish {
                break;
            }
            if progress.consumed + progress.produced == 0 {
                return Err(INVALID);
            }
        }
    }
}
