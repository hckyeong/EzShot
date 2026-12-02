use super::*;

// 오디오 설명에서 자체 파일 참조와 AAC 초기화 데이터를 제한된 크기로 읽습니다.
pub(super) fn parse(bytes: &[u8]) -> Result<Vec<Description>> {
    let mut c = Cursor::new(bytes);
    if c.u32()? != 0 {
        return Err(Error::Unsupported("오디오 설명 버전"));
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
            return Err(Error::Invalid("오디오 설명 개수 불일치"));
        }
        if atom.kind != *b"mp4a" {
            return Err(Error::Unsupported("MP4 AAC 이외의 오디오 설명"));
        }
        let mut entry = Cursor::new(atom.data);
        entry.take(6)?;
        if entry.u16()? != 1 {
            return Err(Error::ExternalReference);
        }
        let version = entry.u16()?;
        entry.take(6)?;
        let channels = u32::from(entry.u16()?);
        entry.take(6)?;
        let rate = entry.u32()? >> 16;
        match version {
            0 => (),
            1 => {
                entry.take(16)?;
            }
            _ => return Err(Error::Unsupported("QuickTime 오디오 설명 버전")),
        }
        let direct = find(entry.rest(), *b"esds")?;
        let nested = find(entry.rest(), *b"wave")?
            .map(|wave| find(wave, *b"esds"))
            .transpose()?
            .flatten();
        if direct.is_some() && nested.is_some() {
            return Err(Error::Invalid("중복 오디오 코덱 설명"));
        }
        let data = direct
            .or(nested)
            .ok_or(Error::Invalid("AAC 코덱 설명 누락"))?;
        let configuration = esds(data)?;
        result.push(Description {
            configuration,
            rate,
            channels,
        });
    }
    if result.len() != count {
        return Err(Error::Invalid("잘린 오디오 설명"));
    }
    Ok(result)
}

// MPEG 가변 길이 설명자의 부모 경계와 최대 네 바이트 길이를 검증합니다.
fn descriptor<'a>(cursor: &mut Cursor<'a>) -> Result<(u8, &'a [u8])> {
    let tag = cursor.u8()?;
    let mut length = 0usize;
    for _ in 0..4 {
        let value = cursor.u8()?;
        length = length
            .checked_mul(128)
            .and_then(|n| n.checked_add(usize::from(value & 127)))
            .ok_or(Error::Limit)?;
        if value & 128 == 0 {
            return Ok((tag, cursor.take(length)?));
        }
    }
    Err(Error::Invalid("오디오 설명자의 길이 바이트 초과"))
}

// ES·디코더 설정 안의 AAC 초기화 비트열만 추출하며 외부 스트림 참조는 거절합니다.
fn esds(bytes: &[u8]) -> Result<Vec<u8>> {
    if bytes.len() > 1024 * 1024 {
        return Err(Error::Limit);
    }
    let mut c = Cursor::new(bytes);
    if c.u32()? != 0 {
        return Err(Error::Unsupported("ES 설명 버전"));
    }
    let (tag, data) = descriptor(&mut c)?;
    if tag != 3 || !c.rest().is_empty() {
        return Err(Error::Invalid("ES 설명자 구조"));
    }
    let mut es = Cursor::new(data);
    es.u16()?;
    let flags = es.u8()?;
    if flags & 0xc0 != 0 {
        return Err(Error::Unsupported("다른 스트림·URL을 참조하는 오디오"));
    }
    if flags & 0x20 != 0 {
        es.take(2)?;
    }
    let mut configuration = None;
    let mut seen_decoder = false;
    while !es.rest().is_empty() {
        let (tag, body) = descriptor(&mut es)?;
        if tag != 4 {
            continue;
        }
        if seen_decoder {
            return Err(Error::Invalid("중복 디코더 설명"));
        }
        seen_decoder = true;
        let mut decoder = Cursor::new(body);
        if ![0x40, 0x67].contains(&decoder.u8()?) {
            return Err(Error::Unsupported("AAC-LC 이외의 MPEG 객체 형식"));
        }
        if decoder.u8()? != 0x15 {
            return Err(Error::Invalid("MPEG 오디오 스트림 형식"));
        }
        decoder.take(11)?;
        while !decoder.rest().is_empty() {
            let (tag, data) = descriptor(&mut decoder)?;
            if tag != 5 {
                continue;
            }
            if configuration.is_some() || data.is_empty() {
                return Err(Error::Invalid("AAC 초기화 비트열 중복·누락"));
            }
            let mut copied = Vec::new();
            copied
                .try_reserve_exact(data.len())
                .map_err(|_| Error::Limit)?;
            copied.extend_from_slice(data);
            configuration = Some(copied);
        }
    }
    configuration.ok_or(Error::Invalid("AAC 초기화 설명 누락"))
}

#[cfg(test)]
mod tests {
    use super::*;
    // 실제 가변 길이 형태를 검증하고 잘린 설명·외부 참조를 거절합니다.
    #[test]
    fn descriptor_boundaries_and_references() {
        let data = [
            0, 0, 0, 0, 3, 0x80, 0x80, 0x80, 0x25, 0, 1, 0, 4, 0x80, 0x80, 0x80, 0x17, 0x40, 0x15,
            0, 0, 0, 0, 2, 0xf8, 0xaa, 0, 2, 0xf8, 0xaa, 5, 0x80, 0x80, 0x80, 5, 0x11, 0x90, 0x56,
            0xe5, 0, 6, 0x80, 0x80, 0x80, 1, 2,
        ];
        assert_eq!(esds(&data).unwrap(), [0x11, 0x90, 0x56, 0xe5, 0]);
        for length in 0..data.len() {
            assert!(esds(&data[..length]).is_err());
        }
        let mut changed = data;
        changed[11] = 0x40;
        assert!(matches!(esds(&changed), Err(Error::Unsupported(_))));
        assert!(descriptor(&mut Cursor::new(&[3, 255, 255, 255, 255, 0])).is_err());
    }
}
