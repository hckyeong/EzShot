pub mod atomic_file;
mod audio_dsp;
pub mod codec;
pub mod container;
pub mod decimal;
pub mod fill;
pub mod filter;
pub mod frame_cache;
pub mod frame_index;
pub mod geometry;
pub mod gif;
pub mod library_files;
pub mod library_catalog;
pub mod library_roots;
pub mod library_validation;
pub mod media;
pub mod memory_budget;
pub mod pixel_buffer;
pub mod placement_geometry;
pub mod placement_group;
pub mod placement_snap;
pub mod preview_disk_cache;
pub mod preview_plan;
pub mod preview_schedule;
pub mod preview_time;
pub mod raster;
pub mod recording;
pub mod recording_policy;
pub mod render_queue;
pub mod settings_policy;
pub mod timeline_canvas;
pub mod timeline_commands;
pub mod timeline_edit;
pub mod timeline_history;
pub mod timeline_layers;
pub mod timeline_migrate;
pub mod timeline_normalize;
pub mod timeline_query;
pub mod timeline_selection;
pub mod timeline_time;
pub mod timeline_validate;
pub mod waveform;
pub mod waveform_tiles;
mod work_pool;

use std::panic::{AssertUnwindSafe, catch_unwind};

pub const OK: i32 = 0;
pub const CANCELLED: i32 = 1;
pub const INVALID: i32 = 2;
pub const ALLOCATION: i32 = 3;
pub const PANIC: i32 = 4;
pub type Cancel = Option<extern "C" fn(usize) -> i32>;

// 호출 규약 버전이 다른 관리 연결 계층의 실행을 차단합니다.
#[unsafe(no_mangle)]
pub extern "C" fn ezshot_abi_version() -> u32 {
    1
}

// Rust 예외를 호출 경계 안에서 오류 코드로 바꿉니다.
fn boundary(action: impl FnOnce() -> Result<(), i32>) -> i32 {
    match catch_unwind(AssertUnwindSafe(action)) {
        Ok(Ok(())) => OK,
        Ok(Err(status)) => status,
        Err(_) => PANIC,
    }
}

// 취소 요청은 행·구간 경계에서 검사하고 호출자가 소유한 상태를 보관하지 않습니다.
fn check_cancel(cancel: Cancel, context: usize) -> Result<(), i32> {
    if cancel.is_some_and(|f| f(context) != 0) {
        Err(CANCELLED)
    } else {
        Ok(())
    }
}

// 크기와 행 간격의 곱셈을 검증한 뒤 버퍼의 최소 길이를 반환합니다.
fn buffer_length(
    width: usize,
    height: usize,
    stride: usize,
    channels: usize,
) -> Result<usize, i32> {
    if width == 0
        || height == 0
        || width > 32768
        || height > 32768
        || stride < width.checked_mul(channels).ok_or(INVALID)?
    {
        return Err(INVALID);
    }
    let length = height.checked_mul(stride).ok_or(INVALID)?;
    if length > isize::MAX as usize || length > 512 * 1024 * 1024 {
        return Err(INVALID);
    }
    Ok(length)
}
