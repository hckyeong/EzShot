use crate::{host::Result, windows::is_editor};
use serde::Deserialize;
use tauri::WebviewWindow;
use tauri_plugin_dialog::{DialogExt, FileDialogBuilder, FilePath};
use tokio::sync::oneshot;

#[derive(Deserialize)]
pub struct FileFilter {
    name: String,
    extensions: Vec<String>,
}

// 로컬 메인 또는 편집창에만 파일 대화상자를 허용합니다.
fn validate_window(window: &WebviewWindow) -> Result<()> {
    if window.label() == "main" || is_editor(window.label()) {
        Ok(())
    } else {
        Err("이 창에서는 파일 대화상자를 열 수 없습니다.".into())
    }
}

// 필터에 허용된 확장자만 운영체제 파일 대화상자에 전달합니다.
fn filters(
    mut dialog: FileDialogBuilder<tauri::Wry>,
    items: Vec<FileFilter>,
) -> Result<FileDialogBuilder<tauri::Wry>> {
    if items.len() > 12 {
        return Err("파일 형식 필터가 너무 많습니다.".into());
    }
    for filter in items {
        if filter.name.len() > 96
            || filter.extensions.len() > 48
            || filter.extensions.iter().any(|extension| {
                extension.is_empty()
                    || extension.len() > 16
                    || !extension.bytes().all(|byte| byte.is_ascii_alphanumeric())
            })
        {
            return Err("파일 형식 필터가 올바르지 않습니다.".into());
        }
        let extensions = filter
            .extensions
            .iter()
            .map(String::as_str)
            .collect::<Vec<_>>();
        dialog = dialog.add_filter(filter.name, &extensions);
    }
    Ok(dialog)
}

// 운영체제가 반환한 로컬 파일 시스템 경로만 웹뷰에 넘깁니다.
fn local_path(path: FilePath) -> Result<String> {
    path.into_path()
        .map_err(|_| "로컬 파일 경로를 읽을 수 없습니다.".to_owned())?
        .into_os_string()
        .into_string()
        .map_err(|_| "파일 경로의 문자를 읽을 수 없습니다.".to_owned())
}

// 실제 파일 탐색기를 비동기로 띄우고 취소하면 빈 선택을 반환합니다.
#[tauri::command]
pub async fn open_files(
    window: WebviewWindow,
    filters: Vec<FileFilter>,
    multiple: bool,
) -> Result<Vec<String>> {
    validate_window(&window)?;
    let dialog = self::filters(window.dialog().file().set_parent(&window), filters)?;
    let (sender, receiver) = oneshot::channel();
    if multiple {
        dialog.pick_files(move |paths| {
            let _ = sender.send(paths.unwrap_or_default());
        });
    } else {
        dialog.pick_file(move |path| {
            let _ = sender.send(path.into_iter().collect());
        });
    }
    receiver
        .await
        .map_err(|_| "파일 선택 창 응답이 끊겼습니다.")?
        .into_iter()
        .map(local_path)
        .collect()
}

// 초기 파일명은 검증하고 이전 저장 폴더가 남아 있으면 같은 위치에서 저장창을 엽니다.
#[tauri::command]
pub async fn save_file(
    window: WebviewWindow,
    filters: Vec<FileFilter>,
    default_name: Option<String>,
    default_directory: Option<String>,
) -> Result<Option<String>> {
    validate_window(&window)?;
    let mut dialog = self::filters(window.dialog().file().set_parent(&window), filters)?;
    if let Some(name) = default_name {
        if name.len() > 255 || name.contains(['/', '\\', ':', '\0']) {
            return Err("기본 저장 파일명이 올바르지 않습니다.".into());
        }
        dialog = dialog.set_file_name(name);
    }
    if let Some(directory) = default_directory {
        let path = std::path::Path::new(&directory);
        if directory.len() <= 32768
            && !directory.chars().any(char::is_control)
            && path.is_absolute()
            && path.is_dir()
        {
            dialog = dialog.set_directory(path);
        }
    }
    let (sender, receiver) = oneshot::channel();
    dialog.save_file(move |path| {
        let _ = sender.send(path);
    });
    receiver
        .await
        .map_err(|_| "저장 창 응답이 끊겼습니다.")?
        .map(local_path)
        .transpose()
}

// 선택한 작업 폴더를 표시하며 취소는 정상 반환으로 전달합니다.
#[tauri::command]
pub async fn pick_folder(window: WebviewWindow) -> Result<Option<String>> {
    validate_window(&window)?;
    let (sender, receiver) = oneshot::channel();
    window
        .dialog()
        .file()
        .set_parent(&window)
        .pick_folder(move |path| {
            let _ = sender.send(path);
        });
    receiver
        .await
        .map_err(|_| "폴더 선택 창 응답이 끊겼습니다.")?
        .map(local_path)
        .transpose()
}
