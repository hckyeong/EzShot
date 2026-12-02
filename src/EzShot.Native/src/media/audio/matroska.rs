use super::{AudioInfo, BlockInfo, check, flac, resize};
use crate::INVALID;
use crate::codec::flac::{StreamInfo, decode, inspect};
use crate::container::{
    Error, Result,
    matroska::{MatroskaReader, PacketPosition},
};
use crate::media::packet_decoder::container_code;
use std::fs::File;
use std::io::{Cursor, Read};
use std::path::Path;
use std::sync::atomic::AtomicBool;

#[derive(Clone, Copy)]
struct Point {
    sample: u64,
    position: PacketPosition,
}

pub(super) struct MatroskaFlac {
    reader: MatroskaReader,
    pub info: AudioInfo,
    stream: StreamInfo,
    encoded: Vec<u8>,
    plane: Vec<i64>,
    points: Vec<Point>,
    spacing: u64,
    position: u64,
    expected: u64,
    frame_start: u64,
    frame_size: usize,
    frame_skip: usize,
    plane_size: usize,
    end: Option<u64>,
}

impl MatroskaFlac {
    // 파일 확장자 대신 EBML과 첫 활성 오디오의 코덱을 확인해 직접 경로를 선택합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<Self>> {
        let mut file = File::open(path)?;
        let mut magic = [0u8; 4];
        if file.metadata()?.len() < 4 {
            return Ok(None);
        }
        file.read_exact(&mut magic)?;
        if magic != [0x1a, 0x45, 0xdf, 0xa3] {
            return Ok(None);
        }
        let reader = MatroskaReader::open_audio(path, cancel)?;
        let track = reader.track();
        if track.codec != "A_FLAC" {
            return Ok(None);
        }
        let (stream, mask) = configuration(&track.configuration, cancel)?;
        if track.sample_rate != f64::from(stream.rate)
            || track.channels != stream.channels as u64
            || track
                .output_sample_rate
                .is_some_and(|rate| rate != f64::from(stream.rate))
            || track
                .audio_depth
                .is_some_and(|depth| depth != u64::from(stream.depth))
        {
            return Err(Error::Invalid("Matroska·FLAC 오디오 정보 불일치"));
        }
        if track.codec_delay != 0 || track.emphasis != 0 {
            return Err(Error::Unsupported("FLAC 코덱 지연·강조 보정"));
        }
        let info = AudioInfo {
            sample_rate: stream.rate,
            channels: stream.channels as u32,
            channel_mask: mask,
            reserved: 0,
            duration: reader.duration().unwrap_or(0),
            total_frames: -1,
        };
        Ok(Some(Self {
            reader,
            info,
            stream,
            encoded: Vec::new(),
            plane: Vec::new(),
            points: Vec::new(),
            spacing: u64::from(stream.rate),
            position: 0,
            expected: 0,
            frame_start: 0,
            frame_size: 0,
            frame_skip: 0,
            plane_size: 0,
            end: None,
        }))
    }

    // 연속 표본 좌표의 요청을 처리하며 컨테이너 시각과 표본 위치를 혼동하지 않습니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> std::result::Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|target| target < 0) {
            return Err(INVALID);
        }
        let target = seek.map_or(self.position, |target| target as u64);
        let target = self.end.map_or(target, |end| target.min(end));
        if seek.is_some()
            && (self.frame_size == 0
                || target < self.frame_start
                || target >= self.frame_start + self.frame_size as u64)
        {
            let index = self.points.partition_point(|point| point.sample <= target);
            let point = index.checked_sub(1).map(|index| self.points[index]);
            self.reader
                .restore(point.map(|p| p.position), cancel)
                .map_err(container_code)?;
            self.expected = point.map_or(0, |p| p.sample);
            self.frame_size = 0;
        }
        resize(output, maximum * self.stream.channels)?;
        let mut copied = 0;
        while copied < maximum
            && self
                .prepare(target + copied as u64, cancel)
                .map_err(container_code)?
        {
            let offset = (target + copied as u64 - self.frame_start) as usize;
            let count = (maximum - copied).min(self.frame_size - offset);
            flac::interleave(
                &self.plane,
                self.plane_size,
                self.frame_skip + offset,
                &mut output[copied * self.stream.channels..(copied + count) * self.stream.channels],
                self.stream.channels,
                1.0 / (1u64 << (self.stream.depth - 1)) as f32,
                cancel,
            )?;
            copied += count;
        }
        output.truncate(copied * self.stream.channels);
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

    // 탐색 중 헤더만 읽고 목표 프레임부터 본문을 해독하며 패딩 표본은 제외합니다.
    fn prepare(&mut self, target: u64, cancel: &AtomicBool) -> Result<bool> {
        while self.frame_size == 0 || target >= self.frame_start + self.frame_size as u64 {
            check(cancel).map_err(|_| Error::Cancelled)?;
            let Some(packet) = self.reader.read_packet(&mut self.encoded, cancel)? else {
                self.end = Some(self.expected);
                self.frame_size = 0;
                return Ok(false);
            };
            let header = inspect(&self.encoded, &self.stream, cancel)?;
            let padding = (u128::from(packet.discard_padding_ns.unsigned_abs())
                * u128::from(self.stream.rate)
                + 500_000_000)
                / 1_000_000_000;
            if padding > header.frames as u128 {
                return Err(Error::Unsupported("여러 FLAC 프레임에 걸친 제거 패딩"));
            }
            let keep = header.frames - padding as usize;
            let end = self
                .expected
                .checked_add(keep as u64)
                .filter(|end| *end <= i64::MAX as u64)
                .ok_or(Error::Limit)?;
            self.remember(Point {
                sample: self.expected,
                position: packet.position,
            })?;
            let begin = self.expected;
            self.expected = end;
            if target >= end {
                continue;
            }
            let decoded = decode(&self.encoded, &self.stream, &mut self.plane, cancel)?;
            if decoded.bytes != self.encoded.len() {
                return Err(Error::Invalid(
                    "Matroska FLAC 패킷에 여러 프레임·후행 데이터",
                ));
            }
            self.frame_start = begin;
            self.frame_size = keep;
            self.frame_skip = if packet.discard_padding_ns < 0 {
                padding as usize
            } else {
                0
            };
            self.plane_size = header.frames;
        }
        Ok(true)
    }

    // 처음 읽는 구간의 정확한 패킷 위치를 최대 65,536개로 제한해 저장합니다.
    fn remember(&mut self, point: Point) -> Result<()> {
        if self
            .points
            .last()
            .is_some_and(|last| point.sample < last.sample.saturating_add(self.spacing))
        {
            return Ok(());
        }
        if self.points.len() == 65536 {
            let mut index = 0usize;
            self.points.retain(|_| {
                let keep = index.is_multiple_of(2);
                index += 1;
                keep
            });
            self.spacing = self.spacing.saturating_mul(2);
            return self.remember(point);
        }
        self.points.try_reserve(1).map_err(|_| Error::Limit)?;
        self.points.push(point);
        Ok(())
    }
}

// 코덱 설정의 FLAC 메타데이터만 읽고 스트림 정보·채널 배치를 검증합니다.
fn configuration(data: &[u8], cancel: &AtomicBool) -> Result<(StreamInfo, u32)> {
    if !data.starts_with(b"fLaC") {
        return Err(Error::Invalid("Matroska FLAC 서명"));
    }
    let mut position = 4usize;
    let mut info = None;
    let mut mask = None;
    let mut comments_seen = false;
    loop {
        check(cancel).map_err(|_| Error::Cancelled)?;
        let header = data
            .get(position..position + 4)
            .ok_or(Error::Invalid("FLAC 코덱 설정 헤더"))?;
        let size = u32::from_be_bytes([0, header[1], header[2], header[3]]) as usize;
        let kind = header[0] & 127;
        let end = position + 4 + size;
        let bytes = data
            .get(position + 4..end)
            .ok_or(Error::Invalid("FLAC 코덱 설정 길이"))?;
        if kind == 127 || (info.is_none() && kind != 0) {
            return Err(Error::Invalid("FLAC 코덱 설정 순서"));
        }
        match kind {
            0 => {
                if info.is_some() {
                    return Err(Error::Invalid("FLAC 스트림 정보 중복"));
                }
                info = Some(StreamInfo::parse(bytes)?);
            }
            4 => {
                if comments_seen {
                    return Err(Error::Invalid("FLAC 설명 중복"));
                }
                comments_seen = true;
                mask = flac::comments(&mut Cursor::new(bytes), bytes.len() as u64, cancel)?;
            }
            _ => (),
        }
        position = end;
        if header[0] & 128 != 0 {
            break;
        }
    }
    if position != data.len() {
        return Err(Error::Invalid("FLAC 코덱 설정 후행 데이터"));
    }
    let info = info.ok_or(Error::Invalid("FLAC 스트림 정보 없음"))?;
    let mask = mask.unwrap_or([4, 3, 7, 0x33, 0x37, 0x3f, 0x70f, 0x63f][info.channels - 1]);
    if mask != 0 && mask.count_ones() as usize != info.channels {
        return Err(Error::Invalid("FLAC 채널 배치"));
    }
    Ok((info, mask))
}
