use super::*;
use crate::CANCELLED;
use std::sync::atomic::{AtomicBool, Ordering};

// 작은 캔버스와 패딩을 가진 고정 검사 설정을 만듭니다.
fn settings() -> Settings {
    Settings {
        width: 160,
        height: 100,
        stride: 652,
        fps_numerator: 10,
        fps_denominator: 1,
        background_argb: 0x40203050,
        bounds_x: -20.0,
        bounds_y: -10.0,
        bounds_width: 640.0,
        bounds_height: 400.0,
    }
}

// 같은 원본 시계의 컷 구간을 만들 수 있는 기본 레이어를 제공합니다.
fn layer() -> VideoLayer {
    VideoLayer {
        source: 0,
        stretch: 1,
        start_frame: 0,
        end_frame: 40,
        origin_ticks: 0.0,
        speed: 1.0,
        x: -20.0,
        y: -10.0,
        width: 640.0,
        height: 400.0,
        left: 0.0,
        top: 0.0,
        right: 1.0,
        bottom: 1.0,
    }
}

// 빈 장면은 외부 파일을 열지 않고 알파와 패딩·경계 보호를 유지합니다.
#[test]
fn empty_scene_and_abi_validation() {
    assert_eq!(size_of::<Settings>(), 56);
    assert_eq!(size_of::<VideoLayer>(), 104);
    let mut handle = std::ptr::null_mut();
    assert_eq!(
        unsafe {
            ezshot_composition_create(
                settings(),
                std::ptr::null(),
                0,
                std::ptr::null(),
                0,
                &mut handle,
            )
        },
        0
    );
    let bytes = settings().length().unwrap();
    let mut pixels = vec![91; bytes + 16];
    assert_eq!(
        unsafe { ezshot_composition_render(handle, 0, pixels.as_mut_ptr(), bytes - 1, None, 0) },
        INVALID
    );
    assert!(pixels.iter().all(|v| *v == 91));
    assert_eq!(
        unsafe {
            ezshot_composition_render(handle, -1, pixels.as_mut_ptr(), pixels.len(), None, 0)
        },
        INVALID
    );
    assert_eq!(
        unsafe { ezshot_composition_render(handle, 0, handle.cast(), bytes, None, 0) },
        INVALID
    );
    assert_eq!(
        unsafe { ezshot_composition_render(handle, 0, pixels.as_mut_ptr(), pixels.len(), None, 0) },
        0
    );
    for row in pixels[..bytes].chunks_exact(settings().stride as usize) {
        assert!(
            row[..640]
                .as_chunks::<4>()
                .0
                .iter()
                .all(|p| p == &[80, 48, 32, 64])
        );
        assert_eq!(&row[640..], &[91; 12]);
    }
    assert_eq!(&pixels[bytes..], &[91; 16]);
    assert_eq!(unsafe { ezshot_composition_close(handle) }, 0);
    assert_eq!(
        unsafe { ezshot_composition_close(std::ptr::null_mut()) },
        INVALID
    );
    for invalid in [
        Settings {
            bounds_width: 0.0,
            ..settings()
        },
        Settings {
            bounds_x: f64::NAN,
            ..settings()
        },
        Settings {
            fps_denominator: 0,
            ..settings()
        },
        Settings {
            width: 32769,
            ..settings()
        },
    ] {
        assert!(invalid.length().is_err());
    }
    for invalid in [
        VideoLayer {
            source: 1,
            ..layer()
        },
        VideoLayer {
            speed: 0.0,
            ..layer()
        },
        VideoLayer {
            end_frame: 0,
            ..layer()
        },
        VideoLayer {
            right: f64::NAN,
            ..layer()
        },
        VideoLayer {
            x: f64::MAX,
            ..layer()
        },
        VideoLayer {
            width: f64::INFINITY,
            ..layer()
        },
    ] {
        assert_eq!(invalid.validate(1, settings()), Err(INVALID));
    }
}

// 영상의 음수 위치·마지막 행·완전히 밖인 배치가 캔버스 경계를 침범하지 않는지 검사합니다.
#[test]
fn opaque_copy_keeps_clip_and_padding() {
    let s = Settings {
        width: 3,
        height: 2,
        stride: 15,
        ..settings()
    };
    let placement = Placement {
        x: -1,
        y: 1,
        transform: Transform {
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
            rotation: 0,
            width: 3,
            height: 1,
            stride: 12,
        },
    };
    let source = [1, 2, 3, 255, 5, 6, 7, 255, 9, 10, 11, 255];
    let mut output = [42; 30];
    overlay_video(&source, false, &mut output, s, &placement, None, 0).unwrap();
    assert_eq!(&output[..15], &[42; 15]);
    assert_eq!(&output[15..23], &source[4..]);
    assert_eq!(&output[23..], &[42; 7]);
    let unchanged = output;
    for (x, y) in [(i32::MIN, 0), (0, i32::MAX), (3, 0), (0, -1)] {
        let outside = Placement {
            x,
            y,
            transform: placement.transform,
        };
        overlay_video(&source, false, &mut output, s, &outside, None, 0).unwrap();
        assert_eq!(output, unchanged);
    }
}

// 투명 영상은 배경과 합성하고 완전 투명 픽셀·화면 밖 영역·행 패딩은 그대로 둡니다.
#[test]
fn transparent_video_blends_with_existing_canvas() {
    let s = Settings {
        width: 3,
        height: 2,
        stride: 15,
        ..settings()
    };
    let placement = Placement {
        x: -1,
        y: 1,
        transform: Transform {
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
            rotation: 0,
            width: 3,
            height: 1,
            stride: 12,
        },
    };
    let source = [9, 9, 9, 128, 200, 100, 50, 128, 0, 0, 0, 0];
    let mut output = [42; 30];
    for row in output.chunks_mut(15) {
        for pixel in row[..12].as_chunks_mut::<4>().0 {
            *pixel = [10, 20, 30, 255];
        }
    }
    let before = output;
    overlay_video(&source, true, &mut output, s, &placement, None, 0).unwrap();
    assert_eq!(&output[..15], &before[..15]);
    assert_eq!(&output[15..19], &[105, 60, 40, 255]);
    assert_eq!(&output[19..], &before[19..]);
}

// 같은 원본 시계의 컷은 디코더 스레드를 재사용하고 비활성 구간에서는 자원을 해제합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 실제 AVC 표본이 필요합니다."]
fn composition_reuses_cut_decoder_and_releases_inactive() {
    let paths = vec![crate::media::tests::sample("capture-h264.mkv")];
    let mut scene = Scene {
        settings: settings(),
        paths,
        readers: HashMap::new(),
        effects: Vec::new(),
        effect_workspace: effects::Workspace::default(),
        region_stage: Vec::new(),
        layers: vec![
            VideoLayer {
                end_frame: 2,
                ..layer()
            },
            VideoLayer {
                start_frame: 2,
                end_frame: 4,
                ..layer()
            },
        ],
    };
    let mut pixels = vec![0; settings().length().unwrap()];
    scene.render(0, &mut pixels, None, 0).unwrap();
    let thread_id = scene.readers[&layer().clock()]
        .session
        .lock()
        .unwrap()
        .thread
        .as_ref()
        .unwrap()
        .thread()
        .id();
    for frame in [1, 2, 3, 0] {
        scene.render(frame, &mut pixels, None, 0).unwrap();
        assert_eq!(scene.readers.len(), 1);
        assert_eq!(
            scene.readers[&layer().clock()]
                .session
                .lock()
                .unwrap()
                .thread
                .as_ref()
                .unwrap()
                .thread()
                .id(),
            thread_id
        );
    }
    scene.render(4, &mut pixels, None, 0).unwrap();
    assert!(scene.readers.is_empty());
    scene.render(1, &mut pixels, None, 0).unwrap();
    assert_ne!(
        scene.readers[&layer().clock()]
            .session
            .lock()
            .unwrap()
            .thread
            .as_ref()
            .unwrap()
            .thread()
            .id(),
        thread_id
    );
}

// 합성 디코딩 중 취소 후 같은 계획으로 앞 프레임을 다시 정확하게 준비합니다.
#[test]
#[ignore = "EZSHOT_MEDIA_SAMPLES의 4K AVC 표본이 필요합니다."]
fn composition_cancel_recovers_same_scene() {
    // 검사 수명 안에서 유지되는 원자 취소 플래그만 조회합니다.
    extern "C" fn cancelled(context: usize) -> i32 {
        i32::from(unsafe { &*(context as *const AtomicBool) }.load(Ordering::Relaxed))
    }
    let mut scene = Scene {
        settings: settings(),
        paths: vec![crate::media::tests::sample("seek-2160-h264.mkv")],
        layers: (0..8)
            .map(|index| VideoLayer {
                origin_ticks: index as f64 * 100_000.0,
                ..layer()
            })
            .collect(),
        readers: HashMap::new(),
        effects: Vec::new(),
        effect_workspace: effects::Workspace::default(),
        region_stage: Vec::new(),
    };
    let mut pixels = vec![0; settings().length().unwrap()];
    scene.render(0, &mut pixels, None, 0).unwrap();
    let expected = pixels.clone();
    for _ in 0..3 {
        let flag = AtomicBool::new(false);
        std::thread::scope(|scope| {
            scope.spawn(|| {
                std::thread::sleep(std::time::Duration::from_millis(3));
                flag.store(true, Ordering::Relaxed);
            });
            assert_eq!(
                scene.render(
                    25,
                    &mut pixels,
                    Some(cancelled),
                    &flag as *const AtomicBool as usize
                ),
                Err(CANCELLED)
            );
        });
        scene.render(0, &mut pixels, None, 0).unwrap();
        assert_eq!(pixels, expected);
    }
}
