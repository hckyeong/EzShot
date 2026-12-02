use crate::container::{Error, Result};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Colour {
    pub matrix: Option<u32>,
    pub full_range: bool,
}

struct Bits {
    bytes: Vec<u8>,
    position: usize,
}

impl Bits {
    // H.264 방지 바이트를 제거하고 잘린 이스케이프와 과도한 헤더를 거절합니다.
    fn new(nal: &[u8]) -> Result<Self> {
        if nal.len() > 1024 * 1024 || nal.first().is_none_or(|v| v & 0x9f != 7) {
            return Err(Error::Invalid("AVC SPS 형식이 잘못됐습니다."));
        }
        let mut bytes = Vec::new();
        bytes
            .try_reserve_exact(nal.len())
            .map_err(|_| Error::Limit)?;
        let mut zeros = 0;
        for (index, value) in nal[1..].iter().copied().enumerate() {
            if zeros == 2 && value == 3 {
                if nal.get(index + 2).is_none_or(|v| *v > 3) {
                    return Err(Error::Invalid("AVC 방지 바이트가 잘렸습니다."));
                }
                zeros = 0;
                continue;
            }
            bytes.push(value);
            zeros = if value == 0 { zeros + 1 } else { 0 };
        }
        Ok(Self { bytes, position: 0 })
    }

    // 요청 비트 수와 남은 길이를 확인한 후 네트워크 비트 순서로 읽습니다.
    fn read(&mut self, count: usize) -> Result<u32> {
        if count > 32 || self.position + count > self.bytes.len() * 8 {
            return Err(Error::Invalid("AVC SPS가 잘렸습니다."));
        }
        let mut result = 0;
        for bit in self.position..self.position + count {
            result = (result << 1) | u32::from((self.bytes[bit / 8] >> (7 - bit % 8)) & 1);
        }
        self.position += count;
        Ok(result)
    }

    // 하나의 플래그를 읽으며 끝난 입력을 거짓으로 처리하지 않습니다.
    fn flag(&mut self) -> Result<bool> {
        Ok(self.read(1)? != 0)
    }

    // 무제한 접두사 반복 없이 최대 32비트 지수 골롬 부호를 해석합니다.
    fn ue(&mut self) -> Result<u32> {
        let mut zeros = 0;
        while !self.flag()? {
            zeros += 1;
            if zeros > 31 {
                return Err(Error::Limit);
            }
        }
        Ok(((1u32 << zeros) - 1) + self.read(zeros)?)
    }

    // 규격상 상한이 있는 필드를 읽어 반복 횟수와 메모리 사용을 제한합니다.
    fn bounded(&mut self, maximum: u32) -> Result<u32> {
        let value = self.ue()?;
        if value > maximum {
            return Err(Error::Invalid("AVC SPS 값이 범위를 벗어났습니다."));
        }
        Ok(value)
    }

    // 부호 있는 지수 골롬 값을 오버플로 없이 해석합니다.
    fn signed(&mut self) -> Result<i64> {
        let value = self.ue()? as i64;
        Ok(if value & 1 == 0 {
            -(value / 2)
        } else {
            (value + 1) / 2
        })
    }

    // 고급 프로파일의 선택적 스케일 목록을 실제 부호화 길이만큼 읽습니다.
    fn scaling_list(&mut self, count: usize) -> Result<()> {
        let mut last = 8;
        let mut next = 8;
        for _ in 0..count {
            if next != 0 {
                next = (last + self.signed()?).rem_euclid(256);
            }
            if next != 0 {
                last = next;
            }
        }
        Ok(())
    }
}

// SPS의 영상 형상 필드를 건너뛴 뒤 VUI의 색 행렬·전체 범위 신호를 반환합니다.
pub(super) fn parse(nal: &[u8]) -> Result<Option<Colour>> {
    let mut bits = Bits::new(nal)?;
    let profile = bits.read(8)?;
    bits.read(8)?;
    bits.read(8)?;
    bits.bounded(31)?;
    if matches!(
        profile,
        100 | 110 | 122 | 244 | 44 | 83 | 86 | 118 | 128 | 138 | 139 | 134 | 135
    ) {
        let chroma = bits.bounded(3)?;
        if chroma == 3 {
            bits.flag()?;
        }
        bits.bounded(6)?;
        bits.bounded(6)?;
        bits.flag()?;
        if bits.flag()? {
            for i in 0..if chroma == 3 { 12 } else { 8 } {
                if bits.flag()? {
                    bits.scaling_list(if i < 6 { 16 } else { 64 })?;
                }
            }
        }
    }
    bits.bounded(12)?;
    match bits.bounded(2)? {
        0 => {
            bits.bounded(12)?;
        }
        1 => {
            bits.flag()?;
            bits.signed()?;
            bits.signed()?;
            for _ in 0..bits.bounded(255)? {
                bits.signed()?;
            }
        }
        _ => (),
    }
    bits.bounded(65535)?;
    bits.flag()?;
    bits.bounded(2047)?;
    bits.bounded(2047)?;
    if !bits.flag()? {
        bits.flag()?;
    }
    bits.flag()?;
    if bits.flag()? {
        for _ in 0..4 {
            bits.ue()?;
        }
    }
    if !bits.flag()? {
        return Ok(None);
    }
    if bits.flag()? && bits.read(8)? == 255 {
        bits.read(16)?;
        bits.read(16)?;
    }
    if bits.flag()? {
        bits.flag()?;
    }
    if !bits.flag()? {
        return Ok(None);
    }
    bits.read(3)?;
    let full_range = bits.flag()?;
    let matrix = if bits.flag()? {
        bits.read(8)?;
        bits.read(8)?;
        Some(bits.read(8)?)
    } else {
        None
    };
    Ok(Some(Colour { matrix, full_range }))
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Writer(Vec<bool>);
    impl Writer {
        // 합성 SPS의 고정 길이 필드를 씁니다.
        fn put(&mut self, value: u32, count: usize) {
            for shift in (0..count).rev() {
                self.0.push(value & (1 << shift) != 0);
            }
        }
        // 합성 SPS의 비부호 지수 골롬 값을 씁니다.
        fn ue(&mut self, value: u32) {
            let value = value + 1;
            let count = 32 - value.leading_zeros() as usize;
            self.put(0, count - 1);
            self.put(value, count);
        }
        // 바이트 끝을 채우고 실제 NAL 방지 바이트를 넣습니다.
        fn finish(mut self) -> Vec<u8> {
            self.put(1, 1);
            while !self.0.len().is_multiple_of(8) {
                self.put(0, 1);
            }
            let mut result = vec![0x67];
            let mut zeros = 0;
            for byte in self.0.as_chunks::<8>().0 {
                let value = byte.iter().fold(0u8, |v, b| (v << 1) | u8::from(*b));
                if zeros == 2 && value <= 3 {
                    result.push(3);
                    zeros = 0;
                }
                result.push(value);
                zeros = if value == 0 { zeros + 1 } else { 0 };
            }
            result
        }
    }

    // 기본·고급 프로파일과 선택적 색 설명을 가진 SPS를 만듭니다.
    fn fixture(high: bool, colour: Option<Colour>) -> Vec<u8> {
        let mut w = Writer(Vec::new());
        w.put(if high { 100 } else { 66 }, 8);
        w.put(0, 8);
        w.put(31, 8);
        w.ue(0);
        if high {
            w.ue(1);
            w.ue(0);
            w.ue(0);
            w.put(0, 1);
            w.put(0, 1);
        }
        w.ue(0);
        w.ue(0);
        w.ue(0);
        w.ue(1);
        w.put(0, 1);
        w.ue(39);
        w.ue(22);
        w.put(1, 1);
        w.put(1, 1);
        w.put(0, 1);
        w.put(u32::from(colour.is_some()), 1);
        if let Some(colour) = colour {
            w.put(0, 1);
            w.put(0, 1);
            w.put(1, 1);
            w.put(5, 3);
            w.put(u32::from(colour.full_range), 1);
            w.put(u32::from(colour.matrix.is_some()), 1);
            if let Some(matrix) = colour.matrix {
                w.put(1, 8);
                w.put(1, 8);
                w.put(matrix, 8);
            }
        }
        w.finish()
    }

    // VUI 누락·행렬 누락·전체 범위와 두 프로파일의 색 정보를 구분합니다.
    #[test]
    fn sps_colour_and_missing_fields() {
        for high in [false, true] {
            for colour in [
                None,
                Some(Colour {
                    matrix: None,
                    full_range: true,
                }),
                Some(Colour {
                    matrix: Some(1),
                    full_range: false,
                }),
                Some(Colour {
                    matrix: Some(6),
                    full_range: true,
                }),
            ] {
                assert_eq!(parse(&fixture(high, colour)).unwrap(), colour);
            }
        }
    }

    // 잘린 필드·과도한 골롬 접두사·잘못된 방지 바이트는 패닉 없이 거절합니다.
    #[test]
    fn malformed_sps_is_rejected() {
        let valid = fixture(
            true,
            Some(Colour {
                matrix: Some(1),
                full_range: false,
            }),
        );
        for length in 0..valid.len() - 1 {
            assert!(parse(&valid[..length]).is_err());
        }
        assert!(Bits::new(&[0x67, 0, 0, 3]).is_err());
        assert!(Bits::new(&[0x67, 0, 0, 3, 4]).is_err());
        let mut bits = Bits {
            bytes: vec![0; 8],
            position: 0,
        };
        assert!(bits.ue().is_err());
        let mut bits = Bits::new(&[0x67, 0, 0, 3, 1]).unwrap();
        assert_eq!(bits.read(24).unwrap(), 1);
    }
}
