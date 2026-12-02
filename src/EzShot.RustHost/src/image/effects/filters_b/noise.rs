use super::{Rgba, byte, color_at, hash, integer, lerp, luminance, map, number, percent, zeroes};
use crate::{
    image::skia::Bitmap,
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;

const PERMUTATION: [u8; 256] = [
    151, 160, 137, 91, 90, 15, 131, 13, 201, 95, 96, 53, 194, 233, 7, 225, 140, 36, 103, 30, 69,
    142, 8, 99, 37, 240, 21, 10, 23, 190, 6, 148, 247, 120, 234, 75, 0, 26, 197, 62, 94, 252, 219,
    203, 117, 35, 11, 32, 57, 177, 33, 88, 237, 149, 56, 87, 174, 20, 125, 136, 171, 168, 68, 175,
    74, 165, 71, 134, 139, 48, 27, 166, 77, 146, 158, 231, 83, 111, 229, 122, 60, 211, 133, 230,
    220, 105, 92, 41, 55, 46, 245, 40, 244, 102, 143, 54, 65, 25, 63, 161, 1, 216, 80, 73, 209, 76,
    132, 187, 208, 89, 18, 169, 200, 196, 135, 130, 116, 188, 159, 86, 164, 100, 109, 198, 173,
    186, 3, 64, 52, 217, 226, 250, 124, 123, 5, 202, 38, 147, 118, 126, 255, 82, 85, 212, 207, 206,
    59, 227, 47, 16, 58, 17, 182, 189, 28, 42, 223, 183, 170, 213, 119, 248, 152, 2, 44, 154, 163,
    70, 221, 153, 101, 155, 167, 43, 172, 9, 129, 22, 39, 253, 19, 98, 108, 110, 79, 113, 224, 232,
    178, 185, 112, 104, 218, 246, 97, 228, 251, 34, 242, 193, 238, 210, 144, 12, 191, 179, 162,
    241, 81, 51, 145, 235, 249, 14, 239, 107, 49, 192, 214, 31, 181, 199, 106, 157, 184, 84, 204,
    176, 115, 121, 50, 45, 127, 4, 150, 254, 138, 236, 205, 93, 222, 114, 67, 29, 24, 72, 243, 141,
    128, 195, 78, 66, 215, 61, 156, 180,
];

// 격자 양쪽의 1차·2차 도함수를 잇는 원래 Perlin 5차 곡선입니다.
fn fade(value: f32) -> f32 {
    value * value * value * (value * (value * 6.0 - 15.0) + 10.0)
}

// 네 그리드 꼭짓점의 방향벡터 내적을 보간합니다.
fn gradient_noise(x: f32, y: f32) -> f32 {
    let (xfloor, yfloor) = (x.floor(), y.floor());
    let (xi, yi) = (xfloor as i32, yfloor as i32);
    let (u, v) = (x - xfloor, y - yfloor);
    let sample = |dx: i32, dy: i32| {
        let first = PERMUTATION[((xi + dx) & 255) as usize] as i32;
        let hash = PERMUTATION[((first + yi + dy) & 255) as usize];
        let position = (u - dx as f32, v - dy as f32);
        let a = if hash & 1 == 0 {
            position.0
        } else {
            -position.0
        };
        let b = if hash & 2 == 0 {
            position.1
        } else {
            -position.1
        };
        a + b
    };
    lerp(
        lerp(sample(0, 0), sample(1, 0), fade(u)),
        lerp(sample(0, 1), sample(1, 1), fade(u)),
        fade(v),
    )
}

// 시드와 옥타브에 따라 원본 위상 이동 및 진폭으로 그래디언트 노이즈를 합성합니다.
fn octave_noise(x: f32, y: f32, octaves: i32, persistence: f32, seed: f32) -> f32 {
    let (mut value, mut total) = (0.0, 0.0);
    let (mut frequency, mut amplitude) = (1.0, 1.0);
    for octave in 0..octaves {
        let off_x = seed * 137.3 + octave as f32 * 47.7;
        let off_y = seed * 251.1 + octave as f32 * 89.3;
        value += gradient_noise(x * frequency + off_x, y * frequency + off_y) * amplitude;
        total += amplitude;
        frequency *= 2.0;
        amplitude *= persistence;
    }
    if total > 0.0 { value / total } else { 0.0 }
}

// 단색 또는 개별 채널의 개선형 Perlin 노이즈를 원본 불투명도에서 혼합합니다.
pub(super) fn perlin(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let strength = percent(args, "strength", 50.0);
    if strength <= 0.0 {
        return Ok(source.clone());
    }
    let scale = 1.0 / number(args, "scale", 64.0).max(1.0);
    let octaves = integer(args, "octaves", 4).clamp(1, 8);
    let persistence = number(args, "persistence", 0.5).clamp(0.0, 1.0);
    let monochrome = args["monochrome"].as_bool().unwrap_or(true);
    map(source, cancel, |mut rgb, x, y| {
        let n = |seed| {
            (octave_noise(
                x as f32 * scale,
                y as f32 * scale,
                octaves,
                persistence,
                seed,
            ) + 1.0)
                * 0.5
        };
        let r = n(0.0);
        let values = if monochrome {
            [r; 3]
        } else {
            [r, n(1.0), n(2.0)]
        };
        for (channel, noise) in rgb[..3].iter_mut().zip(values) {
            *channel = byte(lerp(*channel as f32 / 255.0, noise, strength) * 255.0);
        }
        rgb
    })
}

// 원래 픽셀 정렬의 색상 각도를 0~1 순환 좌표로 구합니다.
fn hue_metric(pixel: Rgba) -> f32 {
    let [r, g, b, _] = pixel.map(|v| v as f32 / 255.0);
    let max = r.max(g).max(b);
    let min = r.min(g).min(b);
    let delta = max - min;
    if delta <= 0.0001 {
        return 0.0;
    }
    let hue = if max == r {
        ((g - b) / delta) % 6.0
    } else if max == g {
        (b - r) / delta + 2.0
    } else {
        (r - g) / delta + 4.0
    };
    let hue = hue / 6.0;
    if hue < 0.0 { hue + 1.0 } else { hue }
}

type SortPixel = (f32, usize);

// 같은 색상 각도에서의 픽셀 교환도 기존 .NET Array.Sort와 같은 최대 힙을 적용합니다.
fn sift_heap(span: &mut [SortPixel], mut root: usize) {
    let value = span[root];
    while root < span.len() / 2 {
        let mut child = root * 2 + 1;
        if child + 1 < span.len() && span[child].0 < span[child + 1].0 {
            child += 1;
        }
        if value.0 >= span[child].0 {
            break;
        }
        span[root] = span[child];
        root = child;
    }
    span[root] = value;
}

// 원본 런타임처럼 값이 큰 경계쌍만 교환합니다.
fn swap_greater(span: &mut [SortPixel], a: usize, b: usize) {
    if span[a].0 > span[b].0 {
        span.swap(a, b);
    }
}

// 중간값 분할과 짧은 삽입 정렬로 원본 배열 정렬과 같은 동률 순서를 유지합니다.
fn sort_span(mut span: &mut [SortPixel], mut depth: u32) {
    while span.len() > 1 {
        let len = span.len();
        if len <= 16 {
            if len <= 3 {
                swap_greater(span, 0, 1);
                if len == 3 {
                    swap_greater(span, 0, 2);
                    swap_greater(span, 1, 2);
                }
            } else {
                for i in 1..len {
                    let mut j = i;
                    while j > 0 && span[j].0 < span[j - 1].0 {
                        span.swap(j, j - 1);
                        j -= 1;
                    }
                }
            }
            return;
        }
        if depth == 0 {
            for parent in (0..len / 2).rev() {
                sift_heap(span, parent);
            }
            for end in (1..len).rev() {
                span.swap(0, end);
                sift_heap(&mut span[..end], 0);
            }
            return;
        }
        depth -= 1;
        let end = len - 1;
        let middle = end / 2;
        swap_greater(span, 0, middle);
        swap_greater(span, 0, end);
        swap_greater(span, middle, end);
        let pivot = span[middle].0;
        span.swap(middle, end - 1);
        let (mut left, mut right) = (0, end - 1);
        while left < right {
            left += 1;
            while span[left].0 < pivot {
                left += 1;
            }
            right -= 1;
            while span[right].0 > pivot {
                right -= 1;
            }
            if left < right {
                span.swap(left, right);
            }
        }
        span.swap(left, end - 1);
        let (lower, upper) = span.split_at_mut(left);
        sort_span(&mut upper[1..], depth);
        span = lower;
    }
}

// 방향과 임계값별 연속 구간을 찾아 원래 길이로 나누고 선택된 픽셀 순서를 바꿉니다.
pub(super) fn pixel_sort(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let vertical = integer(args, "direction", 1) != 0;
    let hue = integer(args, "metric", 0) == 1;
    let low = percent(args, "threshold_low", 12.0);
    let high = percent(args, "threshold_high", 85.0);
    let range = low.min(high)..=low.max(high);
    let min = integer(args, "min_span_length", 8).clamp(2, 256) as usize;
    let max = integer(args, "max_span_length", 120).clamp(min as i32, 512) as usize;
    let probability = percent(args, "sort_probability", 85.0);
    let (w, h) = (source.width as usize, source.height as usize);
    let (lines, len, salt) = if vertical { (w, h, 7723) } else { (h, w, 1187) };
    let mut output = zeroes(source.bytes.len())?;
    output.copy_from_slice(&source.bytes);
    let mut segment = Vec::with_capacity(max);
    for line in 0..lines {
        cancel.check()?;
        let coords = |p: usize| if vertical { (line, p) } else { (p, line) };
        let index = |p: usize| {
            let (x, y) = coords(p);
            (y * w + x) * 4
        };
        let metric = |p: usize| {
            let (x, y) = coords(p);
            let pixel = color_at(source, x as i32, y as i32);
            if hue {
                hue_metric(pixel)
            } else {
                luminance(pixel) / 255.0
            }
        };
        let mut p = 0;
        while p < len {
            if !range.contains(&metric(p)) {
                p += 1;
                continue;
            }
            let mut start = p;
            p += 1;
            while p < len && range.contains(&metric(p)) {
                p += 1;
            }
            while p - start >= min {
                let count = (p - start).min(max);
                let (x, y) = coords(start);
                if hash(x as i32, y as i32, 3110 ^ salt) <= probability {
                    segment.clear();
                    segment.extend((start..start + count).map(|i| (metric(i), index(i))));
                    sort_span(&mut segment, 2 * (count.ilog2() + 1));
                    for (dst, (_, src)) in (start..start + count).zip(&segment) {
                        let dst = index(dst);
                        output[dst..dst + 4].copy_from_slice(&source.bytes[*src..*src + 4]);
                    }
                }
                start += count;
            }
        }
    }
    Bitmap::new(source.width, source.height, output)
}
