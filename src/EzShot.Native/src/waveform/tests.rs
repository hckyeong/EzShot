use super::*;

// 동기 콜백의 한 묶음을 검사 전용 배열로 복사합니다.
extern "C" fn receive(context: usize, records: *const Record, length: usize) -> i32 {
    let output = unsafe { &mut *(context as *mut Vec<Record>) };
    if output.try_reserve(length).is_err() {
        return ALLOCATION;
    }
    output.extend_from_slice(unsafe { std::slice::from_raw_parts(records, length) });
    0
}

// 동일 표본을 임의 크기 바이트 조각으로 공급해 경계 독립성을 검사합니다.
fn aggregate(
    channels: u32,
    denominator: f64,
    detailed: u32,
    bytes: &[u8],
    size: usize,
) -> Result<Vec<Record>, i32> {
    let mut output = Vec::new();
    let mut state = Accumulator::new(channels, denominator, detailed)?;
    let mut delivery = Delivery {
        records: [Record::default(); BATCH],
        count: 0,
        emit: Some(receive),
        cancel: None,
        context: &mut output as *mut Vec<Record> as usize,
    };
    for chunk in bytes.chunks(size) {
        state.push(chunk, &mut delivery)?;
    }
    state.finish(&mut delivery)?;
    Ok(output)
}

// 역상·비정상 값·부분 표본과 1프레임보다 짧은 구간을 모든 조각 경계에서 보존합니다.
#[test]
fn fragments_channels_and_extrema() {
    let samples = [
        1.0f32,
        -1.0,
        0.25,
        0.5,
        f32::NAN,
        f32::INFINITY,
        -0.0,
        0.0,
        -2.0,
        2.0,
    ];
    let bytes: Vec<u8> = samples.iter().flat_map(|s| s.to_le_bytes()).collect();
    let expected = aggregate(2, 1.5, 1, &bytes, bytes.len()).unwrap();
    assert_eq!(expected.len(), 3);
    assert_eq!(
        expected[0].value,
        Statistics {
            minimum: -1.0,
            maximum: 1.0,
            square_sum: 2.3125,
            count: 4
        }
    );
    assert_eq!(expected[1].value.count, 2);
    assert_eq!(expected[1].value.square_sum, 0.0);
    for size in 1..=bytes.len() {
        assert_eq!(aggregate(2, 1.5, 1, &bytes, size).unwrap(), expected);
    }
    let skipped = aggregate(2, 0.25, 1, &bytes, 7).unwrap();
    assert_eq!(
        skipped.iter().map(|x| x.index).collect::<Vec<_>>(),
        vec![0, 4, 8, 12, 16]
    );
    assert_eq!(skipped[3].value.minimum.to_bits(), (-0.0f32).to_bits());
    assert_eq!(skipped[3].value.maximum.to_bits(), 0.0f32.to_bits());
    assert_eq!(
        aggregate(2, 1.0, 1, &bytes[..bytes.len() - 1], 7),
        Err(INVALID)
    );
}

// 1024개 요약은 빈 입력과 예상 길이를 초과한 표본도 기존 마지막 구간에 누적합니다.
#[test]
fn summary_and_invalid_settings() {
    let samples = [0.25f32, -0.5, f32::NAN, f32::NEG_INFINITY, -2.0];
    let bytes: Vec<u8> = samples.iter().flat_map(|s| s.to_le_bytes()).collect();
    let output = aggregate(1, 2.0, 0, &bytes, 3).unwrap();
    assert_eq!(output.len(), 1024);
    assert_eq!(output[0].value.maximum, 0.25);
    assert_eq!(output[512].value.maximum, 0.5);
    assert_eq!(output[1023].value.maximum, 1.0);
    assert_eq!(aggregate(1, 1.0, 0, &[], 1).unwrap().len(), 1024);
    assert!(aggregate(1, 1.0, 1, &[], 1).unwrap().is_empty());
    for (channels, denominator, detailed) in [
        (0, 1.0, 1),
        (65, 1.0, 1),
        (1, 0.0, 1),
        (1, f64::NAN, 1),
        (1, f64::INFINITY, 1),
        (2, 1.0, 0),
        (1, 1.0, 2),
    ] {
        assert!(Accumulator::new(channels, denominator, detailed).is_err());
    }
}

// ABI의 잘린 입력과 콜백 실패 뒤에는 상태를 재사용할 수 없고 해제는 항상 가능합니다.
#[test]
fn abi_error_lifetime() {
    // 실패 콜백은 예외를 ABI 밖으로 던지지 않고 상태 코드를 반환합니다.
    extern "C" fn failed(_: usize, _: *const Record, _: usize) -> i32 {
        4
    }
    // 실제 처리 전 취소도 같은 완료 상태 규약으로 전달합니다.
    extern "C" fn cancelled(_: usize) -> i32 {
        1
    }
    unsafe {
        let mut pointer = std::ptr::null_mut();
        assert_eq!(ezshot_wave_create(1, 1.0, 0, &mut pointer), 0);
        assert_eq!(
            ezshot_wave_push(pointer, std::ptr::null(), 0, 1, Some(failed), None, 0),
            4
        );
        assert_eq!(
            ezshot_wave_push(pointer, std::ptr::null(), 0, 1, Some(failed), None, 0),
            INVALID
        );
        assert_eq!(ezshot_wave_destroy(pointer), 0);
        assert_eq!(ezshot_wave_create(1, 1.0, 1, &mut pointer), 0);
        assert_eq!(
            ezshot_wave_push(
                pointer,
                std::ptr::null(),
                0,
                0,
                Some(failed),
                Some(cancelled),
                0
            ),
            1
        );
        assert_eq!(
            ezshot_wave_push(pointer, std::ptr::null(), 0, 1, Some(failed), None, 0),
            INVALID
        );
        assert_eq!(ezshot_wave_destroy(pointer), 0);
    }
}
