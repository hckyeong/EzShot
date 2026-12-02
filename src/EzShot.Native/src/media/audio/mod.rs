mod aac;
mod composition;
pub mod composition_ffi;
mod flac;
mod matroska;
mod mp3;
mod mp4;
mod opus;
mod source;
#[cfg(test)]
mod tests;
mod transform;
pub(super) mod wave;
mod wma;
pub mod waveform;
pub(crate) use waveform::{WaveRequest, ezshot_wave_file};
use super::{decoder::Runtime, overlap, path_copy, valid, wait};
use crate::{ALLOCATION, CANCELLED, Cancel, INVALID, PANIC, boundary, check_cancel};
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, Ordering},
    mpsc,
};
use std::thread::JoinHandle;

#[derive(Clone, Copy, Default, Debug)]
#[repr(C)]
pub struct AudioInfo {
    pub sample_rate: u32,
    pub channels: u32,
    pub channel_mask: u32,
    pub reserved: u32,
    pub duration: i64,
    pub total_frames: i64,
}
#[derive(Clone, Copy, Default, Debug)]
#[repr(C)]
pub struct BlockInfo {
    pub start_frame: i64,
    pub frames: u32,
    pub reserved: u32,
}

enum Decoder {
    Wave(wave::Wave),
    Flac(flac::Flac),
    MatroskaFlac(Box<matroska::MatroskaFlac>),
    Aac(Box<aac::Aac>),
    Mp4Aac(Box<mp4::Mp4Aac>),
    Mp3(Box<mp3::Mp3>),
    Opus(Box<opus::Opus>),
    Wma(Box<wma::Wma>),
    Source(source::Source),
}
impl Decoder {
    // 직접 해독·압축 패킷 경로를 우선하고 Windows 원본 읽기도 Rust 작업자가 소유합니다.
    fn open(path: &[u16], cancel: &AtomicBool) -> Result<(Self, Option<Runtime>), i32> {
        let text = String::from_utf16(&path[..path.len() - 1]).map_err(|_| INVALID)?;
        match wave::Wave::open(std::path::Path::new(&text), cancel) {
            Ok(Some(wave)) => return Ok((Self::Wave(wave), None)),
            Ok(None) | Err(crate::container::Error::Unsupported(_)) => (),
            Err(error) => return Err(super::packet_decoder::container_code(error)),
        }
        match flac::Flac::open(std::path::Path::new(&text), cancel) {
            Ok(Some(flac)) => return Ok((Self::Flac(flac), None)),
            Ok(None) => (),
            Err(error) => return Err(super::packet_decoder::container_code(error)),
        }
        match matroska::MatroskaFlac::open(std::path::Path::new(&text), cancel) {
            Ok(Some(flac)) => return Ok((Self::MatroskaFlac(Box::new(flac)), None)),
            Ok(None) => (),
            Err(error) => return Err(super::packet_decoder::container_code(error)),
        }
        if let Some((aac, runtime)) = aac::Aac::open(std::path::Path::new(&text), cancel)? {
            return Ok((Self::Aac(Box::new(aac)), Some(runtime)));
        }
        if let Some((aac, runtime)) = mp4::Mp4Aac::open(std::path::Path::new(&text), cancel)? {
            return Ok((Self::Mp4Aac(Box::new(aac)), Some(runtime)));
        }
        if let Some((mp3, runtime)) = mp3::Mp3::open(std::path::Path::new(&text), cancel)? {
            return Ok((Self::Mp3(Box::new(mp3)), Some(runtime)));
        }
        if let Some((opus, runtime)) = opus::Opus::open(std::path::Path::new(&text), cancel)? {
            return Ok((Self::Opus(Box::new(opus)), Some(runtime)));
        }
        let runtime = Runtime::start()?;
        let source = source::Source::open(path)?;
        Ok((source, Some(runtime)))
    }
    // 직접 해독·WMA 패킷·운영체제 경로가 같은 오디오 형식 정보를 제공합니다.
    fn info(&self) -> AudioInfo {
        match self {
            Self::Wave(w) => w.info,
            Self::Flac(f) => f.info,
            Self::MatroskaFlac(f) => f.info,
            Self::Aac(a) => a.info,
            Self::Mp4Aac(a) => a.info,
            Self::Mp3(a) => a.info,
            Self::Opus(a) => a.info,
            Self::Wma(a) => a.info,
            Self::Source(s) => s.info,
        }
    }
    // WMA를 포함한 모든 경로의 표본 단위 탐색과 제한된 출력을 공통 규약으로 처리합니다.
    fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        match self {
            Self::Wave(w) => w.read(seek, maximum, output, cancel),
            Self::Flac(f) => f.read(seek, maximum, output, cancel),
            Self::MatroskaFlac(f) => f.read(seek, maximum, output, cancel),
            Self::Aac(a) => a.read(seek, maximum, output, cancel),
            Self::Mp4Aac(a) => a.read(seek, maximum, output, cancel),
            Self::Mp3(a) => a.read(seek, maximum, output, cancel),
            Self::Opus(a) => a.read(seek, maximum, output, cancel),
            Self::Wma(a) => a.read(seek, maximum, output, cancel),
            Self::Source(s) => s.read(seek, maximum, output, cancel),
        }
    }
}

type ReadResult = Result<(Vec<f32>, Result<BlockInfo, i32>), i32>;
struct Request {
    seek: Option<i64>,
    maximum: usize,
    buffer: Vec<f32>,
    cancel: Arc<AtomicBool>,
    reply: mpsc::SyncSender<ReadResult>,
}
struct Session {
    commands: Option<mpsc::SyncSender<Request>>,
    thread: Option<JoinHandle<()>>,
    buffer: Vec<f32>,
    resume: i64,
    reset: bool,
}
impl Drop for Session {
    // 채널을 먼저 닫고 작업 스레드의 디코더·COM 정리가 끝날 때까지 기다립니다.
    fn drop(&mut self) {
        drop(self.commands.take());
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}
pub struct AudioReader {
    session: Mutex<Session>,
    info: AudioInfo,
}
impl AudioReader {
    // UI의 COM 모드에 영향을 주지 않는 지속 MTA 작업자를 생성합니다.
    fn open(path: Vec<u16>, cancel: Cancel, context: usize) -> Result<Self, i32> {
        check_cancel(cancel, context)?;
        let (commands, incoming) = mpsc::sync_channel::<Request>(1);
        let (ready, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        let opening = cancelled.clone();
        let thread = std::thread::Builder::new()
            .name("EzShot 오디오 디코더".into())
            .spawn(move || {
                let opened = Decoder::open(&path, &opening);
                let (mut decoder, runtime) = match opened {
                    Ok(value) => value,
                    Err(error) => {
                        let _ = ready.send(Err(error));
                        return;
                    }
                };
                // COM 객체가 런타임보다 먼저 반환되도록 작업 수명을 명시적으로 묶습니다.
                let process = || {
                    if ready.send(Ok(decoder.info())).is_err() {
                        return;
                    }
                    while let Ok(mut request) = incoming.recv() {
                        let result = decoder.read(
                            request.seek,
                            request.maximum,
                            &mut request.buffer,
                            &request.cancel,
                        );
                        if request.reply.send(Ok((request.buffer, result))).is_err() {
                            break;
                        }
                    }
                };
                let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(process));
                drop(decoder);
                drop(runtime);
            })
            .map_err(|_| ALLOCATION)?;
        let session = Session {
            commands: Some(commands),
            thread: Some(thread),
            buffer: Vec::new(),
            resume: 0,
            reset: false,
        };
        let info = wait(response, &cancelled, cancel, context)?;
        Ok(Self {
            session: Mutex::new(session),
            info,
        })
    }
    // 반환용 버퍼를 재사용하고 호출이 끝날 때까지 요청 취소 상태를 유지합니다.
    fn read(
        &self,
        seek: Option<i64>,
        output: &mut [f32],
        cancel: Cancel,
        context: usize,
    ) -> Result<BlockInfo, i32> {
        let mut session = self.session.lock().map_err(|_| PANIC)?;
        check_cancel(cancel, context)?;
        let seek = seek.or_else(|| session.reset.then_some(session.resume));
        let (reply, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        let request = Request {
            seek,
            maximum: output.len() / self.info.channels as usize,
            buffer: std::mem::take(&mut session.buffer),
            cancel: cancelled.clone(),
            reply,
        };
        session
            .commands
            .as_ref()
            .ok_or(INVALID)?
            .send(request)
            .map_err(|_| PANIC)?;
        session.reset = true;
        let (buffer, result) = wait(response, &cancelled, cancel, context)?;
        session.buffer = buffer;
        let block = result?;
        let samples = block.frames as usize * self.info.channels as usize;
        if samples > output.len() || samples != session.buffer.len() {
            return Err(INVALID);
        }
        output[..samples].copy_from_slice(&session.buffer);
        session.resume = block.start_frame + block.frames as i64;
        session.reset = false;
        Ok(block)
    }
}

// 내부 읽기 경계에서 취소를 확인합니다.
fn check(cancel: &AtomicBool) -> Result<(), i32> {
    if cancel.load(Ordering::Relaxed) {
        Err(CANCELLED)
    } else {
        Ok(())
    }
}
// 오디오 버퍼는 재사용하고 할당 실패를 상태 코드로 반환합니다.
fn resize(output: &mut Vec<f32>, samples: usize) -> Result<(), i32> {
    if output.len() < samples {
        output
            .try_reserve_exact(samples - output.len())
            .map_err(|_| ALLOCATION)?;
    }
    output.resize(samples, 0.0);
    Ok(())
}

// 검증된 로컬 오디오를 열어 SafeHandle 소유권과 고정 형식 정보를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_audio_open(
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut *mut AudioReader,
    info: *mut AudioInfo,
) -> i32 {
    boundary(|| {
        if !valid(output)
            || !valid(info)
            || overlap(
                output as usize,
                size_of::<*mut AudioReader>(),
                info as usize,
                size_of::<AudioInfo>(),
            )
            || overlap(
                path as usize,
                length.saturating_mul(2),
                output as usize,
                size_of::<*mut AudioReader>(),
            )
            || overlap(
                path as usize,
                length.saturating_mul(2),
                info as usize,
                size_of::<AudioInfo>(),
            )
        {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let path = unsafe { path_copy(path, length)? };
        let reader = AudioReader::open(path, cancel, context)?;
        let pointer = unsafe { std::alloc::alloc(std::alloc::Layout::new::<AudioReader>()) }
            as *mut AudioReader;
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            info.write(reader.info);
            pointer.write(reader);
            *output = pointer;
        }
        Ok(())
    })
}

// 호출자 버퍼에 제한된 원본 채널 표본을 쓰며 음수 1은 순차 읽기를 뜻합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_audio_read(
    handle: *mut AudioReader,
    seek: i64,
    output: *mut f32,
    capacity: usize,
    cancel: Cancel,
    context: usize,
    info: *mut BlockInfo,
) -> i32 {
    boundary(|| {
        if !valid(handle)
            || !valid(output)
            || !valid(info)
            || capacity == 0
            || capacity > 262144
            || seek < -1
            || overlap(
                output as usize,
                capacity.saturating_mul(4),
                info as usize,
                size_of::<BlockInfo>(),
            )
        {
            return Err(INVALID);
        }
        let reader = unsafe { &*handle };
        if !capacity.is_multiple_of(reader.info.channels as usize) {
            return Err(INVALID);
        }
        let destination = unsafe { std::slice::from_raw_parts_mut(output, capacity) };
        let block = reader.read((seek >= 0).then_some(seek), destination, cancel, context)?;
        unsafe {
            info.write(block);
        }
        Ok(())
    })
}

// 마지막 사용권을 반환할 때 디코더 작업자와 원본 파일을 함께 정리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_audio_close(handle: *mut AudioReader) -> i32 {
    boundary(|| {
        if !handle.is_null() {
            unsafe {
                drop(Box::from_raw(handle));
            }
        }
        Ok(())
    })
}
