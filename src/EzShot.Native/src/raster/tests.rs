use super::*;

// 작은 BGRA 표본에 필요한 공통 버퍼 정보를 만듭니다.
fn layout(w: u32, h: u32) -> Layout {
    Layout {
        width: w,
        height: h,
        stride: w * 4,
        alpha: 1,
    }
}
// 기본 변환은 원본 전체를 지정한 출력 크기에 배치합니다.
fn transform(w: u32, h: u32) -> Transform {
    Transform {
        left: 0.0,
        top: 0.0,
        right: 1.0,
        bottom: 1.0,
        rotation: 0,
        width: w,
        height: h,
        stride: w * 4,
    }
}
// 각 픽셀을 구분하는 불투명 원본을 생성합니다.
fn pixels(w: u32, h: u32) -> Vec<u8> {
    (0..w * h).flat_map(|i| [i as u8, 0, 0, 255]).collect()
}

// 회전 방향과 회전 이후 자르기 좌표를 손으로 계산한 픽셀 순서와 대조합니다.
#[test]
fn rotation_crop_and_padding_are_exact() {
    let source = pixels(3, 2);
    for (rotation, expected) in [
        (0, vec![0, 1, 2, 3, 4, 5]),
        (90, vec![3, 0, 4, 1, 5, 2]),
        (180, vec![5, 4, 3, 2, 1, 0]),
        (270, vec![2, 5, 1, 4, 0, 3]),
    ] {
        let (w, h) = if rotation % 180 == 0 { (3, 2) } else { (2, 3) };
        let mut request = transform(w, h);
        request.rotation = rotation;
        request.stride += 7;
        let mut plan = RasterPlan::new(layout(3, 2), request).unwrap();
        let mut output = vec![199; request.stride as usize * h as usize];
        plan.render(&source, &mut output, None, 0).unwrap();
        let actual: Vec<_> = output
            .chunks_exact(request.stride as usize)
            .flat_map(|r| r[..w as usize * 4].as_chunks::<4>().0.iter().map(|p| p[0]))
            .collect();
        assert_eq!(actual, expected);
        assert!(
            output
                .chunks_exact(request.stride as usize)
                .all(|r| r[w as usize * 4..].iter().all(|v| *v == 199))
        );
    }
    let mut request = transform(1, 2);
    request.rotation = 90;
    request.left = 0.5;
    request.top = 1.0 / 3.0;
    let mut plan = RasterPlan::new(layout(3, 2), request).unwrap();
    let mut output = vec![0; 8];
    plan.render(&source, &mut output, None, 0).unwrap();
    assert_eq!(output, pixels(3, 2)[4..12]);
}

// 매우 좁은 마지막 선택 영역은 기존 crop 필터처럼 끝 픽셀 하나를 남깁니다.
#[test]
fn rounded_empty_crop_retains_last_pixel() {
    let mut request = transform(1, 1);
    request.left = 0.99999;
    request.top = 0.99999;
    let mut plan = RasterPlan::new(layout(3, 2), request).unwrap();
    let mut output = [0; 4];
    plan.render(&pixels(3, 2), &mut output, None, 0).unwrap();
    assert_eq!(output, [5, 0, 0, 255]);
}

// 투명한 붉은 픽셀이 축소된 파란 픽셀의 색에 섞이지 않는지 검사합니다.
#[test]
fn alpha_is_premultiplied_before_scaling() {
    let mut source_layout = layout(2, 1);
    source_layout.alpha = 0;
    let mut plan = RasterPlan::new(source_layout, transform(1, 1)).unwrap();
    let mut output = [0; 4];
    plan.render(&[0, 0, 255, 0, 255, 0, 0, 255], &mut output, None, 0)
        .unwrap();
    assert_eq!(output, [128, 0, 0, 128]);
    source_layout.alpha = 2;
    let mut plan = RasterPlan::new(source_layout, transform(2, 1)).unwrap();
    let mut output = [0; 8];
    plan.render(&[1, 2, 3, 0, 4, 5, 6, 100], &mut output, None, 0)
        .unwrap();
    assert_eq!(output, [1, 2, 3, 255, 4, 5, 6, 255]);
}

// 상수 영상은 확대·축소를 거쳐도 동일하며 중간 버퍼를 반복 사용해도 결과가 섞이지 않습니다.
#[test]
fn constant_and_checkerboard_scaling() {
    for (w, h) in [(1, 1), (3, 7), (32, 12), (63, 25)] {
        let mut plan = RasterPlan::new(layout(31, 17), transform(w, h)).unwrap();
        let mut output = vec![0; w as usize * h as usize * 4];
        for color in [[30, 90, 110, 128], [0, 0, 0, 0], [255, 255, 255, 255]] {
            plan.render(&color.repeat(31 * 17), &mut output, None, 0)
                .unwrap();
            assert!(output.as_chunks::<4>().0.iter().all(|p| *p == color));
        }
    }
    let source: Vec<_> = (0..32 * 32)
        .flat_map(|i| {
            let c = if (i % 32 + i / 32) % 2 == 0 { 0 } else { 255 };
            [c, c, c, 255]
        })
        .collect();
    let mut plan = RasterPlan::new(layout(32, 32), transform(1, 1)).unwrap();
    let mut output = [0; 4];
    plan.render(&source, &mut output, None, 0).unwrap();
    assert_eq!(output, [128, 128, 128, 255]);
}

// 취소·부족한 버퍼·겹친 버퍼는 안전하게 거절하며 계획을 다시 사용할 수 있습니다.
#[test]
fn invalid_cancel_and_alias_are_rejected() {
    assert_eq!(std::mem::size_of::<Layout>(), 16);
    assert_eq!(std::mem::size_of::<Transform>(), 48);
    let mut request = transform(4, 4);
    request.left = f64::NAN;
    assert!(matches!(
        RasterPlan::new(layout(4, 4), request),
        Err(INVALID)
    ));
    request = transform(4, 4);
    request.rotation = 1;
    assert!(matches!(
        RasterPlan::new(layout(4, 4), request),
        Err(INVALID)
    ));
    let mut plan = RasterPlan::new(layout(4, 4), transform(4, 4)).unwrap();
    let source = pixels(4, 4);
    let mut output = vec![77; 64];
    // 취소가 선행된 작업은 출력에 접근하지 않습니다.
    extern "C" fn cancel(_: usize) -> i32 {
        1
    }
    assert_eq!(
        plan.render(&source, &mut output, Some(cancel), 0),
        Err(crate::CANCELLED)
    );
    assert_eq!(output, vec![77; 64]);
    let address = output.as_mut_ptr();
    assert_eq!(
        unsafe { ezshot_raster_render(&mut plan, address, 64, address, 64, None, 0) },
        INVALID
    );
    assert_eq!(
        plan.render(&source[..63], &mut output, None, 0),
        Err(INVALID)
    );
    plan.render(&source, &mut output, None, 0).unwrap();
    assert_eq!(output, source);
}

// 4K 축소도 전체 중간 이미지 대신 작은 행 캐시를 사용하고 취소 후 원본 결과를 복구합니다.
#[test]
fn bounded_row_cache_recovers_from_active_cancellation() {
    use std::sync::atomic::{AtomicUsize, Ordering};
    let mut plan = RasterPlan::new(layout(3840, 2160), transform(1920, 1080)).unwrap();
    let workspace: usize = plan
        .row_caches
        .iter()
        .map(|cache| cache.rows.len() * 4 + cache.sum.len() * 8)
        .sum();
    assert!(workspace < 2 * 1024 * 1024);
    let source = [16, 40, 80, 255].repeat(3840 * 2160);
    let mut output = vec![0; 1920 * 1080 * 4 + 64];
    let calls = AtomicUsize::new(0);
    // 여러 작업자가 진행한 뒤 취소하여 부분 실행에서도 모든 대여가 종료되는지 확인합니다.
    extern "C" fn cancel(context: usize) -> i32 {
        let count = unsafe { &*(context as *const AtomicUsize) };
        i32::from(count.fetch_add(1, Ordering::Relaxed) >= 16)
    }
    assert_eq!(
        plan.render(
            &source,
            &mut output,
            Some(cancel),
            &calls as *const _ as usize
        ),
        Err(crate::CANCELLED)
    );
    plan.render(&source, &mut output, None, 0).unwrap();
    assert!(
        output[..1920 * 1080 * 4]
            .as_chunks::<4>()
            .0
            .iter()
            .all(|p| *p == [16, 40, 80, 255])
    );
    assert_eq!(&output[1920 * 1080 * 4..], &[0; 64]);
}
