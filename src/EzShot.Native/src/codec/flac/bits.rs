use crate::container::{Error, Result};
use std::sync::atomic::{AtomicBool, Ordering};

pub(super) struct Bits<'a> {
    data: &'a [u8],
    cancel: &'a AtomicBool,
    position: usize,
}
impl<'a> Bits<'a> {
    // 한정된 프레임 입력 안에서만 비트를 읽고 입력 포인터를 보관하지 않습니다.
    pub fn new(data: &'a [u8], cancel: &'a AtomicBool) -> Self {
        Self {
            data,
            cancel,
            position: 0,
        }
    }
    // 호출자가 다음 압축 프레임을 찾을 수 있도록 실제 소비 길이를 반환합니다.
    pub fn bytes(&self) -> usize {
        self.position / 8
    }
    // 입력 부족과 손상·자원 상한을 구분하여 파일 계층이 필요한 바이트만 추가합니다.
    #[inline(always)]
    fn peek(&self) -> Result<(u64, u32)> {
        let index = self.position / 8;
        if index >= 16 * 1024 * 1024 {
            return Err(Error::Limit);
        }
        let data = self.data.get(index..).ok_or_else(incomplete)?;
        if data.is_empty() {
            return Err(incomplete());
        }
        let count = data.len().min(8);
        let word = if count == 8 {
            u64::from_be_bytes(data[..8].try_into().map_err(|_| incomplete())?)
        } else {
            let mut bytes = [0; 8];
            bytes[..count].copy_from_slice(&data[..count]);
            u64::from_be_bytes(bytes)
        };
        let offset = (self.position % 8) as u32;
        Ok((word << offset, count as u32 * 8 - offset))
    }
    // 최대 36비트 필드를 64비트 창으로 읽습니다.
    #[inline(always)]
    pub fn unsigned(&mut self, mut count: u32) -> Result<u64> {
        if count > 36 {
            return Err(Error::Invalid("FLAC 비트 필드 길이"));
        }
        let mut value = 0;
        while count > 0 {
            let (word, available) = self.peek()?;
            let take = count.min(available);
            value = (value << take) | (word >> (64 - take));
            self.position += take as usize;
            count -= take;
        }
        Ok(value)
    }
    // 고정 폭 표본·계수의 2의 보수 부호를 확장합니다.
    #[inline(always)]
    pub fn signed(&mut self, count: u32) -> Result<i64> {
        if count == 0 {
            return Ok(0);
        }
        let value = self.unsigned(count)?;
        Ok(((value << (64 - count)) as i64) >> (64 - count))
    }
    // 긴 단항 코드를 64비트 단위로 세며 취소와 유효 범위를 검증합니다.
    #[inline(always)]
    pub fn unary(&mut self, limit: u64) -> Result<u64> {
        let mut count = 0u64;
        let mut checked = 0u64;
        loop {
            if count - checked >= 32768 {
                if self.cancel.load(Ordering::Relaxed) {
                    return Err(Error::Cancelled);
                }
                checked = count;
            }
            let (word, available) = self.peek()?;
            let zeros = word.leading_zeros().min(available);
            count += u64::from(zeros);
            if count > limit {
                return Err(Error::Invalid("FLAC 단항 코드 범위"));
            }
            self.position += zeros as usize;
            if zeros < available {
                self.position += 1;
                return Ok(count);
            }
        }
    }
    // 대부분의 Rice 표본은 한 64비트 창에서 단항·나머지를 함께 해독합니다.
    #[inline(always)]
    pub fn rice(&mut self, parameter: u32) -> Result<i64> {
        let (word, available) = self.peek()?;
        let zeros = word.leading_zeros();
        let width = zeros + 1 + parameter;
        let folded = if width <= available {
            self.position += width as usize;
            (u64::from(zeros) << parameter) | ((word >> (64 - width)) & ((1u64 << parameter) - 1))
        } else {
            (self.unary(u64::from(u32::MAX) >> parameter)? << parameter)
                | self.unsigned(parameter)?
        };
        if folded >= u64::from(u32::MAX) {
            return Err(Error::Invalid("FLAC 잔차 값 범위"));
        }
        Ok(((folded >> 1) as i64) ^ -((folded & 1) as i64))
    }
    // 헤더 범위에만 8비트 검사합을 적용합니다.
    pub fn crc8(&self) -> u8 {
        let mut value = 0;
        for &byte in &self.data[..self.bytes()] {
            value = CRC8[(value ^ byte) as usize];
        }
        value
    }
    // 완성 프레임의 본문을 한 번 순회하여 16비트 검사합을 계산합니다.
    pub fn crc16(&self) -> Result<u16> {
        let mut value = 0;
        let (chunks, tail) = self.data[..self.bytes()].as_chunks::<8>();
        for (index, bytes) in chunks.iter().enumerate() {
            if index.is_multiple_of(512) && self.cancel.load(Ordering::Relaxed) {
                return Err(Error::Cancelled);
            }
            value = CRC16_BLOCK[7][(bytes[0] ^ (value >> 8) as u8) as usize]
                ^ CRC16_BLOCK[6][(bytes[1] ^ value as u8) as usize]
                ^ CRC16_BLOCK[5][bytes[2] as usize]
                ^ CRC16_BLOCK[4][bytes[3] as usize]
                ^ CRC16_BLOCK[3][bytes[4] as usize]
                ^ CRC16_BLOCK[2][bytes[5] as usize]
                ^ CRC16_BLOCK[1][bytes[6] as usize]
                ^ CRC16_BLOCK[0][bytes[7] as usize];
        }
        for &byte in tail {
            value = (value << 8) ^ CRC16[((value >> 8) as u8 ^ byte) as usize];
        }
        Ok(value)
    }
    // 프레임 끝의 정렬 비트가 0인지 검사합니다.
    pub fn align(&mut self) -> Result<()> {
        if self.unsigned(((8 - self.position % 8) % 8) as u32)? != 0 {
            return Err(Error::Invalid("FLAC 정렬 패딩"));
        }
        Ok(())
    }
}
// 더 많은 입력으로 해결 가능한 프레임 잘림을 별도 입출력 상태로 전달합니다.
fn incomplete() -> Error {
    Error::Io(std::io::Error::from(std::io::ErrorKind::UnexpectedEof))
}

// 고정 다항식의 바이트별 검사합 표를 컴파일 시 생성합니다.
const fn crc8_table() -> [u8; 256] {
    let mut table = [0u8; 256];
    let mut i = 0;
    while i < 256 {
        let mut value = i as u8;
        let mut bit = 0;
        while bit < 8 {
            value = (value << 1) ^ if value & 128 != 0 { 7 } else { 0 };
            bit += 1;
        }
        table[i] = value;
        i += 1;
    }
    table
}
// 프레임 전체에 사용하는 16비트 검사합 표를 컴파일 시 생성합니다.
const fn crc16_table() -> [u16; 256] {
    let mut table = [0u16; 256];
    let mut i = 0;
    while i < 256 {
        let mut value = (i as u16) << 8;
        let mut bit = 0;
        while bit < 8 {
            value = (value << 1) ^ if value & 32768 != 0 { 0x8005 } else { 0 };
            bit += 1;
        }
        table[i] = value;
        i += 1;
    }
    table
}
const CRC8: [u8; 256] = crc8_table();
const CRC16: [u16; 256] = crc16_table();

// 여덟 바이트 묶음의 나머지를 미리 계산해 검사합의 직렬 의존성을 줄입니다.
const fn block_table() -> [[u16; 256]; 8] {
    let mut table = [[0; 256]; 8];
    table[0] = CRC16;
    let mut row = 1;
    while row < 8 {
        let mut column = 0;
        while column < 256 {
            let value = table[row - 1][column];
            table[row][column] = (value << 8) ^ CRC16[(value >> 8) as usize];
            column += 1;
        }
        row += 1;
    }
    table
}
const CRC16_BLOCK: [[u16; 256]; 8] = block_table();
