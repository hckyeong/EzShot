use crate::{
    ALLOCATION, INVALID, boundary,
    placement_group::aligned,
    timeline_selection::{Range, publish},
};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Clip {
    pub source_in: i64,
    pub source_out: i64,
    pub gap: i64,
    pub present: u32,
    pub reserved: u32,
}

// 이전 프로젝트의 구간 누적과 필드 보존 정책을 원래 오류 순서로 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_migrate(
    schema: i32,
    clips: Range<Clip>,
    starts: *mut i64,
    mode: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(mode) || (clips.length > 0 && !aligned(starts)) {
            return Err(INVALID);
        }
        let clips = unsafe { clips.read()? };
        let plan = match schema {
            1 | 2 => 1,
            3 => 2,
            4 | 5 => 3,
            6 => 4,
            _ => 0,
        };
        if (1..=5).contains(&schema) && clips.iter().any(|c| c.present == 0) {
            return Err(116);
        }
        let mut result = Vec::new();
        result
            .try_reserve_exact(clips.len())
            .map_err(|_| ALLOCATION)?;
        let mut end = 0i128;
        for clip in clips {
            let start = if plan == 1 {
                if clip.gap < 0 || clip.source_in < 0 || clip.source_out <= clip.source_in {
                    return Err(117);
                }
                let start = end + if schema == 1 { 0 } else { i128::from(clip.gap) };
                end = start + i128::from(clip.source_out) - i128::from(clip.source_in);
                if start > i128::from(i64::MAX) || end > i128::from(i64::MAX) {
                    return Err(118);
                }
                start as i64
            } else {
                0
            };
            result.push(start);
        }
        unsafe {
            publish(starts, &result)?;
            *mode = plan;
        }
        Ok(())
    })
}
