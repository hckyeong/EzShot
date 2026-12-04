#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod dialogs;
mod editor_startup;
mod host;
mod preview_transport;
mod print_screen;
mod recording_border;
mod recording_control;
mod shortcuts;
mod updates;
mod windows;

use serde_json::Value;
use tauri::{Manager, RunEvent, State, WebviewWindow, ipc::Response};
use windows::Desktop;

// 녹화 시작·중지는 네이티브 취소 경계를 통과시키고 허용된 호스트 동작만 반환합니다.
#[tauri::command]
async fn backend(
    window: WebviewWindow,
    state: State<'_, Desktop>,
    method: String,
    args: Value,
) -> host::Result<Value> {
    windows::authorize(window.label(), &method)?;
    windows::ensure_editor_active(&state, window.label())?;
    let control = window.state::<recording_control::Control>();
    let pending = if method == "recording.start" {
        Some(control.start(&state.host, args)?)
    } else if method == "recording.stop" {
        control.stop(&state.host, args["session"].as_u64().unwrap_or(0))?
    } else {
        Some(state.host.begin(window.label(), &method, args)?)
    };
    let Some(pending) = pending else { return Ok(serde_json::json!({"state":"idle","message":"녹화 준비가 취소되었습니다."})) };
    let result = pending.await.map_err(|_| "EzShot 엔진 응답이 끊겼습니다.")??;
    if !result.binary.is_empty() {
        return Err("이 응답은 바이너리 호출로 받아야 합니다.".into());
    }
    Ok(result.data)
}

// 바이너리 조회 명령만 허용하고 닫히는 편집기의 추가 렌더를 차단합니다.
#[tauri::command]
async fn backend_binary(
    window: WebviewWindow,
    state: State<'_, Desktop>,
    method: String,
    args: Value,
) -> host::Result<Response> {
    windows::authorize_binary(window.label(), &method)?;
    windows::ensure_editor_active(&state, window.label())?;
    let result = state.host.call(window.label(), &method, args).await?;
    Ok(Response::new(result.binary))
}

// 앱의 창·단축키·녹화 테두리 감시와 엔진을 시작하고 종료 시 함께 정리합니다.
fn main() {
    let builder = tauri::Builder::default()
        .plugin(tauri_plugin_single_instance::init(|app, arguments, _| {
            windows::activate(app, arguments.into_iter().skip(1).collect())
        }))
        .plugin(tauri_plugin_dialog::init())
        .plugin(shortcuts::plugin())
        .manage(Desktop::default())
        .manage(updates::Updates::default())
        .manage(shortcuts::Shortcuts::default())
        .manage(recording_control::Control::default())
        .invoke_handler(tauri::generate_handler![
            backend,
            backend_binary,
            preview_transport::video_preview_frame,
            windows::window_initialization,
            windows::window_action,
            windows::open_settings,
            windows::open_editor,
            windows::close_editor,
            editor_startup::editor_ready,
            updates::update_status,
            updates::update_check,
            updates::update_install,
            windows::select_region,
            windows::selection_preview,
            windows::complete_selection,
            windows::capture_visibility,
            windows::recording_overlay,
            shortcuts::set_shortcuts,
            shortcuts::recording_escape,
            dialogs::open_files,
            dialogs::save_file,
            dialogs::pick_folder,
        ])
        .on_window_event(windows::on_window_event)
        .setup(|app| {
            windows::build_main(app.handle())?;
            windows::build_tray(app.handle())?;
            let arguments = std::env::args().skip(1).collect::<Vec<_>>();
            if !arguments.is_empty() {
                windows::activate(app.handle(), arguments);
            }
            Ok(())
        });
    match builder.build(tauri::generate_context!()) {
        Ok(app) => app.run(|app, event| {
            if matches!(event, RunEvent::Exit) {
                print_screen::clear();
                recording_border::clear();
                app.state::<Desktop>().host.shutdown();
            }
        }),
        Err(error) => eprintln!("EzShot 창을 시작할 수 없습니다. {error}"),
    }
}
