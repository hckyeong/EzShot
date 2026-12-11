use super::*;

// 파일 위치·시간·키프레임 표를 검증하고 샘플과 원본 시간 단위의 총 길이를 반환합니다.
pub(super) fn parse(
    stbl: &[u8],
    scale: u32,
    shift: TimeOffset,
    descriptions: usize,
    media: &[Range<u64>],
    cancel: &AtomicBool,
) -> Result<(Vec<Sample>, u64)> {
    let mut samples = sizes(stbl)?;
    locations(stbl, &mut samples, descriptions, media, cancel)?;
    let duration_units = decode_times(
        required(stbl, *b"stts")?,
        &mut samples,
        scale,
        shift,
        cancel,
    )?;
    if let Some(ctts) = find(stbl, *b"ctts")? {
        composition_times(ctts, &mut samples, scale, shift, cancel)?;
    }
    if let Some(stss) = find(stbl, *b"stss")? {
        let mut c = table(stss, 4, &[0])?.1;
        let mut previous = 0;
        while !c.rest().is_empty() {
            let number = c.u32()? as usize;
            if number == 0 || number > samples.len() || number <= previous {
                return Err(Error::Invalid("동기 프레임 순서가 잘못됐습니다."));
            }
            samples[number - 1].keyframe = true;
            previous = number;
        }
    } else {
        samples.iter_mut().for_each(|sample| sample.keyframe = true);
    }
    Ok((samples, duration_units))
}

// 표의 버전·개수·실제 바이트 길이를 메모리 할당 전에 확인합니다.
fn table<'a>(bytes: &'a [u8], row_bytes: usize, versions: &[u8]) -> Result<(u8, Cursor<'a>)> {
    let mut c = Cursor::new(bytes);
    let version = c.u8()?;
    if !versions.contains(&version) {
        return Err(Error::Unsupported("샘플 표 버전"));
    }
    if c.take(3)? != [0, 0, 0] {
        return Err(Error::Unsupported("샘플 표 플래그"));
    }
    let count = c.u32()? as usize;
    if count > MAX_SAMPLES {
        return Err(Error::Limit);
    }
    if c.rest().len() != count.checked_mul(row_bytes).ok_or(Error::Limit)? {
        return Err(Error::Invalid("샘플 표 개수와 길이가 다릅니다."));
    }
    Ok((version, c))
}

// 일반 크기 표와 4·8·16비트 압축 크기 표를 동일한 색인으로 읽습니다.
fn sizes(stbl: &[u8]) -> Result<Vec<Sample>> {
    let normal = find(stbl, *b"stsz")?;
    let compact = find(stbl, *b"stz2")?;
    if normal.is_some() == compact.is_some() {
        return Err(Error::Invalid("프레임 크기 표가 없거나 중복됩니다."));
    }
    let mut c = Cursor::new(normal.or(compact).unwrap());
    if c.u32()? != 0 {
        return Err(Error::Unsupported("크기 표 버전"));
    }
    let (default_size, bits) = if normal.is_some() {
        (c.u32()?, 32)
    } else {
        c.take(3)?;
        (0, c.u8()? as usize)
    };
    if ![4, 8, 16, 32].contains(&bits) {
        return Err(Error::Invalid("압축 크기 표의 비트 수가 잘못됐습니다."));
    }
    let count = c.u32()? as usize;
    if count == 0 {
        return Err(Error::Unsupported("프레임이 없는 영상 트랙"));
    }
    if count > MAX_SAMPLES || default_size as usize > MAX_PACKET {
        return Err(Error::Limit);
    }
    let expected = if default_size > 0 {
        0
    } else {
        count.checked_mul(bits).ok_or(Error::Limit)?.div_ceil(8)
    };
    if c.rest().len() != expected {
        return Err(Error::Invalid("크기 표가 잘렸습니다."));
    }
    let mut samples = Vec::new();
    samples.try_reserve_exact(count).map_err(|_| Error::Limit)?;
    let mut pair = 0;
    for index in 0..count {
        let size = if default_size > 0 {
            default_size
        } else {
            match bits {
                4 => {
                    if index % 2 == 0 {
                        pair = c.u8()?;
                        (pair >> 4) as u32
                    } else {
                        (pair & 15) as u32
                    }
                }
                8 => c.u8()? as u32,
                16 => c.u16()? as u32,
                _ => c.u32()?,
            }
        };
        if size == 0 {
            return Err(Error::Invalid("빈 압축 프레임입니다."));
        }
        if size as usize > MAX_PACKET {
            return Err(Error::Limit);
        }
        samples.push(Sample {
            size,
            ..Sample::default()
        });
    }
    Ok(samples)
}

// 청크 실행 길이 표를 펼치며 패킷이 실제 미디어 데이터 안에 완전히 들어가는지 검사합니다.
fn locations(
    stbl: &[u8],
    samples: &mut [Sample],
    descriptions: usize,
    media: &[Range<u64>],
    cancel: &AtomicBool,
) -> Result<()> {
    let short = find(stbl, *b"stco")?;
    let wide = find(stbl, *b"co64")?;
    if short.is_some() == wide.is_some() {
        return Err(Error::Invalid("청크 위치 표가 없거나 중복됩니다."));
    }
    let width = if wide.is_some() { 8 } else { 4 };
    let mut chunks = table(short.or(wide).unwrap(), width, &[0])?.1;
    let chunk_count = chunks.rest().len() / width;
    let mut runs = table(required(stbl, *b"stsc")?, 12, &[0])?.1;
    if runs.rest().is_empty() {
        return Err(Error::Invalid("청크 매핑이 비었습니다."));
    }
    let mut current = (runs.u32()? as usize, runs.u32()? as usize, runs.u32()?);
    if current.0 != 1 {
        return Err(Error::Invalid("첫 청크 번호가 1이 아닙니다."));
    }
    let mut next = next_run(&mut runs)?;
    let mut index = 0usize;
    for chunk in 1..=chunk_count {
        check_cancel(cancel)?;
        if let Some(run) = next {
            if run.0 <= current.0 || run.0 > chunk_count {
                return Err(Error::Invalid("청크 실행 순서가 잘못됐습니다."));
            }
            if chunk == run.0 {
                current = run;
                next = next_run(&mut runs)?;
            }
        }
        if current.1 == 0 || current.2 == 0 || current.2 as usize > descriptions {
            return Err(Error::Invalid(
                "청크의 영상 설명 번호나 프레임 수가 잘못됐습니다.",
            ));
        }
        let mut offset = if width == 8 {
            chunks.u64()?
        } else {
            chunks.u32()? as u64
        };
        let end_index = index.checked_add(current.1).ok_or(Error::Limit)?;
        let group = samples
            .get_mut(index..end_index)
            .ok_or(Error::Invalid("청크에 프레임 수보다 많은 항목이 있습니다."))?;
        for sample in group {
            let end = offset.checked_add(sample.size as u64).ok_or(Error::Limit)?;
            if !media
                .iter()
                .any(|range| offset >= range.start && end <= range.end)
            {
                return Err(Error::Invalid("압축 프레임이 미디어 데이터 밖에 있습니다."));
            }
            sample.offset = offset;
            sample.description = current.2 - 1;
            offset = end;
        }
        index = end_index;
    }
    if index != samples.len() || next.is_some() || !runs.rest().is_empty() {
        return Err(Error::Invalid("청크와 전체 프레임 수가 다릅니다."));
    }
    Ok(())
}

// 다음 청크 실행을 읽되 마지막 실행 뒤에는 추가 데이터를 만들지 않습니다.
fn next_run(c: &mut Cursor<'_>) -> Result<Option<(usize, usize, u32)>> {
    if c.rest().is_empty() {
        Ok(None)
    } else {
        Ok(Some((c.u32()? as usize, c.u32()? as usize, c.u32()?)))
    }
}

// 각 시각은 틱으로 변환하고 평균 프레임률에 필요한 원본 시간 단위의 합은 그대로 반환합니다.
pub(super) fn decode_times(
    bytes: &[u8],
    samples: &mut [Sample],
    scale: u32,
    shift: TimeOffset,
    cancel: &AtomicBool,
) -> Result<u64> {
    let mut c = table(bytes, 8, &[0])?.1;
    let mut index = 0usize;
    let mut time = 0i128;
    while !c.rest().is_empty() {
        check_cancel(cancel)?;
        let count = c.u32()? as usize;
        let delta = c.u32()? as i128;
        if count == 0 || delta == 0 {
            return Err(Error::Invalid("프레임 길이 실행이 0입니다."));
        }
        let end = index.checked_add(count).ok_or(Error::Limit)?;
        for (number, sample) in samples
            .get_mut(index..end)
            .ok_or(Error::Invalid("시간 표가 프레임 수를 초과합니다."))?
            .iter_mut()
            .enumerate()
        {
            if number % 1024 == 0 {
                check_cancel(cancel)?;
            }
            let now = ticks(time, scale)?;
            let next = ticks(time + delta, scale)?;
            sample.decode_units = i64::try_from(time).map_err(|_| Error::Limit)?;
            sample.decode_ticks = shift.ticks(time, scale)?;
            sample.presentation_ticks = sample.decode_ticks;
            sample.duration_ticks = next - now;
            time += delta;
        }
        index = end;
    }
    if index != samples.len() {
        return Err(Error::Invalid("시간 표와 프레임 수가 다릅니다."));
    }
    u64::try_from(time).map_err(|_| Error::Limit)
}

// 표시 순서 오프셋의 부호 버전을 구분하여 B 프레임의 원래 표시 시각을 보존합니다.
pub(super) fn composition_times(
    bytes: &[u8],
    samples: &mut [Sample],
    scale: u32,
    shift: TimeOffset,
    cancel: &AtomicBool,
) -> Result<()> {
    let (version, mut c) = table(bytes, 8, &[0, 1])?;
    let mut index = 0usize;
    while !c.rest().is_empty() {
        check_cancel(cancel)?;
        let count = c.u32()? as usize;
        let raw = c.u32()?;
        let delta = if version == 0 {
            raw as i128
        } else {
            raw as i32 as i128
        };
        if count == 0 {
            return Err(Error::Invalid("표시 오프셋 실행이 0입니다."));
        }
        let end = index.checked_add(count).ok_or(Error::Limit)?;
        for sample in samples
            .get_mut(index..end)
            .ok_or(Error::Invalid("표시 표가 프레임 수를 초과합니다."))?
        {
            sample.presentation_ticks = shift.ticks(sample.decode_units as i128 + delta, scale)?;
        }
        index = end;
    }
    if index != samples.len() {
        return Err(Error::Invalid("표시 표와 프레임 수가 다릅니다."));
    }
    Ok(())
}
