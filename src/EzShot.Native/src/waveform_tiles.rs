use crate::{
    ALLOCATION, Cancel, INVALID, PANIC, boundary, check_cancel,
    media::{WaveRequest, ezshot_wave_file},
    placement_group::{aligned, slice},
    timeline_selection::Range,
    waveform::{Record, Statistics},
};
use std::{ffi::OsString, io, os::windows::ffi::OsStringExt, path::PathBuf, sync::Mutex};

mod cache;

const TILE_SECONDS: f64 = 60.0;
const MIN_RESOLUTION: f64 = 0.001;
const MAX_COLUMNS: usize = 8192;
const MAX_DURATION: f64 = 922_337_203_685.4775;
const CACHE_BUDGET: u64 = 256 * 1024 * 1024;
const IO: i32 = 100;
const BAD_CACHE: i32 = 115;
const NO_CACHE_SPACE: i32 = 116;
const IN_USE_CACHE: i32 = 117;
const SOURCE_CHANGED: i32 = 118;
const BAD_AUDIO: i32 = 119;

type Result<T> = std::result::Result<T, Failure>;
type Fingerprint = [u8; 64];
type ReadFingerprint = Option<extern "C" fn(usize, *mut u8) -> i32>;
type Emit = extern "C" fn(usize, *const Record, usize) -> i32;
type Decode = Option<extern "C" fn(usize, f64, f64, f64, Emit, usize) -> i32>;

#[derive(Clone, Copy)]
struct Failure(i32, u32);
impl From<i32> for Failure {
    // 운영체제 코드가 없는 네이티브 상태를 그대로 전달합니다.
    fn from(status: i32) -> Self {
        Self(status, 0)
    }
}
impl From<io::Error> for Failure {
    // 캐시 파일 작업의 오류에 Windows 상태를 함께 보존합니다.
    fn from(error: io::Error) -> Self {
        Self(IO, error.raw_os_error().unwrap_or(31) as u32)
    }
}
impl From<windows::core::Error> for Failure {
    // 디스크 공간과 임시 파일 생성에 실패한 시스템 코드를 전달합니다.
    fn from(error: windows::core::Error) -> Self {
        Self(IO, error.code().0 as u32 & 0xffff)
    }
}

#[derive(Clone, Copy)]
struct Callbacks {
    fingerprint: ReadFingerprint,
    cancel: Cancel,
    context: usize,
}
impl Callbacks {
    // 타일·디스크 레코드 경계에서 요청의 취소 상태를 확인합니다.
    fn check(self) -> Result<()> {
        Ok(check_cancel(self.cancel, self.context)?)
    }

    // 기존 미리보기 키를 캐시 경로에 쓸 소문자 16진수로 받습니다.
    fn fingerprint(self) -> Result<Fingerprint> {
        self.check()?;
        let mut bytes = [0; 64];
        status(self.fingerprint.ok_or(INVALID)?(
            self.context,
            bytes.as_mut_ptr(),
        ))?;
        if !bytes.iter().all(u8::is_ascii_hexdigit) || bytes.iter().any(u8::is_ascii_uppercase) {
            return Err(INVALID.into());
        }
        Ok(bytes)
    }

    // 기존 원본 지문과 다른 결과는 공개하거나 반환하지 않습니다.
    fn verify(self, expected: &Fingerprint) -> Result<()> {
        if self.fingerprint()? != *expected {
            return Err(SOURCE_CHANGED.into());
        }
        self.check()
    }
}

struct Source<'a> {
    audio: &'a [u16],
    offset: f64,
    callbacks: Callbacks,
    injected_decoder: Decode,
}

type Receive<'a> = dyn FnMut(&[Record]) -> Result<()> + Send + 'a;
struct DecodeOutput<'a> {
    receive: &'a mut Receive<'a>,
    failure: Option<Failure>,
}
struct DecodeContext<'a> {
    callbacks: Callbacks,
    output: Mutex<DecodeOutput<'a>>,
}

impl Source<'_> {
    // 제품에서는 Rust 디코더가 집계 묶음을 타일 작성기나 화면 열에 직접 보냅니다.
    fn decode(
        &self,
        start: f64,
        end: f64,
        bin_seconds: f64,
        mut receive: impl FnMut(&[Record]) -> Result<()> + Send,
    ) -> Result<()> {
        let context = DecodeContext {
            callbacks: self.callbacks,
            output: Mutex::new(DecodeOutput {
                receive: &mut receive,
                failure: None,
            }),
        };
        let pointer = &context as *const DecodeContext<'_> as usize;
        let code = if let Some(injected) = self.injected_decoder {
            injected(
                self.callbacks.context,
                start,
                end,
                bin_seconds,
                receive_records,
                pointer,
            )
        } else {
            let request = WaveRequest {
                start,
                end,
                offset: self.offset,
                bin_seconds,
            };
            unsafe {
                ezshot_wave_file(
                    self.audio.as_ptr(),
                    self.audio.len(),
                    request,
                    1,
                    Some(receive_records),
                    Some(decode_cancelled),
                    pointer,
                )
            }
        };
        let output = context.output.into_inner().map_err(|_| PANIC)?;
        if let Some(failure) = output.failure {
            return Err(failure);
        }
        status(if self.injected_decoder.is_none() && code == INVALID {
            BAD_AUDIO
        } else {
            code
        })
    }
}

// 빌린 디코딩 컨텍스트에서 관리 취소 상태를 찾습니다.
extern "C" fn decode_cancelled(pointer: usize) -> i32 {
    let callbacks = unsafe { &*(pointer as *const DecodeContext<'_>) }.callbacks;
    callbacks
        .cancel
        .map_or(0, |cancel| cancel(callbacks.context))
}

// 완료된 한 묶음을 받아 첫 오류와 해당 시스템 코드를 보존합니다.
extern "C" fn receive_records(pointer: usize, records: *const Record, length: usize) -> i32 {
    boundary(|| {
        let context = unsafe { &*(pointer as *const DecodeContext<'_>) };
        let records = unsafe { slice(records, length)? };
        let mut output = context.output.lock().map_err(|_| PANIC)?;
        if let Some(failure) = output.failure {
            return Err(failure.0);
        }
        let result = context
            .callbacks
            .check()
            .and_then(|()| (output.receive)(records));
        result.map_err(|failure| {
            output.failure = Some(failure);
            failure.0
        })
    })
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Request {
    pub duration: f64,
    pub start: f64,
    pub end: f64,
    pub audio_offset: f64,
    pub detailed: u32,
    pub has_audio: u32,
}

#[derive(Clone, Copy)]
struct Grid {
    start: f64,
    end: f64,
    column_seconds: f64,
}
impl Request {
    // 화면 열 수와 시간 범위를 검사하고 모든 열이 공유할 간격을 계산합니다.
    fn grid(self, columns: usize) -> Result<Grid> {
        if !(1..=MAX_COLUMNS).contains(&columns)
            || !(0.0..=MAX_DURATION).contains(&self.duration)
            || !self.start.is_finite()
            || !self.end.is_finite()
            || !self.audio_offset.is_finite()
            || self.start < 0.0
            || self.end <= self.start
            || self.end > self.duration + MIN_RESOLUTION
            || self.detailed > 1
            || self.has_audio > 1
        {
            return Err(INVALID.into());
        }
        let column_seconds = (self.end - self.start) / columns as f64;
        if column_seconds <= 0.0 {
            return Err(INVALID.into());
        }
        Ok(Grid {
            start: self.start,
            end: self.end,
            column_seconds,
        })
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Bin {
    pub minimum: f32,
    pub maximum: f32,
    pub rms: f32,
}

// 부호가 있는 영과 표본별 누적 에너지를 보존하여 두 시간 구간을 합칩니다.
fn merge(left: Statistics, right: Statistics) -> Result<Statistics> {
    let minimum = if right.minimum < left.minimum
        || (left.minimum == 0.0 && right.minimum == 0.0 && right.minimum.is_sign_negative())
    {
        right.minimum
    } else {
        left.minimum
    };
    let maximum = if right.maximum > left.maximum
        || (left.maximum == 0.0 && right.maximum == 0.0 && right.maximum.is_sign_positive())
    {
        right.maximum
    } else {
        left.maximum
    };
    Ok(Statistics {
        minimum,
        maximum,
        square_sum: left.square_sum + right.square_sum,
        count: left.count.checked_add(right.count).ok_or(BAD_CACHE)?,
    })
}

// 원본 표본 수에 비례하는 제곱평균제곱근을 화면 표시 값으로 내보냅니다.
fn to_bin(value: Statistics) -> Bin {
    Bin {
        minimum: value.minimum,
        maximum: value.maximum,
        rms: if value.count == 0 {
            0.0
        } else {
            (value.square_sum / value.count as f64).sqrt() as f32
        },
    }
}

// 경로는 Windows UTF-16을 그대로 보존하고 캐시 루트에는 절대 경로만 허용합니다.
fn directory(text: &[u16]) -> Result<PathBuf> {
    if text.is_empty() || text.contains(&0) {
        return Err(INVALID.into());
    }
    let result = PathBuf::from(OsString::from_wide(text));
    if !result.is_absolute() {
        return Err(INVALID.into());
    }
    Ok(result)
}

// 디스크 파일명은 기존 지문·타일 번호·형식 버전을 그대로 사용합니다.
fn tile_name(fingerprint: &Fingerprint, tile: Option<u64>) -> Result<String> {
    let fingerprint = std::str::from_utf8(fingerprint).map_err(|_| INVALID)?;
    Ok(match tile {
        Some(index) => format!("{fingerprint}.tile-{index}.wave-v5"),
        None => format!("{fingerprint}.wave-summary-v5"),
    })
}

// 상세 요청은 가시 60초 타일만 열고 1ms보다 짧은 열은 원본에서 바로 집계합니다.
fn read_slice(
    root: PathBuf,
    request: Request,
    grid: Grid,
    output: &mut [Bin],
    source: Source<'_>,
) -> Result<()> {
    let callbacks = source.callbacks;
    callbacks.check()?;
    if request.has_audio == 0 {
        output.fill(Bin::default());
        return Ok(());
    }

    let root = cache::Guard::acquire(&root, true, callbacks)?;
    let fingerprint = callbacks.fingerprint()?;
    let mut columns = Vec::new();
    columns
        .try_reserve_exact(output.len())
        .map_err(|_| ALLOCATION)?;
    columns.resize(output.len(), Statistics::default());

    if request.detailed == 0 {
        let resolution = MIN_RESOLUTION.max(request.duration / 1024.0);
        let path = root.path.join(tile_name(&fingerprint, None)?);
        let tile = cache::Tile::new(0.0, request.duration, resolution)?;
        cache::accumulate(&path, tile, grid, &mut columns, &source, &fingerprint)?;
    } else if grid.column_seconds < MIN_RESOLUTION {
        source.decode(grid.start, grid.end, grid.column_seconds, |records| {
            for record in records {
                let index = usize::try_from(record.index).map_err(|_| INVALID)?;
                if let Some(value) = columns.get_mut(index) {
                    *value = record.value;
                }
            }
            Ok(())
        })?;
    } else {
        let first = (grid.start / TILE_SECONDS).floor() as u64;
        let end = (grid.end.min(request.duration) / TILE_SECONDS).ceil() as u64;
        for index in first..end {
            callbacks.check()?;
            let start = index as f64 * TILE_SECONDS;
            let end = request.duration.min(start + TILE_SECONDS);
            let path = root.path.join(tile_name(&fingerprint, Some(index))?);
            let tile = cache::Tile::new(start, end, MIN_RESOLUTION)?;
            cache::accumulate(&path, tile, grid, &mut columns, &source, &fingerprint)?;
        }
    }

    callbacks.verify(&fingerprint)?;
    for (output, value) in output.iter_mut().zip(columns) {
        *output = to_bin(value);
    }
    Ok(())
}

// 관리 콜백과 파일 디코더의 오류 상태를 같은 결과 형식으로 변환합니다.
fn status(code: i32) -> Result<()> {
    if code == 0 { Ok(()) } else { Err(code.into()) }
}

// 파일 작업의 추가 시스템 코드를 호출자에게 기록합니다.
fn finish(result: Result<()>, os_error: &mut u32) -> std::result::Result<(), i32> {
    result.map_err(|Failure(status, error)| {
        *os_error = error;
        status
    })
}

// 고정 출력에 화면 열을 기록하고 파일과 콜백을 동기 호출 안에서 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_tiles_slice(
    root: Range<u16>,
    audio: Range<u16>,
    request: Request,
    output: *mut Bin,
    columns: usize,
    fingerprint: ReadFingerprint,
    injected_decoder: Decode,
    cancel: Cancel,
    context: usize,
    os_error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(os_error) {
            return Err(INVALID);
        }
        let os_error = unsafe { &mut *os_error };
        *os_error = 0;
        let result = (|| {
            let grid = request.grid(columns)?;
            let audio = unsafe { audio.read()? };
            if request.has_audio == 1
                && (fingerprint.is_none() || (injected_decoder.is_none() && audio.is_empty()))
            {
                return Err(INVALID.into());
            }
            let root = directory(unsafe { root.read()? })?;
            let output = unsafe { std::slice::from_raw_parts_mut(output, columns) };
            let callbacks = Callbacks {
                fingerprint,
                cancel,
                context,
            };
            let source = Source {
                audio,
                offset: request.audio_offset,
                callbacks,
                injected_decoder,
            };
            read_slice(root, request, grid, output, source)
        })();
        finish(result, os_error)
    })
}

// 직접 정리 요청도 타일 읽기·공개와 같은 캐시 폴더의 작업 순서를 따릅니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_tiles_trim(
    root: Range<u16>,
    protected: Range<u16>,
    reserve: u64,
    limit: u64,
    os_error: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(os_error) {
            return Err(INVALID);
        }
        let os_error = unsafe { &mut *os_error };
        *os_error = 0;
        let result = (|| {
            let root = directory(unsafe { root.read()? })?;
            let protected = unsafe { protected.read()? };
            let protected = if protected.is_empty() {
                None
            } else {
                Some(directory(protected)?)
            };
            let callbacks = Callbacks {
                fingerprint: None,
                cancel: None,
                context: 0,
            };
            let root = cache::Guard::acquire(&root, false, callbacks)?;
            let file = protected
                .as_ref()
                .filter(|path| {
                    path.parent()
                        .and_then(|parent| parent.canonicalize().ok())
                        .as_ref()
                        == Some(&root.path)
                })
                .and_then(|path| path.file_name());
            cache::trim(&root.path, reserve, file, limit, callbacks)
        })();
        finish(result, os_error)
    })
}

// 주입 디코더의 표본 누적 도우미를 기존 Rust 집계와 연결합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_statistics_add(
    mut value: Statistics,
    sample: f32,
    output: *mut Statistics,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        value.add(sample)?;
        unsafe { *output = value };
        Ok(())
    })
}

// 주입 디코더와 검사의 병합 결과에 제품 타일과 동일한 연산을 적용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_statistics_merge(
    left: Statistics,
    right: Statistics,
    output: *mut Statistics,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe { *output = merge(left, right).map_err(|failure| failure.0)? };
        Ok(())
    })
}

// 누적 통계를 화면 표시 구조로 바꿉니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_statistics_bin(value: Statistics, output: *mut Bin) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe { *output = to_bin(value) };
        Ok(())
    })
}
