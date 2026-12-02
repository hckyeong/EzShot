use crate::protocol::{Cancellation, HostResult};
use ezshot_native::{atomic_file::*, timeline_selection::Range};
use serde_json::Value;
use std::{
    fs,
    io::{ErrorKind, Read},
    os::windows::ffi::OsStrExt,
    path::{Path, PathBuf},
};
use windows::{
    Win32::{
        Foundation::{
            CloseHandle, ERROR_ALREADY_EXISTS, ERROR_INSUFFICIENT_BUFFER, ERROR_SUCCESS, HANDLE,
            HLOCAL, LocalFree,
        },
        Security::{Authorization::*, *},
        Storage::FileSystem::CreateDirectoryW,
        System::Threading::{GetCurrentProcess, OpenProcessToken},
    },
    core::{BOOL, PCWSTR, PWSTR},
};

pub const SETTINGS_LIMIT: usize = 1024 * 1024;

struct Token(HANDLE);
impl Drop for Token {
    // 사용자 SID 조회에 사용한 프로세스 토큰을 반환합니다.
    fn drop(&mut self) {
        let _ = unsafe { CloseHandle(self.0) };
    }
}

struct LocalAllocation(*mut std::ffi::c_void);
impl Drop for LocalAllocation {
    // Windows가 할당한 문자열과 보안 설명자를 같은 할당자로 반환합니다.
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                LocalFree(Some(HLOCAL(self.0)));
            }
        }
    }
}

struct User {
    _buffer: Vec<usize>,
    sid: PSID,
    text: String,
}

impl User {
    // 현재 프로세스의 실제 사용자 SID를 토큰에서 조회합니다.
    fn read() -> HostResult<Self> {
        let mut handle = Token(HANDLE::default());
        unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut handle.0) }
            .map_err(windows_error)?;
        let mut size = 0u32;
        let result = unsafe { GetTokenInformation(handle.0, TokenUser, None, 0, &mut size) };
        if result.is_ok()
            || result.unwrap_err().code() != ERROR_INSUFFICIENT_BUFFER.to_hresult()
            || size == 0
        {
            return Err("Windows 사용자 정보의 크기를 확인할 수 없습니다.".into());
        }
        let mut buffer = vec![0usize; (size as usize).div_ceil(std::mem::size_of::<usize>())];
        unsafe {
            GetTokenInformation(
                handle.0,
                TokenUser,
                Some(buffer.as_mut_ptr().cast()),
                size,
                &mut size,
            )
        }
        .map_err(windows_error)?;
        let sid = unsafe { (*buffer.as_ptr().cast::<TOKEN_USER>()).User.Sid };
        let mut text = PWSTR::null();
        unsafe { ConvertSidToStringSidW(sid, &mut text) }.map_err(windows_error)?;
        let _free = LocalAllocation(text.0.cast());
        let text = unsafe { text.to_string() }
            .map_err(|_| "Windows 사용자 SID 문자열이 올바르지 않습니다.")?;
        Ok(Self {
            _buffer: buffer,
            sid,
            text,
        })
    }

    // 계정·시스템·관리자에 한정한 상속 가능한 ACL로 폴더를 만들고 소유자를 검증합니다.
    fn secure_directory(&self, path: &Path) -> HostResult<()> {
        reject_links(path)?;
        let sddl = wide_text(&format!(
            "O:{}D:P(A;OICI;FA;;;{})(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)",
            self.text, self.text
        ));
        let mut descriptor = PSECURITY_DESCRIPTOR::default();
        unsafe {
            ConvertStringSecurityDescriptorToSecurityDescriptorW(
                PCWSTR(sddl.as_ptr()),
                1,
                &mut descriptor,
                None,
            )
        }
        .map_err(windows_error)?;
        let _free = LocalAllocation(descriptor.0);
        let mut found = BOOL::default();
        let mut inherited = BOOL::default();
        let mut acl = std::ptr::null_mut();
        unsafe { GetSecurityDescriptorDacl(descriptor, &mut found, &mut acl, &mut inherited) }
            .map_err(windows_error)?;
        if !found.as_bool() || acl.is_null() {
            return Err("사용자 설정 폴더의 접근 권한을 만들 수 없습니다.".into());
        }
        let info = SECURITY_ATTRIBUTES {
            nLength: std::mem::size_of::<SECURITY_ATTRIBUTES>() as u32,
            lpSecurityDescriptor: descriptor.0,
            bInheritHandle: BOOL(0),
        };
        let name = wide_path(path)?;
        let name = PCWSTR(name.as_ptr());
        if let Err(error) = unsafe { CreateDirectoryW(name, Some(&info)) } {
            if error.code() != ERROR_ALREADY_EXISTS.to_hresult() {
                return Err(windows_error(error));
            }
        }
        reject_links(path)?;
        if !fs::metadata(path).map_err(io_error)?.is_dir() {
            return Err("사용자 설정 위치가 폴더가 아닙니다.".into());
        }
        let mut owner = PSID::default();
        let mut existing = PSECURITY_DESCRIPTOR::default();
        let result = unsafe {
            GetNamedSecurityInfoW(
                name,
                SE_FILE_OBJECT,
                OWNER_SECURITY_INFORMATION,
                Some(&mut owner),
                None,
                None,
                None,
                &mut existing,
            )
        };
        let _free_existing = LocalAllocation(existing.0);
        if result != ERROR_SUCCESS {
            return Err(windows_error(result.into()));
        }
        unsafe { EqualSid(self.sid, owner) }
            .map_err(|_| "현재 사용자 소유의 설정 폴더가 아닙니다.")?;
        let result = unsafe {
            SetNamedSecurityInfoW(
                name,
                SE_FILE_OBJECT,
                DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
                None,
                None,
                Some(acl),
                None,
            )
        };
        if result != ERROR_SUCCESS {
            return Err(windows_error(result.into()));
        }
        Ok(())
    }
}

// 실행 폴더 아래에 기존 Config/<SID> 경계를 생성합니다.
pub fn user_config(app_dir: &Path) -> HostResult<PathBuf> {
    let user = User::read()?;
    let parent = app_dir.join("Config");
    reject_links(&parent)?;
    fs::create_dir(&parent)
        .or_else(|error| {
            if error.kind() == ErrorKind::AlreadyExists {
                Ok(())
            } else {
                Err(error)
            }
        })
        .map_err(io_error)?;
    let root = parent.join(&user.text);
    user.secure_directory(&root)?;
    Ok(root)
}

// 앱 상태에서 상위 폴더를 포함한 파일 시스템 재분석 지점을 거부합니다.
pub fn reject_links(path: &Path) -> HostResult<()> {
    use std::os::windows::fs::MetadataExt;
    for part in path.ancestors() {
        match fs::symlink_metadata(part) {
            Ok(entry) if entry.file_attributes() & 0x400 != 0 => {
                return Err("앱 설정 및 작업 위치에는 연결 경로를 사용할 수 없습니다.".into());
            }
            Ok(_) => {}
            Err(error) if error.kind() == ErrorKind::NotFound => {}
            Err(error) => return Err(io_error(error)),
        }
    }
    Ok(())
}

// 파일 이름을 바꾸지 않고 Windows API가 읽을 널 종료 문자열을 만듭니다.
pub fn wide_path(path: &Path) -> HostResult<Vec<u16>> {
    let mut units: Vec<_> = path.as_os_str().encode_wide().collect();
    if units.contains(&0) || units.len() >= 32_767 {
        return Err("지원하지 않는 파일 경로입니다.".into());
    }
    units.push(0);
    Ok(units)
}

// 프로그램에서 정한 문자열을 Windows에 전달할 UTF-16으로 변환합니다.
pub fn wide_text(text: &str) -> Vec<u16> {
    text.encode_utf16().chain([0]).collect()
}

// 오류의 시스템 설명을 실제 실패 이유로 전달합니다.
pub fn windows_error(error: windows::core::Error) -> String {
    format!("Windows 요청에 실패했습니다. {error}")
}

// 파일 작업이 실패한 원인을 호출자에게 남깁니다.
pub fn io_error(error: std::io::Error) -> String {
    format!("파일을 처리할 수 없습니다. {error}")
}

// 설정의 기본 백업 경로를 확장자 뒤에 덧붙입니다.
pub fn backup(path: &Path) -> PathBuf {
    let mut name = path.as_os_str().to_owned();
    name.push(".bak");
    PathBuf::from(name)
}

// 크기가 정해진 관리 파일을 읽고, 읽기 중에 늘어나는 경우도 제한합니다.
pub fn bounded_read(path: &Path, max: usize) -> HostResult<Option<Vec<u8>>> {
    reject_links(path)?;
    let file = match fs::File::open(path) {
        Ok(file) => file,
        Err(error) if error.kind() == ErrorKind::NotFound => return Ok(None),
        Err(error) => return Err(io_error(error)),
    };
    if file.metadata().map_err(io_error)?.len() > max as u64 {
        return Ok(None);
    }
    let mut bytes = Vec::new();
    file.take(max as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(io_error)?;
    Ok((bytes.len() <= max).then_some(bytes))
}

// 손상 항목은 복구할 수 있게 구분하고 미래 스키마는 변경할 수 없도록 실패 처리합니다.
pub fn read_settings_json(path: &Path) -> HostResult<Option<Value>> {
    let Some(bytes) = bounded_read(path, SETTINGS_LIMIT)? else {
        return Ok(None);
    };
    let Ok(value) = serde_json::from_slice::<Value>(&bytes) else {
        return Ok(None);
    };
    if !value.is_object() {
        return Ok(None);
    }
    if let Some(scheme) = value.get("SchemaVersion").or_else(|| value.get("schema")) {
        let Some(version) = scheme.as_i64().and_then(|v| i32::try_from(v).ok()) else {
            return Ok(None);
        };
        if version < 0 {
            return Ok(None);
        }
        if version > 1 {
            return Err(format!(
                "더 최신 EzShot에서 저장한 설정입니다. {}",
                path.display()
            ));
        }
    }
    Ok(Some(value))
}

struct Pending(*mut AtomicFile);
impl Drop for Pending {
    // 실패하거나 취소되면 네이티브 트랜잭션이 만든 미완성 파일만 삭제합니다.
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                ezshot_atomic_file_destroy(self.0);
            }
        }
    }
}

// 기존 Rust 원자 파일 엔진으로 새 UTF-8 내용을 동기화한 뒤 교체합니다.
pub fn store_json(
    path: &Path,
    value: &Value,
    mode: u32,
    cancellation: &Cancellation,
) -> HostResult<()> {
    reject_links(path)?;
    if mode == 3 {
        reject_links(&backup(path))?;
    }
    let bytes = serde_json::to_vec_pretty(value).map_err(|_| "설정 JSON을 만들 수 없습니다.")?;
    if bytes.len() > SETTINGS_LIMIT {
        return Err("설정 저장 크기가 허용 범위를 초과했습니다.".into());
    }
    let wide = wide_path(path)?;
    let (cancel, context) = cancellation.native_parts();
    let mut pending = Pending(std::ptr::null_mut());
    let mut os = 0u32;
    let path = Range {
        data: wide.as_ptr(),
        length: wide.len() - 1,
    };
    let contents = Range {
        data: bytes.as_ptr(),
        length: bytes.len(),
    };
    cancellation.check()?;
    let created = unsafe { ezshot_atomic_file_create(path, 0, 1, &mut pending.0, &mut os) };
    check_store(created, os, cancellation)?;
    let written =
        unsafe { ezshot_atomic_file_write(pending.0, contents, cancel, context, &mut os) };
    check_store(written, os, cancellation)?;
    let closed = unsafe { ezshot_atomic_file_finish(pending.0, cancel, context, &mut os) };
    check_store(closed, os, cancellation)?;
    let committed = unsafe { ezshot_atomic_file_commit(pending.0, mode, cancel, context, &mut os) };
    check_store(committed, os, cancellation)
}

// 파일 엔진의 오류와 시스템 오류를 취소와 구분합니다.
fn check_store(code: i32, os: u32, cancellation: &Cancellation) -> HostResult<()> {
    if code == 0 {
        return Ok(());
    }
    cancellation.check()?;
    if os == 0 {
        Err(format!("파일을 확정할 수 없습니다. 코드 {code}"))
    } else {
        Err(io_error(std::io::Error::from_raw_os_error(os as i32)))
    }
}
