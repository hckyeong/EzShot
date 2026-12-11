use crate::{
    paths::{self, wide_path, windows_error},
    protocol::HostResult,
};
use std::path::{Path, PathBuf};
use windows::{
    Win32::{
        Foundation::{CloseHandle, ERROR_FILE_NOT_FOUND, ERROR_INSUFFICIENT_BUFFER, ERROR_SUCCESS},
        System::{
            EventLog::*,
            Threading::{OpenProcess, QueryFullProcessImageNameW, PROCESS_NAME_WIN32, PROCESS_QUERY_LIMITED_INFORMATION},
            Registry::*,
            SystemInformation::{GetLocalTime, GetSystemTime},
        },
        UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL},
    },
    core::{PCWSTR, PWSTR, w},
};

// 창 소유 프로세스의 실행 경로만 조회하고 프로세스 핸들을 즉시 반납합니다.
pub(crate) fn process_image(pid: u32) -> Option<PathBuf> {
    let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }.ok()?;
    let mut buffer = vec![0u16; 32768];
    let mut length = buffer.len() as u32;
    let queried = unsafe { QueryFullProcessImageNameW(handle, PROCESS_NAME_WIN32, PWSTR(buffer.as_mut_ptr()), &mut length) };
    unsafe { let _ = CloseHandle(handle); }
    queried.ok()?;
    Some(PathBuf::from(String::from_utf16(&buffer[..length as usize]).ok()?))
}

// 이름이 바뀐 시험 실행파일도 실제 실행 중인 같은 배포 폴더 경로로 시작 등록합니다.
pub(crate) fn frontend_path(directory: &Path, owner: u32) -> PathBuf {
    process_image(owner).filter(|path| path.parent().is_some_and(|parent|
        ezshot_native::library_files::same_path(parent, directory)))
        .unwrap_or_else(|| directory.join("EzShot.App.exe"))
}

const RUN_KEY: PCWSTR = w!("Software\\Microsoft\\Windows\\CurrentVersion\\Run");
const RUN_NAME: PCWSTR = w!("EzShot Desktop");
const LEGACY_RUN_NAME: PCWSTR = w!("EzShot");
const TRAY_ARGUMENT: &str = "--tray";

struct Registry(HKEY);
impl Drop for Registry {
    // 앱 시작 항목 조회·저장에만 사용한 레지스트리 핸들을 닫습니다.
    fn drop(&mut self) {
        if !self.0.is_invalid() {
            unsafe {
                let _ = RegCloseKey(self.0);
            }
        }
    }
}

// 이전 실행 경로와 트레이 전용 명령에서 이 앱의 정확한 실행 경로를 확인합니다.
fn matches_startup(command: Option<&str>, executable: &Path) -> bool {
    let Some(command) = command.map(str::trim) else {
        return false;
    };
    let path = if let Some(quoted) = command.strip_prefix('"') {
        let Some((path, arguments)) = quoted.split_once('"') else {
            return false;
        };
        if !arguments.is_empty()
            && !(arguments.starts_with([' ', '\t']) && arguments.trim_start() == TRAY_ARGUMENT)
        {
            return false;
        }
        path
    } else {
        command
    };
    ezshot_native::library_files::same_path(Path::new(path), executable)
}

// 공백이 있는 설치 경로도 하나의 인수로 전달되도록 자동 시작 명령을 만듭니다.
fn tray_command(executable: &Path) -> HostResult<String> {
    let path = executable
        .to_str()
        .ok_or("시작프로그램 경로를 확인할 수 없습니다.")?;
    Ok(format!("\"{path}\" {TRAY_ARGUMENT}"))
}

// 이 실행 파일의 기존 등록만 같은 이름으로 갱신해 Windows의 사용 여부 설정을 보존합니다.
pub fn upgrade_startup(executable: &Path) -> HostResult<()> {
    let command = tray_command(executable)?;
    for name in [RUN_NAME, LEGACY_RUN_NAME] {
        let previous = read_startup(name)?;
        if matches_startup(previous.as_deref(), executable) && previous.as_ref() != Some(&command) {
            write_and_verify(name, Some(&command))?;
        }
    }
    Ok(())
}

// 현재 또는 이전 이름으로 이 실행 파일이 등록되어 있는지 확인합니다.
pub fn startup_registered(executable: &Path) -> HostResult<bool> {
    for name in [RUN_NAME, LEGACY_RUN_NAME] {
        if matches_startup(read_startup(name)?.as_deref(), executable) {
            return Ok(true);
        }
    }
    Ok(false)
}

// 트레이 시작 등록과 설정을 함께 저장하고 실패하면 이 앱에서 변경한 항목을 복원합니다.
pub fn change_startup<T>(
    executable: &Path,
    enabled: bool,
    save: impl FnOnce() -> HostResult<T>,
) -> HostResult<T> {
    let previous = read_startup(RUN_NAME)?;
    let legacy = read_startup(LEGACY_RUN_NAME)?;
    let command = enabled.then(|| tray_command(executable)).transpose()?;
    let changes = [
        (RUN_NAME, previous.as_deref(), command.as_deref()),
        (LEGACY_RUN_NAME, legacy.as_deref(), None),
    ];
    let mut changed = Vec::with_capacity(changes.len());
    let result = (|| {
        for (name, before, after) in changes {
            if before == after || (after.is_none() && !matches_startup(before, executable)) {
                continue;
            }
            changed.push((name, before));
            write_and_verify(name, after)?;
        }
        save()
    })();
    if let Err(error) = &result {
        let mut restored = Ok(());
        for (name, before) in changed.into_iter().rev() {
            restored = restored.and(write_and_verify(name, before));
        }
        if let Err(restore) = restored {
            return Err(format!("시작프로그램 변경과 이전 등록 복원에 실패했습니다. {error} / {restore}"));
        }
    }
    result
}

// 지정한 EzShot 시작프로그램 항목을 최대 Windows 경로 길이 범위에서 읽습니다.
fn read_startup(name: PCWSTR) -> HostResult<Option<String>> {
    let mut key = Registry(HKEY::default());
    let opened = unsafe {
        RegOpenKeyExW(
            HKEY_CURRENT_USER,
            RUN_KEY,
            None,
            KEY_QUERY_VALUE,
            &mut key.0,
        )
    };
    if opened == ERROR_FILE_NOT_FOUND {
        return Ok(None);
    }
    if opened != ERROR_SUCCESS {
        return Err(windows_error(opened.into()));
    }
    let mut kind = REG_VALUE_TYPE::default();
    let mut size = 0u32;
    let query = unsafe {
        RegQueryValueExW(
            key.0,
            name,
            None,
            Some(&mut kind),
            None,
            Some(&mut size),
        )
    };
    if query == ERROR_FILE_NOT_FOUND {
        return Ok(None);
    }
    if query != ERROR_SUCCESS {
        return Err(windows_error(query.into()));
    }
    if kind != REG_SZ {
        return Ok(None);
    }
    if !(2..=65536).contains(&size) || !size.is_multiple_of(2) {
        return Err("시작프로그램 등록값의 길이가 올바르지 않습니다.".into());
    }
    let mut units = vec![0u16; (size / 2) as usize];
    let query = unsafe {
        RegQueryValueExW(
            key.0,
            name,
            None,
            Some(&mut kind),
            Some(units.as_mut_ptr().cast()),
            Some(&mut size),
        )
    };
    if query != ERROR_SUCCESS {
        return Err(windows_error(query.into()));
    }
    if kind != REG_SZ || !size.is_multiple_of(2) {
        return Err("시작프로그램 등록값의 형식이 올바르지 않습니다.".into());
    }
    units.truncate((size / 2) as usize);
    if units.last() == Some(&0) {
        units.pop();
    }
    if units.contains(&0) {
        return Err("시작프로그램 명령의 문자열이 올바르지 않습니다.".into());
    }
    String::from_utf16(&units)
        .map(Some)
        .map_err(|_| "시작프로그램 명령을 읽을 수 없습니다.".into())
}

// 현재 사용자 Run 키의 지정한 EzShot 등록만 변경하고 결과를 확인합니다.
fn write_and_verify(name: PCWSTR, command: Option<&str>) -> HostResult<()> {
    let mut key = Registry(HKEY::default());
    let code = unsafe {
        RegCreateKeyExW(
            HKEY_CURRENT_USER,
            RUN_KEY,
            None,
            PCWSTR::null(),
            REG_OPTION_NON_VOLATILE,
            KEY_SET_VALUE,
            None,
            &mut key.0,
            None,
        )
    };
    if code != ERROR_SUCCESS {
        return Err(windows_error(code.into()));
    }
    let code = if let Some(command) = command {
        let bytes: Vec<_> = command
            .encode_utf16()
            .chain([0])
            .flat_map(u16::to_le_bytes)
            .collect();
        unsafe { RegSetValueExW(key.0, name, None, REG_SZ, Some(&bytes)) }
    } else {
        let result = unsafe { RegDeleteValueW(key.0, name) };
        if result == ERROR_FILE_NOT_FOUND {
            ERROR_SUCCESS
        } else {
            result
        }
    };
    if code != ERROR_SUCCESS {
        return Err(windows_error(code.into()));
    }
    drop(key);
    if read_startup(name)?.as_deref() != command {
        return Err("Windows 시작프로그램 변경을 확인하지 못했습니다.".into());
    }
    Ok(())
}

// 호출자가 검증한 경로나 고정 설정 URI를 Windows 셸로 엽니다.
pub fn shell_open(path: &Path) -> HostResult<()> {
    let wide = wide_path(path)?;
    let instance = unsafe {
        ShellExecuteW(
            None,
            w!("open"),
            PCWSTR(wide.as_ptr()),
            PCWSTR::null(),
            PCWSTR::null(),
            SW_SHOWNORMAL,
        )
    };
    if instance.0 as isize <= 32 {
        return Err("요청한 Windows 위치를 열 수 없습니다.".into());
    }
    Ok(())
}

struct Event(EVT_HANDLE);
impl Drop for Event {
    // 조회 결과와 이벤트 핸들을 Windows에 반환합니다.
    fn drop(&mut self) {
        if self.0.0 != 0 {
            let _ = unsafe { EvtClose(self.0) };
        }
    }
}

// 콜드 부팅과 빠른 시작만 포함하는 기존 이벤트 쿼리에서 세션 키를 읽습니다.
pub fn boot_identity() -> HostResult<String> {
    let query = w!(
        "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27] and EventData[Data[@Name='BootType']=0 or Data[@Name='BootType']=1]]"
    );
    let result = Event(
        unsafe {
            EvtQuery(
                None,
                w!("System"),
                query,
                EvtQueryChannelPath.0 | EvtQueryReverseDirection.0,
            )
        }
        .map_err(windows_error)?,
    );
    let mut handles = [0isize; 1];
    let mut count = 0u32;
    unsafe { EvtNext(result.0, &mut handles, 5000, 0, &mut count) }.map_err(windows_error)?;
    if count != 1 || handles[0] == 0 {
        return Err("Windows 시작 기록을 찾을 수 없습니다.".into());
    }
    let event = Event(EVT_HANDLE(handles[0]));
    let mut bytes = 0u32;
    let mut count = 0u32;
    let probe = unsafe {
        EvtRender(
            None,
            event.0,
            EvtRenderEventXml.0,
            0,
            None,
            &mut bytes,
            &mut count,
        )
    };
    if probe.is_ok()
        || probe.unwrap_err().code() != ERROR_INSUFFICIENT_BUFFER.to_hresult()
        || bytes > 65_536
        || !bytes.is_multiple_of(2)
    {
        return Err("Windows 시작 기록 크기를 확인할 수 없습니다.".into());
    }
    let mut xml = vec![0u16; bytes as usize / 2];
    unsafe {
        EvtRender(
            None,
            event.0,
            EvtRenderEventXml.0,
            bytes,
            Some(xml.as_mut_ptr().cast()),
            &mut bytes,
            &mut count,
        )
    }
    .map_err(windows_error)?;
    let xml =
        String::from_utf16(&xml).map_err(|_| "Windows 시작 기록 텍스트가 올바르지 않습니다.")?;
    parse_boot_event(&xml)
}

// 이벤트의 UTC 정밀도를 .NET의 기존 일곱 자리 ISO 저장 형식에 맞춥니다.
fn parse_boot_event(xml: &str) -> HostResult<String> {
    let id = xml
        .split_once("<EventRecordID>")
        .and_then(|(_, tail)| tail.split_once("</EventRecordID>"))
        .and_then(|(id, _)| id.parse::<u64>().ok())
        .ok_or("Windows 시작 기록 번호가 없습니다.")?;
    let attribute = xml
        .split_once("<TimeCreated ")
        .and_then(|(_, tail)| tail.split_once("SystemTime="))
        .map(|(_, value)| value)
        .ok_or("Windows 시작 기록의 시각이 없습니다.")?;
    let quote = attribute
        .chars()
        .next()
        .filter(|c| matches!(c, '\'' | '"'))
        .ok_or("Windows 시작 시각의 형식이 올바르지 않습니다.")?;
    let text = attribute
        .get(1..)
        .and_then(|value| value.split_once(quote))
        .and_then(|(value, _)| value.strip_suffix('Z'))
        .ok_or("Windows 시작 시각이 UTC가 아닙니다.")?;
    let (stamp, fraction) = text.split_once('.').unwrap_or((text, ""));
    if stamp.len() != 19 || fraction.len() > 7 || !fraction.bytes().all(|b| b.is_ascii_digit()) {
        return Err("Windows 시작 시각의 정밀도가 올바르지 않습니다.".into());
    }
    Ok(format!("kernel-boot:{id}:{stamp}.{fraction:0<7}Z"))
}

// 기록 DTO에서 기존 ISO 날짜 표현을 유지합니다.
pub fn utc_now() -> String {
    let now = unsafe { GetSystemTime() };
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}.{:03}Z",
        now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, now.wMilliseconds
    )
}

// 녹화가 보관되는 시점의 지역 시간 이름을 구성합니다.
pub fn recording_name() -> String {
    let now = unsafe { GetLocalTime() };
    format!(
        "캡처 {:02}-{:02} {:02}:{:02}:{:02}",
        now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond
    )
}

// 설치 없이 저장된 경로가 이 호스트의 관리 경계 안인지 확인합니다.
pub fn ensure_directory(path: &Path) -> HostResult<()> {
    paths::reject_links(path)?;
    std::fs::create_dir_all(path).map_err(paths::io_error)
}

#[cfg(test)]
mod tests {
    use super::*;

    // 이전 등록과 트레이 명령만 같은 설치본으로 판별하고 다른 인수나 경로는 보존합니다.
    #[test]
    fn startup_command_recognizes_owned_registrations() {
        let executable = Path::new(r"C:\Program Files\EzShot\EzShot.App.exe");
        let quoted = format!("\"{}\"", executable.display());
        let command = tray_command(executable).unwrap();
        assert_eq!(command, format!("{quoted} --tray"));
        for entry in [executable.to_str(), Some(quoted.as_str()), Some(command.as_str())] {
            assert!(matches_startup(entry, executable));
        }
        assert!(!matches_startup(None, executable));
        assert!(!matches_startup(Some(&format!("{quoted}--tray")), executable));
        assert!(!matches_startup(Some(&format!("{quoted} --edit-image")), executable));
        assert!(!matches_startup(Some(&command), Path::new(r"D:\EzShot.App.exe")));
    }
}
