use super::{Geometry, axis::Axis};

// 제한 범위 BT.601의 입력을 16비트 소수 정밀도로 보관해 RGB 왕복의 반올림을 줄입니다.
pub(super) fn luma(pixel: [u32; 4]) -> u32 {
    16 * 65536 + pixel[0] * 6416 + pixel[1] * 33039 + pixel[2] * 16829
}

// 인접 두 픽셀의 색상 성분을 합치되 픽셀당 8비트 양자화는 하지 않습니다.
pub(super) fn chroma(first: [u32; 4], second: [u32; 4]) -> (u32, u32) {
    let b = (first[0] + second[0]) as i64;
    let g = (first[1] + second[1]) as i64;
    let r = (first[2] + second[2]) as i64;
    let u = (2 * 128 * 65536 + b * 28784 - g * 19055 - r * 9729 + 1) / 2;
    let v = (2 * 128 * 65536 - b * 4663 - g * 24121 + r * 28784 + 1) / 2;
    (u as u32, v as u32)
}

// 휘도와 수평 색상 성분의 서로 다른 격자를 같은 출력 행에 누적합니다.
pub(super) fn horizontal(
    source: &[u8],
    geometry: &Geometry,
    y: usize,
    luma_axis: &Axis,
    chroma_axis: &Axis,
    row: &mut [u32],
) {
    for (x, target) in row.as_chunks_mut::<4>().0.iter_mut().enumerate() {
        let mut yy = 0u64;
        let mut uu = 0u64;
        let mut vv = 0u64;
        for tap in luma_axis.at(x) {
            yy += luma(geometry.pixel(source, tap.index, y)) as u64 * tap.weight as u64;
        }
        for tap in chroma_axis.at(x) {
            let (u, v) = chroma(
                geometry.pixel(source, tap.index * 2, y),
                geometry.pixel(source, tap.index * 2 + 1, y),
            );
            uu += u as u64 * tap.weight as u64;
            vv += v as u64 * tap.weight as u64;
        }
        *target = [
            ((yy + 32768) >> 16) as u32,
            ((uu + 32768) >> 16) as u32,
            ((vv + 32768) >> 16) as u32,
            255 * 65536,
        ];
    }
}

// 보간한 제한 범위 색상을 불투명 BGRA로 되돌립니다.
pub(super) fn finish(input: &[u64], output: &mut [u8]) {
    for (input, output) in input
        .as_chunks::<4>()
        .0
        .iter()
        .zip(output.as_chunks_mut::<4>().0)
    {
        let y = ((input[0] + 32768) >> 16) as i64 - 16 * 65536;
        let u = ((input[1] + 32768) >> 16) as i64 - 128 * 65536;
        let v = ((input[2] + 32768) >> 16) as i64 - 128 * 65536;
        let yy = y * 76309 + (1 << 31);
        output[0] = ((yy + u * 132201) >> 32).clamp(0, 255) as u8;
        output[1] = ((yy - u * 25675 - v * 53279) >> 32).clamp(0, 255) as u8;
        output[2] = ((yy + v * 104597) >> 32).clamp(0, 255) as u8;
        output[3] = 255;
    }
}
