use crate::{
    ALLOCATION, INVALID, atomic_file, boundary,
    library_files::{no_reparse, same_path},
    placement_group::aligned,
    timeline_selection::Range,
};
use std::{
    ffi::{OsStr, OsString},
    os::windows::ffi::{OsStrExt, OsStringExt},
    path::{Path, PathBuf},
    sync::Mutex,
};

type Failure = (i32, u32);
type Result<T> = std::result::Result<T, Failure>;

#[repr(C)]
#[derive(Clone, Copy, PartialEq)]
pub struct Identity {
    pub bytes: [u8; 16],
}
pub struct Roots(Mutex<State>);
pub struct Text(Vec<u16>);
struct State {
    library: Identity,
    default_root: PathBuf,
    roots: Vec<PathBuf>,
}

// .NET Guid의 메모리 순서를 기존 소유 폴더의 소문자 N 형식으로 바꿉니다.
fn guid_name(id: Identity) -> String {
    const ORDER: [usize; 16] = [3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15];
    const HEX: &[u8] = b"0123456789abcdef";
    let mut name = String::with_capacity(32);
    for index in ORDER {
        let byte = id.bytes[index];
        name.push(HEX[(byte >> 4) as usize] as char);
        name.push(HEX[(byte & 15) as usize] as char);
    }
    name
}

// 소유 정보의 원래 문자열을 정규화하지 않고 그대로 비교할 수 있게 읽습니다.
unsafe fn raw_path(value: Range<u16>) -> Result<PathBuf> {
    let text = unsafe { value.read() }.map_err(|code| (code, 0))?;
    if text.is_empty() || text.contains(&0) {
        return Err((251, 0));
    }
    Ok(PathBuf::from(OsString::from_wide(text)))
}

// 결과 경로를 널 구분 UTF-16으로 복사하여 파일명과 등록 순서를 보존합니다.
fn text_paths<'a>(paths: impl IntoIterator<Item = &'a PathBuf>) -> Result<Text> {
    let mut text = Vec::new();
    for path in paths {
        let count = path.as_os_str().encode_wide().count();
        text.try_reserve(count.checked_add(1).ok_or((INVALID, 0))?)
            .map_err(|_| (ALLOCATION, 0))?;
        text.extend(path.as_os_str().encode_wide());
        text.push(0);
    }
    Ok(Text(text))
}

impl State {
    // 기본 보관소 또는 현재 카탈로그 식별자 전용 하위 폴더만 허용합니다.
    fn validate_root(&self, path: &Path) -> Result<()> {
        if !path.is_absolute() {
            return Err((251, 0));
        }
        if same_path(path, &self.default_root) {
            return Ok(());
        }
        let name = guid_name(self.library);
        if !path
            .file_name()
            .is_some_and(|part| same_path(Path::new(part), Path::new(&name)))
            || path.parent().and_then(Path::file_name) != Some(OsStr::new("EzShotRecordings"))
        {
            return Err((252, 0));
        }
        Ok(())
    }

    // Windows의 대소문자 비교로 같은 관리 루트의 중복 등록을 막습니다.
    fn contains(&self, path: &Path) -> bool {
        self.roots.iter().any(|root| same_path(root, path))
    }

    // 등록된 루트와 정확한 원본 식별자 폴더 안의 직접 자식만 관리 원본으로 허용합니다.
    fn validate_asset(&self, id: Identity, video: &Path, audio: Option<&Path>) -> Result<()> {
        let root = video.parent().and_then(Path::parent).ok_or((254, 0))?;
        if !self.contains(root) {
            return Err((254, 0));
        }
        let directory = root.join(guid_name(id));
        for (path, stem) in
            std::iter::once((video, "video")).chain(audio.map(|path| (path, "audio")))
        {
            if !path
                .parent()
                .is_some_and(|parent| same_path(parent, &directory))
                || path.file_stem() != Some(OsStr::new(stem))
            {
                return Err((255, 0));
            }
            no_reparse(path)?;
        }
        Ok(())
    }

    // 루트 변경·소유 검사·경로 계획을 한 상태에서 수행하고 파일 삭제는 수행하지 않습니다.
    unsafe fn command(
        &mut self,
        mode: u32,
        id: Identity,
        flags: u32,
        first: Range<u16>,
        second: Range<u16>,
        cancellation: (crate::Cancel, usize),
    ) -> Result<(Option<Text>, u32)> {
        if mode == 0 {
            if id.bytes == [0; 16] {
                return Err((INVALID, 0));
            }
            let roots = vec![self.default_root.clone()];
            self.library = id;
            self.roots = roots;
            return Ok((None, 0));
        }
        if mode == 8 {
            return Ok((Some(text_paths(&self.roots)?), 0));
        }
        if mode == 12 || mode == 13 {
            let path = PathBuf::from(OsString::from_wide(unsafe { first.read() }.map_err(|status| (status, 0))?));
            return Ok((None, (if mode == 12 { path.is_file() } else { path.is_dir() }) as u32));
        }
        let path = unsafe { raw_path(first)? };
        let mut value = 0;
        let mut text = None;
        match mode {
            11 => std::fs::create_dir_all(&path).map_err(io_failure)?,
            14 => {
                std::fs::copy(&path, unsafe { raw_path(second)? }).map_err(io_failure)?;
            }
            15 | 16 => {
                let mut paths = Vec::new();
                for entry in std::fs::read_dir(&path).map_err(io_failure)? {
                    crate::check_cancel(cancellation.0, cancellation.1).map_err(|status| (status, 0))?;
                    let entry = entry.map_err(io_failure)?;
                    let candidate = entry.path();
                    if (mode == 15 && candidate.is_dir())
                        || (mode == 16 && candidate.is_file() && candidate.extension().is_some_and(|extension| same_path(Path::new(extension), Path::new("json")))) {
                        paths.push(candidate);
                    }
                }
                text = Some(text_paths(&paths)?);
            }
            17 => {
                no_reparse(&path)?;
                if path.is_dir() && !path.join(".ezshot-owner.json").is_file()
                    && !same_path(&path, &self.default_root)
                    && std::fs::read_dir(&path).map_err(io_failure)?.next().transpose().map_err(io_failure)?.is_some() {
                    return Err((258, 0));
                }
            }
            18 => {
                if id != self.library { return Err((259, 0)); }
            }
            1 => {
                self.validate_root(&path)?;
                if !self.contains(&path) {
                    self.roots.try_reserve(1).map_err(|_| (ALLOCATION, 0))?;
                    self.roots.push(path);
                }
            }
            2 => self.validate_root(&path)?,
            3 => value = self.contains(&path) as u32,
            4 => {
                if !path.is_absolute() {
                    return Err((251, 0));
                }
                let target = if self.contains(&path) {
                    path
                } else {
                    path.join("EzShotRecordings").join(guid_name(self.library))
                };
                text = Some(text_paths([&target])?);
            }
            5 => {
                self.validate_root(&path)?;
                no_reparse(&path)?;
                if !path.is_dir() {
                    if flags != 0 {
                        return Err((253, 0));
                    }
                } else {
                    value = (!same_path(&path, &self.default_root)) as u32;
                }
            }
            6 => {
                let audio = if second.length == 0 {
                    None
                } else {
                    Some(unsafe { raw_path(second)? })
                };
                self.validate_asset(id, &path, audio.as_deref())?;
            }
            7 => {
                let expected = unsafe { raw_path(second)? };
                if id != self.library || !same_path(&path, &expected) {
                    return Err((256, 0));
                }
            }
            9 => {
                self.validate_root(&path)?;
                text = Some(text_paths(
                    self.roots
                        .iter()
                        .chain((!self.contains(&path)).then_some(&path)),
                )?);
            }
            10 => {
                self.validate_root(&unsafe { raw_path(second)? })?;
                if !self.contains(&path) {
                    return Err((257, 0));
                }
            }
            _ => return Err((INVALID, 0)),
        }
        Ok((text, value))
    }
}

// 파일 시스템의 원래 Windows 오류를 호출자에게 반환합니다.
fn io_failure(error: std::io::Error) -> Failure {
    (100, error.raw_os_error().unwrap_or(31) as u32)
}

// 기본 루트를 가진 등록 상태를 생성하고 소유 식별자는 설정을 읽은 뒤 지정합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_roots_create(
    root: Range<u16>,
    output: *mut *mut Roots,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let root = unsafe { atomic_file::path(root)? };
        let state = State {
            library: Identity { bytes: [0; 16] },
            roots: vec![root.clone()],
            default_root: root,
        };
        unsafe {
            *output = Box::into_raw(Box::new(Roots(Mutex::new(state))));
        }
        Ok(())
    })
}

// 호출 중에만 입력 문자열을 빌리며 독립 결과의 메모리는 호출자가 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_roots_command(
    handle: *const Roots,
    mode: u32,
    id: Identity,
    flags: u32,
    first: Range<u16>,
    second: Range<u16>,
    cancel: crate::Cancel,
    context: usize,
    output: *mut *mut Text,
    length: *mut usize,
    value: *mut u32,
    error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || !aligned(output)
            || !aligned(length)
            || !aligned(value)
            || !aligned(error)
        {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
            *length = 0;
            *value = 0;
            *error = 0;
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        crate::check_cancel(cancel, context)?;
        let (text, result) = unsafe { state.command(mode, id, flags, first, second, (cancel, context)) }.map_err(
            |(status, code)| {
                unsafe {
                    *error = code;
                }
                status
            },
        )?;
        unsafe {
            *value = result;
            if let Some(text) = text {
                *length = text.0.len();
                *output = Box::into_raw(Box::new(text));
            }
        }
        Ok(())
    })
}

// 독립 UTF-16 결과를 정확한 길이의 호출자 버퍼로 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_roots_text_copy(
    handle: *const Text,
    output: *mut u16,
    length: usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        let text = unsafe { &*handle };
        if text.0.len() != length || (length != 0 && !aligned(output)) {
            return Err(INVALID);
        }
        if length != 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(text.0.as_ptr(), output, length);
            }
        }
        Ok(())
    })
}

// 문자열 결과의 네이티브 소유 메모리를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_roots_text_destroy(handle: *mut Text) -> i32 {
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

// 등록된 루트 상태의 마지막 소유권을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_roots_destroy(handle: *mut Roots) -> i32 {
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
