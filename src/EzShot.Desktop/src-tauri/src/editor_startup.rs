use crate::{
    host::Result,
    windows::{Desktop, is_editor},
};
use std::sync::{
    Arc,
    atomic::{AtomicU8, Ordering},
};
use tauri::{Manager, State, WebviewWindow};
use webview2_com::{
    AcceleratorKeyPressedEventHandler,
    Microsoft::Web::WebView2::Win32::{
        COREWEBVIEW2_KEY_EVENT_KIND_KEY_DOWN, COREWEBVIEW2_KEY_EVENT_KIND_SYSTEM_KEY_DOWN,
    },
};

const STARTING: u8 = 0;
const READY: u8 = 1;
const CLOSING: u8 = 2;

#[derive(Default)]
pub struct StartupInput(AtomicU8);

impl StartupInput {
    // 초기화가 끝난 창은 기존 편집 도구의 Esc 동작으로 넘깁니다.
    fn ready(&self) -> Result<()> {
        self.0
            .compare_exchange(STARTING, READY, Ordering::AcqRel, Ordering::Acquire)
            .map(|_| ())
            .or_else(|state| {
                if state == READY {
                    Ok(())
                } else {
                    Err("편집 창을 닫는 중입니다.".into())
                }
            })
    }

    // 초기화 중 첫 Esc만 닫기 요청을 소유하고 반복 키는 중복 실행하지 않습니다.
    fn request_close(&self) -> bool {
        self.0
            .compare_exchange(STARTING, CLOSING, Ordering::AcqRel, Ordering::Acquire)
            .is_ok()
    }

    // 닫기로 전환된 초기화가 새 호스트 요청이나 창 표시를 시작하지 못하게 합니다.
    pub fn closing(&self) -> bool {
        self.0.load(Ordering::Acquire) == CLOSING
    }

    // 엔진 종료가 실패했을 때는 초기화 중 Esc를 다시 시도할 수 있게 합니다.
    pub fn recover(&self) {
        let _ = self
            .0
            .compare_exchange(CLOSING, STARTING, Ordering::AcqRel, Ordering::Acquire);
    }
}

// 편집 도구 입력 연결이 끝난 해당 창만 초기화 전용 Esc 처리를 해제합니다.
#[tauri::command]
pub fn editor_ready(window: WebviewWindow, state: State<'_, Desktop>) -> Result<()> {
    if !is_editor(window.label()) {
        return Err("편집 창에서만 초기화를 완료할 수 있습니다.".into());
    }
    state
        .startup
        .lock()
        .map_err(|_| "편집 창 초기화 상태를 읽을 수 없습니다.")?
        .get(window.label())
        .ok_or("편집 창이 종료되었습니다.")?
        .ready()
}

// 숨겨진 웹뷰의 네이티브 키 입력을 연결한 뒤에만 창 표시를 허용합니다.
pub async fn install(window: &WebviewWindow, input: Arc<StartupInput>) -> Result<()> {
    let app = window.app_handle().clone();
    let label = window.label().to_owned();
    let (send, receive) = tokio::sync::oneshot::channel();
    window
        .with_webview(move |webview| {
            let handler = AcceleratorKeyPressedEventHandler::create(Box::new(move |_, args| {
                let Some(args) = args else {
                    return Ok(());
                };
                let mut key = 0;
                let mut kind = COREWEBVIEW2_KEY_EVENT_KIND_KEY_DOWN;
                // WebView2가 보장하는 이벤트 수명 안에서 키 값과 처리 여부만 읽고 씁니다.
                unsafe {
                    args.VirtualKey(&mut key)?;
                    args.KeyEventKind(&mut kind)?;
                }
                if key != 0x1b
                    || !matches!(
                        kind,
                        COREWEBVIEW2_KEY_EVENT_KIND_KEY_DOWN
                            | COREWEBVIEW2_KEY_EVENT_KIND_SYSTEM_KEY_DOWN
                    )
                {
                    return Ok(());
                }
                let close = input.request_close();
                if close || input.closing() {
                    unsafe {
                        args.SetHandled(true)?;
                    }
                }
                if close {
                    let app = app.clone();
                    let label = label.clone();
                    let input = input.clone();
                    // 동기 COM 입력 콜백을 막지 않고 기존 정상 종료 경로에 요청합니다.
                    tauri::async_runtime::spawn(async move {
                        let state = app.state::<Desktop>();
                        let current = state.startup.lock().ok().is_some_and(|values| {
                            values
                                .get(&label)
                                .is_some_and(|value| Arc::ptr_eq(value, &input))
                        });
                        if current {
                            if let Some(window) = app.get_webview_window(&label) {
                                if window.close().is_err() {
                                    input.recover();
                                }
                            }
                        }
                    });
                }
                Ok(())
            }));
            let mut token = 0;
            // 등록된 핸들러는 해당 웹뷰 컨트롤러의 종료와 함께 해제됩니다.
            let result = unsafe {
                webview
                    .controller()
                    .add_AcceleratorKeyPressed(&handler, &mut token)
            }
            .map_err(|error| format!("편집 창의 초기 Esc 입력을 연결할 수 없습니다. {error}"));
            let _ = send.send(result);
        })
        .map_err(|error| error.to_string())?;
    receive
        .await
        .map_err(|_| "편집 창 입력 준비가 취소되었습니다.".to_string())?
}

#[cfg(test)]
mod tests {
    use super::*;

    // Esc가 먼저 도착하면 늦은 초기화 완료와 키 반복이 창을 되살리지 못합니다.
    #[test]
    fn escape_before_ready_stays_closed() {
        let input = StartupInput::default();
        assert!(input.request_close());
        assert!(!input.request_close());
        assert!(input.ready().is_err());
        assert!(input.closing());
    }

    // 준비 이후 Esc는 도구 취소에 맡기며 종료 실패 때만 다시 초기 입력을 받습니다.
    #[test]
    fn ready_delegates_and_failed_close_can_retry() {
        let input = StartupInput::default();
        input.ready().unwrap();
        assert!(!input.request_close());
        assert!(!input.closing());
        let retry = StartupInput::default();
        assert!(retry.request_close());
        retry.recover();
        assert!(retry.request_close());
    }
}
