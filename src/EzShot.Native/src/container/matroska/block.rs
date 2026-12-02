use crate::container::{Error, Result};
use std::ops::Range;

pub(super) struct Block {
    pub relative: i16,
    pub keyframe: bool,
    pub visible: bool,
    pub frames: Vec<Range<usize>>,
}

// 트랙 번호 다음의 블록을 읽고 세 레이싱 형식의 각 프레임 경계를 검증합니다.
pub(super) fn parse(bytes: &[u8], simple: bool) -> Result<Block> {
    if bytes.len() < 3 {
        return Err(Error::Invalid("블록 헤더가 잘렸습니다."));
    }
    let relative = i16::from_be_bytes(bytes[..2].try_into().unwrap());
    let flags = bytes[2];
    if flags & if simple { 0x70 } else { 0xf1 } != 0 {
        return Err(Error::Invalid("블록 예약 비트가 설정됐습니다."));
    }
    let mode = (flags >> 1) & 3;
    let mut cursor = 3usize;
    let count = if mode == 0 {
        1
    } else {
        let count = take(bytes, &mut cursor)? as usize + 1;
        if count == 1 {
            return Err(Error::Invalid("한 프레임에 레이싱을 사용할 수 없습니다."));
        }
        count
    };
    let mut sizes = Vec::new();
    sizes.try_reserve_exact(count).map_err(|_| Error::Limit)?;
    match mode {
        0 => sizes.push(bytes.len() - cursor),
        1 => {
            for _ in 1..count {
                let mut size = 0usize;
                loop {
                    let value = take(bytes, &mut cursor)?;
                    size = size.checked_add(value as usize).ok_or(Error::Limit)?;
                    if value != 255 {
                        break;
                    }
                }
                sizes.push(size);
            }
        }
        2 => {
            let remaining = bytes.len() - cursor;
            if !remaining.is_multiple_of(count) {
                return Err(Error::Invalid("고정 레이싱 길이가 나누어지지 않습니다."));
            }
            sizes.resize(count, remaining / count);
        }
        3 => {
            let (first, _) = vint(bytes, &mut cursor)?;
            sizes.push(usize::try_from(first).map_err(|_| Error::Limit)?);
            for _ in 2..count {
                let (raw, length) = vint(bytes, &mut cursor)?;
                let signed = raw as i128 - ((1i128 << (length * 7 - 1)) - 1);
                let size = usize::try_from(*sizes.last().unwrap() as i128 + signed)
                    .map_err(|_| Error::Invalid("EBML 레이싱 길이가 음수입니다."))?;
                sizes.push(size);
            }
        }
        _ => unreachable!(),
    }
    if sizes.len() < count {
        let used = sizes
            .iter()
            .try_fold(0usize, |sum, size| sum.checked_add(*size))
            .ok_or(Error::Limit)?;
        sizes.push(
            (bytes.len() - cursor)
                .checked_sub(used)
                .ok_or(Error::Invalid("레이싱 길이가 본문을 초과합니다."))?,
        );
    }
    let mut frames = Vec::new();
    frames.try_reserve_exact(count).map_err(|_| Error::Limit)?;
    for size in sizes {
        if size == 0 {
            return Err(Error::Invalid("빈 레이싱 프레임입니다."));
        }
        let end = cursor.checked_add(size).ok_or(Error::Limit)?;
        if end > bytes.len() {
            return Err(Error::Invalid("레이싱 프레임이 블록 밖에 있습니다."));
        }
        frames.push(cursor..end);
        cursor = end;
    }
    if cursor != bytes.len() {
        return Err(Error::Invalid("블록 본문 길이가 맞지 않습니다."));
    }
    Ok(Block {
        relative,
        keyframe: simple && flags & 0x80 != 0,
        visible: flags & 8 == 0,
        frames,
    })
}

// 가변 길이 프레임 크기를 최대 8바이트 안에서 읽습니다.
fn vint(bytes: &[u8], cursor: &mut usize) -> Result<(u64, usize)> {
    let first = take(bytes, cursor)?;
    let length = first.leading_zeros() as usize + 1;
    if length > 8 {
        return Err(Error::Invalid("레이싱 가변 정수 길이가 잘못됐습니다."));
    }
    let mut value = (first & (0xffu16 >> length) as u8) as u64;
    for _ in 1..length {
        value = (value << 8) | take(bytes, cursor)? as u64;
    }
    Ok((value, length))
}
// 블록 경계를 확인한 뒤 다음 바이트를 반환합니다.
fn take(bytes: &[u8], cursor: &mut usize) -> Result<u8> {
    let value = *bytes
        .get(*cursor)
        .ok_or(Error::Invalid("레이싱 헤더가 잘렸습니다."))?;
    *cursor += 1;
    Ok(value)
}

#[cfg(test)]
mod tests {
    use super::*;
    // 동일한 세 프레임을 Xiph·EBML·고정 레이싱으로 읽고 부호 차이를 확인합니다.
    #[test]
    fn lacing_keeps_frame_boundaries() {
        for (flags, header, sizes) in [
            (0x82, vec![2, 3, 2], vec![3, 2, 4]),
            (0x86, vec![2, 0x83, 0xbe], vec![3, 2, 4]),
            (0x84, vec![2], vec![3, 3, 3]),
        ] {
            let mut bytes = vec![0xff, 0xfe, flags];
            bytes.extend(header);
            bytes.extend(1..=9);
            let block = parse(&bytes, true).unwrap();
            assert_eq!(block.relative, -2);
            assert!(block.keyframe);
            assert_eq!(
                block.frames.iter().map(Range::len).collect::<Vec<_>>(),
                sizes
            );
            assert_eq!(
                block
                    .frames
                    .iter()
                    .flat_map(|range| bytes[range.clone()].iter().copied())
                    .collect::<Vec<_>>(),
                (1..=9).collect::<Vec<_>>()
            );
        }
    }
    // 잘린 크기·음수 차이·고정 크기 나머지와 빈 프레임을 거절합니다.
    #[test]
    fn malformed_laces_are_rejected() {
        for bytes in [
            vec![0, 0, 0x82, 2, 255],
            vec![0, 0, 0x86, 2, 0x81, 0x80, 1],
            vec![0, 0, 0x84, 2, 1, 2],
            vec![0, 0, 0x82, 0, 1],
            vec![0, 0, 0x80],
        ] {
            assert!(parse(&bytes, true).is_err());
        }
    }
}
