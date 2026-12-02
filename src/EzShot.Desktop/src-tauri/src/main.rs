#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod dialogs;
mod editor_startup;
mod host;
mod print_screen;
mod shortcuts;
mod updates;
mod windows;

use serde_json::Value;
use tauri::{Manager, RunEvent, State, WebviewWindow, ipc::Response};
use windows::Desktop;

// 닫히는 편집기 요청을 차단하고 허용된 호스트 동작만 JSON으로 반환합니다.
#[tauri::command]
async fn backend(
    window: WebviewWindow,
    state: State<'_, Desktop>,
    method: String,
    args: Value,
) -> host::Result<Value> {
    windows::authorize(window.label(), &method)?;
    windows::ensure_editor_active(&state, window.label())?;
    let result = state.host.call(window.label(), &method, args).await?;
    if !result.binary.is_empty() {
        return Err("이 응답은 바이너리 호출로 받아야 합니다.".into());
    }
    Ok(result.data)
}

// 닫히는 편집기의 추가 렌더를 차단하고 이미지·영상 바이트를 이진 IPC로 반환합니다.
#[tauri::command]
async fn backend_binary(
    window: WebviewWindow,
    state: State<'_, Desktop>,
    method: String,
    args: Value,
) -> host::Result<Response> {
    windows::authorize(window.label(), &method)?;
    windows::ensure_editor_active(&state, window.label())?;
    let result = state.host.call(window.label(), &method, args).await?;
    Ok(Response::new(result.binary))
}

// 앱의 로컬 창·단축키·트레이와 관리 엔진의 소유권을 시작합니다.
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
        .invoke_handler(tauri::generate_handler![
            backend,
            backend_binary,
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
                app.state::<Desktop>().host.shutdown();
            }
        }),
        Err(error) => eprintln!("EzShot 창을 시작할 수 없습니다. {error}"),
    }
}
