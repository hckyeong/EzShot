use super::{
    Cancellation, HostResult, check, history,
    model::{Project, range},
};
use ezshot_native::atomic_file as native;
use serde::{Serialize, de::DeserializeOwned};
use std::{
    fs,
    io::{self, Read},
    os::windows::ffi::OsStrExt,
    path::{Path, PathBuf},
    ptr,
};

const FUTURE_SCHEMA: &str = "더 최신 EzShot에서 저장한 영상 프로젝트입니다.";
const PROJECT_LIMIT: u64 = 64 * 1024 * 1024;

// 원본 및 보관소 경로를 Windows 파일 API에서 사용하는 UTF-16으로 보존합니다.
pub(super) fn wide(path: &Path) -> Vec<u16> {
    path.as_os_str().encode_wide().collect()
}

// 기존 JSON 저장소의 직전 정상 백업을 가리킵니다.
pub(super) fn backup(path: &Path) -> PathBuf {
    let mut name = path.as_os_str().to_os_string();
    name.push(".bak");
    PathBuf::from(name)
}

// 전달받은 보관 파일만 제한된 크기로 열고 기존 UTF-8 BOM도 처리합니다.
pub(super) fn read<T: DeserializeOwned>(
    path: &Path,
    limit: u64,
    cancel: &Cancellation,
) -> HostResult<Option<T>> {
    cancel.check()?;
    let file = match fs::File::open(path) {
        Ok(file) => file,
        Err(error) if error.kind() == io::ErrorKind::NotFound => return Ok(None),
        Err(error) => return Err(format!("영상 보관 파일을 열 수 없습니다. {error}")),
    };
    let mut bytes = Vec::new();
    file.take(limit + 1)
        .read_to_end(&mut bytes)
        .map_err(|error| format!("영상 보관 파일을 읽을 수 없습니다. {error}"))?;
    cancel.check()?;
    if bytes.len() as u64 > limit {
        return Err("영상 보관 파일이 허용 크기를 넘었습니다.".into());
    }
    let bytes = bytes.strip_prefix(&[0xef, 0xbb, 0xbf]).unwrap_or(&bytes);
    serde_json::from_slice(bytes)
        .map(Some)
        .map_err(|error| format!("영상 보관 파일의 형식이 유효하지 않습니다. {error}"))
}

// 네이티브 파일 오류에 Windows 입출력 결과를 포함합니다.
pub(super) fn io_status(status: i32, code: u32, operation: &str) -> HostResult<()> {
    if status != 0 && code != 0 {
        return Err(format!(
            "{operation}에 실패했습니다. {}",
            io::Error::from_raw_os_error(code as i32)
        ));
    }
    check(status, operation)
}

struct Pending(*mut native::AtomicFile);
impl Drop for Pending {
    // 실패 후에도 네이티브 임시 파일 수명을 종료합니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_atomic_file_destroy(self.0) };
    }
}

// 기존 Rust의 임시 저장·디스크 동기화·교체를 그대로 사용합니다.
pub(super) fn write<T: Serialize>(
    path: &Path,
    data: &T,
    preserve_backup: bool,
    cancel: &Cancellation,
) -> HostResult<()> {
    let bytes = serde_json::to_vec_pretty(data).map_err(|e| e.to_string())?;
    let path_text = wide(path);
    let mut handle = ptr::null_mut();
    let mut error = 0;
    let (cb, ctx) = cancel.native_parts();
    io_status(
        unsafe {
            native::ezshot_atomic_file_create(range(&path_text), 1, 1, &mut handle, &mut error)
        },
        error,
        "영상 보관 파일 준비",
    )?;
    let pending = Pending(handle);
    io_status(
        unsafe { native::ezshot_atomic_file_write(pending.0, range(&bytes), cb, ctx, &mut error) },
        error,
        "영상 보관 파일 기록",
    )?;
    io_status(
        unsafe { native::ezshot_atomic_file_finish(pending.0, cb, ctx, &mut error) },
        error,
        "영상 보관 파일 동기화",
    )?;
    let mode = if path.is_file() {
        if preserve_backup { 3 } else { 2 }
    } else {
        0
    };
    io_status(
        unsafe { native::ezshot_atomic_file_commit(pending.0, mode, cb, ctx, &mut error) },
        error,
        "영상 보관 파일 확정",
    )
}

// 기존 스키마 저장 파일을 안전하게 읽고 읽은 프로젝트의 불변식을 검증합니다.
fn read_project(path: &Path, cancel: &Cancellation) -> HostResult<Option<Project>> {
    let Some(value) = read::<serde_json::Value>(path, PROJECT_LIMIT, cancel)? else {
        return Ok(None);
    };
    if value["SchemaVersion"]
        .as_i64()
        .is_some_and(|schema| schema > 7)
    {
        return Err(FUTURE_SCHEMA.into());
    }
    let mut value = serde_json::from_value::<Project>(value)
        .map_err(|error| error.to_string())?
        .migrate()?;
    if !value.clips.is_empty() && !value.placements.is_empty() {
        let bounds = value.canvas()?;
        value.settings.width = bounds.width as i32;
        value.settings.height = bounds.height as i32;
    }
    history::validate(&value)?;
    Ok(Some(value))
}

// 현재 파일이 손상되어도 정상 백업의 프로젝트를 우선 보존합니다.
pub(super) fn project(path: &Path, cancel: &Cancellation) -> HostResult<Option<Project>> {
    match read_project(path, cancel) {
        Ok(Some(value)) => Ok(Some(value)),
        Err(error) if error == FUTURE_SCHEMA => Err(error),
        primary => {
            cancel.check()?;
            if let Some(value) = read_project(&backup(path), cancel)? {
                Ok(Some(value))
            } else {
                primary
            }
        }
    }
}

// 검증된 이전 파일이 있는 경우에만 정상 백업을 갱신합니다.
pub(super) fn save_project(path: &Path, value: &Project, cancel: &Cancellation) -> HostResult<()> {
    history::validate(value)?;
    let preserve_backup = match read_project(path, cancel) {
        Ok(Some(_)) => true,
        Err(error) if error == FUTURE_SCHEMA => return Err(error),
        _ => false,
    };
    cancel.check()?;
    write(path, value, preserve_backup, cancel)
}
