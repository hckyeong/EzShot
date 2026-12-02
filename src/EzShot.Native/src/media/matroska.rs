use crate::INVALID;
use std::fs::File;
use std::io::{Read, Seek, SeekFrom};

struct Element {
    id: u64,
    start: u64,
    end: u64,
    unknown: bool,
}
struct Reader {
    file: File,
    remaining: usize,
}
impl Reader {
    // 읽은 헤더 수와 파일 경계를 제한하면서 EBML 요소를 하나 읽습니다.
    fn element(&mut self, end: u64) -> Result<Element, i32> {
        if self.remaining == 0 {
            return Err(INVALID);
        }
        self.remaining -= 1;
        let id = self.vint(true, end)?.0;
        let (length, unknown) = self.vint(false, end)?;
        let start = self.file.stream_position().map_err(|_| INVALID)?;
        let next = if unknown {
            end
        } else {
            start.checked_add(length).ok_or(INVALID)?
        };
        if next > end {
            return Err(INVALID);
        }
        Ok(Element {
            id,
            start,
            end: next,
            unknown,
        })
    }

    // 최대 8바이트의 가변 길이 정수를 고정 버퍼로 읽습니다.
    fn vint(&mut self, identifier: bool, end: u64) -> Result<(u64, bool), i32> {
        let mut bytes = [0u8; 8];
        if self.file.stream_position().map_err(|_| INVALID)? >= end {
            return Err(INVALID);
        }
        self.file.read_exact(&mut bytes[..1]).map_err(|_| INVALID)?;
        let length = bytes[0].leading_zeros() as usize + 1;
        if length > if identifier { 4 } else { 8 } {
            return Err(INVALID);
        }
        if self
            .file
            .stream_position()
            .map_err(|_| INVALID)?
            .checked_add(length as u64 - 1)
            .ok_or(INVALID)?
            > end
        {
            return Err(INVALID);
        }
        self.file
            .read_exact(&mut bytes[1..length])
            .map_err(|_| INVALID)?;
        let mut value = if identifier {
            bytes[0] as u64
        } else {
            (bytes[0] & (0xffu16 >> length) as u8) as u64
        };
        for byte in &bytes[1..length] {
            value = (value << 8) | u64::from(*byte);
        }
        Ok((value, !identifier && value == (1u64 << (length * 7)) - 1))
    }

    // 정수 메타데이터만 읽으며 임의 길이 문자열·이미지·코덱 데이터는 할당하지 않습니다.
    fn unsigned(&mut self, element: &Element) -> Result<u64, i32> {
        let length = element.end - element.start;
        if element.unknown || length == 0 || length > 8 {
            return Err(INVALID);
        }
        let mut bytes = [0u8; 8];
        self.file
            .read_exact(&mut bytes[8 - length as usize..])
            .map_err(|_| INVALID)?;
        Ok(u64::from_be_bytes(bytes))
    }

    // 본문을 읽지 않고 검증된 요소 끝으로 이동합니다.
    fn skip(&mut self, element: &Element) -> Result<(), i32> {
        self.file
            .seek(SeekFrom::Start(element.end))
            .map_err(|_| INVALID)?;
        Ok(())
    }

    // 첫 영상 트랙에 선언된 기본 프레임 길이를 찾습니다.
    fn tracks(&mut self, end: u64) -> Result<Option<u64>, i32> {
        while self.file.stream_position().map_err(|_| INVALID)? < end {
            let entry = self.element(end)?;
            if entry.unknown {
                return Err(INVALID);
            }
            if entry.id == 0xae {
                let mut kind = 0;
                let mut duration = None;
                while self.file.stream_position().map_err(|_| INVALID)? < entry.end {
                    let field = self.element(entry.end)?;
                    if field.unknown {
                        return Err(INVALID);
                    }
                    if field.id == 0x83 {
                        kind = self.unsigned(&field)?;
                    }
                    if field.id == 0x23e383 {
                        duration = Some(self.unsigned(&field)?);
                    }
                    self.skip(&field)?;
                }
                if kind == 1 {
                    return match duration {
                        Some(0) => Err(INVALID),
                        other => Ok(other),
                    };
                }
            }
            self.skip(&entry)?;
        }
        Ok(None)
    }
}

// Windows가 잘못 추정하는 MKV 프레임률은 컨테이너의 명시적인 나노초 길이에서 읽습니다.
pub(super) fn frame_rate(path: &[u16]) -> Result<Option<(u32, u32)>, i32> {
    let path = String::from_utf16(&path[..path.len() - 1]).map_err(|_| INVALID)?;
    let mut file = File::open(path).map_err(|_| INVALID)?;
    let length = file.metadata().map_err(|_| INVALID)?.len();
    if length < 4 {
        return Ok(None);
    }
    let mut signature = [0u8; 4];
    file.read_exact(&mut signature).map_err(|_| INVALID)?;
    if signature != [0x1a, 0x45, 0xdf, 0xa3] {
        return Ok(None);
    }
    file.seek(SeekFrom::Start(0)).map_err(|_| INVALID)?;
    let mut reader = Reader {
        file,
        remaining: 65_536,
    };
    let header = reader.element(length)?;
    if header.unknown {
        return Err(INVALID);
    }
    reader.skip(&header)?;
    while reader.file.stream_position().map_err(|_| INVALID)? < length {
        let segment = reader.element(length)?;
        if segment.id == 0x18538067 {
            while reader.file.stream_position().map_err(|_| INVALID)? < segment.end {
                let child = reader.element(segment.end)?;
                if child.id == 0x1654ae6b {
                    if child.unknown {
                        return Err(INVALID);
                    }
                    return reader.tracks(child.end)?.map(ratio).transpose();
                }
                if child.unknown {
                    return Ok(None);
                }
                reader.skip(&child)?;
            }
            return Ok(None);
        }
        if segment.unknown {
            return Err(INVALID);
        }
        reader.skip(&segment)?;
    }
    Ok(None)
}

// 나노초 프레임 길이를 약분하여 정밀한 정수 프레임률로 바꿉니다.
fn ratio(duration: u64) -> Result<(u32, u32), i32> {
    let (mut a, mut b) = (1_000_000_000u64, duration);
    while b != 0 {
        (a, b) = (b, a % b);
    }
    Ok((
        (1_000_000_000 / a).try_into().map_err(|_| INVALID)?,
        (duration / a).try_into().map_err(|_| INVALID)?,
    ))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    // 초당 30·60·분수 프레임률의 나노초 값을 정밀하게 유지합니다.
    #[test]
    fn rates_keep_container_precision() {
        assert_eq!(ratio(33_333_333).unwrap(), (1_000_000_000, 33_333_333));
        assert_eq!(ratio(16_666_666).unwrap(), (500_000_000, 8_333_333));
        assert_eq!(ratio(40_000_000).unwrap(), (25, 1));
    }

    // 8바이트 길이 표시는 마커 비트를 제외하고 실제 길이만 해석합니다.
    #[test]
    fn eight_byte_size_keeps_marker_out() {
        let path =
            std::env::temp_dir().join(format!("ezshot-ebml-eight-{}.test", std::process::id()));
        let bytes = [0xec, 0x01, 0, 0, 0, 0, 0, 0, 1, 0];
        std::fs::write(&path, bytes).unwrap();
        let mut reader = Reader {
            file: File::open(&path).unwrap(),
            remaining: 4,
        };
        let element = reader.element(bytes.len() as u64).unwrap();
        assert_eq!(
            (element.id, element.start, element.end, element.unknown),
            (0xec, 9, 10, false)
        );
        drop(reader);
        std::fs::remove_file(path).unwrap();
    }
    // 손상된 크기 필드는 거대 할당이나 파일 범위 밖 탐색 없이 거절합니다.
    #[test]
    fn oversized_element_is_rejected() {
        let path = std::env::temp_dir().join(format!("ezshot-ebml-{}.test", std::process::id()));
        let mut file = File::create(&path).unwrap();
        file.write_all(&[
            0x1a, 0x45, 0xdf, 0xa3, 0x01, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xfe,
        ])
        .unwrap();
        drop(file);
        let mut utf16: Vec<u16> = path.to_str().unwrap().encode_utf16().collect();
        utf16.push(0);
        let result = frame_rate(&utf16);
        std::fs::remove_file(path).unwrap();
        assert_eq!(result, Err(INVALID));
    }
}
