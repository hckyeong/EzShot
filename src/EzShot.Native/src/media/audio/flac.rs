use super::{AudioInfo, BlockInfo, check, resize};
use crate::INVALID;
use crate::codec::flac::{Header, StreamInfo, decode};
use crate::container::{Error, Result};
use crate::media::packet_decoder::container_code;
use std::fs::File;
use std::io::{BufReader, Read, Seek, SeekFrom};
use std::path::Path;
use std::sync::atomic::AtomicBool;

const MAX_POINTS: usize = 65536;
#[derive(Clone, Copy)]
struct Point {
    sample: u64,
    offset: u64,
}
pub(super) struct Flac {
    file: BufReader<File>,
    pub info: AudioInfo,
    stream: StreamInfo,
    first: u64,
    length: u64,
    points: Vec<Point>,
    spacing: u64,
    plane: Vec<i64>,
    frame_start: u64,
    frame_size: usize,
    position: u64,
    expected: u64,
    strategy: Option<bool>,
    encoded: Vec<u8>,
    encoded_start: usize,
    encoded_base: u64,
}
impl Flac {
    // 메타데이터만 읽어 파일을 열고 오디오 표본은 최초 요청부터 해독합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<Self>> {
        let raw = File::open(path)?;
        let length = raw.metadata()?.len();
        let mut file = BufReader::with_capacity(32768, raw);
        if length < 4 {
            return Ok(None);
        }
        let mut magic = [0u8; 4];
        file.read_exact(&mut magic)?;
        if &magic != b"fLaC" {
            return Ok(None);
        }
        let mut info = None;
        let mut points = Vec::new();
        let mut seek_seen = false;
        let mut comments_seen = false;
        let mut channel_mask = None;
        let mut chunks = 0;
        let first = loop {
            chunks += 1;
            if chunks > 16384 {
                return Err(Error::Limit);
            }
            check(cancel).map_err(|_| Error::Cancelled)?;
            let position = file.stream_position()?;
            if position.checked_add(4).is_none_or(|end| end > length) {
                return Err(Error::Invalid("잘린 FLAC 메타데이터"));
            }
            let mut header = [0; 4];
            file.read_exact(&mut header)?;
            let kind = header[0] & 127;
            let size = u32::from_be_bytes([0, header[1], header[2], header[3]]) as u64;
            let end = position + 4 + size;
            if end > length || kind == 127 || (info.is_none() && kind != 0) {
                return Err(Error::Invalid("FLAC 메타데이터 경계"));
            }
            match kind {
                0 => {
                    if info.is_some() || size != 34 {
                        return Err(Error::Invalid("FLAC 중복 스트림 정보"));
                    }
                    let mut bytes = [0; 34];
                    file.read_exact(&mut bytes)?;
                    info = Some(StreamInfo::parse(&bytes)?);
                }
                3 => {
                    if seek_seen || !size.is_multiple_of(18) {
                        return Err(Error::Invalid("FLAC 탐색 표"));
                    }
                    seek_seen = true;
                    let count = size / 18;
                    let stride = count.div_ceil(MAX_POINTS as u64).max(1);
                    let mut previous = None;
                    let mut placeholder = false;
                    points
                        .try_reserve_exact(count.div_ceil(stride) as usize)
                        .map_err(|_| Error::Limit)?;
                    for index in 0..count {
                        if index.is_multiple_of(256) {
                            check(cancel).map_err(|_| Error::Cancelled)?;
                        }
                        let mut point = [0; 18];
                        file.read_exact(&mut point)?;
                        let sample = u64::from_be_bytes(
                            point[..8]
                                .try_into()
                                .map_err(|_| Error::Invalid("FLAC 탐색 표본"))?,
                        );
                        if sample == u64::MAX {
                            placeholder = true;
                            continue;
                        }
                        let offset = u64::from_be_bytes(
                            point[8..16]
                                .try_into()
                                .map_err(|_| Error::Invalid("FLAC 탐색 위치"))?,
                        );
                        let frames = u16::from_be_bytes([point[16], point[17]]) as u64;
                        let stream = info.ok_or(Error::Invalid("FLAC 스트림 정보 없음"))?;
                        if placeholder
                            || previous.is_some_and(|(s, o)| s >= sample || o >= offset)
                            || frames == 0
                            || frames > stream.maximum_block as u64
                            || sample
                                .checked_add(frames)
                                .is_none_or(|end| stream.total != 0 && end > stream.total)
                        {
                            return Err(Error::Invalid("FLAC 탐색 표 범위·순서"));
                        }
                        previous = Some((sample, offset));
                        if index.is_multiple_of(stride) {
                            points.push(Point { sample, offset });
                        }
                    }
                }
                4 => {
                    if comments_seen {
                        return Err(Error::Invalid("FLAC 중복 설명"));
                    }
                    comments_seen = true;
                    channel_mask = comments(&mut file, end, cancel)?;
                }
                _ => (),
            }
            file.seek(SeekFrom::Start(end))?;
            if header[0] & 128 != 0 {
                break end;
            }
            if position > 256 * 1024 * 1024 {
                return Err(Error::Limit);
            }
        };
        let stream = info.ok_or(Error::Invalid("FLAC 스트림 정보 없음"))?;
        if first == length || points.iter().any(|point| point.offset >= length - first) {
            return Err(Error::Invalid("FLAC 오디오 경계"));
        }
        let mask =
            channel_mask.unwrap_or([4, 3, 7, 0x33, 0x37, 0x3f, 0x70f, 0x63f][stream.channels - 1]);
        if mask != 0 && mask.count_ones() as usize != stream.channels {
            return Err(Error::Invalid("FLAC 채널 배치"));
        }
        let info = AudioInfo {
            sample_rate: stream.rate,
            channels: stream.channels as u32,
            channel_mask: mask,
            reserved: 0,
            duration: (u128::from(stream.total) * 10_000_000 / u128::from(stream.rate)) as i64,
            total_frames: if stream.total == 0 {
                -1
            } else {
                stream.total as i64
            },
        };
        Ok(Some(Self {
            file,
            info,
            stream,
            first,
            length,
            points,
            spacing: u64::from(stream.rate),
            plane: Vec::new(),
            frame_start: 0,
            frame_size: 0,
            position: 0,
            expected: 0,
            strategy: None,
            encoded: Vec::new(),
            encoded_start: 0,
            encoded_base: first,
        }))
    }

    // 이미 해독한 프레임과 가장 가까운 표본 위치를 재사용해 정확한 탐색을 수행합니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> std::result::Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|value| value < 0) {
            return Err(INVALID);
        }
        let requested = seek.map_or(self.position, |value| value as u64);
        let target = if self.stream.total == 0 {
            requested
        } else {
            requested.min(self.stream.total)
        };
        if seek.is_some() {
            if self.frame_size == 0
                || target < self.frame_start
                || target >= self.frame_start + self.frame_size as u64
            {
                let index = self.points.partition_point(|point| point.sample <= target);
                let point = if index == 0 {
                    Point {
                        sample: 0,
                        offset: 0,
                    }
                } else {
                    self.points[index - 1]
                };
                self.file
                    .seek(SeekFrom::Start(self.first + point.offset))
                    .map_err(Error::from)
                    .map_err(container_code)?;
                self.expected = point.sample;
                self.frame_size = 0;
                self.encoded.clear();
                self.encoded_start = 0;
                self.encoded_base = self.first + point.offset;
            }
            self.position = target;
        }
        resize(output, maximum * self.stream.channels)?;
        let mut copied = 0;
        while copied < maximum && self.prepare(target + copied as u64, cancel)? {
            let offset = (target + copied as u64 - self.frame_start) as usize;
            let count = (maximum - copied).min(self.frame_size - offset);
            let scale = 1.0 / (1u64 << (self.stream.depth - 1)) as f32;
            let destination =
                &mut output[copied * self.stream.channels..(copied + count) * self.stream.channels];
            interleave(
                &self.plane,
                self.frame_size,
                offset,
                destination,
                self.stream.channels,
                scale,
                cancel,
            )?;
            copied += count;
        }
        output.truncate(copied * self.stream.channels);
        let start = if copied == 0 && self.stream.total == 0 {
            self.expected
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

    // 요청 표본이 들어 있는 프레임까지 전진하며 표본 번호와 마지막 길이를 검증합니다.
    fn prepare(&mut self, target: u64, cancel: &AtomicBool) -> std::result::Result<bool, i32> {
        if self.stream.total != 0 && target == self.stream.total {
            return Ok(false);
        }
        while self.frame_size == 0 || target >= self.frame_start + self.frame_size as u64 {
            check(cancel)?;
            let offset = self.encoded_base + self.encoded_start as u64;
            if offset == self.length {
                if self.stream.total != 0 && self.expected != self.stream.total {
                    return Err(INVALID);
                }
                return Ok(false);
            }
            self.frame_size = 0;
            let header = self.next_frame(cancel).map_err(container_code)?;
            let start = if header.variable {
                header.number
            } else {
                header
                    .number
                    .checked_mul(self.stream.maximum_block as u64)
                    .ok_or(INVALID)?
            };
            let end = start.checked_add(header.frames as u64).ok_or(INVALID)?;
            if self
                .strategy
                .is_some_and(|previous| previous != header.variable)
                || start != self.expected
                || (self.stream.total != 0 && end > self.stream.total)
            {
                return Err(INVALID);
            }
            let file_end = self.encoded_base + self.encoded_start as u64;
            if header.frames < self.stream.minimum_block && file_end != self.length {
                return Err(INVALID);
            }
            self.strategy = Some(header.variable);
            self.frame_start = start;
            self.frame_size = header.frames;
            self.expected = end;
            self.remember(Point {
                sample: start,
                offset: offset - self.first,
            })
            .map_err(container_code)?;
        }
        if target < self.frame_start {
            return Err(INVALID);
        }
        Ok(true)
    }

    // 파일 입력을 묶어 읽고 한 프레임이 완성됐을 때만 읽기 위치를 확정합니다.
    fn next_frame(&mut self, cancel: &AtomicBool) -> Result<Header> {
        loop {
            check(cancel).map_err(|_| Error::Cancelled)?;
            match decode(
                &self.encoded[self.encoded_start..],
                &self.stream,
                &mut self.plane,
                cancel,
            ) {
                Ok(header) => {
                    self.encoded_start += header.bytes;
                    return Ok(header);
                }
                Err(Error::Io(error)) if error.kind() == std::io::ErrorKind::UnexpectedEof => (),
                Err(error) => return Err(error),
            }
            let remaining = self.encoded.len() - self.encoded_start;
            if remaining >= 16 * 1024 * 1024 {
                return Err(Error::Limit);
            }
            self.encoded.copy_within(self.encoded_start.., 0);
            self.encoded.truncate(remaining);
            self.encoded_base += self.encoded_start as u64;
            self.encoded_start = 0;
            let extra = (16 * 1024 * 1024 - remaining).min(65536.max(remaining));
            self.encoded
                .try_reserve_exact(extra)
                .map_err(|_| Error::Limit)?;
            self.encoded.resize(remaining + extra, 0);
            let count = self.file.read(&mut self.encoded[remaining..])?;
            self.encoded.truncate(remaining + count);
            if count == 0 {
                return Err(Error::Invalid("잘린 FLAC 프레임"));
            }
        }
    }

    // 탐색 중 발견한 위치를 희소하게 저장하고 긴 원본에서도 인덱스 메모리를 제한합니다.
    fn remember(&mut self, point: Point) -> Result<()> {
        let index = self
            .points
            .partition_point(|entry| entry.sample < point.sample);
        if self
            .points
            .get(index)
            .is_some_and(|entry| entry.sample == point.sample)
            || (index > 0 && point.sample - self.points[index - 1].sample < self.spacing)
            || self
                .points
                .get(index)
                .is_some_and(|entry| entry.sample - point.sample < self.spacing)
        {
            return Ok(());
        }
        if self.points.len() >= MAX_POINTS {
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
        self.points.insert(index, point);
        Ok(())
    }
}

// 외부 참조를 열지 않고 설명 필드 중 채널 배치 값만 제한된 버퍼로 읽습니다.
pub(super) fn comments<R: Read + Seek>(
    reader: &mut R,
    end: u64,
    cancel: &AtomicBool,
) -> Result<Option<u32>> {
    let vendor = field_length(reader, end)?;
    let next = reader.stream_position()? + u64::from(vendor);
    reader.seek(SeekFrom::Start(next))?;
    let count = field_length(reader, end)?;
    if count > 1_000_000 {
        return Err(Error::Limit);
    }
    let mut mask = None;
    for index in 0..count {
        if index.is_multiple_of(256) {
            check(cancel).map_err(|_| Error::Cancelled)?;
        }
        let size = field_length(reader, end)?;
        let next = reader.stream_position()? + u64::from(size);
        if size <= 128 {
            let mut buffer = [0; 128];
            reader.read_exact(&mut buffer[..size as usize])?;
            if let Ok(text) = std::str::from_utf8(&buffer[..size as usize])
                && let Some((name, value)) = text.split_once('=')
                && name.eq_ignore_ascii_case("WAVEFORMATEXTENSIBLE_CHANNEL_MASK")
            {
                let value = value
                    .strip_prefix("0x")
                    .or_else(|| value.strip_prefix("0X"))
                    .unwrap_or(value);
                mask = Some(
                    u32::from_str_radix(value, 16)
                        .map_err(|_| Error::Invalid("FLAC 채널 배치 설명"))?,
                );
            }
        }
        reader.seek(SeekFrom::Start(next))?;
    }
    if reader.stream_position()? != end {
        return Err(Error::Invalid("FLAC 설명 길이"));
    }
    Ok(mask)
}

// 설명의 길이 필드가 메타데이터 바깥을 가리키지 못하도록 검사합니다.
fn field_length<R: Read + Seek>(reader: &mut R, end: u64) -> Result<u32> {
    let position = reader.stream_position()?;
    if position + 4 > end {
        return Err(Error::Invalid("FLAC 설명 필드"));
    }
    let mut bytes = [0; 4];
    reader.read_exact(&mut bytes)?;
    let size = u32::from_le_bytes(bytes);
    if position + 4 + u64::from(size) > end {
        return Err(Error::Invalid("FLAC 설명 필드 길이"));
    }
    Ok(size)
}

// 검증된 32비트 정수 평면을 작은 묶음으로 변환해 취소와 벡터화를 함께 유지합니다.
pub(super) fn interleave(
    plane: &[i64],
    size: usize,
    offset: usize,
    output: &mut [f32],
    channels: usize,
    scale: f32,
    cancel: &AtomicBool,
) -> std::result::Result<(), i32> {
    for (block, destination) in output.chunks_mut(4096 * channels).enumerate() {
        check(cancel)?;
        let start = offset + block * 4096;
        let frames = destination.len() / channels;
        match channels {
            1 => {
                for (value, sample) in destination.iter_mut().zip(&plane[start..start + frames]) {
                    *value = *sample as i32 as f32 * scale;
                }
            }
            2 => {
                let left = &plane[start..start + frames];
                let right = &plane[size + start..size + start + frames];
                for ((values, left), right) in destination
                    .as_chunks_mut::<2>()
                    .0
                    .iter_mut()
                    .zip(left)
                    .zip(right)
                {
                    values[0] = *left as i32 as f32 * scale;
                    values[1] = *right as i32 as f32 * scale;
                }
            }
            _ => {
                for (index, frame) in destination.chunks_exact_mut(channels).enumerate() {
                    for (channel, value) in frame.iter_mut().enumerate() {
                        *value = plane[channel * size + start + index] as i32 as f32 * scale;
                    }
                }
            }
        }
    }
    Ok(())
}
