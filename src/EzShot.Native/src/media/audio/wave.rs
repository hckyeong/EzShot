use super::{AudioInfo, BlockInfo, check, resize};
use crate::container::{Error, Result};
use crate::{INVALID, media::packet_decoder::container_code};
use std::fs::File;
use std::io::{Read, Seek, SeekFrom};
use std::path::Path;
use std::sync::atomic::AtomicBool;

pub(crate) struct Wave {
    file: File,
    pub info: AudioInfo,
    offset: u64,
    frames: i64,
    position: i64,
    bits: usize,
    float: bool,
    bytes: Vec<u8>,
}

impl Wave {
    // RIFF·RF64의 PCM 형식과 길이를 직접 읽고 압축 형식은 운영체제 디코더에 맡깁니다.
    pub(crate) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<Self>> {
        check(cancel).map_err(|_| Error::Cancelled)?;
        let mut file = File::open(path)?;
        let length = file.metadata()?.len();
        if length < 12 {
            return Ok(None);
        }
        let mut header = [0u8; 12];
        file.read_exact(&mut header)?;
        if !matches!(&header[..4], b"RIFF" | b"RF64") || &header[8..] != b"WAVE" {
            return Ok(None);
        }
        let rf64 = &header[..4] == b"RF64";
        if rf64 && u32le(&header[4..8]) != u32::MAX {
            return Err(Error::Invalid("RF64 길이 표지"));
        }
        let mut limit = if rf64 {
            length
        } else {
            8 + u64::from(u32le(&header[4..8]))
        };
        if limit > length || limit < 12 {
            return Err(Error::Invalid("WAV 전체 길이"));
        }
        let mut data_size = None;
        let mut format = None;
        let mut position = 12u64;
        let mut table = Vec::<([u8; 4], u64)>::new();
        for _ in 0..16384 {
            check(cancel).map_err(|_| Error::Cancelled)?;
            if position.checked_add(8).is_none_or(|end| end > limit) {
                return Err(Error::Invalid("WAV 데이터 없음"));
            }
            file.seek(SeekFrom::Start(position))?;
            let mut chunk = [0u8; 8];
            file.read_exact(&mut chunk)?;
            let id: [u8; 4] = chunk[..4]
                .try_into()
                .map_err(|_| Error::Invalid("WAV 청크"))?;
            if rf64 && position == 12 && id != *b"ds64" {
                return Err(Error::Invalid("RF64 첫 크기 표"));
            }
            let declared = u32le(&chunk[4..]);
            let size = if declared == u32::MAX && rf64 {
                if id == *b"data" {
                    data_size.ok_or(Error::Invalid("RF64 크기 표 없음"))?
                } else {
                    let found = table
                        .iter()
                        .position(|entry| entry.0 == id)
                        .ok_or(Error::Invalid("RF64 청크 크기 없음"))?;
                    table.remove(found).1
                }
            } else {
                declared as u64
            };
            let body = position + 8;
            let end = body.checked_add(size).ok_or(Error::Limit)?;
            if end > limit {
                return Err(Error::Invalid("잘린 WAV 청크"));
            }
            match &id {
                b"ds64" if rf64 => {
                    if data_size.is_some() || position != 12 || !(28..=65536).contains(&size) {
                        return Err(Error::Invalid("RF64 크기 표"));
                    }
                    let mut sizes = [0u8; 28];
                    file.read_exact(&mut sizes)?;
                    limit = u64le(&sizes[..8]).checked_add(8).ok_or(Error::Limit)?;
                    if limit > length || limit < end {
                        return Err(Error::Invalid("RF64 전체 길이"));
                    }
                    data_size = Some(u64le(&sizes[8..16]));
                    let count = u32le(&sizes[24..]) as usize;
                    if count > 4096 || 28 + count as u64 * 12 > size {
                        return Err(Error::Limit);
                    }
                    table.try_reserve_exact(count).map_err(|_| Error::Limit)?;
                    for _ in 0..count {
                        let mut entry = [0u8; 12];
                        file.read_exact(&mut entry)?;
                        table.push((
                            entry[..4]
                                .try_into()
                                .map_err(|_| Error::Invalid("RF64 항목"))?,
                            u64le(&entry[4..]),
                        ));
                    }
                }
                b"fmt " => {
                    if format.is_some() || !(16..=65536).contains(&size) {
                        return Err(Error::Invalid("WAV 형식 청크"));
                    }
                    let mut bytes = [0u8; 40];
                    file.read_exact(&mut bytes[..(size as usize).min(40)])?;
                    format = Some(parse_format(&bytes, size as usize)?);
                }
                b"data" => {
                    let (mut info, bits, float) = format.ok_or(Error::Invalid("WAV 형식 없음"))?;
                    let align = u64::from(info.channels) * (bits as u64 / 8);
                    if !size.is_multiple_of(align) {
                        return Err(Error::Invalid("잘린 WAV 표본"));
                    }
                    let frames = i64::try_from(size / align).map_err(|_| Error::Limit)?;
                    info.total_frames = frames;
                    info.duration = i64::try_from(
                        i128::from(frames) * 10_000_000 / i128::from(info.sample_rate),
                    )
                    .map_err(|_| Error::Limit)?;
                    return Ok(Some(Self {
                        file,
                        info,
                        offset: body,
                        frames,
                        position: 0,
                        bits,
                        float,
                        bytes: Vec::new(),
                    }));
                }
                _ => (),
            }
            position = end.checked_add(size & 1).ok_or(Error::Limit)?;
        }
        Err(Error::Limit)
    }

    // 정확한 원본 표본 위치로 이동하고 제한된 청크만 부동소수점 채널 배열로 변환합니다.
    pub(crate) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> std::result::Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|frame| frame < 0) {
            return Err(INVALID);
        }
        let start = seek.unwrap_or(self.position).min(self.frames);
        let frames = maximum.min((self.frames - start) as usize);
        let count = frames * self.info.channels as usize;
        resize(output, count)?;
        let sample_bytes = self.bits / 8;
        let length = count * sample_bytes;
        if self.bytes.len() < length {
            self.bytes
                .try_reserve_exact(length - self.bytes.len())
                .map_err(|_| crate::ALLOCATION)?;
        }
        self.bytes.resize(length, 0);
        self.file
            .seek(SeekFrom::Start(
                self.offset + start as u64 * self.info.channels as u64 * sample_bytes as u64,
            ))
            .map_err(|e| container_code(e.into()))?;
        self.file
            .read_exact(&mut self.bytes)
            .map_err(|e| container_code(e.into()))?;
        for (index, (input, value)) in self
            .bytes
            .chunks_exact(sample_bytes)
            .zip(output.iter_mut())
            .enumerate()
        {
            if index.is_multiple_of(4096) {
                check(cancel)?;
            }
            *value = match (self.float, self.bits) {
                (true, 32) => f32::from_le_bytes(input.try_into().map_err(|_| INVALID)?),
                (true, 64) => f64::from_le_bytes(input.try_into().map_err(|_| INVALID)?) as f32,
                (false, 8) => (i32::from(input[0]) - 128) as f32 * (1.0 / 128.0),
                (false, 16) => {
                    i16::from_le_bytes(input.try_into().map_err(|_| INVALID)?) as f32
                        * (1.0 / 32768.0)
                }
                (false, 24) => {
                    (i32::from_le_bytes([0, input[0], input[1], input[2]]) >> 8) as f32
                        * (1.0 / 8388608.0)
                }
                (false, 32) => {
                    i32::from_le_bytes(input.try_into().map_err(|_| INVALID)?) as f32
                        * (1.0 / 2147483648.0)
                }
                _ => return Err(INVALID),
            };
        }
        self.position = start + frames as i64;
        Ok(BlockInfo {
            start_frame: start,
            frames: frames as u32,
            reserved: 0,
        })
    }
}

// 원본 비트 수·유효 비트·채널 순서를 검증하고 명시적 PCM 하위 형식만 직접 처리합니다.
fn parse_format(bytes: &[u8; 40], size: usize) -> Result<(AudioInfo, usize, bool)> {
    if size >= 18 && 18 + u16le(&bytes[16..18]) as usize > size {
        return Err(Error::Invalid("잘린 WAV 확장 정보"));
    }
    let mut tag = u16le(&bytes[..2]);
    let channels = u16le(&bytes[2..4]) as u32;
    let rate = u32le(&bytes[4..8]);
    let bits = u16le(&bytes[14..16]) as usize;
    let mut mask = 0;
    if tag == 0xfffe {
        if size < 40 || u16le(&bytes[16..18]) < 22 {
            return Err(Error::Invalid("확장 WAV 형식"));
        }
        let valid = u16le(&bytes[18..20]) as usize;
        if valid == 0 || valid > bits {
            return Err(Error::Invalid("WAV 유효 비트"));
        }
        mask = u32le(&bytes[20..24]);
        if bytes[26..40] != [0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71] {
            return Err(Error::Unsupported("WAV 하위 코덱"));
        }
        tag = u16le(&bytes[24..26]);
    }
    if !matches!(tag, 1 | 3) {
        return Err(Error::Unsupported("압축 WAV"));
    }
    if !(1..=64).contains(&channels)
        || !(1000..=768000).contains(&rate)
        || (mask != 0 && mask.count_ones() != channels)
        || !(if tag == 3 {
            [32, 64].contains(&bits)
        } else {
            [8, 16, 24, 32].contains(&bits)
        })
        || u16le(&bytes[12..14]) as usize != channels as usize * bits / 8
        || u32le(&bytes[8..12]) as u64 != rate as u64 * channels as u64 * bits as u64 / 8
    {
        return Err(Error::Invalid("WAV 표본 형식"));
    }
    Ok((
        AudioInfo {
            sample_rate: rate,
            channels,
            channel_mask: mask,
            reserved: 0,
            duration: 0,
            total_frames: 0,
        },
        bits,
        tag == 3,
    ))
}

// 길이가 확인된 WAV 필드에서 16비트 리틀엔디언 값을 읽습니다.
fn u16le(bytes: &[u8]) -> u16 {
    u16::from_le_bytes([bytes[0], bytes[1]])
}
// 길이가 확인된 WAV 필드에서 32비트 리틀엔디언 값을 읽습니다.
fn u32le(bytes: &[u8]) -> u32 {
    u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]])
}
// 길이가 확인된 WAV 필드에서 64비트 리틀엔디언 값을 읽습니다.
fn u64le(bytes: &[u8]) -> u64 {
    u64::from_le_bytes([
        bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7],
    ])
}
