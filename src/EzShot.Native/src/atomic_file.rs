use crate::{
    Cancel, INVALID, boundary, check_cancel, placement_group::aligned, timeline_selection::Range,
};
use std::{
    ffi::OsString,
    fs::{self, File, OpenOptions},
    io::{Read, Write},
    os::windows::{
        ffi::{OsStrExt, OsStringExt},
        fs::OpenOptionsExt,
    },
    path::{Path, PathBuf},
    sync::Mutex,
};
use windows::{
    Win32::{
        Storage::FileSystem::{MOVE_FILE_FLAGS, MoveFileExW, REPLACE_FILE_FLAGS, ReplaceFileW},
        System::Com::CoCreateGuid,
    },
    core::PCWSTR,
};

const IO: i32 = 100;
struct State {
    target: PathBuf,
    temporary: PathBuf,
    file: Option<File>,
    committed: bool,
}
pub struct AtomicFile(Mutex<State>);
pub struct Reader(Mutex<File>);

// 운영체제 파일 오류를 호출자에게 손실 없이 전달합니다.
fn io_error(error: std::io::Error, output: &mut u32) -> i32 {
    *output = error.raw_os_error().unwrap_or(31) as u32;
    IO
}
// Windows API 오류의 원래 시스템 코드를 반환합니다.
fn windows_error(error: windows::core::Error, output: &mut u32) -> i32 {
    *output = error.code().0 as u32 & 0xffff;
    IO
}
// 경로는 UTF-16을 그대로 보존하되 널 문자와 상대 경로를 허용하지 않습니다.
pub(crate) unsafe fn path(value: Range<u16>) -> Result<PathBuf, i32> {
    let value = unsafe { value.read()? };
    if value.is_empty() || value.contains(&0) {
        return Err(INVALID);
    }
    let result = PathBuf::from(OsString::from_wide(value));
    if !result.is_absolute() || result.file_name().is_none() {
        return Err(INVALID);
    }
    Ok(result)
}
// 긴 드라이브·UNC 경로도 .NET 파일 API와 같이 확장 경로로 교체합니다.
pub(crate) fn wide(value: &Path) -> Vec<u16> {
    let value: Vec<u16> = value.as_os_str().encode_wide().collect();
    let extended = [92, 92, 63, 92];
    let device = [92, 92, 46, 92];
    if value.starts_with(&extended) || value.starts_with(&device) {
        return value.into_iter().chain(Some(0)).collect();
    }
    let mut result = extended.to_vec();
    if value.starts_with(&[92, 92]) {
        result.extend("UNC\\".encode_utf16());
        result.extend_from_slice(&value[2..]);
    } else {
        result.extend_from_slice(&value);
    }
    result.push(0);
    result
}

impl State {
    // 파일 트랜잭션과 저장소 저널이 같은 임시 파일 생성 규칙을 공유합니다.
    fn create(target: PathBuf, write_through: bool, error: &mut u32) -> Result<Self, i32> {
        let id = unsafe { CoCreateGuid() }.map_err(|e| windows_error(e, error))?;
        let mut name = target.as_os_str().to_owned();
        name.push(format!(".{:032x}.tmp", id.to_u128()));
        let temporary = PathBuf::from(name);
        let file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .share_mode(0)
            .custom_flags(if write_through { 0x8000_0000 } else { 0 })
            .open(&temporary)
            .map_err(|e| io_error(e, error))?;
        Ok(Self {
            target,
            temporary,
            file: Some(file),
            committed: false,
        })
    }

    // 완성된 파일의 이동·백업 교체를 기존 원자 저장과 저널에서 공유합니다.
    fn commit(
        &mut self,
        mode: u32,
        cancel: Cancel,
        context: usize,
        error: &mut u32,
    ) -> Result<(), i32> {
        if self.file.is_some() || self.committed || mode > 3 {
            return Err(INVALID);
        }
        let target = wide(&self.target);
        let temporary = wide(&self.temporary);
        let mut backup = self.target.as_os_str().to_owned();
        backup.push(".bak");
        let backup = wide(Path::new(&backup));
        check_cancel(cancel, context)?;
        let result = if mode < 2 {
            unsafe {
                MoveFileExW(
                    PCWSTR(temporary.as_ptr()),
                    PCWSTR(target.as_ptr()),
                    MOVE_FILE_FLAGS(mode),
                )
            }
        } else {
            unsafe {
                ReplaceFileW(
                    PCWSTR(target.as_ptr()),
                    PCWSTR(temporary.as_ptr()),
                    if mode == 3 {
                        PCWSTR(backup.as_ptr())
                    } else {
                        PCWSTR::null()
                    },
                    REPLACE_FILE_FLAGS(0),
                    None,
                    None,
                )
            }
        };
        result.map_err(|e| windows_error(e, error))?;
        self.committed = true;
        Ok(())
    }

    // 이 작업이 만든 임시 파일만 닫고 제거하며 완료된 대상과 백업은 건드리지 않습니다.
    fn abort(&mut self) -> std::io::Result<()> {
        self.file.take();
        if !self.committed {
            match fs::remove_file(&self.temporary) {
                Ok(()) => self.committed = true,
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => self.committed = true,
                Err(error) => return Err(error),
            }
        }
        Ok(())
    }
}

// 작은 복구 저널도 동일한 임시 파일·동기화·교체 경로로 기록합니다.
pub fn store_bytes(
    target: &Path,
    bytes: &[u8],
    cancel: Cancel,
    context: usize,
) -> Result<(), (i32, u32)> {
    let mut error = 0;
    let result = (|| {
        check_cancel(cancel, context)?;
        let mut state = State::create(target.to_owned(), false, &mut error)?;
        let file = state.file.as_mut().ok_or(INVALID)?;
        for chunk in bytes.chunks(65536) {
            check_cancel(cancel, context)?;
            file.write_all(chunk).map_err(|e| io_error(e, &mut error))?;
        }
        file.sync_all().map_err(|e| io_error(e, &mut error))?;
        check_cancel(cancel, context)?;
        state.file.take();
        state.commit(1, cancel, context, &mut error)
    })();
    result.map_err(|status| (status, error))
}
impl Drop for State {
    // 관리 핸들의 최종 해제에서도 미완성 임시 파일의 수명을 정리합니다.
    fn drop(&mut self) {
        let _ = self.abort();
    }
}

// 같은 폴더의 충돌 없는 임시 파일을 배타적으로 만들고 네이티브 핸들이 소유합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_atomic_file_create(
    target: Range<u16>,
    create_directory: u32,
    write_through: u32,
    output: *mut *mut AtomicFile,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(error) || create_directory > 1 || write_through > 1 {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        unsafe {
            *output = std::ptr::null_mut();
        }
        let target = unsafe { path(target)? };
        let parent = target.parent().ok_or(INVALID)?;
        if create_directory != 0 {
            fs::create_dir_all(parent).map_err(|e| io_error(e, error))?;
        }
        let value = AtomicFile(Mutex::new(State::create(
            target,
            write_through != 0,
            error,
        )?));
        unsafe {
            *output = Box::into_raw(Box::new(value));
        }
        Ok(())
    })
}
// 직렬화 바이트를 제한된 청크로 기록하고 청크 사이에서 취소를 확인합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_atomic_file_write(
    handle: *const AtomicFile,
    bytes: Range<u8>,
    cancel: Cancel,
    context: usize,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(error) {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        let bytes = unsafe { bytes.read()? };
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let file = state.file.as_mut().ok_or(INVALID)?;
        check_cancel(cancel, context)?;
        for chunk in bytes.chunks(65536) {
            check_cancel(cancel, context)?;
            file.write_all(chunk).map_err(|e| io_error(e, error))?;
        }
        Ok(())
    })
}
// 기록을 디스크에 반영하고 파일을 닫아 기존 파일 검증과 교체를 준비합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_atomic_file_finish(
    handle: *const AtomicFile,
    cancel: Cancel,
    context: usize,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(error) {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        check_cancel(cancel, context)?;
        state
            .file
            .as_ref()
            .ok_or(INVALID)?
            .sync_all()
            .map_err(|e| io_error(e, error))?;
        check_cancel(cancel, context)?;
        state.file.take();
        Ok(())
    })
}
// 이전 파일·백업 정책에 맞게 OS 교체 한 번으로 완성 파일을 확정합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_atomic_file_commit(
    handle: *const AtomicFile,
    mode: u32,
    cancel: Cancel,
    context: usize,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(error) || mode > 3 {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        state.commit(mode, cancel, context, error)
    })
}
// 명시적인 정리는 삭제 실패를 호출자에게 알리고 핸들 해제와 구분합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_atomic_file_abort(
    handle: *const AtomicFile,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(error) {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        unsafe { &*handle }
            .0
            .lock()
            .map_err(|_| INVALID)?
            .abort()
            .map_err(|e| io_error(e, error))
    })
}
// SafeHandle의 마지막 소유자가 네이티브 트랜잭션을 한 번 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_atomic_file_destroy(handle: *mut AtomicFile) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}

// 기존 읽기 공유 정책으로 파일을 열고 전체 내용 대신 길이와 소유 핸들만 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_storage_reader_open(
    target: Range<u16>,
    output: *mut *mut Reader,
    length: *mut u64,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(length) || !aligned(error) {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        unsafe {
            *output = std::ptr::null_mut();
            *length = 0;
        }
        let target = unsafe { path(target)? };
        let file = OpenOptions::new()
            .read(true)
            .share_mode(1)
            .open(target)
            .map_err(|e| io_error(e, error))?;
        let size = file.metadata().map_err(|e| io_error(e, error))?.len();
        if size > i64::MAX as u64 {
            return Err(INVALID);
        }
        unsafe {
            *length = size;
            *output = Box::into_raw(Box::new(Reader(Mutex::new(file))));
        }
        Ok(())
    })
}

// 호출자가 빌려 준 버퍼에 직접 읽으며 한 번에 최대 64KiB만 처리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_storage_reader_read(
    handle: *const Reader,
    buffer: *mut u8,
    length: usize,
    cancel: Cancel,
    context: usize,
    read: *mut usize,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || !aligned(read)
            || !aligned(error)
            || length > isize::MAX as usize
            || (length > 0 && buffer.is_null())
        {
            return Err(INVALID);
        }
        let error = unsafe { &mut *error };
        *error = 0;
        unsafe {
            *read = 0;
        }
        check_cancel(cancel, context)?;
        if length == 0 {
            return Ok(());
        }
        let buffer = unsafe { std::slice::from_raw_parts_mut(buffer, length.min(65536)) };
        let count = unsafe { &*handle }
            .0
            .lock()
            .map_err(|_| INVALID)?
            .read(buffer)
            .map_err(|e| io_error(e, error))?;
        unsafe {
            *read = count;
        }
        Ok(())
    })
}

// JSON 파싱의 성공·실패와 무관하게 마지막 읽기 핸들을 닫습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_storage_reader_destroy(handle: *mut Reader) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}
