use super::*;

// 검사에서 사용할 상자 크기를 실제 본문 길이로 기록합니다.
fn atom(kind: &[u8; 4], data: &[u8]) -> Vec<u8> {
    let mut result = Vec::from(((data.len() + 8) as u32).to_be_bytes());
    result.extend_from_slice(kind);
    result.extend_from_slice(data);
    result
}

// 검사 종료나 예외 발생 시에도 합성 파일을 지웁니다.
struct Fixture(std::path::PathBuf);
impl Drop for Fixture {
    // 검사 전용으로 생성한 파일 하나만 정리합니다.
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

// 고유한 이름으로 손상 파일을 만들어 정상 사용자 파일을 덮어쓰지 않습니다.
fn fixture(bytes: &[u8]) -> Fixture {
    use std::io::Write;
    static SEQUENCE: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(0);
    let path = std::env::temp_dir().join(format!(
        "ezshot-mp4-{}-{}.bin",
        std::process::id(),
        SEQUENCE.fetch_add(1, std::sync::atomic::Ordering::Relaxed)
    ));
    let mut file = std::fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&path)
        .unwrap();
    file.write_all(bytes).unwrap();
    Fixture(path)
}

// 과도한 메타데이터·파일 밖 길이·잘린 헤더를 할당이나 패닉 없이 거절합니다.
#[test]
fn malformed_top_level_is_rejected() {
    for bytes in [
        vec![0; 3],
        vec![0, 0, 0, 20, b'm', b'o', b'o', b'v'],
        vec![0, 0, 0, 1, b'm', b'o', b'o', b'v', 0, 0, 0, 0, 0, 0, 0, 8],
    ] {
        let file = fixture(&bytes);
        assert!(matches!(
            Mp4Reader::open(&file.0, &AtomicBool::new(false)),
            Err(Error::Invalid(_))
        ));
    }
    let file = fixture(&atom(b"moof", &[]));
    assert!(matches!(
        Mp4Reader::open(&file.0, &AtomicBool::new(false)),
        Err(Error::Unsupported(_))
    ));
    assert!(matches!(
        Mp4Reader::open(&file.0, &AtomicBool::new(true)),
        Err(Error::Cancelled)
    ));
}

// 틀린 실행 개수와 부호 있는 표시 오프셋을 인공 표본으로 확인합니다.
#[test]
fn timing_tables_validate_runs_and_signed_offsets() {
    let cancel = AtomicBool::new(false);
    let mut samples = vec![Sample::default(); 3];
    let stts = [0u32, 1, 3, 1000]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    tables::decode_times(&stts, &mut samples, 30_000, TimeOffset::default(), &cancel).unwrap();
    assert_eq!(samples[2].decode_ticks, 666_666);
    let ctts = [0x01000000u32, 2, 1, 1000, 2, (-500i32) as u32]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    tables::composition_times(&ctts, &mut samples, 30_000, TimeOffset::default(), &cancel).unwrap();
    assert_eq!(samples[0].presentation_ticks, 333_333);
    assert_eq!(samples[1].presentation_ticks, 166_666);
    let broken = [0u32, 1, 4, 1000]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    assert!(
        tables::decode_times(
            &broken,
            &mut samples,
            30_000,
            TimeOffset::default(),
            &cancel
        )
        .is_err()
    );
}

// 실제 파일의 모든 압축 패킷 위치·시간·키프레임을 독립 도구와 비교합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES와 EZSHOT_REFERENCE_FFMPEG의 비교 표본이 필요합니다."]
fn mp4_packets_match_reference() {
    use std::os::windows::process::CommandExt;
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").expect("미디어 표본 폴더가 필요합니다.");
    let ffmpeg =
        std::env::var_os("EZSHOT_REFERENCE_FFMPEG").expect("비교용 패킷 검사 도구가 필요합니다.");
    let cancel = AtomicBool::new(false);
    let mut cases = vec![
        ("embedded.mp4", 854, 480, 120, 0, (1, 1), true),
        ("silent.mp4", 320, 240, 300, 0, (1, 1), false),
        ("rotated.mp4", 854, 480, 120, 90, (1, 1), true),
        ("anamorphic.mp4", 320, 240, 300, 0, (4, 3), false),
        ("color-709.mp4", 640, 360, 150, 0, (1, 1), false),
        ("color-full.mp4", 640, 360, 150, 0, (1, 1), false),
    ];
    for (name, width, height) in [
        ("seek-1080-h264.mp4", 1920, 1080),
        ("seek-2160-h264.mp4", 3840, 2160),
        ("fractional-h264.mp4", 640, 360),
        ("bframes.mp4", 640, 360),
        ("bframes-mf.mp4", 640, 360),
    ] {
        if Path::new(&root).join(name).is_file() {
            cases.push((name, width, height, 150, 0, (1, 1), false));
        }
    }
    for (name, width, height, count, rotation, aspect, audio) in cases {
        let path = Path::new(&root).join(name);
        let mut reader =
            Mp4Reader::open(&path, &cancel).unwrap_or_else(|error| panic!("{name}: {error}"));
        let track = reader.video();
        assert_eq!(track.samples.len(), count, "{name}");
        assert_eq!(
            (track.descriptions[0].width, track.descriptions[0].height),
            (width, height)
        );
        assert_eq!(track.descriptions[0].aspect, aspect);
        assert_eq!(track.rotation, rotation, "{name}");
        assert_eq!(reader.has_audio(), audio);
        let scale = track.timescale;
        let reference = std::process::Command::new(&ffmpeg)
            .creation_flags(0x08000000)
            .args(["-hide_banner", "-loglevel", "error", "-copyts", "-i"])
            .arg(&path)
            .args(["-map", "0:v:0", "-c:v", "copy", "-f", "framecrc", "pipe:1"])
            .output()
            .unwrap();
        assert!(reference.status.success());
        let text = String::from_utf8(reference.stdout).unwrap();
        assert!(text.contains(&format!("#tb 0: 1/{scale}")));
        let rows: Vec<_> = text.lines().filter(|line| line.starts_with("0,")).collect();
        assert_eq!(rows.len(), count);
        let mut packet = Vec::new();
        for (index, row) in rows.into_iter().enumerate() {
            let values: Vec<_> = row.split(',').map(str::trim).collect();
            let sample = reader.read_packet(index, &mut packet, &cancel).unwrap();
            assert_eq!(sample.size, values[4].parse::<u32>().unwrap());
            assert_eq!(packet.len(), sample.size as usize);
            let checksum = u32::from_str_radix(values[5].trim_start_matches("0x"), 16).unwrap();
            assert_eq!(
                adler_zero(&packet),
                checksum,
                "{name} {index}: 패킷 데이터 불일치"
            );
            let flags = values
                .iter()
                .find_map(|v| v.strip_prefix("F=0x"))
                .map_or(1, |v| u32::from_str_radix(v, 16).unwrap());
            assert_eq!(sample.keyframe, flags & 1 != 0);
            for (actual, column) in [
                (sample.decode_ticks, 1),
                (sample.presentation_ticks, 2),
                (sample.duration_ticks, 3),
            ] {
                let expected = ticks(values[column].parse::<i128>().unwrap(), scale).unwrap();
                assert!(
                    (actual - expected).abs() <= 1,
                    "{name} {index} {column}: {actual} != {expected}"
                );
            }
        }
        assert!(reader.read_packet(count, &mut packet, &cancel).is_err());
        assert!(matches!(
            reader.read_packet(0, &mut packet, &AtomicBool::new(true)),
            Err(Error::Cancelled)
        ));
        let key = reader.video().seek_start(25_000_000);
        assert!(reader.video().samples[key].keyframe);
        assert!(reader.video().samples[key].presentation_ticks <= 25_000_000);
    }
}

// 비교 도구의 패킷 검사용 초기값 0인 Adler 체크섬을 계산합니다.
fn adler_zero(bytes: &[u8]) -> u32 {
    let mut a = 0u32;
    let mut b = 0u32;
    for chunk in bytes.chunks(5552) {
        for byte in chunk {
            a += *byte as u32;
            b += a;
        }
        a %= 65521;
        b %= 65521;
    }
    (b << 16) | a
}

// 압축 크기·64비트 주소·원본 시간 합을 확인하고 데이터 밖 패킷과 과도한 개수를 거절합니다.
#[test]
fn compact_sizes_and_wide_chunks_stay_bounded() {
    let mut sizes = vec![0, 0, 0, 0, 0, 0, 0, 4];
    sizes.extend_from_slice(&3u32.to_be_bytes());
    sizes.extend_from_slice(&[0x22, 0x40]);
    let mut chunks = vec![0; 4];
    chunks.extend_from_slice(&2u32.to_be_bytes());
    let base = 1u64 << 32;
    chunks.extend_from_slice(&(base + 100).to_be_bytes());
    chunks.extend_from_slice(&(base + 200).to_be_bytes());
    let mapping = [0u32, 2, 1, 2, 1, 2, 1, 1]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    let times = [0u32, 1, 3, 1001]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    let sync = [0u32, 2, 1, 3]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    let mut stbl = atom(b"stz2", &sizes);
    stbl.extend(atom(b"co64", &chunks));
    stbl.extend(atom(b"stsc", &mapping));
    stbl.extend(atom(b"stts", &times));
    stbl.extend(atom(b"stss", &sync));
    let cancel = AtomicBool::new(false);
    let (samples, duration_units) = tables::parse(
        &stbl,
        30_000,
        TimeOffset::default(),
        1,
        &[base + 100..base + 104, base + 200..base + 204],
        &cancel,
    )
    .unwrap();
    assert_eq!(duration_units, 3003);
    assert_eq!(
        samples
            .iter()
            .map(|sample| sample.offset)
            .collect::<Vec<_>>(),
        [base + 100, base + 102, base + 200]
    );
    assert_eq!(
        samples
            .iter()
            .map(|sample| sample.duration_ticks)
            .sum::<i64>(),
        1_001_000
    );
    assert_eq!(
        samples
            .iter()
            .map(|sample| sample.keyframe)
            .collect::<Vec<_>>(),
        [true, false, true]
    );
    assert!(
        tables::parse(
            &stbl,
            30_000,
            TimeOffset::default(),
            1,
            &[base + 100..base + 104, base + 200..base + 203],
            &cancel
        )
        .is_err()
    );
    let bad = [0u32, 1, u32::MAX]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    assert!(matches!(
        tables::parse(
            &atom(b"stsz", &bad),
            30_000,
            TimeOffset::default(),
            1,
            &[],
            &cancel
        ),
        Err(Error::Limit)
    ));
}

// MP4 내부 참조를 통해 외부 파일이나 주소를 여는 일을 차단합니다.
#[test]
fn external_data_references_are_rejected() {
    let mut entry = vec![0, 0, 0, 0];
    entry.extend_from_slice(b"https://example.invalid/video\0");
    let mut dref = vec![0, 0, 0, 0, 0, 0, 0, 1];
    dref.extend(atom(b"url ", &entry));
    let minf = atom(b"dinf", &atom(b"dref", &dref));
    assert!(matches!(
        metadata::validate_data_reference(&minf),
        Err(Error::ExternalReference)
    ));
}

// 분리 반올림으로 정확한 목표보다 100ns 작아져 다음 프레임으로 넘어가던 사례를 고정합니다.
#[test]
fn composition_rounds_only_after_combining_units() {
    let cancel = AtomicBool::new(false);
    let mut samples = vec![Sample::default(); 76];
    let times = [0u32, 1, 76, 1001]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    let offsets = [0u32, 1, 76, 2002]
        .into_iter()
        .flat_map(u32::to_be_bytes)
        .collect::<Vec<_>>();
    let shift = TimeOffset {
        numerator: -2002,
        denominator: 1,
    };
    tables::decode_times(&times, &mut samples, 30_000, shift, &cancel).unwrap();
    tables::composition_times(&offsets, &mut samples, 30_000, shift, &cancel).unwrap();
    assert_eq!(samples[75].presentation_ticks, 25_025_000);
}
