mod bits;
mod predictor;
#[cfg(test)]
mod tests;
use crate::container::{Error, Result};
use bits::Bits;
use std::sync::atomic::{AtomicBool, Ordering};

#[derive(Clone, Copy, Debug)]
pub struct StreamInfo {
    pub minimum_block: usize,
    pub maximum_block: usize,
    pub rate: u32,
    pub channels: usize,
    pub depth: u32,
    pub total: u64,
}
impl StreamInfo {
    // 고정 길이 스트림 정보를 읽고 각 프레임의 자원·형식 검증 기준을 만듭니다.
    pub fn parse(data: &[u8]) -> Result<Self> {
        if data.len() != 34 {
            return Err(Error::Invalid("FLAC 스트림 정보 길이"));
        }
        let packed = u64::from_be_bytes(
            data[10..18]
                .try_into()
                .map_err(|_| Error::Invalid("FLAC 스트림 정보"))?,
        );
        let info = Self {
            minimum_block: u16::from_be_bytes([data[0], data[1]]) as usize,
            maximum_block: u16::from_be_bytes([data[2], data[3]]) as usize,
            rate: (packed >> 44) as u32,
            channels: ((packed >> 41) & 7) as usize + 1,
            depth: ((packed >> 36) & 31) as u32 + 1,
            total: packed & ((1u64 << 36) - 1),
        };
        if info.minimum_block < 16
            || info.maximum_block < info.minimum_block
            || info.rate == 0
            || info.depth < 4
        {
            return Err(Error::Invalid("FLAC 스트림 정보 범위"));
        }
        Ok(info)
    }
}
#[derive(Clone, Copy, Debug)]
pub struct Header {
    pub number: u64,
    pub variable: bool,
    pub frames: usize,
    pub bytes: usize,
    assignment: u32,
}

// 프레임 헤더와 확장 정수·검사합을 읽고 중간 형식 변경을 명시적으로 거절합니다.
fn header(bits: &mut Bits, info: &StreamInfo) -> Result<Header> {
    if bits.unsigned(15)? != 0x7ffc {
        return Err(Error::Invalid("FLAC 동기 표지"));
    }
    let variable = bits.unsigned(1)? != 0;
    let block = bits.unsigned(4)? as u32;
    let rate = bits.unsigned(4)? as u32;
    let assignment = bits.unsigned(4)? as u32;
    let depth = bits.unsigned(3)? as usize;
    if bits.unsigned(1)? != 0 || block == 0 || rate == 15 || assignment > 10 || depth == 3 {
        return Err(Error::Invalid("FLAC 예약된 헤더 값"));
    }
    let first = bits.unsigned(8)? as u8;
    let length = first.leading_ones();
    let mut number = if length == 0 {
        u64::from(first)
    } else {
        if !(2..=7).contains(&length) {
            return Err(Error::Invalid("FLAC 확장 정수 머리"));
        }
        u64::from(first & (0x7f >> length))
    };
    for _ in 1..length {
        let byte = bits.unsigned(8)?;
        if byte & 0xc0 != 0x80 {
            return Err(Error::Invalid("FLAC 확장 정수 꼬리"));
        }
        number = (number << 6) | (byte & 63);
    }
    let minima = [0, 0, 128, 2048, 65536, 2097152, 67108864, 2147483648];
    if number < minima[length as usize] || (!variable && number > i32::MAX as u64) {
        return Err(Error::Invalid("FLAC 표본 번호"));
    }
    let frames = match block {
        1 => 192,
        2..=5 => 576 << (block - 2),
        6 => bits.unsigned(8)? as usize + 1,
        7 => bits.unsigned(16)? as usize + 1,
        _ => 256 << (block - 8),
    };
    let rates = [
        0, 88200, 176400, 192000, 8000, 16000, 22050, 24000, 32000, 44100, 48000, 96000,
    ];
    let rate = match rate {
        0 => info.rate,
        1..=11 => rates[rate as usize],
        12 => bits.unsigned(8)? as u32 * 1000,
        13 => bits.unsigned(16)? as u32,
        14 => bits.unsigned(16)? as u32 * 10,
        _ => unreachable!(),
    };
    let depth = [info.depth, 8, 12, 0, 16, 20, 24, 32][depth];
    if rate != info.rate
        || depth != info.depth
        || (if assignment < 8 {
            assignment as usize + 1
        } else {
            2
        }) != info.channels
    {
        return Err(Error::Invalid("FLAC 프레임 형식 변경"));
    }
    if frames > info.maximum_block {
        return Err(Error::Invalid("FLAC 블록 크기"));
    }
    let expected = bits.crc8();
    if bits.unsigned(8)? != u64::from(expected) {
        return Err(Error::Invalid("FLAC 헤더 검사합"));
    }
    Ok(Header {
        number,
        variable,
        frames,
        bytes: 0,
        assignment,
    })
}

// 컨테이너 탐색에서 표본 본문을 해독하지 않고 검증된 헤더의 표본 수를 얻습니다.
pub fn inspect(input: &[u8], info: &StreamInfo, cancel: &AtomicBool) -> Result<Header> {
    if cancel.load(Ordering::Relaxed) {
        return Err(Error::Cancelled);
    }
    header(&mut Bits::new(input, cancel), info)
}

// 상수·직접 표본·고정/선형 예측을 채널 평면으로 복원하고 검사합을 확인합니다.
pub fn decode(
    input: &[u8],
    info: &StreamInfo,
    output: &mut Vec<i64>,
    cancel: &AtomicBool,
) -> Result<Header> {
    if cancel.load(Ordering::Relaxed) {
        return Err(Error::Cancelled);
    }
    let mut bits = Bits::new(input, cancel);
    let mut header = header(&mut bits, info)?;
    let size = header.frames * info.channels;
    if size > output.len() {
        output
            .try_reserve_exact(size - output.len())
            .map_err(|_| Error::Limit)?;
    }
    output.resize(size, 0);
    for channel in 0..info.channels {
        let side = matches!((header.assignment, channel), (8 | 10, 1) | (9, 0));
        let plane = &mut output[channel * header.frames..(channel + 1) * header.frames];
        subframe(&mut bits, plane, info.depth + u32::from(side), cancel)?;
    }
    bits.align()?;
    let expected = bits.crc16()?;
    if bits.unsigned(16)? != u64::from(expected) {
        return Err(Error::Invalid("FLAC 프레임 검사합"));
    }
    if header.assignment >= 8 {
        let (left, right) = output.split_at_mut(header.frames);
        for (a, b) in left.iter_mut().zip(right) {
            match header.assignment {
                8 => *b = *a - *b,
                9 => *a += *b,
                _ => {
                    let mid = (*a << 1) | (*b & 1);
                    *a = (mid + *b) >> 1;
                    *b = (mid - *b) >> 1;
                }
            }
        }
    }
    let limit = 1i64 << (info.depth - 1);
    if output
        .iter()
        .any(|value| *value < -limit || *value >= limit)
    {
        return Err(Error::Invalid("FLAC 복원 표본 범위"));
    }
    header.bytes = bits.bytes();
    Ok(header)
}

// 각 채널의 예측과 잔차를 64비트 정수로 처리해 32비트 원본의 넘침을 막습니다.
fn subframe(bits: &mut Bits, output: &mut [i64], depth: u32, cancel: &AtomicBool) -> Result<()> {
    if bits.unsigned(1)? != 0 {
        return Err(Error::Invalid("FLAC 서브프레임 표지"));
    }
    let kind = bits.unsigned(6)? as usize;
    let wasted = if bits.unsigned(1)? == 0 {
        0
    } else {
        bits.unary(u64::from(depth - 2))? as u32 + 1
    };
    let valid = depth - wasted;
    if kind == 0 {
        output.fill(bits.signed(valid)?);
    } else if kind == 1 {
        for (index, value) in output.iter_mut().enumerate() {
            if index.is_multiple_of(4096) && cancel.load(Ordering::Relaxed) {
                return Err(Error::Cancelled);
            }
            *value = bits.signed(valid)?;
        }
    } else {
        let order = match kind {
            8..=12 => kind - 8,
            32..=63 => kind - 31,
            _ => return Err(Error::Invalid("FLAC 서브프레임 종류")),
        };
        if order >= output.len() {
            return Err(Error::Invalid("FLAC 예측 차수"));
        }
        for value in &mut output[..order] {
            *value = bits.signed(valid)?;
        }
        let mut coefficients = [0i64; 32];
        let shift = if kind >= 32 {
            let precision = bits.unsigned(4)? as u32 + 1;
            if precision == 16 {
                return Err(Error::Invalid("FLAC 예측 계수 정밀도"));
            }
            let shift = bits.signed(5)?;
            if shift < 0 {
                return Err(Error::Invalid("FLAC 음수 예측 시프트"));
            }
            for coefficient in &mut coefficients[..order] {
                *coefficient = bits.signed(precision)?;
            }
            shift as u32
        } else {
            let fixed: &[i64] = match order {
                0 => &[],
                1 => &[1],
                2 => &[2, -1],
                3 => &[3, -3, 1],
                _ => &[4, -6, 4, -1],
            };
            coefficients[..order].copy_from_slice(fixed);
            0
        };
        residual(bits, output, order, cancel)?;
        predictor::restore(output, &coefficients[..order], shift, valid, cancel)?;
    }
    for value in output {
        *value <<= wasted;
    }
    Ok(())
}

// 분할 Rice 잔차와 고정 폭 예외를 읽으며 각 분할의 표본 수를 검증합니다.
fn residual(bits: &mut Bits, output: &mut [i64], order: usize, cancel: &AtomicBool) -> Result<()> {
    let method = bits.unsigned(2)? as u32;
    if method > 1 {
        return Err(Error::Invalid("FLAC 잔차 방식"));
    }
    let width = 4 + method;
    let partitions = 1usize << bits.unsigned(4)?;
    let count = output.len() / partitions;
    // 기존 인코더가 만드는 첫 잔차 분할 0개도 수용하되 음수 표본 수는 거절합니다.
    if !output.len().is_multiple_of(partitions) || count < order {
        return Err(Error::Invalid("FLAC 잔차 분할"));
    }
    for partition in 0..partitions {
        let parameter = bits.unsigned(width)? as u32;
        let escape = parameter == (1 << width) - 1;
        let raw = if escape { bits.unsigned(5)? as u32 } else { 0 };
        let start = partition * count + if partition == 0 { order } else { 0 };
        for (index, value) in output[start..(partition + 1) * count]
            .iter_mut()
            .enumerate()
        {
            if index.is_multiple_of(4096) && cancel.load(Ordering::Relaxed) {
                return Err(Error::Cancelled);
            }
            *value = if escape {
                bits.signed(raw)?
            } else {
                bits.rice(parameter)?
            };
        }
    }
    Ok(())
}
