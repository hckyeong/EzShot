use crate::{
    ALLOCATION, INVALID, boundary,
    decimal::{DIVIDE_BY_ZERO, Decimal, OVERFLOW},
    placement_group::{aligned, slice},
    timeline_time::{self, Clip},
};
use std::{
    cmp::Ordering,
    collections::{HashMap, HashSet},
};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Settings {
    pub speed: f64,
    pub numerator: i32,
    pub denominator: i32,
}
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Item {
    pub id: [u8; 16],
    pub track: [u8; 16],
    pub time: Clip,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Split {
    pub left: Clip,
    pub right: Clip,
    pub split: u32,
    pub reserved: u32,
}

// 분할 전후 시간 값을 계산하고 선택하지 않은 조각의 반올림 간격을 유지합니다.
fn split(
    items: &[Item],
    selected: &[[u8; 16]],
    settings: Settings,
    target: i64,
    single: bool,
) -> Result<Vec<Split>, i32> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(items.len())
        .map_err(|_| ALLOCATION)?;
    result.extend(items.iter().map(|item| Split {
        left: item.time,
        right: item.time,
        split: 0,
        reserved: 0,
    }));
    let mut ids = HashSet::new();
    ids.try_reserve(selected.len()).map_err(|_| ALLOCATION)?;
    ids.extend(selected.iter().copied());
    if single {
        let id = selected.first().ok_or(INVALID)?;
        let index = items
            .iter()
            .position(|item| item.id == *id)
            .ok_or(INVALID)?;
        let item = items[index];
        let clip = item.time;
        let base_offset = i128::from(target) - i128::from(clip.start);
        if base_offset <= 0 || base_offset >= i128::from(timeline_time::base_duration(clip)?) {
            return Ok(result);
        }
        let offset = number(base_offset)?
            .mul(Decimal::from_f64(clip.speed)?)?
            .round()?
            .to_i64()?;
        let length = clip
            .source_out
            .checked_sub(clip.source_in)
            .ok_or(OVERFLOW)?;
        if offset <= 0
            || offset >= length
            || !has_frame(
                offset,
                settings,
                timeline_time::effective(clip, settings.speed)?,
            )?
            || !has_frame(
                length - offset,
                settings,
                timeline_time::effective(clip, settings.speed)?,
            )?
        {
            return Ok(result);
        }
        let left = Clip {
            source_out: clip.source_in.checked_add(offset).ok_or(OVERFLOW)?,
            ..clip
        };
        let right = Clip {
            source_in: left.source_out,
            start: clip
                .start
                .checked_add(timeline_time::base_duration(left)?)
                .ok_or(OVERFLOW)?,
            ..clip
        };
        result[index] = Split {
            left,
            right,
            split: 1,
            reserved: 0,
        };
        let old_end = i128::from(clip.start) + i128::from(timeline_time::base_duration(clip)?);
        let delta =
            i128::from(right.start) + i128::from(timeline_time::base_duration(right)?) - old_end;
        if delta != 0 {
            for (i, other) in items.iter().enumerate() {
                if other.track == item.track && i128::from(other.time.start) >= old_end {
                    let ticks = i128::from(other.time.start) + delta;
                    if ticks > i128::from(i64::MAX) {
                        return Err(37);
                    }
                    result[i].left.start = i64::try_from(ticks).map_err(|_| OVERFLOW)?;
                }
            }
        }
        return Ok(result);
    }
    for group in groups(items)? {
        let mut shift = 0i128;
        for index in group {
            let item = items[index];
            let clip = item.time;
            let moved = Clip {
                start: selection_time(i128::from(clip.start) + shift)?,
                ..clip
            };
            let base_offset = i128::from(target) - i128::from(clip.start);
            let length = clip
                .source_out
                .checked_sub(clip.source_in)
                .ok_or(OVERFLOW)?;
            result[index].left = moved;
            if !ids.contains(&item.id)
                || base_offset <= 0
                || base_offset >= i128::from(timeline_time::base_duration(clip)?)
            {
                continue;
            }
            let calculate = || {
                number(base_offset)?
                    .mul(Decimal::from_f64(clip.speed)?)?
                    .round()?
                    .to_i64()
            };
            let offset = calculate().map_err(|error| if error == OVERFLOW { 38 } else { error })?;
            let speed = timeline_time::effective(clip, settings.speed)?;
            if offset <= 0
                || offset >= length
                || !has_frame(offset, settings, speed)?
                || !has_frame(length - offset, settings, speed)?
            {
                continue;
            }
            let left = Clip {
                source_out: clip.source_in.checked_add(offset).ok_or(OVERFLOW)?,
                ..moved
            };
            let left_duration = timeline_time::base_duration(left)?;
            let right = Clip {
                source_in: left.source_out,
                start: selection_time(i128::from(moved.start) + i128::from(left_duration))?,
                ..moved
            };
            result[index] = Split {
                left,
                right,
                split: 1,
                reserved: 0,
            };
            shift += i128::from(left_duration) + i128::from(timeline_time::base_duration(right)?)
                - i128::from(timeline_time::base_duration(clip)?);
        }
    }
    Ok(result)
}

// 트림 범위·최소 프레임을 확인하고 원본 시작 변경분을 절대 시각에 적용합니다.
fn trim(
    clip: Clip,
    settings: Settings,
    source_in: i64,
    source_out: i64,
    duration: i64,
) -> Result<Clip, i32> {
    if source_in < 0
        || source_out > duration
        || source_out <= source_in
        || !has_frame(
            source_out.checked_sub(source_in).ok_or(OVERFLOW)?,
            settings,
            timeline_time::effective(clip, settings.speed)?,
        )?
    {
        return Err(35);
    }
    let start = i128::from(clip.start)
        + i128::from(timeline_time::output(
            number(i128::from(source_in) - i128::from(clip.source_in))?,
            clip.speed,
        )?);
    let start = selection_time(start).map_err(|_| 36)?;
    Ok(Clip {
        start,
        source_in,
        source_out,
        ..clip
    })
}

// 분할 결과를 확정 전에 완성하고 새 식별자 생성은 관리 어댑터에 맡깁니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_split(
    items: *const Item,
    count: usize,
    selected: *const [u8; 16],
    selected_count: usize,
    settings: Settings,
    target: i64,
    single: u32,
    output: *mut Split,
) -> i32 {
    boundary(|| {
        if single > 1 || (count > 0 && !aligned(output)) {
            return Err(INVALID);
        }
        let result = split(
            unsafe { slice(items, count)? },
            unsafe { slice(selected, selected_count)? },
            settings,
            target,
            single != 0,
        )?;
        if count > 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(result.as_ptr(), output, count);
            }
        }
        Ok(())
    })
}

// 단일 클립 트림의 시간 결과만 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_trim(
    clip: Clip,
    settings: Settings,
    source_in: i64,
    source_out: i64,
    duration: i64,
    output: *mut Clip,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = trim(clip, settings, source_in, source_out, duration)?;
        }
        Ok(())
    })
}

// 소수 틱을 만드는 반복 변환을 한 곳에서 처리합니다.
fn number(value: i128) -> Result<Decimal, i32> {
    Decimal::integer(value)
}

// 기존 GUID 비교의 부호 없는 정수 세 구간과 뒤쪽 바이트 순서를 유지합니다.
fn guid_compare(a: &[u8; 16], b: &[u8; 16]) -> Ordering {
    u32::from_le_bytes(a[..4].try_into().unwrap())
        .cmp(&u32::from_le_bytes(b[..4].try_into().unwrap()))
        .then_with(|| {
            u16::from_le_bytes(a[4..6].try_into().unwrap())
                .cmp(&u16::from_le_bytes(b[4..6].try_into().unwrap()))
        })
        .then_with(|| {
            u16::from_le_bytes(a[6..8].try_into().unwrap())
                .cmp(&u16::from_le_bytes(b[6..8].try_into().unwrap()))
        })
        .then_with(|| a[8..].cmp(&b[8..]))
}

// 트랙의 최초 등장 순서와 시작·식별자 순서를 함께 보존합니다.
fn groups(items: &[Item]) -> Result<Vec<Vec<usize>>, i32> {
    let mut positions = HashMap::new();
    positions.try_reserve(items.len()).map_err(|_| ALLOCATION)?;
    let mut groups: Vec<Vec<usize>> = Vec::new();
    for (index, item) in items.iter().enumerate() {
        let group = if let Some(&value) = positions.get(&item.track) {
            value
        } else {
            let value = groups.len();
            groups.try_reserve(1).map_err(|_| ALLOCATION)?;
            groups.push(Vec::new());
            positions.insert(item.track, value);
            value
        };
        groups[group].try_reserve(1).map_err(|_| ALLOCATION)?;
        groups[group].push(index);
    }
    for group in &mut groups {
        group.sort_unstable_by(|&a, &b| {
            items[a]
                .time
                .start
                .cmp(&items[b].time.start)
                .then_with(|| guid_compare(&items[a].id, &items[b].id))
                .then(a.cmp(&b))
        });
    }
    Ok(groups)
}

// 음수 또는 64비트 범위 밖의 편집 결과를 확정 전에 거부합니다.
fn selection_time(value: i128) -> Result<i64, i32> {
    if value < 0 || value > i128::from(i64::MAX) {
        return Err(33);
    }
    Ok(value as i64)
}

// 원본 구간이 출력 한 프레임 이상인지 기존 근사·십진수 순서로 확인합니다.
pub(crate) fn has_frame(ticks: i64, settings: Settings, speed: f64) -> Result<bool, i32> {
    let approximate =
        10_000_000. * f64::from(settings.denominator) / f64::from(settings.numerator) * speed;
    if !approximate.is_finite() || approximate > i64::MAX as f64 {
        return Ok(false);
    }
    if approximate < 1. {
        return Ok(ticks >= 1);
    }
    let minimum = number(10_000_000i128 * i128::from(settings.denominator))?
        .div(number(i128::from(settings.numerator))?)?
        .mul(Decimal::from_f64(speed)?)?
        .floor_i128();
    Ok(i128::from(ticks) >= minimum.max(1))
}

// 기존 접점은 그대로 쓰고 나머지만 전체 배속·프레임 격자로 변환합니다.
pub(crate) fn position(
    clips: &[Clip],
    settings: Settings,
    time: i64,
    quantize: bool,
) -> Result<i64, i32> {
    if time <= 0 {
        return Ok(0);
    }
    if time == i64::MAX {
        return timeline_time::raw_duration(clips);
    }
    for &clip in clips {
        if timeline_time::start(clip, settings.speed)? == time {
            return Ok(clip.start);
        }
        if timeline_time::end(clip, settings.speed)? == time {
            return clip
                .start
                .checked_add(timeline_time::base_duration(clip)?)
                .ok_or(OVERFLOW);
        }
    }
    let calculate = || {
        let speed = Decimal::from_f64(settings.speed)?;
        let scale = number(10_000_000i128 * i128::from(settings.denominator))?.mul(speed)?;
        let ticks = number(i128::from(time))?.mul(speed)?;
        if !quantize {
            return ticks.round()?.to_i64();
        }
        ticks
            .mul(number(i128::from(settings.numerator))?)?
            .div(scale)?
            .round()?
            .mul(scale)?
            .div(number(i128::from(settings.numerator))?)?
            .round()?
            .to_i64()
    };
    calculate().map_err(|error| match error {
        OVERFLOW => 31,
        DIVIDE_BY_ZERO => 32,
        _ => error,
    })
}

// 전체 결과를 별도 배열에서 계산하여 중간 실패가 원본 편집에 영향을 주지 않게 합니다.
fn speeds(
    items: &[Item],
    selected: &[[u8; 16]],
    settings: Settings,
    value: f64,
    kind: u32,
) -> Result<Vec<Clip>, i32> {
    if kind > 2 {
        return Err(INVALID);
    }
    let mut output = Vec::new();
    output
        .try_reserve_exact(items.len())
        .map_err(|_| ALLOCATION)?;
    output.extend(items.iter().map(|item| item.time));
    if kind == 2 {
        let id = selected.first().ok_or(INVALID)?;
        let item = items.iter().find(|item| item.id == *id).ok_or(INVALID)?;
        if item.time.speed == value {
            return Ok(output);
        }
        let changed = Clip {
            speed: value,
            ..item.time
        };
        timeline_time::effective(changed, settings.speed)?;
        let old_duration = timeline_time::base_duration(item.time)?;
        let delta = i128::from(timeline_time::base_duration(changed)?) - i128::from(old_duration);
        let old_end = i128::from(item.time.start) + i128::from(old_duration);
        for (index, other) in items.iter().enumerate() {
            if other.id == *id {
                output[index] = changed;
            } else if other.track == item.track && i128::from(other.time.start) >= old_end {
                output[index].start =
                    selection_time(i128::from(other.time.start) + delta).map_err(|_| 34)?;
            }
        }
        return Ok(output);
    }
    let mut ids = HashSet::new();
    ids.try_reserve(selected.len()).map_err(|_| ALLOCATION)?;
    ids.extend(selected.iter().copied());
    for group in groups(items)? {
        let mut shift = 0i128;
        for index in group {
            let item = items[index];
            let mut changed = item.time;
            if ids.contains(&item.id) {
                changed.speed = if kind == 0 {
                    value
                } else {
                    // TimeSpan.TotalSeconds와 같은 나눗셈 순서로 목표 길이의 배속을 구합니다.
                    let length = item
                        .time
                        .source_out
                        .checked_sub(item.time.source_in)
                        .ok_or(OVERFLOW)?;
                    (length as f64 / 10_000_000.) / value / settings.speed
                };
            }
            timeline_time::effective(changed, settings.speed)?;
            output[index] = Clip {
                start: selection_time(i128::from(item.time.start) + shift)?,
                ..changed
            };
            shift += i128::from(timeline_time::base_duration(changed)?)
                - i128::from(timeline_time::base_duration(item.time)?);
        }
    }
    Ok(output)
}

// 선택 배속과 뒤쪽 이동을 한 번의 네이티브 명령으로 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_speeds(
    items: *const Item,
    count: usize,
    selected: *const [u8; 16],
    selected_count: usize,
    settings: Settings,
    value: f64,
    kind: u32,
    result: *mut Clip,
) -> i32 {
    boundary(|| {
        if count > 0 && !aligned(result) {
            return Err(INVALID);
        }
        let values = speeds(
            unsafe { slice(items, count)? },
            unsafe { slice(selected, selected_count)? },
            settings,
            value,
            kind,
        )?;
        if count > 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(values.as_ptr(), result, count);
            }
        }
        Ok(())
    })
}

// 편집 위치 변환을 한 번 호출하고 원본 포인터를 보관하지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_position(
    clips: *const Clip,
    count: usize,
    settings: Settings,
    time: i64,
    quantize: u32,
    result: *mut i64,
) -> i32 {
    boundary(|| {
        if !aligned(result) || quantize > 1 {
            return Err(INVALID);
        }
        unsafe {
            *result = position(slice(clips, count)?, settings, time, quantize != 0)?;
        }
        Ok(())
    })
}

// 편집 명령 검증에서 쓰는 최소 프레임 판정을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_has_frame(
    ticks: i64,
    settings: Settings,
    speed: f64,
    result: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(result) {
            return Err(INVALID);
        }
        unsafe {
            *result = u32::from(has_frame(ticks, settings, speed)?);
        }
        Ok(())
    })
}
