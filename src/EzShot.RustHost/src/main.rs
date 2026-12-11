mod image;
mod paths;
mod platform;
mod protocol;
mod recording;
mod scroll;
mod scroll_motion;
mod scroll_target;
mod session;
mod shared;
mod shell_flyout;
mod video;
mod win;

use crate::{
    image::ImageBackend,
    platform::Platform,
    protocol::{Cancellation, HostResponse, HostResult},
    recording::Recording,
    shared::Shared,
    video::VideoBackend,
};
use serde_json::{Value, json};
use std::{
    ffi::OsStr,
    io,
    path::PathBuf,
    process::ExitCode,
    sync::{Arc, OnceLock},
};
use windows::Win32::UI::HiDpi::{
    DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2, SetProcessDpiAwarenessContext,
};

struct Backend {
    shared: Arc<Shared>,
    image: ImageBackend,
    video: VideoBackend,
    platform: Platform,
    recording: Recording,
}

impl Backend {
    // 기존 자동 시작 명령을 갱신하고 설정·부팅 상태와 편집기를 초기화합니다.
    fn new(directory: PathBuf, owner: u32) -> HostResult<Self> {
        let frontend = win::frontend_path(&directory, owner);
        if let Err(error) = win::upgrade_startup(&frontend) {
            eprintln!("EzShot 자동 시작 등록을 갱신할 수 없습니다. {error}");
        }
        let shared = Arc::new(Shared::new(directory, frontend)?);
        let video = VideoBackend::new(shared.clone());
        session::initialize(&shared, || video.clear_windows_session())?;
        let image = ImageBackend::new(shared.clone());
        let platform = Platform::new(shared.clone(), owner);
        let recording = Recording::new(shared.clone());
        Ok(Self {
            shared,
            image,
            video,
            platform,
            recording,
        })
    }

    // 기존 화면의 명령 접두사를 담당 엔진에 전달합니다.
    fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        cancel.check()?;
        if method.starts_with("image.") {
            self.image.handle(method, args, cancel)
        } else if method == "video.importRecording" {
            Err("녹화 등록은 호스트 내부에서만 호출할 수 있습니다.".into())
        } else if method.starts_with("video.") {
            self.video.handle(method, args, cancel)
        } else if method.starts_with("capture.") || method.starts_with("platform.") {
            self.platform.handle(method, args, cancel)
        } else if method.starts_with("recording.") {
            self.recording
                .handle(method, args, cancel, &self.platform, &self.video)
        } else if method.starts_with("settings.") || method.starts_with("window.") {
            self.shared.handle(method, args, cancel)
        } else {
            Err("지원하지 않는 앱 요청입니다.".into())
        }
    }

    // EOF에서 녹화를 먼저 확정하고 편집기 두 곳의 자원을 모두 반환합니다.
    fn close(&self) -> HostResult<()> {
        let recording = self.recording.close(&self.video);
        let image = self.image.close();
        let video = self.video.close();
        recording.and(image).and(video)
    }
}

// 기존 Tauri가 넘기는 고정 실행 인수에서 호스트 위치와 UI 소유 PID를 읽습니다.
fn launch_args() -> Option<(PathBuf, u32)> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let (directory, owner) = match args.as_slice() {
        [flag, directory] if flag == OsStr::new("--app-dir") => (directory, std::process::id()),
        [flag, directory, owner_flag, value]
            if flag == OsStr::new("--app-dir") && owner_flag == OsStr::new("--owner-pid") =>
        {
            let owner = value
                .to_str()?
                .parse::<u32>()
                .ok()
                .filter(|&pid| pid != 0)?;
            (directory, owner)
        }
        _ => return None,
    };
    let directory = PathBuf::from(directory);
    directory.is_absolute().then_some((directory, owner))
}

// 입력을 읽는 동안 데이터 프레임만 stdout에 기록하고 종료하면 소유한 작업을 회수합니다.
fn run(directory: PathBuf, owner: u32) -> HostResult<()> {
    let _ = unsafe { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) };
    let backend = OnceLock::<HostResult<Backend>>::new();
    let result = protocol::serve(
        io::BufReader::new(io::stdin().lock()),
        io::BufWriter::new(io::stdout()),
        |method, args, cancel| {
            if method == "host.ping" {
                return Ok(HostResponse::json(
                    json!({ "protocol": 1, "product": "EzShot" }),
                ));
            }
            let engine = backend
                .get_or_init(|| Backend::new(directory.clone(), owner))
                .as_ref()
                .map_err(Clone::clone)?;
            engine.handle(method, args, cancel)
        },
    );
    let cleanup = match backend.into_inner() {
        Some(Ok(engine)) => engine.close(),
        _ => Ok(()),
    };
    result.and(cleanup)
}

// CLI 인수와 프로토콜 실패의 종료 코드를 기존 호스트와 맞춥니다.
fn main() -> ExitCode {
    let Some((directory, owner)) = launch_args() else {
        eprintln!("EzShot 호스트의 실행 폴더가 올바르지 않습니다.");
        return ExitCode::from(2);
    };
    match run(directory, owner) {
        Ok(()) => ExitCode::SUCCESS,
        Err(error) => {
            eprintln!("EzShot 호스트 오류: {error}");
            ExitCode::FAILURE
        }
    }
}
