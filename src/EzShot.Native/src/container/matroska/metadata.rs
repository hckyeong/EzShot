use super::ebml::{Element, Reader};
use super::{CLUSTER, CUES, Cue, Header, INFO, SEEK_HEAD, SEGMENT, TRACKS, Track};
use crate::container::{Error, Result, check_cancel};
use std::collections::{HashSet, VecDeque};
use std::sync::atomic::AtomicBool;

// 파일 머리와 탐색 헤더가 가리키는 메타데이터만 읽고 첫 클러스터에 위치시킵니다.
pub(super) fn read(reader: &mut Reader, kind: u64, cancel: &AtomicBool) -> Result<Header> {
    check_cancel(cancel)?;
    let ebml = reader.element(reader.length)?;
    if ebml.id != 0x1a45dfa3 {
        return Err(Error::Invalid("Matroska EBML 헤더가 없습니다."));
    }
    validate_header(reader, ebml, cancel)?;
    let segment = loop {
        let item = reader.element(reader.length)?;
        if item.id == SEGMENT {
            break item;
        }
        skip(reader, item)?;
        check_cancel(cancel)?;
    };
    let mut info = None;
    let mut tracks = None;
    let mut first_cluster = None;
    let mut cue_element = None;
    let mut seeks = VecDeque::new();
    let mut seen = HashSet::new();
    let mut scanned = 0;
    while reader.position < segment.end {
        check_cancel(cancel)?;
        scanned += 1;
        if scanned > 65_536 {
            return Err(Error::Limit);
        }
        let item = reader.element(segment.end)?;
        match item.id {
            INFO => {
                if info.is_some() {
                    return Err(Error::Invalid("구간 정보가 중복됩니다."));
                }
                info = Some(read_info(reader, item, cancel)?);
            }
            TRACKS => {
                if tracks.is_some() {
                    return Err(Error::Invalid("트랙 정보가 중복됩니다."));
                }
                tracks = Some(read_tracks(reader, item, kind, cancel)?);
            }
            SEEK_HEAD => {
                seen.insert(item.header);
                seeks.extend(read_seeks(reader, item, segment, cancel)?);
            }
            CUES => cue_element = Some(item),
            CLUSTER => {
                if first_cluster.is_none() {
                    first_cluster = Some(item);
                }
                if info.is_some() && tracks.is_some() {
                    break;
                }
                if item.unknown {
                    return Err(Error::Unsupported("크기 미지정 클러스터 뒤의 메타데이터"));
                }
            }
            _ => (),
        }
        skip(reader, item)?;
    }
    while let Some((expected, position)) = seeks.pop_front() {
        check_cancel(cancel)?;
        if !seen.insert(position) {
            continue;
        }
        if seen.len() > 1024 {
            return Err(Error::Limit);
        }
        if ![INFO, TRACKS, CUES, SEEK_HEAD].contains(&expected) {
            continue;
        }
        reader.seek(position)?;
        let item = reader.element(segment.end)?;
        if item.id != expected {
            return Err(Error::Invalid("탐색 헤더가 다른 요소를 가리킵니다."));
        }
        match item.id {
            INFO if info.is_none() => info = Some(read_info(reader, item, cancel)?),
            TRACKS if tracks.is_none() => tracks = Some(read_tracks(reader, item, kind, cancel)?),
            CUES if cue_element.is_none() => cue_element = Some(item),
            SEEK_HEAD => seeks.extend(read_seeks(reader, item, segment, cancel)?),
            _ => (),
        }
    }
    let (scale, duration) = info.ok_or(Error::Invalid("구간 정보가 없습니다."))?;
    let (track, has_audio) = tracks.ok_or(Error::Invalid("트랙 정보가 없습니다."))?;
    let cues = if let Some(cues) = cue_element {
        reader.seek(cues.data)?;
        read_cues(reader, cues, segment, scale, &track, cancel)?
    } else {
        Vec::new()
    };
    let first_cluster = first_cluster.ok_or(Error::Invalid("미디어 클러스터가 없습니다."))?;
    reader.seek(first_cluster.header)?;
    Ok(Header {
        segment,
        first_cluster,
        scale,
        duration,
        track,
        has_audio,
        cues,
    })
}

// 문서 종류와 읽기 버전·헤더 길이가 지원 규약에 맞는지 검사합니다.
fn validate_header(reader: &mut Reader, parent: Element, cancel: &AtomicBool) -> Result<()> {
    reader.field_size(parent, 1024 * 1024)?;
    let mut doctype = false;
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        match item.id {
            0x4282 => {
                let bytes = reader.bytes(item, 32, cancel)?;
                doctype = bytes == b"matroska" || bytes == b"webm";
            }
            0x4285 if reader.unsigned(item)? > 4 => {
                return Err(Error::Unsupported("새 Matroska 읽기 버전"));
            }
            0x42f2 if reader.unsigned(item)? > 4 => {
                return Err(Error::Unsupported("긴 EBML 식별자"));
            }
            0x42f3 if reader.unsigned(item)? > 8 => return Err(Error::Unsupported("긴 EBML 길이")),
            _ => (),
        }
        skip(reader, item)?;
    }
    if !doctype {
        return Err(Error::Unsupported("Matroska 이외의 EBML 문서"));
    }
    Ok(())
}

// 나노초 시간 단위와 전체 재생 길이를 읽습니다.
fn read_info(
    reader: &mut Reader,
    parent: Element,
    cancel: &AtomicBool,
) -> Result<(u64, Option<i64>)> {
    reader.field_size(parent, 64 * 1024 * 1024)?;
    let mut scale = 1_000_000u64;
    let mut duration = None;
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        match item.id {
            0x2ad7b1 => scale = reader.unsigned(item)?,
            0x4489 => duration = Some(reader.float(item)?),
            0x3cb923 | 0x3eb923 => return Err(Error::ExternalReference),
            _ => (),
        }
        skip(reader, item)?;
    }
    if scale == 0 || scale > 1_000_000_000 {
        return Err(Error::Invalid("Matroska 시간 단위가 범위를 벗어났습니다."));
    }
    let duration = duration
        .map(|value| {
            let ticks = value * scale as f64 / 100.0;
            if ticks < 0.0 || ticks >= i64::MAX as f64 {
                Err(Error::Invalid("영상 길이가 범위를 벗어났습니다."))
            } else {
                Ok(ticks.round() as i64)
            }
        })
        .transpose()?;
    Ok((scale, duration))
}

// 요청 종류의 첫 활성 트랙을 고르고 오디오 존재 여부를 독립적으로 확인합니다.
fn read_tracks(
    reader: &mut Reader,
    parent: Element,
    requested: u64,
    cancel: &AtomicBool,
) -> Result<(Track, bool)> {
    reader.field_size(parent, 64 * 1024 * 1024)?;
    let mut selected = None;
    let mut audio = false;
    let mut numbers = HashSet::new();
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        if item.id == 0xae {
            let (track, kind, enabled) = read_track(reader, item, cancel)?;
            if !numbers.insert(track.number) {
                return Err(Error::Invalid("트랙 번호가 중복됩니다."));
            }
            if numbers.len() > 64 {
                return Err(Error::Limit);
            }
            if enabled && kind == requested && selected.is_none() {
                selected = Some(track);
            }
            if enabled && kind == 2 {
                audio = true;
            }
        }
        skip(reader, item)?;
    }
    Ok((
        selected.ok_or(if requested == 1 {
            Error::Invalid("사용 가능한 영상 트랙이 없습니다.")
        } else {
            Error::Unsupported("사용 가능한 요청 종류의 트랙이 없습니다.")
        })?,
        audio,
    ))
}

// 코덱 설정·기본 프레임 길이·지연과 영상·오디오 형식 정보를 보존합니다.
fn read_track(
    reader: &mut Reader,
    parent: Element,
    cancel: &AtomicBool,
) -> Result<(Track, u64, bool)> {
    reader.field_size(parent, 16 * 1024 * 1024)?;
    let mut track = Track {
        sample_rate: 8000.0,
        channels: 1,
        ..Default::default()
    };
    let mut kind = 0;
    let mut enabled = true;
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        match item.id {
            0xd7 => track.number = reader.unsigned(item)?,
            0x83 => kind = reader.unsigned(item)?,
            0xb9 => enabled = reader.unsigned(item)? != 0,
            0x86 => {
                track.codec = String::from_utf8(reader.bytes(item, 256, cancel)?)
                    .map_err(|_| Error::Invalid("코덱 식별자가 UTF-8이 아닙니다."))?
            }
            0x63a2 => track.configuration = reader.bytes(item, 1024 * 1024, cancel)?,
            0x23e383 => track.default_duration = reader.unsigned(item)?,
            0x56aa => track.codec_delay = reader.unsigned(item)?,
            0x56bb => track.seek_preroll = reader.unsigned(item)?,
            0x23314f if reader.float(item)? != 1.0 => {
                return Err(Error::Unsupported("트랙별 시간 배율"));
            }
            0x537f => track.offset = reader.signed(item)?,
            0xe0 => read_video(reader, item, &mut track, cancel)?,
            0xe1 => read_audio(reader, item, &mut track, cancel)?,
            0x6d80 => track.encoded = true,
            _ => (),
        }
        skip(reader, item)?;
    }
    if track.number == 0 || kind == 0 {
        return Err(Error::Invalid("트랙 번호·형식이 없습니다."));
    }
    if kind == 1 && (track.width == 0 || track.height == 0) {
        return Err(Error::Invalid("영상 크기가 없습니다."));
    }
    track.kind = kind;
    Ok((track, kind, enabled))
}

// 채널 수와 입력·출력 표본률을 보존하고 잘못된 수치·예약 경계를 거절합니다.
fn read_audio(
    reader: &mut Reader,
    parent: Element,
    track: &mut Track,
    cancel: &AtomicBool,
) -> Result<()> {
    reader.field_size(parent, 1024 * 1024)?;
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        match item.id {
            0xb5 => track.sample_rate = reader.float(item)?,
            0x78b5 => track.output_sample_rate = Some(reader.float(item)?),
            0x9f => track.channels = reader.unsigned(item)?,
            0x6264 => track.audio_depth = Some(reader.unsigned(item)?),
            0x52f1 => track.emphasis = reader.unsigned(item)?,
            _ => (),
        }
        skip(reader, item)?;
    }
    if track.sample_rate <= 0.0
        || track.channels == 0
        || track.output_sample_rate.is_some_and(|rate| rate <= 0.0)
        || track.audio_depth == Some(0)
    {
        return Err(Error::Invalid("Matroska 오디오 형식 범위"));
    }
    Ok(())
}

// 픽셀 크기·표시 비율·명시적인 색 정보를 읽습니다.
fn read_video(
    reader: &mut Reader,
    parent: Element,
    track: &mut Track,
    cancel: &AtomicBool,
) -> Result<()> {
    reader.field_size(parent, 1024 * 1024)?;
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        match item.id {
            0xb0 => {
                track.width = u32::try_from(reader.unsigned(item)?).map_err(|_| Error::Limit)?
            }
            0xba => {
                track.height = u32::try_from(reader.unsigned(item)?).map_err(|_| Error::Limit)?
            }
            0x54b0 => track.display_width = reader.unsigned(item)?,
            0x54ba => track.display_height = reader.unsigned(item)?,
            0x54b2 => track.display_unit = reader.unsigned(item)?,
            0x54aa | 0x54bb | 0x54cc | 0x54dd => track.cropped |= reader.unsigned(item)? != 0,
            0x9a => track.interlaced = reader.unsigned(item)? == 1,
            0x55b0 => read_colour(reader, item, track, cancel)?,
            0x7670 => track.projected = true,
            _ => (),
        }
        skip(reader, item)?;
    }
    Ok(())
}

// Matroska의 색 행렬과 범위를 원본 값으로 보존합니다.
fn read_colour(
    reader: &mut Reader,
    parent: Element,
    track: &mut Track,
    cancel: &AtomicBool,
) -> Result<()> {
    reader.field_size(parent, 1024 * 1024)?;
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        match item.id {
            0x55b1 => {
                track.matrix = u32::try_from(reader.unsigned(item)?).map_err(|_| Error::Limit)?
            }
            0x55b9 => track.full_range = reader.unsigned(item)? == 2,
            0x55b2 => {
                track.bit_depth = u32::try_from(reader.unsigned(item)?).map_err(|_| Error::Limit)?
            }
            _ => (),
        }
        skip(reader, item)?;
    }
    Ok(())
}

// 구간 시작 기준 메타데이터 위치를 검증한 절대 파일 위치로 바꿉니다.
fn read_seeks(
    reader: &mut Reader,
    parent: Element,
    segment: Element,
    cancel: &AtomicBool,
) -> Result<Vec<(u32, u64)>> {
    reader.field_size(parent, 1024 * 1024)?;
    let mut result = Vec::new();
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let item = reader.element(parent.end)?;
        if item.id == 0x4dbb {
            reader.field_size(item, 1024)?;
            let mut id = None;
            let mut position = None;
            while reader.position < item.end {
                let field = reader.element(item.end)?;
                match field.id {
                    0x53ab => {
                        let bytes = reader.bytes(field, 4, cancel)?;
                        if bytes.is_empty() {
                            return Err(Error::Invalid("탐색 식별자가 비었습니다."));
                        }
                        id = Some(
                            bytes
                                .into_iter()
                                .fold(0u32, |value, byte| value << 8 | byte as u32),
                        );
                    }
                    0x53ac => position = Some(reader.unsigned(field)?),
                    _ => (),
                }
                skip(reader, field)?;
            }
            let position = segment
                .data
                .checked_add(position.ok_or(Error::Invalid("탐색 위치가 없습니다."))?)
                .ok_or(Error::Limit)?;
            if position >= segment.end {
                return Err(Error::Invalid("탐색 위치가 구간 밖에 있습니다."));
            }
            if result.len() >= 1024 {
                return Err(Error::Limit);
            }
            result.push((
                id.ok_or(Error::Invalid("탐색 식별자가 없습니다."))?,
                position,
            ));
        }
        skip(reader, item)?;
    }
    Ok(result)
}

// 영상 트랙의 큐만 보관하고 클러스터·상대 블록 위치를 파일 범위 안으로 제한합니다.
fn read_cues(
    reader: &mut Reader,
    parent: Element,
    segment: Element,
    scale: u64,
    track: &Track,
    cancel: &AtomicBool,
) -> Result<Vec<Cue>> {
    reader.field_size(parent, 64 * 1024 * 1024)?;
    let mut result = Vec::new();
    while reader.position < parent.end {
        check_cancel(cancel)?;
        let point = reader.element(parent.end)?;
        if point.id == 0xbb {
            reader.field_size(point, 1024 * 1024)?;
            let mut time = None;
            let mut positions = Vec::new();
            while reader.position < point.end {
                let field = reader.element(point.end)?;
                match field.id {
                    0xb3 => time = Some(reader.unsigned(field)?),
                    0xb7 => {
                        reader.field_size(field, 1024 * 1024)?;
                        let (mut number, mut cluster, mut relative) = (0, None, None);
                        while reader.position < field.end {
                            let value = reader.element(field.end)?;
                            match value.id {
                                0xf7 => number = reader.unsigned(value)?,
                                0xf1 => cluster = Some(reader.unsigned(value)?),
                                0xf0 => relative = Some(reader.unsigned(value)?),
                                _ => (),
                            }
                            skip(reader, value)?;
                        }
                        if number == track.number {
                            positions.push((
                                cluster.ok_or(Error::Invalid("큐의 클러스터 위치가 없습니다."))?,
                                relative,
                            ));
                        }
                        if positions.len() > 64 {
                            return Err(Error::Limit);
                        }
                    }
                    _ => (),
                }
                skip(reader, field)?;
            }
            let time = time.ok_or(Error::Invalid("큐의 시각이 없습니다."))?;
            let timestamp = track.timestamp(time as i128, scale)?;
            for (cluster, relative) in positions {
                let cluster = segment.data.checked_add(cluster).ok_or(Error::Limit)?;
                if cluster >= segment.end
                    || relative.is_some_and(|value| value > segment.end - cluster)
                {
                    return Err(Error::Invalid("큐가 파일 범위를 벗어났습니다."));
                }
                if result.len() >= 1_000_000 {
                    return Err(Error::Limit);
                }
                result.try_reserve(1).map_err(|_| Error::Limit)?;
                result.push(Cue {
                    timestamp,
                    cluster,
                    relative,
                });
            }
        }
        skip(reader, point)?;
    }
    result.sort_unstable_by_key(|cue| (cue.timestamp, cue.cluster));
    result.dedup_by_key(|cue| (cue.timestamp, cue.cluster, cue.relative));
    Ok(result)
}

// 스칼라나 미지정 마스터의 끝으로 잘못 점프하지 않도록 검사합니다.
pub(super) fn skip(reader: &mut Reader, item: Element) -> Result<()> {
    if item.unknown {
        return Err(Error::Invalid(
            "구간·클러스터 밖에 크기 미지정 요소가 있습니다.",
        ));
    }
    reader.seek(item.end)
}
