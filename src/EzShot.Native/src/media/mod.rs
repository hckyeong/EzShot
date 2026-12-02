mod async_reader;
pub mod audio;
pub(crate) use audio::{WaveRequest, ezshot_wave_file};
pub mod bitmap;
pub(crate) mod color;
pub mod composition;
mod decoder;
pub mod encode;
mod ffv1;
mod matroska;
mod output;
mod packet_decoder;
mod packet_source;
mod planar;
pub mod record_encode;
mod sampler;
pub mod transcode;
mod transform;
use crate::raster::Transform;
pub use sampler::SampleRequest;

use crate::{ALLOCATION, CANCELLED, Cancel, INVALID, PANIC, boundary, check_cancel};
use decoder::{Decoder, Runtime};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, mpsc};
use std::thread::JoinHandle;
use std::time::Duration;

const END_OF_STREAM: i32 = 6;

#[derive(Clone, Copy, Debug, Default)]
#[repr(C)]
pub struct MediaInfo {
    pub width: u32,
    pub height: u32,
    pub fps_numerator: u32,
    pub fps_denominator: u32,
    pub duration: i64,
    pub aspect_numerator: u32,
    pub aspect_denominator: u32,
    pub rotation: u32,
    pub has_audio: u32,
}

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub struct FrameInfo {
    pub timestamp: i64,
    pub duration: i64,
    pub bytes: u64,
}

struct NativeFrame {
    alpha: bool,
    pixels: FramePixels,
    timestamp: i64,
    duration: i64,
}

struct FramePixels {
    bytes: Vec<u8>,
    pool: Arc<Mutex<Vec<u8>>>,
}
impl FramePixels {
    // 원본별 한 장의 재사용 버퍼를 빌리고 필요한 경우에만 메모리를 늘립니다.
    fn acquire(pool: &Arc<Mutex<Vec<u8>>>, length: usize) -> Result<Self, i32> {
        let bytes = std::mem::take(&mut *pool.lock().map_err(|_| PANIC)?);
        let mut pixels = Self {
            bytes,
            pool: pool.clone(),
        };
        if pixels.bytes.len() < length {
            pixels
                .bytes
                .try_reserve_exact(length - pixels.bytes.len())
                .map_err(|_| ALLOCATION)?;
        }
        pixels.bytes.resize(length, 0);
        Ok(pixels)
    }
}
impl std::ops::Deref for FramePixels {
    type Target = [u8];
    // 픽셀 연산에는 소유권 이동 없이 읽기 슬라이스를 제공합니다.
    fn deref(&self) -> &[u8] {
        &self.bytes
    }
}
impl std::ops::DerefMut for FramePixels {
    // 변환 작업 동안 빌린 버퍼에만 쓰기 접근을 제공합니다.
    fn deref_mut(&mut self) -> &mut [u8] {
        &mut self.bytes
    }
}
impl AsRef<[u8]> for FramePixels {
    // 검사 파일 기록과 해시 계산에 같은 픽셀 슬라이스를 제공합니다.
    fn as_ref(&self) -> &[u8] {
        &self.bytes
    }
}
impl Drop for FramePixels {
    // 정상 반환과 취소 모두에서 한 장만 저장하고 초과 버퍼는 즉시 해제합니다.
    fn drop(&mut self) {
        if let Ok(mut stored) = self.pool.lock()
            && stored.capacity() < self.bytes.capacity()
        {
            std::mem::swap(&mut *stored, &mut self.bytes);
        }
    }
}
enum Request {
    Frame(Option<i64>),
    Sample(SampleRequest),
    Rendered(SampleRequest, Transform),
}
enum Command {
    Read(
        Request,
        Arc<AtomicBool>,
        mpsc::SyncSender<Result<Option<Arc<NativeFrame>>, i32>>,
    ),
}

struct Session {
    commands: Option<mpsc::SyncSender<Command>>,
    thread: Option<JoinHandle<()>>,
}

struct PendingRequest {
    response: Option<mpsc::Receiver<Result<Option<Arc<NativeFrame>>, i32>>>,
    cancelled: Arc<AtomicBool>,
}
impl PendingRequest {
    // 다른 원본의 작업과 동시에 진행된 디코딩 결과를 기다리고 취소를 실제 처리기로 전달합니다.
    fn finish(mut self, cancel: Cancel, context: usize) -> Result<Option<Arc<NativeFrame>>, i32> {
        wait(
            self.response.take().ok_or(INVALID)?,
            &self.cancelled,
            cancel,
            context,
        )
    }
}
impl Drop for PendingRequest {
    // 합성이 중단돼도 응답을 회수하여 디코더의 응답 채널과 다음 요청 수명을 보존합니다.
    fn drop(&mut self) {
        self.cancelled.store(true, Ordering::Relaxed);
        if let Some(response) = self.response.take() {
            let _ = response.recv();
        }
    }
}
impl Drop for Session {
    // 요청 채널을 먼저 닫고 작업 스레드가 COM 자원을 반환할 때까지 기다립니다.
    fn drop(&mut self) {
        drop(self.commands.take());
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

pub struct MediaReader {
    session: Mutex<Session>,
    info: MediaInfo,
}
impl MediaReader {
    // 독점 소유자가 여러 디코더의 종료를 먼저 시작하고 이후 Drop에서 각각 완료를 기다리게 합니다.
    fn begin_close(&mut self) {
        let session = self
            .session
            .get_mut()
            .unwrap_or_else(|error| error.into_inner());
        drop(session.commands.take());
    }

    // 독점 합성 소유자가 원본별 한 요청을 예약하여 별도 디코더들을 병렬로 진행하게 합니다.
    fn begin_request(&self, request: Request) -> Result<PendingRequest, i32> {
        let session = self.session.lock().map_err(|_| PANIC)?;
        let (reply, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        session
            .commands
            .as_ref()
            .ok_or(INVALID)?
            .try_send(Command::Read(request, cancelled.clone(), reply))
            .map_err(|_| INVALID)?;
        Ok(PendingRequest {
            response: Some(response),
            cancelled,
        })
    }

    // 원본 하나의 전용 스레드에서 디코딩 또는 용도에 맞는 메타데이터 준비를 수행합니다.
    fn open(
        path: Vec<u16>,
        decode: bool,
        container_duration: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Self, i32> {
        check_cancel(cancel, context)?;
        let (commands, incoming) = mpsc::sync_channel(1);
        let (ready, ready_result) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        let opening = cancelled.clone();
        let thread = std::thread::Builder::new()
            .name("EzShot 미디어 디코더".into())
            .spawn(move || worker(path, decode, container_duration, incoming, ready, opening))
            .map_err(|_| ALLOCATION)?;
        let session = Session {
            commands: Some(commands),
            thread: Some(thread),
        };
        let info = wait(ready_result, &cancelled, cancel, context)?;
        Ok(Self {
            session: Mutex::new(session),
            info,
        })
    }

    // 기존 순차 읽기 검사 계약을 공통 직렬 요청 큐로 전달합니다.
    #[cfg(test)]
    fn read(
        &self,
        time: Option<i64>,
        cancel: Cancel,
        context: usize,
    ) -> Result<Option<Arc<NativeFrame>>, i32> {
        self.request(Request::Frame(time), cancel, context)
    }
    // 같은 원본의 읽기와 FPS 선택을 직렬화하고 취소 상태를 작업 스레드와 공유합니다.
    fn request(
        &self,
        request: Request,
        cancel: Cancel,
        context: usize,
    ) -> Result<Option<Arc<NativeFrame>>, i32> {
        check_cancel(cancel, context)?;
        let session = self.session.lock().map_err(|_| PANIC)?;
        let (reply, response) = mpsc::sync_channel(1);
        let cancelled = Arc::new(AtomicBool::new(false));
        session
            .commands
            .as_ref()
            .ok_or(INVALID)?
            .send(Command::Read(request, cancelled.clone(), reply))
            .map_err(|_| PANIC)?;
        wait(response, &cancelled, cancel, context)
    }
}

#[cfg_attr(
    not(test),
    expect(
        clippy::large_enum_variant,
        reason = "작업 스레드마다 하나만 소유하므로 작은 스택 차이를 위해 별도 힙 할당을 만들지 않습니다."
    )
)]
enum FrameDecoder {
    Source(Decoder),
    Packet(packet_decoder::PacketDecoder),
    Ffv1(ffv1::Ffv1Decoder),
}
impl FrameDecoder {
    // 직접 구현한 컨테이너·패킷 디코더가 지원하는 형식부터 선택합니다.
    fn open(path: &[u16], decode: bool, cancelled: &AtomicBool) -> Result<Self, i32> {
        if decode && let Some(packet) = packet_decoder::PacketDecoder::try_open(path, cancelled)? {
            return Ok(Self::Packet(packet));
        }
        if decode && let Some(decoder) = ffv1::Ffv1Decoder::try_open(path, cancelled)? {
            return Ok(Self::Ffv1(decoder));
        }
        Decoder::open(path, decode).map(Self::Source)
    }
    // 디코더 종류와 관계없이 같은 원본 정보 규약을 제공합니다.
    fn info(&self) -> MediaInfo {
        match self {
            Self::Source(source) => source.info,
            Self::Packet(packet) => packet.info,
            Self::Ffv1(decoder) => decoder.info,
        }
    }
    // 원본 선택에 필요한 디코딩 표본을 RGB 변환 없이 반환합니다.
    fn read_raw(
        &mut self,
        time: Option<i64>,
        include_preroll: bool,
        cancelled: &AtomicBool,
    ) -> Result<Option<output::DecodedFrame>, i32> {
        match self {
            Self::Source(source) => source.read_raw(time, include_preroll, cancelled),
            Self::Packet(packet) => packet.read_raw(time, include_preroll, cancelled),
            Self::Ffv1(decoder) => decoder.read_raw(time, include_preroll, cancelled),
        }
    }
    // 모든 디코더 경로에 동일한 탐색·취소 계약을 적용합니다.
    fn read(
        &mut self,
        time: Option<i64>,
        cancelled: &AtomicBool,
    ) -> Result<Option<NativeFrame>, i32> {
        match self {
            Self::Source(source) => source.read(time, cancelled),
            Self::Packet(packet) => packet.read(time, cancelled),
            Self::Ffv1(decoder) => decoder.read(time, cancelled),
        }
    }
}
// 조회 용도별 길이를 구분하고 실제 디코딩의 COM 수명은 작업 스레드 안에서 유지합니다.
fn worker(
    path: Vec<u16>,
    decode: bool,
    container_duration: bool,
    incoming: mpsc::Receiver<Command>,
    ready: mpsc::SyncSender<Result<MediaInfo, i32>>,
    opening: Arc<AtomicBool>,
) {
    if !decode {
        match packet_decoder::PacketDecoder::probe(&path, &opening, container_duration) {
            Ok(Some(info)) => {
                let _ = ready.send(Ok(info));
                return;
            }
            Ok(None) => (),
            Err(error) => {
                let _ = ready.send(Err(error));
                return;
            }
        }
    }
    let _runtime = match Runtime::start() {
        Ok(runtime) => runtime,
        Err(error) => {
            let _ = ready.send(Err(error));
            return;
        }
    };
    let mut decoder = match FrameDecoder::open(&path, decode, &opening) {
        Ok(decoder) => decoder,
        Err(error) => {
            let _ = ready.send(Err(error));
            return;
        }
    };
    if ready.send(Ok(decoder.info())).is_err() {
        return;
    }
    let mut sampler = sampler::FrameSampler::default();
    while let Ok(Command::Read(request, cancelled, reply)) = incoming.recv() {
        let result = if decode {
            match request {
                Request::Frame(time) => {
                    let time = time.or_else(|| sampler.next_read_time());
                    sampler.reset();
                    decoder
                        .read(time, &cancelled)
                        .map(|frame| frame.map(Arc::new))
                }
                Request::Sample(request) => sampler.frame(&mut decoder, request, &cancelled),
                Request::Rendered(request, transform) => {
                    sampler.frame_rendered(&mut decoder, request, Some(transform), &cancelled)
                }
            }
        } else {
            Err(INVALID)
        };
        if reply.send(result).is_err() {
            return;
        }
    }
}

// 취소를 전달하되 원본 읽기가 끝나기 전에 호출자의 버퍼·취소 상태를 해제하지 않습니다.
fn wait<T>(
    response: mpsc::Receiver<Result<T, i32>>,
    cancelled: &AtomicBool,
    cancel: Cancel,
    context: usize,
) -> Result<T, i32> {
    loop {
        if check_cancel(cancel, context).is_err() {
            cancelled.store(true, Ordering::Relaxed);
        }
        match response.recv_timeout(Duration::from_millis(10)) {
            Ok(result) => {
                check_cancel(cancel, context)?;
                return if cancelled.load(Ordering::Relaxed) {
                    Err(CANCELLED)
                } else {
                    result
                };
            }
            Err(mpsc::RecvTimeoutError::Timeout) => (),
            Err(mpsc::RecvTimeoutError::Disconnected) => return Err(PANIC),
        }
    }
}

// C ABI의 출력 구조체는 널과 정렬을 검사한 뒤에만 접근합니다.
pub(crate) fn valid<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(std::mem::align_of::<T>())
}

// 겹친 입력·출력 버퍼를 거절해 동일 메모리의 별칭 쓰기를 막습니다.
fn overlap(a: usize, a_len: usize, b: usize, b_len: usize) -> bool {
    match (a.checked_add(a_len), b.checked_add(b_len)) {
        (Some(a_end), Some(b_end)) => a < b_end && b < a_end,
        _ => true,
    }
}

// 호출 동안 유효한 UTF-16 로컬 파일 경로를 검증하고 독립 복사본을 만듭니다.
unsafe fn path_copy(path: *const u16, length: usize) -> Result<Vec<u16>, i32> {
    if !valid(path) || length == 0 || length > 32767 {
        return Err(INVALID);
    }
    let source = unsafe { std::slice::from_raw_parts(path, length) };
    if source.contains(&0) || char::decode_utf16(source.iter().copied()).any(|item| item.is_err()) {
        return Err(INVALID);
    }
    let decoded = String::from_utf16(source).map_err(|_| INVALID)?;
    if !std::path::Path::new(&decoded).is_absolute() || !std::path::Path::new(&decoded).is_file() {
        return Err(INVALID);
    }
    let mut copy = Vec::new();
    copy.try_reserve_exact(length + 1).map_err(|_| ALLOCATION)?;
    copy.extend_from_slice(source);
    copy.push(0);
    Ok(copy)
}

// 디코더를 만들지 않고 로컬 영상의 원본 정보만 조회합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_probe(
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut MediaInfo,
) -> i32 {
    unsafe { probe(path, length, cancel, context, output, false) }
}

// 목록·가져오기는 짧은 영상 트랙 뒤에 남는 오디오까지 포함한 파일 길이를 사용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_metadata(
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut MediaInfo,
) -> i32 {
    unsafe { probe(path, length, cancel, context, output, true) }
}

// 같은 경계 검사를 거쳐 디코더용 또는 파일 전체 메타데이터를 조회합니다.
unsafe fn probe(
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut MediaInfo,
    container_duration: bool,
) -> i32 {
    boundary(|| {
        if !valid(output)
            || overlap(
                path as usize,
                length.saturating_mul(2),
                output as usize,
                size_of::<MediaInfo>(),
            )
        {
            return Err(INVALID);
        }
        let path = unsafe { path_copy(path, length)? };
        let reader = MediaReader::open(path, false, container_duration, cancel, context)?;
        unsafe {
            output.write(reader.info);
        }
        Ok(())
    })
}

// 관리 SafeHandle이 소유할 지속 영상 디코더와 고정 메타데이터를 생성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_open(
    path: *const u16,
    length: usize,
    cancel: Cancel,
    context: usize,
    output: *mut *mut MediaReader,
    info: *mut MediaInfo,
) -> i32 {
    boundary(|| {
        if !valid(output)
            || !valid(info)
            || overlap(
                output as usize,
                size_of::<*mut MediaReader>(),
                info as usize,
                size_of::<MediaInfo>(),
            )
            || overlap(
                path as usize,
                length.saturating_mul(2),
                output as usize,
                size_of::<*mut MediaReader>(),
            )
            || overlap(
                path as usize,
                length.saturating_mul(2),
                info as usize,
                size_of::<MediaInfo>(),
            )
        {
            return Err(INVALID);
        }
        unsafe {
            output.write(std::ptr::null_mut());
        }
        let reader = MediaReader::open(
            unsafe { path_copy(path, length)? },
            true,
            false,
            cancel,
            context,
        )?;
        let layout = std::alloc::Layout::new::<MediaReader>();
        let pointer = unsafe { std::alloc::alloc(layout) }.cast::<MediaReader>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            info.write(reader.info);
            pointer.write(reader);
            output.write(pointer);
        }
        Ok(())
    })
}

// 호출 중 고정된 BGRA 출력에 순차 프레임을 복사하고 실제 표시 시각을 돌려줍니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_read(
    handle: *const MediaReader,
    ticks: i64,
    pixels: *mut u8,
    capacity: usize,
    cancel: Cancel,
    context: usize,
    output: *mut FrameInfo,
) -> i32 {
    boundary(|| {
        if ticks < -1 {
            return Err(INVALID);
        }
        unsafe {
            copy_request(
                handle,
                Request::Frame((ticks >= 0).then_some(ticks)),
                pixels,
                capacity,
                cancel,
                context,
                output,
            )
        }
    })
}

// 출력 FPS·배속 격자에서 선택한 프레임을 호출자 버퍼에 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_sample(
    handle: *const MediaReader,
    request: SampleRequest,
    pixels: *mut u8,
    capacity: usize,
    cancel: Cancel,
    context: usize,
    output: *mut FrameInfo,
) -> i32 {
    boundary(|| {
        request.validate()?;
        unsafe {
            copy_request(
                handle,
                Request::Sample(request),
                pixels,
                capacity,
                cancel,
                context,
                output,
            )
        }
    })
}

// 선택한 NV12 프레임을 요청한 표시 크기로 변환하여 출력합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_render(
    handle: *const MediaReader,
    request: SampleRequest,
    transform: Transform,
    pixels: *mut u8,
    capacity: usize,
    cancel: Cancel,
    context: usize,
    output: *mut FrameInfo,
) -> i32 {
    boundary(|| {
        request.validate()?;
        transform::output_length(transform)?;
        unsafe {
            copy_request(
                handle,
                Request::Rendered(request, transform),
                pixels,
                capacity,
                cancel,
                context,
                output,
            )
        }
    })
}

// 모든 프레임 API에 같은 버퍼 크기·겹침·취소·출력 소유권 검사를 적용합니다.
unsafe fn copy_request(
    handle: *const MediaReader,
    request: Request,
    pixels: *mut u8,
    capacity: usize,
    cancel: Cancel,
    context: usize,
    output: *mut FrameInfo,
) -> Result<(), i32> {
    if !valid(handle)
        || !valid(output)
        || pixels.is_null()
        || overlap(
            pixels as usize,
            capacity,
            output as usize,
            size_of::<FrameInfo>(),
        )
    {
        return Err(INVALID);
    }
    let reader = unsafe { &*handle };
    let required = match &request {
        Request::Rendered(_, transform) => transform::output_length(*transform)?,
        _ => crate::buffer_length(
            reader.info.width as usize,
            reader.info.height as usize,
            reader.info.width as usize * 4,
            4,
        )?,
    };
    if capacity < required
        || overlap(
            handle as usize,
            size_of::<MediaReader>(),
            pixels as usize,
            capacity,
        )
        || overlap(
            handle as usize,
            size_of::<MediaReader>(),
            output as usize,
            size_of::<FrameInfo>(),
        )
    {
        return Err(INVALID);
    }
    let frame = reader
        .request(request, cancel, context)?
        .ok_or(END_OF_STREAM)?;
    if frame.pixels.len() != required {
        return Err(INVALID);
    }
    unsafe {
        std::ptr::copy_nonoverlapping(frame.pixels.as_ptr(), pixels, required);
        output.write(FrameInfo {
            timestamp: frame.timestamp,
            duration: frame.duration,
            bytes: required as u64,
        });
    }
    Ok(())
}
// SafeHandle의 마지막 호출이 끝나면 원본 읽기 스레드를 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_close(handle: *mut MediaReader) -> i32 {
    boundary(|| {
        if !valid(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}
#[cfg(test)]
mod tests;
