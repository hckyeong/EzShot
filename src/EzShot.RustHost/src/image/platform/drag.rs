use super::{Global, drop_bytes};
use crate::protocol::{Cancellation, HostResult};
use std::{mem::ManuallyDrop, path::PathBuf, ptr::null_mut};
use windows::{
    Win32::{
        Foundation::HGLOBAL,
        System::{
            Com::{
                FORMATETC, IAdviseSink, IDataObject, IDataObject_Impl, IEnumFORMATETC,
                IEnumSTATDATA, STGMEDIUM, STGMEDIUM_0,
            },
            Ole::{
                DROPEFFECT, DoDragDrop, IDropSource, IDropSource_Impl, OleInitialize,
                OleUninitialize,
            },
            SystemServices::MODIFIERKEYS_FLAGS,
        },
        UI::{Input::KeyboardAndMouse::GetAsyncKeyState, Shell::SHCreateStdEnumFmtEtc},
    },
    core::{BOOL, Error, HRESULT, Ref, Result, implement},
};

const BAD_FORMAT: HRESULT = HRESULT(0x8004_0064u32 as i32);
const BAD_ADVISE: HRESULT = HRESULT(0x8004_0003u32 as i32);
const DROP: HRESULT = HRESULT(0x40100);
const CANCEL: HRESULT = HRESULT(0x40101);
const DEFAULT_CURSORS: HRESULT = HRESULT(0x40102);

#[implement(IDropSource)]
struct Source {
    cancel: Cancellation,
}

impl IDropSource_Impl for Source_Impl {
    // Escape와 창 수명 취소를 확인하고 왼쪽 단추를 놓으면 운영체제로 완료를 넘깁니다.
    fn QueryContinueDrag(&self, escape: BOOL, keys: MODIFIERKEYS_FLAGS) -> HRESULT {
        if escape.as_bool() || self.cancel.is_cancelled() {
            CANCEL
        } else if keys.0 & 1 == 0 {
            DROP
        } else {
            HRESULT(0)
        }
    }

    // 탐색기가 결정한 동작에 따라 Windows 기본 커서를 표시합니다.
    fn GiveFeedback(&self, _: DROPEFFECT) -> HRESULT {
        DEFAULT_CURSORS
    }
}

#[implement(IDataObject)]
struct Files {
    data: Vec<u8>,
}

impl IDataObject_Impl for Files_Impl {
    // 수신 프로그램이 ReleaseStgMedium으로 반환할 유효한 파일 목록을 전송합니다.
    fn GetData(&self, request: *const FORMATETC) -> Result<STGMEDIUM> {
        self.QueryGetData(request).ok()?;
        let handle = Global::from_bytes(&self.data)
            .map_err(|message| Error::new(HRESULT(0x8007_000eu32 as i32), message))?;
        Ok(STGMEDIUM {
            tymed: 1,
            u: STGMEDIUM_0 {
                hGlobal: HGLOBAL(handle.into_raw() as _),
            },
            pUnkForRelease: ManuallyDrop::new(None),
        })
    }

    // 대상이 임의로 지정한 메모리에는 직접 전송하지 않습니다.
    fn GetDataHere(&self, _: *const FORMATETC, _: *mut STGMEDIUM) -> Result<()> {
        Err(Error::from_hresult(BAD_FORMAT))
    }

    // Windows 셸이 요구하는 CF_HDROP·이동 메모리·대상 내용 조합만 승인합니다.
    fn QueryGetData(&self, input: *const FORMATETC) -> HRESULT {
        let Some(input) = (unsafe { input.as_ref() }) else {
            return BAD_FORMAT;
        };
        if input.cfFormat == 15 && input.dwAspect == 1 && input.lindex == -1 && input.tymed & 1 != 0
        {
            HRESULT(0)
        } else {
            BAD_FORMAT
        }
    }

    // 원래 파일 형식을 유지하고 대상 장치 포인터는 공유하지 않습니다.
    fn GetCanonicalFormatEtc(&self, input: *const FORMATETC, output: *mut FORMATETC) -> HRESULT {
        if input.is_null() || output.is_null() {
            return BAD_FORMAT;
        }
        let mut value = unsafe { *input };
        value.ptd = null_mut();
        unsafe {
            output.write(value);
        }
        HRESULT(0x40130)
    }

    // 드롭 대상이 편집기에서 확정한 파일 목록을 변경하지 못하게 합니다.
    fn SetData(&self, _: *const FORMATETC, _: *const STGMEDIUM, _: BOOL) -> Result<()> {
        Err(Error::from_hresult(BAD_FORMAT))
    }

    // 탐색기에 실제 파일 목록 한 형식을 표준 열거기로 공개합니다.
    fn EnumFormatEtc(&self, direction: u32) -> Result<IEnumFORMATETC> {
        if direction != 1 {
            return Err(Error::from_hresult(BAD_FORMAT));
        }
        unsafe {
            SHCreateStdEnumFmtEtc(&[FORMATETC {
                cfFormat: 15,
                dwAspect: 1,
                lindex: -1,
                tymed: 1,
                ..Default::default()
            }])
        }
    }

    // 정적인 파일 목록에는 변경 구독을 등록하지 않습니다.
    fn DAdvise(&self, _: *const FORMATETC, _: u32, _: Ref<IAdviseSink>) -> Result<u32> {
        Err(Error::from_hresult(BAD_ADVISE))
    }

    // 등록되지 않은 변경 구독을 해제할 수 없음을 반환합니다.
    fn DUnadvise(&self, _: u32) -> Result<()> {
        Err(Error::from_hresult(BAD_ADVISE))
    }

    // 변경 알림을 지원하지 않는 실제 정적 전송을 반환합니다.
    fn EnumDAdvise(&self) -> Result<IEnumSTATDATA> {
        Err(Error::from_hresult(BAD_ADVISE))
    }
}

struct Ole;
impl Drop for Ole {
    // 전송에 사용한 STA를 같은 작업자에서 종료합니다.
    fn drop(&mut self) {
        unsafe {
            OleUninitialize();
        }
    }
}

// 현재 단추 입력으로 시작한 Windows OLE 파일 전송만 전용 STA에서 실행합니다.
pub(in crate::image) fn run(paths: &[PathBuf], cancel: &Cancellation) -> HostResult<bool> {
    if paths.is_empty() || unsafe { GetAsyncKeyState(1) } >= 0 {
        return Ok(false);
    }
    let data = drop_bytes(paths)?;
    let cancel = cancel.clone();
    std::thread::Builder::new()
        .name("EzShot 파일 전달".into())
        .spawn(move || {
            cancel.check()?;
            if unsafe { GetAsyncKeyState(1) } >= 0 {
                return Ok(false);
            }
            unsafe { OleInitialize(None) }.map_err(|error| error.to_string())?;
            let _ole = Ole;
            let files: IDataObject = Files { data }.into();
            let source: IDropSource = Source { cancel }.into();
            let mut effect = DROPEFFECT(0);
            let result = unsafe { DoDragDrop(&files, &source, DROPEFFECT(1), &mut effect) };
            result.ok().map_err(|error| error.to_string())?;
            Ok(result == DROP && effect.0 & 1 != 0)
        })
        .map_err(|error| error.to_string())?
        .join()
        .map_err(|_| "Windows 파일 전달 작업이 종료되었습니다.")?
}
