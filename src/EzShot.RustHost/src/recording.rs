use crate::{
    paths::{backup, read_settings_json, store_json, wide_path},
    platform::{Platform, Rect},
    protocol::{Cancellation, HostResponse, HostResult},
    shared::Shared,
    video::VideoBackend,
};
use ezshot_native::{
    media::{
        self, FrameInfo, MediaInfo, MediaReader,
        record_encode::{self as native, screen},
    },
    recording::ezshot_loopback_record,
    recording_policy::{self as policy, Candidates, Profile},
    timeline_selection::Range,
};
use serde_json::{Value, json};
use std::{
    fs,
    path::{Path, PathBuf},
    sync::{Arc, Condvar, Mutex, mpsc},
    thread::{self, JoinHandle},
    time::{Duration, Instant},
};
use uuid::Uuid;

const ENCODERS: [&str; 4] = [
    "MediaFoundationH264",
    "NvidiaH264",
    "IntelQuickSyncH264",
    "AmdH264",
];
const READY_LIMIT: Duration = Duration::from_secs(10);
const MINIMUM_DURATION: i64 = 1_000_000;
#[cfg(test)]
const TICKS_PER_SECOND: i64 = 10_000_000;
const PROBE_FRAME_COUNT: u32 = 30;

pub struct Recording {
    shared: Arc<Shared>,
    state: Mutex<State>,
    finished: Condvar,
}
struct State {
    phase: Phase,
    response: Value,
}
enum Phase {
    Idle,
    Preparing(Cancellation),
    Running(Box<Active>),
    Finishing,
}
struct Active {
    video: Stream<screen::Outcome>,
    audio: Option<Stream<u64>>,
    path: PathBuf,
    audio_path: PathBuf,
    audio_start: i64,
    fps: u32,
}
struct Control {
    stop: Cancellation,
    ready: mpsc::SyncSender<i64>,
}
struct Stream<T> {
    stop: Cancellation,
    worker: Option<JoinHandle<(i32, T)>>,
    ready: mpsc::Receiver<i64>,
}

impl<T> Drop for Stream<T> {
    // 이 스트림만 중지하고 네이티브 장치와 파일이 반환될 때까지 기다립니다.
    fn drop(&mut self) {
        self.stop.cancel();
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}

impl<T> Stream<T> {
    // 실제 인코더 또는 WASAPI가 시작을 알릴 때까지 취소와 종료를 감시합니다.
    fn await_ready(&self, cancel: &Cancellation) -> HostResult<i64> {
        let started = Instant::now();
        while started.elapsed() < READY_LIMIT {
            cancel.check()?;
            match self.ready.recv_timeout(Duration::from_millis(20)) {
                Ok(time) if !self.ended() && time > 0 => return Ok(time),
                Ok(_) | Err(mpsc::RecvTimeoutError::Disconnected) => {
                    return Err("첫 출력을 확인하기 전에 녹화 장치가 종료되었습니다.".into());
                }
                Err(mpsc::RecvTimeoutError::Timeout) => {}
            }
        }
        Err("녹화의 첫 출력을 제한 시간 안에 확인하지 못했습니다.".into())
    }

    // 백그라운드 스트림의 예상치 못한 자연 종료도 상태 명령에서 회수합니다.
    fn ended(&self) -> bool {
        self.worker.as_ref().is_none_or(JoinHandle::is_finished)
    }

    // 파일 닫기까지 한 번만 기다리고 호출 결과와 출력 메타데이터를 회수합니다.
    fn join(&mut self) -> HostResult<(i32, T)> {
        self.worker
            .take()
            .ok_or("녹화 작업을 찾을 수 없습니다.")?
            .join()
            .map_err(|_| "녹화 작업이 예기치 않게 종료되었습니다.".into())
    }
}

impl Recording {
    // 아직 화면이나 오디오 장치를 열지 않고 녹화 상태만 준비합니다.
    pub fn new(shared: Arc<Shared>) -> Self {
        Self {
            shared,
            state: Mutex::new(State {
                phase: Phase::Idle,
                response: status("idle", "녹화할 대상을 선택하세요."),
            }),
            finished: Condvar::new(),
        }
    }

    // Tauri의 녹화 명령을 같은 물리 영역과 관리 영상 저장소로 연결합니다.
    pub fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
        platform: &Platform,
        library: &VideoBackend,
    ) -> HostResult<HostResponse> {
        let result = match method {
            "recording.status" => self.poll(library)?,
            "recording.bounds" => json!(platform.bounds(args)?.0),
            "recording.start" => self.start(platform.bounds(args)?.0, cancel)?,
            "recording.stop" => self.stop(library, false)?,
            "recording.openFolder" => {
                let current = library.handle("video.storage", &Value::Null, cancel)?;
                let path = current.data["path"]
                    .as_str()
                    .ok_or("녹화 보관소 경로를 찾을 수 없습니다.")?;
                let path = Path::new(path);
                if !path.is_absolute() {
                    return Err("녹화 보관소 경로가 올바르지 않습니다.".into());
                }
                fs::create_dir_all(path).map_err(crate::paths::io_error)?;
                crate::win::shell_open(path)?;
                Value::Null
            }
            _ => return Err("지원하지 않는 녹화 요청입니다.".into()),
        };
        Ok(HostResponse::json(result))
    }

    // EOF 이후 준비가 끝난 세션의 녹화를 종료하고 보관을 마칩니다.
    pub fn close(&self, library: &VideoBackend) -> HostResult<()> {
        self.stop(library, true).map(|_| ())
    }

    // 첫 프레임에서만 실행 상태를 확정하고 준비 취소를 결과 상태로 알립니다.
    fn start(&self, rect: Rect, cancel: &Cancellation) -> HostResult<Value> {
        {
            let mut state = self
                .state
                .lock()
                .map_err(|_| "녹화 상태가 손상되었습니다.")?;
            if !matches!(state.phase, Phase::Idle) {
                return Err("다른 녹화가 진행 중입니다.".into());
            }
            state.phase = Phase::Preparing(cancel.clone());
            state.response = status(
                "preparing",
                "녹화를 준비하는 중입니다. Esc로 취소할 수 있습니다.",
            );
        }
        let mut session = self.prepare(rect, cancel);
        let mut state = self
            .state
            .lock()
            .map_err(|_| "녹화 상태가 손상되었습니다.")?;
        if cancel.is_cancelled() {
            drop(state);
            drop(session.take_active());
            state = self
                .state
                .lock()
                .map_err(|_| "녹화 상태가 손상되었습니다.")?;
            state.phase = Phase::Idle;
            state.response = status("idle", "녹화 준비가 취소되었습니다.");
        } else {
            match session {
                Attempt::Active(active) => {
                    state.phase = Phase::Running(Box::new(active));
                    state.response = status(
                        "running",
                        "녹화 중입니다. Esc를 누르면 종료하고 영상 목록에 보관합니다.",
                    );
                }
                Attempt::Error(error) => {
                    state.phase = Phase::Idle;
                    state.response = status("error", &format!("녹화 시작에 실패했습니다. {error}"));
                }
            }
        }
        self.finished.notify_all();
        Ok(state.response.clone())
    }

    // 제조사 순서와 품질을 유지해 녹화를 시작하고 모든 후보의 실패 단계를 보존합니다.
    fn prepare(&self, rect: Rect, cancel: &Cancellation) -> Attempt {
        let result = (|| -> HostResult<Active> {
            if !(1..=8192).contains(&rect.width) || !(1..=8192).contains(&rect.height) {
                return Err("녹화 영역 크기가 올바르지 않습니다.".into());
            }
            let settings = self.shared.read_settings()?;
            let fps = settings["recordingFrameRate"]
                .as_u64()
                .and_then(|value| u32::try_from(value).ok())
                .filter(|value| (1..=240).contains(value))
                .ok_or("녹화 프레임률이 올바르지 않습니다.")?;
            let quality = settings["recordingQualityProfile"].as_i64().unwrap_or(0) as i32;
            let include_audio = settings["includeSystemAudio"].as_bool().unwrap_or(false);
            let preference = self
                .shared
                .config_root
                .join("recording-encoder-preference.json");
            let mut supported = 0;
            native_result(
                unsafe { native::ezshot_record_encoders(&mut supported) },
                "녹화 인코더를 조회할 수 없습니다.",
            )?;
            let preferred = load_encoder(&preference).unwrap_or(-1);
            let excluded: Vec<i32> = (0..4)
                .filter(|&encoder| supported & (1u32 << encoder) == 0)
                .collect();
            let mut candidates = Candidates::default();
            let range = Range {
                data: excluded.as_ptr(),
                length: excluded.len(),
            };
            native_result(
                unsafe { policy::ezshot_recording_candidates(preferred, range, &mut candidates) },
                "녹화 인코더 순서를 계산할 수 없습니다.",
            )?;
            if candidates.count == 0 {
                return Err("사용 가능한 H.264 인코더가 없습니다.".into());
            }
            let directory = self.shared.workspace_root.join("Recordings");
            crate::win::ensure_directory(&directory)?;
            let mut failures = Vec::new();
            for &encoder in candidates.values.iter().take(candidates.count as usize) {
                cancel.check()?;
                let mut profile = Profile::default();
                native_result(
                    unsafe {
                        policy::ezshot_recording_profile(
                            rect.width,
                            rect.height,
                            fps as i32,
                            quality,
                            encoder,
                            0,
                            0,
                            &mut profile,
                        )
                    },
                    "녹화 품질 설정을 계산할 수 없습니다.",
                )?;
                let options = screen_options(rect, fps, profile);
                if let Ok(mut state) = self.state.lock() {
                    state.response = status(
                        "preparing",
                        &format!(
                            "{} 녹화 저장을 확인하는 중입니다.",
                            ENCODERS[encoder as usize]
                        ),
                    );
                }
                if let Err(error) = validate_encoder(&directory, options.encoding, cancel) {
                    cancel.check()?;
                    failures.push(format!("{} 저장 검사: {error}", ENCODERS[encoder as usize]));
                    continue;
                }
                match start_attempt(&directory, options, include_audio, cancel) {
                    Ok(active) => {
                        if let Err(error) = save_encoder(&preference, encoder, cancel) {
                            write_diagnostic(
                                &self.shared,
                                &format!("녹화 인코더 설정을 보존했습니다. {error}"),
                            );
                        }
                        return Ok(active);
                    }
                    Err((error, retry)) => {
                        if !retry {
                            return Err(error);
                        }
                        failures.push(format!("{} 녹화 시작: {error}", ENCODERS[encoder as usize]));
                    }
                }
            }
            Err(format!(
                "검사에서 통과한 녹화 인코더가 없습니다. {}",
                failures.join(" / ")
            ))
        })();
        match result {
            Ok(active) => Attempt::Active(active),
            Err(error) => {
                write_diagnostic(&self.shared, &error);
                Attempt::Error(error)
            }
        }
    }

    // 인코더가 먼저 끝난 경우 이미 생성한 결과를 같은 종료 경로에서 보관합니다.
    fn poll(&self, library: &VideoBackend) -> HostResult<Value> {
        let state = self
            .state
            .lock()
            .map_err(|_| "녹화 상태가 손상되었습니다.")?;
        if matches!(&state.phase, Phase::Running(active) if active.video.ended()) {
            drop(state);
            self.stop(library, false)
        } else {
            Ok(state.response.clone())
        }
    }

    // 준비 취소와 활성 녹화의 파일 확정을 순서대로 한 번만 처리합니다.
    fn stop(&self, library: &VideoBackend, closing: bool) -> HostResult<Value> {
        let mut state = self
            .state
            .lock()
            .map_err(|_| "녹화 상태가 손상되었습니다.")?;
        loop {
            match &state.phase {
                Phase::Idle => return Ok(state.response.clone()),
                Phase::Preparing(cancel) => {
                    cancel.cancel();
                    if !closing {
                        return Ok(state.response.clone());
                    }
                }
                Phase::Finishing => {
                    if !closing {
                        return Ok(state.response.clone());
                    }
                }
                Phase::Running(_) => break,
            }
            state = self
                .finished
                .wait(state)
                .map_err(|_| "녹화 상태가 손상되었습니다.")?;
        }
        let Phase::Running(mut active) = std::mem::replace(&mut state.phase, Phase::Finishing)
        else {
            unreachable!()
        };
        state.response = status("stopping", "녹화를 중지하는 중입니다.");
        drop(state);
        let result = match finish_attempt(&mut active, library) {
            Ok(result) => result,
            Err(error) => {
                write_diagnostic(&self.shared, &error);
                status(
                    "error",
                    &format!(
                        "녹화 등록을 완료하지 못했습니다. 생성 중이던 원본은 보존했습니다. {error}"
                    ),
                )
            }
        };
        let mut state = self
            .state
            .lock()
            .map_err(|_| "녹화 상태가 손상되었습니다.")?;
        state.phase = Phase::Idle;
        state.response = result;
        self.finished.notify_all();
        Ok(state.response.clone())
    }
}

enum Attempt {
    Active(Active),
    Error(String),
}
impl Attempt {
    // 요청이 취소된 경우 실제 열린 스트림만 회수할 수 있게 분리합니다.
    fn take_active(&mut self) -> Option<Active> {
        match std::mem::replace(self, Self::Error("녹화 준비가 취소되었습니다.".into()))
        {
            Self::Active(active) => Some(active),
            Self::Error(_) => None,
        }
    }
}

// 프런트에서 쓰는 녹화 상태와 문구의 기존 DTO를 구성합니다.
fn status(state: &str, message: &str) -> Value {
    json!({ "state": state, "message": message, "assetId": null })
}

// 기존 녹화 엔진의 짝수 먹임 크기와 선택한 품질 설정을 연결합니다.
fn screen_options(rect: Rect, fps: u32, profile: Profile) -> screen::Options {
    let width = rect.width as u32;
    let height = rect.height as u32;
    screen::Options {
        encoding: native::Settings {
            width: width.div_ceil(2) * 2,
            height: height.div_ceil(2) * 2,
            fps,
            bitrate: profile.bitrate as u32,
            maximum: profile.max_bitrate as u32,
            quality: profile.quality as u32,
            gop: profile.key_frames as u32,
            kind: profile.encoder as u32,
            mode: profile.rate_control as u32,
            reserved: 0,
        },
        left: rect.x,
        top: rect.y,
        width,
        height,
        cursor: 1,
        reserved: 0,
    }
}

// 출력을 확정한 첫 프레임에서만 대기 중인 앱에 시작 시각을 전합니다.
extern "C" fn video_ready(time: i64, frames: u64, _: i64, context: usize) -> i32 {
    if frames > 0 {
        let _ = unsafe { &*(context as *const Control) }
            .ready
            .try_send(time);
    }
    0
}

// 음성 입력 장치가 준비된 뒤 기존 100ns 시작 시각을 보존합니다.
extern "C" fn audio_ready(time: i64, context: usize) -> i32 {
    let _ = unsafe { &*(context as *const Control) }
        .ready
        .try_send(time);
    0
}

// 녹화 스트림에만 속한 명시 중지를 네이티브 루프에서 읽습니다.
extern "C" fn stop_requested(context: usize) -> i32 {
    i32::from(unsafe { &*(context as *const Control) }.stop.is_cancelled())
}

// 실제 영상·오디오 호출을 독립 스트림 소유자에게 넘깁니다.
fn launch<T: Send + 'static>(
    name: &str,
    work: impl FnOnce(usize) -> (i32, T) + Send + 'static,
) -> HostResult<Stream<T>> {
    let stop = Cancellation::new();
    let (sender, ready) = mpsc::sync_channel(1);
    let control = Control {
        stop: stop.clone(),
        ready: sender,
    };
    let worker = thread::Builder::new()
        .name(name.into())
        .spawn(move || work(std::ptr::from_ref(&control) as usize))
        .map_err(crate::paths::io_error)?;
    Ok(Stream {
        stop,
        worker: Some(worker),
        ready,
    })
}

// 선택적 시스템 소리를 먼저 열고 첫 영상 출력이 확인되면 세션 제어권을 반환합니다.
fn start_attempt(
    directory: &Path,
    options: screen::Options,
    include_audio: bool,
    cancel: &Cancellation,
) -> Result<Active, (String, bool)> {
    let id = Uuid::new_v4().simple().to_string();
    let path = directory.join(format!("{id}.capture.mkv"));
    let audio_path = directory.join(format!("{id}.system.wav"));
    let mut audio = None;
    let mut audio_start = 0;
    if include_audio {
        let wide = wide_path(&audio_path).map_err(|error| (error, false))?;
        let stream = launch("ezshot-record-audio", move |context| {
            let mut bytes = 0;
            let result = unsafe {
                ezshot_loopback_record(
                    wide.as_ptr(),
                    wide.len() - 1,
                    Some(audio_ready),
                    Some(stop_requested),
                    context,
                    &mut bytes,
                )
            };
            (result, bytes)
        })
        .map_err(|error| (error, false))?;
        audio_start = stream.await_ready(cancel).map_err(|error| (error, false))?;
        audio = Some(stream);
    }
    let wide = wide_path(&path).map_err(|error| (error, false))?;
    let mut video = launch("ezshot-record-screen", move |context| {
        let mut outcome = screen::Outcome::default();
        let result = unsafe {
            screen::ezshot_screen_record(
                options,
                wide.as_ptr(),
                wide.len() - 1,
                Some(video_ready),
                Some(stop_requested),
                context,
                &mut outcome,
            )
        };
        (result, outcome)
    })
    .map_err(|error| (error, false))?;
    if let Err(error) = video.await_ready(cancel) {
        video.stop.cancel();
        if let Some(audio) = audio.as_ref() {
            audio.stop.cancel();
        }
        let (code, outcome) = video.join().map_err(|error| (error, false))?;
        drop(audio.take());
        let retry = !cancel.is_cancelled() && outcome.frames == 0 && matches!(outcome.stage, 2 | 5);
        if retry {
            remove_owned(&path);
            remove_owned(&audio_path);
        }
        return Err((
            format!("{error} 코드 {code}, 단계 {}", outcome.stage),
            retry,
        ));
    }
    Ok(Active {
        video,
        audio,
        path,
        audio_path,
        audio_start,
        fps: options.encoding.fps,
    })
}

// 모든 스트림을 중지·확정하고 기존 관리 보관소에 검증된 녹화만 등록합니다.
fn finish_attempt(current: &mut Active, library: &VideoBackend) -> HostResult<Value> {
    current.video.stop.cancel();
    if let Some(audio) = current.audio.as_ref() {
        audio.stop.cancel();
    }
    let (code, outcome) = current.video.join()?;
    let audio = current.audio.as_mut().map(Stream::join).transpose()?;
    if outcome.frames == 0 || outcome.duration < MINIMUM_DURATION {
        if code != 0 && outcome.frames != 0 {
            return Err(format!("녹화 파일을 확정할 수 없습니다. 코드 {code}"));
        }
        remove_owned(&current.path);
        remove_owned(&current.audio_path);
        return Ok(status("idle", "녹화 시간이 너무 짧아 저장할 수 없습니다."));
    }
    let cancel = Cancellation::new();
    let mut media_info = MediaInfo::default();
    let path = wide_path(&current.path)?;
    let (stop, context) = cancel.native_parts();
    native_result(
        unsafe {
            media::ezshot_media_metadata(
                path.as_ptr(),
                path.len() - 1,
                stop,
                context,
                &mut media_info,
            )
        },
        "녹화 영상 정보를 읽을 수 없습니다.",
    )?;
    let has_audio = audio.is_some_and(|(code, bytes)| code == 0 && bytes > 0);
    if audio.is_some_and(|(code, _)| code != 0) {
        return Err("녹화 소리 파일을 확정할 수 없습니다.".into());
    }
    let audio_offset = if has_audio {
        current.audio_start.saturating_sub(outcome.started)
    } else {
        0
    };
    let response = library.handle("video.importRecording", &json!({
        "videoPath": current.path, "audioPath": has_audio.then_some(&current.audio_path), "audioOffsetTicks": audio_offset,
        "frameRate": current.fps, "durationTicks": media_info.duration, "width": media_info.width, "height": media_info.height,
        "name": crate::win::recording_name(),
    }), &cancel)?;
    let asset = response.data["assetId"]
        .as_str()
        .ok_or("녹화 저장 결과를 확인할 수 없습니다.")?;
    remove_owned(&current.path);
    remove_owned(&current.audio_path);
    let message = if code == 0 {
        "영상 목록에 보관했습니다. 영상 편집창에서 편집할 수 있습니다."
    } else {
        "녹화가 예상보다 일찍 종료되어 확보한 영상을 목록에 보관했습니다."
    };
    Ok(json!({ "state": "saved", "message": message, "assetId": asset }))
}

// 앱이 이 녹화나 검사를 위해 만든 임시 파일만 해제합니다.
fn remove_owned(path: &Path) {
    if crate::paths::reject_links(path).is_ok() {
        let _ = fs::remove_file(path);
    }
}

struct ProbeFile(PathBuf);
impl Drop for ProbeFile {
    // 인코더 검사 파일은 성공이나 취소 후에도 남기지 않습니다.
    fn drop(&mut self) {
        remove_owned(&self.0);
    }
}
struct ProbeWriter(*mut native::Writer);
impl Drop for ProbeWriter {
    // 준비 도중 오류가 나도 네이티브 인코더 핸들을 반환합니다.
    fn drop(&mut self) {
        unsafe {
            native::ezshot_record_close(self.0);
        }
    }
}
struct ProbeReader(*mut MediaReader);
impl Drop for ProbeReader {
    // 인코더 검증에 사용한 영상 읽기 핸들을 반환합니다.
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                media::ezshot_media_close(self.0);
            }
        }
    }
}

struct ProbeControl<'a> {
    request: &'a Cancellation,
    end: Instant,
}

// 검사 시간이 지났거나 요청이 취소되면 실제 네이티브 작업을 중단합니다.
extern "C" fn probe_cancel(context: usize) -> i32 {
    let control = unsafe { &*(context as *const ProbeControl<'_>) };
    i32::from(control.request.is_cancelled() || Instant::now() >= control.end)
}

// 합성 출력을 순차 디코딩하되 시각·프레임 수의 정밀 일치가 아닌 실제 읽기 성공으로 판단합니다.
fn validate_encoder(
    directory: &Path,
    settings: native::Settings,
    cancel: &Cancellation,
) -> HostResult<()> {
    let file = ProbeFile(directory.join(format!("native-{}.mkv", Uuid::new_v4().simple())));
    let path = wide_path(&file.0)?;
    let budget = ProbeControl {
        request: cancel,
        end: Instant::now() + Duration::from_secs(15),
    };
    let stop = Some(probe_cancel as extern "C" fn(usize) -> i32);
    let context = std::ptr::from_ref(&budget) as usize;
    let mut pixels = Vec::new();
    let bytes = settings.width as usize * settings.height as usize * 4;
    pixels
        .try_reserve_exact(bytes)
        .map_err(|_| "인코더 검사 메모리를 확보할 수 없습니다.")?;
    pixels.resize(bytes, 0u8);
    let mut writer = ProbeWriter(std::ptr::null_mut());
    native_result(
        unsafe {
            native::ezshot_record_open(
                settings,
                path.as_ptr(),
                path.len() - 1,
                stop,
                context,
                &mut writer.0,
            )
        },
        "녹화 인코더를 열 수 없습니다.",
    )?;
    let mut count = 0;
    for _ in 0..PROBE_FRAME_COUNT {
        native_result(
            unsafe {
                native::ezshot_record_write(
                    writer.0,
                    pixels.as_ptr(),
                    pixels.len(),
                    stop,
                    context,
                    &mut count,
                )
            },
            "검사 프레임을 저장할 수 없습니다.",
        )?;
    }
    native_result(
        unsafe { native::ezshot_record_finish(writer.0, stop, context, &mut count) },
        "인코더 검사 파일을 확정할 수 없습니다.",
    )?;
    drop(writer);
    if count == 0 {
        return Err("인코더 검사 영상에 기록된 프레임이 없습니다.".into());
    }
    let mut reader = ProbeReader(std::ptr::null_mut());
    let mut info = MediaInfo::default();
    native_result(
        unsafe {
            media::ezshot_media_open(
                path.as_ptr(),
                path.len() - 1,
                stop,
                context,
                &mut reader.0,
                &mut info,
            )
        },
        "인코더 검사 파일을 열 수 없습니다.",
    )?;
    if info.width != settings.width || info.height != settings.height {
        return Err("인코더 검사 출력의 크기가 다릅니다.".into());
    }
    validate_probe_frames(bytes as u64, || {
        let mut frame = FrameInfo::default();
        let code = unsafe {
            media::ezshot_media_read(
                reader.0,
                -1,
                pixels.as_mut_ptr(),
                pixels.len(),
                stop,
                context,
                &mut frame,
            )
        };
        match code {
            0 => Ok(Some(frame)),
            6 => Ok(None), // 네이티브 읽기 규약의 정상적인 스트림 종료입니다.
            code => {
                native_result(code, "인코더 검사 출력 프레임을 읽을 수 없습니다.").map(|_| None)
            }
        }
    })
}

// 정상 종료까지 한 장 이상 읽히면 통과시키고 빈 출력·실제 디코딩 오류·픽셀 손상만 거절합니다.
fn validate_probe_frames(
    bytes: u64,
    mut read: impl FnMut() -> HostResult<Option<FrameInfo>>,
) -> HostResult<()> {
    let mut decoded = false;
    while let Some(frame) = read()? {
        if frame.bytes != bytes {
            return Err("인코더 검사 출력의 픽셀 크기가 다릅니다.".into());
        }
        decoded = true;
    }
    if decoded {
        Ok(())
    } else {
        Err("인코더 검사 영상에서 읽을 수 있는 프레임이 없습니다.".into())
    }
}

// 네이티브 녹화·읽기의 실패 코드와 실제 실패 단계를 함께 돌려줍니다.
fn native_result(code: i32, text: &str) -> HostResult<()> {
    if code == 0 {
        Ok(())
    } else {
        Err(format!("{text} 코드 {code}"))
    }
}

// 이전에 성공한 인코더의 기존 이름을 지원되는 후보로 해석합니다.
fn load_encoder(path: &Path) -> Option<i32> {
    let value = read_settings_json(path)
        .ok()
        .flatten()
        .or_else(|| read_settings_json(&backup(path)).ok().flatten())?;
    if value["schema"].as_i64() != Some(1)
        || !value["savedAtUtc"]
            .as_str()
            .is_some_and(|text| text.ends_with('Z') || text.ends_with("+00:00"))
    {
        return None;
    }
    ENCODERS
        .iter()
        .position(|name| value["encoder"].as_str() == Some(*name))
        .map(|index| index as i32)
}

// 사용자별 성공 후보를 이전 JSON 형식과 백업 규칙으로 저장합니다.
fn save_encoder(path: &Path, encoder: i32, cancel: &Cancellation) -> HostResult<()> {
    let primary = read_settings_json(path)?;
    read_settings_json(&backup(path))?;
    let value = json!({ "schema": 1, "encoder": ENCODERS[encoder as usize], "savedAtUtc": crate::win::utc_now() });
    store_json(path, &value, if primary.is_some() { 3 } else { 1 }, cancel)
}

// 녹화에 직접 영향을 준 실패만 기존 작업 폴더의 진단에 남깁니다.
fn write_diagnostic(shared: &Shared, message: &str) {
    let _ = store_json(
        &shared.workspace_root.join("recording-diagnostics.json"),
        &json!({ "recordedAtUtc": crate::win::utc_now(), "message": message }),
        1,
        &Cancellation::new(),
    );
}

#[cfg(test)]
mod recording_probe_tests {
    use super::*;

    // 표시 시각 차이와 적은 프레임 수는 허용하고 실제로 읽히지 않는 출력은 실패시킵니다.
    #[test]
    fn recording_probe_accepts_readable_output() {
        let first = FrameInfo {
            timestamp: 10_000,
            duration: 160_000,
            bytes: 4,
        };
        let later = FrameInfo {
            timestamp: 4_830_000,
            duration: 0,
            bytes: 4,
        };
        for values in [vec![first], vec![first, later], vec![first, first, later]] {
            let mut frames = values.into_iter();
            assert!(validate_probe_frames(4, || Ok(frames.next())).is_ok());
        }
        assert!(validate_probe_frames(4, || Ok(None)).is_err());
        assert!(validate_probe_frames(4, || Err("디코딩 오류".into())).is_err());
        let mut damaged = vec![FrameInfo { bytes: 0, ..first }].into_iter();
        assert!(validate_probe_frames(4, || Ok(damaged.next())).is_err());
        let mut partial =
            vec![Ok(Some(first)), Err("마지막 프레임 디코딩 오류".into())].into_iter();
        assert!(validate_probe_frames(4, || partial.next().unwrap_or(Ok(None))).is_err());
    }

    // 60 FPS의 컨테이너 시각과 순차 디코딩 시각을 실제 인코더 출력으로 비교합니다.
    #[test]
    #[ignore = "Windows 인코더를 사용하는 명시적 통합 검사"]
    fn recording_probe_packet_timestamps() {
        use ezshot_native::container::matroska::MatroskaReader;
        use std::sync::atomic::AtomicBool;
        let directory = PathBuf::from(
            std::env::var_os("EZSHOT_RECORDING_TEST_DIR").expect("검사 전용 경로 필요"),
        );
        fs::create_dir_all(&directory).unwrap();
        let mut supported = 0;
        assert_eq!(unsafe { native::ezshot_record_encoders(&mut supported) }, 0);
        for kind in [1, 0] {
            if supported & (1 << kind) == 0 {
                continue;
            }
            let file =
                ProbeFile(directory.join(format!("timestamp-{}.mkv", Uuid::new_v4().simple())));
            let path = wide_path(&file.0).unwrap();
            let mut profile = Profile::default();
            assert_eq!(
                unsafe {
                    policy::ezshot_recording_profile(160, 96, 60, 0, kind, 0, 0, &mut profile)
                },
                0
            );
            let settings = screen_options(
                Rect {
                    x: 0,
                    y: 0,
                    width: 160,
                    height: 96,
                },
                60,
                profile,
            )
            .encoding;
            let mut pixels = vec![0; 160 * 96 * 4];
            let mut writer = ProbeWriter(std::ptr::null_mut());
            assert_eq!(
                unsafe {
                    native::ezshot_record_open(
                        settings,
                        path.as_ptr(),
                        path.len() - 1,
                        None,
                        0,
                        &mut writer.0,
                    )
                },
                0
            );
            let mut count = 0;
            for _ in 0..30 {
                assert_eq!(
                    unsafe {
                        native::ezshot_record_write(
                            writer.0,
                            pixels.as_ptr(),
                            pixels.len(),
                            None,
                            0,
                            &mut count,
                        )
                    },
                    0
                );
            }
            assert_eq!(
                unsafe { native::ezshot_record_finish(writer.0, None, 0, &mut count) },
                0
            );
            assert_eq!(count, 30);
            drop(writer);
            let cancel = AtomicBool::new(false);
            let mut packets = MatroskaReader::open(&file.0, &cancel).unwrap();
            let mut bytes = Vec::new();
            let mut packet_times = Vec::new();
            while let Some(packet) = packets.read_packet(&mut bytes, &cancel).unwrap() {
                packet_times.push(packet.presentation_ticks);
            }
            assert_eq!(packet_times.len(), 30);
            packet_times.sort_unstable();
            assert_eq!(packet_times[0], 0);
            let mut reader = ProbeReader(std::ptr::null_mut());
            let mut info = MediaInfo::default();
            assert_eq!(
                unsafe {
                    media::ezshot_media_open(
                        path.as_ptr(),
                        path.len() - 1,
                        None,
                        0,
                        &mut reader.0,
                        &mut info,
                    )
                },
                0
            );
            let mut decoded = Vec::new();
            for index in 0..30 {
                let mut frame = FrameInfo::default();
                assert_eq!(
                    unsafe {
                        media::ezshot_media_read(
                            reader.0,
                            -1,
                            pixels.as_mut_ptr(),
                            pixels.len(),
                            None,
                            0,
                            &mut frame,
                        )
                    },
                    0
                );
                decoded.push((frame.timestamp, frame.duration));
                assert!((frame.timestamp - index * TICKS_PER_SECOND / 60).abs() <= 10_000);
            }
            let mut frame = FrameInfo::default();
            assert_eq!(
                unsafe {
                    media::ezshot_media_read(
                        reader.0,
                        -1,
                        pixels.as_mut_ptr(),
                        pixels.len(),
                        None,
                        0,
                        &mut frame,
                    )
                },
                6
            );
            let seek_code = unsafe {
                media::ezshot_media_read(
                    reader.0,
                    29 * TICKS_PER_SECOND / 60,
                    pixels.as_mut_ptr(),
                    pixels.len(),
                    None,
                    0,
                    &mut frame,
                )
            };
            assert!(
                seek_code == 6
                    || (seek_code == 0
                        && frame.timestamp.abs_diff(29 * TICKS_PER_SECOND / 60) <= 10_000)
            );
        }
    }

    // 실제 화면 대신 합성 프레임으로 현재 PC의 하드웨어·소프트웨어 녹화 준비를 검사합니다.
    #[test]
    #[ignore = "Windows 인코더를 사용하는 명시적 통합 검사"]
    fn recording_probe_roundtrip() {
        let directory = PathBuf::from(
            std::env::var_os("EZSHOT_RECORDING_TEST_DIR").expect("검사 전용 경로 필요"),
        );
        fs::create_dir_all(&directory).unwrap();
        let mut supported = 0;
        assert_eq!(unsafe { native::ezshot_record_encoders(&mut supported) }, 0);
        let width = std::env::var("EZSHOT_RECORDING_TEST_WIDTH")
            .ok()
            .map(|v| v.parse().unwrap())
            .unwrap_or(160);
        let height = std::env::var("EZSHOT_RECORDING_TEST_HEIGHT")
            .ok()
            .map(|v| v.parse().unwrap())
            .unwrap_or(96);
        let rates = std::env::var("EZSHOT_RECORDING_TEST_FPS")
            .ok()
            .map(|value| vec![value.parse().unwrap()])
            .unwrap_or(vec![15, 24, 30, 60]);
        let mut failures = Vec::new();
        let mut checked = 0;
        for kind in [1, 0] {
            if supported & (1 << kind) == 0 {
                continue;
            }
            for &fps in &rates {
                let mut profile = Profile::default();
                assert_eq!(
                    unsafe {
                        policy::ezshot_recording_profile(
                            width,
                            height,
                            fps,
                            0,
                            kind,
                            0,
                            0,
                            &mut profile,
                        )
                    },
                    0
                );
                let settings = screen_options(
                    Rect {
                        x: 0,
                        y: 0,
                        width,
                        height,
                    },
                    fps as u32,
                    profile,
                )
                .encoding;
                let result = validate_encoder(&directory, settings, &Cancellation::new());
                if let Err(error) = result {
                    failures.push((kind, fps, error));
                }
                checked += 1;
            }
        }
        assert!(checked > 0, "사용 가능한 인코더 없음");
        assert!(failures.is_empty(), "인코더 검사 실패: {failures:?}");
    }
}
