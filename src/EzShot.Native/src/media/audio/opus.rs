use super::{AudioInfo, BlockInfo, check, resize, transform::AudioTransform};
use crate::INVALID;
use crate::container::opus::OpusReader;
use crate::media::{decoder::Runtime, packet_decoder::container_code};
use std::path::Path;
use std::sync::atomic::AtomicBool;

pub(super) struct Opus {
    reader: OpusReader,
    decoder: AudioTransform,
    pub info: AudioInfo,
    position: u64,
    next: usize,
    decoded: u64,
    cached_start: u64,
    first: bool,
    draining: bool,
    active: bool,
    packet: Vec<u8>,
    pcm: Vec<f32>,
}

impl Opus {
    // Ogg가 지정한 시작 패딩과 마지막 표본을 Rust에서 관리해 이중 제거를 피합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<(Self, Runtime)>, i32> {
        let Some(reader) = OpusReader::open(path, cancel).map_err(container_code)? else {
            return Ok(None);
        };
        let channels = reader.channels;
        let info = AudioInfo {
            sample_rate: 48000,
            channels,
            channel_mask: if channels == 1 { 4 } else { 3 },
            reserved: 0,
            duration: (reader.total * 10_000_000 / 48000) as i64,
            total_frames: reader.total as i64,
        };
        let runtime = Runtime::start()?;
        let decoder = AudioTransform::opus(channels)?;
        Ok(Some((
            Self {
                reader,
                decoder,
                info,
                position: 0,
                next: 0,
                decoded: 0,
                cached_start: 0,
                first: true,
                draining: false,
                active: true,
                packet: Vec::new(),
                pcm: Vec::new(),
            },
            runtime,
        )))
    }

    // 취소·실패 시 작업 상태를 버리되 호출자가 확정한 다음 표본 위치는 보존합니다.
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

    // 여러 패킷에서 요청 범위를 채우고 시작·끝 패딩 및 머리의 음량을 적용합니다.
    fn read_inner(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|v| v < 0) {
            return Err(INVALID);
        }
        let start = seek
            .map_or(self.position, |v| v as u64)
            .min(self.reader.total);
        let count = maximum.min((self.reader.total - start) as usize);
        let channels = self.info.channels as usize;
        resize(output, count * channels)?;
        let mut copied = 0;
        while copied < count {
            let raw = self.reader.skip + start + copied as u64;
            self.obtain(raw, cancel)?;
            let offset = (raw - self.cached_start) as usize;
            let take = (count - copied).min(self.pcm.len() / channels - offset);
            let target = &mut output[copied * channels..(copied + take) * channels];
            target.copy_from_slice(&self.pcm[offset * channels..(offset + take) * channels]);
            if self.reader.gain != 1.0 {
                for value in target {
                    *value *= self.reader.gain;
                }
            }
            copied += take;
        }
        self.position = start + copied as u64;
        Ok(BlockInfo {
            start_frame: start as i64,
            frames: copied as u32,
            reserved: 0,
        })
    }

    // 음성 예측 상태는 처음부터 복원하고 CELT는 최소 80ms 앞의 완료 페이지에서 시작합니다.
    fn restart(&mut self, target: u64) -> Result<(), i32> {
        let preroll = target.saturating_sub(3840);
        let page = self
            .reader
            .pages
            .partition_point(|v| v.end <= preroll)
            .saturating_sub(1);
        let begin = if self.reader.needs_history {
            0
        } else {
            self.reader.pages[page].packet
        };
        self.decoder.reset()?;
        self.next = begin;
        self.decoded = self.reader.packets[begin].start;
        self.cached_start = self.decoded;
        self.pcm.clear();
        self.first = true;
        self.draining = false;
        self.active = true;
        Ok(())
    }

    // 패킷의 실제 출력 표본을 누적하며 시간 표식의 반올림으로 위치가 바뀌지 않게 합니다.
    fn obtain(&mut self, target: u64, cancel: &AtomicBool) -> Result<(), i32> {
        let channels = self.info.channels as usize;
        if self.active
            && target >= self.cached_start
            && target < self.cached_start + (self.pcm.len() / channels) as u64
        {
            return Ok(());
        }
        if !self.active
            || target < self.cached_start
            || (!self.reader.needs_history && target > self.decoded + 5760)
        {
            self.restart(target)?;
        }
        loop {
            check(cancel)?;
            if self.decoder.pop(&mut self.pcm, cancel)?.is_some() {
                let frames = self.pcm.len() / channels;
                if frames == 0 {
                    return Err(INVALID);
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
            if self.next == self.reader.packets.len() {
                self.decoder.drain()?;
                self.draining = true;
                continue;
            }
            let record = &self.reader.packets[self.next];
            let timestamp = (record.start * 10_000_000 / 48000) as i64;
            let frames = record.frames;
            self.reader
                .read(self.next, &mut self.packet, cancel)
                .map_err(container_code)?;
            self.decoder
                .push(&self.packet, timestamp, frames, self.first, cancel)?;
            self.first = false;
            self.next += 1;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::container::opus::tests::{Fixture, silence};
    use std::sync::atomic::Ordering;

    // 실제 변환기의 모노·스테레오 길이·탐색·취소 복구·끝 경계를 검증합니다.
    #[test]
    fn opus_exact_bounds_seek_and_cancel() {
        for channels in [1, 2] {
            let fixture = Fixture::new(&silence(channels, 312, 29112, 0, 0));
            let cancel = AtomicBool::new(false);
            let (mut source, runtime) = Opus::open(&fixture.0, &cancel).unwrap().unwrap();
            let mut pcm = Vec::new();
            assert_eq!(source.info.total_frames, 28800);
            for position in [0, 13, 4801, 13000, 28783, 28800, 40000, 0] {
                let block = source
                    .read(Some(position), 4096, &mut pcm, &cancel)
                    .unwrap();
                assert_eq!(block.start_frame, position.min(28800));
                assert_eq!(block.frames, (28800 - position.min(28800)).min(4096) as u32);
                assert_eq!(pcm.len(), block.frames as usize * channels as usize);
                assert!(pcm.iter().all(|v| v.abs() < 0.000001));
            }
            cancel.store(true, Ordering::Relaxed);
            assert_eq!(
                source.read(Some(20000), 31, &mut pcm, &cancel).unwrap_err(),
                crate::CANCELLED
            );
            cancel.store(false, Ordering::Relaxed);
            let block = source.read(None, 31, &mut pcm, &cancel).unwrap();
            assert_eq!(block.start_frame, 4096);
            assert_eq!(block.frames, 31);
            drop(source);
            drop(runtime);
        }
    }
}
