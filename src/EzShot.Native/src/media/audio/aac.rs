mod config;
use super::{AudioInfo, BlockInfo, check, resize, transform::AudioTransform};
use crate::container::{
    Error,
    matroska::MatroskaReader,
};
use crate::media::{decoder::Runtime, packet_decoder::container_code};
use crate::{ALLOCATION, INVALID};
pub(super) use config::Config;
use std::collections::VecDeque;
use std::fs::File;
use std::io::Read;
use std::path::Path;
use std::sync::atomic::AtomicBool;

struct Trim {
    start: u64,
    skip: usize,
    keep: usize,
}
pub(super) struct Aac {
    reader: MatroskaReader,
    decoder: AudioTransform,
    config: Config,
    pub info: AudioInfo,
    encoded: Vec<u8>,
    pcm: Vec<f32>,
    queue: VecDeque<Trim>,
    initial_delay: u64,
    delay: u64,
    raw: u64,
    expected: u64,
    position: u64,
    frame_start: u64,
    frame_skip: usize,
    frame_size: usize,
    first: bool,
    draining: bool,
    end: Option<u64>,
}

impl Aac {
    // MKV AAC-LC의 설정·시작 패딩을 읽은 뒤 전용 작업자의 Windows 변환기를 준비합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<(Self, Runtime)>, i32> {
        let opened = (|| {
            let mut file = File::open(path)?;
            if file.metadata()?.len() < 4 {
                return Ok(None);
            }
            let mut magic = [0; 4];
            file.read_exact(&mut magic)?;
            if magic != [0x1a, 0x45, 0xdf, 0xa3] {
                return Ok(None);
            }
            let reader = MatroskaReader::open_audio(path, cancel)?;
            let track = reader.track();
            if track.codec != "A_AAC" {
                return Ok(None);
            }
            let config = match Config::parse(&track.configuration) {
                Ok(config) => config,
                Err(Error::Unsupported(_)) => return Ok(None),
                Err(error) => return Err(error),
            };
            if track.sample_rate != f64::from(config.rate)
                || track.channels != u64::from(config.channels)
                || track
                    .output_sample_rate
                    .is_some_and(|rate| rate != f64::from(config.rate))
            {
                return Err(Error::Invalid("MKV·AAC 표본률·채널 불일치"));
            }
            if track.emphasis != 0 {
                return Err(Error::Unsupported("AAC 강조 보정"));
            }
            let delay = samples(track.codec_delay, config.rate)?;
            Ok(Some((reader, config, delay)))
        })()
        .map_err(container_code)?;
        let Some((reader, config, delay)) = opened else {
            return Ok(None);
        };
        let runtime = Runtime::start()?;
        let decoder = AudioTransform::aac(&reader.track().configuration, config)?;
        let info = AudioInfo {
            sample_rate: config.rate,
            channels: config.channels,
            channel_mask: config.mask,
            reserved: 0,
            duration: reader.duration().unwrap_or(0),
            total_frames: -1,
        };
        Ok(Some((
            Self {
                reader,
                decoder,
                config,
                info,
                encoded: Vec::new(),
                pcm: Vec::new(),
                queue: VecDeque::new(),
                initial_delay: delay,
                delay,
                raw: 0,
                expected: 0,
                position: 0,
                frame_start: 0,
                frame_skip: 0,
                frame_size: 0,
                first: true,
                draining: false,
                end: None,
            },
            runtime,
        )))
    }

    // 앞뒤 탐색과 패딩 제거를 실제 표본 좌표로 처리하고 제한된 출력 버퍼를 채웁니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        let result = self.read_inner(seek, maximum, output, cancel);
        if result.is_err() {
            self.frame_size = 0;
        }
        result
    }

    // 성공한 출력만 표본 위치에 반영하며 실패한 버퍼는 다음 탐색에서 다시 해독합니다.
    fn read_inner(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|target| target < 0) {
            return Err(INVALID);
        }
        let target = seek.map_or(self.position, |target| target as u64);
        let target = self.end.map_or(target, |end| target.min(end));
        if seek.is_some() && (self.frame_size == 0 || target < self.frame_start) {
            self.reader.restore(None, cancel).map_err(container_code)?;
            self.decoder.reset()?;
            self.queue.clear();
            self.frame_size = 0;
            self.first = true;
            self.draining = false;
            self.raw = 0;
            self.expected = 0;
            self.delay = self.initial_delay;
        }
        let channels = self.info.channels as usize;
        resize(output, maximum * channels)?;
        let mut copied = 0;
        while copied < maximum && self.prepare(target + copied as u64, cancel)? {
            let offset = (target + copied as u64 - self.frame_start) as usize;
            let count = (maximum - copied).min(self.frame_size - offset);
            let start = (self.frame_skip + offset) * channels;
            output[copied * channels..(copied + count) * channels]
                .copy_from_slice(&self.pcm[start..start + count * channels]);
            copied += count;
        }
        output.truncate(copied * channels);
        let start = if copied == 0 {
            self.end.map_or(target, |end| target.min(end))
        } else {
            target
        };
        self.position = start + copied as u64;
        Ok(BlockInfo {
            start_frame: start as i64,
            frames: copied as u32,
            reserved: 0,
        })
    }

    // 모든 선행 패킷으로 잡음 난수·겹침 상태를 복원하고 필요 없는 출력은 복사 없이 소비합니다.
    fn prepare(&mut self, target: u64, cancel: &AtomicBool) -> Result<bool, i32> {
        while self.frame_size == 0 || target >= self.frame_start + self.frame_size as u64 {
            check(cancel)?;
            let discard = self.queue.front().is_some_and(|trim| {
                trim.start.saturating_add(trim.keep as u64) <= target
            });
            let frames = if discard {
                self.decoder.discard(cancel)?.map(|(_, frames)| frames)
            } else {
                self.decoder.pop(&mut self.pcm, cancel)?.map(|_| {
                    self.pcm.len() / self.info.channels as usize
                })
            };
            if let Some(frames) = frames {
                let trim = self.queue.pop_front().ok_or(INVALID)?;
                if frames != self.config.frames as usize {
                    return Err(INVALID);
                }
                self.frame_start = trim.start;
                self.frame_skip = trim.skip;
                self.frame_size = if discard { 0 } else { trim.keep };
                continue;
            }
            if self.draining {
                if !self.queue.is_empty() {
                    return Err(INVALID);
                }
                self.end = Some(self.expected);
                self.frame_size = 0;
                return Ok(false);
            }
            let Some(packet) = self
                .reader
                .read_packet(&mut self.encoded, cancel)
                .map_err(container_code)?
            else {
                self.decoder.drain()?;
                self.draining = true;
                continue;
            };
            let frames = u64::from(self.config.frames);
            let initial = self.delay.min(frames);
            self.delay -= initial;
            let padding = samples(packet.discard_padding_ns.unsigned_abs(), self.config.rate)
                .map_err(container_code)?;
            if padding > frames - initial {
                return Err(INVALID);
            }
            let skip = initial
                + if packet.discard_padding_ns < 0 {
                    padding
                } else {
                    0
                };
            let keep = frames - initial - padding;
            let start = self.expected;
            self.expected = self
                .expected
                .checked_add(keep)
                .filter(|value| *value <= i64::MAX as u64)
                .ok_or(INVALID)?;
            let time =
                i64::try_from(i128::from(self.raw) * 10_000_000 / i128::from(self.config.rate))
                    .map_err(|_| INVALID)?;
            self.raw = self.raw.checked_add(frames).ok_or(INVALID)?;
            if self.queue.len() >= 64 {
                return Err(INVALID);
            }
            self.decoder
                .push(&self.encoded, time, self.config.frames, self.first, cancel)?;
            self.first = false;
            self.queue.try_reserve(1).map_err(|_| ALLOCATION)?;
            self.queue.push_back(Trim {
                start,
                skip: skip as usize,
                keep: keep as usize,
            });
        }
        Ok(true)
    }


}

// Matroska 나노초 패딩을 표본률로 한 번만 반올림해 표본 수로 변환합니다.
fn samples(ns: u64, rate: u32) -> crate::container::Result<u64> {
    u64::try_from((u128::from(ns) * u128::from(rate) + 500_000_000) / 1_000_000_000)
        .map_err(|_| Error::Limit)
}
