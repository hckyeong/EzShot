use super::*;
use std::cell::Cell;

// 화면이나 입력을 사용하지 않고 원본 행 위치가 유일한 합성 문서를 만듭니다.
fn document(width: usize, height: usize, offset: usize) -> Frame {
    let mut bgra = Vec::with_capacity(width * height * 4);
    for y in offset..offset + height {
        for x in 0..width {
            let mut value =
                ((y as u32).wrapping_mul(0x9e3779b9)) ^ (x as u32).wrapping_mul(0x85ebca6b);
            value ^= value >> 16;
            value = value.wrapping_mul(0x7feb352d);
            value ^= value >> 15;
            let pixel = value.to_le_bytes();
            bgra.extend_from_slice(&[pixel[0], pixel[1], pixel[2], 255]);
        }
    }
    Frame {
        width,
        height,
        bgra,
    }
}

// 가상 대기 시간을 사용해 실제 잠들거나 브라우저를 조작하지 않고 표본 순서를 검사합니다.
fn sample_offsets(offsets: &[usize]) -> (Option<ScrollStep>, u64) {
    let elapsed = Cell::new(0u64);
    let mut index = 0;
    let step = sample_movement(
        &document(192, 192, 0),
        &[],
        &Cancellation::new(),
        || Duration::from_millis(elapsed.get()),
        |delay| {
            elapsed.set(elapsed.get() + delay.as_millis() as u64);
            let offset = offsets[index.min(offsets.len() - 1)];
            index += 1;
            Ok(document(192, 192, offset))
        },
    )
    .unwrap();
    (step, elapsed.get())
}

// 빠르게 그려진 화면은 300ms 대신 두 표본의 150ms 대기만으로 확정합니다.
#[test]
fn ready_content_finishes_wait_early() {
    let (step, elapsed) = sample_offsets(&[24, 24]);
    assert_eq!(step.unwrap().shift, 24);
    assert_eq!(elapsed, 150);
}

// 부드러운 스크롤이 진행 중이면 이동량이 연속으로 같아질 때까지 기다립니다.
#[test]
fn animated_scroll_waits_for_consistent_movement() {
    let (step, elapsed) = sample_offsets(&[12, 24, 36, 36]);
    assert_eq!(step.unwrap().shift, 36);
    assert_eq!(elapsed, 250);
}

// 늦게 표시되는 페이지는 첫 정지 표본만으로 끝이라고 판단하지 않습니다.
#[test]
fn delayed_render_and_page_end_are_distinguished() {
    let (step, elapsed) = sample_offsets(&[0, 0, 0, 0, 0, 24, 24]);
    assert_eq!(step.unwrap().shift, 24);
    assert_eq!(elapsed, 400);
    let (step, elapsed) = sample_offsets(&[0]);
    assert!(step.is_none());
    assert_eq!(elapsed, 450);
}

// 한 장 이후 또는 여러 장 합성 이후 중단해도 완성된 픽셀과 PNG를 반환합니다.
#[test]
fn stopping_keeps_first_and_accumulated_frames() {
    for completed in [0, 1, 2] {
        let cancel = Cancellation::new();
        let mut index = 0;
        let (result, note) = collect_frames(document(192, 192, 0), &cancel, |_, _| {
            if index == completed {
                return Err("SC-STOP · 사용자가 중단했습니다.".into());
            }
            index += 1;
            Ok(Some(ScrollStep {
                frame: document(192, 192, index * 24),
                shift: 24,
                anchors: Vec::new(),
            }))
        })
        .unwrap();
        assert_eq!(result.height, 192 + completed * 24);
        assert_eq!(result.bgra, document(192, result.height, 0).bgra);
        assert!(note.unwrap().starts_with("SC-STOP"));
        let png = encode_frame(&result, &cancel).unwrap();
        let mut reader = png::Decoder::new(std::io::Cursor::new(png))
            .read_info()
            .unwrap();
        let mut decoded = vec![0; reader.output_buffer_size().unwrap()];
        let info = reader.next_frame(&mut decoded).unwrap();
        assert_eq!(info.height as usize, result.height);
        for (rgb, bgra) in decoded[..info.buffer_size()]
            .chunks_exact(3)
            .zip(result.bgra.chunks_exact(4))
        {
            assert_eq!(rgb, &[bgra[2], bgra[1], bgra[0]]);
        }
    }
}

// 잘못된 이음은 추가하지 않고 직전까지 확정한 화면만 남깁니다.
#[test]
fn failed_append_does_not_damage_completed_pixels() {
    let mut index = 0;
    let (result, note) = collect_frames(document(192, 192, 0), &Cancellation::new(), |_, _| {
        index += 1;
        let offset = if index == 1 { 24 } else { 1000 };
        Ok(Some(ScrollStep {
            frame: document(192, 192, offset),
            shift: 24,
            anchors: Vec::new(),
        }))
    })
    .unwrap();
    assert_eq!(result.bgra, document(192, 216, 0).bgra);
    assert!(note.unwrap().starts_with("SC-OVERLAP"));
}

// 창 종료와 연결 취소는 수집 중단과 달리 결과 전달을 계속하지 않습니다.
#[test]
fn request_cancellation_is_not_converted_to_partial_success() {
    let cancel = Cancellation::new();
    let result = collect_frames(document(192, 192, 0), &cancel, |_, _| {
        cancel.cancel();
        Err("SC-STOP · 사용자가 중단했습니다.".into())
    });
    assert!(result.err().unwrap().contains("취소"));
}

// 실제 이동량을 기준으로 휠을 늘리고 작은 화면이나 큰 이동에서는 줄입니다.
#[test]
fn wheel_amount_preserves_overlap_and_limits_growth() {
    assert_eq!(next_notches(2, 180, 1080), 4);
    assert_eq!(next_notches(4, 360, 1080), 6);
    assert_eq!(next_notches(6, 540, 1080), 6);
    assert_eq!(next_notches(2, 700, 800), 1);
    assert_eq!(next_notches(8, 360, 2160), 8);
    assert_eq!(next_notches(2, 0, 1080), 2);
}

// 합성 원본의 비교 비용과 예약 대기를 구분해 기존 고정 대기와 새 표본 방식을 측정합니다.
#[test]
#[ignore]
fn benchmark_scroll_sampling() {
    let cancel = Cancellation::new();
    for (width, height) in [(1920, 1080), (2560, 1440)] {
        let previous = document(width, height, 0);
        let current = document(width, height, 180);
        let mut before = Vec::new();
        let mut after = Vec::new();
        for _ in 0..4 {
            let started = Instant::now();
            assert!(matches!(
                scroll_motion::compare(
                    &previous,
                    &current,
                    &[],
                    &cancel,
                    scroll_motion::deadline()
                )
                .unwrap(),
                Difference::Moved { shift: 180, .. }
            ));
            before.push(started.elapsed().as_secs_f64() * 1000.0);
            let elapsed = Cell::new(0u64);
            let started = Instant::now();
            let result = sample_movement(
                &previous,
                &[],
                &cancel,
                || Duration::from_millis(elapsed.get()),
                |delay| {
                    elapsed.set(elapsed.get() + delay.as_millis() as u64);
                    Ok(Frame {
                        width,
                        height,
                        bgra: current.bgra.clone(),
                    })
                },
            )
            .unwrap();
            assert_eq!(result.unwrap().shift, 180);
            assert_eq!(elapsed.get(), 150);
            after.push(started.elapsed().as_secs_f64() * 1000.0);
        }
        before.remove(0);
        after.remove(0);
        before.sort_by(f64::total_cmp);
        after.sort_by(f64::total_cmp);
        println!(
            "{width}x{height}: 기존 비교={:.2}ms, 신규 비교·표본복사={:.2}ms, 예약대기 포함={:.2}ms → {:.2}ms",
            before[1],
            after[1],
            before[1] + 300.0,
            after[1] + 150.0
        );
    }
}

// 고정 머리글·입력창 사이의 본문만 움직이는 페이지를 합성해 겹침 부족을 재현합니다.
fn fixed_chrome(width: usize, height: usize, top: usize, bottom: usize, offset: usize) -> Frame {
    let mut frame = document(width, height, offset);
    let fixed = document(width, height, 100_000);
    let stride = width * 4;
    frame.bgra[..top * stride].copy_from_slice(&fixed.bgra[..top * stride]);
    frame.bgra[(height - bottom) * stride..]
        .copy_from_slice(&fixed.bgra[(height - bottom) * stride..]);
    frame
}

// 고정 UI가 큰 화면은 본문 기준으로 휠을 조절해 첫 확대 이동 뒤에도 합성을 계속합니다.
#[test]
fn large_scroll_uses_moving_body_instead_of_full_window() {
    let cancel = Cancellation::new();
    let mut result = fixed_chrome(480, 1080, 220, 240, 0);
    let previous = fixed_chrome(480, 1080, 220, 240, 0);
    let current = fixed_chrome(480, 1080, 220, 240, 180);
    let Difference::Moved { shift, anchors } =
        scroll_motion::compare(&previous, &current, &[], &cancel, scroll_motion::deadline())
            .unwrap()
    else {
        panic!("첫 본문 이동을 찾지 못했습니다.");
    };
    append(
        &mut result,
        &previous,
        &current,
        shift,
        &cancel,
        scroll_motion::deadline(),
    )
    .unwrap();
    let body_height = scroll_motion::moving_height(&anchors, shift).unwrap();
    assert!(body_height <= 620);
    let notches = next_notches(2, shift, body_height);
    assert!(notches > 2 && notches < 6);
    let next_shift = notches as usize * 90;
    let next = fixed_chrome(480, 1080, 220, 240, 180 + next_shift);
    assert!(
        matches!(scroll_motion::compare(&current, &next, &anchors, &cancel, scroll_motion::deadline()).unwrap(), Difference::Moved { shift, .. } if shift == next_shift)
    );
    append(
        &mut result,
        &current,
        &next,
        next_shift,
        &cancel,
        scroll_motion::deadline(),
    )
    .unwrap();
    assert_eq!(result.height, 1080 + 180 + next_shift);
}

// 직접 작성한 한국어 문서를 Chrome 150% 배율로 그린 회귀 표본을 BGRA로 읽습니다.
fn article_fixture(bytes: &[u8]) -> Frame {
    let mut decoder = png::Decoder::new(std::io::Cursor::new(bytes));
    decoder.set_transformations(png::Transformations::EXPAND | png::Transformations::STRIP_16);
    let mut reader = decoder.read_info().unwrap();
    let mut pixels = vec![0; reader.output_buffer_size().unwrap()];
    let info = reader.next_frame(&mut pixels).unwrap();
    let channels = match info.color_type {
        png::ColorType::Rgb => 3,
        png::ColorType::Rgba => 4,
        _ => panic!("회귀 표본은 RGB 또는 RGBA여야 합니다."),
    };
    let bgra = pixels[..info.buffer_size()]
        .chunks_exact(channels)
        .flat_map(|pixel| [pixel[2], pixel[1], pixel[0], 255])
        .collect();
    Frame {
        width: info.width as usize,
        height: info.height as usize,
        bgra,
    }
}

// 반복 문단의 7픽셀 오답 후보를 배제하고 실제 270픽셀 이동과 누적 이음을 검증합니다.
#[test]
fn repeated_browser_text_keeps_actual_scroll_distance() {
    let previous = article_fixture(include_bytes!("fixtures/repeated-article-before.png"));
    let current = article_fixture(include_bytes!("fixtures/repeated-article-after.png"));
    let cancel = Cancellation::new();
    let Difference::Moved { shift, anchors } =
        scroll_motion::compare(&previous, &current, &[], &cancel, scroll_motion::deadline())
            .unwrap()
    else {
        panic!("반복 문단의 실제 이동을 찾지 못했습니다.");
    };
    assert_eq!(shift, 270);
    let mut result = Frame {
        width: previous.width,
        height: previous.height,
        bgra: previous.bgra.clone(),
    };
    append(
        &mut result,
        &previous,
        &current,
        shift,
        &cancel,
        scroll_motion::deadline(),
    )
    .unwrap();
    assert_eq!(result.height, previous.height + 270);
    assert!(matches!(
        scroll_motion::compare(
            &current,
            &current,
            &anchors,
            &cancel,
            scroll_motion::deadline()
        )
        .unwrap(),
        Difference::Stationary
    ));
}

// 모든 문단이 완전히 같은 주기 무늬에서는 이동량을 임의로 선택하지 않습니다.
#[test]
fn periodic_content_does_not_invent_an_overlap() {
    let pattern = document(192, 64, 0);
    let make_frame = |offset: usize| Frame {
        width: 192,
        height: 384,
        bgra: (0..384)
            .flat_map(|y| {
                let start = (y + offset) % 64 * 192 * 4;
                pattern.bgra[start..start + 192 * 4].iter().copied()
            })
            .collect(),
    };
    assert!(matches!(
        scroll_motion::compare(
            &make_frame(0),
            &make_frame(17),
            &[],
            &Cancellation::new(),
            scroll_motion::deadline()
        )
        .unwrap(),
        Difference::Uncertain
    ));
}

// 별도 생성한 긴 브라우저 문서를 실제 수집·이음 경로로 끝까지 복원해 모든 픽셀을 대조합니다.
#[test]
#[ignore]
fn browser_document_roundtrip() {
    let path = std::env::var("EZSHOT_SCROLL_DOCUMENT").expect("검증 문서 PNG 경로가 필요합니다.");
    let source = article_fixture(&std::fs::read(path).unwrap());
    let viewport = 1950usize.min(source.height);
    let stride = source.width * 4;
    let crop = |offset: usize| Frame {
        width: source.width,
        height: viewport,
        bgra: source.bgra[offset * stride..(offset + viewport) * stride].to_vec(),
    };
    for sidebar in [false, true] {
        // 고정 왼쪽 목록을 덧씌워 본문 쪽 비교와 프레임 끝 판정을 함께 확인합니다.
        let frame_at = |offset: usize| {
            let mut frame = crop(offset);
            if sidebar {
                for y in 0..viewport {
                    let row = y * stride;
                    frame.bgra[row..row + 240 * 4]
                        .copy_from_slice(&source.bgra[row..row + 240 * 4]);
                }
            }
            frame
        };
        let cancel = Cancellation::new();
        let mut offset = 0;
        let mut comparisons = 0;
        let started = Instant::now();
        let (result, reason) = collect_frames(frame_at(0), &cancel, |previous, body| {
            offset = (offset + 810).min(source.height - viewport);
            let elapsed = Cell::new(0u64);
            sample_movement(
                previous,
                body,
                &cancel,
                || Duration::from_millis(elapsed.get()),
                |delay| {
                    comparisons += 1;
                    elapsed.set(elapsed.get() + delay.as_millis() as u64);
                    Ok(frame_at(offset))
                },
            )
        })
        .unwrap();
        assert!(
            reason.is_none(),
            "부분 종료: {reason:?}, 위치={offset}, 사이드바={sidebar}"
        );
        assert_eq!(result.height, source.height);
        // 고정 사이드바는 출력 정책상 반복될 수 있어 본문 전체 픽셀을 대조합니다.
        let left = if sidebar { 240 * 4 } else { 0 };
        for (actual, expected) in result
            .bgra
            .chunks_exact(stride)
            .zip(source.bgra.chunks_exact(stride))
        {
            assert_eq!(&actual[left..], &expected[left..]);
        }
        println!(
            "고정 사이드바={sidebar}, {}×{}, 표본={comparisons}, 처리={:.0}ms",
            source.width,
            source.height,
            started.elapsed().as_secs_f64() * 1000.0
        );
    }
}

// 다른 속도의 작은 위젯은 배제하되 두 영역의 근거가 동등하면 임의로 연결하지 않습니다.
#[test]
fn independently_moving_sidebar_does_not_reject_body() {
    let width = 960;
    let height = 720;
    let before = document(width, height, 0);
    for body_width in [width * 2 / 3, width / 2] {
        let mut after = document(width, height, 240);
        let sidebar = document(width, height, 153);
        for y in 0..height {
            let start = (y * width + body_width) * 4;
            let end = (y + 1) * width * 4;
            after.bgra[start..end].copy_from_slice(&sidebar.bgra[start..end]);
        }
        let result = scroll_motion::compare(&before, &after, &[], &Cancellation::new(), scroll_motion::deadline()).unwrap();
        if body_width > width / 2 {
            assert!(matches!(result, Difference::Moved { shift: 240, .. }));
        } else {
            assert!(matches!(result, Difference::Uncertain));
        }
    }
}

// 실제 제품 캡처에서 보관한 두 프레임을 사용해 이동 거리와 누적 이음을 재검증합니다.
#[test]
#[ignore]
fn actual_capture_pair_keeps_body_motion() {
    let root = std::path::PathBuf::from(std::env::var_os("EZSHOT_SCROLL_PAIR").expect("실제 프레임 경로 필요"));
    let size = std::fs::read_to_string(root.join("size.txt")).unwrap();
    let size: Vec<usize> = size.split_whitespace().map(|n| n.parse().unwrap()).collect();
    let before = Frame { width: size[0], height: size[1], bgra: std::fs::read(root.join("before.bgra")).unwrap() };
    let after = Frame { width: size[0], height: size[1], bgra: std::fs::read(root.join("after.bgra")).unwrap() };
    let cancel = Cancellation::new();
    let Difference::Moved { shift, .. } = scroll_motion::compare(&before, &after, &[], &cancel, scroll_motion::deadline()).unwrap() else { panic!("실제 본문 이동 판정 실패"); };
    assert_eq!(shift, 800);
    let mut result = Frame { width: before.width, height: before.height, bgra: before.bgra.clone() };
    append(&mut result, &before, &after, shift, &cancel, scroll_motion::deadline()).unwrap();
    assert_eq!(result.height, before.height + shift);
}
