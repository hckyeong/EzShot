use super::{Settings, gdi::Capture, gpu, transform::Encoder};
use crate::{Cancel, INVALID, boundary, check_cancel};
use std::path::PathBuf;
use std::sync::atomic::AtomicBool;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Options {
    pub encoding: Settings,
    pub left: i32,
    pub top: i32,
    pub width: u32,
    pub height: u32,
    pub cursor: u32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Default)]
pub struct Outcome {
    pub frames: u64,
    pub started: i64,
    pub duration: i64,
    pub stage: u32,
    pub reserved: u32,
}
type Progress = Option<extern "C" fn(i64, u64, i64, usize) -> i32>;

// 단조 시계의 경과 시간을 프레임 번호로 바꾸며 놓친 프레임을 대기열에 쌓지 않습니다.
fn frame_index(elapsed: Duration, fps: u32) -> Result<u64, i32> {
    u64::try_from(elapsed.as_nanos() * fps as u128 / 1_000_000_000).map_err(|_| INVALID)
}

// 녹화와 오디오 동기화에 사용할 실제 시각을 100나노초 단위로 반환합니다.
fn ticks(elapsed: Duration) -> Result<i64, i32> {
    i64::try_from(elapsed.as_nanos() / 100).map_err(|_| INVALID)
}

// 화면 캡처·인코딩·중지까지 한 전용 스레드에서 처리하고 파일을 닫은 뒤 반환합니다.
fn record(
    options: Options,
    path: PathBuf,
    progress: Progress,
    stop: Cancel,
    context: usize,
    outcome: &mut Outcome,
) -> Result<(), i32> {
    options.encoding.validate()?;
    if options.cursor > 1
        || options.reserved != 0
        || options.width == 0
        || options.height == 0
        || options.width > 8192
        || options.height > 8192
        || options.encoding.width != options.width.div_ceil(2) * 2
        || options.encoding.height != options.height.div_ceil(2) * 2
    {
        return Err(INVALID);
    }
    outcome.stage = 4;
    if path.exists() {
        return Err(0x80070050u32 as i32);
    }
    outcome.stage = 1;
    let _runtime = super::super::decoder::Runtime::start()?;
    check_cancel(stop, context)?;
    // GPU 입력을 지원하지 않는 장치·화면 구성은 기존 녹화 방식으로 시작합니다.
    if let Ok(capture) = gpu::Capture::open(options)
        && let Ok(encoder) =
            Encoder::open_device(options.encoding, path.clone(), Some(&capture.device))
    {
        let result = capture_loop(
            options,
            Source::Gpu(Box::new(capture)),
            encoder,
            progress,
            stop,
            context,
            outcome,
        );
        if result.is_ok() || outcome.frames > 0 || path.exists() || outcome.stage == 4 {
            return result;
        }
        check_cancel(stop, context)?;
        *outcome = Outcome::default();
    }
    outcome.stage = 3;
    let capture = Capture::open(
        options.left,
        options.top,
        options.width,
        options.height,
        options.cursor != 0,
    )?;
    outcome.stage = 2;
    let encoder = Encoder::open(options.encoding, path)?;
    check_cancel(stop, context)?;
    capture_loop(
        options,
        Source::Cpu(capture),
        encoder,
        progress,
        stop,
        context,
        outcome,
    )
}

enum Source {
    Gpu(Box<gpu::Capture>),
    Cpu(Capture),
}

// GPU·호환 경로에 동일한 실제 시계, 종료 확인과 MKV 최종화 규칙을 적용합니다.
fn capture_loop(
    options: Options,
    mut capture: Source,
    mut encoder: Encoder,
    progress: Progress,
    stop: Cancel,
    context: usize,
    outcome: &mut Outcome,
) -> Result<(), i32> {
    let mut last_frame = Instant::now();
    // UI 중지는 다음 캡처를 막고 이미 입력한 표본은 정상 배출합니다.
    let cancel = AtomicBool::new(false);
    let mut clock = None;
    let mut next = 0;
    let mut notified = None;
    let result = (|| {
        loop {
            if stop.is_some_and(|callback| callback(context) != 0) {
                break;
            }
            if let Some(start) = clock {
                let start: Instant = start;
                let due = Duration::from_nanos(
                    (next as u128 * 1_000_000_000).div_ceil(options.encoding.fps as u128) as u64,
                );
                if let Some(wait) = due.checked_sub(start.elapsed()) {
                    std::thread::sleep(wait.min(Duration::from_millis(5)));
                    continue;
                }
            }
            let stamp = Instant::now();
            let utc = SystemTime::now();
            outcome.stage = 2;
            encoder.poll()?;
            outcome.stage = 3;
            let surface = match &mut capture {
                Source::Gpu(gpu) => match gpu.frame()? {
                    Some(sample) => Some(sample),
                    None => {
                        if last_frame.elapsed() > Duration::from_secs(3) {
                            return Err(0x800705b4u32 as i32);
                        }
                        std::thread::sleep(Duration::from_millis(2));
                        continue;
                    }
                },
                Source::Cpu(_) => None,
            };
            let start = *clock.get_or_insert(stamp);
            if outcome.started == 0 {
                outcome.started = ticks(utc.duration_since(UNIX_EPOCH).map_err(|_| INVALID)?)?;
            }
            let index = frame_index(stamp.duration_since(start), options.encoding.fps)?;
            let written = match (&mut capture, surface) {
                (Source::Gpu(_), Some(sample)) => {
                    outcome.stage = 2;
                    encoder.write_surface(&sample, index, &cancel)
                }
                (Source::Cpu(cpu), _) => {
                    let pixels = cpu.frame()?;
                    outcome.stage = 2;
                    encoder.write_at(pixels, index, &cancel)
                }
                _ => return Err(INVALID),
            };
            last_frame = Instant::now();
            outcome.stage = encoder.failure_stage();
            outcome.frames = encoder.frames();
            written?;
            next = index.checked_add(1).ok_or(INVALID)?;
            outcome.duration = ticks(start.elapsed())?;
            if notified != Some(outcome.frames) {
                let status =
                    progress.unwrap()(outcome.started, outcome.frames, outcome.duration, context);
                if status != 0 {
                    return Err(status);
                }
                notified = Some(outcome.frames);
            }
        }
        Ok(())
    })();
    if let Some(start) = clock {
        outcome.duration = ticks(start.elapsed())?;
    }
    // 캡처 실패도 입력된 프레임을 배출한 뒤 원래 오류와 단계로 보고합니다.
    let failed_stage = outcome.stage;
    outcome.stage = 5;
    let finalized = if clock.is_some() {
        encoder.finish_at(&cancel, outcome.duration).map(|_| ())
    } else {
        Ok(())
    };
    outcome.frames = encoder.frames();
    if let Err(error) = result {
        outcome.stage = failed_stage;
        return Err(error);
    }
    finalized?;
    outcome.stage = 0;
    Ok(())
}

// 화면 픽셀은 Rust 내부에 유지하고 진행·중지 상태만 관리 코드와 교환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_screen_record(
    options: Options,
    file: *const u16,
    length: usize,
    progress: Progress,
    stop: Cancel,
    context: usize,
    outcome: *mut Outcome,
) -> i32 {
    boundary(|| {
        if outcome.is_null() || !(outcome as usize).is_multiple_of(8) {
            return Err(INVALID);
        }
        let outcome = unsafe { &mut *outcome };
        *outcome = Outcome {
            stage: 1,
            ..Default::default()
        };
        if progress.is_none()
            || stop.is_none()
            || file.is_null()
            || !(file as usize).is_multiple_of(2)
            || !(1..=32767).contains(&length)
        {
            return Err(INVALID);
        }
        check_cancel(stop, context)?;
        let words = unsafe { std::slice::from_raw_parts(file, length) };
        if words.contains(&0) {
            return Err(INVALID);
        }
        let path = PathBuf::from(String::from_utf16(words).map_err(|_| INVALID)?);
        if !path.is_absolute() {
            return Err(INVALID);
        }
        record(options, path, progress, stop, context, outcome)
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::os::windows::ffi::OsStrExt;

    struct TestFile(PathBuf);
    impl Drop for TestFile {
        // 이 검사에서 만든 합성 영상 한 개만 정리합니다.
        fn drop(&mut self) {
            let _ = std::fs::remove_file(&self.0);
        }
    }

    // 인코딩 지연으로 놓친 슬롯을 생략해도 실제 녹화 시간이 줄지 않는지 확인합니다.
    #[test]
    fn late_capture_keeps_wall_clock_slots() {
        let samples = [0, 34, 118, 1200, 1210];
        let indices: Vec<_> = samples
            .into_iter()
            .map(|ms| frame_index(Duration::from_millis(ms), 30).unwrap())
            .collect();
        assert_eq!(indices, [0, 1, 3, 36, 36]);
        assert_eq!(ticks(Duration::from_millis(1210)), Ok(12_100_000));
    }

    // 실제 인코더·MKV·디코더를 거쳐도 빠진 슬롯과 마지막 화면 유지 시간이 보존되는지 확인합니다.
    #[test]
    fn encoder_keeps_skipped_slots_and_stop_time() {
        let _runtime = crate::media::decoder::Runtime::start().unwrap();
        let mask = super::super::transform::available().unwrap();
        let slots = [0, 1, 2, 3, 4, 12, 13, 14, 30, 31, 32];
        for kind in 0..4 {
            if mask & (1 << kind) == 0 {
                continue;
            }
            let id = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let file = TestFile(std::env::temp_dir().join(format!(
                "EzShot-clock-{}-{id}-{kind}.mkv",
                std::process::id()
            )));
            let settings = Settings {
                width: 160,
                height: 96,
                fps: 30,
                bitrate: 4_000_000,
                maximum: 50_000_000,
                quality: 75,
                gop: 15,
                kind,
                mode: 1,
                reserved: 0,
            };
            let pixels = vec![0; 160 * 96 * 4];
            let cancel = AtomicBool::new(false);
            {
                let mut encoder = Encoder::open(settings, file.0.clone()).unwrap();
                for slot in slots {
                    encoder.write_at(&pixels, slot, &cancel).unwrap();
                }
                assert_eq!(
                    encoder.finish_at(&cancel, 15_000_000).unwrap(),
                    slots.len() as u64
                );
            }
            let path = file.0.as_os_str().encode_wide().chain(Some(0)).collect();
            let reader = crate::media::MediaReader::open(path, true, true, None, 0).unwrap();
            assert!(
                (reader.info.duration - 15_000_000).abs() < 20_000,
                "인코더 {kind}: {}",
                reader.info.duration
            );
            for slot in slots {
                let frame = reader.read(None, None, 0).unwrap().unwrap();
                let expected = (slot * 10_000_000 / 30) as i64;
                assert!(
                    (frame.timestamp - expected).abs() <= 10_000,
                    "인코더 {kind}, 슬롯 {slot}: {} != {expected}",
                    frame.timestamp
                );
            }
            assert!(reader.read(None, None, 0).unwrap().is_none());
        }
    }
}
