use crate::{
    ALLOCATION, INVALID, boundary,
    decimal::{Decimal, OVERFLOW},
    placement_group::{aligned, slice},
    timeline_edit::{Settings, has_frame, position},
    timeline_time::{self, Clip},
};
use std::collections::{HashMap, HashSet};

pub(crate) type Guid = [u8; 16];
const TIMESPAN_OVERFLOW: i32 = 79;
#[repr(C)]
pub struct Range<T> {
    pub data: *const T,
    pub length: usize,
}
impl<T> Range<T> {
    // 호출 동안만 고정된 입력의 주소·길이를 검증하여 빌립니다.
    pub(crate) unsafe fn read(&self) -> Result<&[T], i32> {
        unsafe { slice(self.data, self.length) }
    }
}
#[repr(C)]
pub struct Item {
    pub id: Guid,
    pub track: Guid,
    pub placement: Guid,
    pub start: i64,
    pub end: i64,
}
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Movement {
    pub track: Guid,
    pub start: i64,
    pub end: i64,
    pub duplicate: u32,
    pub reserved: u32,
}
#[repr(C)]
pub struct Input {
    pub clips: Range<Item>,
    pub effects: Range<Item>,
    pub tracks: Range<Guid>,
    pub effect_tracks: Range<Guid>,
    pub selected_clips: Range<Guid>,
    pub selected_effects: Range<Guid>,
    pub speed: f64,
    pub delta: i64,
    pub offset: i32,
    pub reserved: u32,
}
struct ResultSet {
    clips: Vec<Movement>,
    effects: Vec<Movement>,
    tracks: Vec<u8>,
    effect_tracks: Vec<u8>,
}

#[repr(C)]
pub struct PasteInput {
    pub clips: Range<Clip>,
    pub effects: Range<Item>,
    pub current: Range<Clip>,
    pub settings: Settings,
    pub source_speed: f64,
    pub time: i64,
}

// 복사 원본·대상의 배속과 접점·반올림을 유지하고 시간 범위 초과를 별도로 구분합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_selection_paste(
    input: *const PasteInput,
    clips: *mut Clip,
    effects: *mut Movement,
) -> i32 {
    boundary(|| {
        if !aligned(input) {
            return Err(INVALID);
        }
        let input = unsafe { &*input };
        if input.time < 0 {
            return Err(78);
        }
        if (input.clips.length > 0 && !aligned(clips))
            || (input.effects.length > 0 && !aligned(effects))
        {
            return Err(INVALID);
        }
        let source = unsafe { input.clips.read()? };
        let shapes = unsafe { input.effects.read()? };
        let current = unsafe { input.current.read()? };
        let mut origin = None;
        for &clip in source {
            let start = timeline_time::start(clip, input.source_speed)?;
            origin = Some(origin.map_or(start, |v: i64| v.min(start)));
        }
        for effect in shapes {
            origin = Some(origin.map_or(effect.start, |v| v.min(effect.start)));
        }
        let origin = origin.ok_or(77)?;
        let mut result = Vec::new();
        result
            .try_reserve_exact(source.len())
            .map_err(|_| ALLOCATION)?;
        for &clip in source {
            let offset = timeline_time::start(clip, input.source_speed)?
                .checked_sub(origin)
                .ok_or(TIMESPAN_OVERFLOW)?;
            let target = input.time.checked_add(offset).ok_or(TIMESPAN_OVERFLOW)?;
            result.push(Clip {
                start: position(current, input.settings, target, false)?,
                speed: clip.speed * input.source_speed / input.settings.speed,
                ..clip
            });
        }
        let mut result_effects = Vec::new();
        result_effects
            .try_reserve_exact(shapes.len())
            .map_err(|_| ALLOCATION)?;
        for effect in shapes {
            let start = input
                .time
                .checked_add(effect.start.checked_sub(origin).ok_or(TIMESPAN_OVERFLOW)?)
                .ok_or(TIMESPAN_OVERFLOW)?;
            let end = input
                .time
                .checked_add(effect.end.checked_sub(origin).ok_or(TIMESPAN_OVERFLOW)?)
                .ok_or(TIMESPAN_OVERFLOW)?;
            result_effects.push(Movement {
                track: effect.track,
                start,
                end,
                duplicate: 0,
                reserved: 0,
            });
        }
        unsafe {
            publish(clips, &result)?;
            publish(effects, &result_effects)?;
        }
        Ok(())
    })
}

#[repr(C)]
pub struct FilterInput {
    pub clips: Range<Item>,
    pub effects: Range<Item>,
    pub tracks: Range<Guid>,
    pub effect_tracks: Range<Guid>,
    pub placements: Range<Guid>,
    pub layers: Range<Guid>,
    pub selected_clips: Range<Guid>,
    pub selected_effects: Range<Guid>,
    pub remove: u32,
    pub reserved: u32,
}

// 선택한 조각 또는 나머지 조각과 실제로 연결된 트랙·배치·레이어만 남깁니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_selection_filter(
    input: *const FilterInput,
    output: *mut u8,
    length: usize,
) -> i32 {
    boundary(|| {
        if !aligned(input) {
            return Err(INVALID);
        }
        let input = unsafe { &*input };
        if input.remove > 1 || input.reserved != 0 {
            return Err(INVALID);
        }
        let clips = unsafe { input.clips.read()? };
        let effects = unsafe { input.effects.read()? };
        let tracks = unsafe { input.tracks.read()? };
        let effect_tracks = unsafe { input.effect_tracks.read()? };
        let placements = unsafe { input.placements.read()? };
        let layers = unsafe { input.layers.read()? };
        let selected = ids(unsafe { input.selected_clips.read()? })?;
        let selected_effects = ids(unsafe { input.selected_effects.read()? })?;
        let sizes = [
            clips.len(),
            effects.len(),
            tracks.len(),
            effect_tracks.len(),
            placements.len(),
            layers.len(),
        ];
        let total = sizes
            .iter()
            .try_fold(0usize, |sum, size| sum.checked_add(*size).ok_or(INVALID))?;
        if length != total {
            return Err(INVALID);
        }
        let mut result = Vec::new();
        result.try_reserve_exact(total).map_err(|_| ALLOCATION)?;
        let mut used_tracks = HashSet::new();
        used_tracks
            .try_reserve(clips.len())
            .map_err(|_| ALLOCATION)?;
        let mut used_effect_tracks = HashSet::new();
        used_effect_tracks
            .try_reserve(effects.len())
            .map_err(|_| ALLOCATION)?;
        let mut used_placements = HashSet::new();
        used_placements
            .try_reserve(clips.len())
            .map_err(|_| ALLOCATION)?;
        for item in clips {
            let keep = selected.contains(&item.id) != (input.remove != 0);
            result.push(u8::from(keep));
            if keep {
                used_tracks.insert(item.track);
                used_placements.insert(item.placement);
            }
        }
        for item in effects {
            let keep = selected_effects.contains(&item.id) != (input.remove != 0);
            result.push(u8::from(keep));
            if keep {
                used_effect_tracks.insert(item.track);
            }
        }
        result.extend(tracks.iter().map(|id| u8::from(used_tracks.contains(id))));
        result.extend(
            effect_tracks
                .iter()
                .map(|id| u8::from(used_effect_tracks.contains(id))),
        );
        result.extend(
            placements
                .iter()
                .map(|id| u8::from(used_placements.contains(id))),
        );
        result.extend(
            layers
                .iter()
                .map(|id| u8::from(used_tracks.contains(id) || used_effect_tracks.contains(id))),
        );
        unsafe { publish(output, &result) }
    })
}

// 전달 길이만큼 예약하고 중복 없는 식별자 색인을 만듭니다.
pub(crate) fn ids(values: &[Guid]) -> Result<HashSet<Guid>, i32> {
    let mut set = HashSet::new();
    set.try_reserve(values.len()).map_err(|_| ALLOCATION)?;
    set.extend(values.iter().copied());
    Ok(set)
}
// 실패 시 호출자 배열을 일부 수정하지 않도록 계산이 끝난 결과만 복사합니다.
pub(crate) unsafe fn publish<T: Copy>(output: *mut T, values: &[T]) -> Result<(), i32> {
    if !values.is_empty() {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            std::ptr::copy_nonoverlapping(values.as_ptr(), output, values.len());
        }
    }
    Ok(())
}
// 기존 열거 순서로 중복을 정리하고 사라진 선택은 결과 전달 전에 거부합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_selection_validate(
    selected: Range<Guid>,
    available: Range<Guid>,
    output: *mut Guid,
    count: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(count) {
            return Err(INVALID);
        }
        let selected = unsafe { selected.read()? };
        let available = ids(unsafe { available.read()? })?;
        let mut seen = HashSet::new();
        seen.try_reserve(selected.len()).map_err(|_| ALLOCATION)?;
        let mut result = Vec::new();
        result
            .try_reserve_exact(selected.len())
            .map_err(|_| ALLOCATION)?;
        for &id in selected {
            if !available.contains(&id) {
                return Err(70);
            }
            if seen.insert(id) {
                result.push(id);
            }
        }
        unsafe {
            publish(output, &result)?;
            *count = result.len();
        }
        Ok(())
    })
}
// 음수·범위 초과를 기존 편집 시간 오류로 변환합니다.
fn time(value: i128) -> Result<i64, i32> {
    if value < 0 || value > i128::from(i64::MAX) {
        Err(33)
    } else {
        Ok(value as i64)
    }
}
// 트랙 배열의 위치 색인을 한 번만 만들고 기존 첫 항목 기준을 유지합니다.
fn track_index(tracks: &[Guid]) -> Result<HashMap<Guid, i64>, i32> {
    let mut result = HashMap::new();
    result.try_reserve(tracks.len()).map_err(|_| ALLOCATION)?;
    for (index, &track) in tracks.iter().enumerate() {
        result.entry(track).or_insert(index as i64);
    }
    Ok(result)
}
// 기존 종류의 트랙 안에서 상대 이동 대상을 계산합니다.
fn destination(
    tracks: &[Guid],
    positions: &HashMap<Guid, i64>,
    current: Guid,
    offset: i32,
) -> Result<Guid, i32> {
    let index = positions.get(&current).copied().unwrap_or(-1) + i64::from(offset);
    if index < 0 {
        return Err(73);
    }
    tracks.get(index as usize).copied().ok_or(73)
}
// 이동한 원래 행이 비었을 때만 제거하고 원래 빈 행은 유지합니다.
fn retained(
    tracks: &[Guid],
    items: &[Item],
    result: &[Movement],
    selected: &HashSet<Guid>,
) -> Result<Vec<u8>, i32> {
    let mut sources = HashSet::new();
    sources.try_reserve(items.len()).map_err(|_| ALLOCATION)?;
    sources.extend(
        items
            .iter()
            .filter(|i| selected.contains(&i.id))
            .map(|i| i.track),
    );
    let mut used = HashSet::new();
    used.try_reserve(result.len()).map_err(|_| ALLOCATION)?;
    used.extend(result.iter().map(|i| i.track));
    let mut flags = Vec::new();
    flags
        .try_reserve_exact(tracks.len())
        .map_err(|_| ALLOCATION)?;
    flags.extend(
        tracks
            .iter()
            .map(|t| u8::from(!sources.contains(t) || used.contains(t))),
    );
    Ok(flags)
}
// 선택 시간·행·공유 배치 분리와 빈 행 정리를 하나의 결과로 계산합니다.
fn movement(input: &Input) -> Result<Option<ResultSet>, i32> {
    if input.reserved != 0 {
        return Err(INVALID);
    }
    let clips = unsafe { input.clips.read()? };
    let effects = unsafe { input.effects.read()? };
    let tracks = unsafe { input.tracks.read()? };
    let effect_tracks = unsafe { input.effect_tracks.read()? };
    let selected = ids(unsafe { input.selected_clips.read()? })?;
    let selected_effects = ids(unsafe { input.selected_effects.read()? })?;
    if selected.is_empty() && selected_effects.is_empty() || input.delta == 0 && input.offset == 0 {
        return Ok(None);
    }
    if input.offset != 0 && !selected.is_empty() && !selected_effects.is_empty() {
        return Err(71);
    }
    let delta = (|| {
        Decimal::integer(i128::from(input.delta))?
            .mul(Decimal::from_f64(input.speed)?)?
            .round()
    })()
    .map_err(|e| if e == OVERFLOW { 72 } else { e })?;
    let positions = track_index(tracks)?;
    let effect_positions = track_index(effect_tracks)?;
    let mut shared: HashMap<Guid, usize> = HashMap::new();
    shared.try_reserve(clips.len()).map_err(|_| ALLOCATION)?;
    for clip in clips {
        *shared.entry(clip.placement).or_default() += 1;
    }
    let mut moved = Vec::new();
    moved
        .try_reserve_exact(clips.len())
        .map_err(|_| ALLOCATION)?;
    for clip in clips {
        let mut value = Movement {
            track: clip.track,
            start: clip.start,
            end: clip.end,
            duplicate: 0,
            reserved: 0,
        };
        if selected.contains(&clip.id) {
            value.track = destination(tracks, &positions, clip.track, input.offset)?;
            value.duplicate = u32::from(value.track != clip.track && shared[&clip.placement] > 1);
            value.start = time(
                Decimal::integer(i128::from(clip.start))?
                    .add(delta)?
                    .floor_i128(),
            )?;
        }
        moved.push(value);
    }
    let mut moved_effects = Vec::new();
    moved_effects
        .try_reserve_exact(effects.len())
        .map_err(|_| ALLOCATION)?;
    for effect in effects {
        let mut value = Movement {
            track: effect.track,
            start: effect.start,
            end: effect.end,
            duplicate: 0,
            reserved: 0,
        };
        if selected_effects.contains(&effect.id) {
            value.start = time(i128::from(effect.start) + i128::from(input.delta))?;
            value.end = time(i128::from(effect.end) + i128::from(input.delta))?;
            value.track =
                destination(effect_tracks, &effect_positions, effect.track, input.offset)?;
        }
        moved_effects.push(value);
    }
    Ok(Some(ResultSet {
        tracks: retained(tracks, clips, &moved, &selected)?,
        effect_tracks: retained(effect_tracks, effects, &moved_effects, &selected_effects)?,
        clips: moved,
        effects: moved_effects,
    }))
}
// 모든 출력 포인터를 먼저 확인하고 성공한 복수 이동 결과만 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_selection_move(
    input: *const Input,
    clips: *mut Movement,
    effects: *mut Movement,
    tracks: *mut u8,
    effect_tracks: *mut u8,
    changed: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(changed) {
            return Err(INVALID);
        }
        let input = unsafe { &*input };
        if (input.clips.length > 0 && !aligned(clips))
            || (input.effects.length > 0 && !aligned(effects))
            || (input.tracks.length > 0 && !aligned(tracks))
            || (input.effect_tracks.length > 0 && !aligned(effect_tracks))
        {
            return Err(INVALID);
        }
        let result = movement(input)?;
        if let Some(result) = result {
            unsafe {
                publish(clips, &result.clips)?;
                publish(effects, &result.effects)?;
                publish(tracks, &result.tracks)?;
                publish(effect_tracks, &result.effect_tracks)?;
                *changed = 1;
            }
        } else {
            unsafe {
                *changed = 0;
            }
        }
        Ok(())
    })
}
// 효과 컷은 전체 배속과 분리된 출력 시각과 양쪽 최소 프레임으로 판단합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_effect_split(
    items: Range<Item>,
    selected: Range<Guid>,
    settings: Settings,
    target: i64,
    output: *mut u8,
) -> i32 {
    boundary(|| {
        let items = unsafe { items.read()? };
        let selected = ids(unsafe { selected.read()? })?;
        let mut result = Vec::new();
        result
            .try_reserve_exact(items.len())
            .map_err(|_| ALLOCATION)?;
        for item in items {
            result.push(u8::from(
                selected.contains(&item.id)
                    && target > item.start
                    && target < item.end
                    && has_frame(
                        target.checked_sub(item.start).ok_or(OVERFLOW)?,
                        settings,
                        1.,
                    )?
                    && has_frame(item.end.checked_sub(target).ok_or(OVERFLOW)?, settings, 1.)?,
            ));
        }
        unsafe { publish(output, &result) }
    })
}
