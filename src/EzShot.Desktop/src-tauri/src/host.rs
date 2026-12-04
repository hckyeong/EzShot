use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::HashMap,
    io::{self, BufReader, Read, Write},
    os::windows::process::CommandExt,
    process::{Child, ChildStdin, Command, Stdio},
    sync::{
        Arc, Mutex,
        atomic::{AtomicU64, Ordering},
    },
    thread,
    time::{Duration, Instant},
};
use tokio::sync::oneshot;

const HEADER_MAX: usize = 4 * 1024 * 1024;
const BINARY_MAX: usize = 128 * 1024 * 1024;
const REQUEST_MAX: usize = 32;
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

pub type Result<T> = std::result::Result<T, String>;
type Pending = Arc<Mutex<PendingState>>;

#[derive(Default)]
struct PendingState {
    requests: HashMap<u64, Waiting>,
    failure: Option<String>,
}

#[derive(Default)]
pub struct Host(Mutex<Option<Arc<Connection>>>);

struct Connection {
    input: Mutex<Option<ChildStdin>>,
    child: Mutex<Child>,
    pending: Pending,
    next: AtomicU64,
}

struct Waiting {
    window: String,
    reply: oneshot::Sender<Result<Response>>,
}

#[derive(Serialize)]
struct Request<'a> {
    id: u64,
    method: &'a str,
    args: &'a Value,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Reply {
    id: u64,
    data: Value,
    binary_length: usize,
    error: Option<String>,
}

pub type PendingResponse = oneshot::Receiver<Result<Response>>;

pub struct Response {
    pub data: Value,
    pub binary: Vec<u8>,
}

impl Host {
    // 첫 요청에서 고정된 호스트 실행 파일을 시작하고 같은 연결을 공유합니다.
    fn connection(&self) -> Result<Arc<Connection>> {
        let mut connection = self.0.lock().map_err(|_| "호스트 상태가 손상되었습니다.")?;
        if let Some(active) = connection.as_ref() {
            return Ok(Arc::clone(active));
        }
        let active = Arc::new(Connection::start()?);
        *connection = Some(Arc::clone(&active));
        Ok(active)
    }

    // 웹뷰의 보낸 요청만 해당 응답 채널로 돌려받습니다.
    pub async fn call(&self, window: &str, method: &str, args: Value) -> Result<Response> {
        self.begin(window, method, args)?.await
            .map_err(|_| "EzShot 엔진 응답이 끊겼습니다.")?
    }

    // 제어 상태 잠금 안에서 요청 전송까지만 완료하고 응답 대기는 잠금 밖으로 분리합니다.
    pub fn begin(&self, window: &str, method: &str, args: Value) -> Result<PendingResponse> {
        self.connection()?.begin(window, method, args)
    }

    // 창 종료 시 그 창의 진행 중 요청에만 취소 신호를 보냅니다.
    pub fn cancel_window(&self, window: &str) {
        if let Ok(state) = self.0.lock() {
            if let Some(connection) = state.as_ref() {
                connection.cancel_window(window);
            }
        }
    }

    // 앱 종료 시 입력을 닫고 이 앱이 시작한 호스트만 정리합니다.
    pub fn shutdown(&self) {
        if let Ok(mut state) = self.0.lock() {
            if let Some(connection) = state.take() {
                connection.shutdown();
            }
        }
    }
}

impl Connection {
    // 배포 디렉터리의 고정된 자식 프로세스를 파이프로만 실행합니다.
    fn start() -> Result<Self> {
        let executable = std::env::current_exe().map_err(io_error)?;
        let root = executable.parent().ok_or("앱 폴더를 찾을 수 없습니다.")?;
        let host = root.join("host").join("EzShot.DesktopHost.exe");
        if !host.is_file() {
            return Err("EzShot 엔진 실행 파일을 찾을 수 없습니다.".into());
        }
        let mut child = Command::new(host)
            .arg("--app-dir")
            .arg(root)
            .arg("--owner-pid")
            .arg(std::process::id().to_string())
            .current_dir(root)
            .creation_flags(CREATE_NO_WINDOW)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::inherit())
            .spawn()
            .map_err(io_error)?;
        let input = child
            .stdin
            .take()
            .ok_or("호스트 입력 파이프를 만들 수 없습니다.")?;
        let output = child
            .stdout
            .take()
            .ok_or("호스트 출력 파이프를 만들 수 없습니다.")?;
        let pending = Arc::new(Mutex::new(PendingState::default()));
        let reader = Arc::clone(&pending);
        let started = thread::Builder::new()
            .name("ezshot-host-response".into())
            .spawn(move || {
                let result = read_responses(BufReader::new(output), &reader);
                let failure = result
                    .err()
                    .unwrap_or_else(|| "EzShot 엔진이 종료되었습니다.".into());
                if let Ok(mut waiting) = reader.lock() {
                    waiting.failure = Some(failure.clone());
                    for (_, item) in waiting.requests.drain() {
                        let _ = item.reply.send(Err(failure.clone()));
                    }
                }
            });
        if let Err(error) = started {
            let _ = child.kill();
            let _ = child.wait();
            return Err(io_error(error));
        }
        Ok(Self {
            input: Mutex::new(Some(input)),
            child: Mutex::new(child),
            pending,
            next: AtomicU64::new(1),
        })
    }

    // 일반 요청에는 제어 여유를 남기고 실패한 쓰기의 대기자를 제거합니다.
    fn begin(&self, window: &str, method: &str, args: Value) -> Result<PendingResponse> {
        let id = self.next.fetch_add(1, Ordering::Relaxed);
        if id == 0 {
            return Err("요청 식별자 범위를 초과했습니다.".into());
        }
        let (send, receive) = oneshot::channel();
        {
            let mut pending = self
                .pending
                .lock()
                .map_err(|_| "호스트 요청 상태가 손상되었습니다.")?;
            if let Some(failure) = pending.failure.as_ref() {
                return Err(failure.clone());
            }
            if pending.requests.len() >= request_limit(method) {
                return Err("동시에 처리하는 작업이 너무 많습니다.".into());
            }
            pending.requests.insert(
                id,
                Waiting {
                    window: window.into(),
                    reply: send,
                },
            );
        }
        if let Err(error) = self.write(&Request {
            id,
            method,
            args: &args,
        }) {
            if let Ok(mut pending) = self.pending.lock() {
                pending.requests.remove(&id);
            }
            return Err(error);
        }
        Ok(receive)
    }

    // 표준 입력에 JSON 요청과 검증된 네 바이트 길이를 한 프레임으로 씁니다.
    fn write(&self, request: &Request<'_>) -> Result<()> {
        let data =
            serde_json::to_vec(request).map_err(|_| "호스트 요청을 직렬화할 수 없습니다.")?;
        if data.len() > HEADER_MAX {
            return Err("호스트 요청이 허용 크기를 초과했습니다.".into());
        }
        let mut input = self
            .input
            .lock()
            .map_err(|_| "호스트 입력 상태가 손상되었습니다.")?;
        let input = input.as_mut().ok_or("EzShot 엔진과의 연결이 닫혔습니다.")?;
        input
            .write_all(&(data.len() as u32).to_le_bytes())
            .and_then(|()| input.write_all(&data))
            .and_then(|()| input.flush())
            .map_err(io_error)
    }

    // 닫히는 창에서 진행 중인 렌더와 저장 요청을 취소합니다.
    fn cancel_window(&self, window: &str) {
        let ids = self
            .pending
            .lock()
            .map(|pending| {
                pending
                    .requests
                    .iter()
                    .filter_map(|(id, item)| (item.window == window).then_some(*id))
                    .collect::<Vec<_>>()
            })
            .unwrap_or_default();
        for id in ids {
            let _ = self.write(&Request {
                id,
                method: "__cancel",
                args: &Value::Null,
            });
        }
    }

    // 파이프 EOF로 정상 종료를 요청하고 멈춘 자체 자식만 회수합니다.
    fn shutdown(&self) {
        if let Ok(mut input) = self.input.lock() {
            input.take();
        }
        if let Ok(mut child) = self.child.lock() {
            let deadline = Instant::now() + Duration::from_secs(8);
            while Instant::now() < deadline {
                match child.try_wait() {
                    Ok(Some(_)) => return,
                    Ok(None) => thread::sleep(Duration::from_millis(25)),
                    Err(_) => break,
                }
            }
            let _ = child.kill();
            let _ = child.wait();
        }
    }
}

// 검증된 응답 헤더와 이어지는 바이너리 데이터만 해당 대기자에게 전달합니다.
fn read_responses(mut output: impl Read, pending: &Pending) -> Result<()> {
    loop {
        let mut prefix = [0; 4];
        if output.read(&mut prefix[..1]).map_err(io_error)? == 0 {
            return Ok(());
        }
        output.read_exact(&mut prefix[1..]).map_err(io_error)?;
        let size = u32::from_le_bytes(prefix) as usize;
        if !(1..=HEADER_MAX).contains(&size) {
            return Err("EzShot 엔진 응답 헤더 길이가 올바르지 않습니다.".into());
        }
        let mut header = vec![0; size];
        output.read_exact(&mut header).map_err(io_error)?;
        let reply: Reply = serde_json::from_slice(&header)
            .map_err(|_| "EzShot 엔진 응답을 해석할 수 없습니다.")?;
        if reply.binary_length > BINARY_MAX || (reply.error.is_some() && reply.binary_length != 0) {
            return Err("EzShot 엔진 바이너리 응답 길이가 올바르지 않습니다.".into());
        }
        let mut binary = Vec::new();
        binary
            .try_reserve_exact(reply.binary_length)
            .map_err(|_| "바이너리 응답을 담을 메모리가 부족합니다.")?;
        binary.resize(reply.binary_length, 0);
        output.read_exact(&mut binary).map_err(io_error)?;
        let waiting = pending
            .lock()
            .map_err(|_| "호스트 요청 상태가 손상되었습니다.")?
            .requests
            .remove(&reply.id);
        if let Some(item) = waiting {
            let result = match reply.error {
                Some(message) => Err(message),
                None => Ok(Response {
                    data: reply.data,
                    binary,
                }),
            };
            let _ = item.reply.send(result);
        }
    }
}

// 운영체제 파일·파이프 실패를 사용자 오류로 연결합니다.
fn io_error(error: io::Error) -> String {
    format!("EzShot 엔진 연결에 실패했습니다. {error}")
}

// 미리보기 요청이 많아도 중지·취소용 두 자리는 남겨 둡니다.
fn request_limit(method: &str) -> usize {
    if matches!(method, "recording.stop" | "recording.status" | "capture.cancel") { REQUEST_MAX } else { REQUEST_MAX - 2 }
}
