use crate::{
    paths::{io_error, reject_links, wide_path},
    protocol::{Cancellation, HostResult},
    shared::{CaptureRecord, Shared},
};
use ezshot_native::{
    atomic_file::{self, AtomicFile},
    timeline_selection::Range,
};
use std::{
    fs,
    path::{Path, PathBuf},
    ptr::null_mut,
};
use windows::{
    Win32::{
        Foundation::SYSTEMTIME,
        Security::Cryptography::{
            BCRYPT_ALG_HANDLE, BCRYPT_OPEN_ALGORITHM_PROVIDER_FLAGS, BCRYPT_SHA256_ALGORITHM,
            BCryptCloseAlgorithmProvider, BCryptHash, BCryptOpenAlgorithmProvider,
        },
        System::Time::SystemTimeToTzSpecificLocalTime,
    },
    core::PCWSTR,
};

struct Pending(*mut AtomicFile);
impl Drop for Pending {
    // 불완전한 저장의 임시 파일만 원자 파일 엔진이 해제합니다.
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                atomic_file::ezshot_atomic_file_destroy(self.0);
            }
        }
    }
}

// 경로와 요청의 원자 교체 모드를 고정하고 실제 디스크 오류를 그대로 반환합니다.
pub(super) fn save(
    path: &Path,
    bytes: &[u8],
    overwrite: bool,
    cancel: &Cancellation,
) -> HostResult<()> {
    if !path.is_absolute() || path.file_name().is_none() {
        return Err("이미지 저장 파일 경로가 올바르지 않습니다.".into());
    }
    let wide = wide_path(path)?;
    let path = Range {
        data: wide.as_ptr(),
        length: wide.len() - 1,
    };
    let data = Range {
        data: bytes.as_ptr(),
        length: bytes.len(),
    };
    let (check, context) = cancel.native_parts();
    let mut pending = Pending(null_mut());
    let mut system = 0;
    cancel.check()?;
    let ready =
        unsafe { atomic_file::ezshot_atomic_file_create(path, 0, 0, &mut pending.0, &mut system) };
    status(ready, system, cancel)?;
    let written = unsafe {
        atomic_file::ezshot_atomic_file_write(pending.0, data, check, context, &mut system)
    };
    status(written, system, cancel)?;
    let finished =
        unsafe { atomic_file::ezshot_atomic_file_finish(pending.0, check, context, &mut system) };
    status(finished, system, cancel)?;
    let committed = unsafe {
        atomic_file::ezshot_atomic_file_commit(
            pending.0,
            u32::from(overwrite),
            check,
            context,
            &mut system,
        )
    };
    status(committed, system, cancel)
}

// 취소와 운영체제의 공유 위반을 저장 성공으로 바꾸지 않습니다.
fn status(code: i32, system: u32, cancel: &Cancellation) -> HostResult<()> {
    if code == 0 {
        return Ok(());
    }
    cancel.check()?;
    Err(if system == 0 {
        format!("이미지를 저장하지 못했습니다. ({code})")
    } else {
        io_error(std::io::Error::from_raw_os_error(system as i32))
    })
}

struct Algorithm(BCRYPT_ALG_HANDLE);
impl Drop for Algorithm {
    // SHA-256 공급자의 운영체제 핸들만 반환합니다.
    fn drop(&mut self) {
        let _ = unsafe { BCryptCloseAlgorithmProvider(self.0, 0) };
    }
}

// 기존 Windows 캡처 전송 파일과 같은 CNG SHA-256 키를 계산합니다.
fn sha256(bytes: &[u8]) -> HostResult<String> {
    let mut handle = BCRYPT_ALG_HANDLE::default();
    unsafe {
        BCryptOpenAlgorithmProvider(
            &mut handle,
            BCRYPT_SHA256_ALGORITHM,
            PCWSTR::null(),
            BCRYPT_OPEN_ALGORITHM_PROVIDER_FLAGS(0),
        )
    }
    .ok()
    .map_err(|error| error.to_string())?;
    let algorithm = Algorithm(handle);
    let mut hash = [0u8; 32];
    unsafe { BCryptHash(algorithm.0, None, bytes, &mut hash) }
        .ok()
        .map_err(|error| error.to_string())?;
    Ok(hash.iter().map(|byte| format!("{byte:02X}")).collect())
}

// 기존 캡처 PNG 또는 편집된 PNG의 공유 바이트를 선택합니다.
pub(super) fn display(record: &CaptureRecord) -> &[u8] {
    record.edited_png.as_deref().unwrap_or(&record.png)
}

// 캡처 기록의 시각을 사용자의 지역 시각으로 바꾸고 읽을 수 없으면 비워 둡니다.
fn local_time(record: &CaptureRecord) -> Option<SYSTEMTIME> {
    let digits: Vec<u16> = record
        .captured_at
        .bytes()
        .filter(u8::is_ascii_digit)
        .take(14)
        .map(|digit| u16::from(digit - b'0'))
        .collect();
    if digits.len() != 14 {
        return None;
    }
    let part = |from: usize, to: usize| digits[from..to].iter().fold(0, |value, digit| value * 10 + digit);
    let mut time = SYSTEMTIME {
        wYear: part(0, 4),
        wMonth: part(4, 6),
        wDay: part(6, 8),
        wHour: part(8, 10),
        wMinute: part(10, 12),
        wSecond: part(12, 14),
        ..Default::default()
    };
    // UTC로 기록한 캡처 시각만 지역 시간으로 바꾸고 변환할 수 없으면 기록값을 유지합니다.
    if record.captured_at.ends_with('Z') {
        let mut local = SYSTEMTIME::default();
        if unsafe { SystemTimeToTzSpecificLocalTime(None, &time, &mut local) }.is_ok() {
            time = local;
        }
    }
    Some(time)
}

// 최근 캡처 목록에 보일 지역 날짜와 시각이며 형식을 모르면 기록값을 그대로 보입니다.
pub(super) fn date(record: &CaptureRecord) -> String {
    local_time(record).map_or_else(
        || record.captured_at.clone(),
        |time| {
            format!(
                "{:04}-{:02}-{:02} {:02}:{:02}:{:02}",
                time.wYear, time.wMonth, time.wDay, time.wHour, time.wMinute, time.wSecond
            )
        },
    )
}

// 전달용 파일명의 지역 시각에는 유니코드나 경로 구분자를 넣지 않습니다.
fn stamp(record: &CaptureRecord) -> String {
    let time = local_time(record).unwrap_or_default();
    format!(
        "{:04}{:02}{:02}_{:02}{:02}{:02}",
        time.wYear, time.wMonth, time.wDay, time.wHour, time.wMinute, time.wSecond
    )
}

// 폴더 저장 파일명은 영상 내보내기와 같은 지역 날짜·시·분 형식을 사용합니다.
pub(super) fn save_name(record: &CaptureRecord) -> String {
    let time = local_time(record).unwrap_or_default();
    format!(
        "{:04}-{:02}-{:02}_{:02}-{:02}",
        time.wYear, time.wMonth, time.wDay, time.wHour, time.wMinute
    )
}

// 같은 사용자·부팅의 전송 파일을 재사용하고 오래된 프로그램 소유 파일만 정리합니다.
pub(super) fn prepare(
    shared: &Shared,
    records: &[CaptureRecord],
    cancel: &Cancellation,
) -> HostResult<Vec<PathBuf>> {
    let root = shared.config_root.join("Transfer");
    reject_links(&root)?;
    fs::create_dir_all(&root).map_err(io_error)?;
    let boot = crate::win::boot_identity()?;
    let identity = sha256(boot.as_bytes())?;
    let folder = root.join(&identity[..32]);
    reject_links(&folder)?;
    fs::create_dir_all(&folder).map_err(io_error)?;
    for entry in fs::read_dir(&root).map_err(io_error)? {
        cancel.check()?;
        let entry = entry.map_err(io_error)?;
        let name = entry.file_name().to_string_lossy().into_owned();
        if name == identity[..32]
            || name.len() != 32
            || !name.bytes().all(|b| b.is_ascii_hexdigit())
            || !entry.file_type().map_err(io_error)?.is_dir()
        {
            continue;
        }
        reject_links(&entry.path())?;
        for file in fs::read_dir(entry.path()).map_err(io_error)? {
            let file = file.map_err(io_error)?;
            let path = file.path();
            let Some(name) = path.file_name().and_then(|value| value.to_str()) else {
                continue;
            };
            if transfer_name(name) && file.file_type().map_err(io_error)?.is_file() {
                reject_links(&path)?;
                match fs::remove_file(&path) {
                    Ok(()) => {}
                    Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
                    Err(error) => return Err(io_error(error)),
                }
            }
        }
        if fs::read_dir(entry.path())
            .map_err(io_error)?
            .next()
            .is_none()
        {
            fs::remove_dir(entry.path()).map_err(io_error)?;
        }
    }

    let mut paths = Vec::new();
    for record in records {
        cancel.check()?;
        let data = display(record);
        let hash = sha256(data)?;
        let key = sha256(format!("{}:{hash}", record.id.replace('-', "")).as_bytes())?;
        let path = folder.join(format!("EzShot_{}_{key}.png", stamp(record)));
        if wide_path(&path)?.len() > 260 {
            return Err("캡처 전달 경로가 Windows 길이 한도를 초과했습니다.".into());
        }
        reject_links(&path)?;
        if path.exists() {
            let Some(bytes) = crate::paths::bounded_read(&path, data.len())? else {
                return Err("전달용 이미지가 외부에서 변경되었습니다.".into());
            };
            if sha256(&bytes)? != hash {
                return Err("전달용 이미지가 외부에서 변경되었습니다.".into());
            }
        } else {
            save(&path, data, false, cancel)?;
        }
        paths.push(path);
    }
    Ok(paths)
}

// 정해진 캡처 시각과 해시를 가진 프로그램 소유 PNG만 부팅 청소 대상으로 삼습니다.
fn transfer_name(name: &str) -> bool {
    let Some(name) = name
        .strip_prefix("EzShot_")
        .and_then(|name| name.strip_suffix(".png"))
    else {
        return false;
    };
    if name.len() != 80 || !name.is_ascii() {
        return false;
    }
    name.as_bytes()[8] == b'_'
        && name.as_bytes()[15] == b'_'
        && name[..8].bytes().all(|b| b.is_ascii_digit())
        && name[9..15].bytes().all(|b| b.is_ascii_digit())
        && name[16..].bytes().all(|b| b.is_ascii_hexdigit())
}
