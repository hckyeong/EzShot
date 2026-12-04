use crate::{host::Result, windows::show_main};
use std::{collections::HashMap, str::FromStr, sync::Mutex};
use tauri::{AppHandle, Emitter, Manager, State, WebviewWindow, Wry, plugin::TauriPlugin};
use tauri_plugin_global_shortcut::{Code, GlobalShortcutExt, Shortcut, ShortcutState};

#[derive(Default)]
pub struct Shortcuts {
    actions: Mutex<HashMap<u32, (Shortcut, String)>>,
    updating: tokio::sync::Mutex<()>,
}

const ACTIONS: &[&str] = &[
    "showMainWindowHotkey",
    "directCaptureHotkey",
    "regionCaptureHotkey",
    "fullscreenCaptureHotkey",
    "monitorCaptureHotkey",
    "unitRegionCaptureHotkey",
    "areaRecordingHotkey",
    "unitRegionRecordingHotkey",
    "monitorRecordingHotkey",
    "captureHistoryHotkey",
];

// 메인 창 열기만 창을 활성화하고 캡처·녹화 단축키는 표시 없이 바로 전달합니다.
pub fn plugin() -> TauriPlugin<Wry> {
    tauri_plugin_global_shortcut::Builder::new()
        .with_handler(|app, shortcut, event| {
            if event.state != ShortcutState::Pressed {
                return;
            }
            let state = app.state::<Shortcuts>();
            let action = state
                .actions
                .try_lock()
                .ok()
                .and_then(|actions| actions.get(&shortcut.id()).map(|item| item.1.clone()));
            if let Some(action) = action {
                dispatch_action(app, &action);
            }
        })
        .build()
}

// 일반 전역 단축키와 PrintScreen 훅을 동일한 창 비활성 실행 경로에 연결합니다.
pub fn dispatch_action(app: &AppHandle, action: &str) {
    if action == "showMainWindowHotkey" {
        show_main(app);
    } else {
        let _ = app.emit_to("main", "ezshot:shortcut", action);
    }
}

// 각 등록 결과를 추적하고 변경·복원 실패 뒤에도 실제 등록 상태에서 재시도합니다.
#[tauri::command]
pub async fn set_shortcuts(
    window: WebviewWindow,
    state: State<'_, Shortcuts>,
    bindings: Vec<(String, String)>,
) -> Result<()> {
    if window.label() != "main" || bindings.len() > ACTIONS.len() {
        return Err("요청한 단축키를 등록할 수 없습니다.".into());
    }
    let _updating = state.updating.lock().await;
    let app = window.app_handle();
    let mut desired = HashMap::new();
    for (action, accelerator) in bindings {
        if !ACTIONS.contains(&action.as_str()) || accelerator.len() > 56 {
            return Err("지원하지 않는 단축키 동작입니다.".into());
        }
        let shortcut = Shortcut::from_str(&accelerator)
            .map_err(|_| format!("단축키를 등록할 수 없습니다. {accelerator}"))?;
        if desired.insert(shortcut.id(), (shortcut, action)).is_some() {
            return Err("같은 단축키를 두 동작에 지정할 수 없습니다.".into());
        }
    }
    let previous = state
        .actions
        .lock()
        .map_err(|_| "단축키 상태를 읽을 수 없습니다.")?
        .clone();
    let manager = app.global_shortcut();
    let mut actual = previous.clone();
    // 운영체제의 개별 성공 여부만 등록 목록에 반영합니다.
    let mut change = |shortcut: Shortcut, register: bool| -> Result<()> {
        let result = if register {
            manager.register(shortcut)
        } else {
            manager.unregister(shortcut)
        };
        result.map_err(|error| format!("{} ({})", error, shortcut.id()))
    };
    let errors = reconcile_regular(&mut actual, &desired, &mut change, false);
    let failure = if let Some(error) = errors.first() {
        Some(format!("단축키 변경에 실패했습니다. {error}"))
    } else {
        let print_screen = desired
            .values()
            .filter(|(key, _)| key.key == Code::PrintScreen)
            .cloned()
            .collect();
        crate::print_screen::replace(app, print_screen).await.err()
    };
    if let Some(error) = failure {
        let recovery = reconcile_regular(&mut actual, &previous, &mut change, true);
        *state
            .actions
            .lock()
            .map_err(|_| "단축키 복구 상태를 기록할 수 없습니다.")? = actual;
        return Err(if recovery.is_empty() {
            error
        } else {
            format!(
                "{error} / 이전 단축키 복구도 일부 실패했습니다: {}",
                recovery.join(" / ")
            )
        });
    }
    *state
        .actions
        .lock()
        .map_err(|_| "단축키 상태를 기록할 수 없습니다.")? = desired;
    Ok(())
}

type Bindings = HashMap<u32, (Shortcut, String)>;

// 일반 단축키를 개별 조정하며 복구 단계는 실패한 항목 뒤의 나머지도 모두 시도합니다.
fn reconcile_regular(
    actual: &mut Bindings,
    target: &Bindings,
    change: &mut impl FnMut(Shortcut, bool) -> Result<()>,
    recover: bool,
) -> Vec<String> {
    let mut errors = Vec::new();
    let mut removed: Vec<_> = actual
        .iter()
        .filter(|(id, (key, _))| key.key != Code::PrintScreen && !target.contains_key(id))
        .map(|(id, entry)| (*id, entry.0))
        .collect();
    removed.sort_by_key(|(id, _)| *id);
    for (id, key) in removed {
        match change(key, false) {
            Ok(()) => {
                actual.remove(&id);
            }
            Err(error) => {
                errors.push(format!("해제 실패: {error}"));
                if !recover {
                    return errors;
                }
            }
        }
    }
    let mut added: Vec<_> = target
        .iter()
        .filter(|(id, (key, _))| key.key != Code::PrintScreen && !actual.contains_key(id))
        .map(|(id, entry)| (*id, entry.clone()))
        .collect();
    added.sort_by_key(|(id, _)| *id);
    for (id, entry) in added {
        match change(entry.0, true) {
            Ok(()) => {
                actual.insert(id, entry);
            }
            Err(error) => {
                errors.push(format!("등록 실패: {error}"));
                if !recover {
                    return errors;
                }
            }
        }
    }
    for (id, entry) in target {
        if entry.0.key != Code::PrintScreen && actual.contains_key(id) {
            actual.insert(*id, entry.clone());
        }
    }
    errors
}

// 촬영 세션과 전용 입력 스레드의 Esc 훅을 함께 켜고 늦은 이전 세션 종료는 무시합니다.
#[tauri::command]
pub async fn recording_escape(
    app: AppHandle,
    window: WebviewWindow,
    state: State<'_, Shortcuts>,
    enabled: bool,
    scroll: Option<bool>,
    session: Option<u64>,
) -> Result<u64> {
    if window.label() != "main" { return Err("이 창은 녹화 단축키를 변경할 수 없습니다.".into()); }
    let _updating = state.updating.lock().await;
    let control = app.state::<crate::recording_control::Control>();
    if enabled {
        let id = control.arm(scroll.unwrap_or(false))?;
        if let Err(error) = crate::print_screen::recording_escape(&app, true, id).await {
            control.disarm(id)?;
            return Err(error);
        }
        Ok(id)
    } else {
        let id = session.unwrap_or(0);
        if control.disarm(id)? { crate::print_screen::recording_escape(&app, false, id).await?; }
        Ok(id)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // 순수 등록 상태 검사에 사용할 일반 및 PrintScreen 항목을 만듭니다.
    fn bindings(keys: &[&str]) -> Bindings {
        keys.iter()
            .map(|text| {
                let key = Shortcut::from_str(text).unwrap();
                (key.id(), (key, (*text).to_owned()))
            })
            .collect()
    }

    // 해제 도중 실패한 항목은 남기고 이미 해제한 항목만 복원합니다.
    #[test]
    fn partial_removal_restores_only_removed_shortcuts() {
        let previous = bindings(&["F6", "F7", "PrintScreen"]);
        let target = bindings(&["PrintScreen"]);
        let mut actual = previous.clone();
        let mut removed = 0;
        let errors = reconcile_regular(
            &mut actual,
            &target,
            &mut |_, _| {
                removed += 1;
                if removed == 2 {
                    Err("해제 거부".into())
                } else {
                    Ok(())
                }
            },
            false,
        );
        assert_eq!(errors.len(), 1);
        assert_eq!(actual.len(), 2);
        let mut restored = 0;
        assert!(
            reconcile_regular(
                &mut actual,
                &previous,
                &mut |_, register| {
                    assert!(register);
                    restored += 1;
                    Ok(())
                },
                true
            )
            .is_empty()
        );
        assert_eq!(restored, 1);
        assert_eq!(actual, previous);
    }

    // 새 등록 해제와 이전 등록 복원이 모두 실패해도 실제 상태를 보존해 재시도합니다.
    #[test]
    fn failed_rollback_keeps_actual_state_for_retry() {
        let previous = bindings(&["F6", "F7", "PrintScreen"]);
        let target = bindings(&["F8", "F9", "PrintScreen"]);
        let mut actual = previous.clone();
        let mut registered = 0;
        let errors = reconcile_regular(
            &mut actual,
            &target,
            &mut |_, register| {
                if register {
                    registered += 1;
                }
                if registered == 2 {
                    Err("등록 거부".into())
                } else {
                    Ok(())
                }
            },
            false,
        );
        assert_eq!(errors.len(), 1);
        let mut attempts = 0;
        let recovery = reconcile_regular(
            &mut actual,
            &previous,
            &mut |_, _| {
                attempts += 1;
                Err("복구 거부".into())
            },
            true,
        );
        assert_eq!(attempts, 3);
        assert_eq!(recovery.len(), 3);
        assert_eq!(actual.len(), 2);
        assert!(
            actual
                .values()
                .any(|entry| entry.0.key == Code::PrintScreen)
        );
        assert!(reconcile_regular(&mut actual, &previous, &mut |_, _| Ok(()), true).is_empty());
        assert_eq!(actual, previous);
    }
}
