use super::*;

// 영화·미디어 헤더의 두 버전에서 시간 단위와 전체 길이를 읽습니다.
pub(super) fn time_header(bytes: &[u8]) -> Result<(u32, u64)> {
    let mut c = Cursor::new(bytes);
    let version = c.u8()?;
    c.take(3)?;
    c.take(match version {
        0 => 8,
        1 => 16,
        _ => return Err(Error::Unsupported("시간 헤더 버전")),
    })?;
    let scale = c.u32()?;
    let duration = if version == 0 {
        c.u32()? as u64
    } else {
        c.u64()?
    };
    if scale == 0 {
        return Err(Error::Invalid("시간 단위가 0입니다."));
    }
    Ok((scale, duration))
}

// 트랙 식별자와 직각 회전 행렬을 읽고 임의 변형 행렬은 명시적으로 구분합니다.
pub(super) fn track_header(bytes: &[u8]) -> Result<(u32, u32)> {
    let mut c = Cursor::new(bytes);
    let version = c.u8()?;
    c.take(3)?;
    c.take(match version {
        0 => 8,
        1 => 16,
        _ => return Err(Error::Unsupported("트랙 헤더 버전")),
    })?;
    let id = c.u32()?;
    c.take(if version == 0 { 24 } else { 28 })?;
    let a = c.u32()? as i32;
    let b = c.u32()? as i32;
    let u = c.u32()?;
    let cc = c.u32()? as i32;
    let d = c.u32()? as i32;
    let v = c.u32()?;
    c.take(8)?;
    let w = c.u32()?;
    if u != 0 || v != 0 || w != 1 << 30 {
        return Err(Error::Unsupported("원근 트랙 행렬"));
    }
    let unit = 1 << 16;
    let rotation = match (a, b, cc, d) {
        (a, 0, 0, d) if a == unit && d == unit => 0,
        (0, b, cc, 0) if b == -unit && cc == unit => 90,
        (a, 0, 0, d) if a == -unit && d == -unit => 180,
        (0, b, cc, 0) if b == unit && cc == -unit => 270,
        _ => return Err(Error::Unsupported("회전 이외의 트랙 변형")),
    };
    Ok((id, rotation))
}

// 영상 설명의 크기·픽셀 비율·색 정보와 원본 코덱 초기화 데이터를 보존합니다.
pub(super) fn descriptions(bytes: &[u8]) -> Result<Vec<Description>> {
    let mut c = Cursor::new(bytes);
    if c.u32()? != 0 {
        return Err(Error::Unsupported("영상 설명 버전"));
    }
    let count = c.u32()? as usize;
    if count == 0 || count > 64 {
        return Err(Error::Limit);
    }
    let mut result = Vec::new();
    result.try_reserve_exact(count).map_err(|_| Error::Limit)?;
    for atom in Atoms::new(c.rest()) {
        let atom = atom?;
        if result.len() >= count {
            return Err(Error::Invalid("영상 설명 개수가 일치하지 않습니다."));
        }
        if atom.kind == *b"encv" {
            return Err(Error::Unsupported("암호화된 영상"));
        }
        let mut entry = Cursor::new(atom.data);
        entry.take(6)?;
        if entry.u16()? != 1 {
            return Err(Error::ExternalReference);
        }
        entry.take(16)?;
        let width = entry.u16()? as u32;
        let height = entry.u16()? as u32;
        entry.take(50)?;
        if width == 0 || height == 0 {
            return Err(Error::Invalid("영상 크기가 0입니다."));
        }
        let mut aspect = (1, 1);
        let mut colour = None;
        let mut configuration = None;
        for child in Atoms::new(entry.rest()) {
            let child = child?;
            let mut field = Cursor::new(child.data);
            match &child.kind {
                b"avcC" | b"hvcC" | b"av1C" | b"vpcC" | b"esds" => {
                    if configuration.is_some() {
                        return Err(Error::Invalid("코덱 초기화 필드가 중복됩니다."));
                    }
                    if child.data.len() > 1024 * 1024 {
                        return Err(Error::Limit);
                    }
                    let mut bytes = Vec::new();
                    bytes
                        .try_reserve_exact(child.data.len())
                        .map_err(|_| Error::Limit)?;
                    bytes.extend_from_slice(child.data);
                    configuration = Some(bytes);
                }
                b"pasp" => {
                    aspect = (field.u32()?, field.u32()?);
                    if aspect.0 == 0 || aspect.1 == 0 {
                        return Err(Error::Invalid("픽셀 비율이 0입니다."));
                    }
                }
                b"colr" => {
                    let kind = field.take(4)?;
                    if kind == b"nclx" || kind == b"nclc" {
                        let primaries = field.u16()?;
                        let transfer = field.u16()?;
                        let matrix = field.u16()?;
                        let full = kind == b"nclx" && field.u8()? & 0x80 != 0;
                        colour = Some((primaries, transfer, matrix, full));
                    }
                }
                _ => (),
            }
        }
        result.push(Description {
            codec: atom.kind,
            width,
            height,
            aspect,
            configuration: configuration.unwrap_or_default(),
            colour,
        });
    }
    if result.len() != count {
        return Err(Error::Invalid("영상 설명이 잘렸습니다."));
    }
    Ok(result)
}

// 처음의 빈 구간과 하나의 연속 미디어 구간을 원본 시각에서 영화 시각으로 변환합니다.
pub(super) fn edit_shift(
    track: &[u8],
    movie_scale: u32,
    media_scale: u32,
) -> Result<(TimeOffset, Option<i64>)> {
    let Some(edts) = find(track, *b"edts")? else {
        return Ok((TimeOffset::default(), None));
    };
    let Some(elst) = find(edts, *b"elst")? else {
        return Ok((TimeOffset::default(), None));
    };
    let mut c = Cursor::new(elst);
    let version = c.u8()?;
    c.take(3)?;
    if version > 1 {
        return Err(Error::Unsupported("편집 목록 버전"));
    }
    let count = c.u32()?;
    if count > 65_536 {
        return Err(Error::Limit);
    }
    if count == 0 {
        return Ok((TimeOffset::default(), None));
    }
    let mut total = 0u64;
    let mut shift = None;
    for _ in 0..count {
        let (duration, time) = if version == 0 {
            (c.u32()? as u64, c.u32()? as i32 as i64)
        } else {
            (c.u64()?, c.u64()? as i64)
        };
        if c.u32()? != 0x0001_0000 {
            return Err(Error::Unsupported("편집 목록의 정지·배속 구간"));
        }
        if time < -1 {
            return Err(Error::Invalid("편집 시작 시각이 잘못됐습니다."));
        }
        if time >= 0 {
            if shift.is_some() {
                return Err(Error::Unsupported("여러 미디어 구간의 편집 목록"));
            }
            shift = Some(TimeOffset {
                numerator: (total as i128 * media_scale as i128)
                    - (time as i128 * movie_scale as i128),
                denominator: movie_scale,
            });
        } else if shift.is_some() {
            return Err(Error::Unsupported("영상 뒤의 빈 편집 구간"));
        }
        total = total.checked_add(duration).ok_or(Error::Limit)?;
    }
    if !c.rest().is_empty() {
        return Err(Error::Invalid("편집 목록의 길이가 맞지 않습니다."));
    }
    Ok((
        shift.ok_or(Error::Unsupported("빈 구간만 있는 영상"))?,
        Some(ticks(total as i128, movie_scale)?),
    ))
}

// 참조 번호 1이 현재 파일을 가리키는지 검사하고 외부 URL·파일 참조는 읽지 않습니다.
pub(super) fn validate_data_reference(minf: &[u8]) -> Result<()> {
    let bytes = required(required(minf, *b"dinf")?, *b"dref")?;
    let mut c = Cursor::new(bytes);
    if c.u32()? != 0 {
        return Err(Error::Unsupported("데이터 참조 버전"));
    }
    let count = c.u32()? as usize;
    if count == 0 || count > 64 {
        return Err(Error::Limit);
    }
    let mut actual = 0usize;
    for entry in Atoms::new(c.rest()) {
        let entry = entry?;
        if actual == 0 && (entry.kind != *b"url " || entry.data != [0, 0, 0, 1]) {
            return Err(Error::ExternalReference);
        }
        actual += 1;
        if actual > count {
            return Err(Error::Invalid("데이터 참조 개수가 다릅니다."));
        }
    }
    if actual != count {
        return Err(Error::Invalid("데이터 참조가 잘렸습니다."));
    }
    Ok(())
}
