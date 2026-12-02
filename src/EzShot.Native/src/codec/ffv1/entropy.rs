use crate::container::{Error, Result};

// RFC 9043의 기본 확률 상태 전이 값이며 실행 시 외부 코덱을 호출하지 않습니다.
pub(super) const DEFAULT_TRANSITION: [u8; 256] = [
    0, 0, 0, 0, 0, 0, 0, 0, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37,
    37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 56, 57, 58, 59,
    60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75, 75, 76, 77, 78, 79, 80, 81, 82,
    83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 94, 95, 96, 97, 98, 99, 100, 101, 102, 103,
    104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 114, 115, 116, 117, 118, 119, 120, 121,
    122, 123, 124, 125, 126, 127, 128, 129, 130, 131, 132, 133, 133, 134, 135, 136, 137, 138, 139,
    140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 150, 151, 152, 152, 153, 154, 155, 156, 157,
    158, 159, 160, 161, 162, 163, 164, 165, 166, 167, 168, 169, 170, 171, 171, 172, 173, 174, 175,
    176, 177, 178, 179, 180, 181, 182, 183, 184, 185, 186, 187, 188, 189, 190, 190, 191, 192, 194,
    194, 195, 196, 197, 198, 199, 200, 201, 202, 202, 204, 205, 206, 207, 208, 209, 209, 210, 211,
    212, 213, 215, 215, 216, 217, 218, 219, 220, 220, 222, 223, 224, 225, 226, 227, 227, 229, 229,
    230, 231, 232, 234, 234, 235, 236, 237, 238, 239, 240, 241, 242, 243, 244, 245, 246, 247, 248,
    248, 0, 0, 0, 0, 0, 0, 0,
];

pub(super) struct Range<'a> {
    data: &'a [u8],
    position: usize,
    low: u32,
    range: u32,
    padding: usize,
    transitions: [u8; 256],
}
impl<'a> Range<'a> {
    // 각 독립 범위 부호 구간의 초기 16비트와 확률표를 준비합니다.
    pub fn new(data: &'a [u8]) -> Result<Self> {
        if data.len() < 2 || data.len() > 256 * 1024 * 1024 {
            return Err(Error::Invalid("FFV1 범위 부호 길이"));
        }
        let low = u16::from_be_bytes([data[0], data[1]]) as u32;
        if low >= 0xff00 {
            return Err(Error::Invalid("FFV1 범위 부호 초기값"));
        }
        Ok(Self {
            data,
            position: 2,
            low,
            range: 0xff00,
            padding: 0,
            transitions: DEFAULT_TRANSITION,
        })
    }

    // 매개변수 해석을 마친 뒤 픽셀·슬라이스에 사용할 전이표를 적용합니다.
    pub fn set_transitions(&mut self, values: &[u8; 256]) {
        self.transitions = *values;
    }

    // 골롬 부호로 전환할 때 마지막 미리 읽은 바이트부터 시작합니다.
    pub fn golomb_bytes(&self, trailer: usize) -> Result<&'a [u8]> {
        let end = self
            .data
            .len()
            .checked_sub(trailer)
            .ok_or(Error::Invalid("FFV1 골롬 꼬리 크기"))?;
        self.data
            .get(self.position - 1..end)
            .ok_or(Error::Invalid("FFV1 골롬 시작 위치"))
    }
    // 분할 영역의 종료 기호를 소비하고 뒤의 길이·CRC 공간과 정확히 맞는지 확인합니다.
    pub fn finish_slice(&mut self, crc: bool) -> Result<()> {
        self.bit(&mut 129)?;
        if self.padding != 0 || self.position + 2 + 5 * usize::from(crc) != self.data.len() {
            return Err(Error::Invalid("FFV1 분할 영역 종료 위치"));
        }
        Ok(())
    }

    // 확률에 따라 구간을 나누고 바이트 경계를 넘을 때만 원본을 추가로 읽습니다.
    pub fn bit(&mut self, state: &mut u8) -> Result<bool> {
        if *state == 0 || self.range < 256 {
            return Err(Error::Invalid("FFV1 범위 확률 상태"));
        }
        let one = (self.range * *state as u32) >> 8;
        let zero = self.range - one;
        let value = self.low >= zero;
        if value {
            self.low -= zero;
            self.range = one;
            *state = self.transitions[*state as usize];
        } else {
            self.range = zero;
            *state = 0u8.wrapping_sub(self.transitions[256 - *state as usize]);
        }
        if self.range < 256 {
            self.range <<= 8;
            self.low <<= 8;
            if let Some(byte) = self.data.get(self.position) {
                self.low += *byte as u32;
                self.position += 1;
            } else {
                self.padding += 1;
                if self.padding > 2 {
                    return Err(Error::Invalid("FFV1 범위 부호 끝"));
                }
            }
        }
        Ok(value)
    }

    // 영·지수·가수·부호를 각각의 32개 문맥으로 읽으며 과도한 지수는 거절합니다.
    pub fn symbol(&mut self, states: &mut [u8; 32], signed: bool) -> Result<i32> {
        if self.bit(&mut states[0])? {
            return Ok(0);
        }
        let mut exponent = 0usize;
        while self.bit(&mut states[1 + exponent.min(9)])? {
            exponent += 1;
            if exponent > 31 {
                return Err(Error::Invalid("FFV1 기호 지수"));
            }
        }
        let mut value = 1i64;
        for i in (0..exponent).rev() {
            value = value * 2 + i64::from(self.bit(&mut states[22 + i.min(9)])?);
        }
        if signed && self.bit(&mut states[11 + exponent.min(10)])? {
            value = -value;
        }
        i32::try_from(value).map_err(|_| Error::Invalid("FFV1 기호 범위"))
    }
}

pub(super) struct Bits<'a> {
    data: &'a [u8],
    position: usize,
}
impl<'a> Bits<'a> {
    // 버전 3의 바이트 정렬용 영 비트만 허용하고 영역 꼬리를 픽셀로 읽지 않게 합니다.
    pub fn finish(&mut self) -> Result<()> {
        let padding = (8 - self.position % 8) % 8;
        if self.read(padding as u32)? != 0 || self.position != self.data.len() * 8 {
            return Err(Error::Invalid("FFV1 골롬 종료 위치"));
        }
        Ok(())
    }
    // 골롬·반복 길이 부호의 경계 검사 가능한 비트 읽기를 준비합니다.
    pub fn new(data: &'a [u8]) -> Self {
        Self { data, position: 0 }
    }
    // 상위 비트부터 정해진 수만 읽으며 잘린 패킷을 명시적으로 거절합니다.
    pub fn read(&mut self, count: u32) -> Result<u32> {
        if count > 31
            || self
                .position
                .checked_add(count as usize)
                .is_none_or(|n| n > self.data.len() * 8)
        {
            return Err(Error::Invalid("FFV1 비트 범위"));
        }
        let mut value = 0;
        for _ in 0..count {
            value = (value << 1)
                | ((self.data[self.position / 8] >> (7 - self.position % 8)) & 1) as u32;
            self.position += 1;
        }
        Ok(value)
    }
    // 12비트 접두부의 이스케이프를 포함한 부호 있는 골롬 값을 읽습니다.
    pub fn signed(&mut self, k: u32, bits: u32) -> Result<i32> {
        let mut value = None;
        for prefix in 0..12 {
            if self.read(1)? != 0 {
                value = Some((prefix << k) + self.read(k)?);
                break;
            }
        }
        let value = match value {
            Some(value) => value,
            None => self.read(bits)? + 11,
        };
        Ok(if value & 1 == 0 {
            (value >> 1) as i32
        } else {
            -((value >> 1) as i32) - 1
        })
    }
}

#[derive(Clone)]
pub(super) struct Rice {
    count: i32,
    error: i32,
    drift: i32,
    bias: i32,
}
impl Default for Rice {
    // 키프레임에서 모든 골롬 문맥의 초기 평균·편향 상태를 복원합니다.
    fn default() -> Self {
        Self {
            count: 1,
            error: 4,
            drift: 0,
            bias: 0,
        }
    }
}
impl Rice {
    // 문맥별 잔차 평균과 편향을 갱신하며 원본 비트 수의 부호 있는 차이를 복원합니다.
    pub fn sample(&mut self, input: &mut Bits<'_>, bits: u32) -> Result<i32> {
        let mut scale = self.count;
        let mut k = 0;
        while scale < self.error && k < bits {
            scale *= 2;
            k += 1;
        }
        let mut value = input.signed(k, bits)?;
        if 2 * self.drift < -self.count {
            value = -1 - value;
        }
        let mask = (1 << bits) - 1;
        let unsigned = (value + self.bias) & mask;
        let result = if unsigned & (1 << (bits - 1)) != 0 {
            unsigned - (1 << bits)
        } else {
            unsigned
        };
        self.error += value.abs();
        self.drift += value;
        if self.count == 128 {
            self.count >>= 1;
            self.error >>= 1;
            self.drift >>= 1;
        }
        self.count += 1;
        if self.drift <= -self.count {
            self.bias = (self.bias - 1).max(-128);
            self.drift = (self.drift + self.count).max(-self.count + 1);
        } else if self.drift > 0 {
            self.bias = (self.bias + 1).min(127);
            self.drift = (self.drift - self.count).min(0);
        }
        Ok(result)
    }
}
