use crate::{
    ALLOCATION, INVALID, boundary,
    placement_group::{aligned, slice},
    preview_time,
    timeline_time::{self, Clip},
};
use std::collections::HashMap;

#[repr(C)]
pub struct Item {
    pub track: [u8; 16],
    pub time: Clip,
    pub visible: u32,
    pub is_null: u32,
}
#[repr(C)]
pub struct Track {
    pub id: [u8; 16],
    pub visible: u32,
    pub is_null: u32,
}
#[repr(C)]
pub struct Input {
    pub items: *const Item,
    pub count: usize,
    pub layers: *const [u8; 16],
    pub layer_count: usize,
    pub tracks: *const Track,
    pub track_count: usize,
    pub speed: f64,
    pub position: i64,
    pub numerator: i32,
    pub denominator: i32,
    pub effects: u32,
    pub reserved: u32,
}
pub struct Batch(Vec<usize>);

// 레이어별 색인을 한 번 만들고 기존 열거 순서와 지연 오류를 유지합니다.
fn query(
    input: &Input,
    items: &[Item],
    layers: &[[u8; 16]],
    tracks: &[Track],
) -> Result<Vec<usize>, i32> {
    if input.effects > 1 || input.reserved != 0 {
        return Err(INVALID);
    }
    let frame = if input.effects != 0 {
        if input.numerator <= 0 || input.denominator <= 0 {
            return Err(30);
        }
        preview_time::calculate(0, input.position, input.numerator, input.denominator)?
    } else {
        0
    };
    let mut groups: HashMap<[u8; 16], Vec<usize>> = HashMap::new();
    groups.try_reserve(items.len()).map_err(|_| ALLOCATION)?;
    let first_null = items.iter().position(|item| item.is_null != 0);
    for (index, item) in items
        .iter()
        .enumerate()
        .take(first_null.unwrap_or(items.len()))
    {
        let group = groups.entry(item.track).or_default();
        group.try_reserve(1).map_err(|_| ALLOCATION)?;
        group.push(index);
    }
    let mut visible = HashMap::new();
    visible.try_reserve(tracks.len()).map_err(|_| ALLOCATION)?;
    let null_track = tracks.iter().position(|track| track.is_null != 0);
    for track in tracks.iter().take(null_track.unwrap_or(tracks.len())) {
        visible.entry(track.id).or_insert(track.visible != 0);
    }
    let mut output = Vec::new();
    for layer in layers {
        if input.effects != 0 {
            match visible.get(layer) {
                Some(true) => (),
                Some(false) => continue,
                None if null_track.is_some() => return Err(9),
                None => continue,
            }
        }
        if let Some(indices) = groups.get(layer) {
            for &index in indices {
                let item = &items[index];
                let active = if input.effects == 0 {
                    timeline_time::start(item.time, input.speed)? <= input.position
                        && input.position < timeline_time::end(item.time, input.speed)?
                } else {
                    item.visible != 0
                        && preview_time::calculate(
                            2,
                            item.time.source_in,
                            input.numerator,
                            input.denominator,
                        )? <= frame
                        && frame
                            < preview_time::calculate(
                                2,
                                item.time.source_out,
                                input.numerator,
                                input.denominator,
                            )?
                };
                if active {
                    output.try_reserve(1).map_err(|_| ALLOCATION)?;
                    output.push(index);
                }
            }
        }
        if first_null.is_some() {
            return Err(9);
        }
    }
    Ok(output)
}

// 영상 또는 효과의 활성 인덱스를 한 번 계산하고 소유 핸들로 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_query(
    input: *const Input,
    result: *mut *mut Batch,
    count: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(result) || !aligned(count) {
            return Err(INVALID);
        }
        unsafe {
            *result = std::ptr::null_mut();
            *count = 0;
        }
        let input = unsafe { &*input };
        let value = query(
            input,
            unsafe { slice(input.items, input.count)? },
            unsafe { slice(input.layers, input.layer_count)? },
            unsafe { slice(input.tracks, input.track_count)? },
        )?;
        unsafe {
            *count = value.len();
            *result = Box::into_raw(Box::new(Batch(value)));
        }
        Ok(())
    })
}

// 중복 레이어를 포함한 정확한 개수의 결과를 관리 배열로 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_query_copy(
    batch: *const Batch,
    output: *mut usize,
    count: usize,
) -> i32 {
    boundary(|| {
        if !aligned(batch) {
            return Err(INVALID);
        }
        let values = &unsafe { &*batch }.0;
        if count != values.len() || (count > 0 && !aligned(output)) {
            return Err(INVALID);
        }
        if count > 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(values.as_ptr(), output, count);
            }
        }
        Ok(())
    })
}

// 조회 결과를 호출 종료 시 즉시 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_query_destroy(batch: *mut Batch) -> i32 {
    boundary(|| {
        if !aligned(batch) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(batch) });
        Ok(())
    })
}
