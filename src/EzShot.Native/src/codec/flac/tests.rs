use super::*;
use std::io::{BufReader, Read, Seek, SeekFrom};
const CONSTANT: [u8; 12] = [0xff, 0xf8, 0x74, 0, 0, 0, 0xff, 0xd6, 0, 0x30, 0xde, 0x59];

// 독립적으로 구성하고 기준 디코더와 비교한 4비트 상수 원본의 형식입니다.
fn constant_info() -> StreamInfo {
    StreamInfo {
        minimum_block: 256,
        maximum_block: 256,
        rate: 8000,
        channels: 1,
        depth: 4,
        total: 256,
    }
}

// 작은 비트 수의 상수 프레임을 외부 파일 없이 정확하게 복원합니다.
#[test]
fn constant_and_checksums() {
    let mut samples = Vec::new();
    let header = decode(
        &CONSTANT[..],
        &constant_info(),
        &mut samples,
        &AtomicBool::new(false),
    )
    .unwrap();
    assert_eq!(header.frames, 256);
    assert_eq!(header.number, 0);
    assert_eq!(samples, vec![3; 256]);
    for (index, reason) in [(7, "FLAC 헤더 검사합"), (11, "FLAC 프레임 검사합")] {
        let mut damaged = CONSTANT;
        damaged[index] ^= 1;
        assert!(
            matches!(decode(&damaged[..],&constant_info(),&mut samples,&AtomicBool::new(false)),Err(Error::Invalid(value)) if value==reason)
        );
    }
}

// 어느 바이트에서 끝나더라도 불완전한 프레임을 정상 오디오로 반환하지 않습니다.
#[test]
fn every_truncated_prefix_fails() {
    for end in 0..CONSTANT.len() {
        assert!(
            decode(
                &CONSTANT[..end],
                &constant_info(),
                &mut Vec::new(),
                &AtomicBool::new(false)
            )
            .is_err()
        );
    }
}

// 예약 비트와 스트림 형식 변경을 검사합 이전 단계에서 거절합니다.
#[test]
fn reserved_and_changed_format_fail() {
    for index in [0, 3] {
        let mut damaged = CONSTANT;
        damaged[index] ^= 1;
        assert!(
            decode(
                &damaged[..],
                &constant_info(),
                &mut Vec::new(),
                &AtomicBool::new(false)
            )
            .is_err()
        );
    }
    let mut info = constant_info();
    info.channels = 2;
    assert!(
        decode(
            &CONSTANT[..],
            &info,
            &mut Vec::new(),
            &AtomicBool::new(false)
        )
        .is_err()
    );
}

// 긴 단항 코드도 4096바이트 안에서 취소를 관찰합니다.
#[test]
fn cancelled_unary_read() {
    let cancelled = AtomicBool::new(true);
    let mut bits = Bits::new(&[0; 8192], &cancelled);
    assert!(matches!(bits.unary(u32::MAX.into()), Err(Error::Cancelled)));
    assert_eq!(bits.bytes(), 4096);
}

// 스트림의 잘못된 비트 수·표본률·최대 블록을 선행 할당 전에 거절합니다.
#[test]
fn metadata_ranges() {
    let good = [
        1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 244, 0, 48, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0,
    ];
    assert_eq!(StreamInfo::parse(&good).unwrap().total, 256);
    for position in [0, 2, 10, 13] {
        let mut bad = good;
        if position == 10 {
            bad[10..13].fill(0)
        } else {
            bad[position] = 0;
        }
        assert!(StreamInfo::parse(&bad).is_err());
    }
}

// 명시적으로 지정한 독립 비교 원본에서 모든 프레임의 구조·검사합을 확인합니다.
#[test]
#[ignore = "EZSHOT_FLAC_FILE에 독립 생성 원본의 경로를 지정하여 실행합니다."]
fn external_frames() {
    let path = std::env::var("EZSHOT_FLAC_FILE").expect("비교 원본 경로 필요");
    let file = std::fs::File::open(path).unwrap();
    let mut reader = BufReader::new(file);
    let mut magic = [0; 4];
    reader.read_exact(&mut magic).unwrap();
    assert_eq!(&magic, b"fLaC");
    let mut info = None;
    loop {
        let mut header = [0; 4];
        reader.read_exact(&mut header).unwrap();
        let size = u32::from_be_bytes([0, header[1], header[2], header[3]]);
        if header[0] & 127 == 0 {
            let mut bytes = [0; 34];
            assert_eq!(size, 34);
            reader.read_exact(&mut bytes).unwrap();
            info = Some(StreamInfo::parse(&bytes).unwrap());
        } else {
            reader.seek(SeekFrom::Current(i64::from(size))).unwrap();
        }
        if header[0] & 128 != 0 {
            break;
        }
    }
    let info = info.unwrap();
    let mut output = Vec::new();
    let mut samples = 0u64;
    let start = std::time::Instant::now();
    let mut data = Vec::new();
    reader.read_to_end(&mut data).unwrap();
    let mut offset = 0;
    while offset < data.len() {
        let header = decode(&data[offset..], &info, &mut output, &AtomicBool::new(false))
            .unwrap_or_else(|error| panic!("프레임 위치 {offset}, 표본 {samples}: {error}"));
        samples += header.frames as u64;
        offset += header.bytes;
    }
    if info.total != 0 {
        assert_eq!(info.total, samples);
    }
    if let Ok(path) = std::env::var("EZSHOT_FLAC_MEASURE") {
        std::fs::write(
            path,
            format!(
                "{{\"Frames\":{samples},\"Milliseconds\":{}}}",
                start.elapsed().as_secs_f64() * 1000.0
            ),
        )
        .unwrap();
    }
}
