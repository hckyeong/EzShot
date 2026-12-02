use crate::{
    ALLOCATION, INVALID, boundary,
    placement_group::aligned,
    timeline_selection::{Guid, Range, ids, publish},
};

#[repr(C)]
pub struct Input {
    pub order: Range<Guid>,
    pub old_video: Range<Guid>,
    pub old_effects: Range<Guid>,
    pub video: Range<Guid>,
    pub effects: Range<Guid>,
}

// 같은 종류의 기존 슬롯만 바꾸고 신규 행을 다음 기존 행 앞에 삽입합니다.
fn synchronize_kind(order: &mut Vec<Guid>, values: &[Guid], previous: &[Guid]) -> Result<(), i32> {
    let selected = ids(values)?;
    let existing = ids(order)?;
    let mut wanted = values.iter().filter(|id| existing.contains(*id));
    if !previous
        .iter()
        .filter(|id| selected.contains(*id))
        .eq(wanted.clone())
    {
        for id in order.iter_mut() {
            if selected.contains(id) {
                *id = *wanted.next().ok_or(74)?;
            }
        }
    }
    for (index, id) in values.iter().enumerate() {
        if existing.contains(id) {
            continue;
        }
        let next = values[index + 1..].iter().find(|id| existing.contains(*id));
        let insertion = match next {
            Some(next) if *next != [0; 16] => {
                order.iter().position(|id| id == next).ok_or(INVALID)?
            }
            _ => order.len(),
        };
        order.insert(insertion, *id);
    }
    Ok(())
}
// 영상·효과의 서로 다른 순서와 삭제·삽입을 공통 레이어 순서로 결합합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_layers_sync(
    input: *const Input,
    output: *mut Guid,
    capacity: usize,
    count: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(count) {
            return Err(INVALID);
        }
        let input = unsafe { &*input };
        let old = unsafe { input.order.read()? };
        let video = unsafe { input.video.read()? };
        let effects = unsafe { input.effects.read()? };
        let previous_video = unsafe { input.old_video.read()? };
        let previous_effects = unsafe { input.old_effects.read()? };
        let maximum = old
            .len()
            .checked_add(video.len())
            .and_then(|n| n.checked_add(effects.len()))
            .ok_or(INVALID)?;
        let mut wanted = ids(video)?;
        wanted.try_reserve(effects.len()).map_err(|_| ALLOCATION)?;
        wanted.extend(effects.iter().copied());
        let mut order = Vec::new();
        order.try_reserve_exact(maximum).map_err(|_| ALLOCATION)?;
        order.extend(old.iter().filter(|id| wanted.contains(*id)).copied());
        synchronize_kind(&mut order, video, previous_video)?;
        synchronize_kind(&mut order, effects, previous_effects)?;
        if order.len() > capacity {
            return Err(INVALID);
        }
        unsafe {
            publish(output, &order)?;
            *count = order.len();
        }
        Ok(())
    })
}
// 공통 레이어의 지정 행만 최종 인덱스로 옮기고 오류 우선순서를 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_layer_reorder(
    input: Range<Guid>,
    id: *const Guid,
    index: i32,
    output: *mut Guid,
) -> i32 {
    boundary(|| {
        if !aligned(id) {
            return Err(INVALID);
        }
        let id = unsafe { *id };
        let input = unsafe { input.read()? };
        let source = input.iter().position(|value| *value == id).ok_or(75)?;
        if index < 0 || index as usize >= input.len() {
            return Err(76);
        }
        let mut result = Vec::new();
        result
            .try_reserve_exact(input.len())
            .map_err(|_| ALLOCATION)?;
        result.extend_from_slice(input);
        result.remove(source);
        result.insert(index as usize, id);
        unsafe { publish(output, &result) }
    })
}
