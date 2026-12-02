use super::*;

// 패딩과 짝수 표시 오프셋을 가진 작은 NV12 표본을 만듭니다.
fn source() -> Nv12Source {
    Nv12Source {
        width: 6,
        height: 4,
        stride: 12,
        storage_height: 8,
        x: 2,
        y: 2,
        color: ColorTransform::new(2, true).unwrap(),
    }
}

// 행 패딩을 남긴 전체 영역 변환 요청을 만듭니다.
fn request(width: u32, height: u32, rotation: u32) -> Transform {
    Transform {
        left: 0.0,
        top: 0.0,
        right: 1.0,
        bottom: 1.0,
        width,
        height,
        rotation,
        stride: width * 4 + 12,
    }
}

// 표시 영역의 휘도와 중성 색차만 채워 주변 패딩의 혼입을 검출합니다.
fn neutral(source: Nv12Source, value: u8) -> Vec<u8> {
    let mut input = vec![53; source.length().unwrap()];
    for y in source.y..source.y + source.height as usize {
        input[y * source.stride + source.x..y * source.stride + source.x + source.width as usize]
            .fill(value);
    }
    let base = source.stride * source.storage_height;
    for y in source.y / 2..source.y / 2 + (source.height as usize).div_ceil(2) {
        input[base + y * source.stride + source.x
            ..base + y * source.stride + source.x + (source.width as usize).div_ceil(2) * 2]
            .fill(128);
    }
    input
}

// 모든 회전·재사용에서 패딩 혼입 없이 기존 정수 경로의 최대 2단계 색 오차를 유지합니다.
#[test]
fn neutral_geometry_padding_and_reuse() {
    let source = source();
    let cancel = AtomicBool::new(false);
    for rotation in [0, 90, 180, 270] {
        for (width, height) in [(6, 4), (4, 6), (1, 1), (1, 17), (17, 1), (3, 5), (12, 8)] {
            let request = request(width, height, rotation);
            let mut plan = Nv12Plan::new(source, request).unwrap();
            for value in [0, 67, 225, 255] {
                let mut output = vec![0xCD; request.stride as usize * height as usize + 16];
                plan.render(&neutral(source, value), &mut output, &cancel)
                    .unwrap();
                for row in output[..request.stride as usize * height as usize]
                    .chunks(request.stride as usize)
                {
                    assert!(
                        row[..width as usize * 4]
                            .as_chunks::<4>()
                            .0
                            .iter()
                            .all(|p| p[3] == 255 && p[..3].iter().all(|c| c.abs_diff(value) <= 2)),
                        "상수 색 손실: {width}×{height}, 회전 {rotation}, 값 {value}, 출력 {:?}",
                        &row[..width as usize * 4]
                    );
                    assert!(row[width as usize * 4..].iter().all(|p| *p == 0xCD));
                }
                assert!(
                    output[request.stride as usize * height as usize..]
                        .iter()
                        .all(|p| *p == 0xCD)
                );
            }
        }
    }
}

// 기존 엔진으로 확인한 중성색 표본의 본문·마지막 행 차이를 고정합니다.
#[test]
fn legacy_neutral_rounding_is_preserved() {
    let source = source();
    let request = request(6, 4, 90);
    let mut output = vec![0; request.stride as usize * 4];
    Nv12Plan::new(source, request)
        .unwrap()
        .render(&neutral(source, 67), &mut output, &AtomicBool::new(false))
        .unwrap();
    for y in 0..4 {
        let expected = if y < 2 {
            [67, 65, 67, 255]
        } else {
            [67, 67, 67, 255]
        };
        assert!(
            output[y * request.stride as usize..y * request.stride as usize + 24]
                .as_chunks::<4>()
                .0
                .iter()
                .all(|p| *p == expected)
        );
    }
}

// 회전만 적용할 때에는 독립 좌표 계산으로 Y와 UV의 원본 위치를 확인합니다.
#[test]
fn rotated_planes_keep_chroma_pairs() {
    let source = source();
    let mut input = neutral(source, 0);
    for (i, p) in input.iter_mut().enumerate() {
        *p = (i * 37 + 11) as u8;
    }
    for rotation in [0, 90, 180, 270] {
        let (w, h) = if rotation % 180 == 0 { (6, 4) } else { (4, 6) };
        let request = request(w, h, rotation);
        let mut output = vec![0; request.stride as usize * h as usize];
        Nv12Plan::new(source, request)
            .unwrap()
            .render(&input, &mut output, &AtomicBool::new(false))
            .unwrap();
        for y in 0..h as usize {
            for x in 0..w as usize {
                let (sx, sy) = match rotation {
                    0 => (x, y),
                    90 => (y, 3 - x),
                    180 => (5 - x, 3 - y),
                    270 => (5 - y, x),
                    _ => unreachable!(),
                };
                let sx = sx + source.x;
                let sy = sy + source.y;
                let uv =
                    source.stride * source.storage_height + sy / 2 * source.stride + sx / 2 * 2;
                let expected = source.color.pixel_video(
                    input[sy * source.stride + sx] as u32 * 8,
                    input[uv] as u32 * 8,
                    input[uv + 1] as u32 * 8,
                );
                let offset = y * request.stride as usize + x * 4;
                assert_eq!(&output[offset..offset + 4], &expected);
            }
        }
    }
}

// 취소와 잘못된 길이를 거절한 뒤 같은 계획으로 정상 출력할 수 있어야 합니다.
#[test]
fn rejection_preserves_output_and_recovers() {
    let source = source();
    let request = request(3, 5, 0);
    let mut plan = Nv12Plan::new(source, request).unwrap();
    let input = neutral(source, 97);
    let length = request.stride as usize * 5;
    let mut output = vec![41; length];
    let cancel = AtomicBool::new(true);
    assert_eq!(plan.render(&input, &mut output, &cancel), Err(CANCELLED));
    assert!(output.iter().all(|p| *p == 41));
    cancel.store(false, Ordering::Relaxed);
    assert_eq!(
        plan.render(&input[..input.len() - 1], &mut output, &cancel),
        Err(INVALID)
    );
    assert_eq!(
        plan.render(&input, &mut output[..length - 1], &cancel),
        Err(INVALID)
    );
    assert!(output.iter().all(|p| *p == 41));
    plan.render(&input, &mut output, &cancel).unwrap();
    assert_eq!(&output[..4], &[97, 97, 97, 255]);
    for invalid in [
        Nv12Source {
            x: usize::MAX,
            ..source
        },
        Nv12Source {
            storage_height: usize::MAX,
            ..source
        },
        Nv12Source {
            stride: usize::MAX,
            ..source
        },
        Nv12Source { width: 0, ..source },
        Nv12Source { x: 1, ..source },
    ] {
        assert_eq!(invalid.length(), Err(INVALID));
    }
}

// 극단 축소의 중간 버퍼를 재사용하고 취소·짧은 출력 뒤에도 새 계획과 같은 결과를 만듭니다.
#[test]
fn cascade_reuses_storage_and_recovers() {
    let source = Nv12Source {
        width: 640,
        height: 360,
        stride: 648,
        storage_height: 362,
        x: 0,
        y: 0,
        color: ColorTransform::new(2, false).unwrap(),
    };
    let request = request(17, 1, 0);
    let mut plan = Nv12Plan::new(source, request).unwrap();
    assert!(matches!(plan.pipeline, Pipeline::Cascade(_)));
    let input = neutral(source, 97);
    let mut output = vec![0xCD; request.stride as usize + 16];
    let cancel = AtomicBool::new(true);
    assert_eq!(plan.render(&input, &mut output, &cancel), Err(CANCELLED));
    assert!(output.iter().all(|v| *v == 0xCD));
    cancel.store(false, Ordering::Relaxed);
    assert_eq!(
        plan.render(&input, &mut output[..request.stride as usize - 1], &cancel),
        Err(INVALID)
    );
    assert!(output.iter().all(|v| *v == 0xCD));
    let checks = std::sync::atomic::AtomicUsize::new(0);
    assert_eq!(
        plan.render_with(&input, &mut output, &|| checks
            .fetch_add(1, Ordering::Relaxed)
            >= 8),
        Err(CANCELLED)
    );
    for value in [97, 199, 21] {
        let input = neutral(source, value);
        plan.render(&input, &mut output, &cancel).unwrap();
        let mut expected = vec![0xCD; output.len()];
        Nv12Plan::new(source, request)
            .unwrap()
            .render(&input, &mut expected, &cancel)
            .unwrap();
        assert_eq!(output, expected);
        assert!(output[17 * 4..].iter().all(|v| *v == 0xCD));
    }
    let small = Nv12Source {
        width: 320,
        height: 240,
        stride: 320,
        storage_height: 240,
        ..source
    };
    assert!(matches!(
        Nv12Plan::new(small, request).unwrap().pipeline,
        Pipeline::Direct(_)
    ));
}

// 회전·홀수 중간 크기의 기준 엔진 측정 색과 RGB 자르기의 행 경계·재사용을 검증합니다.
#[test]
fn cascade_rotation_rgb_and_odd_middle() {
    let source = Nv12Source {
        width: 640,
        height: 360,
        stride: 640,
        storage_height: 360,
        x: 0,
        y: 0,
        color: ColorTransform::new(2, false).unwrap(),
    };
    let cancel = AtomicBool::new(false);
    for rotation in [0, 90, 180, 270] {
        for (width, height) in [(1, 1), (1, 17), (17, 1)] {
            let request = request(width, height, rotation);
            let mut plan = Nv12Plan::new(source, request).unwrap();
            let mut output = vec![0xCD; request.stride as usize * height as usize + 12];
            for value in [64, 192] {
                plan.render(&neutral(source, value), &mut output, &cancel)
                    .unwrap();
                // cascade-neutral-reference.json의 기존 YUV420 출력값을 고정합니다.
                let expected = if height == 17 {
                    if value == 64 {
                        [56, 56, 56]
                    } else {
                        [205, 205, 205]
                    }
                } else if value == 64 {
                    [58, 55, 57]
                } else if rotation % 180 == 0 {
                    [207, 204, 207]
                } else {
                    [207, 204, 206]
                };
                for row in output[..request.stride as usize * height as usize]
                    .chunks_exact(request.stride as usize)
                {
                    assert!(
                        row[..width as usize * 4]
                            .as_chunks::<4>()
                            .0
                            .iter()
                            .all(|p| p[3] == 255
                                && p[..3]
                                    .iter()
                                    .zip(&expected[..3])
                                    .all(|(a, b)| a.abs_diff(*b) <= 1)),
                        "중간 축소 상수색: {width}×{height}, 회전 {rotation}, 입력 {value}, 기준 {expected:?}, 출력 {:?}",
                        &row[..width as usize * 4]
                    );
                    assert!(row[width as usize * 4..].iter().all(|v| *v == 0xCD));
                }
            }
            let geometry = Geometry::new(
                Layout {
                    width: 640,
                    height: 360,
                    stride: 2560,
                    alpha: 2,
                },
                Transform {
                    left: 0.1,
                    top: 0.1,
                    right: 0.9,
                    bottom: 0.9,
                    ..request
                },
            )
            .unwrap();
            let mut plan = Nv12Plan::from_rgb(geometry).unwrap();
            let mut input = vec![0; 640 * 360 * 4];
            for value in [53, 189] {
                for p in input.as_chunks_mut::<4>().0 {
                    *p = [value, value, value, 255];
                }
                plan.render(&input, &mut output, &cancel).unwrap();
                let expected = if height == 17 {
                    [value, value, value]
                } else if rotation % 180 == 0 {
                    if value == 53 {
                        [54, 51, 54]
                    } else {
                        [191, 187, 190]
                    }
                } else if value == 53 {
                    [56, 52, 55]
                } else {
                    [191, 188, 191]
                };
                for row in output[..request.stride as usize * height as usize]
                    .chunks_exact(request.stride as usize)
                {
                    assert!(
                        row[..width as usize * 4]
                            .as_chunks::<4>()
                            .0
                            .iter()
                            .all(|p| p[3] == 255
                                && p[..3].iter().zip(expected).all(
                                    |(a, b)| a.abs_diff(b) <= if height == 17 { 2 } else { 1 }
                                )),
                        "RGB 중간 축소: {width}×{height}, 회전 {rotation}, 입력 {value}, 기준 {expected:?}, 출력 {:?}",
                        &row[..width as usize * 4]
                    );
                }
            }
            assert!(
                output[request.stride as usize * height as usize..]
                    .iter()
                    .all(|v| *v == 0xCD)
            );
        }
    }
}
