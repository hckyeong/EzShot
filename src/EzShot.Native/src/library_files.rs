use crate::{
    Cancel, INVALID, atomic_file, boundary, check_cancel, placement_group::aligned,
    timeline_selection::Range,
};
use std::{
    ffi::OsStr,
    fs::{self, OpenOptions},
    io::{Read, Write},
    os::windows::{
        ffi::OsStrExt,
        fs::{MetadataExt, OpenOptionsExt},
    },
    path::{Component, Path, PathBuf},
    sync::Mutex,
};
use windows::{
    Win32::{
        Globalization::{CSTR_EQUAL, CompareStringOrdinal},
        Storage::FileSystem::{MOVE_FILE_FLAGS, MoveFileExW},
    },
    core::PCWSTR,
};

type Failure = (i32, u32);
type Result<T> = std::result::Result<T, Failure>;

#[repr(C)]
pub struct Paths {
    pub directory: Range<u16>,
    pub video: Range<u16>,
    pub audio: Range<u16>,
}

struct Files {
    directory: PathBuf,
    video: PathBuf,
    audio: Option<PathBuf>,
}

struct State {
    files: Files,
    deleting: bool,
    armed: bool,
    committed: bool,
    created: Vec<PathBuf>,
    moved: Vec<PathBuf>,
}

pub struct Transaction(Mutex<State>);

// 운영체제 오류를 기존 저장소 오류 규약으로 전달합니다.
fn io(error: std::io::Error) -> Failure {
    (100, error.raw_os_error().unwrap_or(31) as u32)
}

// 취소는 파일 작업 사이와 복사의 각 청크에서 확인합니다.
fn cancelled(cancel: Cancel, context: usize) -> Result<()> {
    check_cancel(cancel, context).map_err(|code| (code, 0))
}

// 경로 비교에서 Windows의 유니코드 대소문자 규칙을 사용합니다.
pub fn same_path(a: &Path, b: &Path) -> bool {
    let a: Vec<u16> = a.as_os_str().encode_wide().collect();
    let b: Vec<u16> = b.as_os_str().encode_wide().collect();
    unsafe { CompareStringOrdinal(&a, &b, true) == CSTR_EQUAL }
}

// 절대 경로만 받고 부모 이동 구성 요소를 거부합니다.
unsafe fn path(value: Range<u16>) -> Result<PathBuf> {
    let value = unsafe { atomic_file::path(value) }.map_err(|code| (code, 0))?;
    if value
        .components()
        .any(|part| matches!(part, Component::ParentDir | Component::CurDir))
    {
        return Err((231, 0));
    }
    Ok(value)
}

// 경로와 모든 부모의 연결 지점을 검사하여 외부 파일 접근을 막습니다.
pub(crate) fn no_reparse(value: &Path) -> Result<()> {
    for current in value.ancestors() {
        match fs::symlink_metadata(current) {
            Ok(metadata) if metadata.file_attributes() & 0x400 != 0 => return Err((230, 0)),
            Ok(_) => (),
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => (),
            Err(error) => return Err(io(error)),
        }
    }
    Ok(())
}

// 없는 파일의 삭제는 완료로 취급하고 다른 오류는 호출자가 처리합니다.
fn remove(value: &Path) -> Result<()> {
    match fs::remove_file(value) {
        Ok(()) => Ok(()),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(()),
        Err(error) => Err(io(error)),
    }
}

// 대상이 이미 있으면 덮지 않는 같은 폴더 이동만 수행합니다.
fn move_new(source: &Path, target: &Path) -> Result<()> {
    let source = atomic_file::wide(source);
    let target = atomic_file::wide(target);
    unsafe {
        MoveFileExW(
            PCWSTR(source.as_ptr()),
            PCWSTR(target.as_ptr()),
            MOVE_FILE_FLAGS(0),
        )
    }
    .map_err(|error| (100, error.code().0 as u32 & 0xffff))
}

// 삭제 대기 파일명은 원본과 같은 폴더 안에만 만듭니다.
fn staged(value: &Path) -> PathBuf {
    let mut name = std::ffi::OsString::from(".delete-");
    name.push(value.file_name().unwrap_or_default());
    value.with_file_name(name)
}

impl Files {
    // 관리 항목 전용 폴더와 직접 자식 영상·오디오 경로만 허용합니다.
    unsafe fn read(input: Paths) -> Result<Self> {
        let directory = unsafe { path(input.directory)? };
        let video = unsafe { path(input.video)? };
        let audio = if input.audio.length == 0 {
            None
        } else {
            Some(unsafe { path(input.audio)? })
        };
        let id: Vec<u16> = directory
            .file_name()
            .ok_or((231, 0))?
            .encode_wide()
            .collect();
        if id.len() != 32
            || !id
                .iter()
                .all(|&c| matches!(c, 48..=57 | 65..=70 | 97..=102))
        {
            return Err((231, 0));
        }
        for (value, stem) in
            std::iter::once((&video, "video")).chain(audio.as_ref().map(|p| (p, "audio")))
        {
            if !value
                .parent()
                .is_some_and(|parent| same_path(parent, &directory))
                || value.file_stem() != Some(OsStr::new(stem))
            {
                return Err((231, 0));
            }
        }
        Ok(Self {
            directory,
            video,
            audio,
        })
    }

    // 영상과 별도 오디오를 기존 순서로 열거합니다.
    fn paths(&self) -> impl Iterator<Item = &PathBuf> {
        std::iter::once(&self.video).chain(self.audio.iter())
    }

    // 파일 조작 직전에 해당 경로와 부모의 연결 여부를 재검사합니다.
    fn validate(&self) -> Result<()> {
        no_reparse(&self.directory)?;
        for value in self.paths() {
            no_reparse(value)?;
        }
        Ok(())
    }

    // 작업 종류에 맞는 기존 복구 기록 이름을 반환합니다.
    fn journal(&self, deleting: bool) -> PathBuf {
        self.directory.join(if deleting {
            ".delete.json"
        } else {
            ".import.json"
        })
    }

    // 복사 완료 기록과 영상·오디오의 실제 길이가 일치하는지 검사합니다.
    fn expected(&self, video: i64, audio: i64) -> bool {
        let matches = |path: &Path, expected: i64| {
            expected > 0
                && fs::metadata(path)
                    .ok()
                    .is_some_and(|info| info.is_file() && info.len() == expected as u64)
        };
        matches(&self.video, video) && self.audio.as_ref().is_none_or(|path| matches(path, audio))
    }

    // 복구 중인 삭제는 모든 대기 파일을 원래 위치로 옮긴 뒤 기록을 정리합니다.
    fn restore(&self) -> Result<()> {
        for value in self.paths() {
            let pending = staged(value);
            no_reparse(value)?;
            no_reparse(&pending)?;
            if pending.is_file() {
                move_new(&pending, value)?;
            }
        }
        let journal = self.journal(true);
        no_reparse(&journal)?;
        let _ = remove(&journal);
        Ok(())
    }

    // 확정된 삭제는 대기 파일만 지우고 알 수 없는 파일과 원본 이름은 보존합니다.
    fn finalize(&self) -> Result<()> {
        for value in self.paths() {
            let pending = staged(value);
            no_reparse(&pending)?;
            remove(&pending)?;
        }
        let journal = self.journal(true);
        no_reparse(&journal)?;
        remove(&journal)?;
        fs::remove_dir(&self.directory).map_err(io)
    }

    // 불완전한 가져오기에서 기록이 가리키는 복사본만 지우고 저널을 마지막에 제거합니다.
    fn incomplete(&self, created: &[PathBuf]) -> Result<()> {
        no_reparse(&self.directory)?;
        for value in created {
            no_reparse(value)?;
            remove(value)?;
        }
        let journal = self.journal(false);
        no_reparse(&journal)?;
        remove(&journal)?;
        fs::remove_dir(&self.directory).map_err(io)
    }
}

impl State {
    // 현재 작업이 배타 생성한 파일만 기록하며 64KiB 단위로 원본을 복사합니다.
    fn copy(&mut self, source: &Path, target: &Path, cancel: Cancel, context: usize) -> Result<()> {
        cancelled(cancel, context)?;
        let mut input = OpenOptions::new()
            .read(true)
            .share_mode(1)
            .open(source)
            .map_err(io)?;
        no_reparse(target)?;
        let mut output = OpenOptions::new()
            .write(true)
            .create_new(true)
            .share_mode(0)
            .open(target)
            .map_err(io)?;
        self.created.push(target.to_owned());
        let mut buffer = vec![0u8; 65536];
        loop {
            cancelled(cancel, context)?;
            let count = input.read(&mut buffer).map_err(io)?;
            if count == 0 {
                break;
            }
            output.write_all(&buffer[..count]).map_err(io)?;
        }
        cancelled(cancel, context)?;
        output.sync_all().map_err(io)?;
        let size = output.metadata().map_err(io)?.len();
        if size == 0 || input.metadata().map_err(io)?.len() != size {
            return Err((235, 0));
        }
        Ok(())
    }

    // 목록 저장 실패 시 현재 작업이 이동한 파일만 복원하며 복원 실패 기록은 남깁니다.
    fn abort(&mut self) -> Result<()> {
        if !self.armed || self.committed {
            return Ok(());
        }
        if self.deleting {
            for value in &self.moved {
                let pending = staged(value);
                no_reparse(value)?;
                no_reparse(&pending)?;
                if pending.is_file() {
                    move_new(&pending, value)?;
                }
            }
            let journal = self.files.journal(true);
            no_reparse(&journal)?;
            let _ = remove(&journal);
        } else {
            let _ = self.files.incomplete(&self.created);
        }
        self.armed = false;
        Ok(())
    }

    // 목록 확정 뒤에는 늦은 취소로 복원하지 않으며 남은 정리는 다음 복구에서도 가능합니다.
    fn commit(&mut self) -> Result<()> {
        if !self.armed || self.committed {
            return Err((INVALID, 0));
        }
        self.committed = true;
        if self.deleting {
            let _ = self.files.finalize();
        } else {
            let journal = self.files.journal(false);
            if no_reparse(&journal).is_ok() {
                let _ = remove(&journal);
            }
        }
        Ok(())
    }
}

impl Drop for State {
    // 핸들이 예기치 않게 해제되어도 미확정 파일은 복원하거나 다음 시작의 저널로 남깁니다.
    fn drop(&mut self) {
        let _ = self.abort();
    }
}

// 작은 저널은 공통 원자 저장기를 사용하여 교체하며 취소를 함께 전달합니다.
fn journal(path: &Path, bytes: &[u8], cancel: Cancel, context: usize) -> Result<()> {
    no_reparse(path)?;
    atomic_file::store_bytes(path, bytes, cancel, context)
}

// 파일 오류·취소·정책 오류를 동일한 호출 경계에서 반환합니다.
fn operation(error: *mut u32, action: impl FnOnce() -> Result<()>) -> i32 {
    boundary(|| {
        if !aligned(error) {
            return Err(INVALID);
        }
        unsafe {
            *error = 0;
        }
        action().map_err(|(status, code)| {
            unsafe {
                *error = code;
            }
            status
        })
    })
}

// 복구 저널과 복사본을 준비하고 미확정 파일의 수명을 네이티브 핸들로 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_import_begin(
    input: Paths,
    video_source: Range<u16>,
    audio_source: Range<u16>,
    video_length: i64,
    audio_length: i64,
    pending: Range<u8>,
    ready: Range<u8>,
    cancel: Cancel,
    context: usize,
    output: *mut *mut Transaction,
    error: *mut u32,
) -> i32 {
    operation(error, || {
        if !aligned(output) {
            return Err((INVALID, 0));
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let files = unsafe { Files::read(input)? };
        let source = unsafe { path(video_source)? };
        let audio = if audio_source.length == 0 {
            None
        } else {
            Some(unsafe { path(audio_source)? })
        };
        if audio.is_some() != files.audio.is_some() {
            return Err((INVALID, 0));
        }
        let pending = unsafe { pending.read() }.map_err(|code| (code, 0))?;
        let ready = unsafe { ready.read() }.map_err(|code| (code, 0))?;
        files.validate()?;
        cancelled(cancel, context)?;
        if files.directory.exists() {
            return Err((232, 0));
        }
        fs::create_dir(&files.directory).map_err(io)?;
        let mut state = State {
            files,
            deleting: false,
            armed: true,
            committed: false,
            created: vec![],
            moved: vec![],
        };
        journal(&state.files.journal(false), pending, cancel, context)?;
        let target = state.files.video.clone();
        state.copy(&source, &target, cancel, context)?;
        if let (Some(source), Some(target)) = (audio, state.files.audio.clone()) {
            state.copy(&source, &target, cancel, context)?;
        }
        if !state.files.expected(video_length, audio_length) {
            return Err((236, 0));
        }
        journal(&state.files.journal(false), ready, cancel, context)?;
        unsafe {
            *output = Box::into_raw(Box::new(Transaction(Mutex::new(state))));
        }
        Ok(())
    })
}

// 삭제 저널을 먼저 기록하고 원본을 같은 폴더의 대기 파일로 옮깁니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_delete_begin(
    input: Paths,
    bytes: Range<u8>,
    cancel: Cancel,
    context: usize,
    output: *mut *mut Transaction,
    error: *mut u32,
) -> i32 {
    operation(error, || {
        if !aligned(output) {
            return Err((INVALID, 0));
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let files = unsafe { Files::read(input)? };
        let bytes = unsafe { bytes.read() }.map_err(|code| (code, 0))?;
        files.validate()?;
        cancelled(cancel, context)?;
        fs::create_dir_all(&files.directory).map_err(io)?;
        let path = files.journal(true);
        no_reparse(&path)?;
        if path.is_file() {
            return Err((233, 0));
        }
        let import = files.journal(false);
        no_reparse(&import)?;
        remove(&import)?;
        for value in files.paths() {
            let pending = staged(value);
            no_reparse(&pending)?;
            if pending.is_file() {
                return Err((234, 0));
            }
        }
        journal(&path, bytes, cancel, context)?;
        let mut state = State {
            files,
            deleting: true,
            armed: true,
            committed: false,
            created: vec![],
            moved: vec![],
        };
        for value in state.files.paths() {
            cancelled(cancel, context)?;
            no_reparse(value)?;
            if value.is_file() {
                move_new(value, &staged(value))?;
                state.moved.push(value.to_owned());
            }
        }
        unsafe {
            *output = Box::into_raw(Box::new(Transaction(Mutex::new(state))));
        }
        Ok(())
    })
}

// 목록 저장 성공 또는 실패를 네이티브 파일 트랜잭션에 반영합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_transaction_finish(
    handle: *const Transaction,
    commit: u32,
    error: *mut u32,
) -> i32 {
    operation(error, || {
        if !aligned(handle) || commit > 1 {
            return Err((INVALID, 0));
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| (INVALID, 0))?;
        if commit == 1 {
            state.commit()
        } else {
            state.abort()
        }
    })
}

// 마지막 소유자가 파일 트랜잭션과 모든 경로 메모리를 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_transaction_destroy(handle: *mut Transaction) -> i32 {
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

// 검증된 복구 기록에 따라 복원·확정 삭제·불완전 복사 정리만 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_recover(input: Paths, mode: u32, error: *mut u32) -> i32 {
    operation(error, || {
        let files = unsafe { Files::read(input)? };
        match mode {
            0 => files.restore(),
            1 => {
                let _ = files.finalize();
                Ok(())
            }
            2 => {
                let _ = files.incomplete(&files.paths().cloned().collect::<Vec<_>>());
                Ok(())
            }
            3 => {
                let path = files.journal(false);
                if no_reparse(&path).is_ok() {
                    let _ = remove(&path);
                }
                Ok(())
            }
            _ => Err((INVALID, 0)),
        }
    })
}

// 파일 크기 검증과 연결 지점 검사를 관리 코드에서 다시 구현하지 않게 합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_expected(
    input: Paths,
    video: i64,
    audio: i64,
    output: *mut u32,
    error: *mut u32,
) -> i32 {
    operation(error, || {
        if !aligned(output) {
            return Err((INVALID, 0));
        }
        let files = unsafe { Files::read(input)? };
        files.validate()?;
        unsafe {
            *output = u32::from(files.expected(video, audio));
        }
        Ok(())
    })
}

// 저장소 루트·기록·원본에 같은 연결 지점 차단 규칙을 적용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_no_reparse(value: Range<u16>, error: *mut u32) -> i32 {
    operation(error, || no_reparse(&unsafe { path(value)? }))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    // 복사의 첫 청크 기록 뒤에 취소를 발생시켜 부분 파일 정리 경로를 확인합니다.
    extern "C" fn cancel_after_chunk(context: usize) -> i32 {
        let calls = unsafe { &*(context as *const AtomicUsize) };
        i32::from(calls.fetch_add(1, Ordering::SeqCst) >= 2)
    }

    // 복사 도중 취소해도 원본 바이트를 유지하고 현재 작업의 복사본·저널만 제거합니다.
    #[test]
    fn cancelled_copy_removes_partial_owned_output() {
        let id = unsafe { windows::Win32::System::Com::CoCreateGuid() }.unwrap();
        let root = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../artifacts/migration/library-files/native-tests")
            .join(format!("{:032x}", id.to_u128()));
        fs::create_dir_all(&root).unwrap();
        let source = root.join("source.mkv");
        let bytes = vec![123u8; 200_000];
        fs::write(&source, &bytes).unwrap();
        let directory = root.join("0123456789abcdef0123456789abcdef");
        fs::create_dir(&directory).unwrap();
        let video = directory.join("video.mkv");
        fs::write(directory.join(".import.json"), b"{}").unwrap();
        let mut state = State {
            files: Files {
                directory: directory.clone(),
                video: video.clone(),
                audio: None,
            },
            deleting: false,
            armed: true,
            committed: false,
            created: vec![],
            moved: vec![],
        };
        let calls = AtomicUsize::new(0);
        assert_eq!(
            state.copy(
                &source,
                &video,
                Some(cancel_after_chunk),
                &calls as *const _ as usize
            ),
            Err((crate::CANCELLED, 0))
        );
        assert_eq!(fs::metadata(&video).unwrap().len(), 65_536);
        drop(state);
        assert!(!directory.exists());
        assert_eq!(fs::read(&source).unwrap(), bytes);
        fs::remove_file(source).unwrap();
        fs::remove_dir(root).unwrap();
    }
}
