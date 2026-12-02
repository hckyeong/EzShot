use super::*;
use crate::container::matroska::MatroskaReader;
use std::os::windows::process::CommandExt;
use std::process::Command;

// 비교 프로세스가 사용자 화면에 별도 콘솔을 만들지 않도록 생성 옵션을 고정합니다.
fn reference_command(path: &std::ffi::OsStr) -> Command {
    let mut command = Command::new(path);
    command.creation_flags(0x08000000);
    command
}

// 실제 MKV 패킷을 자체 디코딩하여 기존 FFmpeg의 무손실 원본 평면과 프레임별로 대조합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 FFV1 표본과 EZSHOT_REFERENCE_FFMPEG가 필요합니다."]
fn ffv1_original_planes_match_reference() {
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap();
    let ffmpeg = std::env::var_os("EZSHOT_REFERENCE_FFMPEG").unwrap();
    let cancel = AtomicBool::new(false);
    let cases =
        std::fs::read_to_string(std::path::Path::new(&root).join("ffv1-cases.tsv")).unwrap();
    let cases = format!("crop-pattern-ffv1.mkv\tyuv444p\t8\t0\n{cases}");
    for row in cases.lines() {
        let fields: Vec<_> = row.split('\t').collect();
        let (name, format) = (fields[0], fields[1]);
        let bits: u32 = fields[2].parse().unwrap();
        let packed = fields[3] == "1";
        let path = std::path::Path::new(&root).join(name);
        let mut reader = MatroskaReader::open(&path, &cancel).unwrap();
        let track = reader.track();
        assert_eq!(track.codec, "V_FFV1");
        let mut decoder = Decoder::new(
            track.width as usize,
            track.height as usize,
            &track.configuration,
        )
        .unwrap();
        decoder.parallel = Some(!track.configuration.is_empty());
        let output = reference_command(&ffmpeg)
            .args(["-hide_banner", "-loglevel", "error", "-nostdin", "-i"])
            .arg(&path)
            .args([
                "-map", "0:v:0", "-pix_fmt", format, "-f", "rawvideo", "pipe:1",
            ])
            .output()
            .unwrap();
        assert!(
            output.status.success(),
            "{}",
            String::from_utf8_lossy(&output.stderr)
        );
        let mut offset = 0;
        let mut count = 0;
        let mut packet = Vec::new();
        while reader.read_packet(&mut packet, &cancel).unwrap().is_some() {
            let frame = decoder
                .decode(&packet, &cancel)
                .unwrap_or_else(|error| panic!("{name}, {count}: {error}"));
            assert_eq!(frame.bits, bits);
            let pixels: Vec<u16> = if packed {
                (0..frame.planes[0].pixels.len())
                    .flat_map(|i| frame.planes.iter().map(move |plane| plane.pixels[i]))
                    .collect()
            } else {
                frame
                    .planes
                    .into_iter()
                    .flat_map(|plane| plane.pixels)
                    .collect()
            };
            for value in pixels {
                let reference = if bits == 8 {
                    output.stdout[offset] as u16
                } else {
                    u16::from_le_bytes([output.stdout[offset], output.stdout[offset + 1]])
                };
                assert_eq!(value, reference, "{name}, 프레임 {count}, 위치 {offset}");
                offset += if bits == 8 { 1 } else { 2 };
            }
            count += 1;
        }
        assert_eq!(offset, output.stdout.len());
        assert!(count > 1);
        println!("{name}: {count}프레임, {offset}바이트 완전 일치");
    }
}

// 크기 상한·잘린 범위 부호·키프레임 없는 입력을 공개 디코더 경계에서 거절합니다.
#[test]
fn ffv1_rejects_invalid_input() {
    assert!(Decoder::new(0, 10, &[]).is_err());
    assert!(Decoder::new(32768, 32768, &[]).is_err());
    let mut decoder = Decoder::new(16, 16, &[]).unwrap();
    let cancel = AtomicBool::new(false);
    assert!(decoder.decode(&[], &cancel).is_err());
    assert!(decoder.decode(&[255, 255], &cancel).is_err());
    assert!(decoder.decode(&[0, 0, 0], &cancel).is_err());
}

// 같은 파일의 원본 디코딩 시간을 교차 측정하고 첫 반복을 제외할 수 있도록 원시 값을 저장합니다.
#[test]
#[ignore = "FFV1 1080p·4K 측정 표본과 EZSHOT_MEDIA_OUTPUT 폴더가 필요합니다."]
fn ffv1_decode_benchmark() {
    use std::time::Instant;
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap();
    let ffmpeg = std::env::var_os("EZSHOT_REFERENCE_FFMPEG").unwrap();
    let output = std::env::var_os("EZSHOT_MEDIA_OUTPUT").unwrap();
    let cancel = AtomicBool::new(false);
    let mut report = String::from("원본,반복,엔진,전체_ms,첫프레임_ms,프레임\n");
    for name in ["ffv1-benchmark-1080.mkv", "ffv1-benchmark-2160.mkv"] {
        let path = std::path::Path::new(&root).join(name);
        for iteration in 0..5 {
            let order = if iteration % 2 == 0 {
                [0, 1, 2]
            } else {
                [2, 1, 0]
            };
            for engine in order {
                let start = Instant::now();
                if engine == 0 {
                    let mut reader = MatroskaReader::open(&path, &cancel).unwrap();
                    let track = reader.track();
                    let mut decoder = Decoder::new(
                        track.width as usize,
                        track.height as usize,
                        &track.configuration,
                    )
                    .unwrap();
                    let mut packet = Vec::new();
                    let mut count = 0;
                    let mut first = None;
                    while reader.read_packet(&mut packet, &cancel).unwrap().is_some() {
                        let frame = decoder.decode(&packet, &cancel).unwrap();
                        first.get_or_insert_with(|| start.elapsed());
                        std::hint::black_box(frame);
                        count += 1;
                    }
                    let elapsed = start.elapsed();
                    assert_eq!(count, 12);
                    report.push_str(&format!(
                        "{name},{iteration},Rust,{:.4},{:.4},{count}\n",
                        elapsed.as_secs_f64() * 1000.0,
                        first.unwrap().as_secs_f64() * 1000.0
                    ));
                } else {
                    let threads = if engine == 1 { "1" } else { "0" };
                    let result = reference_command(&ffmpeg)
                        .args([
                            "-hide_banner",
                            "-loglevel",
                            "error",
                            "-nostdin",
                            "-threads",
                            threads,
                            "-i",
                        ])
                        .arg(&path)
                        .args(["-map", "0:v:0", "-an", "-f", "null", "-"])
                        .output()
                        .unwrap();
                    let elapsed = start.elapsed();
                    assert!(
                        result.status.success(),
                        "{}",
                        String::from_utf8_lossy(&result.stderr)
                    );
                    report.push_str(&format!(
                        "{name},{iteration},FFmpeg-{threads},{:.4},,12\n",
                        elapsed.as_secs_f64() * 1000.0
                    ));
                }
            }
        }
    }
    std::fs::write(
        std::path::Path::new(&output).join("ffv1-decode-benchmark.csv"),
        report,
    )
    .unwrap();
}

// 독립 CRC 검산값·잘린 비트·변형 입력을 검사하여 디코더 경계에서 패닉이 새지 않게 합니다.
#[test]
fn ffv1_crc_and_malformed_packets() {
    assert_eq!(slice::crc32(b"123456789", None).unwrap(), 0x89a1897f);
    assert_eq!(slice::crc32(b"", None).unwrap(), 0);
    let mut protected = b"123456789".to_vec();
    protected.extend_from_slice(&0x89a1897fu32.to_be_bytes());
    assert_eq!(slice::crc32(&protected, None).unwrap(), 0);
    assert!(matches!(
        slice::crc32(&protected, Some(&AtomicBool::new(true))),
        Err(Error::Cancelled)
    ));
    let mut seed = 0x9043u64;
    let cancel = AtomicBool::new(false);
    for length in 0..160 {
        for _ in 0..8 {
            let bytes: Vec<_> = (0..length)
                .map(|_| {
                    seed ^= seed << 13;
                    seed ^= seed >> 7;
                    seed ^= seed << 17;
                    seed as u8
                })
                .collect();
            let mut decoder = Decoder::new(4, 3, &[]).unwrap();
            let _ = decoder.decode(&bytes, &cancel);
        }
    }
}

// 실제 CRC 손상·잘린 프레임·취소·탐색 초기화 뒤에 정상 키프레임으로만 복구하는지 검사합니다.
#[test]
#[ignore = "Make-RustFfv1Samples.py의 표본이 필요합니다."]
fn ffv1_corruption_cancel_and_recovery() {
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap();
    let path = std::path::Path::new(&root).join("ffv1-yuv444p-v3-c2-q1-s9-crc1.mkv");
    let cancel = AtomicBool::new(false);
    let mut reader = MatroskaReader::open(&path, &cancel).unwrap();
    let configuration = reader.track().configuration.clone();
    let mut first = Vec::new();
    let mut second = Vec::new();
    assert!(
        reader
            .read_packet(&mut first, &cancel)
            .unwrap()
            .unwrap()
            .keyframe
    );
    assert!(
        !reader
            .read_packet(&mut second, &cancel)
            .unwrap()
            .unwrap()
            .keyframe
    );
    let mut decoder = Decoder::new(73, 49, &configuration).unwrap();
    let reference = decoder.decode(&first, &cancel).unwrap();
    for offset in [0, 2, first.len() / 2, first.len() - 1] {
        let mut damaged = first.clone();
        damaged[offset] ^= 1;
        assert!(decoder.decode(&damaged, &cancel).is_err());
        assert!(decoder.decode(&second, &cancel).is_err());
        let recovered = decoder.decode(&first, &cancel).unwrap();
        for (a, b) in recovered.planes.iter().zip(&reference.planes) {
            assert_eq!(a.pixels, b.pixels);
        }
    }
    for end in [0, 1, 2, first.len() / 2, first.len() - 1] {
        assert!(decoder.decode(&first[..end], &cancel).is_err());
        decoder.decode(&first, &cancel).unwrap();
    }
    decoder.reset();
    assert!(decoder.decode(&second, &cancel).is_err());
    assert!(matches!(
        decoder.decode(&first, &AtomicBool::new(true)),
        Err(Error::Cancelled)
    ));
    decoder.decode(&first, &cancel).unwrap();
    decoder.decode(&second, &cancel).unwrap();
    for offset in [0, 3, configuration.len() / 2, configuration.len() - 1] {
        let mut damaged = configuration.clone();
        damaged[offset] ^= 1;
        assert!(Decoder::new(73, 49, &damaged).is_err());
    }
}

// 실제 큰 영역에서 병렬·직렬 픽셀과 처리 중 취소 뒤의 동일 디코더 복구를 비교합니다.
#[test]
#[ignore = "FFV1 1080p·4K 측정 표본이 필요합니다."]
fn ffv1_parallel_matches_serial_and_cancellation() {
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap();
    let cancel = AtomicBool::new(false);
    for name in ["ffv1-benchmark-1080.mkv", "ffv1-benchmark-2160.mkv"] {
        let mut reader =
            MatroskaReader::open(&std::path::Path::new(&root).join(name), &cancel).unwrap();
        let track = reader.track();
        let mut serial = Decoder::new(
            track.width as usize,
            track.height as usize,
            &track.configuration,
        )
        .unwrap();
        let mut parallel = Decoder::new(
            track.width as usize,
            track.height as usize,
            &track.configuration,
        )
        .unwrap();
        serial.parallel = Some(false);
        parallel.parallel = Some(true);
        let mut packet = Vec::new();
        let mut count = 0;
        let mut first = Vec::new();
        while reader.read_packet(&mut packet, &cancel).unwrap().is_some() {
            if count == 0 {
                first = packet.clone();
            }
            let a = serial.decode(&packet, &cancel).unwrap();
            let b = parallel.decode(&packet, &cancel).unwrap();
            for (a, b) in a.planes.iter().zip(&b.planes) {
                assert_eq!(a.pixels, b.pixels, "{name}, {count}");
            }
            count += 1;
        }
        assert_eq!(count, 12);
        let cancellation = AtomicBool::new(false);
        std::thread::scope(|scope| {
            scope.spawn(|| {
                std::thread::sleep(std::time::Duration::from_millis(5));
                cancellation.store(true, Ordering::Relaxed);
            });
            let started = std::time::Instant::now();
            assert!(matches!(
                parallel.decode(&first, &cancellation),
                Err(Error::Cancelled)
            ));
            assert!(started.elapsed() < std::time::Duration::from_secs(2));
        });
        let a = serial.decode(&first, &cancel).unwrap();
        let b = parallel.decode(&first, &cancel).unwrap();
        for (a, b) in a.planes.iter().zip(&b.planes) {
            assert_eq!(a.pixels, b.pixels);
        }
    }
}
