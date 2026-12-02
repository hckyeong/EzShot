use super::*;
use std::time::Instant;

// 화면을 읽지 않고 글자·창 배치와 고엔트로피 질감을 흉내 낸 픽셀을 생성합니다.
fn fixture(width: usize, height: usize, texture: bool) -> Vec<u8> {
    let mut pixels = vec![0; width * height * 3];
    let mut seed = 42u32;
    for (index, pixel) in pixels.chunks_exact_mut(3).enumerate() {
        let (x, y) = (index % width, index / width);
        if texture {
            seed ^= seed << 13;
            seed ^= seed >> 17;
            seed ^= seed << 5;
            pixel.copy_from_slice(&seed.to_le_bytes()[..3]);
        } else {
            let ink = y % 24 < 2 || (y % 24 < 14 && x % 13 < 7);
            pixel.copy_from_slice(if ink { &[210, 220, 235] } else { &[34, 36, 40] });
        }
    }
    pixels
}

// 선택 화면에 전송되는 PNG를 다시 읽어 픽셀이 정확히 보존되는지 확인합니다.
fn decode(png: &[u8]) -> Vec<u8> {
    let mut reader = png::Decoder::new(Cursor::new(png)).read_info().unwrap();
    let mut pixels = vec![0; reader.output_buffer_size().unwrap()];
    let info = reader.next_frame(&mut pixels).unwrap();
    pixels.truncate(info.buffer_size());
    pixels
}

// 빠른 압축과 기존 압축 모두 같은 화면 픽셀을 반환하고 취소를 지킵니다.
#[test]
fn selection_png_lossless_and_cancel() {
    let pixels = fixture(113, 79, true);
    for compression in [png::Compression::Balanced, png::Compression::Fast] {
        let png =
            encode_rgb_with_compression(113, 79, &Cancellation::new(), compression, |y, row| {
                row.copy_from_slice(&pixels[y * 113 * 3..(y + 1) * 113 * 3])
            })
            .unwrap();
        assert_eq!(decode(&png), pixels);
    }
    let cancel = Cancellation::new();
    cancel.cancel();
    assert!(
        encode_rgb_with_compression(113, 79, &cancel, png::Compression::Fast, |_, _| {}).is_err()
    );
}

// 실제 화면 캡처 없이 두 4K 화면 유형의 압축·해제 시간과 전송 크기를 비교합니다.
#[test]
#[ignore = "선택 화면 전달 경로의 명시적 성능 비교"]
fn selection_png_benchmark() {
    let (width, height) = (3840, 2160);
    let mut measurements = Vec::new();
    for texture in [false, true] {
        let pixels = fixture(width, height, texture);
        for round in 0..3 {
            let levels = if round % 2 == 0 {
                [png::Compression::Balanced, png::Compression::Fast]
            } else {
                [png::Compression::Fast, png::Compression::Balanced]
            };
            for compression in levels {
                let start = Instant::now();
                let png = encode_rgb_with_compression(
                    width,
                    height,
                    &Cancellation::new(),
                    compression,
                    |y, row| row.copy_from_slice(&pixels[y * width * 3..(y + 1) * width * 3]),
                )
                .unwrap();
                let encode_ms = start.elapsed().as_secs_f64() * 1000.0;
                let start = Instant::now();
                let decoded = decode(&png);
                let decode_ms = start.elapsed().as_secs_f64() * 1000.0;
                assert_eq!(decoded, pixels);
                measurements.push(json!({"texture":texture,"compression":format!("{compression:?}"),"encodeMs":encode_ms,"decodeMs":decode_ms,"bytes":png.len()}));
            }
        }
    }
    let path = std::env::var_os("EZSHOT_SELECTION_BENCH_RESULT").expect("결과 경로 필요");
    std::fs::write(path, serde_json::to_vec_pretty(&measurements).unwrap()).unwrap();
}
