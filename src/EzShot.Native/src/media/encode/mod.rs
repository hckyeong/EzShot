pub(super) mod color;
pub mod ffi;
pub(super) mod sink;

use crate::{ALLOCATION, INVALID, PANIC};
use std::sync::{Arc, Mutex, atomic::AtomicBool, mpsc};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Settings {
    pub width: u32,
    pub height: u32,
    pub numerator: u32,
    pub denominator: u32,
    pub bitrate: u32,
    pub audio_bitrate: u32,
    pub frames: u64,
}
impl Settings {
    // 출력 범위와 유리수 FPS·전체 시간을 확인하고 한 프레임의 크기를 반환합니다.
    fn validate(self) -> Result<usize, i32> {
        if !(2..=8192).contains(&self.width)
            || !(2..=8192).contains(&self.height)
            || !self.width.is_multiple_of(2)
            || !self.height.is_multiple_of(2)
            || self.numerator == 0
            || self.denominator == 0
            || self.frames == 0
            || !matches!(self.audio_bitrate, 0 | 96000 | 128000 | 160000 | 192000)
            || self.bitrate == 0
            || u64::from(self.numerator) < u64::from(self.denominator)
            || u64::from(self.numerator) > u64::from(self.denominator) * 240
        {
            return Err(INVALID);
        }
        sink::clock(self.frames, self.numerator, self.denominator)?;
        Ok(self.width as usize * self.height as usize * 4)
    }
}

type Reply = mpsc::SyncSender<Result<(), i32>>;
enum Command {
    Frame(usize, usize, Arc<AtomicBool>, Reply),
    Finish(Arc<AtomicBool>, Reply),
}
struct Session {
    commands: Option<mpsc::SyncSender<Command>>,
    worker: Option<std::thread::JoinHandle<()>>,
}
impl Drop for Session {
    // 요청 통로를 먼저 닫고 인코더·파일·COM 자원이 반환될 때까지 기다립니다.
    fn drop(&mut self) {
        self.commands.take();
        if let Some(worker) = self.worker.take() {
            let _ = worker.join();
        }
    }
}
pub struct Writer {
    session: Mutex<Session>,
    frame_bytes: usize,
}

// 전용 스레드가 전체 출력 동안 같은 인코더를 유지하며 완료 응답 전에 파일을 닫습니다.
fn run(
    settings: Settings,
    path: Vec<u16>,
    audio: Option<Vec<u16>>,
    cancelled: Arc<AtomicBool>,
    ready: Reply,
    requests: mpsc::Receiver<Command>,
) {
    let runtime = super::decoder::Runtime::start();
    let _runtime = match runtime {
        Ok(value) => value,
        Err(error) => {
            let _ = ready.send(Err(error));
            return;
        }
    };
    let mut encoder = match sink::Encoder::new(settings, &path, audio.as_deref(), &cancelled) {
        Ok(value) => value,
        Err(error) => {
            let _ = ready.send(Err(error));
            return;
        }
    };
    if ready.send(Ok(())).is_err() {
        return;
    }
    while let Ok(command) = requests.recv() {
        match command {
            Command::Frame(pointer, length, cancel, reply) => {
                // ABI 호출자는 응답이 도착할 때까지 고정 버퍼를 유지하며 취소도 조기 반환하지 않습니다.
                let pixels = unsafe { std::slice::from_raw_parts(pointer as *const u8, length) };
                let result = encoder.write(pixels, &cancel);
                if reply.send(result).is_err() {
                    break;
                }
            }
            Command::Finish(cancel, reply) => {
                let result = encoder.finish(&cancel);
                drop(encoder);
                let result = result.and_then(|()| {
                    use std::os::windows::ffi::OsStringExt;
                    let output = std::path::PathBuf::from(std::ffi::OsString::from_wide(
                        &path[..path.len() - 1],
                    ));
                    crate::container::mp4::faststart::relocate(&output, &cancel)
                        .map_err(super::packet_decoder::container_code)
                });
                let _ = reply.send(result);
                return;
            }
        }
    }
}

impl Writer {
    // 새 출력의 준비 결과를 기다리고 중도 취소·실패 시 작업 스레드까지 회수합니다.
    pub(super) fn open(
        settings: Settings,
        path: Vec<u16>,
        audio: Option<Vec<u16>>,
        cancel: crate::Cancel,
        context: usize,
    ) -> Result<Self, i32> {
        let frame_bytes = settings.validate()?;
        let (commands, requests) = mpsc::sync_channel(1);
        let (ready, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        let worker_cancel = cancelled.clone();
        let worker = std::thread::Builder::new()
            .name("EzShot MP4 저장".into())
            .spawn(move || run(settings, path, audio, worker_cancel, ready, requests))
            .map_err(|_| ALLOCATION)?;
        let session = Session {
            commands: Some(commands),
            worker: Some(worker),
        };
        super::wait(response, &cancelled, cancel, context)?;
        Ok(Self {
            session: Mutex::new(session),
            frame_bytes,
        })
    }

    // 한 번에 한 작업만 전달하고 취소 뒤에도 빌린 메모리 사용이 끝날 때까지 기다립니다.
    pub(super) fn request(
        &self,
        pixels: Option<(usize, usize)>,
        cancel: crate::Cancel,
        context: usize,
    ) -> Result<(), i32> {
        let session = self.session.lock().map_err(|_| PANIC)?;
        let (reply, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        let command = match pixels {
            Some((pointer, length)) => Command::Frame(pointer, length, cancelled.clone(), reply),
            None => Command::Finish(cancelled.clone(), reply),
        };
        session
            .commands
            .as_ref()
            .ok_or(INVALID)?
            .send(command)
            .map_err(|_| INVALID)?;
        super::wait(response, &cancelled, cancel, context)
    }
}
