use super::{AudioInfo, AudioReader, BlockInfo, resize, wave::Wave};
use crate::media::{packet_decoder::container_code, path_copy};
use crate::waveform::{Accumulator, Delivery, Emit};
use crate::{Cancel, INVALID, boundary, check_cancel};
use std::sync::atomic::AtomicBool;
mod summary;

enum Input {
    Pcm(Wave),
    Compressed(AudioReader),
}
impl Input {
    // PCM은 직접 읽고 압축 원본은 기존 지속 오디오 디코더 작업자로 엽니다.
    fn open(path: Vec<u16>, cancel: Cancel, context: usize) -> Result<Self, i32> {
        let text = String::from_utf16(&path[..path.len() - 1]).map_err(|_| INVALID)?;
        match Wave::open(std::path::Path::new(&text), &AtomicBool::new(false)) {
            Ok(Some(wave)) => Ok(Self::Pcm(wave)),
            Ok(None) | Err(crate::container::Error::Unsupported(_)) => {
                Ok(Self::Compressed(AudioReader::open(path, cancel, context)?))
            }
            Err(error) => Err(container_code(error)),
        }
    }

    // 두 읽기 경로의 채널·표본률 정보를 같은 구조로 제공합니다.
    fn info(&self) -> AudioInfo {
        match self {
            Self::Pcm(wave) => wave.info,
            Self::Compressed(reader) => reader.info,
        }
    }

    // 작은 출력 버퍼와 순차 디코더를 재사용하며 취소 완료까지 원본 수명을 유지합니다.
    fn read(
        &mut self,
        seek: Option<i64>,
        frames: usize,
        output: &mut Vec<f32>,
        cancel: Cancel,
        context: usize,
    ) -> Result<BlockInfo, i32> {
        check_cancel(cancel, context)?;
        match self {
            Self::Pcm(wave) => wave.read(seek, frames, output, &AtomicBool::new(false)),
            Self::Compressed(reader) => {
                resize(output, frames * reader.info.channels as usize)?;
                let block = reader.read(seek, output, cancel, context)?;
                output.truncate(block.frames as usize * reader.info.channels as usize);
                Ok(block)
            }
        }
    }
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct WaveRequest {
    pub start: f64,
    pub end: f64,
    pub offset: f64,
    pub bin_seconds: f64,
}

// 기존 PCM 호출 규약은 유지하고 공통 파일 분석으로 연결합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_pcm_file(
    path: *const u16,
    length: usize,
    request: WaveRequest,
    emit: Emit,
    cancel: Cancel,
    context: usize,
) -> i32 {
    unsafe { ezshot_wave_file(path, length, request, 1, emit, cancel, context) }
}

// 압축·PCM 원본 읽기부터 상세 또는 요약 파형까지 제한된 버퍼로 처리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_file(
    path: *const u16,
    length: usize,
    request: WaveRequest,
    detailed: u32,
    emit: Emit,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if emit.is_none()
            || detailed > 1
            || !request.start.is_finite()
            || !request.end.is_finite()
            || !request.offset.is_finite()
            || !request.bin_seconds.is_finite()
            || request.start < 0.0
            || request.end <= request.start
            || request.bin_seconds <= 0.0
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let path = unsafe { path_copy(path, length)? };
        let mut wave = Input::open(path, cancel, context)?;
        if detailed == 0 {
            return summary::analyze(wave, request, emit, cancel, context);
        }
        let info = wave.info();
        let rate = info.sample_rate;
        let channels = info.channels as usize;
        let duration = request.end - request.start;
        let frames = rescale_microseconds(duration, rate)?;
        let origin = rescale_microseconds((request.start - request.offset).max(0.0), rate)?;
        // 기존 밀리초 지연 필터는 단정밀도 곱셈·나눗셈 뒤 정수 부분을 사용합니다.
        let delay = (((request.offset - request.start).clamp(0.0, duration) * 1000.0) as f32
            * rate as f32
            / 1000.0) as i64;
        let mut accumulator =
            Accumulator::new(info.channels, rate as f64 * request.bin_seconds, 1)?;
        let mut delivery = Delivery::new(emit, cancel, context);
        let mut position = 0;
        let mut seek = Some(origin);
        let mut ended = false;
        let mut output = Vec::new();
        let zero = [0u8; 65536];
        while position < frames {
            check_cancel(cancel, context)?;
            let count = ((frames - position) as usize).min(16384 / channels);
            if position < delay {
                let silent = count.min((delay - position) as usize);
                accumulator.push(&zero[..silent * channels * 4], &mut delivery)?;
                position += silent as i64;
                continue;
            }
            let block = if ended {
                BlockInfo::default()
            } else {
                wave.read(seek.take(), count, &mut output, cancel, context)?
            };
            if block.frames == 0 {
                ended = true;
                accumulator.push(&zero[..count * channels * 4], &mut delivery)?;
                position += count as i64;
            } else {
                // Windows x64의 float32 메모리 표현을 복사 없이 기존 표본 집계에 전달합니다.
                let bytes = unsafe {
                    std::slice::from_raw_parts(output.as_ptr().cast::<u8>(), output.len() * 4)
                };
                accumulator.push(bytes, &mut delivery)?;
                position += block.frames as i64;
            }
        }
        accumulator.finish(&mut delivery)
    })
}

// 이전 시간 문자열의 12자리 반올림·마이크로초 절삭·표본 반올림 순서를 유지합니다.
fn rescale_microseconds(seconds: f64, rate: u32) -> Result<i64, i32> {
    if !seconds.is_finite() || seconds < 0.0 || seconds > 9_000_000_000.0 {
        return Err(INVALID);
    }
    let text = format!("{seconds:.12}");
    let (whole, fraction) = text.split_once('.').ok_or(INVALID)?;
    let micros = whole.parse::<i128>().map_err(|_| INVALID)? * 1_000_000
        + fraction[..6].parse::<i128>().map_err(|_| INVALID)?;
    i64::try_from((micros * rate as i128 + 500_000) / 1_000_000).map_err(|_| INVALID)
}
