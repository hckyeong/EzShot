use super::*;
use std::{fs, io::ErrorKind, os::windows::fs::MetadataExt};

// 보관한 편집본의 파일 위치를 구합니다.
pub(super) fn path(workspace: &Workspace, id: Uuid) -> PathBuf {
    workspace.root.join("Projects").join(format!("{id}.json"))
}

// 이번 Windows 세션에서 보관한 편집본을 최근에 저장한 순서로 돌려줍니다.
pub(super) fn list(
    workspace: &Workspace,
    state: &State,
    cancel: &Cancellation,
) -> HostResult<Value> {
    let entries = match fs::read_dir(workspace.root.join("Projects")) {
        Ok(entries) => entries,
        Err(error) if error.kind() == ErrorKind::NotFound => return Ok(json!({"projects": []})),
        Err(error) => return Err(format!("이전 편집본 폴더를 읽을 수 없습니다. {error}")),
    };
    let mut found = Vec::new();
    for entry in entries {
        cancel.check()?;
        let entry = entry.map_err(|error| error.to_string())?;
        let file = entry.path();
        let id = file
            .file_stem()
            .and_then(|name| name.to_str())
            .and_then(|name| Uuid::parse_str(name).ok());
        let Some(id) = id.filter(|id| {
            *id != state.project.project_id && file.extension().is_some_and(|kind| kind == "json")
        }) else {
            continue;
        };
        // 읽을 수 없는 편집본은 지우지 않고 목록에서만 뺍니다.
        let Ok(project) = load(state, &file, id, cancel) else {
            cancel.check()?;
            continue;
        };
        let saved = entry
            .metadata()
            .map_err(|error| error.to_string())?
            .last_write_time();
        found.push((saved, summary(&project, saved)?));
    }
    found.sort_by_key(|item| std::cmp::Reverse(item.0));
    Ok(json!({"projects": found.into_iter().map(|item| item.1).collect::<Vec<_>>()}))
}

// 목록에서 편집본을 구별할 저장 시각, 길이, 크기와 첫 장면을 모읍니다.
fn summary(project: &Project, saved: u64) -> HostResult<Value> {
    let canvas = project.canvas()?;
    Ok(json!({
        "id": project.project_id,
        "savedAt": library::file_date(saved)?,
        "duration": seconds(project.duration()?),
        "clipCount": project.clips.len(),
        "effectCount": project.effects.len(),
        "width": canvas.width,
        "height": canvas.height,
        "thumbnailAssetId": project.clips.iter().min_by_key(|clip| clip.start).map(|clip| clip.asset_id),
    }))
}

// 보관 파일을 검증하고 이미 지운 원본을 뺀 편집본만 돌려줍니다.
fn load(state: &State, file: &Path, id: Uuid, cancel: &Cancellation) -> HostResult<Project> {
    let mut project = storage::project(file, cancel)?
        .filter(|project| project.project_id == id)
        .ok_or("선택한 편집본을 찾을 수 없습니다.")?;
    if let Some(cleaned) = History::new(&project)?.forget(&state.library.removed_ids()?)? {
        project = cleaned;
    }
    for clip in &project.clips {
        state.library.asset(clip.asset_id)?;
    }
    if !project.has_content() {
        return Err("선택한 편집본에 남은 내용이 없습니다.".into());
    }
    Ok(project)
}

// 고른 편집본을 열고 지금 편집하던 내용은 같은 목록에 보관합니다.
pub(super) fn open(
    workspace: &Workspace,
    state: &mut State,
    id: Uuid,
    cancel: &Cancellation,
) -> HostResult<()> {
    if id == state.project.project_id {
        return Ok(());
    }
    let project = load(state, &path(workspace, id), id, cancel)?;
    workspace.start(state, project, cancel)
}
