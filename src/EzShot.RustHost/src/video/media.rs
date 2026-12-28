use super::*;
use super::{
    preview::{Cache, Plan, Session, Worker},
    render::{Profile, Scene},
};
use crate::image::skia::Graphics;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};

pub(super) struct Engine {
    app_dir: PathBuf,
    root: PathBuf,
    pub disk: super::disk::Disk,
    graphics: Mutex<Option<Arc<Graphics>>>,
    cache: Arc<Mutex<Cache>>,
    preview: Mutex<Option<Arc<Session>>>,
    warm: Mutex<Option<Worker>>,
    frame: Mutex<Option<(u64, Cancellation)>>,
    frame_sequence: AtomicU64,
    generation: AtomicU64,
    interacting: AtomicBool,
    audio: Mutex<Option<super::sound::Playback>>,
    export: Mutex<Option<Cancellation>>,
    progress: AtomicU64,
    inspection: Mutex<super::inspection::Inspection>,
    inspection_request: Mutex<Option<(u64, Cancellation)>>,
    inspection_sequence: AtomicU64,
}

impl Engine {
    // 미디어 작업별 잠금과 공유 RAM 예산을 초기화합니다.
    pub fn new(app_dir: PathBuf, root: PathBuf, ram: i32) -> HostResult<Self> {
        let disk = super::disk::Disk::new(&root)?;
        Ok(Self {
            app_dir,
            root,
            disk,
            graphics: Mutex::new(None),
            cache: Arc::new(Mutex::new(Cache::new(ram)?)),
            preview: Mutex::new(None),
            warm: Mutex::new(None),
            frame: Mutex::new(None),
            frame_sequence: AtomicU64::new(0),
            generation: AtomicU64::new(0),
            interacting: AtomicBool::new(false),
            audio: Mutex::new(None),
            export: Mutex::new(None),
            progress: AtomicU64::new(0),
            inspection: Mutex::new(super::inspection::Inspection::default()),
            inspection_request: Mutex::new(None),
            inspection_sequence: AtomicU64::new(0),
        })
    }

    // 편집 상태 잠금과 독립인 프레임·타일·PCM 및 내보내기 요청을 처리합니다.
    pub fn handle(
        &self,
        workspace: &Workspace,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> Option<HostResult<HostResponse>> {
        Some(match method {
            "video.frame" => self.frame(workspace, args, cancel),
            "video.draftTiles" => self.run_inspection(cancel, || {
                super::inspection::draft(self, workspace, args, cancel)
            }),
            "video.trimFrame" => self.run_inspection(cancel, || {
                super::inspection::trim(self, workspace, args, cancel)
            }),
            "video.cache" => self.cache_status(args),
            "video.fonts" => self
                .graphics()
                .and_then(|graphics| graphics.families())
                .map(|names| HostResponse::json(json!(names))),
            "video.thumbnail" => super::inspection::thumbnail(&self.disk, workspace, args, cancel),
            "video.waveform" => super::sound::waveform(&self.root, workspace, args, cancel),
            "video.prepareAudio" => self.prepare_audio(workspace, cancel),
            "video.audio" => self.pcm(args, cancel),
            "video.export" => self.export(workspace, args, cancel),
            "video.cancelExport" => self.cancel_export(),
            "video.exportStatus" => Ok(HostResponse::json(
                json!({"percent":f64::from_bits(self.progress.load(Ordering::Acquire)),"exporting":self.exporting()}),
            )),
            _ => return None,
        })
    }

    // 실제 효과나 PNG가 필요할 때만 공용 Skia와 HarfBuzz를 준비합니다.
    pub fn graphics(&self) -> HostResult<Arc<Graphics>> {
        let mut graphics = lock(&self.graphics)?;
        if let Some(value) = graphics.as_ref() {
            return Ok(value.clone());
        }
        let value = Graphics::load(&self.app_dir)?;
        *graphics = Some(value.clone());
        Ok(value)
    }

    // 실제 그리기에 쓰는 텍스트 조판값으로 효과 상자를 맞춥니다.
    pub fn fit_text(&self, effect: &mut Effect) -> HostResult<()> {
        let graphics = self.graphics()?;
        super::render::fit_text(&graphics, effect)
    }

    // 화면에서 새 프로젝트 세대가 시작되면 이전 탐색과 선행 렌더의 결과를 취소합니다.
    pub fn invalidate(&self) {
        self.generation.fetch_add(1, Ordering::AcqRel);
        if let Ok(frame) = self.frame.lock() {
            if let Some((_, cancel)) = frame.as_ref() {
                cancel.cancel();
            }
        }
        if let Ok(warm) = self.warm.lock() {
            if let Some(worker) = warm.as_ref() {
                worker.cancel.cancel();
            }
        }
        self.cancel_inspection();
    }

    // 조작 중 선행 렌더를 멈추고 끝나면 열린 디코더를 미리보기에 반환합니다.
    pub fn interaction(&self, active: bool) -> HostResult<()> {
        self.interacting.store(active, Ordering::Release);
        if let Ok(mut cache) = self.cache.lock() {
            cache.pause(active);
        }
        if active {
            if let Ok(warm) = self.warm.lock() {
                if let Some(worker) = warm.as_ref() {
                    worker.cancel.cancel();
                }
            }
        } else {
            self.cancel_inspection();
            let inspection = std::mem::take(&mut *lock(&self.inspection)?);
            let preview = lock(&self.preview)?.clone();
            if let Some(preview) = preview {
                inspection.return_readers(&preview.scene)?;
            }
        }
        Ok(())
    }

    // 첫 드래그에서 이미 표시한 영상의 디코더와 표본을 빌려 재개방을 피합니다.
    pub(super) fn reuse_preview_readers(&self, target: &Scene) -> HostResult<()> {
        self.stop_warm()?;
        let preview = lock(&self.preview)?.clone();
        if let Some(preview) = preview {
            target.reuse_readers(&preview.scene)?;
        }
        Ok(())
    }

    // 새 조작 요청만 남기고 이전 초안 또는 트림 요청을 취소합니다.
    fn run_inspection(
        &self,
        cancel: &Cancellation,
        action: impl FnOnce() -> HostResult<HostResponse>,
    ) -> HostResult<HostResponse> {
        let sequence = self.inspection_sequence.fetch_add(1, Ordering::AcqRel) + 1;
        {
            let mut slot = lock(&self.inspection_request)?;
            if slot.as_ref().is_some_and(|(id, _)| *id > sequence) {
                return Err("새 영상 조작 요청이 있습니다.".into());
            }
            if let Some((_, old)) = slot.replace((sequence, cancel.clone())) {
                old.cancel();
            }
        }
        let result = action();
        let mut slot = lock(&self.inspection_request)?;
        if slot.as_ref().is_some_and(|(id, _)| *id == sequence) {
            slot.take();
        }
        result
    }

    // 손을 놓거나 장면이 바뀌면 진행 중 조작의 디코드와 합성을 중단합니다.
    fn cancel_inspection(&self) {
        if let Ok(slot) = self.inspection_request.lock() {
            if let Some((_, cancel)) = slot.as_ref() {
                cancel.cancel();
            }
        }
    }

    // 같은 품질에서 메모리 비율만 바뀌어도 즉시 기존 예산을 조정합니다.
    pub fn set_ram(&self, ram: i32) -> HostResult<()> {
        lock(&self.cache)?.set_limit(ram)
    }

    // 편집 요청이 최신 세대를 참조하는지 명시적으로 검사합니다.
    fn check_generation(&self, generation: u64, cancel: &Cancellation) -> HostResult<()> {
        cancel.check()?;
        if self.generation.load(Ordering::Acquire) != generation {
            return Err("영상 프레임 요청이 변경되었습니다.".into());
        }
        Ok(())
    }

    // 최신 탐색 요청만 합성하고 같은 구간의 현재 RAM 픽셀을 재사용합니다.
    fn frame(
        &self,
        workspace: &Workspace,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        let sequence = self.frame_sequence.fetch_add(1, Ordering::AcqRel) + 1;
        {
            let mut frame = lock(&self.frame)?;
            if frame.as_ref().is_some_and(|(id, _)| *id > sequence) {
                return Err("새 영상 프레임 요청이 대기 중입니다.".into());
            }
            if let Some((_, old)) = frame.replace((sequence, cancel.clone())) {
                old.cancel();
            }
        }
        let result = self.frame_core(workspace, args, cancel);
        let mut frame = lock(&self.frame)?;
        if frame.as_ref().is_some_and(|(id, _)| *id == sequence) {
            frame.take();
        }
        result
    }

    // 포커스 프레임은 선행 작업이 디코더를 놓은 뒤 즉시 가져오거나 렌더합니다.
    fn frame_core(
        &self,
        workspace: &Workspace,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        let generation = self.generation.load(Ordering::Acquire);
        let input = workspace.capture(true, args, cancel)?;
        self.check_generation(generation, cancel)?;
        if !input.project.has_content() {
            if lock(&self.preview)?.take().is_some() {
                self.stop_warm()?;
                lock(&self.cache)?.clear()?;
            }
            return Ok(HostResponse::bytes(vec![]));
        }
        let at = input.at;
        let profile = Profile::preview(&input.project, input.divisor, input.fps)?;
        let session = self.session(input, profile, generation, cancel)?;
        let plan = &session.plan;
        let frame = profile.time(0, at)?.clamp(0, plan.total - 1);
        let time = profile.time(1, frame)?;
        let cached = {
            let mut cache = lock(&self.cache)?;
            cache.focus(frame);
            cache.get(plan, frame, true)?
        };
        if let Some(pixels) = cached {
            self.check_generation(generation, cancel)?;
            let result = pack_frame(profile, time, &pixels.bytes)?;
            self.ensure_warm(session.clone(), frame, generation, cancel)?;
            return Ok(result);
        }
        self.stop_warm()?;
        self.check_generation(generation, cancel)?;
        let mut pixels = self.allocate(profile.bytes())?;
        session.scene.render(frame, &mut pixels.bytes, cancel)?;
        self.check_generation(generation, cancel)?;
        let pixels = Arc::new(pixels);
        lock(&self.cache)?.publish(plan, frame, pixels.clone())?;
        let result = pack_frame(profile, time, &pixels.bytes)?;
        self.ensure_warm(session, frame, generation, cancel)?;
        Ok(result)
    }

    // 캐시 적중 뒤에도 제스처에서 멈췄던 선행 작업을 현재 프레임부터 재개합니다.
    fn ensure_warm(
        &self,
        session: Arc<Session>,
        frame: i64,
        generation: u64,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        if self.interacting.load(Ordering::Acquire)
            || self.check_generation(generation, cancel).is_err()
        {
            return Ok(());
        }
        let mut warm = lock(&self.warm)?;
        if self.interacting.load(Ordering::Acquire)
            || self.check_generation(generation, cancel).is_err()
        {
            return Ok(());
        }
        if warm
            .as_ref()
            .is_none_or(|worker| worker.cancel.is_cancelled() || worker.resumable(frame))
        {
            *warm = Some(Worker::start(session, self.cache.clone(), frame)?);
        }
        Ok(())
    }

    // 재생 위치와 보기만 달라지면 디코더 및 장면을 재생성하지 않습니다.
    fn session(
        &self,
        input: MediaInput,
        profile: Profile,
        generation: u64,
        cancel: &Cancellation,
    ) -> HostResult<Arc<Session>> {
        let mut slot = lock(&self.preview)?;
        if let Some(previous) = slot.as_ref() {
            if previous.plan.profile == profile
                && same_pixels(&previous.input.project, &input.project)
            {
                return Ok(previous.clone());
            }
        }
        let plan = Plan::new(&input, profile)?;
        let bounds = input.project.canvas()?;
        let scene = Scene::create(&input, profile, bounds, &|| self.graphics(), cancel)?;
        self.stop_warm()?;
        self.check_generation(generation, cancel)?;
        {
            let mut cache = lock(&self.cache)?;
            cache.set_limit(input.ram)?;
            cache.apply(&plan)?;
        }
        let session = Arc::new(Session { scene, plan, input });
        *slot = Some(session.clone());
        Ok(session)
    }

    // 선행 작업이 원본과 장면을 돌려줄 때까지 종료합니다.
    fn stop_warm(&self) -> HostResult<()> {
        let worker = lock(&self.warm)?.take();
        drop(worker);
        Ok(())
    }

    // 프레임과 타일이 같은 미리보기 RAM 한도를 사용합니다.
    pub(super) fn allocate(&self, bytes: usize) -> HostResult<super::preview::Pixels> {
        lock(&self.cache)?
            .allocate(bytes, None)?
            .ok_or_else(|| "현재 영상 프레임에 사용할 메모리가 부족합니다.".into())
    }

    // 타임라인의 녹색 구간을 기존 캐시에서 변경분만 반환합니다.
    fn cache_status(&self, args: &Value) -> HostResult<HostResponse> {
        Ok(HostResponse::json(
            lock(&self.cache)?.snapshot(args["revision"].as_i64().unwrap_or(-1))?,
        ))
    }

    // 재생할 혼합 PCM을 실제 타임라인의 오디오·음소거 규칙대로 준비합니다.
    fn prepare_audio(
        &self,
        workspace: &Workspace,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        let generation = self.generation.load(Ordering::Acquire);
        let input = workspace.capture(true, &Value::Null, cancel)?;
        let mut reader = lock(&self.audio)?;
        self.check_generation(generation, cancel)?;
        if reader
            .as_ref()
            .is_none_or(|existing| !super::sound::same_audio(&existing.project, &input.project))
        {
            reader.take();
            let prepared = super::sound::Playback::new(&self.disk, &input, cancel)?;
            self.check_generation(generation, cancel)?;
            *reader = prepared;
        }
        if let Some(reader) = reader.as_ref() {
            Ok(HostResponse::json(
                json!({"ready":true,"rate":reader.info.sample_rate,"channels":reader.info.channels}),
            ))
        } else {
            Ok(HostResponse::json(json!({"ready":false})))
        }
    }

    // 준비된 스테레오 PCM의 요청 구간만 원래 이진 헤더와 함께 반환합니다.
    fn pcm(&self, args: &Value, cancel: &Cancellation) -> HostResult<HostResponse> {
        let mut reader = lock(&self.audio)?;
        if let Some(playback) = reader.as_mut() {
            playback.read(args, cancel)
        } else {
            Ok(HostResponse::bytes(vec![]))
        }
    }

    // 편집본 스냅샷을 고정한 뒤 한 개의 출력만 처리하고 독립 진행률을 노출합니다.
    fn export(
        &self,
        workspace: &Workspace,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        {
            let mut slot = lock(&self.export)?;
            if slot.is_some() {
                return Err("다른 영상 내보내기가 진행 중입니다.".into());
            }
            *slot = Some(cancel.clone());
            self.progress.store(0, Ordering::Release);
        }
        let result = (|| {
            let input = workspace.capture(false, &Value::Null, cancel)?;
            super::output::export(
                self,
                &self.disk,
                &input,
                args,
                &|value| self.progress.store(f64::to_bits(value), Ordering::Release),
                cancel,
            )
        })();
        lock(&self.export)?.take();
        result
    }

    // 편집 중인 RAM 프레임이 정확히 동일한 프록시 구간에 있을 때 읽습니다.
    pub(super) fn proxy_frame(
        &self,
        plan: &Plan,
        frame: i64,
    ) -> HostResult<Option<Arc<super::preview::Pixels>>> {
        lock(&self.cache)?.get(plan, frame, false)
    }

    // 진행 중 내보내기의 취소 토큰을 프런트 버튼에 연결합니다.
    fn cancel_export(&self) -> HostResult<HostResponse> {
        if let Some(cancel) = lock(&self.export)?.as_ref() {
            cancel.cancel();
        }
        Ok(HostResponse::empty())
    }

    // 영상 목록 삭제에서 진행 중 인코더가 원본을 사용 중인지 확인합니다.
    pub fn exporting(&self) -> bool {
        self.export.lock().is_ok_and(|slot| slot.is_some())
    }

    // 작업공간 닫기 시작에서 편집과 연관된 모든 실제 작업 토큰을 취소합니다.
    pub fn cancel_all(&self) {
        self.invalidate();
        let _ = self.cancel_export();
    }

    // 진행 중 작업의 소유권 회수 후 원본 디코더·캐시·임대를 반환합니다.
    pub fn release_sources(&self) -> HostResult<()> {
        self.invalidate();
        self.stop_warm()?;
        lock(&self.preview)?.take();
        lock(&self.audio)?.take();
        *lock(&self.inspection)? = Default::default();
        lock(&self.cache)?.clear()
    }

    // 작업공간 수명이 끝난 시점에 모든 미디어 자원을 반환합니다.
    pub fn close(&self) -> HostResult<()> {
        self.release_sources()
    }

    // 조작 세션은 현재 스냅샷을 위한 소스와 타일만 빌릴 수 있습니다.
    pub(super) fn inspection(&self) -> HostResult<MutexGuard<'_, super::inspection::Inspection>> {
        lock(&self.inspection)
    }

    // 배치 초안 요청을 편집 화면의 현재 조작에만 허용합니다.
    pub(super) fn inspection_active(&self) -> bool {
        self.interacting.load(Ordering::Acquire)
    }
}

// 시간 탐색·확대·선택을 제외하고 실제 합성 조건이 동일한지 확인합니다.
fn same_pixels(a: &Project, b: &Project) -> bool {
    a.project_id == b.project_id
        && a.settings == b.settings
        && a.background_color == b.background_color
        && a.retained_canvas_bounds == b.retained_canvas_bounds
        && a.tracks
            .iter()
            .map(|t| (t.id, t.is_visible))
            .eq(b.tracks.iter().map(|t| (t.id, t.is_visible)))
        && a.clips == b.clips
        && a.placements == b.placements
        && a.effects == b.effects
        && a.layer_order == b.layer_order
        && a.effect_tracks == b.effect_tracks
}

// BGRA 요청의 크기·stride·표시 틱과 픽셀을 같은 전송 경계에 둡니다.
pub(super) fn pack_frame(profile: Profile, time: i64, pixels: &[u8]) -> HostResult<HostResponse> {
    if pixels.len() + 24 > crate::protocol::BINARY_MAX {
        return Err("영상 프레임이 전송 한도를 초과했습니다.".into());
    }
    let mut data = Vec::with_capacity(24 + pixels.len());
    for value in [
        profile.width,
        profile.height,
        profile.width * 4,
        pixels.len() as u32,
    ] {
        data.extend(value.to_le_bytes());
    }
    data.extend(time.to_le_bytes());
    data.extend_from_slice(pixels);
    Ok(HostResponse::bytes(data))
}
