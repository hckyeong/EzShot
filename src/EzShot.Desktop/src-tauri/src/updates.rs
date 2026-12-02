mod feed;
mod install;

use crate::host::Result;
use serde::Serialize;
use std::sync::Mutex;
use tauri::{AppHandle, Emitter, Manager, State, WebviewWindow};

// 배포 빌드는 CI가 지정한 버전을 사용하고 개발 빌드는 패키지 버전을 사용합니다.
fn version() -> &'static str {
    option_env!("EZSHOT_BUILD_VERSION").unwrap_or(env!("CARGO_PKG_VERSION"))
}

#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Status {
    current_version: String,
    available_version: Option<String>,
    phase: String,
    message: String,
    downloaded: u64,
    total: u64,
}

pub struct Updates {
    gate: Mutex<()>,
    status: Mutex<Status>,
    pending: Mutex<Option<feed::Candidate>>,
}
impl Default for Updates {
    // 업데이트 상태는 앱 창과 독립된 메모리에만 두고 실행마다 다시 검증합니다.
    fn default() -> Self {
        Self {
            gate: Mutex::new(()),
            pending: Mutex::new(None),
            status: Mutex::new(Status {
                current_version: version().into(),
                available_version: None,
                phase: "idle".into(),
                message: "업데이트를 확인할 수 있습니다.".into(),
                downloaded: 0,
                total: 0,
            }),
        }
    }
}

// 업데이트 제어는 신뢰하는 메인 설정창에만 허용합니다.
fn authorize(window: &WebviewWindow) -> Result<()> {
    if window.label() != "main" {
        return Err("업데이트는 메인 설정창에서만 실행할 수 있습니다.".into());
    }
    Ok(())
}

// 진행 상태만 웹뷰에 전달하며 서버가 제공한 URL이나 실행 경로는 전달하지 않습니다.
fn publish(
    app: &AppHandle,
    phase: &str,
    message: String,
    progress: Option<(u64, u64)>,
) -> Result<Status> {
    let state = app.state::<Updates>();
    let mut status = state
        .status
        .lock()
        .map_err(|_| "업데이트 상태를 읽을 수 없습니다.")?;
    status.phase = phase.into();
    status.message = message;
    if let Some((downloaded, total)) = progress {
        status.downloaded = downloaded;
        status.total = total;
    }
    let result = status.clone();
    let _ = app.emit_to("main", "ezshot:update-status", &result);
    Ok(result)
}

// 설정창을 다시 열어도 현재 진행 상태를 같은 값으로 표시합니다.
#[tauri::command]
pub fn update_status(window: WebviewWindow, state: State<'_, Updates>) -> Result<Status> {
    authorize(&window)?;
    state
        .status
        .lock()
        .map(|status| status.clone())
        .map_err(|_| "업데이트 상태를 읽을 수 없습니다.".into())
}

// 네트워크·서명 검사를 작업 스레드에서 수행하여 캡처와 편집 입력을 막지 않습니다.
#[tauri::command]
pub async fn update_check(window: WebviewWindow, app: AppHandle) -> Result<Status> {
    authorize(&window)?;
    tauri::async_runtime::spawn_blocking(move || {
        let state = app.state::<Updates>();
        let _gate = state
            .gate
            .try_lock()
            .map_err(|_| "업데이트 작업이 이미 진행 중입니다.")?;
        publish(
            &app,
            "checking",
            "새 버전을 확인하고 있습니다.".into(),
            Some((0, 0)),
        )?;
        let cached = state
            .pending
            .lock()
            .map_err(|_| "업데이트 정보를 읽을 수 없습니다.")?
            .clone();
        match feed::check(version(), cached.as_ref()) {
            Ok(candidate) => {
                let available = candidate
                    .as_ref()
                    .map(|value| value.manifest.version.clone());
                *state
                    .pending
                    .lock()
                    .map_err(|_| "업데이트 정보를 저장할 수 없습니다.")? = candidate;
                state
                    .status
                    .lock()
                    .map_err(|_| "업데이트 상태를 저장할 수 없습니다.")?
                    .available_version = available.clone();
                publish(
                    &app,
                    if available.is_some() {
                        "available"
                    } else {
                        "idle"
                    },
                    available
                        .map(|value| format!("새 버전 {value}을 설치할 수 있습니다."))
                        .unwrap_or_else(|| "새로 배포된 업데이트가 없습니다.".into()),
                    None,
                )
            }
            Err(error) => {
                publish(&app, "error", error.clone(), None)?;
                Err(error)
            }
        }
    })
    .await
    .map_err(|_| "업데이트 확인 작업이 종료되었습니다.".to_string())?
}

// 검증된 설치창에 앱 종료·재실행을 맡기고 설치 전에 취소하면 현재 앱을 유지합니다.
#[tauri::command]
pub async fn update_install(window: WebviewWindow, app: AppHandle) -> Result<Status> {
    authorize(&window)?;
    tauri::async_runtime::spawn_blocking(move || {
        let state = app.state::<Updates>();
        let _gate = state
            .gate
            .try_lock()
            .map_err(|_| "업데이트 작업이 이미 진행 중입니다.")?;
        let candidate = state
            .pending
            .lock()
            .map_err(|_| "업데이트 정보를 읽을 수 없습니다.")?
            .clone()
            .ok_or("먼저 새 업데이트를 확인해 주세요.")?;
        publish(
            &app,
            "downloading",
            "서명된 설치파일을 내려받고 있습니다.".into(),
            Some((0, candidate.manifest.size)),
        )?;
        let result = install::run(
            &candidate,
            |downloaded, total| {
                let _ = publish(
                    &app,
                    "downloading",
                    "서명된 설치파일을 내려받고 있습니다.".into(),
                    Some((downloaded, total)),
                );
            },
            || {
                let _ = publish(
                    &app,
                    "installing",
                    "설치창에서 진행하면 기존 EzShot을 종료하고 설치 후 새 버전을 자동 실행합니다.".into(),
                    None,
                );
            },
        );
        match result {
            Ok(()) => publish(
                &app,
                "available",
                "설치창을 닫았습니다. 업데이트를 다시 진행할 수 있습니다.".into(),
                None,
            ),
            Err(error) => {
                publish(&app, "error", error.clone(), None)?;
                Err(error)
            }
        }
    })
    .await
    .map_err(|_| "업데이트 설치 작업이 종료되었습니다.".to_string())?
}
