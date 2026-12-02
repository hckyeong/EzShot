use super::*;

// 트랙 종류·활성 상태·코덱을 독립적으로 바꿀 수 있는 오디오 검사 문서를 만듭니다.
fn audio_document(tracks: &[u8], blocks: &[u8]) -> Vec<u8> {
    let mut result = element(0x1a45dfa3, &element(0x4282, b"matroska"));
    let mut segment = element(INFO, &element(0x2ad7b1, &1_000_000u32.to_be_bytes()));
    segment.extend(element(TRACKS, tracks));
    let mut cluster = element(0xe7, &[10]);
    cluster.extend(blocks);
    segment.extend(element(CLUSTER, &cluster));
    result.extend(element(SEGMENT, &segment));
    result
}
// 선택·시간·패딩 검사에 사용할 활성 또는 비활성 오디오 트랙을 구성합니다.
fn audio_track(number: u8, enabled: bool) -> Vec<u8> {
    let mut track = element(0xd7, &[number]);
    track.extend(element(0x83, &[2]));
    track.extend(element(0xb9, &[u8::from(enabled)]));
    track.extend(element(0x86, b"A_FLAC"));
    let mut audio = element(0xb5, &48000.0f64.to_be_bytes());
    audio.extend(element(0x9f, &[2]));
    audio.extend(element(0x6264, &[24]));
    track.extend(element(0xe1, &audio));
    element(0xae, &track)
}
// 영상이 없어도 첫 활성 오디오만 선택하고 길이 미기록 레이스의 본문·복원을 유지합니다.
#[test]
fn audio_track_lacing_without_duration_and_exact_restore() {
    let mut tracks = audio_track(1, false);
    tracks.extend(audio_track(2, true));
    tracks.extend(audio_track(3, true));
    let mut blocks = element(0xa3, &[0x81, 0, 0, 0x80, 99]);
    blocks.extend(element(
        0xa3,
        &[0x82, 0, 0, 0x84, 2, 11, 12, 21, 22, 31, 32],
    ));
    blocks.extend(element(0xa3, &[0x83, 0, 0, 0x80, 88]));
    let file = fixture(&audio_document(&tracks, &blocks));
    let cancel = AtomicBool::new(false);
    assert!(MatroskaReader::open(&file.0, &cancel).is_err());
    let mut reader = MatroskaReader::open_audio(&file.0, &cancel).unwrap();
    assert_eq!(reader.track().number, 2);
    assert_eq!(reader.track().sample_rate, 48000.0);
    assert_eq!(reader.track().channels, 2);
    assert_eq!(reader.track().audio_depth, Some(24));
    let mut bytes = Vec::new();
    let first = reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [11, 12]);
    assert_eq!(
        (first.presentation_ticks, first.duration_ticks),
        (100000, 0)
    );
    let second = reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [21, 22]);
    reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [31, 32]);
    assert!(reader.read_packet(&mut bytes, &cancel).unwrap().is_none());
    reader.restore(Some(second.position), &cancel).unwrap();
    reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [21, 22]);
    reader.restore(None, &cancel).unwrap();
    reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [11, 12]);
    assert!(matches!(
        reader.restore(None, &AtomicBool::new(true)),
        Err(Error::Cancelled)
    ));
}

// 양수·음수 제거 패딩을 정확한 그룹 끝·처음에 보존하고 영상 시간 계산도 유지합니다.
#[test]
fn audio_padding_stays_on_group_boundaries() {
    for padding in [-1000000i64, 1000000] {
        let mut group = element(0xa1, &[0x81, 0, 5, 4, 1, 11, 12, 21, 22]);
        group.extend(element(0x9b, &[20]));
        group.extend(element(0x75a2, &padding.to_be_bytes()));
        let file = fixture(&audio_document(
            &audio_track(1, true),
            &element(0xa0, &group),
        ));
        let mut reader = MatroskaReader::open_audio(&file.0, &AtomicBool::new(false)).unwrap();
        let mut bytes = Vec::new();
        for index in 0..2 {
            let packet = reader
                .read_packet(&mut bytes, &AtomicBool::new(false))
                .unwrap()
                .unwrap();
            assert_eq!(packet.presentation_ticks, 150000 + index * 100000);
            assert_eq!(packet.duration_ticks, 100000);
            assert_eq!(
                packet.discard_padding_ns,
                if (padding < 0 && index == 0) || (padding > 0 && index == 1) {
                    padding
                } else {
                    0
                }
            );
        }
    }
}

// 표시 단위 미상은 재생을 거절하지 않고 픽셀 비율만 정사각형으로 유지합니다.
#[test]
fn unknown_display_unit_keeps_square_pixels() {
    let mut track = Track {
        width: 73,
        height: 49,
        display_unit: 4,
        ..Default::default()
    };
    assert_eq!(track.pixel_aspect().unwrap(), (1, 1));
    track.display_width = 16;
    track.display_height = 9;
    assert_eq!(track.pixel_aspect().unwrap(), (1, 1));
    track.display_unit = 3;
    assert_eq!(track.pixel_aspect().unwrap(), (784, 657));
    track.display_unit = 1;
    assert!(track.pixel_aspect().is_err());
}

// 검사 파일을 독점 생성하고 검사 종료 시 그 파일만 지웁니다.
struct Fixture(std::path::PathBuf);
impl Drop for Fixture {
    // 정상 종료와 패닉 모두에서 합성 파일을 정리합니다.
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}
// 임시 사용자 파일과 충돌하지 않는 합성 파일을 생성합니다.
fn fixture(bytes: &[u8]) -> Fixture {
    use std::io::Write;
    static SEQUENCE: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(0);
    let path = std::env::temp_dir().join(format!(
        "ezshot-mkv-{}-{}.bin",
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
// 합성 요소에 최소 길이 EBML 식별자와 두 바이트 크기를 기록합니다.
fn element(id: u32, bytes: &[u8]) -> Vec<u8> {
    assert!(bytes.len() < 16383);
    let mut result = id
        .to_be_bytes()
        .into_iter()
        .skip_while(|byte| *byte == 0)
        .collect::<Vec<_>>();
    result.extend(((bytes.len() as u16) | 0x4000).to_be_bytes());
    result.extend(bytes);
    result
}
// 실제 디코더 없이도 컨테이너 경계를 검증할 최소 영상 문서를 만듭니다.
fn document(clusters: &[u8], info_extra: &[u8]) -> Vec<u8> {
    let header = element(0x4282, b"matroska");
    let mut result = element(0x1a45dfa3, &header);
    let mut info = element(0x2ad7b1, &1_000_000u32.to_be_bytes());
    info.extend(element(0x4489, &100.0f64.to_be_bytes()));
    info.extend(info_extra);
    let mut body = element(INFO, &info);
    let mut entry = element(0xd7, &[1]);
    entry.extend(element(0x83, &[1]));
    entry.extend(element(0x86, b"V_MPEG4/ISO/AVC"));
    entry.extend(element(0x23e383, &20_000_000u32.to_be_bytes()));
    let mut video = element(0xb0, &[16]);
    video.extend(element(0xba, &[16]));
    entry.extend(element(0xe0, &video));
    body.extend(element(TRACKS, &element(0xae, &entry)));
    body.extend(clusters);
    result.extend(element(SEGMENT, &body));
    result
}
// 고정·미지정 길이 클러스터와 블록 그룹의 길이·참조·투명 표시를 검사합니다.
#[test]
fn streaming_clusters_and_groups_keep_timing() {
    let mut first = element(0xe7, &[0]);
    first.extend(element(0xa3, &[0x81, 0, 0, 0x80, 11, 12]));
    let mut clusters = CLUSTER.to_be_bytes().to_vec();
    clusters.push(0xff);
    clusters.extend(first);
    let mut second = element(0xe7, &[50]);
    let mut group = element(0xa1, &[0x81, 0xff, 0xf6, 8, 21, 22]);
    group.extend(element(0x9b, &[40]));
    group.extend(element(0xfb, &[0xec]));
    second.extend(element(0xa0, &group));
    clusters.extend(element(CLUSTER, &second));
    let file = fixture(&document(&clusters, &[]));
    let cancel = AtomicBool::new(false);
    let mut reader = MatroskaReader::open(&file.0, &cancel).unwrap();
    let mut bytes = Vec::new();
    let packet = reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [11, 12]);
    assert_eq!(
        (
            packet.presentation_ticks,
            packet.duration_ticks,
            packet.keyframe,
            packet.visible
        ),
        (0, 200_000, true, true)
    );
    let packet = reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
    assert_eq!(bytes, [21, 22]);
    assert_eq!(
        (
            packet.presentation_ticks,
            packet.duration_ticks,
            packet.keyframe,
            packet.visible
        ),
        (400_000, 400_000, false, false)
    );
    assert!(reader.read_packet(&mut bytes, &cancel).unwrap().is_none());
    reader.seek(500_000, &cancel).unwrap();
    assert_eq!(
        reader
            .read_packet(&mut bytes, &cancel)
            .unwrap()
            .unwrap()
            .presentation_ticks,
        0
    );
}
// 잘린 헤더·범위 밖 길이·외부 구간 참조·취소를 구분해 거절합니다.
#[test]
fn invalid_lengths_external_segments_and_cancel_are_rejected() {
    for bytes in [
        vec![],
        vec![0x1a, 0x45, 0xdf],
        vec![0x1a, 0x45, 0xdf, 0xa3, 0x88, 1],
        vec![0; 8],
    ] {
        let file = fixture(&bytes);
        assert!(MatroskaReader::open(&file.0, &AtomicBool::new(false)).is_err());
        assert!(matches!(
            MatroskaReader::open(&file.0, &AtomicBool::new(true)),
            Err(Error::Cancelled)
        ));
    }
    let cluster = element(CLUSTER, &element(0xe7, &[0]));
    let file = fixture(&document(&cluster, &element(0x3cb923, &[0; 16])));
    assert!(matches!(
        MatroskaReader::open(&file.0, &AtomicBool::new(false)),
        Err(Error::ExternalReference)
    ));
}
// 비교 도구와 동일한 초기값 0의 Adler 체크섬을 계산합니다.
fn adler_zero(bytes: &[u8]) -> u32 {
    let (mut a, mut b) = (0u32, 0u32);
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
// 실제 MKV 패킷 전체와 탐색 위치를 별도 파서의 체크섬·시각으로 비교합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES와 EZSHOT_REFERENCE_FFMPEG의 비교 표본이 필요합니다."]
fn matroska_packets_match_reference() {
    let root = std::env::var_os("EZSHOT_MEDIA_SAMPLES").expect("미디어 표본 폴더가 필요합니다.");
    let ffmpeg = std::env::var_os("EZSHOT_REFERENCE_FFMPEG").expect("비교용 도구가 필요합니다.");
    let cancel = AtomicBool::new(false);
    for name in [
        "capture-h264.mkv",
        "seek-1080-h264.mkv",
        "seek-2160-h264.mkv",
        "bframes-mf.mkv",
    ] {
        let path = Path::new(&root).join(name);
        if !path.exists() {
            continue;
        }
        let reference = std::process::Command::new(&ffmpeg)
            .args(["-v", "error", "-copyts", "-i"])
            .arg(&path)
            .args(["-map", "0:v:0", "-c:v", "copy", "-f", "framecrc", "pipe:1"])
            .output()
            .unwrap();
        assert!(reference.status.success());
        let text = String::from_utf8(reference.stdout).unwrap();
        let scale = text
            .lines()
            .find_map(|line| line.strip_prefix("#tb 0: "))
            .unwrap()
            .split('/')
            .map(|v| v.parse::<i128>().unwrap())
            .collect::<Vec<_>>();
        let rows = text
            .lines()
            .filter(|line| !line.starts_with('#') && !line.trim().is_empty())
            .map(|line| line.split(',').map(str::trim).collect::<Vec<_>>())
            .collect::<Vec<_>>();
        let mut reader =
            MatroskaReader::open(&path, &cancel).unwrap_or_else(|error| panic!("{name}: {error}"));
        assert_eq!(reader.track().codec, "V_MPEG4/ISO/AVC");
        assert!(reader.cue_count() > 0, "{name}: 탐색 큐가 없습니다.");
        assert!(
            reader.bytes_read() < std::fs::metadata(&path).unwrap().len() / 2,
            "{name}: 열기 중 과도한 본문 읽기"
        );
        let mut bytes = Vec::new();
        let mut keys = Vec::new();
        for (index, row) in rows.iter().enumerate() {
            let packet = reader
                .read_packet(&mut bytes, &cancel)
                .unwrap_or_else(|error| panic!("{name} {index}: {error}"))
                .expect("패킷 부족");
            let expected = row[2].parse::<i128>().unwrap() * scale[0] * 10_000_000 / scale[1];
            assert_eq!(
                packet.presentation_ticks as i128, expected,
                "{name} {index}: 표시 시각"
            );
            assert_eq!(bytes.len(), row[4].parse::<usize>().unwrap());
            assert_eq!(
                adler_zero(&bytes),
                u32::from_str_radix(row[5].trim_start_matches("0x"), 16).unwrap(),
                "{name} {index}: 패킷 본문"
            );
            let flags = row
                .iter()
                .find_map(|v| v.strip_prefix("F=0x"))
                .map_or(1, |v| u32::from_str_radix(v, 16).unwrap());
            assert_eq!(packet.keyframe, flags & 1 != 0, "{name} {index}: 키프레임");
            assert!(packet.visible);
            let duration = row[3].parse::<i128>().unwrap() * scale[0] * 10_000_000 / scale[1];
            assert!(
                (packet.duration_ticks as i128 - duration).abs() <= 10_000,
                "{name} {index}: 시간 단위 반올림 범위 초과"
            );
            if packet.keyframe {
                keys.push((packet.presentation_ticks, adler_zero(&bytes)));
            }
        }
        assert!(reader.read_packet(&mut bytes, &cancel).unwrap().is_none());
        for target in [0, 25_000_000, 10_000_000, 45_000_000, 0] {
            let mut reader = MatroskaReader::open(&path, &cancel).unwrap();
            reader.seek(target, &cancel).unwrap();
            let packet = reader.read_packet(&mut bytes, &cancel).unwrap().unwrap();
            let expected = keys
                .iter()
                .rev()
                .find(|key| key.0 <= target)
                .unwrap_or(&keys[0]);
            assert_eq!(
                (packet.presentation_ticks, adler_zero(&bytes)),
                *expected,
                "{name}: 키프레임 탐색"
            );
            assert!(packet.keyframe);
        }
    }
}
