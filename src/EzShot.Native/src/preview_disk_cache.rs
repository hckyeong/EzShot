use crate::{
    INVALID, atomic_file, boundary, library_files::same_path, placement_group::aligned,
    timeline_selection::Range,
};
use std::{
    ffi::OsString,
    fs::{self, File, Metadata, OpenOptions},
    io,
    os::windows::{
        ffi::OsStringExt,
        fs::{MetadataExt, OpenOptionsExt},
        io::AsRawHandle,
    },
    path::{Path, PathBuf},
    sync::{Arc, Mutex, MutexGuard},
    time::SystemTime,
};
use windows::{
    Win32::{
        Foundation::HANDLE,
        Storage::FileSystem::{
            DELETE, FILE_ATTRIBUTE_DIRECTORY, FILE_ATTRIBUTE_REPARSE_POINT, FILE_DISPOSITION_INFO,
            FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES,
            FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE, FILE_WRITE_ATTRIBUTES,
            FileDispositionInfo, GetDiskFreeSpaceExW, SetFileInformationByHandle,
        },
        System::Com::CoCreateGuid,
    },
    core::PCWSTR,
};

pub mod key;
mod waveform;

type Failure = (i32, u32);
type Result<T> = std::result::Result<T, Failure>;
const INVALID_INPUT: Failure = (INVALID, 0);
const MISSING_LEASE: Failure = (285, 0);
const NO_SPACE: Failure = (286, 0);
const EMPTY_AUDIO: Failure = (287, 0);
const ESTIMATE_OVERFLOW: Failure = (288, 0);
const IO: i32 = 100;
const CACHE_LIMIT: i128 = 2 * 1024 * 1024 * 1024;

pub struct Cache(Arc<Mutex<State>>);

pub struct Lease {
    cache: Arc<Mutex<State>>,
    path: Mutex<Option<PathBuf>>,
}

struct State {
    root: PathBuf,
    leases: Vec<(PathBuf, usize)>,
}

pub struct Job {
    cache: Arc<Mutex<State>>,
    kind: Kind,
    target: PathBuf,
    pending: Option<PathBuf>,
    directory: Option<PathBuf>,
}

#[derive(Clone, Copy)]
enum Kind {
    Preview,
    Thumbnail,
    Audio,
    Waveform,
}

struct Entry {
    path: PathBuf,
    metadata: Metadata,
}

// 파일 시스템 오류를 기존 Windows 오류 변환기로 넘깁니다.
fn io_error(error: io::Error) -> Failure {
    (IO, error.raw_os_error().unwrap_or(31) as u32)
}

// 직접 호출한 Windows API의 시스템 오류 번호를 보존합니다.
fn windows_error(error: windows::core::Error) -> Failure {
    (IO, error.code().0 as u32 & 0xffff)
}

// 호출 중 빌린 절대 경로를 UTF-16 손실 없이 보관합니다.
fn path(text: &[u16]) -> Result<PathBuf> {
    let path = PathBuf::from(OsString::from_wide(text));
    if !path.is_absolute() || text.contains(&0) {
        return Err(INVALID_INPUT);
    }
    Ok(path)
}

// 포인터 오류·운영체제 오류를 기존 ABI 상태와 별도 오류 코드로 전달합니다.
fn with_error(error: *mut u32, action: impl FnOnce() -> Result<()>) -> i32 {
    boundary(|| {
        if !aligned(error) {
            return Err(INVALID);
        }
        match action() {
            Ok(()) => {
                unsafe { *error = 0 };
                Ok(())
            }
            Err((status, system)) => {
                unsafe { *error = system };
                Err(status)
            }
        }
    })
}

// .NET 파일 정보와 같은 속성으로 링크 자체의 길이와 수정 시각을 읽습니다.
fn file_metadata(path: &Path) -> Option<Metadata> {
    fs::symlink_metadata(path).ok().filter(is_file)
}

// 디렉터리 속성으로 Windows에서 파일을 판별합니다.
fn is_file(metadata: &Metadata) -> bool {
    metadata.file_attributes() & FILE_ATTRIBUTE_DIRECTORY.0 == 0
}

// 링크와 연결 지점을 가리키는 Windows 파일 속성을 확인합니다.
fn is_reparse(metadata: &Metadata) -> bool {
    metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT.0 != 0
}

// 캐시 파일명은 소문자 SHA-256 문자열만 허용합니다.
fn is_key(name: &str) -> bool {
    name.len() == 64
        && name
            .bytes()
            .all(|byte| matches!(byte, b'0'..=b'9' | b'a'..=b'f'))
}

// 미리보기 영상과 혼합 오디오의 확장자를 Windows 비교 방식으로 확인합니다.
fn is_evictable(path: &Path) -> bool {
    path.file_stem()
        .and_then(|name| name.to_str())
        .is_some_and(is_key)
        && path.extension().is_some_and(|ext| {
            let ext = Path::new(ext);
            same_path(ext, Path::new("mp4")) || same_path(ext, Path::new("wav"))
        })
}

// 캐시 폴더의 실제 볼륨에서 현재 사용자에게 남은 공간을 조회합니다.
fn free_space(root: &Path) -> Result<i128> {
    let mut directory = atomic_file::wide(root);
    if directory.get(directory.len() - 2) != Some(&92) {
        directory.insert(directory.len() - 1, 92);
    }
    let mut available = 0;
    unsafe { GetDiskFreeSpaceExW(PCWSTR(directory.as_ptr()), Some(&mut available), None, None) }
        .map_err(windows_error)?;
    Ok(i128::from(available))
}

// 현재 파일의 수정 시각을 갱신하기 위한 권한만 요청합니다.
fn touch(path: &Path) -> Result<()> {
    OpenOptions::new()
        .access_mode(FILE_WRITE_ATTRIBUTES.0)
        .open(path)
        .and_then(|file| file.set_modified(SystemTime::now()))
        .map_err(io_error)
}

// 확인한 파일 핸들에만 삭제를 표시하여 경로가 바뀌어도 재분석점을 지우지 않습니다.
fn remove_regular_file(path: &Path) -> Option<u64> {
    let file = OpenOptions::new()
        .access_mode((DELETE | FILE_READ_ATTRIBUTES).0)
        .share_mode((FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE).0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0)
        .open(path)
        .ok()?;
    let metadata = file.metadata().ok()?;
    if !is_file(&metadata) || is_reparse(&metadata) {
        return None;
    }
    let delete = FILE_DISPOSITION_INFO { DeleteFile: true };
    unsafe {
        SetFileInformationByHandle(
            HANDLE(file.as_raw_handle()),
            FileDispositionInfo,
            (&raw const delete).cast(),
            size_of::<FILE_DISPOSITION_INFO>() as u32,
        )
    }
    .ok()?;
    Some(metadata.len())
}

impl Cache {
    // 사용권과 정리 작업을 함께 보호하는 상태를 잠급니다.
    fn lock(cache: &Mutex<State>) -> Result<MutexGuard<'_, State>> {
        cache.lock().map_err(|_| (crate::PANIC, 0))
    }
}

impl State {
    // 삭제 공유를 제외한 루트 핸들을 유지하여 정리 중 연결 지점으로 바뀌는 일을 방지합니다.
    fn open_trim_root(&self) -> Option<File> {
        let root = OpenOptions::new()
            .access_mode(FILE_READ_ATTRIBUTES.0)
            .share_mode((FILE_SHARE_READ | FILE_SHARE_WRITE).0)
            .custom_flags((FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT).0)
            .open(&self.root)
            .ok()?;
        let metadata = root.metadata().ok()?;
        (!is_file(&metadata) && !is_reparse(&metadata)).then_some(root)
    }

    // 직접 자식 중 기존 캐시 파일 형식에 해당하는 항목만 수집합니다.
    fn entries(&self) -> Result<Vec<Entry>> {
        let mut files = Vec::new();
        for file in fs::read_dir(&self.root).map_err(io_error)? {
            let file = file.map_err(io_error)?;
            let path = file.path();
            if is_evictable(&path) {
                let metadata = file.metadata().map_err(io_error)?;
                if is_file(&metadata) {
                    files.push(Entry { path, metadata });
                }
            }
        }
        Ok(files)
    }

    // 활성 사용권과 보호 대상은 유지하고 가장 오래된 완성 파일부터 삭제합니다.
    fn trim(&self, protected: Option<&Path>, byte_limit: i128) -> Result<()> {
        let Some(_root) = self.open_trim_root() else {
            return Ok(());
        };
        let mut entries = self.entries()?;
        entries.sort_by_key(|file| file.metadata.last_write_time());
        let protected = protected.or_else(|| entries.last().map(|file| file.path.as_path()));
        let mut total = entries
            .iter()
            .map(|file| i128::from(file.metadata.len()))
            .sum::<i128>();
        for file in &entries {
            if total <= byte_limit {
                break;
            }
            if is_reparse(&file.metadata)
                || protected.is_some_and(|path| same_path(&file.path, path))
                || self
                    .leases
                    .iter()
                    .any(|(path, _)| same_path(path, &file.path))
            {
                continue;
            }
            if let Some(length) = remove_regular_file(&file.path) {
                total -= i128::from(length);
            }
        }
        Ok(())
    }

    // 상한 정리 후 사용자 가용 공간을 두 번 확인하고 필요한 여유분만 회수합니다.
    fn prepare_space(&self, target: &Path, seconds: f64, rate: f64) -> Result<()> {
        self.trim(Some(target), CACHE_LIMIT)?;
        let estimate = (seconds * rate).ceil();
        if !estimate.is_finite() || estimate < 0.0 || estimate >= i64::MAX as f64 {
            return Err(ESTIMATE_OVERFLOW);
        }
        let estimate = i128::from(
            (estimate as i64)
                .checked_add(16 * 1024 * 1024)
                .ok_or(ESTIMATE_OVERFLOW)?,
        );
        let available = free_space(&self.root)?;
        if available < estimate {
            if let Some(_root) = self.open_trim_root() {
                let total = self
                    .entries()?
                    .iter()
                    .map(|file| i128::from(file.metadata.len()))
                    .sum::<i128>();
                let deficit = (estimate - free_space(&self.root)?).max(0);
                if deficit > 0 {
                    self.trim(Some(target), (total - deficit).max(0))?;
                }
            }
            if free_space(&self.root)? < estimate {
                return Err(NO_SPACE);
            }
        }
        Ok(())
    }
}

impl Lease {
    // 사용권 개수를 한 번만 감소시키고 명시 반환에서는 정리 중 발생한 오류를 전달합니다.
    fn release(&self) -> Result<()> {
        let mut path = self.path.lock().map_err(|_| (crate::PANIC, 0))?;
        let Some(path) = path.take() else {
            return Ok(());
        };
        let mut state = Cache::lock(&self.cache)?;
        let index = state
            .leases
            .iter()
            .position(|(value, _)| same_path(value, &path))
            .ok_or(INVALID_INPUT)?;
        state.leases[index].1 -= 1;
        if state.leases[index].1 == 0 {
            state.leases.swap_remove(index);
        }
        state.trim(None, CACHE_LIMIT)
    }
}

impl Drop for Lease {
    // 최종화 경로에서 남아 있는 사용권을 반환합니다.
    fn drop(&mut self) {
        let _ = self.release();
    }
}

impl Job {
    // 캐시 적중, 공간 확보, 작업 경로 선택을 같은 캐시 상태에서 처리합니다.
    fn begin(cache: &Cache, kind: Kind, key: &str, seconds: f64) -> Result<Self> {
        let state = Cache::lock(&cache.0)?;
        fs::create_dir_all(&state.root).map_err(io_error)?;
        let (extension, rate) = match kind {
            Kind::Preview => ("mp4", Some(530_000.0)),
            Kind::Audio => ("wav", Some(1_000_000.0)),
            Kind::Thumbnail => ("thumbnail.png", None),
            Kind::Waveform => ("waveform.json", None),
        };
        let target = state.root.join(format!("{key}.{extension}"));
        let mut job = Job {
            cache: Arc::clone(&cache.0),
            kind,
            target,
            pending: None,
            directory: None,
        };
        if !matches!(kind, Kind::Waveform)
            && file_metadata(&job.target).is_some_and(|metadata| metadata.len() > 0)
        {
            if rate.is_some() {
                touch(&job.target)?;
                state.trim(Some(&job.target), CACHE_LIMIT)?;
            }
            return Ok(job);
        }
        if let Some(rate) = rate {
            state.prepare_space(&job.target, seconds, rate)?;
        }
        let id = unsafe { CoCreateGuid() }.map_err(windows_error)?.to_u128();
        job.pending = Some(match kind {
            Kind::Preview => state.root.join(format!("{key}.{id:032x}.mp4")),
            Kind::Thumbnail => state.root.join(format!("{key}.{id:032x}.png")),
            Kind::Waveform => state.root.join(format!("{key}.{id:032x}.json")),
            Kind::Audio => {
                let directory = state.root.join(format!(".ezshot-export-{id:032x}"));
                fs::create_dir(&directory).map_err(io_error)?;
                let pending = directory.join("result.wav");
                job.directory = Some(directory);
                pending
            }
        });
        Ok(job)
    }

    // 완성된 혼합 오디오가 실제로 기록되었는지 확인합니다.
    fn validate_audio(&self) -> Result<()> {
        let pending = self.pending.as_deref().ok_or(INVALID_INPUT)?;
        if !matches!(self.kind, Kind::Audio) {
            return Err(INVALID_INPUT);
        }
        if !file_metadata(pending).is_some_and(|metadata| metadata.len() > 0) {
            return Err(EMPTY_AUDIO);
        }
        Ok(())
    }

    // 같은 볼륨에서 완성 파일을 교체하고 캐시 상한을 적용합니다.
    fn publish(&self) -> Result<()> {
        let pending = self.pending.as_ref().ok_or(INVALID_INPUT)?;
        let state = Cache::lock(&self.cache)?;
        fs::rename(pending, &self.target).map_err(io_error)?;
        if matches!(self.kind, Kind::Preview | Kind::Audio) {
            state.trim(Some(&self.target), CACHE_LIMIT)?;
        }
        Ok(())
    }

    // 이 작업의 직접 임시 파일 또는 혼합 오디오 작업 폴더를 정리합니다.
    fn cleanup(&self) -> Result<()> {
        if let Some(directory) = &self.directory {
            if fs::symlink_metadata(directory).is_ok_and(|metadata| !is_reparse(&metadata)) {
                let cleanup = || -> io::Result<()> {
                    for file in fs::read_dir(directory)? {
                        let file = file?;
                        if is_file(&fs::symlink_metadata(file.path())?) {
                            fs::remove_file(file.path())?;
                        }
                    }
                    fs::remove_dir(directory)
                };
                let _ = cleanup();
            }
        } else if let Some(pending) = self
            .pending
            .as_ref()
            .filter(|path| file_metadata(path).is_some())
        {
            fs::remove_file(pending).map_err(io_error)?;
        }
        Ok(())
    }
}

impl Drop for Job {
    // 관리 호출이 중단되어도 이 작업의 임시 파일을 가능한 범위에서 회수합니다.
    fn drop(&mut self) {
        let _ = self.cleanup();
    }
}

// Rust가 미리보기 캐시 루트와 사용권 상태를 소유합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_create(
    root: Range<u16>,
    output: *mut *mut Cache,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let root = path(unsafe { root.read()? }).map_err(|failure| failure.0)?;
        let state = State {
            root,
            leases: Vec::new(),
        };
        unsafe { *output = Box::into_raw(Box::new(Cache(Arc::new(Mutex::new(state))))) };
        Ok(())
    })
}

// 서비스 핸들을 닫아도 이미 발급한 사용권과 작업의 상태는 유지됩니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_destroy(cache: *mut Cache) -> i32 {
    boundary(|| {
        if !aligned(cache) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(cache) });
        Ok(())
    })
}

// 같은 파일을 사용하는 각 호출에 독립 사용권을 발급합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_acquire(
    cache: *const Cache,
    file: Range<u16>,
    output: *mut *mut Lease,
) -> i32 {
    boundary(|| {
        if !aligned(cache) || !aligned(output) {
            return Err(INVALID);
        }
        let file = path(unsafe { file.read()? }).map_err(|failure| failure.0)?;
        let cache = unsafe { &*cache };
        let mut state = Cache::lock(&cache.0).map_err(|failure| failure.0)?;
        if !file
            .parent()
            .is_some_and(|parent| same_path(parent, &state.root))
            || !is_evictable(&file)
            || file_metadata(&file).is_none()
        {
            return Err(MISSING_LEASE.0);
        }
        if let Some((_, count)) = state
            .leases
            .iter_mut()
            .find(|(path, _)| same_path(path, &file))
        {
            *count = count.checked_add(1).ok_or(INVALID)?;
        } else {
            state.leases.push((file.clone(), 1));
        }
        unsafe {
            *output = Box::into_raw(Box::new(Lease {
                cache: Arc::clone(&cache.0),
                path: Mutex::new(Some(file)),
            }))
        };
        Ok(())
    })
}

// 명시적으로 사용권을 반환하고 디스크 정리 오류를 호출자에게 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_release(lease: *const Lease, error: *mut u32) -> i32 {
    with_error(error, || {
        if !aligned(lease) {
            return Err(INVALID_INPUT);
        }
        unsafe { &*lease }.release()
    })
}

// 네이티브 사용권 메모리를 반환하고 최종화 시 활성 사용권을 정리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_lease_destroy(lease: *mut Lease) -> i32 {
    boundary(|| {
        if !aligned(lease) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(lease) });
        Ok(())
    })
}

// 정리 요청의 보호 경로를 그대로 비교하고 지정된 상한을 적용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_trim(
    cache: *const Cache,
    protected: Range<u16>,
    limit: i64,
    error: *mut u32,
) -> i32 {
    with_error(error, || {
        if !aligned(cache) {
            return Err(INVALID_INPUT);
        }
        let protected = unsafe { protected.read() }.map_err(|status| (status, 0))?;
        let protected =
            (!protected.is_empty()).then(|| PathBuf::from(OsString::from_wide(protected)));
        Cache::lock(&unsafe { &*cache }.0)?.trim(protected.as_deref(), i128::from(limit))
    })
}

#[repr(C)]
pub struct JobPaths {
    pub target: usize,
    pub pending: usize,
}

// 캐시 확인을 마친 작업의 소유권과 복사할 경로 길이를 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_begin(
    cache: *const Cache,
    kind: u32,
    key: Range<u16>,
    seconds: f64,
    output: *mut *mut Job,
    paths: *mut JobPaths,
    error: *mut u32,
) -> i32 {
    use std::os::windows::ffi::OsStrExt;
    with_error(error, || {
        if !aligned(cache) || !aligned(output) || !aligned(paths) {
            return Err(INVALID_INPUT);
        }
        let kind = match kind {
            0 => Kind::Preview,
            1 => Kind::Thumbnail,
            2 => Kind::Audio,
            3 => Kind::Waveform,
            _ => return Err(INVALID_INPUT),
        };
        let key = String::from_utf16(unsafe { key.read() }.map_err(|status| (status, 0))?)
            .map_err(|_| INVALID_INPUT)?;
        if !is_key(&key) {
            return Err(INVALID_INPUT);
        }
        let job = Job::begin(unsafe { &*cache }, kind, &key, seconds)?;
        unsafe {
            *paths = JobPaths {
                target: job.target.as_os_str().encode_wide().count(),
                pending: job
                    .pending
                    .as_ref()
                    .map_or(0, |path| path.as_os_str().encode_wide().count()),
            };
            *output = Box::into_raw(Box::new(job));
        }
        Ok(())
    })
}

// 경로 버퍼가 맞는 크기인지 확인하고 UTF-16 코드 단위를 그대로 복사합니다.
fn copy_path(path: Option<&Path>, output: *mut u16, length: usize) -> std::result::Result<(), i32> {
    use std::os::windows::ffi::OsStrExt;
    let text = path
        .into_iter()
        .flat_map(|value| value.as_os_str().encode_wide());
    if text.clone().count() != length || (length != 0 && !aligned(output)) {
        return Err(INVALID);
    }
    for (index, unit) in text.enumerate() {
        unsafe { output.add(index).write(unit) };
    }
    Ok(())
}

// 작업 핸들이 보관한 대상과 임시 경로를 관리 문자열 버퍼에 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_job_paths(
    job: *const Job,
    target: *mut u16,
    target_length: usize,
    pending: *mut u16,
    pending_length: usize,
) -> i32 {
    boundary(|| {
        if !aligned(job) {
            return Err(INVALID);
        }
        let job = unsafe { &*job };
        copy_path(Some(&job.target), target, target_length)?;
        copy_path(job.pending.as_deref(), pending, pending_length)
    })
}

// 렌더러가 기록한 결과의 검증·게시·정리를 작업 소유권 안에서 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_job_command(
    job: *const Job,
    mode: u32,
    error: *mut u32,
) -> i32 {
    with_error(error, || {
        if !aligned(job) {
            return Err(INVALID_INPUT);
        }
        let job = unsafe { &*job };
        match mode {
            0 => job.validate_audio(),
            1 => job.publish(),
            2 => job.cleanup(),
            _ => Err(INVALID_INPUT),
        }
    })
}

// 미리보기 작업 핸들을 닫고 남은 임시 파일을 회수합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_job_destroy(job: *mut Job) -> i32 {
    boundary(|| {
        if !aligned(job) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(job) });
        Ok(())
    })
}

// 파형 분석 전에 원본 파일의 바이트 유무를 읽고 누락 파일은 오류로 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_has_audio(
    source: Range<u16>,
    output: *mut u32,
    error: *mut u32,
) -> i32 {
    with_error(error, || {
        if !aligned(output) {
            return Err(INVALID_INPUT);
        }
        let path = path(unsafe { source.read() }.map_err(|status| (status, 0))?)?;
        let metadata = fs::symlink_metadata(path).map_err(io_error)?;
        if !is_file(&metadata) {
            return Err((IO, 2));
        }
        unsafe { *output = u32::from(metadata.len() > 0) };
        Ok(())
    })
}
