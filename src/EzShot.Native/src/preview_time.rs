use crate::{INVALID, boundary};

pub(crate) const OVERFLOW: i32 = 6;
const MAX_DECIMAL: u128 = (1u128 << 96) - 1;
const TICKS: u128 = 10_000_000;

#[derive(Clone, Copy)]
struct Decimal {
    coefficient: u128,
    scale: u32,
    negative: bool,
}

impl Decimal {
    // 관리 코드의 96비트 정수 십진수와 같은 범위를 유지합니다.
    fn integer(value: i128) -> Result<Self, i32> {
        let coefficient = value.unsigned_abs();
        if coefficient > MAX_DECIMAL {
            return Err(OVERFLOW);
        }
        Ok(Self {
            coefficient,
            scale: 0,
            negative: value < 0,
        })
    }

    // 양의 정수로 나누며 28자리·96비트 한도에서 짝수 쪽 반올림을 적용합니다.
    fn divide(self, divisor: u128) -> Self {
        let mut quotient = self.coefficient / divisor;
        let mut remainder = self.coefficient % divisor;
        let mut scale = self.scale;
        let mut previous = None;
        while remainder != 0 && scale < 28 {
            let expanded = remainder * 10;
            let next = quotient * 10 + expanded / divisor;
            if next > MAX_DECIMAL {
                break;
            }
            previous = Some((quotient, remainder));
            quotient = next;
            remainder = expanded % divisor;
            scale += 1;
        }
        let rounded = round_even(quotient, remainder, divisor);
        if rounded > MAX_DECIMAL {
            let (last, rest) = previous.expect("십진수 확장 이전 값이 존재해야 합니다.");
            quotient = round_even(last, rest, divisor);
            scale -= 1;
        } else {
            quotient = rounded;
        }
        Self {
            coefficient: quotient,
            scale,
            negative: self.negative,
        }
    }

    // 소수 자리의 중간값을 0에서 먼 쪽으로 반올림합니다.
    fn nearest(self) -> i128 {
        let divisor = 10u128.pow(self.scale);
        let rounded =
            self.coefficient / divisor + u128::from((self.coefficient % divisor) * 2 >= divisor);
        self.signed(rounded)
    }

    // 음수에도 같은 내림·올림 방향을 적용합니다.
    fn integral(self, ceiling: bool) -> i128 {
        let divisor = 10u128.pow(self.scale);
        let extra = !self.coefficient.is_multiple_of(divisor) && self.negative != ceiling;
        self.signed(self.coefficient / divisor + u128::from(extra))
    }

    // 부호와 크기를 분리해 최솟값에서도 중간 오버플로를 피합니다.
    fn signed(self, magnitude: u128) -> i128 {
        if self.negative {
            -(magnitude as i128)
        } else {
            magnitude as i128
        }
    }

    // 큰 정수부는 먼저 비교하고 가까운 경우에만 정확한 소수 차이를 계산합니다.
    fn within_one_tick(self, ticks: i64) -> bool {
        let divisor = 10u128.pow(self.scale);
        let integer = self.signed(self.coefficient / divisor);
        let difference = i128::from(ticks) - integer;
        if difference.abs() > 2 {
            return false;
        }
        let fraction = self.signed(self.coefficient % divisor);
        (difference * divisor as i128 - fraction).unsigned_abs() <= divisor
    }
}

// 십진수 나눗셈의 마지막 자리만 짝수 쪽으로 반올림합니다.
fn round_even(quotient: u128, remainder: u128, divisor: u128) -> u128 {
    quotient
        + u128::from(remainder * 2 > divisor || (remainder * 2 == divisor && quotient & 1 != 0))
}

// 프레임률을 검증한 뒤 기존의 두 단계 십진수 나눗셈 순서를 유지합니다.
fn frame_value(ticks: i64, numerator: i32, denominator: i32) -> Result<Decimal, i32> {
    if numerator <= 0 || denominator <= 0 {
        return Err(INVALID);
    }
    Ok(Decimal::integer(i128::from(ticks) * i128::from(numerator))?
        .divide(denominator as u128)
        .divide(TICKS))
}

// 시각으로 되돌릴 때에도 기존 중간 곱셈의 십진수 오버플로 경계를 유지합니다.
fn time_value(frame: i128, numerator: i32, denominator: i32) -> Result<Decimal, i32> {
    if numerator <= 0 || denominator <= 0 {
        return Err(INVALID);
    }
    let product = frame
        .checked_mul(i128::from(denominator))
        .and_then(|value| value.checked_mul(TICKS as i128))
        .ok_or(OVERFLOW)?;
    Ok(Decimal::integer(product)?.divide(numerator as u128))
}

// 표본·표시·효과 경계·편집 격자의 네 가지 시간 변환을 같은 규칙으로 수행합니다.
pub(crate) fn calculate(
    kind: u32,
    value: i64,
    numerator: i32,
    denominator: i32,
) -> Result<i64, i32> {
    let result = match kind {
        0 => frame_value(value, numerator, denominator)?.nearest(),
        1 => time_value(i128::from(value), numerator, denominator)?.integral(false),
        2 => {
            let frame = frame_value(value, numerator, denominator)?;
            let nearest = frame.nearest();
            if time_value(nearest, numerator, denominator)?.within_one_tick(value) {
                nearest
            } else {
                frame.integral(true)
            }
        }
        3 => {
            let sample = i64::try_from(frame_value(value, numerator, denominator)?.nearest())
                .map_err(|_| OVERFLOW)?;
            time_value(i128::from(sample), numerator, denominator)?.nearest()
        }
        _ => return Err(INVALID),
    };
    i64::try_from(result).map_err(|_| OVERFLOW)
}

// 호출 경계에서는 정수 값만 전달하고 관리 측에 기존 예외 범주를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_time(
    kind: u32,
    value: i64,
    numerator: i32,
    denominator: i32,
    output: *mut i64,
) -> i32 {
    boundary(|| {
        if output.is_null() || !(output as usize).is_multiple_of(align_of::<i64>()) {
            return Err(INVALID);
        }
        let result = calculate(kind, value, numerator, denominator)?;
        unsafe {
            *output = result;
        }
        Ok(())
    })
}
