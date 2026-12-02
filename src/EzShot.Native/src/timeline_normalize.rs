use crate::{
    ALLOCATION, INVALID, boundary,
    decimal::OVERFLOW,
    geometry::Rect,
    placement_group::{aligned, slice},
    timeline_time::{self, Clip},
};
use std::{cmp::Ordering, collections::HashMap};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Entry {
    pub track: [u8; 16],
    pub asset: [u8; 16],
    pub placement: [u8; 16],
    pub time: Clip,
}
#[repr(C)]
pub struct Placement {
    pub id: [u8; 16],
    pub rect: Rect,
    pub crop: [f64; 4],
    pub flags: u32,
    pub reserved: u32,
}
#[repr(C)]
pub struct Input {
    pub entries: *const Entry,
    pub count: usize,
    pub tracks: *const [u8; 16],
    pub track_count: usize,
    pub placements: *const Placement,
    pub placement_count: usize,
    pub speed: f64,
    pub audio: u32,
    pub reserved: u32,
}
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Normalized {
    pub index: usize,
    pub source_out: i64,
}
pub struct Batch(Vec<Normalized>);

// 기존 값 객체의 Double.Equals처럼 NaN끼리도 같은 속성으로 비교합니다.
fn same(a: f64, b: f64) -> bool {
    a == b || (a.is_nan() && b.is_nan())
}

// 사용되는 배치만 기존 Single 탐색의 누락·중복·널 오류 규약으로 조회합니다.
fn placement<'a>(items: &'a [Placement], id: &[u8; 16]) -> Result<&'a Placement, i32> {
    let mut result = None;
    for item in items {
        if item.flags & 4 != 0 {
            return Err(9);
        }
        if item.id != *id {
            continue;
        }
        if result.is_some() {
            return Err(8);
        }
        result = Some(item);
    }
    result.ok_or(8)
}

// 배치 식별자와 비율 유지 편집 옵션을 제외한 픽셀 속성만 비교합니다.
fn same_placement(a: &Placement, b: &Placement) -> Result<bool, i32> {
    if a.reserved != 0 || b.reserved != 0 || a.flags & !7 != 0 || b.flags & !7 != 0 {
        return Err(INVALID);
    }
    Ok(a.flags & 3 == b.flags & 3
        && same(a.rect.x, b.rect.x)
        && same(a.rect.y, b.rect.y)
        && same(a.rect.width, b.rect.width)
        && same(a.rect.height, b.rect.height)
        && (a.flags & 2 == 0 || a.crop.iter().zip(b.crop).all(|(&a, b)| same(a, b))))
}

// 위상·접점·배치·반올림 뒤 끝 시각이 모두 같을 때만 컷을 합칩니다.
fn can_merge(
    left: Entry,
    right: Entry,
    placements: &[Placement],
    speed: f64,
    audio: bool,
) -> Result<bool, i32> {
    if left.track != right.track
        || left.asset != right.asset
        || left.time.source_out != right.time.source_in
        || left.time.speed != right.time.speed
    {
        return Ok(false);
    }
    let boundary = left
        .time
        .start
        .checked_add(timeline_time::base_duration(left.time)?)
        .ok_or(OVERFLOW)?;
    if boundary != right.time.start
        || timeline_time::origin(left.time)?.compare(timeline_time::origin(right.time)?)?
            != Ordering::Equal
    {
        return Ok(false);
    }
    if !audio
        && !same_placement(
            placement(placements, &left.placement)?,
            placement(placements, &right.placement)?,
        )?
    {
        return Ok(false);
    }
    let merged = Clip {
        source_out: right.time.source_out,
        ..left.time
    };
    Ok(timeline_time::end(merged, speed)? == timeline_time::end(right.time, speed)?)
}

// 트랙 순서를 보존하고 겹친 트랙은 원래 순서, 나머지는 안정적인 시간 순서로 정규화합니다.
unsafe fn normalize(input: &Input) -> Result<Batch, i32> {
    if input.audio > 1 || input.reserved != 0 {
        return Err(INVALID);
    }
    let entries = unsafe { slice(input.entries, input.count)? };
    let tracks = unsafe { slice(input.tracks, input.track_count)? };
    let placements = unsafe { slice(input.placements, input.placement_count)? };
    let mut groups: HashMap<[u8; 16], Vec<usize>> = HashMap::new();
    groups.try_reserve(entries.len()).map_err(|_| ALLOCATION)?;
    for (index, entry) in entries.iter().enumerate() {
        let group = groups.entry(entry.track).or_default();
        group.try_reserve(1).map_err(|_| ALLOCATION)?;
        group.push(index);
    }
    let mut result: Vec<Normalized> = Vec::new();
    for track in tracks {
        let Some(indices) = groups.get(track) else {
            continue;
        };
        let mut ordered = Vec::new();
        ordered
            .try_reserve_exact(indices.len())
            .map_err(|_| ALLOCATION)?;
        ordered.extend_from_slice(indices);
        ordered.sort_unstable_by_key(|&index| (entries[index].time.start, index));
        let mut overlaps = false;
        for pair in ordered.windows(2) {
            let first = entries[pair[0]].time;
            if first
                .start
                .checked_add(timeline_time::base_duration(first)?)
                .ok_or(OVERFLOW)?
                > entries[pair[1]].time.start
            {
                overlaps = true;
                break;
            }
        }
        result.try_reserve(ordered.len()).map_err(|_| ALLOCATION)?;
        if overlaps {
            result.extend(indices.iter().map(|&index| Normalized {
                index,
                source_out: entries[index].time.source_out,
            }));
            continue;
        }
        for index in ordered {
            let right = entries[index];
            if let Some(previous) = result.last_mut() {
                let mut left = entries[previous.index];
                left.time.source_out = previous.source_out;
                if can_merge(left, right, placements, input.speed, input.audio != 0)? {
                    previous.source_out = right.time.source_out;
                    continue;
                }
            }
            result.push(Normalized {
                index,
                source_out: right.time.source_out,
            });
        }
    }
    Ok(Batch(result))
}

// 가변 개수의 정규화 결과를 독립 소유 객체로 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_normalize(
    input: *const Input,
    output: *mut *mut Batch,
    count: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(output) || !aligned(count) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let result = unsafe { normalize(&*input)? };
        let pointer =
            unsafe { std::alloc::alloc(std::alloc::Layout::new::<Batch>()) }.cast::<Batch>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            *count = result.0.len();
            pointer.write(result);
            *output = pointer;
        }
        Ok(())
    })
}

// 계산이 끝난 결과를 정확한 크기의 관리 배열로 한 번 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_normalized_copy(
    handle: *const Batch,
    output: *mut Normalized,
    capacity: usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        let result = unsafe { &*handle };
        if capacity < result.0.len() || (!result.0.is_empty() && !aligned(output)) {
            return Err(INVALID);
        }
        if !result.0.is_empty() {
            unsafe {
                std::ptr::copy_nonoverlapping(result.0.as_ptr(), output, result.0.len());
            }
        }
        Ok(())
    })
}

// 정규화 결과의 임시 소유권을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_normalized_destroy(handle: *mut Batch) -> i32 {
    boundary(|| {
        if !handle.is_null() {
            if !aligned(handle) {
                return Err(INVALID);
            }
            unsafe {
                drop(Box::from_raw(handle));
            }
        }
        Ok(())
    })
}
