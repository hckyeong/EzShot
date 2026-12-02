use crate::{
    INVALID, boundary,
    decimal::{Bits, DIVIDE_BY_ZERO, Decimal, OVERFLOW},
    placement_group::{aligned, slice},
};
use std::cmp::Ordering;

const SPEED: i32 = 20;
const OUTPUT_OVERFLOW: i32 = 21;
const OUTPUT_ZERO: i32 = 22;
const EFFECTIVE_SPEED: i32 = 23;
const SOURCE_OVERFLOW: i32 = 24;
const RANGE: i32 = 25;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Clip {
    pub start: i64,
    pub source_in: i64,
    pub source_out: i64,
    pub speed: f64,
}
#[repr(C)]
#[derive(Default)]
pub struct Value {
    pub ticks: i64,
    pub speed: f64,
    pub origin: Bits,
}

// 기존 출력 시간 API의 범위 오류와 0 나누기 예외를 구분합니다.
fn output_error(error: i32) -> i32 {
    match error {
        OVERFLOW => OUTPUT_OVERFLOW,
        DIVIDE_BY_ZERO => OUTPUT_ZERO,
        _ => error,
    }
}

// 소수 틱을 배속으로 나누고 기존 정수 반올림 순서로 반환합니다.
pub(crate) fn output(ticks: Decimal, speed: f64) -> Result<i64, i32> {
    if !speed.is_finite() || speed <= 0. {
        return Err(SPEED);
    }
    if ticks.is_zero() {
        return Ok(0);
    }
    let calculate = || ticks.div(Decimal::from_f64(speed)?)?.round()?.to_i64();
    calculate().map_err(output_error)
}

// 원본 구간의 뺄셈과 개별 배속 계산 순서를 유지합니다.
pub(crate) fn base_duration(clip: Clip) -> Result<i64, i32> {
    let ticks = clip
        .source_out
        .checked_sub(clip.source_in)
        .ok_or(OVERFLOW)?;
    output(Decimal::integer(i128::from(ticks))?, clip.speed)
}

// 클립의 절대 시작에 전체 배속을 적용합니다.
pub(crate) fn start(clip: Clip, global: f64) -> Result<i64, i32> {
    output(Decimal::integer(i128::from(clip.start))?, global)
}

// 64비트를 넘는 중간 합도 소수에서 계산한 뒤 전체 배속을 적용합니다.
pub(crate) fn end(clip: Clip, global: f64) -> Result<i64, i32> {
    output(
        Decimal::integer(i128::from(clip.start) + i128::from(base_duration(clip)?))?,
        global,
    )
}

// 개별·전체 배속 곱이 유한한 양수인지 확인합니다.
pub(crate) fn effective(clip: Clip, global: f64) -> Result<f64, i32> {
    let speed = clip.speed * global;
    if !clip.speed.is_finite() || clip.speed <= 0. || !speed.is_finite() || speed <= 0. {
        return Err(EFFECTIVE_SPEED);
    }
    Ok(speed)
}

// 원본 위상을 소수 연산으로 계산하여 연속 컷·트림의 캐시 키를 유지합니다.
pub(crate) fn origin(clip: Clip) -> Result<Decimal, i32> {
    Decimal::integer(i128::from(clip.source_in))?
        .sub(Decimal::integer(i128::from(clip.start))?.mul(Decimal::from_f64(clip.speed)?)?)
}

// 경계는 원본 끝점으로 고정하고 중간 시각만 두 배속을 반영해 역변환합니다.
fn source(clip: Clip, global: f64, position: i64) -> Result<i64, i32> {
    effective(clip, global)?;
    if position <= start(clip, global)? {
        return Ok(clip.source_in);
    }
    if position >= end(clip, global)? {
        return Ok(clip.source_out);
    }
    let calculate = || {
        let ticks = Decimal::integer(i128::from(position))?
            .mul(Decimal::from_f64(global)?)?
            .sub(Decimal::integer(i128::from(clip.start))?)?
            .mul(Decimal::from_f64(clip.speed)?)?
            .round()?
            .add(Decimal::integer(i128::from(clip.source_in))?)?;
        if clip.source_in > clip.source_out {
            return Err(RANGE);
        }
        if ticks.compare(Decimal::integer(i128::from(clip.source_in))?)? == Ordering::Less {
            return Ok(clip.source_in);
        }
        if ticks.compare(Decimal::integer(i128::from(clip.source_out))?)? == Ordering::Greater {
            return Ok(clip.source_out);
        }
        ticks.to_i64()
    };
    calculate().map_err(|error| {
        if error == OVERFLOW {
            SOURCE_OVERFLOW
        } else {
            error
        }
    })
}

// 공개 시간 연산 하나를 기존 계산 순서와 예외 범주대로 실행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_time(
    kind: u32,
    clip: Clip,
    global: f64,
    position: i64,
    result: *mut Value,
) -> i32 {
    boundary(|| {
        if !aligned(result) {
            return Err(INVALID);
        }
        let mut value = Value::default();
        match kind {
            0 => value.ticks = start(clip, global)?,
            1 => value.ticks = end(clip, global)?,
            2 => value.ticks = base_duration(clip)?,
            3 => value.ticks = output(Decimal::integer(i128::from(base_duration(clip)?))?, global)?,
            4 => value.ticks = source(clip, global, position)?,
            5 => value.origin = origin(clip)?.bits(),
            6 => value.speed = effective(clip, global)?,
            _ => return Err(INVALID),
        }
        unsafe {
            *result = value;
        }
        Ok(())
    })
}

// 편집 명령이 전달한 96비트 소수 틱에 공통 배속 계산을 적용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_output(ticks: Bits, speed: f64, result: *mut i64) -> i32 {
    boundary(|| {
        if !aligned(result) {
            return Err(INVALID);
        }
        unsafe {
            *result = output(Decimal::from_bits(ticks)?, speed)?;
        }
        Ok(())
    })
}

// 전체 배속 이전 길이를 중간 오버플로 없이 비교하고 마지막에 정수 범위를 검사합니다.
pub(crate) fn raw_duration(clips: &[Clip]) -> Result<i64, i32> {
    let mut maximum = None;
    for &clip in clips {
        let ticks = i128::from(clip.start) + i128::from(base_duration(clip)?);
        maximum = Some(maximum.map_or(ticks, |previous: i128| previous.max(ticks)));
    }
    i64::try_from(maximum.unwrap_or(0)).map_err(|_| OVERFLOW)
}

// 전체 클립·효과의 길이를 한 번의 네이티브 호출로 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_duration(
    clips: *const Clip,
    count: usize,
    ends: *const i64,
    end_count: usize,
    speed: f64,
    raw: u32,
    result: *mut i64,
) -> i32 {
    boundary(|| {
        if !aligned(result) || raw > 1 {
            return Err(INVALID);
        }
        let ticks = raw_duration(unsafe { slice(clips, count)? })?;
        let ticks = if raw != 0 {
            ticks
        } else {
            let duration = output(Decimal::integer(i128::from(ticks))?, speed)?;
            duration.max(
                unsafe { slice(ends, end_count)? }
                    .iter()
                    .copied()
                    .max()
                    .unwrap_or(0),
            )
        };
        unsafe {
            *result = ticks;
        }
        Ok(())
    })
}
