use crate::container::{Error, Result};

const RATES: [u32; 13] = [
    96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350,
];

#[derive(Clone, Copy, Debug)]
pub(in crate::media::audio) struct Config {
    pub rate: u32,
    pub channels: u32,
    pub frames: u32,
    pub mask: u32,
}
impl Config {
    // AAC AudioSpecificConfig의 실제 프로필·표본률·채널·프레임 길이를 검증합니다.
    pub(in crate::media::audio) fn parse(data: &[u8]) -> Result<Self> {
        if data.len() > 1024 * 1024 {
            return Err(Error::Limit);
        }
        let mut bits = Bits { data, position: 0 };
        if bits.get(5)? != 2 {
            return Err(Error::Unsupported("AAC-LC 이외의 프로필"));
        }
        let rate = bits.rate()?;
        let config = bits.get(4)?;
        if config > 6 {
            return Err(Error::Unsupported("AAC 다중 채널 배치"));
        }
        if bits.get(1)? != 0 {
            return Err(Error::Unsupported("960표본 AAC 프레임"));
        }
        if bits.get(1)? != 0 {
            return Err(Error::Unsupported("다른 코더에 의존하는 AAC"));
        }
        if bits.get(1)? != 0 {
            return Err(Error::Unsupported("확장 GASpecificConfig"));
        }
        let mask = if config == 0 {
            bits.program(rate)?
        } else {
            [0, 4, 3, 7, 0x107, 0x37, 0x3f][config as usize]
        };
        let channels = mask.count_ones();
        if bits.remaining() >= 16 && bits.get(11)? == 0x2b7 {
            if bits.get(5)? != 5 {
                return Err(Error::Unsupported("AAC 확장 오디오 객체"));
            }
            if bits.get(1)? != 0 {
                return Err(Error::Unsupported("SBR·PS 오디오 확장"));
            }
        }
        if !(8000..=48000).contains(&rate) {
            return Err(Error::Unsupported("Windows AAC 변환기 표본률"));
        }
        Ok(Self {
            rate,
            channels,
            frames: 1024,
            mask,
        })
    }
}
struct Bits<'a> {
    data: &'a [u8],
    position: usize,
}
impl Bits<'_> {
    // 명시적 채널 구성의 앞·옆·뒤·저음 배치를 검증하고 Windows 스피커 마스크로 바꿉니다.
    fn program(&mut self, rate: u32) -> Result<u32> {
        self.get(4)?;
        let profile = self.get(2)?;
        let frequency = RATES.get(self.get(4)? as usize).copied();
        if profile != 1 || frequency != Some(rate) {
            return Err(Error::Invalid("AAC 채널 구성의 프로필·표본률 불일치"));
        }
        let groups = [self.get(4)?, self.get(4)?, self.get(4)?];
        let low = self.get(2)?;
        let associated = self.get(3)?;
        let coupled = self.get(4)?;
        if self.get(1)? != 0 {
            self.get(4)?;
        }
        if self.get(1)? != 0 {
            self.get(4)?;
        }
        if self.get(1)? != 0 {
            self.get(3)?;
        }
        let mut used = [0u16; 3];
        let mut mask = 0u32;
        for (group, count) in groups.into_iter().enumerate() {
            let mut channels = 0;
            for _ in 0..count {
                let pair = self.get(1)? as usize;
                let tag = 1u16 << self.get(4)?;
                if used[pair] & tag != 0 {
                    return Err(Error::Invalid("중복 AAC 채널 요소"));
                }
                used[pair] |= tag;
                channels += 1 + pair;
            }
            mask |= match (group, channels) {
                (_, 0) => 0,
                (0, 1) => 4,
                (0, 2) => 3,
                (0, 3) => 7,
                (1, 2) => 0x600,
                (2, 1) => 0x100,
                (2, 2) => 0x30,
                _ => return Err(Error::Unsupported("AAC 채널 구성의 스피커 배치")),
            };
        }
        for _ in 0..low {
            let tag = 1u16 << self.get(4)?;
            if used[2] & tag != 0 {
                return Err(Error::Invalid("중복 AAC 저음 요소"));
            }
            used[2] |= tag;
        }
        if low > 1 || coupled != 0 {
            return Err(Error::Unsupported("복수 저음·결합 AAC 채널"));
        }
        mask |= low * 8;
        for _ in 0..associated {
            self.get(4)?;
        }
        self.get((8 - self.position % 8) % 8)?;
        let comment = self.get(8)?;
        for _ in 0..comment {
            self.get(8)?;
        }
        if !(1..=6).contains(&mask.count_ones()) {
            return Err(Error::Unsupported("Windows AAC 변환기 채널 수"));
        }
        Ok(mask)
    }

    // 남은 비트 수를 반환합니다.
    fn remaining(&self) -> usize {
        self.data.len() * 8 - self.position
    }
    // 초기화 데이터 경계를 넘지 않는 작은 비트 필드를 읽습니다.
    fn get(&mut self, count: usize) -> Result<u32> {
        if count > 24 || count > self.remaining() {
            return Err(Error::Invalid("잘린 AAC 코덱 설정"));
        }
        let mut value = 0;
        for _ in 0..count {
            value = value * 2
                + u32::from((self.data[self.position / 8] >> (7 - self.position % 8)) & 1);
            self.position += 1;
        }
        Ok(value)
    }
    // 표준 주파수 색인과 명시적 24비트 표본률을 해석합니다.
    fn rate(&mut self) -> Result<u32> {
        let index = self.get(4)? as usize;
        let rate = if index == 15 {
            self.get(24)?
        } else {
            *RATES
                .get(index)
                .ok_or(Error::Invalid("예약된 AAC 표본률"))?
        };
        if rate == 0 {
            return Err(Error::Invalid("AAC 표본률 0"));
        }
        Ok(rate)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    // 표준 초기화 값과 잘린 설정·지원하지 않는 프레임 길이를 구분합니다.
    #[test]
    fn aac_lc_configuration_bounds() {
        for (bytes, rate, channels) in [
            (&[0x11, 0x90][..], 48000, 2),
            (&[0x12, 0x10][..], 44100, 2),
            (&[0x11, 0xb0][..], 48000, 6),
        ] {
            let c = Config::parse(bytes).unwrap();
            assert_eq!((c.rate, c.channels, c.frames), (rate, channels, 1024));
        }
        assert!(Config::parse(&[]).is_err());
        assert!(Config::parse(&[0x11]).is_err());
        assert!(matches!(
            Config::parse(&[0x11, 0x94]),
            Err(Error::Unsupported(_))
        ));
        assert!(matches!(
            Config::parse(&[0x2b, 0x92, 0x08]),
            Err(Error::Unsupported(_))
        ));
        assert_eq!(
            Config::parse(&[0x11, 0x90, 0x56, 0xe5, 0]).unwrap().rate,
            48000
        );
    }

    // 명시적인 2.1채널 설정과 잘린 채널·설명 영역을 검사합니다.
    #[test]
    fn aac_program_configuration_bounds() {
        let bytes = [
            0x11, 0x80, 0x04, 0xc4, 0x01, 0x00, 0x20, 0x00, 0x0d, 0x4c, 0x61, 0x76, 0x63, 0x36,
            0x32, 0x2e, 0x32, 0x38, 0x2e, 0x31, 0x30, 0x32, 0x56, 0xe5, 0x00,
        ];
        let config = Config::parse(&bytes).unwrap();
        assert_eq!((config.rate, config.channels, config.mask), (48000, 3, 11));
        for length in 0..22 {
            assert!(Config::parse(&bytes[..length]).is_err());
        }
        let mut changed = bytes;
        changed[3] ^= 0x20;
        assert!(Config::parse(&changed).is_err());
    }
}
