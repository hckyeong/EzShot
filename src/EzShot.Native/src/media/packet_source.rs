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
    // 파일 서명으로 컨테이너를 열고 원본 시간 단위에서 구한 프레임률을 디코더에 전달합니다.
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
            let (fps_numerator, fps_denominator) = mp4_frame_rate(
                track.samples.len(),
                track.timescale,
                track.sample_duration_units,
            )?;
            let info = MediaInfo {
                width: description.width,
                height: description.height,
                fps_numerator,
                fps_denominator,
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
// 원본 샘플의 평균 프레임률을 약분하고, 편집기의 양수 32비트 범위를 넘는 분수만 반올림합니다.
fn mp4_frame_rate(samples: usize, timescale: u32, duration_units: u64) -> Result<(u32, u32)> {
    if samples == 0 || timescale == 0 || duration_units == 0 {
        return Err(Error::Invalid("영상 프레임 길이가 없습니다."));
    }
    let numerator = (samples as u64)
        .checked_mul(u64::from(timescale))
        .ok_or(Error::Limit)?;
    let divisor = gcd(numerator, duration_units);
    let (n, d) = (numerator / divisor, duration_units / divisor);
    let limit = i32::MAX as u64;
    if n.max(d) <= limit {
        return Ok((n as u32, d as u32));
    }

    // 분자까지 범위 안에 드는 가장 큰 분모를 택해 가변 프레임률의 반올림 오차를 줄입니다.
    let (n, d, limit) = (u128::from(n), u128::from(d), u128::from(limit));
    let denominator = (limit * d / n).min(limit);
    if denominator == 0 || n * limit < d {
        return Err(Error::Limit);
    }
    let numerator = ((n * denominator + d / 2) / d) as u64;
    let denominator = denominator as u64;
    let divisor = gcd(numerator, denominator);
    Ok(((numerator / divisor) as u32, (denominator / divisor) as u32))
}

// 분자와 분모의 최대공약수를 구합니다.
fn gcd(mut a: u64, mut b: u64) -> u64 {
    while b != 0 {
        (a, b) = (b, a % b);
    }
    a
}

#[cfg(test)]
mod tests {
    use super::*;

    // 길이가 달라도 60fps와 방송용 분수 프레임률을 원본 시간표 그대로 유지합니다.
    #[test]
    fn mp4_frame_rate_preserves_source_timing() {
        for frames in [1800, 2055, 2056, 2057] {
            assert_eq!(
                mp4_frame_rate(frames, 60_000, frames as u64 * 1000).unwrap(),
                (60, 1)
            );
            assert_eq!(
                mp4_frame_rate(frames, 30_000, frames as u64 * 1001).unwrap(),
                (30_000, 1001)
            );
        }
        assert_eq!(mp4_frame_rate(3, 1000, 121).unwrap(), (3000, 121));
        assert!(mp4_frame_rate(1, 1000, 0).is_err());
    }

    // 약분한 분자 또는 분모가 편집기 한계를 넘는 경우에도 양수 범위와 평균값을 보존합니다.
    #[test]
    fn mp4_frame_rate_bounds_large_ratios() {
        for (frames, scale, duration) in [
            (2056, 10_000_000, 342_666_666),
            (3, 500_000_000, 3_000_000_001),
        ] {
            let (n, d) = mp4_frame_rate(frames, scale, duration).unwrap();
            assert!(n > 0 && d > 0 && n.max(d) <= i32::MAX as u32);
            let original = frames as u128 * u128::from(scale);
            let error = (u128::from(n) * u128::from(duration)).abs_diff(original * u128::from(d));
            assert!(2 * error <= u128::from(duration));
        }
    }
}
