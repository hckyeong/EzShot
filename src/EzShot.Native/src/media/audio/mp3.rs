use super::{AudioInfo, BlockInfo, check, resize, transform::AudioTransform};
use crate::INVALID;
use crate::container::mp3::Mp3Reader;
use crate::media::{decoder::Runtime, packet_decoder::container_code};
use std::path::Path;
use std::sync::atomic::AtomicBool;

// MPEG Layer III 합성 필터의 기준 지연이며 파일에 기록된 인코더 지연과 별개입니다.
const SYNTHESIS_DELAY: u64 = 529;

pub(super) struct Mp3 {
    reader: Mp3Reader,
    decoder: AudioTransform,
    pub info: AudioInfo,
    skip: u64,
    position: u64,
    next: usize,
    decoded: u64,
    cached_start: u64,
    first: bool,
    first_packet: bool,
    draining: bool,
    active: bool,
    packet: Vec<u8>,
    pcm: Vec<f32>,
}
impl Mp3 {
    // 지연 정보가 있는 MP3를 직접 열어 태그 프레임·선행 지연·마지막 패딩을 분리합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<(Self, Runtime)>, i32> {
        let Some(reader) = Mp3Reader::open(path, cancel).map_err(container_code)? else {
            return Ok(None);
        };
        let Some(delay) = reader.delay else {
            return Ok(None);
        };
        let raw = reader.frames.len() as u64 * u64::from(reader.header.samples);
        let skip = u64::from(delay) + SYNTHESIS_DELAY;
        let tail = u64::from(reader.padding).saturating_sub(SYNTHESIS_DELAY);
        let total = raw.checked_sub(skip + tail).ok_or(INVALID)?;
        let rate = reader.header.rate;
        let channels = reader.header.channels;
        let info = AudioInfo {
            sample_rate: rate,
            channels,
            channel_mask: if channels == 1 { 4 } else { 3 },
            reserved: 0,
            duration: (total * 10_000_000 / u64::from(rate)) as i64,
            total_frames: total as i64,
        };
        let runtime = Runtime::start()?;
        let decoder = AudioTransform::mp3(rate, channels)?;
        Ok(Some((
            Self {
                reader,
                decoder,
                info,
                skip,
                position: 0,
                next: 0,
                decoded: 0,
                cached_start: 0,
                first: true,
                first_packet: true,
                draining: false,
                active: true,
                packet: Vec::new(),
                pcm: Vec::new(),
            },
            runtime,
        )))
    }

    // 요청한 원본 표본 범위를 채우고 오류·취소 뒤에는 해독 상태를 다시 구성합니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        let result = self.read_inner(seek, maximum, output, cancel);
        if result.is_err() {
            self.active = false;
            self.pcm.clear();
        }
        result
    }

    // 패딩을 제외한 정확한 길이와 연속 표본 좌표를 호출자에게 반환합니다.
    fn read_inner(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|frame| frame < 0) {
            return Err(INVALID);
        }
        let start = seek
            .map_or(self.position, |v| v as u64)
            .min(self.info.total_frames as u64);
        let count = maximum.min((self.info.total_frames as u64 - start) as usize);
        let channels = self.info.channels as usize;
        resize(output, count * channels)?;
        let mut copied = 0;
        while copied < count {
            let raw = self.skip + start + copied as u64;
            self.obtain(raw, cancel)?;
            let offset = (raw - self.cached_start) as usize;
            let take = (count - copied).min(self.pcm.len() / channels - offset);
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

    // 탐색 시 비트 저장소 최대 길이와 필터 겹침 두 프레임을 먼저 공급해 전체 재해독을 피합니다.
    fn restart(&mut self, target: u64) -> Result<(), i32> {
        let samples = u64::from(self.reader.header.samples);
        let mut begin = (target / samples) as usize;
        begin = begin.saturating_sub(2).min(self.reader.frames.len() - 1);
        let reservoir = if self.reader.header.samples == 1152 {
            511
        } else {
            255
        };
        let mut available = 0;
        while begin > 0 && available < reservoir {
            begin -= 1;
            available += usize::from(self.reader.frames[begin].main_bytes);
        }
        self.decoder.reset()?;
        self.next = begin;
        self.decoded = begin as u64 * samples;
        self.pcm.clear();
        self.first = true;
        self.first_packet = true;
        self.draining = false;
        self.active = true;
        Ok(())
    }

    // 운영체제가 제거한 첫 출력 지연을 실제 블록 길이로 구하고 이후 위치는 표본 수로 누적합니다.
    fn obtain(&mut self, target: u64, cancel: &AtomicBool) -> Result<(), i32> {
        let channels = self.info.channels as usize;
        if self.active
            && target >= self.cached_start
            && target < self.cached_start + (self.pcm.len() / channels) as u64
        {
            return Ok(());
        }
        let frame_size = u64::from(self.reader.header.samples);
        if !self.active || target < self.cached_start || target > self.decoded + frame_size * 4 {
            self.restart(target)?;
        }
        loop {
            check(cancel)?;
            if self.decoder.pop(&mut self.pcm, cancel)?.is_some() {
                let frames = self.pcm.len() / channels;
                if frames == 0 {
                    return Err(INVALID);
                }
                if self.first {
                    self.decoded += (frame_size - frames as u64 % frame_size) % frame_size;
                    self.first = false;
                }
                self.cached_start = self.decoded;
                self.decoded += frames as u64;
                if target < self.cached_start {
                    return Err(INVALID);
                }
                if target < self.decoded {
                    return Ok(());
                }
                continue;
            }
            if self.draining {
                return Err(INVALID);
            }
            if self.next == self.reader.frames.len() {
                self.decoder.drain()?;
                self.draining = true;
                continue;
            }
            self.reader
                .read(self.next, &mut self.packet, cancel)
                .map_err(container_code)?;
            let timestamp = self.next as i64 * i64::from(self.reader.header.samples) * 10_000_000
                / i64::from(self.info.sample_rate);
            self.decoder.push(
                &self.packet,
                timestamp,
                self.reader.header.samples,
                self.first_packet,
                cancel,
            )?;
            self.first_packet = false;
            self.next += 1;
        }
    }
}
