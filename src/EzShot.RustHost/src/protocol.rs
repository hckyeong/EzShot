use ezshot_native::Cancel;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::HashMap,
    io::{self, Read, Write},
    panic::{AssertUnwindSafe, catch_unwind},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    thread,
};

pub const HEADER_MAX: usize = 4 * 1024 * 1024;
pub const BINARY_MAX: usize = 128 * 1024 * 1024;
const ACTIVE_MAX: usize = 32;

pub type HostResult<T> = Result<T, String>;

pub struct HostResponse {
    pub data: Value,
    pub binary: Option<Vec<u8>>,
}

impl HostResponse {
    // 제어 작업의 JSON 응답을 반환합니다.
    pub fn json(data: Value) -> Self {
        Self { data, binary: None }
    }

    // 프레임·오디오 바이트를 JSON과 분리해 반환합니다.
    pub fn bytes(bytes: Vec<u8>) -> Self {
        Self {
            data: Value::Null,
            binary: Some(bytes),
        }
    }

    // 상태 변경 명령에서 필요한 응답만 확인합니다.
    pub fn empty() -> Self {
        Self::json(Value::Null)
    }
}

#[derive(Clone, Default)]
pub struct Cancellation(Arc<AtomicBool>);

impl Cancellation {
    // 독립 요청의 취소 상태를 만듭니다.
    pub fn new() -> Self {
        Self::default()
    }

    // 모든 요청 소유자가 취소를 확인할 수 있게 표시합니다.
    pub fn cancel(&self) {
        self.0.store(true, Ordering::Release);
    }

    // 네이티브 호출과 파일 반복 작업의 중단 여부를 읽습니다.
    pub fn is_cancelled(&self) -> bool {
        self.0.load(Ordering::Acquire)
    }

    // 취소 오류를 기존 웹뷰 메시지의 형태로 돌려줍니다.
    pub fn check(&self) -> HostResult<()> {
        if self.is_cancelled() {
            Err("작업이 취소되었습니다.".into())
        } else {
            Ok(())
        }
    }

    // 토큰을 빌린 네이티브 동기 호출 동안에만 유효한 콜백을 제공합니다.
    pub fn native_parts(&self) -> (Cancel, usize) {
        (Some(native_cancel), Arc::as_ptr(&self.0) as usize)
    }
}

// 동기 네이티브 호출에 전달된 기존 취소 토큰 하나만 읽습니다.
extern "C" fn native_cancel(context: usize) -> i32 {
    if context == 0 {
        return 0;
    }
    i32::from(unsafe { &*(context as *const AtomicBool) }.load(Ordering::Acquire))
}

#[derive(Deserialize)]
struct Request {
    id: u64,
    method: String,
    #[serde(default)]
    args: Value,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Header<'a> {
    id: u64,
    data: &'a Value,
    binary_length: usize,
    error: Option<&'a str>,
}

// 지나치게 긴 오류를 잘라내되 UTF-8 코드점의 경계를 유지합니다.
fn limit_error(error: &str) -> &str {
    let prefix = error
        .char_indices()
        .nth(1024)
        .map_or(error.len(), |(index, _)| index);
    &error[..prefix]
}

// 멈춰야 하는 입출력 실패를 기존 한국어 호스트 오류로 바꿉니다.
fn io_error(error: io::Error) -> String {
    format!("호스트 입출력에 실패했습니다. {error}")
}

// 입력의 첫 바이트 뒤에는 프레임을 끝까지 받고 길이를 할당 전에 검증합니다.
fn read_request(input: &mut impl Read) -> HostResult<Option<Request>> {
    let mut prefix = [0; 4];
    if input.read(&mut prefix[..1]).map_err(io_error)? == 0 {
        return Ok(None);
    }
    input.read_exact(&mut prefix[1..]).map_err(io_error)?;
    let length = u32::from_le_bytes(prefix) as usize;
    if !(1..=HEADER_MAX).contains(&length) {
        return Err("요청 길이가 허용 범위를 벗어났습니다.".into());
    }
    let mut bytes = vec![0; length];
    input.read_exact(&mut bytes).map_err(io_error)?;
    let request: Request =
        serde_json::from_slice(&bytes).map_err(|_| "요청을 해석할 수 없습니다.")?;
    if request.id == 0 || request.method.is_empty() || request.method.len() > 96 {
        return Err("요청 식별자 또는 명령 이름이 올바르지 않습니다.".into());
    }
    Ok(Some(request))
}

// 오류와 응답의 정확한 바이트 길이를 한 출력 잠금으로 직렬화합니다.
fn write_response(
    output: &Mutex<impl Write>,
    id: u64,
    result: HostResult<HostResponse>,
) -> HostResult<()> {
    let mut result = result;
    if result.as_ref().is_ok_and(|response| {
        response
            .binary
            .as_ref()
            .is_some_and(|bytes| bytes.len() > BINARY_MAX)
    }) {
        result = Err("결과 바이트가 허용 범위를 초과했습니다.".into());
    }
    let (data, binary, error) = match &result {
        Ok(response) => (
            &response.data,
            response.binary.as_deref().unwrap_or(&[]),
            None,
        ),
        Err(error) => (&Value::Null, &[][..], Some(limit_error(error))),
    };
    let mut json = serde_json::to_vec(&Header {
        id,
        data,
        binary_length: binary.len(),
        error,
    })
    .map_err(|_| "호스트 응답을 기록할 수 없습니다.")?;
    let binary = if json.len() > HEADER_MAX {
        json = serde_json::to_vec(&Header {
            id,
            data: &Value::Null,
            binary_length: 0,
            error: Some("응답 헤더가 허용 범위를 초과했습니다."),
        })
        .map_err(|_| "호스트 오류 응답을 기록할 수 없습니다.")?;
        &[][..]
    } else {
        binary
    };
    let mut writer = output
        .lock()
        .map_err(|_| "호스트 출력 상태가 손상되었습니다.")?;
    writer
        .write_all(&(json.len() as u32).to_le_bytes())
        .and_then(|()| writer.write_all(&json))
        .and_then(|()| writer.write_all(binary))
        .and_then(|()| writer.flush())
        .map_err(io_error)
}

type Job = (Request, Cancellation);

// 종료와 취소에 필요한 짧은 제어 작업은 일반 프레임 요청과 별도로 처리합니다.
fn is_control(method: &str) -> bool {
    matches!(
        method,
        "capture.cancel" | "recording.stop" | "recording.status"
    )
}

// 재사용 작업자가 큐에서 요청을 가져오고 프레임별 오류를 다른 요청과 분리합니다.
fn work<W: Write>(
    requests: &Mutex<std::sync::mpsc::Receiver<Job>>,
    active: &Mutex<HashMap<u64, (String, Cancellation)>>,
    output: &Mutex<W>,
    handler: &(impl Fn(&str, &Value, &Cancellation) -> HostResult<HostResponse> + Sync),
) {
    loop {
        let job = requests
            .lock()
            .ok()
            .and_then(|receiver| receiver.recv().ok());
        let Some((request, token)) = job else { return };
        let result = catch_unwind(AssertUnwindSafe(|| {
            token.check()?;
            handler(&request.method, &request.args, &token)
        }))
        .unwrap_or_else(|_| Err("EzShot 엔진에서 처리 오류가 발생했습니다.".into()));
        let _ = write_response(output, request.id, result);
        if let Ok(mut pending) = active.lock() {
            pending.remove(&request.id);
        }
    }
}

// 입력에서 녹화 중지의 선행 시작을 취소하고 EOF에서는 모든 작업자를 회수합니다.
pub fn serve<W: Write + Send>(
    mut input: impl Read,
    output: W,
    handler: impl Fn(&str, &Value, &Cancellation) -> HostResult<HostResponse> + Sync,
) -> HostResult<()> {
    let output = Mutex::new(output);
    let active = Mutex::new(HashMap::<u64, (String, Cancellation)>::new());
    let (general_sender, general_receiver) = std::sync::mpsc::channel();
    let (control_sender, control_receiver) = std::sync::mpsc::channel();
    let general_receiver = Mutex::new(general_receiver);
    let control_receiver = Mutex::new(control_receiver);
    thread::scope(|scope| {
        let pump = (|| -> HostResult<()> {
            for slot in 0..8 {
                let receiver = if slot < 6 {
                    &general_receiver
                } else {
                    &control_receiver
                };
                let (active, output, handler) = (&active, &output, &handler);
                thread::Builder::new()
                    .name(format!("ezshot-request-{slot}"))
                    .spawn_scoped(scope, move || work(receiver, active, output, handler))
                    .map_err(io_error)?;
            }
            while let Some(request) = read_request(&mut input)? {
                let mut pending = active
                    .lock()
                    .map_err(|_| "호스트 요청 상태가 손상되었습니다.")?;
                if request.method == "__cancel" {
                    if let Some(job) = pending.get(&request.id) {
                        job.1.cancel();
                    }
                    continue;
                }
                if pending.contains_key(&request.id) {
                    return Err("동일한 요청 식별자가 이미 처리 중입니다.".into());
                }
                let control = is_control(&request.method);
                if pending.len() >= if control { ACTIVE_MAX } else { ACTIVE_MAX - 2 } {
                    drop(pending);
                    write_response(
                        &output,
                        request.id,
                        Err("동시에 처리하는 작업이 너무 많습니다.".into()),
                    )?;
                    continue;
                }
                // 중지가 먼저 처리돼도 앞서 대기 중인 녹화 시작은 나중에 실행하지 않습니다.
                if request.method == "recording.stop" {
                    for (method, token) in pending.values() {
                        if method == "recording.start" { token.cancel(); }
                    }
                }
                let token = Cancellation::new();
                pending.insert(request.id, (request.method.clone(), token.clone()));
                drop(pending);
                let queue = if control {
                    &control_sender
                } else {
                    &general_sender
                };
                queue
                    .send((request, token))
                    .map_err(|_| "호스트 작업자가 종료되었습니다.")?;
            }
            Ok(())
        })();
        if let Ok(pending) = active.lock() {
            for (_, token) in pending.values() {
                token.cancel();
            }
        }
        drop(general_sender);
        drop(control_sender);
        pump
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 길이 상한과 앞선 헤더가 실제 바이너리 바이트와 일치하는지 확인합니다.
    #[test]
    fn binary_frame_keeps_control_and_bytes_separate() {
        let output = Mutex::new(Vec::new());
        write_response(&output, 7, Ok(HostResponse::bytes(vec![2, 4, 6]))).unwrap();
        let bytes = output.into_inner().unwrap();
        let header_length = u32::from_le_bytes(bytes[..4].try_into().unwrap()) as usize;
        let header: Value = serde_json::from_slice(&bytes[4..4 + header_length]).unwrap();
        assert_eq!(header["id"], 7);
        assert_eq!(header["binaryLength"], 3);
        assert!(header["data"].is_null());
        assert_eq!(&bytes[4 + header_length..], &[2, 4, 6]);
        assert!(read_request(&mut (HEADER_MAX as u32 + 1).to_le_bytes().as_slice()).is_err());
    }
    // 모든 일반 작업자가 바빠도 중지가 앞선 대기 녹화를 취소하는지 실제 큐로 검사합니다.
    #[test]
    fn stop_cancels_recording_start_waiting_in_general_queue() {
        use std::sync::{mpsc, Condvar};
        use std::time::Duration;
        struct Input { chunks: mpsc::Receiver<Vec<u8>>, current: io::Cursor<Vec<u8>> }
        impl Read for Input {
            // 응답을 확인할 때까지 입력을 닫지 않아 EOF 취소와 중지 취소를 구분합니다.
            fn read(&mut self, out: &mut [u8]) -> io::Result<usize> {
                loop {
                    let count = self.current.read(out)?;
                    if count > 0 { return Ok(count); }
                    match self.chunks.recv_timeout(Duration::from_secs(5)) {
                        Ok(bytes) => self.current = io::Cursor::new(bytes),
                        Err(mpsc::RecvTimeoutError::Disconnected) => return Ok(0),
                        Err(_) => return Err(io::Error::new(io::ErrorKind::TimedOut, "검사 입력 대기 초과")),
                    }
                }
            }
        }
        struct Output { bytes: Vec<u8>, replies: mpsc::Sender<u64> }
        impl Write for Output {
            // 검사 호스트의 응답 프레임을 누적합니다.
            fn write(&mut self, bytes: &[u8]) -> io::Result<usize> { self.bytes.extend_from_slice(bytes); Ok(bytes.len()) }
            // 완성된 응답 식별자를 검사 스레드로 돌려줍니다.
            fn flush(&mut self) -> io::Result<()> {
                let length = u32::from_le_bytes(self.bytes[..4].try_into().unwrap()) as usize;
                let reply: Value = serde_json::from_slice(&self.bytes[4..4+length]).unwrap();
                let _ = self.replies.send(reply["id"].as_u64().unwrap());
                self.bytes.clear(); Ok(())
            }
        }
        let (input, chunks) = mpsc::channel();
        let (replies, output) = mpsc::channel();
        let (entered, busy) = mpsc::channel();
        let release = Arc::new((Mutex::new(false), Condvar::new()));
        let started = Arc::new(AtomicBool::new(false));
        let (released, did_start) = (release.clone(), started.clone());
        let worker = thread::spawn(move || serve(
            Input { chunks, current: io::Cursor::new(Vec::new()) },
            Output { bytes: Vec::new(), replies },
            move |method, _, _| {
                if method == "slow" {
                    entered.send(()).unwrap();
                    let (ready, cv) = &*released;
                    let (_guard, wait) = cv.wait_timeout_while(ready.lock().unwrap(), Duration::from_secs(4), |v| !*v).unwrap();
                    assert!(!wait.timed_out());
                }
                if method == "recording.start" { did_start.store(true, Ordering::SeqCst); }
                Ok(HostResponse::empty())
            }
        ));
        let send = |id, method| {
            let bytes = serde_json::to_vec(&serde_json::json!({"id":id,"method":method,"args":{}})).unwrap();
            let mut frame = (bytes.len() as u32).to_le_bytes().to_vec(); frame.extend(bytes); input.send(frame).unwrap();
        };
        for id in 1..=6 { send(id, "slow"); }
        for _ in 0..6 { busy.recv_timeout(Duration::from_secs(2)).unwrap(); }
        send(7, "recording.start"); send(8, "recording.stop");
        assert_eq!(output.recv_timeout(Duration::from_secs(2)).unwrap(), 8);
        *release.0.lock().unwrap() = true; release.1.notify_all();
        while output.recv_timeout(Duration::from_secs(2)).unwrap() != 7 {}
        drop(input);
        worker.join().unwrap().unwrap();
        assert!(!started.load(Ordering::SeqCst), "중지 후 대기 중이던 녹화 시작이 실행됐습니다.");
    }

}
