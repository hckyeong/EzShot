use crate::INVALID;
use windows::Win32::{
    Foundation::{DECIMAL, DECIMAL_0, DECIMAL_0_0, DECIMAL_1},
    System::Ole::{
        VarDecAdd, VarDecCmp, VarDecDiv, VarDecFromR8, VarDecMul, VarDecRound, VarDecSub,
        VarI8FromDec,
    },
};

pub(crate) const OVERFLOW: i32 = 6;
pub(crate) const DIVIDE_BY_ZERO: i32 = 7;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Bits {
    pub low: u32,
    pub middle: u32,
    pub high: u32,
    pub flags: u32,
}

#[derive(Clone, Copy)]
pub(crate) struct Decimal(DECIMAL);

// Windows 소수 연산의 범위 오류를 기존 예외 종류에 대응시킵니다.
fn error(value: windows_core::Error) -> i32 {
    match value.code().0 as u32 {
        0x80020012 => DIVIDE_BY_ZERO,
        0x8002000a => OVERFLOW,
        _ => INVALID,
    }
}

impl Decimal {
    // 96비트 정수와 부호로 손실 없는 소수 값을 만듭니다.
    pub(crate) fn integer(value: i128) -> Result<Self, i32> {
        let magnitude = value.unsigned_abs();
        if magnitude >> 96 != 0 {
            return Err(OVERFLOW);
        }
        Ok(Self(DECIMAL {
            wReserved: 0,
            Anonymous1: DECIMAL_0 {
                Anonymous: DECIMAL_0_0 {
                    scale: 0,
                    sign: if value < 0 { 128 } else { 0 },
                },
            },
            Hi32: (magnitude >> 64) as u32,
            Anonymous2: DECIMAL_1 {
                Lo64: magnitude as u64,
            },
        }))
    }
    // 공개 C ABI의 관리 소수 표현을 검증하고 Windows 표현으로 변환합니다.
    pub(crate) fn from_bits(bits: Bits) -> Result<Self, i32> {
        if bits.flags & 0x7f00ffff != 0 || (bits.flags >> 16) & 255 > 28 {
            return Err(INVALID);
        }
        Ok(Self(DECIMAL {
            wReserved: 0,
            Anonymous1: DECIMAL_0 {
                Anonymous: DECIMAL_0_0 {
                    scale: ((bits.flags >> 16) & 255) as u8,
                    sign: (bits.flags >> 24) as u8,
                },
            },
            Hi32: bits.high,
            Anonymous2: DECIMAL_1 {
                Lo64: u64::from(bits.low) | (u64::from(bits.middle) << 32),
            },
        }))
    }
    // 관리 계층의 소수 직렬화에 필요한 숫자·자릿수·부호를 그대로 반환합니다.
    pub(crate) fn bits(self) -> Bits {
        let low = unsafe { self.0.Anonymous2.Lo64 };
        let flags = unsafe { self.0.Anonymous1.Anonymous };
        Bits {
            low: low as u32,
            middle: (low >> 32) as u32,
            high: self.0.Hi32,
            flags: (u32::from(flags.sign) << 24) | (u32::from(flags.scale) << 16),
        }
    }
    // 배속 실수를 기존 .NET 변환과 비교한 Windows 소수 규칙으로 바꿉니다.
    pub(crate) fn from_f64(value: f64) -> Result<Self, i32> {
        unsafe { VarDecFromR8(value) }.map(Self).map_err(error)
    }
    // 기존 소수 덧셈의 정밀도와 범위를 유지합니다.
    pub(crate) fn add(self, right: Self) -> Result<Self, i32> {
        unsafe { VarDecAdd(&self.0, &right.0) }
            .map(Self)
            .map_err(error)
    }
    // 기존 소수 뺄셈의 부호와 자릿수를 유지합니다.
    pub(crate) fn sub(self, right: Self) -> Result<Self, i32> {
        unsafe { VarDecSub(&self.0, &right.0) }
            .map(Self)
            .map_err(error)
    }
    // 기존 소수 곱셈의 반올림과 오버플로를 유지합니다.
    pub(crate) fn mul(self, right: Self) -> Result<Self, i32> {
        unsafe { VarDecMul(&self.0, &right.0) }
            .map(Self)
            .map_err(error)
    }
    // 배속 나눗셈의 소수 자릿수와 0 나누기 규칙을 유지합니다.
    pub(crate) fn div(self, right: Self) -> Result<Self, i32> {
        unsafe { VarDecDiv(&self.0, &right.0) }
            .map(Self)
            .map_err(error)
    }
    // 정수 틱으로 변환하기 전 짝수 쪽 반올림을 적용합니다.
    pub(crate) fn round(self) -> Result<Self, i32> {
        unsafe { VarDecRound(&self.0, 0) }.map(Self).map_err(error)
    }
    // 이미 반올림한 소수의 정수 범위를 확인합니다.
    pub(crate) fn to_i64(self) -> Result<i64, i32> {
        unsafe { VarI8FromDec(&self.0) }.map_err(error)
    }
    // 스케일이 달라도 같은 소수 값인지 숫자 기준으로 비교합니다.
    pub(crate) fn compare(self, right: Self) -> Result<std::cmp::Ordering, i32> {
        match unsafe { VarDecCmp(&self.0, &right.0) }.0 {
            0 => Ok(std::cmp::Ordering::Less),
            1 => Ok(std::cmp::Ordering::Equal),
            2 => Ok(std::cmp::Ordering::Greater),
            _ => Err(INVALID),
        }
    }
    // 부호와 자릿수에 관계없이 0인지 확인합니다.
    pub(crate) fn is_zero(self) -> bool {
        self.0.Hi32 == 0 && unsafe { self.0.Anonymous2.Lo64 } == 0
    }
    // 96비트 유효숫자에서 소수부를 버리고 음수만 아래 정수로 보정합니다.
    pub(crate) fn floor_i128(self) -> i128 {
        let bits = self.bits();
        let magnitude =
            u128::from(bits.low) | (u128::from(bits.middle) << 32) | (u128::from(bits.high) << 64);
        let divisor = 10u128.pow((bits.flags >> 16) & 255);
        let value = (magnitude / divisor) as i128;
        if bits.flags >> 31 != 0 {
            -value - i128::from(!magnitude.is_multiple_of(divisor))
        } else {
            value
        }
    }
}
