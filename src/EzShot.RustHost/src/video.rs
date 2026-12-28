mod disk;
mod edit;
mod history;
mod inspection;
mod library;
mod media;
mod model;
mod output;
mod preview;
mod projects;
mod render;
mod ripple;
mod sound;
mod storage;

use crate::{
    protocol::{Cancellation, HostResponse, HostResult},
    shared::Shared,
};
use history::History;
use library::{Asset, Lease, Library, display_size};
use model::*;
use serde::Serialize;
use serde_json::{Value, json};
use std::{
    collections::{HashMap, HashSet},
    path::{Path, PathBuf},
    sync::{Arc, Condvar, Mutex, MutexGuard},
};
use uuid::Uuid;

pub struct VideoBackend {
    shared: Arc<Shared>,
    workspace: Mutex<Option<Arc<Workspace>>>,
}

impl VideoBackend {
    // 라우터에 같은 사용자 설정과 영상 작업공간을 한 번 연결합니다.
    pub fn new(shared: Arc<Shared>) -> Self {
        Self {
            shared,
            workspace: Mutex::new(None),
        }
    }

    // 창 상태·원본 및 독립된 미디어 요청을 기존 영상 명령으로 전달합니다.
    pub fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        if method == "video.close" {
            self.close()?;
            return Ok(HostResponse::empty());
        }
        cancel.check()?;
        let workspace = self.workspace(cancel)?;
        let _request = workspace.enter(cancel)?;
        workspace.handle(method, args, cancel)
    }

    // 창 종료는 이전 작업을 취소하고 모든 접근을 회수한 뒤 작업공간을 분리합니다.
    pub fn close(&self) -> HostResult<()> {
        let mut slot = lock(&self.workspace)?;
        if let Some(workspace) = slot.take() {
            workspace.close()?;
        }
        Ok(())
    }

    // 새 Windows 세션 시작 시 기존 관리 보관소 정리를 적용합니다.
    pub fn clear_windows_session(&self) -> HostResult<()> {
        let cancel = Cancellation::new();
        let library = self
            .shared
            .workspace_root
            .join("Video")
            .join("MediaLibrary");
        if !library.is_dir() {
            return Ok(());
        }
        Library::open(library, &cancel)?.clear_session(&cancel)
    }

    // 공용 보관소 회복·프로젝트 초기화를 최초 요청에서만 수행합니다.
    fn workspace(&self, cancel: &Cancellation) -> HostResult<Arc<Workspace>> {
        let mut slot = lock(&self.workspace)?;
        if let Some(workspace) = slot.as_ref() {
            return Ok(workspace.clone());
        }
        let workspace = Arc::new(Workspace::new(self.shared.clone(), cancel)?);
        *slot = Some(workspace.clone());
        Ok(workspace)
    }
}

#[derive(Default)]
struct Requests {
    closed: bool,
    sequence: u64,
    active: HashMap<u64, Cancellation>,
}

struct Request<'a> {
    workspace: &'a Workspace,
    id: u64,
}
impl Drop for Request<'_> {
    // 완료된 영상 요청의 취소 등록을 지우고 종료 대기를 깨웁니다.
    fn drop(&mut self) {
        if let Ok(mut requests) = self.workspace.requests.lock() {
            requests.active.remove(&self.id);
            if requests.closed && requests.active.is_empty() {
                self.workspace.finished.notify_all();
            }
        }
    }
}

struct Workspace {
    shared: Arc<Shared>,
    root: PathBuf,
    state: Mutex<State>,
    requests: Mutex<Requests>,
    finished: Condvar,
    media: media::Engine,
}

impl Workspace {
    // 영상 보관소, 프로젝트 스냅샷과 미디어 세션을 분리해 초기화합니다.
    fn new(shared: Arc<Shared>, cancel: &Cancellation) -> HostResult<Self> {
        let root = shared.workspace_root.join("Video");
        let library = Library::open(root.join("MediaLibrary"), cancel)?;
        let target = root.join("current-project.json");
        let mut project =
            storage::project(&target, cancel)?.unwrap_or_else(|| Project::new(Settings::default()));
        let mut history = History::new(&project)?;
        if let Some(cleaned) = history.forget(&library.removed_ids()?)? {
            project = cleaned;
            storage::save_project(&target, &project, cancel)?;
        }
        let settings = shared.read_settings()?;
        let preferences = shared.read_preferences()?;
        let ram = setting(2, integer(&settings, "videoPreviewRamPercent", 20))?;
        let media = media::Engine::new(shared.app_dir.clone(), root.join("Cache"), ram)?;
        let mut state = State {
            library,
            project,
            history,
            selection: Selection::default(),
            selections: HashMap::new(),
            clipboard: None,
            source: None,
            source_asset: None,
            source_mode: false,
            source_time: 0,
            divisor: setting(0, integer(&settings, "videoPreviewDivisor", 2))?,
            fps: setting(1, integer(&settings, "videoPreviewFrameRateLimit", 0))?,
            ram,
            preferences,
            dirty: false,
            revision: 0,
            snap: None,
            nudge: None,
        };
        state.remember()?;
        Ok(Self {
            shared,
            root,
            state: Mutex::new(state),
            requests: Mutex::new(Requests::default()),
            finished: Condvar::new(),
            media,
        })
    }

    // 창 종료가 시작된 뒤에 들어오는 요청을 차단하고 진행 중 요청을 등록합니다.
    fn enter(&self, cancel: &Cancellation) -> HostResult<Request<'_>> {
        let mut requests = lock(&self.requests)?;
        if requests.closed {
            return Err("영상 작업공간이 닫혔습니다.".into());
        }
        requests.sequence += 1;
        let id = requests.sequence;
        requests.active.insert(id, cancel.clone());
        Ok(Request {
            workspace: self,
            id,
        })
    }

    // 진행 중 파일·디코더 접근을 회수하고 마지막 보기 변경을 저장합니다.
    fn close(&self) -> HostResult<()> {
        let mut requests = lock(&self.requests)?;
        requests.closed = true;
        for cancel in requests.active.values() {
            cancel.cancel();
        }
        self.media.cancel_all();
        while !requests.active.is_empty() {
            requests = self
                .finished
                .wait(requests)
                .map_err(|_| "영상 작업 종료에 실패했습니다.")?;
        }
        drop(requests);
        self.media.close()?;
        let mut state = lock(&self.state)?;
        self.flush(&mut state, &Cancellation::new())
    }

    // 편집 변경을 직렬화하되 렌더·오디오·내보내기는 모델 잠금 밖에서 실행합니다.
    fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        if let Some(response) = self.media.handle(self, method, args, cancel) {
            return response;
        }
        let mut state = lock(&self.state)?;
        cancel.check()?;
        let mut message = None;
        match method {
            "video.open" => {
                if args["paths"]
                    .as_array()
                    .is_some_and(|paths| !paths.is_empty())
                {
                    let insert = !state.project.has_content();
                    message = Some(self.import(&mut state, args, insert, cancel)?);
                } else if !state.project.has_content() {
                    if let Some(id) = optional_id(args, "assetId")? {
                        if flag(args, "insertIntoEmptyTimeline") {
                            let asset = state.library.asset(id)?.clone();
                            self.insert(&mut state, &[asset], args, cancel)?;
                        } else {
                            self.source(&mut state, id, cancel)?;
                        }
                    }
                }
            }
            "video.state" => {}
            "video.import" => {
                message = Some(self.import(&mut state, args, flag(args, "insert"), cancel)?)
            }
            "video.prepareDrop" => {
                let assets = drop_assets(&state, args)?;
                let mut items = Vec::with_capacity(assets.len());
                for asset in assets {
                    let _lease = state.library.acquire(asset.id)?;
                    let (width, height) = display_size(&asset, cancel)?;
                    items.push(json!({"id": asset.id, "width": width, "height": height}));
                }
                return Ok(HostResponse::json(json!({"projectId": state.project.project_id,
                    "at": seconds(state.project.playhead.0), "items": items})));
            }
            "video.insert" => {
                let assets = drop_assets(&state, args)?;
                self.insert(&mut state, &assets, args, cancel)?;
            }
            "video.importRecording" => {
                let asset = recording(args)?;
                let asset_id = state.library.import_recording(asset, cancel)?;
                return Ok(HostResponse::json(json!({"assetId":asset_id})));
            }
            "video.source" => self.source(&mut state, id(args, "assetId")?, cancel)?,
            "video.program" => {
                state.source_mode = false;
                self.media.invalidate();
            }
            "video.new" => self.new_project(&mut state, cancel)?,
            "video.projects" => {
                return Ok(HostResponse::json(projects::list(self, &state, cancel)?));
            }
            "video.openProject" => projects::open(self, &mut state, id(args, "id")?, cancel)?,
            "video.deleteAssets" => message = Some(self.delete_assets(&mut state, args, cancel)?),
            "video.preferences" => self.preferences(&mut state, args)?,
            "video.interaction" => {
                let active = flag(args, "active");
                self.media.interaction(active)?;
                if !active {
                    state.snap = None;
                }
            }
            "video.placeDraft" => {
                return Ok(HostResponse::json(
                    edit::placement_draft(&mut state, args)?.1,
                ));
            }
            "video.changeRecordingDirectory" => state
                .library
                .change_directory(Path::new(string(args, "path")?), cancel)?,
            "video.openStorage" => open_storage(state.library.directory())?,
            "video.storage" => {
                return Ok(HostResponse::json(
                    json!({"path":state.library.directory(),"bytes":state.library.bytes()?}),
                ));
            }
            "video.command" => edit::apply(self, &mut state, args, cancel)?,
            _ => return Err(format!("알 수 없는 영상 명령입니다. {method}")),
        }
        Ok(HostResponse::json(state.snapshot(message)?))
    }

    // 영상 목록 가져오기와 삽입을 같은 메타데이터 검사 결과에 연결합니다.
    fn import(
        &self,
        state: &mut State,
        args: &Value,
        insert: bool,
        cancel: &Cancellation,
    ) -> HostResult<String> {
        let mut assets = Vec::new();
        let mut failures = Vec::new();
        let paths = args["paths"]
            .as_array()
            .ok_or("영상 원본 경로를 지정해 주세요.")?;
        for path in paths {
            cancel.check()?;
            let Some(path) = path.as_str() else {
                return Err("영상 원본 경로가 올바르지 않습니다.".into());
            };
            match state.library.import_external(Path::new(path), cancel) {
                Ok(asset) => assets.push(asset),
                Err(error) => {
                    cancel.check()?;
                    failures.push(format!(
                        "{}: {error}",
                        Path::new(path)
                            .file_name()
                            .unwrap_or_default()
                            .to_string_lossy()
                    ));
                }
            }
        }
        if !assets.is_empty() {
            if insert {
                self.insert(state, &assets, args, cancel)?;
            } else if flag(args, "showSource") {
                self.source(state, assets.last().expect("등록된 원본").id, cancel)?;
            }
        }
        let summary = format!(
            "영상 {}개 {}",
            assets.len(),
            if insert { "추가" } else { "목록 등록" }
        );
        Ok(if failures.is_empty() {
            summary
        } else {
            format!("{summary}\n{}", failures.join("\n"))
        })
    }

    // 여러 영상을 같은 시각의 독립 배치 또는 지정 트랙에 추가하고 한 번의 이력으로 확정합니다.
    fn insert(
        &self,
        state: &mut State,
        assets: &[Asset],
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        let mut project = state.project.clone();
        let primed = project.has_content();
        let mut at = if primed {
            time_arg(args, "at", project.playhead.0)?
        } else {
            0
        };
        let mut track = optional_id(args, "trackId")?;
        let mut layer = args["layerIndex"].as_i64().map(|index| index as i32);
        let mut selected = Vec::new();
        let spacing = number(args, "spacing", 0.0);
        if !spacing.is_finite() || !(0.0..=32768.0).contains(&spacing) {
            return Err("영상 배치 간격이 올바르지 않습니다.".into());
        }
        for (index, asset) in assets.iter().enumerate() {
            let _lease = state.library.acquire(asset.id)?;
            let (width, height) = display_size(asset, cancel)?;
            if !project.has_content()
                && state.history.info.undo == 0
                && state.history.info.redo == 0
            {
                project.settings = Settings {
                    width,
                    height,
                    frame_rate_numerator: asset.frame_rate_numerator,
                    frame_rate_denominator: asset.frame_rate_denominator,
                    playback_speed: 1.0,
                };
            }
            let (x, y) = if !primed {
                (Some(index as f64 * spacing), Some(index as f64 * spacing))
            } else if track.is_some() || layer.is_some() {
                (None, None)
            } else {
                (args["x"].as_f64().map(|x| x + index as f64 * spacing),
                    args["y"].as_f64().map(|y| y + index as f64 * spacing))
            };
            edit::insert(
                &mut project,
                asset,
                (width, height),
                at,
                track,
                layer.take(),
                x,
                y,
            )?;
            let last = project.clips.last().expect("삽입된 클립");
            if track.is_some() || args["layerIndex"].is_number() {
                track = Some(last.track_id);
                at = last.at(1, project.settings.playback_speed, 0)?.ticks;
            }
            selected.push(last.id);
        }
        if let Some(&id) = selected.last() {
            state.remember()?;
            state.source_mode = false;
            let mut selection = Selection::default();
            selection.replace(if args["assetIds"].is_array() { selected } else { vec![id] }, vec![]);
            self.commit(state, project, Some(selection), cancel)?;
        }
        Ok(())
    }

    // 원본 탭은 편집본과 독립된 배속 및 재생 시각을 유지합니다.
    fn source(&self, state: &mut State, id: Uuid, cancel: &Cancellation) -> HostResult<()> {
        let asset = state.library.asset(id)?;
        let _lease = state.library.acquire(id)?;
        state.source = Some(source_project(asset, cancel)?);
        state.source_mode = true;
        state.source_time = 0;
        state.source_asset = Some(id);
        self.media.invalidate();
        Ok(())
    }

    // 현재 편집본을 보관한 뒤 새 프로젝트와 새 이력을 시작합니다.
    fn new_project(&self, state: &mut State, cancel: &Cancellation) -> HostResult<()> {
        self.start(state, Project::new(Settings::default()), cancel)
    }

    // 현재 편집본을 보관하고 지정한 편집본에서 새 이력을 시작합니다.
    // 디스크 저장까지 끝난 뒤에만 바꾸므로 저장에 실패하면 지금 편집본이 그대로 남습니다.
    fn start(&self, state: &mut State, project: Project, cancel: &Cancellation) -> HostResult<()> {
        let history = History::new(&project)?;
        if state.project.has_content() {
            storage::save_project(
                &projects::path(self, state.project.project_id),
                &state.project,
                cancel,
            )?;
        }
        storage::save_project(&self.root.join("current-project.json"), &project, cancel)?;
        state.history = history;
        state.project = project;
        state.selection = Selection::default();
        state.selections.clear();
        state.source = None;
        state.source_mode = false;
        state.source_asset = None;
        state.snap = None;
        state.nudge = None;
        self.touch(state)?;
        state.dirty = false;
        Ok(())
    }

    // 소유 원본 삭제를 확인하고 개별 실패 후에도 이미 삭제된 원본의 현재·보관 참조를 정리합니다.
    fn delete_assets(
        &self,
        state: &mut State,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<String> {
        if self.media.exporting() {
            return Err("내보내기를 마친 뒤 원본을 삭제해 주세요.".into());
        }
        let assets: Vec<_> = ids(args, "ids")?
            .into_iter()
            .map(|id| state.library.asset(id).cloned())
            .collect::<HostResult<_>>()?;
        if !flag(args, "confirmed")
            && assets
                .iter()
                .any(|asset| asset.ownership == 0)
        {
            return Err("캡처 원본 삭제를 확인해 주세요.".into());
        }
        self.media.release_sources()?;
        let mut removed = 0;
        let mut errors = Vec::new();
        for asset in &assets {
            match state.library.remove(asset, cancel) {
                Ok(true) => removed += 1,
                Ok(false) => {},
                Err(error) => errors.push(format!("{}: {error}", asset.name)),
            }
        }
        let ids = state.library.removed_ids()?;
        if state.source_asset.is_some_and(|id| ids.contains(&id)) {
            state.source_asset = None;
            state.source = None;
            state.source_mode = false;
        }
        state.selections.clear();
        if let Some(project) = state.history.forget(&ids)? {
            state.project = project;
            self.changed(state, cancel)?;
        } else {
            self.flush(state, cancel)?;
        }
        let folder = self.root.join("Projects");
        if folder.is_dir() {
            for entry in std::fs::read_dir(folder).map_err(|e| e.to_string())? {
                cancel.check()?;
                let path = entry.map_err(|e| e.to_string())?.path();
                if path.extension().and_then(|ext| ext.to_str()) != Some("json") {
                    continue;
                }
                // 읽을 수 없는 보관본은 편집본 목록과 같이 건너뛰고 나머지를 정리합니다.
                let Ok(Some(project)) = storage::project(&path, cancel) else {
                    cancel.check()?;
                    continue;
                };
                if let Some(cleaned) = History::new(&project)?.forget(&ids)? {
                    storage::save_project(&path, &cleaned, cancel)?;
                }
            }
        }
        Ok(if errors.is_empty() {
            format!("영상 {removed}개 정리 · 가져온 원본 파일은 유지됩니다.")
        } else {
            format!("영상 {removed}개 정리 · 완료하지 못한 작업: {}", errors.join(" / "))
        })
    }

    // 미리보기·편집 도구·원본 형식의 출력 선호를 사용자 설정에 반영합니다.
    fn preferences(&self, state: &mut State, args: &Value) -> HostResult<()> {
        if args["divisor"].is_number() || args["fps"].is_number() || args["ramPercent"].is_number()
        {
            let divisor = setting(0, integer(args, "divisor", state.divisor))?;
            let fps = setting(1, integer(args, "fps", state.fps))?;
            let ram = setting(2, integer(args, "ramPercent", state.ram))?;
            self.shared.update_settings(|settings| {
                settings["videoPreviewDivisor"] = json!(divisor);
                settings["videoPreviewFrameRateLimit"] = json!(fps);
                settings["videoPreviewRamPercent"] = json!(ram);
                Ok(())
            })?;
            self.media.set_ram(ram)?;
            state.divisor = divisor;
            state.fps = fps;
            state.ram = ram;
            self.media.invalidate();
        }
        if ["snap", "preserveAspect", "timelineHeight", "effectStyle"]
            .iter().chain(EXPORT_PREFERENCE_KEYS.iter())
            .any(|key| args.get(*key).is_some())
        {
            state.preferences = self.shared.update_preferences(|preferences| {
                for key in EXPORT_PREFERENCE_KEYS {
                    if let Some(value) = args.get(key) {
                        preferences[key] = value.clone();
                    }
                }
                for key in ["snap", "preserveAspect"] {
                    if let Some(value) = args[key].as_bool() {
                        preferences[key] = json!(value);
                    }
                }
                if let Some(value) = args["timelineHeight"].as_f64() {
                    preferences["timelineHeight"] = json!(value.clamp(168.0, 1600.0));
                }
                if args["effectStyle"].is_object() {
                    preferences["videoStyle"] =
                        web(&from_web::<Style>(args["effectStyle"].clone())?)?;
                }
                Ok(())
            })?;
        }
        Ok(())
    }

    // 네이티브 편집 이력에 후보를 확정하고 자동 저장 상태를 갱신합니다.
    fn commit(
        &self,
        state: &mut State,
        mut project: Project,
        selection: Option<Selection>,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        cancel.check()?;
        if !project.clips.is_empty() && !project.placements.is_empty() {
            let bounds = project.canvas()?;
            project.settings.width = bounds.width as i32;
            project.settings.height = bounds.height as i32;
        }
        project.playhead = Tick(project.playhead.0.clamp(0, project.duration()?));
        if state.history.commit(&project)? {
            state.project = project;
            state.source_mode = false;
            if let Some(selection) = selection {
                state.selection = selection;
            }
            self.changed(state, cancel)?;
        } else {
            self.flush(state, cancel)?;
        }
        Ok(())
    }

    // 누르고 있는 키로 이어지는 이동은 직전 이력 한 단계를 새 결과로 바꿉니다.
    fn replace(
        &self,
        state: &mut State,
        project: Project,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        cancel.check()?;
        history::validate(&project)?;
        let revision = state.revision;
        if let Some(base) = state.history.step(false)? {
            state.project = base;
            state.dirty = true;
        }
        self.commit(state, project.clone(), None, cancel)?;
        if state.revision == revision {
            // 처음 자리로 돌아왔으면 합칠 변경이 없으므로 되돌린 단계 위에 따로 확정합니다.
            if let Some(moved) = state.history.step(true)? {
                state.project = moved;
            }
            self.commit(state, project, None, cancel)?;
        }
        Ok(())
    }

    // 모델 변경을 새 미디어 세대로 표시하고 저장합니다.
    fn changed(&self, state: &mut State, cancel: &Cancellation) -> HostResult<()> {
        self.touch(state)?;
        self.flush(state, cancel)
    }

    // 저장 전까지의 변경 표시와 선택 이력만 갱신합니다.
    fn touch(&self, state: &mut State) -> HostResult<()> {
        state.revision += 1;
        state.dirty = true;
        state.selection.prune(&state.project);
        state.remember()?;
        self.media.invalidate();
        Ok(())
    }

    // 실패 시 저장 필요 표시를 유지하여 다음 정상 요청 또는 창 닫기에서 다시 기록합니다.
    fn flush(&self, state: &mut State, cancel: &Cancellation) -> HostResult<()> {
        if state.dirty {
            storage::save_project(
                &self.root.join("current-project.json"),
                &state.project,
                cancel,
            )?;
            state.dirty = false;
        }
        Ok(())
    }

    // 긴 작업이 원본을 사용할 수 있도록 불변 프로젝트와 임대를 짧게 획득합니다.
    fn capture(
        &self,
        display: bool,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<MediaInput> {
        let state = lock(&self.state)?;
        cancel.check()?;
        let project = if display {
            state.display()
        } else {
            &state.project
        };
        let mut assets = HashMap::new();
        let mut leases = Vec::new();
        for id in project
            .clips
            .iter()
            .map(|c| c.asset_id)
            .collect::<HashSet<_>>()
        {
            assets.insert(id, state.library.asset(id)?.clone());
            leases.push(state.library.acquire(id)?);
        }
        let at = time_arg(
            args,
            "at",
            if display && state.source_mode {
                state.source_time
            } else {
                project.playhead.0
            },
        )?;
        Ok(MediaInput {
            project: project.clone(),
            assets,
            _leases: leases,
            at,
            divisor: state.divisor,
            fps: state.fps,
            ram: state.ram,
        })
    }
}

const EXPORT_PREFERENCE_KEYS: [&str; 7] = [
    "exportPreset", "exportFormat", "exportScale", "exportFps",
    "exportMbps", "exportPalette", "exportDirectory",
];

struct MediaInput {
    project: Project,
    assets: HashMap<Uuid, Asset>,
    _leases: Vec<Lease>,
    at: i64,
    divisor: i32,
    fps: i32,
    ram: i32,
}

struct State {
    library: Library,
    project: Project,
    history: History,
    selection: Selection,
    selections: HashMap<i64, Selection>,
    clipboard: Option<Project>,
    source: Option<Project>,
    source_asset: Option<Uuid>,
    source_mode: bool,
    source_time: i64,
    divisor: i32,
    fps: i32,
    ram: i32,
    preferences: Value,
    revision: u64,
    dirty: bool,
    snap: Option<edit::Snap>,
    nudge: Option<(i64, edit::Nudge)>,
}

impl State {
    // 원본 탭의 재생 위치와 편집본 수정 위치는 별도 스냅샷을 사용합니다.
    fn display(&self) -> &Project {
        if self.source_mode {
            self.source.as_ref().unwrap_or(&self.project)
        } else {
            &self.project
        }
    }

    // 이력에서 유지 중인 각 스냅샷에 현재 선택 집합을 저장합니다.
    fn remember(&mut self) -> HostResult<()> {
        self.selections
            .insert(self.history.info.id, self.selection.clone());
        let alive: HashSet<_> = self.history.ids()?.into_iter().collect();
        self.selections.retain(|key, _| alive.contains(key));
        Ok(())
    }

    // 기존 HTML이 받는 편집 상태와 클립의 출력 시간을 반환합니다.
    fn snapshot(&self, message: Option<String>) -> HostResult<Value> {
        let project = &self.project;
        let display = self.display();
        let display_duration = display.duration()?;
        let position = if self.source_mode {
            self.source_time
        } else {
            project.playhead.0
        };
        let mut assets: Vec<_> = self
            .library
            .assets
            .iter()
            .filter(|asset| !asset.removed_from_library)
            .collect();
        assets.sort_by(|left, right| right.created_at.cmp(&left.created_at));
        let mut clips = Vec::with_capacity(project.clips.len());
        for clip in &project.clips {
            clips.push(json!({"id":clip.id,"assetId":clip.asset_id,"trackId":clip.track_id,"placementId":clip.placement_id,
                "playbackSpeed":clip.playback_speed,"sourceIn":seconds(clip.source_in.0),"sourceOut":seconds(clip.source_out.0),
                "start":seconds(clip.at(0, project.settings.playback_speed, 0)?.ticks),"end":seconds(clip.at(1, project.settings.playback_speed, 0)?.ticks),
                "speed":clip.at(6, project.settings.playback_speed, 0)?.speed}));
        }
        let mut effects = Vec::with_capacity(project.effects.len());
        for effect in &project.effects {
            let mut data = web(effect)?;
            data["start"] = json!(seconds(effect.start.0));
            data["end"] = json!(seconds(effect.end.0));
            effects.push(data);
        }
        let active_clips: Vec<_> = project
            .active(project.playhead.0, false)?
            .into_iter()
            .map(|index| project.clips[index].id)
            .collect();
        let active_effects: Vec<_> = project
            .active(project.playhead.0, true)?
            .into_iter()
            .map(|index| project.effects[index].id)
            .collect();
        let effect_style = self
            .preferences
            .get("videoStyle")
            .cloned()
            .unwrap_or(web(&Style::default())?);
        Ok(
            json!({"projectId":project.project_id,"revision":self.revision,"message":message,"canUndo":self.history.info.undo != 0,"canRedo":self.history.info.redo != 0,
            "sourceMode":self.source_mode,"sourceAsset":self.source_asset,"position":seconds(position),"duration":seconds(project.duration()?),"displayDuration":seconds(display_duration),
            "canvas":web(&display.canvas()?)?,"settings":web(&project.settings)?,"backgroundColor":project.background_color,"pixelsPerSecond":project.pixels_per_second,
            "view":web(&project.composition_view)?,"divisor":self.divisor,"fps":self.fps,"ramPercent":self.ram,"selection":self.selection,
            "assets":assets.into_iter().map(Asset::snapshot).collect::<Vec<_>>(),"clips":clips,"placements":web(&project.placements)?,
            "tracks":web(&project.tracks)?,"effectTracks":web(&project.effect_tracks)?,"layerOrder":project.layer_order,
            "effects":effects,"activeClips":active_clips,"activeEffects":active_effects,"snap":self.preferences["snap"].as_bool().unwrap_or(true),
            "timelineHeight":self.preferences["timelineHeight"].as_f64().unwrap_or(252.0),
            "preserveAspect":self.preferences["preserveAspect"].as_bool().unwrap_or(true),"effectStyle":effect_style,
            "exportPreferences":EXPORT_PREFERENCE_KEYS.iter().filter_map(|key| self.preferences.get(*key).map(|value| ((*key).to_owned(),value.clone()))).collect::<serde_json::Map<_,_>>()}),
        )
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
struct SelectionItem {
    id: Uuid,
    is_effect: bool,
}

#[derive(Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
struct Selection {
    clip_ids: Vec<Uuid>,
    effect_ids: Vec<Uuid>,
    primary: Option<SelectionItem>,
    #[serde(skip)]
    anchor: Option<SelectionItem>,
}

impl Selection {
    // 영상과 효과의 선택을 교체하고 마지막 유효 대상을 우선 항목으로 삼습니다.
    fn replace(&mut self, clips: Vec<Uuid>, effects: Vec<Uuid>) {
        self.clip_ids = clips;
        self.effect_ids = effects;
        self.primary = self
            .effect_ids
            .last()
            .map(|&id| SelectionItem {
                id,
                is_effect: true,
            })
            .or_else(|| {
                self.clip_ids.last().map(|&id| SelectionItem {
                    id,
                    is_effect: false,
                })
            });
        self.anchor = self.primary;
    }

    // 편집 또는 원본 제거로 사라진 영상과 효과를 선택에서 제외합니다.
    fn prune(&mut self, project: &Project) {
        self.clip_ids
            .retain(|id| project.clips.iter().any(|clip| clip.id == *id));
        self.effect_ids
            .retain(|id| project.effects.iter().any(|effect| effect.id == *id));
        if self.primary.is_some_and(|item| !self.contains(item)) {
            self.primary = self
                .effect_ids
                .last()
                .map(|&id| SelectionItem {
                    id,
                    is_effect: true,
                })
                .or_else(|| {
                    self.clip_ids.last().map(|&id| SelectionItem {
                        id,
                        is_effect: false,
                    })
                });
        }
        if self.anchor.is_some_and(|item| !self.contains(item)) {
            self.anchor = self.primary;
        }
    }

    // 영상 또는 효과가 현재 선택 집합에 속하는지 확인합니다.
    fn contains(&self, item: SelectionItem) -> bool {
        (if item.is_effect {
            &self.effect_ids
        } else {
            &self.clip_ids
        })
        .contains(&item.id)
    }
}

// 원본 미리보기와 트림은 회전·표시 비율을 적용한 독립 단일 프로젝트를 사용합니다.
fn source_project(asset: &Asset, cancel: &Cancellation) -> HostResult<Project> {
    let (width, height) = display_size(asset, cancel)?;
    let mut project = Project::new(Settings {
        width,
        height,
        frame_rate_numerator: asset.frame_rate_numerator,
        frame_rate_denominator: asset.frame_rate_denominator,
        playback_speed: 1.0,
    });
    edit::insert(
        &mut project,
        asset,
        (width, height),
        0,
        None,
        None,
        Some(0.0),
        Some(0.0),
    )?;
    Ok(project)
}

// 녹화기의 내부 등록 요청을 같은 카탈로그 원본 모델로 변환합니다.
fn recording(args: &Value) -> HostResult<Asset> {
    let video_path = std::path::absolute(string(args, "videoPath")?).map_err(|e| e.to_string())?;
    let audio_path = args["audioPath"]
        .as_str()
        .map(std::path::absolute)
        .transpose()
        .map_err(|e| e.to_string())?;
    let fps = integer(args, "frameRate", 0);
    let audio_kind = if audio_path.is_some() { 2 } else { 0 };
    let name = args["name"]
        .as_str()
        .or_else(|| video_path.file_stem().and_then(|name| name.to_str()))
        .unwrap_or("화면 녹화")
        .to_owned();
    Ok(Asset {
        id: Uuid::new_v4(),
        video_path,
        duration: Tick(
            args["durationTicks"]
                .as_i64()
                .ok_or("녹화 길이가 없습니다.")?,
        ),
        width: integer(args, "width", 0),
        height: integer(args, "height", 0),
        frame_rate_numerator: fps,
        frame_rate_denominator: 1,
        name,
        created_at: library::now(),
        ownership: 0,
        audio_kind,
        audio_path,
        audio_offset: Tick(args["audioOffsetTicks"].as_i64().unwrap_or(0)),
        removed_from_library: false,
        source_deleted: false,
        imported_file_length: None,
        imported_last_write_utc: None,
    })
}

// 기존 저장소 열기 명령을 Windows 폴더 열기로 연결합니다.
fn open_storage(path: &Path) -> HostResult<()> {
    use windows::{
        Win32::UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL},
        core::{PCWSTR, w},
    };
    let mut path = storage::wide(path);
    path.push(0);
    let result = unsafe {
        ShellExecuteW(
            None,
            w!("open"),
            PCWSTR(path.as_ptr()),
            PCWSTR::null(),
            PCWSTR::null(),
            SW_SHOWNORMAL,
        )
    };
    if result.0 as isize <= 32 {
        return Err("영상 저장 폴더를 열 수 없습니다.".into());
    }
    Ok(())
}

// 영상 관련 설정의 허용 범위는 기존 네이티브 정책에서 정합니다.
fn setting(kind: u32, input: i32) -> HostResult<i32> {
    let mut result = 0;
    check(
        unsafe { ezshot_native::settings_policy::ezshot_settings_value(kind, input, &mut result) },
        "영상 설정 확인",
    )?;
    Ok(result)
}

// 호스트에서 영상 편집 상태의 잠금 실패를 명시적 오류로 전달합니다.
fn lock<T>(mutex: &Mutex<T>) -> HostResult<MutexGuard<'_, T>> {
    mutex
        .lock()
        .map_err(|_| "영상 상태에 접근할 수 없습니다.".into())
}

// 취소와 Rust 엔진 오류를 IPC에서 표시 가능한 문장으로 변환합니다.
fn check(status: i32, operation: &str) -> HostResult<()> {
    match status {
        ezshot_native::OK => Ok(()),
        ezshot_native::CANCELLED => Err("작업이 취소되었습니다.".into()),
        status => Err(format!("{operation}에 실패했습니다. 오류 코드 {status}")),
    }
}

// 필요하지 않거나 비어 있는 GUID는 선택되지 않은 값으로 처리합니다.
fn optional_id(args: &Value, key: &str) -> HostResult<Option<Uuid>> {
    match args[key].as_str() {
        Some(text) if !text.is_empty() => Uuid::parse_str(text)
            .map(|id| (!id.is_nil()).then_some(id))
            .map_err(|_| "영상 식별자가 유효하지 않습니다.".into()),
        _ => Ok(None),
    }
}

// 기존 영상 명령의 필수 식별자 입력을 읽습니다.
fn id(args: &Value, key: &str) -> HostResult<Uuid> {
    optional_id(args, key)?.ok_or_else(|| "영상 식별자가 필요합니다.".into())
}

// 명령에 명시된 영상 식별자 배열을 확인합니다.
fn ids(args: &Value, key: &str) -> HostResult<Vec<Uuid>> {
    args[key]
        .as_array()
        .ok_or("영상 식별자 목록이 필요합니다.")?
        .iter()
        .map(|value| {
            value
                .as_str()
                .and_then(|text| Uuid::parse_str(text).ok())
                .ok_or_else(|| "영상 식별자가 유효하지 않습니다.".into())
        })
        .collect()
}

// 문자열로 전달된 영상 옵션의 존재를 검증합니다.
fn string<'a>(args: &'a Value, key: &str) -> HostResult<&'a str> {
    args[key]
        .as_str()
        .ok_or_else(|| format!("영상 요청에 {key} 값이 필요합니다."))
}

// 선택적으로 전달된 영상 플래그는 생략 시 거짓입니다.
fn flag(args: &Value, key: &str) -> bool {
    args[key].as_bool().unwrap_or(false)
}

// 선택적 드래그 좌표와 설정값에 이전 또는 기본값을 적용합니다.
fn number(args: &Value, key: &str, fallback: f64) -> f64 {
    args[key].as_f64().unwrap_or(fallback)
}

// 기존 프런트가 숫자로 보내는 정수 옵션을 읽습니다.
fn integer(args: &Value, key: &str, fallback: i32) -> i32 {
    args[key]
        .as_i64()
        .and_then(|value| i32::try_from(value).ok())
        .unwrap_or(fallback)
}

// 기록된 시간축에서 명령에 전달된 초 값을 틱으로 바꿉니다.
fn time_arg(args: &Value, key: &str, fallback: i64) -> HostResult<i64> {
    args[key]
        .as_f64()
        .map(ticks)
        .transpose()
        .map(|value| value.unwrap_or(fallback))
}

// 드래그 시작 프로젝트가 유지된 경우에만 지정한 원본들을 순서대로 해석합니다.
fn drop_assets(state: &State, args: &Value) -> HostResult<Vec<Asset>> {
    if let Some(project) = optional_id(args, "projectId")? {
        if project != state.project.project_id { return Err("영상 편집이 바뀌어 이전 드래그를 취소했습니다.".into()); }
    }
    let selected = if args["assetIds"].is_array() { ids(args, "assetIds")? } else { vec![id(args, "assetId")?] };
    if selected.is_empty() || selected.len() > 1024 { return Err("배치할 영상 수가 올바르지 않습니다.".into()); }
    selected.into_iter().map(|id| state.library.asset(id).cloned()).collect()
}
