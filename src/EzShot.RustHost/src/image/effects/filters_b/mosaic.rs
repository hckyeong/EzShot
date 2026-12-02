use super::{Rgba, argb, bilinear, byte, color_at, hash, integer, map, number, packed, percent};
use crate::{
    image::skia::{Bitmap, Graphics, Point, Style, Surface},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::{f32::consts::PI, sync::Arc};

// 색만 변화시키고 기존 알파를 남기는 원본 공용 채도 증가 공식입니다.
pub(super) fn boost_saturation(mut color: Rgba, amount: f32) -> Rgba {
    let [r, g, b, _] = color.map(f32::from);
    let gray = (r + g + b) / 3.0;
    for value in &mut color[..3] {
        *value = byte(gray + (*value as f32 - gray) * (1.0 + amount));
    }
    color
}

// 원본 유리 셀용 32비트 해시와 좌표 주기를 유지합니다.
fn glass_hash(x: i32, y: i32, seed: u32) -> f32 {
    let mut h = (x as u32)
        .wrapping_mul(374761393)
        .wrapping_add((y as u32).wrapping_mul(668265263))
        ^ seed;
    h ^= h >> 16;
    h = h.wrapping_mul(0x7feb352d);
    h ^= h >> 15;
    h = h.wrapping_mul(0x846ca68b);
    h ^= h >> 16;
    (h & 0xffffff) as f32 / 16777215.0
}

// 원본의 위치가 옮겨진 색 유리 셀과 최근접 두 점 사이 납 테두리를 적용합니다.
pub(super) fn stained_glass(
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let tile = integer(args, "tile_size", 22).clamp(6, 120);
    let irregularity = percent(args, "irregularity", 55.0);
    let lead_width = number(args, "lead_width", 1.8).clamp(0.0, 12.0);
    let lead_opacity = percent(args, "lead_opacity", 85.0);
    let color_boost = percent(args, "color_boost", 20.0);
    let (width, height) = (source.width as i32, source.height as i32);
    let cols = (width + tile - 1) / tile + 2;
    let rows = (height + tile - 1) / tile + 2;
    let jitter = tile as f32 * 0.5 * irregularity;
    let base_seed = 1337u32.wrapping_mul(2246822519);
    let mut grid = Vec::new();
    grid.try_reserve_exact((rows * cols) as usize)
        .map_err(|error| error.to_string())?;
    for y in 0..rows {
        cancel.check()?;
        for x in 0..cols {
            let bx = ((x - 1) as f32 + 0.5) * tile as f32;
            let by = ((y - 1) as f32 + 0.5) * tile as f32;
            let ox = (glass_hash(x, y, base_seed ^ 0x9e3779b9) * 2.0 - 1.0) * jitter;
            let oy = (glass_hash(x, y, base_seed ^ 0x85ebca6b) * 2.0 - 1.0) * jitter;
            let cx = (bx + ox).clamp(0.0, (width - 1) as f32);
            let cy = (by + oy).clamp(0.0, (height - 1) as f32);
            let mut sample = color_at(
                source,
                cx.round_ties_even() as i32,
                cy.round_ties_even() as i32,
            );
            if color_boost > 0.0 {
                sample = boost_saturation(sample, color_boost);
            }
            grid.push((cx, cy, sample));
        }
    }
    map(source, cancel, |mut color, x, y| {
        let (gx, gy) = (x as i32 / tile + 1, y as i32 / tile + 1);
        let mut nearest = f32::MAX;
        let mut second = f32::MAX;
        for ny in gy - 1..=gy + 1 {
            for nx in gx - 1..=gx + 1 {
                let (cx, cy, cell_color) = grid[(ny * cols + nx) as usize];
                let (dx, dy) = (x as f32 - cx, y as f32 - cy);
                let distance = dx * dx + dy * dy;
                if distance < nearest {
                    second = nearest;
                    nearest = distance;
                    color = cell_color;
                } else if distance < second {
                    second = distance;
                }
            }
        }
        if lead_width > 0.0 && second < f32::MAX {
            let gap = (second.sqrt() - nearest.sqrt()) * 0.5;
            if gap < lead_width {
                let keep = 1.0 - (lead_opacity * (1.0 - gap / lead_width)).clamp(0.0, 1.0);
                for channel in &mut color[..3] {
                    *channel = byte(*channel as f32 * keep);
                }
            }
        }
        color
    })
}

// Voronoi 원본 C#의 부호 유지 우측 시프트를 그대로 적용합니다.
pub(super) fn voronoi_seed(mut state: i32) -> i32 {
    state ^= state << 13;
    state ^= state >> 17;
    state ^ (state << 5)
}

// 원본 선입력 셀 순서로 최근접 seed를 배정하여 평균 색과 공유 경계를 그립니다.
pub(super) fn voronoi(source: &Bitmap, args: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let count = integer(args, "cell_count", 300).clamp(2, 5000) as usize;
    let (width, height) = (source.width as i32, source.height as i32);
    let cell = ((width * height) as f32 / count as f32).sqrt() * 2.0;
    let cols = (width as f32 / cell).ceil().max(1.0) as i32;
    let rows = (height as f32 / cell).ceil().max(1.0) as i32;
    let mut grid = vec![Vec::new(); (cols * rows) as usize];
    let mut seeds = Vec::with_capacity(count);
    let mut state = 42;
    for i in 0..count {
        state = voronoi_seed(state);
        let x = (state & i32::MAX) as f32 / i32::MAX as f32 * width as f32;
        state = voronoi_seed(state);
        let y = (state & i32::MAX) as f32 / i32::MAX as f32 * height as f32;
        let col = ((x / cell) as i32).clamp(0, cols - 1);
        let row = ((y / cell) as i32).clamp(0, rows - 1);
        grid[(row * cols + col) as usize].push(i);
        seeds.push((x, y));
    }
    let mut sums = vec![[0u64; 4]; count];
    let mut assignment = Vec::new();
    assignment
        .try_reserve_exact((width * height) as usize)
        .map_err(|error| error.to_string())?;
    for y in 0..height {
        cancel.check()?;
        let row = ((y as f32 / cell) as i32).clamp(0, rows - 1);
        for x in 0..width {
            let col = ((x as f32 / cell) as i32).clamp(0, cols - 1);
            let (mut best, mut distance) = (0, f32::MAX);
            for r in 0.max(row - 2)..=(rows - 1).min(row + 2) {
                for c in 0.max(col - 2)..=(cols - 1).min(col + 2) {
                    for &i in &grid[(r * cols + c) as usize] {
                        let (sx, sy) = seeds[i];
                        let (dx, dy) = (x as f32 - sx, y as f32 - sy);
                        let d = dx * dx + dy * dy;
                        if d < distance {
                            distance = d;
                            best = i;
                        }
                    }
                }
            }
            let [r, g, b, _] = color_at(source, x, y).map(u64::from);
            sums[best][0] += r;
            sums[best][1] += g;
            sums[best][2] += b;
            sums[best][3] += 1;
            assignment.push(best as u16);
        }
    }
    let colors: Vec<[u8; 3]> = sums
        .into_iter()
        .map(|[r, g, b, n]| {
            let n = n.max(1);
            [(r / n) as u8, (g / n) as u8, (b / n) as u8]
        })
        .collect();
    let draw_edges = args["draw_edges"].as_bool().unwrap_or(true);
    let edge_dist = (number(args, "edge_thickness", 1.0).ceil() as i32).max(1);
    let [a, r, g, b] = argb(args, "edge_color", 0xff00_0000).to_be_bytes();
    map(source, cancel, |pixel, x, y| {
        let (x, y) = (x as i32, y as i32);
        let index = y * width + x;
        let seed = assignment[index as usize];
        if draw_edges
            && (1..=edge_dist).any(|d| {
                (x + d < width && assignment[(index + d) as usize] != seed)
                    || (y + d < height && assignment[(index + d * width) as usize] != seed)
            })
        {
            return [r, g, b, a];
        }
        let [r, g, b] = colors[seed as usize];
        [r, g, b, pixel[3]]
    })
}

// 육각형 또는 삼각형 채움의 원본 샘플과 둥근 이음선으로 각 타일을 렌더링합니다.
pub(super) fn polygon(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let size = integer(args, "cell_size", 24).clamp(8, 80) as f32;
    let stroke_width = number(args, "border_width", 1.0).clamp(0.0, 6.0);
    let stroke_alpha = byte(255.0 * percent(args, "border_opacity", 45.0));
    let randomness = percent(args, "randomness", 18.0);
    let seed = 9031;
    let (width, height) = (source.width as f32, source.height as f32);
    let mut target = Surface::bgra(graphics.clone(), source.width, source.height, None)?;
    let mut draw = |points: &[Point], x: f32, y: f32| {
        target.polyline(
            points,
            true,
            Style {
                fill: Some(packed(bilinear(source, x, y))),
                stroke: u32::from(stroke_alpha) << 24,
                width: if stroke_alpha == 0 { 0.0 } else { stroke_width },
            },
        )
    };
    if integer(args, "shape", 0) == 0 {
        let radius = size * 0.5;
        let vert = 1.7320508 * radius;
        let horiz = 1.5 * radius;
        let jitter = randomness * radius * 0.45;
        for col in -1i32.. {
            cancel.check()?;
            let x = radius + col as f32 * horiz;
            if x > width + radius {
                break;
            }
            let start = radius + if col & 1 != 0 { vert * 0.5 } else { 0.0 };
            let mut y = start - vert;
            while y < height + radius {
                let (gx, gy) = (col + 4096, ((y + vert) / vert.max(0.0001)).floor() as i32);
                let cx = x + (hash(gx, gy, seed ^ 17) * 2.0 - 1.0) * jitter;
                let cy = y + (hash(gx, gy, seed ^ 73) * 2.0 - 1.0) * jitter;
                let vertices: [Point; 6] = std::array::from_fn(|i| {
                    let angle = (PI / 3.0) * i as f32 - PI / 6.0;
                    Point::new(cx + angle.cos() * radius, cy + angle.sin() * radius)
                });
                draw(&vertices, cx, cy)?;
                y += vert;
            }
        }
    } else {
        let altitude = size * 0.8660254;
        let half = size * 0.5;
        let jitter = randomness * size * 0.30;
        let (rows, cols) = (
            (height / altitude).ceil() as i32 + 2,
            (width / half).ceil() as i32 + 2,
        );
        for row in -1..rows {
            cancel.check()?;
            let y = row as f32 * altitude;
            for col in -1..cols {
                let x = col as f32 * half;
                let points = if (row + col) & 1 == 0 {
                    [
                        Point::new(x, y + altitude),
                        Point::new(x + half, y),
                        Point::new(x + size, y + altitude),
                    ]
                } else {
                    [
                        Point::new(x, y),
                        Point::new(x + size, y),
                        Point::new(x + half, y + altitude),
                    ]
                };
                let [p, q, r] = points;
                let cx =
                    (p.x + q.x + r.x) / 3.0 + (hash(col, row, seed ^ 173) * 2.0 - 1.0) * jitter;
                let cy =
                    (p.y + q.y + r.y) / 3.0 + (hash(col, row, seed ^ 719) * 2.0 - 1.0) * jitter;
                draw(&points, cx, cy)?;
            }
        }
    }
    target.into_bitmap()
}
