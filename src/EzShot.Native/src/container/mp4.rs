pub mod audio;
pub(crate) mod faststart;
mod fragments;
mod metadata;
mod tables;

use super::binary::{Atoms, Cursor, find, required};
use super::{Error, Result, check_cancel};
use std::fs::File;
use std::io::{Read, Seek, SeekFrom};
use std::ops::Range;
use std::path::Path;
use std::sync::atomic::AtomicBool;

const MAX_METADATA: usize = 64 * 1024 * 1024;
const MAX_PACKET: usize = 64 * 1024 * 1024;
const MAX_SAMPLES: usize = 2_000_000;

#[derive(Clone, Debug)]
pub struct Description {
    pub codec: [u8; 4],
    pub width: u32,
    pub height: u32,
    pub aspect: (u32, u32),
    pub configuration: Vec<u8>,
    pub colour: Option<(u16, u16, u16, bool)>,
}

#[derive(Clone, Copy, Debug, Default)]
pub struct Sample {
    pub offset: u64,
    pub size: u32,
    pub description: u32,
    pub decode_ticks: i64,
    pub presentation_ticks: i64,
    pub duration_ticks: i64,
    pub keyframe: bool,
    decode_units: i64,
}

#[derive(Clone, Copy)]
struct TimeOffset {
    numerator: i128,
    denominator: u32,
}
impl Default for TimeOffset {
    // 편집 오프셋이 없으면 원본 시간축을 그대로 사용합니다.
    fn default() -> Self {
        Self {
            numerator: 0,
            denominator: 1,
        }
    }
}
impl TimeOffset {
    // 디코딩 시각·표시 오프셋·편집 시각을 합친 후 한 번만 정수 시간으로 변환합니다.
    fn ticks(self, units: i128, scale: u32) -> Result<i64> {
        if scale == 0 || self.denominator == 0 {
            return Err(Error::Invalid("시간 단위가 0입니다."));
        }
        let numerator = units
            .checked_mul(self.denominator as i128)
            .and_then(|v| v.checked_add(self.numerator))
            .and_then(|v| v.checked_mul(10_000_000))
            .ok_or(Error::Limit)?;
        i64::try_from(numerator / (scale as i128 * self.denominator as i128))
            .map_err(|_| Error::Limit)
    }
}
#[derive(Debug)]
pub struct VideoTrack {
    pub id: u32,
    pub timescale: u32,
    pub(crate) sample_duration_units: u64,
    pub duration_ticks: i64,
    pub rotation: u32,
    pub descriptions: Vec<Description>,
    pub samples: Vec<Sample>,
    keyframes: Vec<(i64, usize)>,
}
impl VideoTrack {
    // 목표 시각 이하의 가장 가까운 동기 프레임부터 디코딩을 시작할 인덱스를 찾습니다.
    pub fn seek_start(&self, ticks: i64) -> usize {
        let end = self.keyframes.partition_point(|(time, _)| *time <= ticks);
        if end == 0 {
            0
        } else {
            self.keyframes[end - 1].1
        }
    }
}

pub struct Mp4Reader {
    file: File,
    video: VideoTrack,
    has_audio: bool,
    movie_duration: i64,
}
struct FileIndex {
    file: File,
    metadata: Vec<u8>,
    media: Vec<Range<u64>>,
    movie_scale: u32,
    fragments: Vec<fragments::Fragment>,
}

// 공통 MP4 상자·파일 경계를 검증하되 영상·오디오 본문은 읽지 않습니다.
fn read_index(path: &Path, allow_fragments: bool, cancelled: &AtomicBool) -> Result<FileIndex> {
    check_cancel(cancelled)?;
    let mut file = File::open(path)?;
    let length = file.metadata()?.len();
    let mut offset = 0u64;
    let mut metadata = None;
    let mut media = Vec::new();
    let mut fragments = Vec::new();
    let mut atom_count = 0;
    while offset < length {
        check_cancel(cancelled)?;
        atom_count += 1;
        if atom_count > 65_536 {
            return Err(Error::Limit);
        }
        if length - offset < 8 {
            return Err(Error::Invalid("최상위 상자의 헤더가 잘렸습니다."));
        }
        file.seek(SeekFrom::Start(offset))?;
        let mut header = [0; 8];
        file.read_exact(&mut header)?;
        let size = u32::from_be_bytes(header[..4].try_into().unwrap());
        let (size, header_length) = match size {
            0 => (length - offset, 8),
            1 => {
                if length - offset < 16 {
                    return Err(Error::Invalid("확장 헤더가 잘렸습니다."));
                }
                let mut extended = [0; 8];
                file.read_exact(&mut extended)?;
                (u64::from_be_bytes(extended), 16)
            }
            _ => (size as u64, 8),
        };
        if size < header_length || size > length - offset {
            return Err(Error::Invalid("상자가 파일 범위를 벗어났습니다."));
        }
        let body = offset + header_length;
        match &header[4..] {
            b"moov" => {
                if metadata.is_some() {
                    return Err(Error::Invalid("영상 메타데이터가 중복됩니다."));
                }
                let count = usize::try_from(size - header_length).map_err(|_| Error::Limit)?;
                if count > MAX_METADATA {
                    return Err(Error::Limit);
                }
                let mut bytes = Vec::new();
                bytes.try_reserve_exact(count).map_err(|_| Error::Limit)?;
                bytes.resize(count, 0);
                read_chunks(&mut file, &mut bytes, cancelled)?;
                metadata = Some(bytes);
            }
            b"mdat" => media.push(body..offset + size),
            b"moof" if allow_fragments => fragments.push(fragments::Fragment {
                offset,
                body: body..offset + size,
            }),
            b"moof" => return Err(Error::Unsupported("분할 MP4 조각")),
            _ => (),
        }
        offset += size;
    }
    let metadata = metadata.ok_or(Error::Invalid("영상 메타데이터가 없습니다."))?;
    if !allow_fragments && find(&metadata, *b"mvex")?.is_some() {
        return Err(Error::Unsupported("분할 MP4 트랙"));
    }
    let movie_scale = metadata::time_header(required(&metadata, *b"mvhd")?)?.0;
    Ok(FileIndex {
        file,
        metadata,
        media,
        movie_scale,
        fragments,
    })
}

impl Mp4Reader {
    // 압축 영상은 읽지 않고 크기가 제한된 메타데이터와 첫 영상 트랙의 색인만 준비합니다.
    pub fn open(path: &Path, cancelled: &AtomicBool) -> Result<Self> {
        let FileIndex {
            file,
            metadata,
            media,
            movie_scale,
            ..
        } = read_index(path, false, cancelled)?;
        let movie_header = required(&metadata, *b"mvhd")?;
        let (_, duration) = metadata::time_header(movie_header)?;
        let unknown =
            (movie_header[0] == 0 && duration == u64::from(u32::MAX)) || duration == u64::MAX;
        let movie_duration = if unknown {
            0
        } else {
            ticks(i128::from(duration), movie_scale)?
        };
        let mut video = None;
        let mut has_audio = false;
        for atom in Atoms::new(&metadata) {
            check_cancel(cancelled)?;
            let atom = atom?;
            if atom.kind != *b"trak" {
                continue;
            }
            let mdia = required(atom.data, *b"mdia")?;
            let handler = required(mdia, *b"hdlr")?;
            let mut cursor = Cursor::new(handler);
            cursor.take(8)?;
            match cursor.take(4)? {
                b"soun" => has_audio = true,
                b"vide" if video.is_none() => {
                    video = Some(parse_video(
                        atom.data,
                        mdia,
                        movie_scale,
                        &media,
                        cancelled,
                    )?)
                }
                _ => (),
            }
        }
        Ok(Self {
            file,
            video: video.ok_or(Error::Invalid("영상 트랙이 없습니다."))?,
            has_audio,
            movie_duration,
        })
    }

    // 검증을 마친 영상 색인을 복사 없이 제공합니다.
    pub fn video(&self) -> &VideoTrack {
        &self.video
    }
    // 파일에 오디오 트랙이 있는지 반환합니다.
    pub fn has_audio(&self) -> bool {
        self.has_audio
    }
    // 영상 디코딩 종료와 별개로 오디오를 포함한 컨테이너 표시 길이를 반환합니다.
    pub fn movie_duration(&self) -> i64 {
        self.movie_duration.max(self.video.duration_ticks)
    }
    // 필요한 압축 프레임 한 장만 호출자가 재사용하는 버퍼에 읽습니다.
    pub fn read_packet(
        &mut self,
        index: usize,
        output: &mut Vec<u8>,
        cancelled: &AtomicBool,
    ) -> Result<Sample> {
        check_cancel(cancelled)?;
        let sample = *self
            .video
            .samples
            .get(index)
            .ok_or(Error::Invalid("프레임 번호가 범위를 벗어났습니다."))?;
        read_sample(&mut self.file, sample, output, cancelled)
    }
}

// 검증된 패킷 하나만 재사용 버퍼에 읽고 실패 시 부분 본문을 버립니다.
fn read_sample(
    file: &mut File,
    sample: Sample,
    output: &mut Vec<u8>,
    cancelled: &AtomicBool,
) -> Result<Sample> {
    file.seek(SeekFrom::Start(sample.offset))?;
    read_payload(file, sample.size as usize, output, cancelled)?;
    Ok(sample)
}

// 패킷 크기와 할당을 제한하고 취소·짧은 읽기에서 부분 본문을 폐기합니다.
fn read_payload(
    file: &mut impl Read,
    size: usize,
    output: &mut Vec<u8>,
    cancelled: &AtomicBool,
) -> Result<()> {
    if size > MAX_PACKET {
        return Err(Error::Limit);
    }
    if output.len() < size {
        output
            .try_reserve_exact(size - output.len())
            .map_err(|_| Error::Limit)?;
    }
    output.resize(size, 0);
    if let Err(error) = read_chunks(file, output, cancelled) {
        output.clear();
        return Err(error);
    }
    Ok(())
}

// 큰 메타데이터와 패킷도 작은 읽기 구간 사이에서 취소합니다.
fn read_chunks(file: &mut impl Read, output: &mut [u8], cancel: &AtomicBool) -> Result<()> {
    for chunk in output.chunks_mut(64 * 1024) {
        check_cancel(cancel)?;
        file.read_exact(chunk)?;
    }
    check_cancel(cancel)
}

// 트랙의 표시 길이와 샘플의 원본 시간 합을 구분해 읽고 실제 미디어 바이트 범위를 검증합니다.
fn parse_video(
    track: &[u8],
    mdia: &[u8],
    movie_scale: u32,
    media: &[Range<u64>],
    cancel: &AtomicBool,
) -> Result<VideoTrack> {
    let (id, rotation) = metadata::track_header(required(track, *b"tkhd")?)?;
    let (timescale, duration) = metadata::time_header(required(mdia, *b"mdhd")?)?;
    let minf = required(mdia, *b"minf")?;
    metadata::validate_data_reference(minf)?;
    let stbl = required(minf, *b"stbl")?;
    let descriptions = metadata::descriptions(required(stbl, *b"stsd")?)?;
    let (shift, edited_duration) = metadata::edit_shift(track, movie_scale, timescale)?;
    let (samples, sample_duration_units) =
        tables::parse(stbl, timescale, shift, descriptions.len(), media, cancel)?;
    let mut keyframes = Vec::new();
    keyframes
        .try_reserve_exact(samples.iter().filter(|sample| sample.keyframe).count())
        .map_err(|_| Error::Limit)?;
    keyframes.extend(
        samples
            .iter()
            .enumerate()
            .filter(|(_, sample)| sample.keyframe)
            .map(|(index, sample)| (sample.presentation_ticks, index)),
    );
    keyframes.sort_unstable();
    Ok(VideoTrack {
        id,
        timescale,
        sample_duration_units,
        rotation,
        duration_ticks: edited_duration.unwrap_or(ticks(duration as i128, timescale)?),
        descriptions,
        samples,
        keyframes,
    })
}

// 정수 시간축을 오버플로 없이 100나노초 단위로 변환합니다.
fn ticks(value: i128, scale: u32) -> Result<i64> {
    if scale == 0 {
        return Err(Error::Invalid("시간 단위가 0입니다."));
    }
    i64::try_from(value.checked_mul(10_000_000).ok_or(Error::Limit)? / scale as i128)
        .map_err(|_| Error::Limit)
}

#[cfg(test)]
mod tests;
