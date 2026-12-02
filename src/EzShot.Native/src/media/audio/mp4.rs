use super::{AudioInfo, BlockInfo, aac::Config, check, resize, transform::AudioTransform};
use crate::container::{Error, mp4::audio::AudioReader};
use crate::media::{decoder::Runtime, packet_decoder::container_code};
use crate::{ALLOCATION, INVALID};
use std::collections::VecDeque;
use std::fs::File;
use std::io::Read;
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};

#[derive(Clone, Copy)]
struct Window {
    begin: u64,
    end_packet: usize,
    output: u64,
    length: u64,
}

pub(super) struct Mp4Aac {
    reader: AudioReader,
    decoder: AudioTransform,
    config: Config,
    windows: Vec<Window>,
    pub info: AudioInfo,
    position: u64,
    active: Option<usize>,
    next: usize,
    first: bool,
    draining: bool,
    queue: VecDeque<usize>,
    cached: Option<usize>,
    encoded: Vec<u8>,
    pcm: Vec<f32>,
}

impl Mp4Aac {
    // MP4 AAC의 패킷 색인과 편집 목록을 검사한 뒤 전용 작업자 안에서 디코더를 준비합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<(Self, Runtime)>, i32> {
        let opened = (|| {
            let mut file = File::open(path)?;
            if file.metadata()?.len() < 8 {
                return Ok(None);
            }
            let mut header = [0; 8];
            file.read_exact(&mut header)?;
            if ![
                *b"ftyp", *b"styp", *b"moov", *b"free", *b"skip", *b"wide", *b"mdat", *b"moof",
            ]
            .contains(&header[4..8].try_into().unwrap())
            {
                return Ok(None);
            }
            let reader = match AudioReader::open(path, cancel) {
                Ok(reader) => reader,
                Err(Error::Unsupported(_)) => return Ok(None),
                Err(error) => return Err(error),
            };
            let first = &reader.descriptions[reader.samples[0].description as usize];
            if reader
                .samples
                .iter()
                .any(|sample| sample.decode_ticks != sample.presentation_ticks)
            {
                return Err(Error::Unsupported("AAC 오디오 표시 순서 오프셋"));
            }
            let config = match Config::parse(&first.configuration) {
                Ok(config) => config,
                Err(Error::Unsupported(_)) => return Ok(None),
                Err(error) => return Err(error),
            };
            for description in &reader.descriptions {
                if description.configuration != first.configuration {
                    return Err(Error::Unsupported("MP4 AAC 도중 코덱 설정 교체"));
                }
                // MPEG 오디오의 실제 채널 수는 설명 항목의 호환용 기본값보다 ASC를 우선합니다.
                if description.rate != 0 && description.rate != config.rate {
                    return Err(Error::Invalid("MP4·AAC 표본률 불일치"));
                }
                if description.channels != 2 && description.channels != config.channels {
                    return Err(Error::Invalid("MP4·AAC 채널 수 불일치"));
                }
            }
            let windows = windows(&reader, config, cancel)?;
            Ok(Some((reader, config, windows)))
        })()
        .map_err(container_code)?;
        let Some((reader, config, windows)) = opened else {
            return Ok(None);
        };
        let total = windows.last().map_or(0, |w| w.output + w.length);
        let info = AudioInfo {
            sample_rate: config.rate,
            channels: config.channels,
            channel_mask: config.mask,
            reserved: 0,
            duration: reader.duration_ticks,
            total_frames: i64::try_from(total).map_err(|_| INVALID)?,
        };
        let runtime = Runtime::start()?;
        let decoder = AudioTransform::aac(
            &reader.descriptions[reader.samples[0].description as usize].configuration,
            config,
        )?;
        Ok(Some((
            Self {
                reader,
                decoder,
                config,
                windows,
                info,
                position: 0,
                active: None,
                next: 0,
                first: true,
                draining: false,
                queue: VecDeque::new(),
                cached: None,
                encoded: Vec::new(),
                pcm: Vec::new(),
            },
            runtime,
        )))
    }

    // 편집된 오디오의 표본 좌표로 탐색하며 반환 버퍼를 채우고 끝 위치를 정확히 제한합니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        let result = self.read_inner(seek, maximum, output, cancel);
        if result.is_err() {
            self.active = None;
            self.cached = None;
        }
        result
    }

    // 성공한 읽기만 위치를 확정하고 호출자가 요청한 표본 범위를 채웁니다.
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
        let start = seek
            .map_or(self.position, |value| value as u64)
            .min(self.info.total_frames as u64);
        let count = maximum.min((self.info.total_frames as u64 - start) as usize);
        let channels = self.info.channels as usize;
        resize(output, count * channels)?;
        let mut copied = 0;
        while copied < count {
            check(cancel)?;
            let position = start + copied as u64;
            let index = self
                .windows
                .partition_point(|window| window.output + window.length <= position);
            let window = *self.windows.get(index).ok_or(INVALID)?;
            let raw = window.begin + position - window.output;
            let packet = (raw / u64::from(self.config.frames)) as usize;
            self.obtain(index, packet, cancel)?;
            let offset = (raw % u64::from(self.config.frames)) as usize;
            let take = (count - copied)
                .min(self.config.frames as usize - offset)
                .min((window.output + window.length - position) as usize);
            output[copied * channels..(copied + take) * channels]
                .copy_from_slice(&self.pcm[offset * channels..(offset + take) * channels]);
            copied += take;
        }
        self.position = start + copied as u64;
        Ok(BlockInfo {
            start_frame: start as i64,
            frames: copied as u32,
            reserved: 0,
        })
    }

    // 되감기는 처음부터 난수 상태를 복원하고 앞으로 탐색할 때는 기존 해독 상태를 이어갑니다.
    fn obtain(&mut self, window: usize, packet: usize, cancel: &AtomicBool) -> Result<(), i32> {
        if self.active == Some(window) && self.cached == Some(packet) {
            return Ok(());
        }
        if self.active != Some(window)
            || self.cached.is_some_and(|cached| packet < cached)
        {
            self.decoder.reset()?;
            self.queue.clear();
            self.cached = None;
            self.next = 0;
            self.active = Some(window);
            self.first = true;
            self.draining = false;
        }
        loop {
            check(cancel)?;
            let discard = self.queue.front().is_some_and(|&decoded| decoded < packet);
            let frames = if discard {
                self.decoder.discard(cancel)?.map(|(_, frames)| frames)
            } else {
                self.decoder.pop(&mut self.pcm, cancel)?.map(|_| {
                    self.pcm.len() / self.info.channels as usize
                })
            };
            if let Some(frames) = frames {
                let decoded = self.queue.pop_front().ok_or(INVALID)?;
                if frames != self.config.frames as usize || decoded > packet {
                    return Err(INVALID);
                }
                if decoded == packet {
                    self.cached = Some(packet);
                    return Ok(());
                }
                continue;
            }
            if self.draining {
                return Err(INVALID);
            }
            if self.next >= self.windows[window].end_packet {
                self.decoder.drain()?;
                self.draining = true;
                continue;
            }
            self.reader
                .read_packet(self.next, &mut self.encoded, cancel)
                .map_err(container_code)?;
            if self.queue.len() >= 64 {
                return Err(INVALID);
            }
            let time = i64::try_from(
                self.next as i128 * i128::from(self.config.frames) * 10_000_000
                    / i128::from(self.config.rate),
            )
            .map_err(|_| INVALID)?;
            self.decoder
                .push(&self.encoded, time, self.config.frames, self.first, cancel)?;
            self.queue.try_reserve(1).map_err(|_| ALLOCATION)?;
            self.queue.push_back(self.next);
            self.first = false;
            self.next += 1;
        }
    }
}

// 편집 목록의 시작 패딩·패킷 선택과 원시 PCM의 연속 표본 좌표를 구성합니다.
fn windows(
    reader: &AudioReader,
    config: Config,
    cancel: &AtomicBool,
) -> crate::container::Result<Vec<Window>> {
    let frame = u64::from(config.frames);
    let raw_total = (reader.samples.len() as u64)
        .checked_mul(frame)
        .ok_or(Error::Limit)?;
    if reader.edits.is_empty() {
        return Ok(vec![Window {
            begin: 0,
            end_packet: reader.samples.len(),
            output: 0,
            length: raw_total,
        }]);
    }
    let mut result = Vec::new();
    result
        .try_reserve_exact(reader.edits.len())
        .map_err(|_| Error::Limit)?;
    let mut output = 0u64;
    for edit in &reader.edits {
        if cancel.load(Ordering::Relaxed) {
            return Err(Error::Cancelled);
        }
        if edit.media_time < 0 || edit.duration == 0 {
            continue;
        }
        let first = reader.begin_packet(edit.media_time);
        let origin = reader
            .decode_units(first)
            .ok_or(Error::Invalid("AAC 패킷 시각 누락"))?;
        let skip = u64::try_from(
            ((i128::from(edit.media_time) - i128::from(origin)) * i128::from(config.rate)
                + i128::from(reader.timescale) / 2)
                / i128::from(reader.timescale),
        )
        .map_err(|_| Error::Limit)?;
        let begin = (first as u64)
            .checked_mul(frame)
            .and_then(|value| value.checked_add(skip))
            .ok_or(Error::Limit)?;
        let end = reader.end_packet(*edit);
        let end_frame = (end as u64).checked_mul(frame).ok_or(Error::Limit)?;
        if begin >= end_frame {
            continue;
        }
        let length = end_frame - begin;
        result.push(Window {
            begin,
            end_packet: end,
            output,
            length,
        });
        output = output
            .checked_add(length)
            .filter(|value| *value <= i64::MAX as u64)
            .ok_or(Error::Limit)?;
    }
    Ok(result)
}
