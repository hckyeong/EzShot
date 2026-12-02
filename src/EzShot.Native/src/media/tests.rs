use super::*;

// 지정된 로컬 표본의 절대 경로를 널 종료 UTF-16으로 준비합니다.
pub(super) fn sample(name: &str) -> Vec<u16> {
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").expect("미디어 표본 폴더가 필요합니다.");
    let path = std::path::Path::new(&root).join(name);
    assert!(path.is_file(), "표본 파일이 없습니다: {}", path.display());
    let mut text: Vec<u16> = path.to_str().unwrap().encode_utf16().collect();
    text.push(0);
    text
}

// MP4와 녹화 MKV의 원본 정보를 읽고 앞·중간·순차 프레임을 검증합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES로 지정한 로컬 미디어 표본이 필요합니다."]
fn local_media_metadata_and_frames() {
    for (name, width, height, fps, audio) in [
        ("embedded.mp4", 854, 480, 24, true),
        ("silent.mp4", 320, 240, 60, false),
        ("capture-h264.mkv", 640, 360, 30, false),
    ] {
        let reader = MediaReader::open(sample(name), true, false, None, 0)
            .unwrap_or_else(|code| panic!("{name} 열기 실패: {code:#x}"));
        assert_eq!((reader.info.width, reader.info.height), (width, height));
        assert_eq!(reader.info.fps_numerator / reader.info.fps_denominator, fps);
        assert_eq!(reader.info.has_audio != 0, audio);
        assert!(reader.info.duration > 0);
        for (label, ticks) in [("first", 0), ("middle", reader.info.duration / 2)] {
            let frame = reader
                .read(Some(ticks), None, 0)
                .unwrap()
                .expect("지정한 시각의 프레임이 없습니다.");
            assert!(frame.timestamp >= ticks);
            assert!(frame.timestamp - ticks < 10_000_000 / fps as i64 + 10_000);
            assert_eq!(frame.pixels.len(), width as usize * height as usize * 4);
            assert!(frame.pixels.as_chunks::<4>().0.iter().all(|p| p[3] == 255));
            if let Some(root) = std::env::var_os("EZSHOT_MEDIA_OUTPUT") {
                let path = std::path::Path::new(&root).join(format!("{name}.{label}.bgra"));
                std::fs::write(path, &frame.pixels).unwrap();
            }
            let next = reader.read(None, None, 0).unwrap().unwrap();
            assert!(next.timestamp > frame.timestamp);
        }
        assert!(
            reader
                .read(Some(reader.info.duration + 10_000_000), None, 0)
                .unwrap()
                .is_none()
        );
    }
}

// 잘못된 포인터·길이·출력 겹침은 미디어 API를 부르기 전에 거절합니다.
#[test]
fn abi_rejects_invalid_buffers() {
    let mut info = MediaInfo::default();
    let path = [65u16, 0];
    unsafe {
        assert_eq!(
            ezshot_media_probe(std::ptr::null(), 1, None, 0, &mut info),
            INVALID
        );
        assert_eq!(
            ezshot_media_probe(path.as_ptr(), 2, None, 0, &mut info),
            INVALID
        );
        assert_eq!(
            ezshot_media_probe(path.as_ptr(), 32768, None, 0, &mut info),
            INVALID
        );
        assert_eq!(
            ezshot_media_probe(path.as_ptr(), 1, None, 0, std::ptr::null_mut()),
            INVALID
        );
        assert_eq!(ezshot_media_close(std::ptr::null_mut()), INVALID);
    }
}

// 동시에 빌린 프레임이 겹치지 않고 원본 종료 시 재사용 버퍼도 해제되는지 확인합니다.
#[test]
fn pooled_frames_are_distinct_and_released() {
    let pool = Arc::new(Mutex::new(Vec::new()));
    let weak = Arc::downgrade(&pool);
    let first = FramePixels::acquire(&pool, 4096).unwrap();
    let first_pointer = first.as_ptr();
    let second = FramePixels::acquire(&pool, 4096).unwrap();
    assert_ne!(first_pointer, second.as_ptr());
    drop(first);
    let reused = FramePixels::acquire(&pool, 4096).unwrap();
    assert_eq!(first_pointer, reused.as_ptr());
    drop(pool);
    assert!(weak.upgrade().is_some());
    drop(second);
    drop(reused);
    assert!(weak.upgrade().is_none());
}

// 작업 도중 취소를 받은 뒤 같은 디코더에서 정확한 첫 프레임을 다시 읽습니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 4K 표본이 필요합니다."]
fn cancelled_seek_can_be_reused() {
    // 네이티브 대기 중 테스트 소유의 취소 상태만 조회합니다.
    extern "C" fn is_cancelled(context: usize) -> i32 {
        i32::from(unsafe { &*(context as *const AtomicBool) }.load(Ordering::Relaxed))
    }
    let reader = MediaReader::open(sample("seek-2160-h264.mkv"), true, false, None, 0).unwrap();
    let baseline = reader.read(Some(0), None, 0).unwrap().unwrap();
    for _ in 0..3 {
        let cancel = Arc::new(AtomicBool::new(false));
        let flag = cancel.clone();
        let timer = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(3));
            flag.store(true, Ordering::Relaxed);
        });
        let result = reader.read(
            Some(25_000_000),
            Some(is_cancelled),
            Arc::as_ptr(&cancel) as usize,
        );
        timer.join().unwrap();
        assert!(matches!(result, Err(CANCELLED)));
        let frame = reader.read(Some(0), None, 0).unwrap().unwrap();
        assert_eq!(frame.timestamp, baseline.timestamp);
        assert_eq!(&*frame.pixels, &*baseline.pixels);
    }
}

// 압축 패킷 직접 디코더에서 운영체제 읽기 경로와 같은 실제 취소 조건을 비교합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 4K MP4 표본이 필요합니다."]
fn packet_seek_cancellation_latency() {
    let _runtime = decoder::Runtime::start().unwrap();
    let mut reader = packet_decoder::PacketDecoder::try_open(
        &sample("seek-2160-h264.mp4"),
        &AtomicBool::new(false),
    )
    .unwrap()
    .unwrap();
    let sequential_start = std::time::Instant::now();
    let mut frame = reader.read(Some(0), &AtomicBool::new(false)).unwrap();
    let mut frames = 0;
    while frame.is_some() {
        frames += 1;
        frame = reader.read(None, &AtomicBool::new(false)).unwrap();
    }
    assert_eq!(frames, 150);
    let sequential_ms = sequential_start.elapsed().as_secs_f64() * 1000.0;
    let mut measurements = Vec::new();
    let baseline = reader
        .read(Some(0), &AtomicBool::new(false))
        .unwrap()
        .unwrap();
    for _ in 0..3 {
        let flag = Arc::new(AtomicBool::new(false));
        let cancel = flag.clone();
        let start = std::time::Instant::now();
        let timer = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(3));
            cancel.store(true, Ordering::Relaxed);
            start.elapsed()
        });
        let result = reader.read(Some(25_000_000), &flag);
        let elapsed = start.elapsed();
        let signal = timer.join().unwrap();
        measurements.push((
            signal.as_secs_f64() * 1000.0,
            elapsed.as_secs_f64() * 1000.0,
        ));
        assert!(matches!(result, Err(CANCELLED)));
        let frame = reader
            .read(Some(0), &AtomicBool::new(false))
            .unwrap()
            .unwrap();
        assert_eq!(&*baseline.pixels, &*frame.pixels);
    }
    if let Some(root) = std::env::var_os("EZSHOT_MEDIA_OUTPUT") {
        let mut rows = format!(
            "전체프레임수,전체처리_ms
{frames},{sequential_ms:.4}
취소신호_ms,취소완료_ms
"
        );
        for (signal, elapsed) in measurements {
            rows.push_str(&format!(
                "{signal:.4},{elapsed:.4}
"
            ));
        }
        std::fs::write(
            std::path::Path::new(&root).join("packet-cancellation.csv"),
            rows,
        )
        .unwrap();
    }
}

// 색 태그·SPS가 있는 AVC도 소스 리더와 대조하며 B 프레임 시각은 별도 비교에서 검사합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 AVC 표본이 필요합니다."]
fn packet_decoder_matches_source_reader() {
    let _runtime = decoder::Runtime::start().unwrap();
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap();
    for name in [
        "capture-h264.mkv",
        "seek-2160-h264.mkv",
        "anamorphic.mp4",
        "color-709.mp4",
        "color-full.mp4",
        "color-tagged-709.mp4",
        "color-tagged-full.mp4",
        "color-709-nocolr.mp4",
        "seek-2160-h264.mp4",
    ] {
        if !std::path::Path::new(&root).join(name).is_file() {
            continue;
        }
        let path = sample(name);
        let mut reference = decoder::Decoder::open(&path, true).unwrap();
        let mut direct = packet_decoder::PacketDecoder::try_open(&path, &AtomicBool::new(false))
            .unwrap()
            .unwrap();
        for ticks in [0, 25_000_000] {
            let a = reference
                .read(Some(ticks), &AtomicBool::new(false))
                .unwrap()
                .unwrap();
            let b = direct
                .read(Some(ticks), &AtomicBool::new(false))
                .unwrap()
                .unwrap();

            let sum: u64 = a
                .pixels
                .iter()
                .zip(b.pixels.iter())
                .map(|(x, y)| x.abs_diff(*y) as u64)
                .sum();
            assert!(
                (a.timestamp - b.timestamp).abs() <= 1,
                "{name} {ticks}: 시각 차이"
            );
            assert_eq!(sum, 0, "{name} {ticks}: 픽셀 차이 합계 {sum}");
        }
    }
}

// 직접 헤더 조회와 운영체제 조회의 값·해제 결과를 비교하고 교차 순서로 시간을 기록합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 MP4·MKV 표본이 필요합니다."]
fn container_probe_matches_source_reader() {
    let _runtime = decoder::Runtime::start().unwrap();
    let mut rows = String::from(
        "파일,반복,직접조회_ms,운영체제조회_ms
",
    );
    for name in [
        "rotated-avc90.mp4",
        "rotated-avc270.mp4",
        "color-709.mp4",
        "bframes-mf.mp4",
        "capture-h264.mkv",
        "bframes-mf.mkv",
        "seek-2160-h264.mkv",
    ] {
        if !std::path::Path::new(&std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap())
            .join(name)
            .exists()
        {
            continue;
        }
        let path = sample(name);
        for index in 0..10 {
            let direct = || {
                let start = std::time::Instant::now();
                let reader = MediaReader::open(path.clone(), false, false, None, 0).unwrap();
                let info = reader.info;
                drop(reader);
                (info, start.elapsed().as_secs_f64() * 1000.0)
            };
            let reference = || {
                let start = std::time::Instant::now();
                let reader = decoder::Decoder::open(&path, false).unwrap();
                let info = reader.info;
                drop(reader);
                (info, start.elapsed().as_secs_f64() * 1000.0)
            };
            let (direct, reference) = if index % 2 == 0 {
                (direct(), reference())
            } else {
                let r = reference();
                (direct(), r)
            };
            let (a, b) = (direct.0, reference.0);
            assert_eq!(
                (
                    a.width,
                    a.height,
                    a.duration,
                    a.aspect_numerator,
                    a.aspect_denominator,
                    a.rotation,
                    a.has_audio
                ),
                (
                    b.width,
                    b.height,
                    b.duration,
                    b.aspect_numerator,
                    b.aspect_denominator,
                    b.rotation,
                    b.has_audio
                ),
                "{name}: 메타데이터 차이"
            );
            let rate_a = a.fps_numerator as f64 / a.fps_denominator as f64;
            let rate_b = b.fps_numerator as f64 / b.fps_denominator as f64;
            assert!((rate_a - rate_b).abs() < 0.0001, "{name}: 프레임률 차이");
            rows.push_str(&format!(
                "{name},{index},{:.4},{:.4}
",
                direct.1, reference.1
            ));
        }
        let direct = packet_decoder::PacketDecoder::probe(&path, &AtomicBool::new(false), false)
            .unwrap()
            .expect("직접 헤더 조회가 사용되지 않았습니다.");
        assert!(direct.duration > 0);
        assert!(matches!(
            MediaReader::open(path, false, false, Some(always_cancel), 0),
            Err(CANCELLED)
        ));
    }
    if let Some(output) = std::env::var_os("EZSHOT_MEDIA_OUTPUT") {
        std::fs::write(
            std::path::Path::new(&output).join("container-probe.csv"),
            rows,
        )
        .unwrap();
    }
}

// 사전에 취소된 조회가 파일이나 디코더를 열지 않는지 검사합니다.
extern "C" fn always_cancel(_: usize) -> i32 {
    1
}

// 확장자가 바뀌어도 실제 컨테이너를 식별하고 같은 첫 프레임을 반환하는지 검사합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 MP4·MKV 표본이 필요합니다."]
fn packet_detection_uses_file_content() {
    for (name, extension) in [("capture-h264.mkv", "mp4"), ("color-709.mp4", "mkv")] {
        let original = sample(name);
        let original_path =
            std::path::PathBuf::from(String::from_utf16(&original[..original.len() - 1]).unwrap());
        let directory = original_path.parent().unwrap();
        let target = directory.join(format!("확장자 검사-{}.{extension}", std::process::id()));
        let mut out = std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&target)
            .unwrap();
        std::io::copy(&mut std::fs::File::open(&original_path).unwrap(), &mut out).unwrap();
        drop(out);
        struct Cleanup(std::path::PathBuf);
        impl Drop for Cleanup {
            // 이름을 바꾼 비교 표본만 검사 종료 시 제거합니다.
            fn drop(&mut self) {
                let _ = std::fs::remove_file(&self.0);
            }
        }
        let _cleanup = Cleanup(target.clone());
        let mut renamed: Vec<u16> = target.to_str().unwrap().encode_utf16().collect();
        renamed.push(0);
        let reference = MediaReader::open(original, true, false, None, 0).unwrap();
        let alternate = MediaReader::open(renamed.clone(), true, false, None, 0)
            .unwrap_or_else(|code| panic!("{name}: 이름 변경 후 실패 {code:#x}"));
        let a = reference.read(Some(0), None, 0).unwrap().unwrap();
        let b = alternate.read(Some(0), None, 0).unwrap().unwrap();
        assert_eq!(a.timestamp, b.timestamp);
        assert_eq!(&*a.pixels, &*b.pixels);
        assert!(
            packet_decoder::PacketDecoder::probe(&renamed, &AtomicBool::new(false), false)
                .unwrap()
                .is_some()
        );
    }
}
