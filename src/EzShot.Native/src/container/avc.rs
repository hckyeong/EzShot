use super::binary::Cursor;
use super::{Error, Result};

mod colour;
pub use colour::Colour;

pub struct AvcConfiguration {
    pub length_bytes: usize,
    pub parameter_sets: Vec<u8>,
}
impl AvcConfiguration {
    // 컨테이너에 색 태그가 없어도 SPS에 기록된 영상 신호 정보를 읽습니다.
    pub fn colour(&self) -> Result<Option<Colour>> {
        let mut result = None;
        let nal = &self.parameter_sets;
        let mut start = 0;
        let mut seen = false;
        // 초기화 데이터의 네 바이트 시작 코드는 파서가 직접 생성한 경계입니다.
        while start < nal.len() {
            if nal.get(start..start + 4) != Some(&[0, 0, 0, 1]) {
                return Err(Error::Invalid("AVC 초기화 경계가 잘못됐습니다."));
            }
            start += 4;
            let end = nal[start..]
                .windows(4)
                .position(|v| v == [0, 0, 0, 1])
                .map_or(nal.len(), |v| start + v);
            if nal.get(start).is_some_and(|v| v & 31 == 7) {
                let value = colour::parse(&nal[start..end])?;
                if seen && value != result {
                    return Err(Error::Unsupported("서로 다른 SPS 색 설정"));
                }
                result = value;
                seen = true;
            }
            start = end;
        }
        Ok(result)
    }
    // MP4의 AVC 초기화 데이터를 검증하고 디코더에 필요한 SPS·PPS를 시작 코드 형식으로 만듭니다.
    pub fn parse(bytes: &[u8]) -> Result<Self> {
        if bytes.len() > 1024 * 1024 {
            return Err(Error::Limit);
        }
        let mut c = Cursor::new(bytes);
        if c.u8()? != 1 {
            return Err(Error::Unsupported("AVC 구성 버전"));
        }
        c.take(3)?;
        let length_bytes = (c.u8()? & 3) as usize + 1;
        if length_bytes == 3 {
            return Err(Error::Invalid("예약된 AVC 길이 크기입니다."));
        }
        let sequence_count = c.u8()? & 31;
        let mut parameter_sets = Vec::new();
        parameter_sets
            .try_reserve(bytes.len().saturating_add(1024))
            .map_err(|_| Error::Limit)?;
        for _ in 0..sequence_count {
            append_set(&mut c, &mut parameter_sets, 7)?;
        }
        let picture_count = c.u8()?;
        for _ in 0..picture_count {
            append_set(&mut c, &mut parameter_sets, 8)?;
        }
        if sequence_count == 0 || picture_count == 0 {
            return Err(Error::Unsupported("외부 SPS·PPS가 없는 AVC 구성"));
        }
        Ok(Self {
            length_bytes,
            parameter_sets,
        })
    }

    // 길이로 구분된 NAL 단위를 시작 코드로 바꾸며 잘린 패킷은 출력하지 않습니다.
    pub fn annex_b(
        &self,
        packet: &[u8],
        output: &mut Vec<u8>,
        include_headers: bool,
    ) -> Result<()> {
        output.clear();
        if ![1, 2, 4].contains(&self.length_bytes) {
            return Err(Error::Invalid("AVC 길이 크기가 잘못됐습니다."));
        }
        if packet.len() > 64 * 1024 * 1024 || self.parameter_sets.len() > 2 * 1024 * 1024 {
            return Err(Error::Limit);
        }
        let prefix = if include_headers {
            self.parameter_sets.len()
        } else {
            0
        };
        let mut c = Cursor::new(packet);
        let mut total = prefix;
        while !c.rest().is_empty() {
            let count = nal_length(&mut c, self.length_bytes)?;
            if count == 0 {
                return Err(Error::Invalid("빈 AVC 단위입니다."));
            }
            let nal = c.take(count)?;
            if nal[0] & 0x80 != 0 {
                return Err(Error::Invalid("AVC 금지 비트가 설정됐습니다."));
            }
            total = total.checked_add(count + 4).ok_or(Error::Limit)?;
            if total > 128 * 1024 * 1024 {
                return Err(Error::Limit);
            }
        }
        output.try_reserve(total).map_err(|_| Error::Limit)?;
        if include_headers {
            output.extend_from_slice(&self.parameter_sets);
        }
        let mut c = Cursor::new(packet);
        while !c.rest().is_empty() {
            let count = nal_length(&mut c, self.length_bytes)?;
            output.extend_from_slice(&[0, 0, 0, 1]);
            output.extend_from_slice(c.take(count)?);
        }
        Ok(())
    }
}

// 지정된 바이트 수의 NAL 길이를 네트워크 순서로 읽습니다.
fn nal_length(c: &mut Cursor<'_>, bytes: usize) -> Result<usize> {
    let mut length = 0usize;
    for byte in c.take(bytes)? {
        length = (length << 8) | *byte as usize;
    }
    Ok(length)
}

// 초기화 단위의 형식을 확인한 뒤 표준 시작 코드를 붙입니다.
fn append_set(c: &mut Cursor<'_>, output: &mut Vec<u8>, expected: u8) -> Result<()> {
    let length = c.u16()? as usize;
    let bytes = c.take(length)?;
    if bytes.first().is_none_or(|value| value & 0x9f != expected) {
        return Err(Error::Invalid("AVC 초기화 단위가 잘못됐습니다."));
    }
    output.extend_from_slice(&[0, 0, 0, 1]);
    output.extend_from_slice(bytes);
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    // 패킷 경계·예약된 길이와 잘린 초기화 데이터를 거절하고 유효한 단위는 보존합니다.
    #[test]
    fn avc_lengths_and_parameter_sets() {
        let config =
            AvcConfiguration::parse(&[1, 66, 0, 30, 255, 225, 0, 2, 0x67, 0x42, 1, 0, 2, 0x68, 0])
                .unwrap();
        let mut out = vec![9; 100];
        config
            .annex_b(&[0, 0, 0, 2, 0x65, 0x88], &mut out, true)
            .unwrap();
        assert_eq!(
            out,
            [
                0, 0, 0, 1, 0x67, 0x42, 0, 0, 0, 1, 0x68, 0, 0, 0, 0, 1, 0x65, 0x88
            ]
        );
        assert!(
            config
                .annex_b(&[0, 0, 0, 8, 0x65], &mut out, false)
                .is_err()
        );
        assert!(out.is_empty());
        assert!(AvcConfiguration::parse(&[1, 66, 0, 30, 254, 0, 0]).is_err());
        assert!(AvcConfiguration::parse(&[1, 66, 0, 30, 255, 225, 0, 20]).is_err());
    }
}
