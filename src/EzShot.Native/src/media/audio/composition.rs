use super::{Decoder, Runtime, check, resize};
use crate::audio_dsp::{
    limiter::Limiter,
    mix,
    stereo::Stereo,
    tempo::Tempo,
    wave_write::{WaveWriter, io_code},
};
use crate::{ALLOCATION, INVALID};
use std::fs::{File, OpenOptions};
use std::io::BufWriter;
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};

pub(super) struct ClipSpec {
    pub path: Vec<u16>,
    pub source_start: i64,
    pub source_duration: i64,
    pub start: u64,
    pub end: u64,
    pub speed: f64,
}

// 100ns 시간 값을 양수 최근접 반올림하여 표본 격자로 변환합니다.
pub(super) fn samples(ticks: i64, rate: u32) -> Result<u64, i32> {
    if ticks < 0 {
        return Err(INVALID);
    }
    u64::try_from((i128::from(ticks) * i128::from(rate) + 5_000_000) / 10_000_000)
        .map_err(|_| INVALID)
}

// 동기 DSP 호출에도 작업 전체의 원자 취소 상태를 전달합니다.
extern "C" fn cancelled(context: usize) -> i32 {
    i32::from(unsafe { &*(context as *const AtomicBool) }.load(Ordering::Relaxed))
}

struct Source {
    decoder: Decoder,
    _runtime: Option<Runtime>,
}

struct Clip {
    source: Source,
    channels: usize,
    converter: Stereo,
    tempo: Tempo,
    seek: Option<i64>,
    source_left: u64,
    input: Vec<f32>,
    input_at: usize,
    converter_done: bool,
    lead: u64,
    raw_length: u64,
    raw_written: u64,
    raw: Vec<f32>,
    raw_at: usize,
    raw_count: usize,
    tempo_done: bool,
}

impl Clip {
    // 원본과 DSP 상태를 같은 작업 스레드가 소유하고 선행 무음·트림을 표본 수로 고정합니다.
    fn new(spec: &ClipSpec, cancel: &AtomicBool) -> Result<Self, i32> {
        let (decoder, runtime) = Decoder::open(&spec.path, cancel)?;
        // 이후 준비가 실패해도 디코더를 COM 런타임보다 먼저 해제합니다.
        let source = Source {
            decoder,
            _runtime: runtime,
        };
        let info = source.decoder.info();
        let leading_ticks = spec
            .source_start
            .saturating_neg()
            .max(0)
            .min(spec.source_duration);
        let start = samples(spec.source_start.max(0), info.sample_rate)?;
        let mut raw = Vec::new();
        resize(&mut raw, 8192)?;
        Ok(Self {
            source,
            channels: info.channels as usize,
            converter: Stereo::new(info.sample_rate, 48000, info.channels, info.channel_mask)?,
            tempo: Tempo::new(48000, 2, spec.speed)?,
            seek: Some(i64::try_from(start).map_err(|_| INVALID)?),
            source_left: samples(spec.source_duration - leading_ticks, info.sample_rate)?,
            input: Vec::new(),
            input_at: 0,
            converter_done: false,
            lead: samples(leading_ticks, 48000)?,
            raw_length: samples(spec.source_duration, 48000)?,
            raw_written: 0,
            raw,
            raw_at: 0,
            raw_count: 0,
            tempo_done: false,
        })
    }

    // 현재 클립에 필요한 원본만 읽고 부족한 끝부분은 계약된 길이까지 무음으로 채웁니다.
    fn fill_raw(&mut self, cancel: &AtomicBool) -> Result<(), i32> {
        let count = (self.raw_length - self.raw_written).min(4096) as usize;
        self.raw_at = 0;
        self.raw_count = 0;
        if count == 0 {
            return Ok(());
        }
        if self.lead > 0 || self.converter_done {
            let count = if self.lead > 0 {
                count.min(self.lead as usize)
            } else {
                count
            };
            self.raw[..count * 2].fill(0.0);
            self.lead = self.lead.saturating_sub(count as u64);
            self.raw_written += count as u64;
            self.raw_count = count * 2;
            return Ok(());
        }
        let context = cancel as *const _ as usize;
        loop {
            check(cancel)?;
            if self.input_at == self.input.len() && self.source_left > 0 {
                let block = self.source.decoder.read(
                    self.seek.take(),
                    self.source_left.min(4096) as usize,
                    &mut self.input,
                    cancel,
                )?;
                if block.frames == 0 {
                    self.source_left = 0;
                } else {
                    self.source_left = self
                        .source_left
                        .checked_sub(u64::from(block.frames))
                        .ok_or(INVALID)?;
                }
                self.input_at = 0;
            }
            let p = self.converter.process(
                &self.input[self.input_at..],
                &mut self.raw[..count * 2],
                self.source_left == 0,
                Some(cancelled),
                context,
            )?;
            self.input_at += p.consumed * self.channels;
            self.converter_done = p.finished != 0;
            self.raw_count = p.produced * 2;
            self.raw_written += p.produced as u64;
            if p.produced > 0 {
                return Ok(());
            }
            if self.converter_done {
                self.raw[..count * 2].fill(0.0);
                self.raw_count = count * 2;
                self.raw_written += count as u64;
                return Ok(());
            }
            if p.consumed == 0 && self.input_at < self.input.len() {
                return Err(INVALID);
            }
        }
    }

    // 배속을 한 번 적용하고 클립의 누적 출력 경계에서만 마지막 반올림 차이를 보정합니다.
    fn render(&mut self, output: &mut [f32], cancel: &AtomicBool) -> Result<(), i32> {
        let mut offset = 0;
        while offset < output.len() {
            check(cancel)?;
            if self.tempo_done {
                output[offset..].fill(0.0);
                break;
            }
            if self.raw_at == self.raw_count && self.raw_written < self.raw_length {
                self.fill_raw(cancel)?;
            }
            let p = self.tempo.process(
                &self.raw[self.raw_at..self.raw_count],
                &mut output[offset..],
                self.raw_written == self.raw_length,
                Some(cancelled),
                cancel as *const _ as usize,
            )?;
            self.raw_at += p.consumed * 2;
            offset += p.produced * 2;
            self.tempo_done = p.finished != 0;
            if !self.tempo_done && p.consumed + p.produced == 0 {
                return Err(INVALID);
            }
        }
        Ok(())
    }
}

// 새 작업 파일만 만들고 최종 게시 전에는 다른 프로세스의 쓰기·삭제를 허용하지 않습니다.
fn writer(path: &Path, final_pass: bool) -> Result<WaveWriter<BufWriter<File>>, i32> {
    let file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .share_mode(1)
        .open(path)
        .map_err(io_code)?;
    WaveWriter::new(
        BufWriter::with_capacity(65536, file),
        48000,
        2,
        3,
        if final_pass { 16 } else { 32 },
    )
}

// 이전 합산 파일과 최대 네 원본을 작은 블록으로 합쳐 입력 핸들과 메모리 사용량을 제한합니다.
fn batch(
    specs: &[ClipSpec],
    total: u64,
    previous: Option<&Path>,
    output: &Path,
    final_pass: bool,
    apply_limiter: bool,
    cancel: &AtomicBool,
) -> Result<(), i32> {
    let mut clips = Vec::new();
    clips
        .try_reserve_exact(specs.len())
        .map_err(|_| ALLOCATION)?;
    for spec in specs {
        check(cancel)?;
        clips.push(Clip::new(spec, cancel)?);
    }
    let mut previous = if let Some(path) = previous {
        Some(
            super::wave::Wave::open(path, cancel)
                .map_err(super::super::packet_decoder::container_code)?
                .ok_or(INVALID)?,
        )
    } else {
        None
    };
    let mut output = writer(output, final_pass)?;
    let mut limiter = if final_pass && apply_limiter {
        Some(Limiter::new(48000, 2, 0.95)?)
    } else {
        None
    };
    let mut mix_buffer = vec![0.0; 8192];
    let mut clip_buffer = vec![0.0; 8192];
    let mut limited = vec![0.0; 8192];
    let mut previous_buffer = Vec::new();
    let mut position = 0;
    let context = cancel as *const _ as usize;
    while position < total {
        check(cancel)?;
        let frames = (total - position).min(4096) as usize;
        let mixed = &mut mix_buffer[..frames * 2];
        mixed.fill(0.0);
        if let Some(reader) = &mut previous {
            let block = reader.read(None, frames, &mut previous_buffer, cancel)?;
            if block.frames as usize != frames {
                return Err(INVALID);
            }
            mixed.copy_from_slice(&previous_buffer);
        }
        for (spec, clip) in specs.iter().zip(&mut clips) {
            let start = position.max(spec.start);
            let end = (position + frames as u64).min(spec.end);
            if start < end {
                let count = (end - start) as usize * 2;
                let begin = (start - position) as usize * 2;
                clip.render(&mut clip_buffer[..count], cancel)?;
                mix::add(
                    &clip_buffer[..count],
                    &mut mixed[begin..begin + count],
                    Some(cancelled),
                    context,
                )?;
            }
        }
        position += frames as u64;
        if let Some(limiter) = &mut limiter {
            let mut at = 0;
            loop {
                let p = limiter.process(
                    &mixed[at..],
                    &mut limited,
                    position == total,
                    Some(cancelled),
                    context,
                )?;
                at += p.consumed * 2;
                output.write(&limited[..p.produced * 2], Some(cancelled), context)?;
                if p.finished != 0 || (at == mixed.len() && position < total) {
                    break;
                }
                if p.consumed + p.produced == 0 {
                    return Err(INVALID);
                }
            }
        } else {
            output.write(mixed, Some(cancelled), context)?;
        }
    }
    if output.finish(Some(cancelled), context)? != total {
        return Err(INVALID);
    }
    Ok(())
}

// 합산 작업 전체를 한 스레드에서 수행하고 성공한 중간 파일만 작업 폴더 안에서 정리합니다.
pub(super) fn render(
    specs: Vec<ClipSpec>,
    total: u64,
    output: PathBuf,
    apply_limiter: bool,
    cancel: &AtomicBool,
) -> Result<(), i32> {
    if specs.is_empty() || total == 0 || !output.is_absolute() {
        return Err(INVALID);
    }
    let parent = output.parent().ok_or(INVALID)?;
    let mut previous: Option<PathBuf> = None;
    let batches = specs.len().div_ceil(4);
    for (index, group) in specs.chunks(4).enumerate() {
        let final_pass = index + 1 == batches;
        let target = if final_pass {
            output.clone()
        } else {
            parent.join(format!("audio-pass-{index}.wav"))
        };
        batch(
            group,
            total,
            previous.as_deref(),
            &target,
            final_pass,
            apply_limiter,
            cancel,
        )?;
        if let Some(previous) = previous.take() {
            std::fs::remove_file(previous).map_err(io_code)?;
        }
        previous = Some(target);
    }
    Ok(())
}
