use super::feed::{self, Candidate};
use crate::host::Result;
use std::{
    fs::OpenOptions,
    os::windows::{ffi::OsStrExt, fs::OpenOptionsExt},
};
use windows_sys::Win32::{
    Foundation::CloseHandle,
    System::{
        Com::{COINIT_APARTMENTTHREADED, CoInitializeEx, CoUninitialize},
        Threading::{INFINITE, WaitForSingleObject},
    },
    UI::{
        Shell::{SEE_MASK_NOASYNC, SEE_MASK_NOCLOSEPROCESS, SHELLEXECUTEINFOW, ShellExecuteExW},
        WindowsAndMessaging::SW_SHOWNORMAL,
    },
};

// 검증된 설치파일에 쓰기·삭제 금지 잠금을 유지한 채 사용자가 조작하는 설치창을 엽니다.
pub fn run(
    candidate: &Candidate,
    progress: impl FnMut(u64, u64),
    opened: impl FnOnce(),
) -> Result<()> {
    let directory = tempfile::Builder::new()
        .prefix("EzShot-update-")
        .tempdir()
        .map_err(|_| "업데이트 임시 폴더를 만들지 못했습니다.")?;
    let mut file = tempfile::Builder::new()
        .prefix("EzShotSetup-")
        .suffix(".exe")
        .tempfile_in(directory.path())
        .map_err(|_| "업데이트 임시 파일을 만들지 못했습니다.")?;
    feed::download(candidate, file.as_file_mut(), progress)?;
    let path = file.into_temp_path();
    let mut locked = OpenOptions::new()
        .read(true)
        .share_mode(1)
        .open(&path)
        .map_err(|_| "설치파일의 쓰기 잠금을 확보하지 못했습니다.")?;
    feed::verify_file(&mut locked, &candidate.manifest)?;
    let filename = path
        .as_os_str()
        .encode_wide()
        .chain(Some(0))
        .collect::<Vec<_>>();
    let verb = "open\0".encode_utf16().collect::<Vec<_>>();
    let args = "/NORESTART\0".encode_utf16().collect::<Vec<_>>();
    // 파일명과 인수는 검증된 로컬 파일 및 고정 값만 사용하며 쉘 명령 문자열은 만들지 않습니다.
    let initialized =
        unsafe { CoInitializeEx(std::ptr::null(), COINIT_APARTMENTTHREADED as u32) } >= 0;
    let mut info = SHELLEXECUTEINFOW {
        cbSize: std::mem::size_of::<SHELLEXECUTEINFOW>() as u32,
        fMask: SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC,
        lpVerb: verb.as_ptr(),
        lpFile: filename.as_ptr(),
        lpParameters: args.as_ptr(),
        nShow: SW_SHOWNORMAL,
        ..unsafe { std::mem::zeroed() }
    };
    let success = unsafe { ShellExecuteExW(&mut info) } != 0;
    if !success {
        let code = std::io::Error::last_os_error().raw_os_error().unwrap_or(0);
        if initialized {
            unsafe {
                CoUninitialize();
            }
        }
        return Err(if code == 1223 {
            "업데이트 설치를 취소했습니다.".into()
        } else {
            format!("설치 프로그램을 열지 못했습니다. Windows 오류 {code}")
        });
    }
    opened();
    if !info.hProcess.is_null() {
        unsafe {
            WaitForSingleObject(info.hProcess, INFINITE);
            CloseHandle(info.hProcess);
        }
    }
    if initialized {
        unsafe {
            CoUninitialize();
        }
    }
    drop(locked);
    drop(path);
    Ok(())
}
