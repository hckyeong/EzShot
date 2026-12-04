pub mod gdi;
mod gpu;
mod mkv;
pub mod screen;
mod transform;

use crate::{ALLOCATION, Cancel, INVALID, PANIC, boundary, check_cancel};
use std::path::PathBuf;
use std::sync::{Arc, Mutex, atomic::AtomicBool, mpsc};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Settings {
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub bitrate: u32,
    pub maximum: u32,
    pub quality: u32,
    pub gop: u32,
    pub kind: u32,
    pub mode: u32,
    pub reserved: u32,
}
impl Settings {
    // 녹화 크기·품질·제조사 범위를 확인하고 한 입력 프레임의 길이를 반환합니다.
    fn validate(self) -> Result<usize, i32> {
        if !(2..=8192).contains(&self.width)
            || !(2..=8192).contains(&self.height)
            || !self.width.is_multiple_of(2)
            || !self.height.is_multiple_of(2)
            || !(1..=240).contains(&self.fps)
            || self.bitrate == 0
            || self.maximum < self.bitrate
            || self.quality > 100
            || self.gop == 0
            || self.kind > 3
            || self.mode > 2
            || self.reserved != 0
        {
            return Err(INVALID);
        }
        Ok(self.width as usize * self.height as usize * 4)
    }
    // 공통 색 변환·미디어 형식 생성에 같은 크기와 FPS를 전달합니다.
    fn video(self) -> super::encode::Settings {
        super::encode::Settings {
            width: self.width,
            height: self.height,
            numerator: self.fps,
            denominator: 1,
            bitrate: self.bitrate,
            audio_bitrate: 0,
            frames: 1,
        }
    }
}

type Reply = mpsc::SyncSender<Result<u64, i32>>;
enum Command {
    Frame(usize, usize, Arc<AtomicBool>, Reply),
    Finish(Arc<AtomicBool>, Reply),
}
struct Session {
    sender: Option<mpsc::SyncSender<Command>>,
    thread: Option<std::thread::JoinHandle<()>>,
}
impl Drop for Session {
    // 명령 통로를 닫고 인코더·MKV 파일·COM의 해제가 끝날 때까지 기다립니다.
    fn drop(&mut self) {
        self.sender.take();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}
pub struct Writer {
    session: Mutex<Session>,
    bytes: usize,
}

// 한 녹음 작업의 인코더와 파일을 전용 MTA 스레드가 소유합니다.
fn run(settings: Settings, path: PathBuf, ready: Reply, commands: mpsc::Receiver<Command>) {
    let runtime = super::decoder::Runtime::start();
    let _runtime = match runtime {
        Ok(value) => value,
        Err(error) => {
            let _ = ready.send(Err(error));
            return;
        }
    };
    let mut encoder = match transform::Encoder::open(settings, path) {
        Ok(value) => value,
        Err(error) => {
            let _ = ready.send(Err(error));
            return;
        }
    };
    if ready.send(Ok(0)).is_err() {
        return;
    }
    let mut failure = None;
    while let Ok(command) = commands.recv() {
        match command {
            Command::Frame(pointer, length, cancel, reply) => {
                let result = if let Some(error) = failure {
                    Err(error)
                } else {
                    encoder.write(
                        unsafe { std::slice::from_raw_parts(pointer as *const u8, length) },
                        &cancel,
                    )
                };
                if let Err(error) = result {
                    failure = Some(error);
                }
                if reply.send(result).is_err() {
                    return;
                }
            }
            Command::Finish(cancel, reply) => {
                let result = failure.map_or_else(|| encoder.finish(&cancel), Err);
                drop(encoder);
                let _ = reply.send(result);
                return;
            }
        }
    }
}

impl Writer {
    // 준비 실패·취소 시에도 생성한 작업 스레드를 회수합니다.
    fn open(
        settings: Settings,
        path: PathBuf,
        cancel: Cancel,
        context: usize,
    ) -> Result<Self, i32> {
        let bytes = settings.validate()?;
        if path.exists() {
            return Err(0x80070050u32 as i32);
        }
        let (sender, commands) = mpsc::sync_channel(1);
        let (ready, response) = mpsc::sync_channel(1);
        let thread = std::thread::Builder::new()
            .name("EzShot MKV 녹화".into())
            .spawn(move || run(settings, path, ready, commands))
            .map_err(|_| ALLOCATION)?;
        let session = Session {
            sender: Some(sender),
            thread: Some(thread),
        };
        super::wait(response, &AtomicBool::new(false), cancel, context)?;
        Ok(Self {
            session: Mutex::new(session),
            bytes,
        })
    }

    // 응답 전까지 입력 버퍼를 빌리고 작업 취소 뒤에도 사용이 끝나야 반환합니다.
    fn request(
        &self,
        pixels: Option<(usize, usize)>,
        cancel: Cancel,
        context: usize,
    ) -> Result<u64, i32> {
        let session = self.session.lock().map_err(|_| PANIC)?;
        let (reply, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        let command = match pixels {
            Some((pointer, length)) => Command::Frame(pointer, length, cancelled.clone(), reply),
            None => Command::Finish(cancelled.clone(), reply),
        };
        session
            .sender
            .as_ref()
            .ok_or(INVALID)?
            .send(command)
            .map_err(|_| INVALID)?;
        super::wait(response, &cancelled, cancel, context)
    }
}

// UI 밖에서 등록된 제조사별 H.264 인코더를 확인합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_encoders(output: *mut u32) -> i32 {
    boundary(|| {
        if !super::valid(output) {
            return Err(INVALID);
        }
        let _runtime = super::decoder::Runtime::start()?;
        unsafe {
            *output = transform::available()?;
        }
        Ok(())
    })
}

// 길이가 정해지지 않은 MKV 녹음기를 열고 성공한 경우에만 소유권을 넘깁니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_open(
    settings: Settings,
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut *mut Writer,
) -> i32 {
    boundary(|| {
        if !super::valid(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        check_cancel(cancel, context)?;
        if !super::valid(path)
            || !(1..=32767).contains(&length)
            || (path as usize).checked_add(length * 2).is_none()
        {
            return Err(INVALID);
        }
        let words = unsafe { std::slice::from_raw_parts(path, length) };
        if words.contains(&0) {
            return Err(INVALID);
        }
        let path = PathBuf::from(String::from_utf16(words).map_err(|_| INVALID)?);
        if !path.is_absolute() {
            return Err(INVALID);
        }
        let writer = Writer::open(settings, path, cancel, context)?;
        unsafe {
            *output = Box::into_raw(Box::new(writer));
        }
        Ok(())
    })
}

// 한 BGRA 프레임을 인코딩하고 실제 MKV 출력 프레임 수를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_write(
    writer: *const Writer,
    pixels: *const u8,
    length: usize,
    cancel: Cancel,
    context: usize,
    frames: *mut u64,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if !super::valid(writer) || !super::valid(frames) || pixels.is_null() {
            return Err(INVALID);
        }
        let writer = unsafe { &*writer };
        if length != writer.bytes || (pixels as usize).checked_add(length).is_none() {
            return Err(INVALID);
        }
        let count = writer.request(Some((pixels as usize, length)), cancel, context)?;
        unsafe {
            *frames = count;
        }
        Ok(())
    })
}

// 인코더 배출·헤더 확정·파일 닫기를 마친 뒤 완료를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_finish(
    writer: *const Writer,
    cancel: Cancel,
    context: usize,
    frames: *mut u64,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if !super::valid(writer) || !super::valid(frames) {
            return Err(INVALID);
        }
        let count = unsafe { &*writer }.request(None, cancel, context)?;
        unsafe {
            *frames = count;
        }
        Ok(())
    })
}

// 기록기의 단일 소유권을 반환하고 남은 작업을 회수합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_record_close(writer: *mut Writer) -> i32 {
    boundary(|| {
        if !writer.is_null() {
            drop(unsafe { Box::from_raw(writer) });
        }
        Ok(())
    })
}
