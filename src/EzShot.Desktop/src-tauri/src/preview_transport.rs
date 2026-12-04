use crate::{
    host::Result,
    windows::{self, Desktop},
};
use serde_json::json;
use tauri::{State, WebviewWindow};
use webview2_com::Microsoft::Web::WebView2::Win32::{
    COREWEBVIEW2_SHARED_BUFFER_ACCESS_READ_ONLY, ICoreWebView2_17, ICoreWebView2Environment12,
    ICoreWebView2SharedBuffer,
};
use windows_core::{Interface, PCWSTR};

const FRAME_LIMIT: usize = 128 * 1024 * 1024;

struct SharedFrame(ICoreWebView2SharedBuffer);
impl Drop for SharedFrame {
    // 게시 성공·실패 모두에서 송신 측 매핑을 닫으며 수신 측 읽기 수명은 WebView가 유지합니다.
    fn drop(&mut self) {
        let _ = unsafe { self.0.Close() };
    }
}

// 합성 프레임의 크기·행 길이·본문 길이를 공유 메모리 할당 전에 검증합니다.
fn validate_frame(bytes: &[u8]) -> Result<()> {
    if bytes.len() < 24 || bytes.len() > FRAME_LIMIT {
        return Err("미리보기 프레임 크기가 유효하지 않습니다.".into());
    }
    let number = |at| i32::from_le_bytes(bytes[at..at + 4].try_into().expect("확인한 프레임 헤더"));
    let (width, height, stride, length) = (number(0), number(4), number(8), number(12));
    if width < 1
        || height < 1
        || width.checked_mul(4) != Some(stride)
        || stride.checked_mul(height) != Some(length)
        || length as usize != bytes.len() - 24
    {
        return Err("미리보기 프레임의 픽셀 길이가 일치하지 않습니다.".into());
    }
    Ok(())
}

// 영상 편집창에만 읽기 전용 공유 프레임을 전달하고 지원하지 않는 런타임만 기존 전송을 사용합니다.
#[tauri::command]
pub async fn video_preview_frame(
    window: WebviewWindow,
    state: State<'_, Desktop>,
    request: u64,
    at: f64,
    playing: bool,
) -> Result<&'static str> {
    if window.label() != "video"
        || request == 0
        || request > 9_007_199_254_740_991
        || !at.is_finite()
        || at < 0.0
    {
        return Err("영상 미리보기 요청이 유효하지 않습니다.".into());
    }
    windows::authorize_binary(window.label(), "video.frame")?;
    windows::ensure_editor_active(&state, window.label())?;
    let response = state
        .host
        .call(
            window.label(),
            "video.frame",
            json!({"at":at,"playing":playing}),
        )
        .await?;
    windows::ensure_editor_active(&state, window.label())?;
    if response.binary.is_empty() {
        return Ok("empty");
    }
    validate_frame(&response.binary)?;
    let (send, receive) = tokio::sync::oneshot::channel();
    window
        .with_webview(move |webview| {
            // COM 자원은 WebView 소유 스레드에서 생성·게시·해제합니다.
            let result = (|| -> Result<&'static str> {
                let core =
                    unsafe { webview.controller().CoreWebView2() }.map_err(|e| e.to_string())?;
                let view = match core.cast::<ICoreWebView2_17>() {
                    Ok(view) => view,
                    Err(error) if error.code().0 == 0x80004002u32 as i32 => return Ok("fallback"),
                    Err(error) => return Err(error.to_string()),
                };
                let environment = match webview.environment().cast::<ICoreWebView2Environment12>() {
                    Ok(environment) => environment,
                    Err(error) if error.code().0 == 0x80004002u32 as i32 => return Ok("fallback"),
                    Err(error) => return Err(error.to_string()),
                };
                let frame = SharedFrame(
                    unsafe { environment.CreateSharedBuffer(response.binary.len() as u64) }
                        .map_err(|e| e.to_string())?,
                );
                let mut destination = std::ptr::null_mut();
                unsafe { frame.0.Buffer(&mut destination) }.map_err(|e| e.to_string())?;
                if destination.is_null() {
                    return Err("공유 미리보기 메모리를 열 수 없습니다.".into());
                }
                // 검증된 버퍼 전체를 초기화한 뒤 웹 화면에 쓰기 권한 없이 게시합니다.
                unsafe {
                    std::ptr::copy_nonoverlapping(
                        response.binary.as_ptr(),
                        destination,
                        response.binary.len(),
                    );
                }
                let metadata: Vec<u16> = json!({"kind":"ezshot-preview-frame","request":request})
                    .to_string()
                    .encode_utf16()
                    .chain(Some(0))
                    .collect();
                unsafe {
                    view.PostSharedBufferToScript(
                        &frame.0,
                        COREWEBVIEW2_SHARED_BUFFER_ACCESS_READ_ONLY,
                        PCWSTR(metadata.as_ptr()),
                    )
                }
                .map_err(|e| e.to_string())?;
                Ok("shared")
            })();
            let _ = send.send(result);
        })
        .map_err(|e| e.to_string())?;
    receive
        .await
        .map_err(|_| "미리보기 창의 프레임 전달이 종료되었습니다.".to_string())?
}

#[cfg(test)]
mod tests {
    use super::*;
    // 정상 프레임과 잘린 데이터·음수·오버플로 헤더를 구분합니다.
    #[test]
    fn rejects_invalid_frame_sizes() {
        let mut bytes = vec![0; 40];
        for (offset, value) in [(0, 2i32), (4, 2), (8, 8), (12, 16)] {
            bytes[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
        }
        assert!(validate_frame(&bytes).is_ok());
        assert!(validate_frame(&bytes[..39]).is_err());
        assert!(validate_frame(&bytes[..12]).is_err());
        bytes[..4].copy_from_slice(&i32::MAX.to_le_bytes());
        assert!(validate_frame(&bytes).is_err());
        bytes[..4].copy_from_slice(&(-1i32).to_le_bytes());
        assert!(validate_frame(&bytes).is_err());
    }
}
