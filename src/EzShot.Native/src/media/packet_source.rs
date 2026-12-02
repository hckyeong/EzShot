use super::MediaInfo;
use crate::container::{Error, Result, matroska::MatroskaReader, mp4::Mp4Reader};
use std::io::Read;
use std::path::Path;
use std::sync::atomic::AtomicBool;

enum Reader {
    Mp4 { reader: Mp4Reader, next: usize },
    Matroska(Box<MatroskaReader>),
}
pub(super) struct PacketSource {
    reader: Reader,
    pub(super) info: MediaInfo,
    pub(super) container_duration: i64,
    pub(super) configuration: Vec<u8>,
    pub(super) matrix: u32,
    pub(super) full_range: bool,
    pub(super) codec: Codec,
}
#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) enum Codec {
    Avc,
    Ffv1,
}
pub(super) struct Packet {
    pub(super) presentation_ticks: i64,
    pub(super) decode_ticks: Option<i64>,
    pub(super) duration_ticks: i64,
    pub(super) keyframe: bool,
    pub(super) visible: bool,
}
impl PacketSource {
    // 확장자 대신 파일 서명을 확인하고 컨테이너 정보를 공통 디코더 계약으로 변환합니다.
    pub(super) fn open(path: &Path, cancel: &AtomicBool) -> Result<Option<Self>> {
        if cancel.load(std::sync::atomic::Ordering::Relaxed) {
            return Err(Error::Cancelled);
        }
        let mut signature = [0u8; 8];
        match std::fs::File::open(path)?.read_exact(&mut signature) {
            Ok(()) => (),
            Err(error) if error.kind() == std::io::ErrorKind::UnexpectedEof => return Ok(None),
            Err(error) => return Err(error.into()),
        }
        if [
            *b"ftyp", *b"styp", *b"moov", *b"free", *b"skip", *b"wide", *b"mdat", *b"moof",
        ]
        .contains(&signature[4..8].try_into().unwrap())
        {
            let reader = Mp4Reader::open(path, cancel)?;
            let track = reader.video();
            if track.descriptions.len() != 1
                || ![*b"avc1", *b"avc3"].contains(&track.descriptions[0].codec)
            {
                return Ok(None);
            }
            let description = &track.descriptions[0];
            let numerator = (track.samples.len() as u64)
                .checked_mul(10_000_000)
                .ok_or(Error::Limit)?;
            let denominator = track
                .samples
                .iter()
                .try_fold(0u64, |total, sample| {
                    total.checked_add(u64::try_from(sample.duration_ticks).ok()?)
                })
                .ok_or(Error::Limit)?;
            if denominator == 0 {
                return Err(Error::Invalid("영상 프레임 길이가 없습니다."));
            }
            let divisor = gcd(numerator, denominator);
            let info = MediaInfo {
                width: description.width,
                height: description.height,
                fps_numerator: u32::try_from(numerator / divisor).map_err(|_| Error::Limit)?,
                fps_denominator: u32::try_from(denominator / divisor).map_err(|_| Error::Limit)?,
                duration: track.duration_ticks,
                aspect_numerator: description.aspect.0,
                aspect_denominator: description.aspect.1,
                // MP4 표시 행렬과 Windows 원본 회전 속성의 방향을 같은 계약으로 맞춥니다.
                rotation: (360 - track.rotation) % 360,
                has_audio: u32::from(reader.has_audio()),
            };
            let configuration = description.configuration.clone();
            let (matrix, full_range) = description
                .colour
                .map_or((0, false), |(_, _, matrix, full)| {
                    (colour_matrix(matrix as u32), full)
                });
            return Ok(Some(Self {
                container_duration: reader.movie_duration(),
                reader: Reader::Mp4 { reader, next: 0 },
                info,
                configuration,
                matrix,
                full_range,
                codec: Codec::Avc,
            }));
        }
        if signature[..4] == [0x1a, 0x45, 0xdf, 0xa3] {
            let reader = MatroskaReader::open(path, cancel)?;
            let track = reader.track();
            if !matches!(track.codec.as_str(), "V_MPEG4/ISO/AVC" | "V_FFV1")
                || track.cropped
                || track.projected
                || (track.codec == "V_MPEG4/ISO/AVC" && track.bit_depth > 8)
            {
                return Ok(None);
            }
            let rate = track.frame_rate()?;
            let aspect = track.pixel_aspect()?;
            let info = MediaInfo {
                width: track.width,
                height: track.height,
                fps_numerator: rate.0,
                fps_denominator: rate.1,
                duration: reader
                    .duration()
                    .ok_or(Error::Unsupported("길이 미기록 Matroska"))?,
                aspect_numerator: aspect.0,
                aspect_denominator: aspect.1,
                rotation: 0,
                has_audio: u32::from(reader.has_audio()),
            };
            let configuration = track.configuration.clone();
            let matrix = colour_matrix(track.matrix);
            let full_range = track.full_range;
            let codec = if track.codec == "V_FFV1" {
                Codec::Ffv1
            } else {
                Codec::Avc
            };
            return Ok(Some(Self {
                container_duration: info.duration,
                reader: Reader::Matroska(Box::new(reader)),
                info,
                configuration,
                matrix,
                full_range,
                codec,
            }));
        }
        Ok(None)
    }
    // 목표 이전 키프레임에서 압축 패킷 공급을 다시 시작합니다.
    pub(super) fn seek(&mut self, ticks: i64, cancel: &AtomicBool) -> Result<()> {
        match &mut self.reader {
            Reader::Mp4 { reader, next } => {
                if cancel.load(std::sync::atomic::Ordering::Relaxed) {
                    return Err(Error::Cancelled);
                }
                *next = reader.video().seek_start(ticks);
                Ok(())
            }
            Reader::Matroska(reader) => reader.seek(ticks, cancel),
        }
    }
    // 컨테이너가 저장한 디코딩 순서를 보존하고 없는 DTS를 임의 생성하지 않습니다.
    pub(super) fn read(
        &mut self,
        bytes: &mut Vec<u8>,
        cancel: &AtomicBool,
    ) -> Result<Option<Packet>> {
        match &mut self.reader {
            Reader::Mp4 { reader, next } => {
                if *next == reader.video().samples.len() {
                    return Ok(None);
                }
                let sample = reader.read_packet(*next, bytes, cancel)?;
                *next += 1;
                Ok(Some(Packet {
                    presentation_ticks: sample.presentation_ticks,
                    decode_ticks: Some(sample.decode_ticks),
                    duration_ticks: sample.duration_ticks,
                    keyframe: sample.keyframe,
                    visible: true,
                }))
            }
            Reader::Matroska(reader) => {
                Ok(reader.read_packet(bytes, cancel)?.map(|packet| Packet {
                    presentation_ticks: packet.presentation_ticks,
                    decode_ticks: None,
                    duration_ticks: packet.duration_ticks,
                    keyframe: packet.keyframe,
                    visible: packet.visible,
                }))
            }
        }
    }
}
// 컨테이너의 ISO 색 행렬 번호를 Windows 미디어 행렬 번호로 변환합니다.
pub(super) fn colour_matrix(matrix: u32) -> u32 {
    match matrix {
        1 => 1,
        5 | 6 => 2,
        7 => 3,
        9 => 4,
        _ => 0,
    }
}
// 평균 프레임률 분수를 정확히 약분합니다.
fn gcd(mut a: u64, mut b: u64) -> u64 {
    while b != 0 {
        (a, b) = (b, a % b);
    }
    a
}
