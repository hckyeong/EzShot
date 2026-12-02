use crate::{
    ALLOCATION, INVALID, boundary,
    decimal::{Decimal, OVERFLOW},
    placement_group::aligned,
    preview_time,
    timeline_edit::{Item, Settings},
    timeline_selection::{Guid, Range},
    timeline_time::{self, Clip},
};

// 빈 구간 후보의 거리에서 기존 소수 뺄셈 오버플로와 최초 동률 우선순위를 유지합니다.
fn choose(best: &mut Option<(i128, i128)>, candidate: i128, requested: Decimal) -> Result<(), i32> {
    let distance = Decimal::integer(candidate)?
        .sub(requested)?
        .floor_i128()
        .abs();
    if best.is_none_or(|(_, old)| distance < old) {
        *best = Some((candidate, distance));
    }
    Ok(())
}
// 같은 트랙의 빈 구간을 기본 시간축으로 비교하여 요청에 가장 가까운 시작을 고릅니다.
fn insertion(
    items: &[Item],
    track: Guid,
    duration: i64,
    requested: i64,
    speed: f64,
) -> Result<i64, i32> {
    if duration <= 0 {
        return Err(INVALID);
    }
    let requested = Decimal::integer(i128::from(requested.max(0)))?
        .mul(Decimal::from_f64(speed)?)?
        .round()?;
    let mut ordered = Vec::new();
    ordered
        .try_reserve_exact(items.len())
        .map_err(|_| ALLOCATION)?;
    ordered.extend(
        items
            .iter()
            .enumerate()
            .filter(|(_, item)| item.track == track),
    );
    ordered.sort_unstable_by_key(|(index, item)| (item.time.start, *index));
    let mut cursor = 0i128;
    let mut best = None;
    for (_, item) in ordered {
        let start = i128::from(item.time.start);
        if start - cursor >= i128::from(duration) {
            choose(
                &mut best,
                requested
                    .floor_i128()
                    .clamp(cursor, start - i128::from(duration)),
                requested,
            )?;
        }
        cursor = start + i128::from(timeline_time::base_duration(item.time)?);
    }
    let last = cursor.max(requested.floor_i128());
    if Decimal::integer(last)?
        .add(Decimal::integer(i128::from(duration))?)?
        .floor_i128()
        <= i128::from(i64::MAX)
    {
        choose(&mut best, last, requested)?;
    }
    i64::try_from(best.ok_or(80)?.0).map_err(|_| 85)
}
// 삽입의 공개 소수 연산과 정수 변환 오류를 서로 다른 기존 예외로 구분합니다.
fn decimal_range(error: i32) -> i32 {
    if error == OVERFLOW { 86 } else { error }
}
// 삽입과 드롭 미리보기가 같은 빈 구간·배속 변환을 사용하도록 한 경로로 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_insert_start(
    items: Range<Item>,
    track: *const Guid,
    duration: i64,
    requested: i64,
    speed: f64,
    preview: u32,
    output: *mut i64,
) -> i32 {
    boundary(|| {
        if !aligned(track) || !aligned(output) || preview > 1 {
            return Err(INVALID);
        }
        let value = insertion(
            unsafe { items.read()? },
            unsafe { *track },
            duration,
            requested,
            speed,
        )
        .map_err(decimal_range)?;
        let value = if preview == 0 {
            value
        } else {
            Decimal::integer(i128::from(value))?
                .div(Decimal::from_f64(speed).map_err(decimal_range)?)
                .map_err(decimal_range)?
                .round()
                .map_err(decimal_range)?
                .to_i64()
                .map_err(|error| if error == OVERFLOW { 85 } else { error })?
        };
        unsafe {
            *output = value;
        }
        Ok(())
    })
}
// 단일 클립 목표 길이의 무변경 허용 오차와 기존 실수 나눗셈 순서를 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_duration_speed(
    clip: Clip,
    overall: f64,
    seconds: f64,
    output: *mut f64,
    changed: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(changed) {
            return Err(INVALID);
        }
        let duration = timeline_time::output(
            Decimal::integer(i128::from(timeline_time::base_duration(clip)?))?,
            overall,
        )?;
        if ((duration as f64 / 10_000_000.) - seconds).abs() < 0.0000001 {
            unsafe {
                *output = clip.speed;
                *changed = 0;
            }
            return Ok(());
        }
        let speed = clip
            .source_out
            .checked_sub(clip.source_in)
            .ok_or(OVERFLOW)? as f64
            / 10_000_000.
            / seconds
            / overall;
        unsafe {
            *output = speed;
            *changed = 1;
        }
        Ok(())
    })
}
// 효과 편집 시각은 음수 검사 뒤 필요할 때만 출력 프레임에 맞춥니다.
fn effect_position(time: i64, settings: Settings, preserve: u32) -> Result<i64, i32> {
    if preserve > 1 {
        return Err(INVALID);
    }
    if time < 0 {
        return Err(82);
    }
    if preserve != 0 {
        return Ok(time);
    }
    preview_time::calculate(3, time, settings.numerator, settings.denominator)
        .map_err(|e| if e == OVERFLOW { 83 } else { e })
}
// 효과의 격자 시간과 이동 길이를 기존 오류 순서로 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_effect_position(
    time: i64,
    settings: Settings,
    preserve: u32,
    source_start: i64,
    source_end: i64,
    moving: u32,
    start: *mut i64,
    end: *mut i64,
) -> i32 {
    boundary(|| {
        if !aligned(start) || !aligned(end) || moving > 1 {
            return Err(INVALID);
        }
        let value = effect_position(time, settings, preserve)?;
        let finish = if moving == 0 {
            value
        } else {
            let duration = source_end.checked_sub(source_start).ok_or(79)?;
            let result = i128::from(value) + i128::from(duration);
            if result > i128::from(i64::MAX) {
                return Err(84);
            }
            i64::try_from(result).map_err(|_| OVERFLOW)?
        };
        unsafe {
            *start = value;
            *end = finish;
        }
        Ok(())
    })
}
