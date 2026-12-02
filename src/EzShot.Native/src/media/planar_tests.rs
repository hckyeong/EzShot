use crate::media::{ffv1::Ffv1Decoder, tests::sample, transform::FrameTransform};
use crate::raster::Transform;
use std::os::windows::process::CommandExt;
use std::sync::atomic::AtomicBool;

// 형식별 표시·축소·자르기 결과를 기존 엔진과 비교하고 모든 차이를 한 번에 기록합니다.
#[test]
#[ignore = "FFV1 표본과 기준 FFmpeg·결과 폴더가 필요합니다."]
fn ffv1_display_comparison() {
    let root = std::path::PathBuf::from(std::env::var_os("EZSHOT_MEDIA_SAMPLES").unwrap());
    let manifest = std::fs::read_to_string(root.join("ffv1-cases.tsv")).unwrap();
    let ffmpeg = std::env::var_os("EZSHOT_REFERENCE_FFMPEG").unwrap();
    let output = std::path::PathBuf::from(std::env::var_os("EZSHOT_MEDIA_OUTPUT").unwrap());
    let mut report =
        String::from("원본,조건,전체바이트,차이바이트,최대차이,평균차이,알파차이,첫차이\n");
    let mut failed = 0;
    for line in manifest
        .lines()
        .filter(|line| line.contains("-v3-c2-q1-s9-crc1.mkv"))
    {
        let name = line.split('\t').next().unwrap();
        let (sw, sh) = if name.contains("-even-") {
            (64, 48)
        } else {
            (73, 49)
        };
        let crop_width = if sw == 64 { 50 } else { 58 };
        for (label, w, h, cropped) in [
            ("원본", sw, sh, false),
            ("축소", sw / 2, sh / 2, false),
            ("자르기", crop_width / 2, 16, true),
        ] {
            let filter = if cropped {
                format!("format=bgra,crop={crop_width}:32:7:5:exact=1,scale={w}:{h}:flags=bilinear")
            } else {
                format!("scale={w}:{h}:flags=bilinear,format=bgra")
            };
            let reference = std::process::Command::new(&ffmpeg)
                .creation_flags(0x08000000)
                .args(["-hide_banner", "-loglevel", "error", "-nostdin", "-i"])
                .arg(root.join(name))
                .args([
                    "-vf",
                    &filter,
                    "-frames:v",
                    "3",
                    "-pix_fmt",
                    "bgra",
                    "-f",
                    "rawvideo",
                    "pipe:1",
                ])
                .output()
                .unwrap();
            assert!(
                reference.status.success(),
                "{}",
                String::from_utf8_lossy(&reference.stderr)
            );
            let cancel = AtomicBool::new(false);
            let mut decoder = Ffv1Decoder::try_open(&sample(name), &cancel)
                .unwrap()
                .unwrap();
            let mut renderer = FrameTransform::default();
            let request = Transform {
                left: if cropped { 7.0 / sw as f64 } else { 0.0 },
                top: if cropped { 5.0 / sh as f64 } else { 0.0 },
                right: if cropped {
                    (7 + crop_width) as f64 / sw as f64
                } else {
                    1.0
                },
                bottom: if cropped { 37.0 / sh as f64 } else { 1.0 },
                rotation: 0,
                width: w,
                height: h,
                stride: w * 4,
            };
            let mut actual = Vec::new();
            for _ in 0..3 {
                let raw = decoder.read_raw(None, true, &cancel).unwrap().unwrap();
                let rendered = renderer.render(&raw, request, &cancel).unwrap();
                actual.extend_from_slice(&rendered.pixels);
            }
            assert_eq!(actual.len(), reference.stdout.len());
            let mut differences = 0;
            let mut maximum = 0;
            let mut sum = 0u64;
            let mut alpha = 0;
            let mut first = String::new();
            for (i, (&a, &e)) in actual.iter().zip(&reference.stdout).enumerate() {
                let delta = a.abs_diff(e);
                if delta != 0 {
                    differences += 1;
                    if i % 4 == 3 {
                        alpha += 1;
                    }
                    if first.is_empty() {
                        first = format!("{i}:{a}/{e}");
                    }
                }
                maximum = maximum.max(delta);
                sum += u64::from(delta);
            }
            report.push_str(&format!(
                "{name},{label},{},{differences},{maximum},{:.6},{alpha},{first}\n",
                actual.len(),
                sum as f64 / actual.len() as f64
            ));
            // 표시 단계의 정수 보간은 채널당 한 단계 이내이며 원본 평면의 무손실 검사는 별도로 엄격 비교합니다.
            if maximum > 1 || sum as f64 / actual.len() as f64 >= 0.25 {
                failed += 1;
            }
            std::fs::write(output.join(format!("{name}.{label}.actual.bgra")), &actual).unwrap();
            std::fs::write(
                output.join(format!("{name}.{label}.expected.bgra")),
                &reference.stdout,
            )
            .unwrap();
        }
    }
    std::fs::write(output.join("ffv1-display-comparison.csv"), report).unwrap();
    assert_eq!(failed, 0, "표시 변환 비교 결과를 확인하세요.");
}

// 버전별 앞뒤 탐색·끝·취소 뒤 복구가 순차 표시 프레임과 동일한지 검사합니다.
#[test]
#[ignore = "FFV1 재현 표본 폴더가 필요합니다."]
fn ffv1_source_seek_cancel_and_end() {
    use std::sync::atomic::Ordering;
    for name in [
        "ffv1-yuv444p-v0-c0-q0-s1-crc0.mkv",
        "ffv1-yuv444p-v1-c-2-q1-s1-crc0.mkv",
        "ffv1-bgra-v3-c2-q1-s9-crc1.mkv",
    ] {
        let cancel = AtomicBool::new(false);
        let mut decoder = Ffv1Decoder::try_open(&sample(name), &cancel)
            .unwrap()
            .unwrap();
        let mut baseline = Vec::new();
        while let Some(frame) = decoder.read(None, &cancel).unwrap() {
            baseline.push((frame.timestamp, frame.pixels.to_vec()));
        }
        assert_eq!(baseline.len(), 13);
        for index in [0, 9, 4, 12, 1, 7, 0] {
            let frame = decoder
                .read(Some(baseline[index].0), &cancel)
                .unwrap()
                .unwrap();
            assert_eq!(frame.timestamp, baseline[index].0);
            assert_eq!(&*frame.pixels, &baseline[index].1);
        }
        assert!(
            decoder
                .read(Some(decoder.info.duration), &cancel)
                .unwrap()
                .is_none()
        );
        cancel.store(true, Ordering::Relaxed);
        assert!(matches!(
            decoder.read(Some(baseline[6].0), &cancel),
            Err(crate::CANCELLED)
        ));
        cancel.store(false, Ordering::Relaxed);
        let recovered = decoder.read(Some(baseline[6].0), &cancel).unwrap().unwrap();
        assert_eq!(&*recovered.pixels, &baseline[6].1);
    }
}
