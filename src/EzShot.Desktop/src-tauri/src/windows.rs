use crate::editor_startup::{self, StartupInput};
use crate::host::{Host, Result};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    time::Duration,
};
use tauri::{
    AppHandle, Emitter, LogicalSize, Manager, PhysicalPosition, PhysicalSize, State, WebviewUrl,
    WebviewWindow, WebviewWindowBuilder, Window, WindowEvent, Wry,
    menu::{Menu, MenuItem},
    tray::{MouseButton, TrayIconBuilder, TrayIconEvent},
    webview::NewWindowResponse,
};
use tokio::sync::{Mutex as AsyncMutex, oneshot, watch};

#[derive(Default)]
pub struct Desktop {
    pub host: Host,
    main_restored: AtomicBool,
    initial: Mutex<HashMap<String, Value>>,
    selection: Mutex<Option<Selection>>,
    hidden: Mutex<Vec<String>>,
    resize: Mutex<HashMap<String, u64>>,
    closing: Mutex<HashMap<String, watch::Sender<bool>>>,
    image_open: AsyncMutex<()>,
    video_open: AsyncMutex<()>,
    pub startup: Mutex<HashMap<String, Arc<StartupInput>>>,
}

struct Selection {
    reply: Option<oneshot::Sender<Option<Value>>>,
    windows: Vec<String>,
    prepared: watch::Sender<bool>,
}

#[derive(Deserialize)]
struct SavedWindow {
    width: f64,
    height: f64,
    maximized: bool,
}

// 메인과 편집 창의 요청을 정해진 명령 접두사로 제한합니다.
pub fn authorize(label: &str, method: &str) -> Result<()> {
    let allowed = match label {
        "main" => [
            "host.",
            "capture.",
            "platform.",
            "settings.",
            "recording.",
            "window.",
        ]
        .iter()
        .any(|prefix| method.starts_with(prefix)),
        "image" => method.starts_with("image.") || method == "settings.get",
        "video" => method.starts_with("video.") || method == "settings.get",
        "recording" => matches!(method, "recording.status" | "recording.stop"),
        _ => {
            label.starts_with("selection-")
                && matches!(method, "capture.hit" | "capture.snapshotFrame")
        }
    };
    if allowed && method.len() <= 96 {
        Ok(())
    } else {
        Err("이 창에서는 해당 요청을 사용할 수 없습니다.".into())
    }
}

// 이진 응답 경로에서 녹화 제어·파일 변경 명령이 검사를 우회하지 않도록 조회만 허용합니다.
pub fn authorize_binary(label: &str, method: &str) -> Result<()> {
    authorize(label, method)?;
    if matches!(method,
        "capture.snapshotFrame" | "capture.historyImage"
        | "image.frame" | "image.effect.preview" | "image.history.thumbnail"
        | "video.frame" | "video.thumbnail" | "video.draftTiles" | "video.trimFrame" | "video.audio"
    ) {
        Ok(())
    } else {
        Err("바이너리 요청에서는 프레임·썸네일·오디오 조회만 사용할 수 있습니다.".into())
    }
}

// 두 편집기는 동일한 이름의 창을 각각 한 개만 사용합니다.
pub fn is_editor(label: &str) -> bool {
    matches!(label, "image" | "video")
}

// 초기화 중 또는 정상 종료 중인 편집기의 새 작업을 차단합니다.
pub fn ensure_editor_active(state: &Desktop, label: &str) -> Result<()> {
    if !is_editor(label) {
        return Ok(());
    }
    let starting_close = state
        .startup
        .lock()
        .map_err(|_| "편집 창 초기화 상태를 읽을 수 없습니다.")?
        .get(label)
        .ok_or("편집 창이 종료되었습니다.")?
        .closing();
    let closing = state
        .closing
        .lock()
        .map_err(|_| "편집 창 종료 상태를 읽을 수 없습니다.")?
        .contains_key(label);
    if starting_close || closing {
        Err("편집 창을 닫는 중입니다.".into())
    } else {
        Ok(())
    }
}

// 앱 내부 URL만 허용하며 새 외부 창 요청은 거절합니다.
fn builder<'a>(app: &'a AppHandle, label: &str) -> WebviewWindowBuilder<'a, Wry, AppHandle> {
    WebviewWindowBuilder::new(app, label, WebviewUrl::App("index.html".into()))
        .on_navigation(|url| {
            url.scheme() == "tauri"
                || matches!(
                    (url.scheme(), url.host_str()),
                    ("http" | "https", Some("tauri.localhost"))
                )
                || (cfg!(debug_assertions)
                    && url.scheme() == "http"
                    && url.host_str() == Some("127.0.0.1")
                    && url.port() == Some(1420))
        })
        .on_new_window(|_, _| NewWindowResponse::Deny)
}

// 기존 메인 창의 세로형 기본 크기와 공통 제목 표시줄을 사용합니다.
pub fn build_main(app: &AppHandle) -> tauri::Result<WebviewWindow> {
    builder(app, "main")
        .title("EzShot")
        .inner_size(540.0, 650.0)
        .min_inner_size(365.0, 400.0)
        .decorations(false)
        .visible(false)
        .build()
}

// 명시적으로 열 때만 메인 창을 표시하고 첫 표시에서 저장한 크기를 복원합니다.
pub fn show_main(app: &AppHandle) {
    if !app
        .state::<Desktop>()
        .main_restored
        .swap(true, Ordering::AcqRel)
    {
        restore_window(app, "main");
        return;
    }
    if let Some(window) = app.get_webview_window("main") {
        let _ = window.unminimize();
        let _ = window.show();
        let _ = window.set_focus();
    }
}

// 트레이 메뉴와 더블 클릭으로 메인·기록·종료를 제공합니다.
pub fn build_tray(app: &AppHandle) -> tauri::Result<()> {
    let open = MenuItem::with_id(app, "open", "열기", true, None::<&str>)?;
    let quit = MenuItem::with_id(app, "quit", "종료", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&open, &quit])?;
    let mut tray = TrayIconBuilder::with_id("ezshot")
        .tooltip("EzShot")
        .menu(&menu)
        .show_menu_on_left_click(false)
        .on_menu_event(|app, event| match event.id().as_ref() {
            "open" => show_main(app),
            "quit" => app.exit(0),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| match event {
            TrayIconEvent::DoubleClick {
                button: MouseButton::Left,
                ..
            } => show_main(tray.app_handle()),
            _ => {}
        });
    if let Some(icon) = app.default_window_icon() {
        tray = tray.icon(icon.clone());
    }
    tray.build(app).map(|_| ())
}

// 선택 창은 화면 동결 준비를 기다린 뒤 초기화하고 다른 창의 최초 인수는 즉시 전달합니다.
#[tauri::command]
pub async fn window_initialization(
    window: WebviewWindow,
    state: State<'_, Desktop>,
) -> Result<Value> {
    let label = window.label();
    let kind = if label.starts_with("selection-") {
        let mut prepared = {
            let active = state
                .selection
                .lock()
                .map_err(|_| "선택 상태를 읽을 수 없습니다.")?;
            active
                .as_ref()
                .filter(|selection| selection.windows.iter().any(|value| value == label))
                .ok_or("영역 선택이 종료되었습니다.")?
                .prepared
                .subscribe()
        };
        prepared
            .wait_for(|ready| *ready)
            .await
            .map_err(|_| "영역 선택 준비가 취소되었습니다.")?;
        "selection"
    } else {
        label
    };
    let mut initial = state
        .initial
        .lock()
        .map_err(|_| "창 상태를 읽을 수 없습니다.")?;
    let payload = initial.remove(label).unwrap_or(Value::Null);
    Ok(json!({ "kind": kind, "payload": payload }))
}

// 활성한 제목 표시줄에서 해당 창의 운영체제 동작만 요청합니다.
#[tauri::command]
pub fn window_action(window: WebviewWindow, action: &str) -> Result<()> {
    if window.label() != "main" && !is_editor(window.label()) {
        return Err("이 창의 제목 표시줄 명령은 지원하지 않습니다.".into());
    }
    let result = match action {
        "minimize" => window.minimize(),
        "maximize" if window.is_maximized().unwrap_or(false) => window.unmaximize(),
        "maximize" => window.maximize(),
        "close" => window.close(),
        "drag" => window.start_dragging(),
        _ => return Err("지원하지 않는 창 동작입니다.".into()),
    };
    result.map_err(window_error)
}

// 편집기를 재사용하고 새 창은 원래 종류에 맞는 최초 요청을 받습니다.
#[tauri::command]
pub async fn open_editor(
    app: AppHandle,
    window: WebviewWindow,
    state: State<'_, Desktop>,
    kind: String,
    payload: Value,
) -> Result<()> {
    if (window.label() != "main" && !is_editor(window.label())) || !is_editor(&kind) {
        return Err("지원하지 않는 편집 창입니다.".into());
    }
    open_editor_kind(&app, &state, kind, payload).await
}

// 이전 세션 정리와 초기 Esc 연결을 완료한 뒤 같은 종류의 편집 창을 표시합니다.
async fn open_editor_kind(
    app: &AppHandle,
    state: &Desktop,
    kind: String,
    payload: Value,
) -> Result<()> {
    let _opening = if kind == "image" {
        state.image_open.lock().await
    } else {
        state.video_open.lock().await
    };
    let completion = state
        .closing
        .lock()
        .map_err(|_| "편집 창 종료 상태를 읽을 수 없습니다.")?
        .get(&kind)
        .map(watch::Sender::subscribe);
    if let Some(mut completion) = completion {
        let _ = completion.wait_for(|closed| *closed).await;
    }
    if let Some(existing) = app.get_webview_window(&kind) {
        if let Some(init) = state
            .initial
            .lock()
            .map_err(|_| "편집 창 상태를 읽을 수 없습니다.")?
            .get_mut(&kind)
        {
            *init = payload;
        } else {
            app.emit_to(&kind, "ezshot:editor-open", payload)
                .map_err(window_error)?;
        }
        existing.unminimize().map_err(window_error)?;
        existing.show().map_err(window_error)?;
        existing.set_focus().map_err(window_error)?;
        return Ok(());
    }
    state
        .initial
        .lock()
        .map_err(|_| "편집 창 상태를 읽을 수 없습니다.")?
        .insert(kind.clone(), payload);
    let title = if kind == "image" {
        "EzShot · 이미지 편집"
    } else {
        "EzShot - 영상 편집"
    };
    let input = Arc::new(StartupInput::default());
    state
        .startup
        .lock()
        .map_err(|_| "편집 창 입력 상태를 준비할 수 없습니다.")?
        .insert(kind.clone(), input.clone());
    let opened = builder(app, &kind)
        .title(title)
        .inner_size(1150.0, 760.0)
        .min_inner_size(720.0, 470.0)
        .decorations(false)
        // F5·Ctrl+R 같은 브라우저 기본 키가 편집 화면을 새로 고치지 않게 하고 입력은 화면에 그대로 전달합니다.
        .browser_accelerator_keys(false)
        .visible(false)
        .build();
    let opened = match opened {
        Ok(window) => window,
        Err(error) => {
            if let Ok(mut initial) = state.initial.lock() {
                initial.remove(&kind);
            }
            if let Ok(mut startup) = state.startup.lock() {
                startup.remove(&kind);
            }
            return Err(window_error(error));
        }
    };
    if let Err(error) = editor_startup::install(&opened, input).await {
        let _ = opened.destroy();
        return Err(error);
    }
    restore_window(app, &kind);
    Ok(())
}

// 명령을 요청한 편집 창에만 정상 닫기 경로를 적용합니다.
#[tauri::command]
pub fn close_editor(window: WebviewWindow) -> Result<()> {
    if !is_editor(window.label()) {
        return Err("편집 창에서만 닫을 수 있습니다.".into());
    }
    window.close().map_err(window_error)
}

// 편집기에서 메인 창의 공용 설정 페이지를 표시합니다.
#[tauri::command]
pub fn open_settings(app: AppHandle, window: WebviewWindow) -> Result<()> {
    if !is_editor(window.label()) && window.label() != "main" {
        return Err("이 창에서는 설정을 열 수 없습니다.".into());
    }
    show_main(&app);
    app.emit_to("main", "ezshot:open-settings", ())
        .map_err(window_error)
}

// 로그인 자동 시작은 트레이에서 대기하고, 수동 재실행과 외부 편집 요청만 창을 엽니다.
pub fn activate(app: &AppHandle, arguments: Vec<String>) {
    if arguments == ["--tray"] {
        return;
    }
    if arguments.is_empty() {
        show_main(app);
        return;
    }
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        let state = app.state::<Desktop>();
        let response = state
            .host
            .call(
                "main",
                "platform.externalEdit",
                json!({"arguments":arguments}),
            )
            .await;
        let result = match response {
            Ok(reply) => {
                let kind = reply.data.get("kind").and_then(Value::as_str);
                let path = reply.data.get("path").and_then(Value::as_str);
                match (kind, path) {
                    (Some("image"), Some(path)) => {
                        open_editor_kind(&app, &state, "image".into(), json!({"path":path})).await
                    }
                    (Some("video"), Some(path)) => open_editor_kind(
                        &app,
                        &state,
                        "video".into(),
                        json!({"paths":[path], "external":true, "insertIntoEmptyTimeline":true}),
                    )
                    .await,
                    _ => Ok(()),
                }
            }
            Err(error) => Err(error),
        };
        if let Err(error) = result {
            show_main(&app);
            let _ = app.emit_to("main", "ezshot:activation-error", error);
        }
    });
}

// 저장한 크기를 복원하되 초기화 도중 닫힌 편집 창은 다시 표시하지 않습니다.
pub fn restore_window(app: &AppHandle, label: &str) {
    let app = app.clone();
    let label = label.to_owned();
    tauri::async_runtime::spawn(async move {
        let Some(window) = app.get_webview_window(&label) else {
            return;
        };
        let state = app.state::<Desktop>();
        let mut has_saved_size = false;
        if let Ok(reply) = state
            .host
            .call(&label, "window.get", json!({"key":label}))
            .await
        {
            if let Ok(saved) = serde_json::from_value::<SavedWindow>(reply.data) {
                has_saved_size = true;
                let scale = window.scale_factor().unwrap_or(1.0);
                let logical = match window.current_monitor().ok().flatten() {
                    Some(monitor) => {
                        let size = monitor.work_area().size;
                        LogicalSize::new(
                            saved.width.min(f64::from(size.width) / scale),
                            saved.height.min(f64::from(size.height) / scale),
                        )
                    }
                    None => LogicalSize::new(saved.width, saved.height),
                };
                let _ = window.set_size(logical);
                if saved.maximized {
                    let _ = window.maximize();
                }
            }
        }
        if !has_saved_size {
            if let Some(monitor) = window.current_monitor().ok().flatten() {
                let work = monitor.work_area().size;
                if let Ok(reply) = state
                    .host
                    .call(
                        &label,
                        "window.default",
                        json!({
                            "key": label, "workWidth":work.width, "workHeight":work.height
                        }),
                    )
                    .await
                {
                    if let (Some(width), Some(height)) = (
                        reply.data.get("width").and_then(Value::as_u64),
                        reply.data.get("height").and_then(Value::as_u64),
                    ) {
                        if let (Ok(width), Ok(height)) =
                            (u32::try_from(width), u32::try_from(height))
                        {
                            let _ = window.set_size(PhysicalSize::new(width, height));
                        }
                    }
                }
            }
        }
        let restored = window.clone();
        // Esc 입력과 표시 여부 판정을 같은 UI 스레드에서 순서대로 처리합니다.
        let _ = window.run_on_main_thread(move || {
            let state = restored.state::<Desktop>();
            if ensure_editor_active(&state, &label).is_err() {
                return;
            }
            let _ = restored.show();
            let _ = restored.set_focus();
        });
    });
}

// 최소화는 제외하고 연속 리사이즈의 마지막 크기만 250ms 뒤 저장합니다.
fn queue_size(window: &Window, state: &Desktop) {
    let key = window.label().to_owned();
    let serial = match state.resize.lock() {
        Ok(mut sizes) => {
            let slot = sizes.entry(key.clone()).or_default();
            *slot += 1;
            *slot
        }
        Err(_) => return,
    };
    let window = window.clone();
    tauri::async_runtime::spawn(async move {
        tokio::time::sleep(Duration::from_millis(250)).await;
        let state = window.state::<Desktop>();
        if state
            .resize
            .lock()
            .ok()
            .and_then(|sizes| sizes.get(&key).copied())
            != Some(serial)
            || window.is_minimized().unwrap_or(true)
            || !window.is_visible().unwrap_or(false)
        {
            return;
        }
        if let Some(data) = window_snapshot(&window) {
            let _ = state.host.call(&key, "window.update", data).await;
        }
    });
}

// 현재 정상 상태의 DIP와 정수 DPI를 일관되게 기록합니다.
fn window_snapshot(window: &Window) -> Option<Value> {
    if window.is_minimized().ok()? {
        return None;
    }
    let size = window.inner_size().ok()?;
    let scale = window.scale_factor().ok()?;
    let dpi = (scale * 96.0).round();
    if !dpi.is_finite() || !(48.0..=960.0).contains(&dpi) {
        return None;
    }
    let logical = size.to_logical::<f64>(scale);
    let maximized = window.is_maximized().ok()?;
    Some(json!({
        "key":window.label(), "width":logical.width, "height":logical.height,
        "dpi":dpi as u32, "maximized":maximized
    }))
}

// 창 크기와 종료 순서를 보존하고 편집기 입력·녹화 테두리 감시를 함께 정리합니다.
pub fn on_window_event(window: &Window, event: &WindowEvent) {
    let label = window.label();
    let state = window.state::<Desktop>();
    match event {
        WindowEvent::CloseRequested { api, .. } if label == "main" => {
            api.prevent_close();
            let snapshot = window_snapshot(window);
            let _ = window.hide();
            if let Some(data) = snapshot {
                let app = window.app_handle().clone();
                tauri::async_runtime::spawn(async move {
                    let _ = app
                        .state::<Desktop>()
                        .host
                        .call("main", "window.update", data)
                        .await;
                });
            }
        }
        WindowEvent::CloseRequested { api, .. } if is_editor(label) => {
            api.prevent_close();
            begin_editor_close(window, &state);
        }
        WindowEvent::Destroyed if is_editor(label) => {
            if let Ok(mut startup) = state.startup.lock() {
                startup.remove(label);
            }
            if let Ok(mut initial) = state.initial.lock() {
                initial.remove(label);
            }
            end_editor_close(&state, label);
        }
        WindowEvent::Destroyed if label == "recording" => crate::recording_border::clear(),
        WindowEvent::Destroyed if label.starts_with("selection-") => {
            if let Ok(mut state) = state.selection.lock() {
                if let Some(reply) = state.as_mut().and_then(|selection| selection.reply.take()) {
                    let _ = reply.send(None);
                }
            }
        }
        WindowEvent::Resized(_) if label == "main" || is_editor(label) => {
            queue_size(window, &state)
        }
        _ => {}
    }
}

// 창을 즉시 숨기고 엔진 정리를 직렬화하며 실패하면 초기 Esc도 다시 허용합니다.
fn begin_editor_close(window: &Window, state: &Desktop) {
    let label = window.label().to_owned();
    let (done, _) = watch::channel(false);
    if let Ok(mut closing) = state.closing.lock() {
        if closing.contains_key(&label) {
            return;
        }
        closing.insert(label.clone(), done);
    } else {
        return;
    }

    let window = window.clone();
    let snapshot = window_snapshot(&window);
    let _ = window.hide();
    tauri::async_runtime::spawn(async move {
        let state = window.state::<Desktop>();
        state.host.cancel_window(&label);
        if let Some(data) = snapshot {
            let _ = state.host.call(&label, "window.update", data).await;
        }
        let result = state
            .host
            .call(&label, &format!("{label}.close"), Value::Null)
            .await;
        let closed = result.and_then(|_| window.destroy().map_err(window_error));
        if let Err(error) = closed {
            if let Ok(startup) = state.startup.lock() {
                if let Some(input) = startup.get(&label) {
                    input.recover();
                }
            }
            let _ = window.show();
            let _ = window.set_focus();
            let _ = window.emit("ezshot:close-error", error);
            end_editor_close(&state, &label);
        }
    });
}

// 창 관리자가 실제 파괴를 통지한 뒤 같은 이름의 창을 다시 열 수 있게 합니다.
fn end_editor_close(state: &Desktop, label: &str) {
    if let Ok(mut closing) = state.closing.lock() {
        if let Some(done) = closing.remove(label) {
            let _ = done.send(true);
        }
    }
}

// 해당 EzShot 창의 전환 효과만 제어하고 Windows 전체 애니메이션 설정은 건드리지 않습니다.
fn capture_transitions(window: &WebviewWindow, disabled: bool) -> Result<()> {
    use windows_sys::Win32::Graphics::Dwm::{
        DWMWA_TRANSITIONS_FORCEDISABLED, DwmSetWindowAttribute,
    };
    let hwnd = window.hwnd().map_err(window_error)?;
    let value = i32::from(disabled);
    // 살아 있는 앱 창과 호출 동안 유지되는 BOOL 크기의 값만 네이티브 API에 전달합니다.
    let result = unsafe {
        DwmSetWindowAttribute(
            hwnd.0,
            DWMWA_TRANSITIONS_FORCEDISABLED as u32,
            (&value as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        )
    };
    if result < 0 {
        return Err(format!(
            "캡처 창 전환 설정에 실패했습니다. 0x{:08X}",
            result as u32
        ));
    }
    Ok(())
}

// 캡처 중 앱 창을 애니메이션 없이 숨기고 복원하며 실제 숨김 뒤의 합성 대기만 유지합니다.
#[tauri::command]
pub async fn capture_visibility(app: AppHandle, window: WebviewWindow, hidden: bool) -> Result<()> {
    if window.label() != "main" {
        return Err("캡처 창과 녹화 창만 가시성을 변경할 수 있습니다.".into());
    }
    let (send, receive) = oneshot::channel();
    // 전환 설정과 창 가시성 변경을 같은 UI 스레드에서 순서대로 적용합니다.
    window
        .run_on_main_thread(move || {
            let state = app.state::<Desktop>();
            let result = (|| -> Result<bool> {
                let mut previous = state
                    .hidden
                    .lock()
                    .map_err(|_| "앱 창 상태를 읽을 수 없습니다.")?;
                let mut changed = false;
                if hidden && previous.is_empty() {
                    for label in ["main", "image", "video"] {
                        if let Some(visible) = app
                            .get_webview_window(label)
                            .filter(|window| window.is_visible().unwrap_or(false))
                        {
                            capture_transitions(&visible, true)?;
                            if let Err(error) = visible.hide() {
                                let _ = capture_transitions(&visible, false);
                                return Err(window_error(error));
                            }
                            changed = true;
                            previous.push(label.into());
                        }
                    }
                } else if !hidden {
                    let mut failure = None;
                    for label in previous.drain(..) {
                        if let Some(old) = app.get_webview_window(&label) {
                            let show = old.show().map_err(window_error);
                            let reset = capture_transitions(&old, false);
                            if let Err(error) = show.and(reset) {
                                failure.get_or_insert(error);
                            }
                        }
                    }
                    if let Some(error) = failure {
                        return Err(error);
                    }
                }
                Ok(changed)
            })();
            let _ = send.send(result);
        })
        .map_err(window_error)?;
    let changed = receive
        .await
        .map_err(|_| "캡처 창 전환이 취소되었습니다.".to_string())??;
    if hidden && changed {
        tokio::time::sleep(Duration::from_millis(100)).await;
    }
    Ok(())
}

// 선택 창과 동결 화면을 준비하며 녹화 세션의 Esc 취소를 선택 수명에도 연결합니다.
#[tauri::command]
pub async fn select_region(
    app: AppHandle,
    window: WebviewWindow,
    state: State<'_, Desktop>,
    mode: String,
    previous: Option<Value>,
    freeze: bool,
    recording_session: Option<u64>,
) -> Result<Option<Value>> {
    if window.label() != "main" || !matches!(mode.as_str(), "area" | "fixed" | "unit" | "scroll") {
        return Err("지원하지 않는 화면 선택 방식입니다.".into());
    }
    let cancellation = recording_session
        .map(|id| app.state::<crate::recording_control::Control>().selection_cancellation(id))
        .transpose()?;
    let monitors = window.available_monitors().map_err(window_error)?;
    if monitors.is_empty() {
        return Err("선택할 모니터가 없습니다.".into());
    }
    let (send, receive) = oneshot::channel();
    {
        let mut selection = state
            .selection
            .lock()
            .map_err(|_| "선택 상태를 열 수 없습니다.")?;
        if selection.is_some() {
            return Err("다른 영역 선택이 이미 열려 있습니다.".into());
        }
        *selection = Some(Selection {
            reply: Some(send),
            windows: Vec::new(),
            prepared: watch::channel(false).0,
        });
    }
    let frozen = freeze && matches!(mode.as_str(), "area" | "fixed");
    let preparation_app = app.clone();
    let rectangular = matches!(mode.as_str(), "area" | "fixed");
    // 별도 작업이 스냅샷을 준비하는 동안 새 선택 창은 숨김 상태로만 생성합니다.
    let preparation = tauri::async_runtime::spawn(async move {
        let state = preparation_app.state::<Desktop>();
        if rectangular {
            state
                .host
                .call("main", "capture.prepareSelection", Value::Null)
                .await?;
        }
        if frozen {
            state
                .host
                .call("main", "capture.snapshotPrepare", Value::Null)
                .await?;
        }
        Ok::<(), String>(())
    });
    let left = monitors
        .iter()
        .map(|monitor| i64::from(monitor.position().x))
        .min()
        .unwrap_or(0);
    let top = monitors
        .iter()
        .map(|monitor| i64::from(monitor.position().y))
        .min()
        .unwrap_or(0);
    let right = monitors
        .iter()
        .map(|monitor| i64::from(monitor.position().x) + i64::from(monitor.size().width))
        .max()
        .unwrap_or(0);
    let bottom = monitors
        .iter()
        .map(|monitor| i64::from(monitor.position().y) + i64::from(monitor.size().height))
        .max()
        .unwrap_or(0);
    let virtual_bounds = json!({"x":left,"y":top,"width":right-left,"height":bottom-top});
    let build = (|| -> Result<()> {
        for (index, monitor) in monitors.iter().enumerate() {
            if selection_cancelled(&cancellation) { break; }
            let label = format!("selection-{index}");
            let PhysicalPosition { x, y } = *monitor.position();
            let PhysicalSize { width, height } = *monitor.size();
            let scale = monitor.scale_factor();
            state.initial.lock().map_err(|_| "선택 창 초기값을 기록할 수 없습니다.")?.insert(label.clone(),
                json!({"mode":mode,"bounds":{"x":x,"y":y,"width":width,"height":height},"scale":scale,"previous":previous,"frozen":frozen,"virtualBounds":virtual_bounds}));
            if let Some(selection) = state
                .selection
                .lock()
                .map_err(|_| "선택 상태를 열 수 없습니다.")?
                .as_mut()
            {
                selection.windows.push(label.clone());
            }
            // 테두리 없는 창의 가장자리 크기 조절을 꺼서 화면 끝에서 시작한 드래그도 영역 선택으로 받습니다.
            let overlay = builder(&app, &label)
                .title("EzShot - 영역 선택")
                .decorations(false)
                .resizable(false)
                .shadow(false)
                .always_on_top(true)
                .skip_taskbar(true)
                .transparent(true)
                .visible(false)
                .focused(false)
                .build()
                .map_err(window_error)?;
            capture_transitions(&overlay, true)?;
            overlay
                .set_position(PhysicalPosition::new(x, y))
                .map_err(window_error)?;
            overlay
                .set_size(PhysicalSize::new(width, height))
                .map_err(window_error)?;
        }
        Ok(())
    })();
    let prepared = preparation
        .await
        .map_err(|_| "캡처 화면 준비 작업이 종료되었습니다.".to_string())
        .and_then(|result| result);
    let build = build.and(prepared).and_then(|()| {
        let (ready, labels) = {
            let active = state
                .selection
                .lock()
                .map_err(|_| "선택 상태를 읽을 수 없습니다.")?;
            let active = active.as_ref().ok_or("영역 선택이 종료되었습니다.")?;
            (active.prepared.clone(), active.windows.clone())
        };
        // 웹뷰 초기화가 아직 구독하지 않았어도 완료 상태를 저장합니다.
        ready.send_replace(true);
        for (index, label) in labels.iter().enumerate() {
            if selection_cancelled(&cancellation) { break; }
            let overlay = app
                .get_webview_window(label)
                .ok_or("선택 창을 찾을 수 없습니다.")?;
            overlay.show().map_err(window_error)?;
            if index == 0 {
                let _ = overlay.set_focus();
            }
        }
        Ok(())
    });
    let result = match build {
        Ok(()) => tokio::time::timeout(Duration::from_secs(600), selection_result(receive, cancellation))
            .await
            .ok()
            .flatten(),
        Err(_) => None,
    };
    let selection = state
        .selection
        .lock()
        .map_err(|_| "선택 상태를 정리할 수 없습니다.")?
        .take();
    if let Some(selection) = selection {
        for label in selection.windows {
            if let Some(overlay) = app.get_webview_window(&label) {
                let _ = overlay.destroy();
            }
            if let Ok(mut initial) = state.initial.lock() {
                initial.remove(&label);
            }
        }
    }
    build?;
    tokio::time::sleep(Duration::from_millis(85)).await;
    Ok(result)
}

// 준비 도중 취소된 녹화 선택창은 뒤늦게 생성되더라도 화면에 표시하지 않습니다.
fn selection_cancelled(cancellation: &Option<watch::Receiver<bool>>) -> bool {
    cancellation.as_ref().is_some_and(|receiver| *receiver.borrow())
}

// 창의 선택 완료와 네이티브 Esc 중 먼저 끝난 결과를 받되 취소에 우선권을 줍니다.
async fn selection_result(receive: oneshot::Receiver<Option<Value>>, cancellation: Option<watch::Receiver<bool>>) -> Option<Value> {
    use std::future::{Future, poll_fn};
    let mut receive = std::pin::pin!(receive);
    let cancelled = async move {
        if let Some(mut receiver) = cancellation {
            let _ = receiver.wait_for(|value| *value).await;
        } else {
            std::future::pending::<()>().await;
        }
    };
    let mut cancelled = std::pin::pin!(cancelled);
    poll_fn(|context| {
        if cancelled.as_mut().poll(context).is_ready() {
            std::task::Poll::Ready(None)
        } else {
            receive.as_mut().poll(context).map(|result| result.ok().flatten())
        }
    }).await
}

// 다중 모니터에 걸친 한 선택 사각형을 다른 오버레이에도 표시합니다.
#[tauri::command]
pub fn selection_preview(
    app: AppHandle,
    window: WebviewWindow,
    state: State<'_, Desktop>,
    rect: Value,
) -> Result<()> {
    let selection = state
        .selection
        .lock()
        .map_err(|_| "선택 상태를 읽을 수 없습니다.")?;
    let labels = &selection
        .as_ref()
        .filter(|active| active.windows.iter().any(|label| label == window.label()))
        .ok_or("활성 영역 선택 창이 아닙니다.")?
        .windows;
    for label in labels.iter().filter(|label| *label != window.label()) {
        let _ = app.emit_to(label, "ezshot:selection-preview", &rect);
    }
    Ok(())
}

// 최초 선택 또는 취소 한 건만 영역 선택 요청에 전달합니다.
#[tauri::command]
pub fn complete_selection(
    window: WebviewWindow,
    state: State<'_, Desktop>,
    result: Option<Value>,
) -> Result<()> {
    let mut selection = state
        .selection
        .lock()
        .map_err(|_| "선택 상태를 읽을 수 없습니다.")?;
    let selected = selection
        .as_mut()
        .filter(|active| active.windows.iter().any(|label| label == window.label()))
        .ok_or("활성 영역 선택 창이 아닙니다.")?;
    if let Some(reply) = selected.reply.take() {
        let _ = reply.send(result);
    }
    Ok(())
}

#[derive(Deserialize)]
pub struct RecordingRect {
    x: i32,
    y: i32,
    width: u32,
    height: u32,
}

// 생성부터 웹뷰 포커스를 차단하고 녹화 테두리를 비활성 최상위 창으로 표시합니다.
#[tauri::command]
pub async fn recording_overlay(
    app: AppHandle,
    window: WebviewWindow,
    show: bool,
    rect: Option<RecordingRect>,
) -> Result<()> {
    if window.label() != "main" {
        return Err("이 창에서는 녹화 영역 표시를 변경할 수 없습니다.".into());
    }
    if let Some(existing) = app.get_webview_window("recording") {
        if !show {
            existing.destroy().map_err(window_error)?;
        } else {
            crate::recording_border::attach(&app, &existing).await?;
        }
        return Ok(());
    }
    if !show {
        return Ok(());
    }
    let rect = rect
        .filter(|rect| (1..=8192).contains(&rect.width) && (1..=8192).contains(&rect.height))
        .ok_or("녹화 영역의 경계가 올바르지 않습니다.")?;
    let border = builder(&app, "recording")
        .title("EzShot 녹화 영역 표시")
        .transparent(true)
        .decorations(false)
        .shadow(false)
        .resizable(false)
        .always_on_top(true)
        .skip_taskbar(true)
        .focused(false)
        .focusable(false)
        .visible(false)
        .build()
        .map_err(window_error)?;
    let configure = || -> tauri::Result<()> {
        border.set_ignore_cursor_events(true)?;
        border.set_content_protected(true)?;
        border.set_position(PhysicalPosition::new(rect.x, rect.y))?;
        border.set_size(PhysicalSize::new(rect.width, rect.height))
    };
    if let Err(error) = configure() {
        let _ = border.destroy();
        return Err(window_error(error));
    }
    if let Err(error) = crate::recording_border::attach(&app, &border).await {
        let _ = border.destroy();
        return Err(error);
    }
    Ok(())
}

// 창 작업 실패를 화면에 표시할 수 있는 한국어 메시지로 변환합니다.
fn window_error(error: tauri::Error) -> String {
    format!("EzShot 창 명령에 실패했습니다. {error}")
}

#[cfg(test)]
mod selection_tests {
    use super::*;

    // 녹화 취소는 선택 결과 대기를 깨우고 동시에 도착한 선택보다 우선합니다.
    #[test]
    fn recording_cancel_wakes_selection_and_wins_completion_race() {
        tauri::async_runtime::block_on(async {
            let (send, receive) = oneshot::channel();
            let (cancel, receiver) = watch::channel(false);
            let waiting = tauri::async_runtime::spawn(selection_result(receive, Some(receiver)));
            cancel.send_replace(true);
            assert!(tokio::time::timeout(Duration::from_secs(1), waiting).await.unwrap().unwrap().is_none());
            assert!(send.send(Some(json!({"rect":{}}))).is_err());

            let (send, receive) = oneshot::channel();
            let (cancel, receiver) = watch::channel(false);
            send.send(Some(json!({"rect":{}}))).unwrap();
            cancel.send_replace(true);
            assert!(selection_cancelled(&Some(receiver.clone())));
            assert!(selection_result(receive, Some(receiver)).await.is_none());
        });
    }

    // 사진 선택과 취소되지 않은 녹화 선택은 원래 선택 결과를 그대로 돌려줍니다.
    #[test]
    fn normal_selection_preserves_the_selected_rectangle() {
        tauri::async_runtime::block_on(async {
            let expected = Some(json!({"rect":{"x":1,"y":2,"width":320,"height":240}}));
            let (send, receive) = oneshot::channel();
            send.send(expected.clone()).unwrap();
            assert_eq!(selection_result(receive, None).await, expected);
            let (_cancel, receiver) = watch::channel(false);
            let (send, receive) = oneshot::channel();
            send.send(expected.clone()).unwrap();
            assert_eq!(selection_result(receive, Some(receiver)).await, expected);
        });
    }
}

#[cfg(test)]
mod authorization_tests {
    use super::*;

    // 정상 제어 경로의 명령도 이진 경로로 바꾸면 녹화·삭제·설정 변경을 실행할 수 없습니다.
    #[test]
    fn binary_route_rejects_control_and_mutation_commands() {
        for (label, method) in [
            ("main", "recording.start"), ("main", "recording.stop"),
            ("main", "capture.take"), ("main", "settings.update"),
            ("image", "image.save"), ("image", "image.history.delete"),
            ("video", "video.import"), ("video", "video.deleteAssets"),
        ] {
            assert!(authorize(label, method).is_ok(), "{label}: {method}");
            assert!(authorize_binary(label, method).is_err(), "{label}: {method}");
        }
    }

    // 편집기와 선택창의 기존 프레임·음성 조회는 허용하되 다른 창의 권한은 합치지 않습니다.
    #[test]
    fn binary_route_preserves_read_operations_and_window_boundaries() {
        for (label, method) in [
            ("main", "capture.historyImage"), ("main", "capture.snapshotFrame"),
            ("selection-0", "capture.snapshotFrame"),
            ("image", "image.frame"), ("image", "image.effect.preview"),
            ("image", "image.history.thumbnail"),
            ("video", "video.frame"), ("video", "video.thumbnail"),
            ("video", "video.draftTiles"), ("video", "video.trimFrame"), ("video", "video.audio"),
        ] {
            assert!(authorize_binary(label, method).is_ok(), "{label}: {method}");
        }
        for (label, method) in [
            ("video", "image.frame"), ("image", "video.audio"),
            ("recording", "capture.snapshotFrame"), ("selection-0", "capture.historyImage"),
            ("unknown", "video.frame"), ("main", "capture.snapshotFrame.extra"),
            ("main", ""), ("main", "recording.start\0"),
        ] {
            assert!(authorize_binary(label, method).is_err(), "{label}: {method}");
        }
    }
}
