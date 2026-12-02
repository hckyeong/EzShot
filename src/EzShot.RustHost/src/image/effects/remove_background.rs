// ShareX.ImageEditor 배경 제거 로직. Copyright (c) 2007-2026 ShareX Team.
use super::{manipulations::scale, map};
use crate::{
    image::{
        input::{number, unpremul},
        skia::{Bitmap, Graphics, Surface},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::{collections::VecDeque, sync::Arc};

const TRANSPARENT: u8 = 20;
type Feature = [f32; 4];

struct Working {
    width: usize,
    height: usize,
    alpha: Vec<u8>,
    edges: Vec<f32>,
    likelihood: Vec<f32>,
    penalty: Vec<f32>,
}

// 원본의 경계색 군집, 중심 보호, 연결 영역, 가장자리 페더 순서로 배경을 제거합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    values: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let n = |key: &str| number(values, key, 0.) as f32;
    let sensitivity = n("sensitivity") / 100.;
    let protection = n("center_protection") / 100.;
    let feather = n("edge_feather");
    let ratio = (256. / bitmap.width.max(bitmap.height) as f32).min(1.);
    let width = (bitmap.width as f32 * ratio).round_ties_even().max(1.) as usize;
    let height = (bitmap.height as f32 * ratio).round_ties_even().max(1.) as usize;
    let working = scale(graphics, bitmap, width as u32, height as u32)?;
    let Some(mask) = Working::analyze(&working, protection, cancel)? else {
        return Ok(bitmap.clone());
    };
    let keep = mask.connected(sensitivity, cancel)?;
    let bytes = keep
        .into_iter()
        .flat_map(|removed| [if removed { 0 } else { 255 }; 4])
        .collect();
    let mask = Bitmap::new(width as u32, height as u32, bytes)?;
    let mask = scale(graphics, &mask, bitmap.width, bitmap.height)?;
    let mask = if feather > 0.05 {
        Surface::blur(graphics, &mask, (feather / 3.).max(0.001), cancel)?
    } else {
        mask
    };
    map(bitmap, cancel, |mut p, x, y| {
        let i = ((y * bitmap.width + x) * 4 + 3) as usize;
        p[3] = ((u32::from(p[3]) * u32::from(mask.bytes[i]) + 127) / 255) as u8;
        p
    })
}

impl Working {
    // 작은 분석 영상에서 경계 및 중앙의 밝기·색차·채도 표본을 계산합니다.
    fn analyze(
        bitmap: &Bitmap,
        protection: f32,
        cancel: &Cancellation,
    ) -> HostResult<Option<Self>> {
        let (w, h) = (bitmap.width as usize, bitmap.height as usize);
        let count = w * h;
        let band = ((w.min(h) as f32 * 0.08).round_ties_even() as usize).clamp(1, 24);
        let ix = ((w as f32 * 0.22).round_ties_even() as usize).clamp(band, band.max(w / 2));
        let iy = ((h as f32 * 0.18).round_ties_even() as usize).clamp(band, band.max(h / 2));
        let right = w.saturating_sub(ix + 1).max(ix);
        let bottom = h.saturating_sub(iy + 1).max(iy);
        let mut colors = Vec::with_capacity(count);
        let mut alpha = Vec::with_capacity(count);
        let mut luma = Vec::with_capacity(count);
        let mut border = Vec::new();
        let mut center = Vec::new();
        for (y, row) in bitmap.bytes.chunks_exact(w * 4).enumerate() {
            cancel.check()?;
            for (x, p) in row.chunks_exact(4).enumerate() {
                let color = feature(p);
                colors.push(color);
                alpha.push(p[3]);
                luma.push(color[0]);
                if p[3] <= TRANSPARENT {
                    continue;
                }
                if x < band
                    || x >= w.saturating_sub(band)
                    || y < band
                    || y >= h.saturating_sub(band)
                {
                    border.push(color);
                }
                if ix <= x && x <= right && iy <= y && y <= bottom {
                    center.push(color);
                }
            }
        }
        if border.len() < 12 {
            return Ok(None);
        }
        let backgrounds = prototypes(&border, 4, cancel)?;
        let foreground_samples = foreground(&center, &backgrounds);
        let foregrounds = prototypes(&foreground_samples, 3, cancel)?;
        let background_scale = affinity(&border, &backgrounds, 0.045);
        let foreground_scale = affinity(&foreground_samples, &foregrounds, 0.055);
        let mut edges = vec![0.; count];
        let mut likelihood = vec![0.; count];
        let mut penalty = vec![0.; count];
        for y in 0..h {
            cancel.check()?;
            for x in 0..w {
                let i = y * w + x;
                edges[i] = edge(&luma, x, y, w, h);
                if alpha[i] <= TRANSPARENT {
                    likelihood[i] = 1.;
                    continue;
                }
                let bg = (-nearest(colors[i], &backgrounds) / background_scale).exp();
                let fg = if foregrounds.is_empty() {
                    0.16
                } else {
                    (-nearest(colors[i], &foregrounds) / foreground_scale).exp()
                };
                let probable = bg / (bg + fg + 0.0001);
                likelihood[i] = probable;
                let dx = (x as f32 - (w - 1) as f32 * 0.5) / (w as f32 * 0.5).max(1.);
                let dy = (y as f32 - (h - 1) as f32 * 0.5) / (h as f32 * 0.5).max(1.);
                let t = ((dx.hypot(dy) - 0.22) / 0.78).clamp(0., 1.);
                let center_weight = 1. - t * t * (3. - 2. * t);
                let alpha_lift = 1. - alpha[i] as f32 / 255.;
                penalty[i] =
                    ((1. - probable) * 0.72 + edges[i] * 0.18 + center_weight * protection * 0.22
                        - alpha_lift * 0.12)
                        .max(0.);
            }
        }
        Ok(Some(Self {
            width: w,
            height: h,
            alpha,
            edges,
            likelihood,
            penalty,
        }))
    }

    // 바깥 경계에서 시작하는 8방향 탐색만 배경으로 승인합니다.
    fn connected(&self, sensitivity: f32, cancel: &Cancellation) -> HostResult<Vec<bool>> {
        let (w, h) = (self.width, self.height);
        let mut removed = vec![false; self.alpha.len()];
        let mut queue = VecDeque::new();
        let base = 0.19 + sensitivity * 0.28;
        let certainty = 0.04 + sensitivity * 0.06;
        let mut seed = |i: usize| {
            if !removed[i]
                && (self.alpha[i] <= TRANSPARENT
                    || self.penalty[i] <= base + 0.04
                    || self.likelihood[i] >= 0.82)
            {
                removed[i] = true;
                queue.push_back(i);
            }
        };
        for x in 0..w {
            seed(x);
            seed((h - 1) * w + x);
        }
        for y in 1..h - 1 {
            seed(y * w);
            seed(y * w + w - 1);
        }
        let mut iteration = 0;
        while let Some(i) = queue.pop_front() {
            if iteration % 256 == 0 {
                cancel.check()?;
            }
            iteration += 1;
            let (x, y) = (i % w, i / w);
            for ny in y.saturating_sub(1)..=(y + 1).min(h - 1) {
                for nx in x.saturating_sub(1)..=(x + 1).min(w - 1) {
                    let j = ny * w + nx;
                    if removed[j] {
                        continue;
                    }
                    let allowed =
                        base + (1. - self.edges[j]) * 0.05 + self.likelihood[j] * certainty;
                    if self.alpha[j] <= TRANSPARENT || self.penalty[j] <= allowed {
                        removed[j] = true;
                        queue.push_back(j);
                    }
                }
            }
        }
        Ok(removed)
    }
}

// 비선곱 색을 경계 분류용 밝기, 청색 차이, 적색 차이, 채도로 바꿉니다.
fn feature(p: &[u8]) -> Feature {
    let [r, g, b] = [p[2], p[1], p[0]].map(|channel| unpremul(channel, p[3]) as f32 / 255.);
    let l = r * 0.2126 + g * 0.7152 + b * 0.0722;
    [
        l,
        (b - l) * 1.15,
        (r - l) * 1.15,
        r.max(g.max(b)) - r.min(g.min(b)),
    ]
}

// 원래 가중 특징 거리의 제곱입니다.
fn distance(a: Feature, b: Feature) -> f32 {
    (a[0] - b[0]).powi(2) * 0.52
        + (a[1] - b[1]).powi(2) * 0.94
        + (a[2] - b[2]).powi(2) * 0.94
        + (a[3] - b[3]).powi(2) * 0.35
}

// 가장 가까운 대표색과의 실제 거리를 구합니다.
fn nearest(color: Feature, centers: &[Feature]) -> f32 {
    if centers.is_empty() {
        return 1.;
    }
    centers
        .iter()
        .map(|&center| distance(color, center))
        .fold(f32::MAX, f32::min)
        .sqrt()
}

// 배경과 충분히 다른 중앙 표본의 후보를 원본 기준으로 고릅니다.
fn foreground(center: &[Feature], background: &[Feature]) -> Vec<Feature> {
    if center.is_empty() || background.is_empty() {
        return center.to_vec();
    }
    let distances: Vec<_> = center.iter().map(|&p| nearest(p, background)).collect();
    let mean = distances.iter().sum::<f32>() / center.len() as f32;
    let max = distances.iter().copied().fold(0., f32::max);
    let select = |cutoff| {
        center
            .iter()
            .zip(&distances)
            .filter_map(|(&p, &distance)| (distance >= cutoff).then_some(p))
            .collect::<Vec<_>>()
    };
    let sample = select(mean + (max - mean) * 0.18);
    if sample.len() >= 16.max(center.len() / 8) {
        return sample;
    }
    let sample = select(mean);
    if sample.len() >= 8 {
        sample
    } else {
        center.to_vec()
    }
}

// 가장 먼 색을 초기점으로 선택한 뒤 원본의 다섯 회 군집 갱신을 적용합니다.
fn prototypes(
    samples: &[Feature],
    count: usize,
    cancel: &Cancellation,
) -> HostResult<Vec<Feature>> {
    if samples.is_empty() {
        return Ok(Vec::new());
    }
    let count = samples.len().min(count);
    let mut centers = vec![samples[0]];
    for _ in 1..count {
        cancel.check()?;
        let mut farthest = (-1., samples[0]);
        for &color in samples {
            let edge = nearest(color, &centers);
            if edge > farthest.0 {
                farthest = (edge, color);
            }
        }
        centers.push(farthest.1);
    }
    for _ in 0..5 {
        cancel.check()?;
        let mut sums = vec![[0.; 4]; count];
        let mut counts = vec![0; count];
        for &color in samples {
            let index = (0..count)
                .min_by(|&a, &b| {
                    distance(color, centers[a]).total_cmp(&distance(color, centers[b]))
                })
                .unwrap_or(0);
            counts[index] += 1;
            for (sum, c) in sums[index].iter_mut().zip(color) {
                *sum += c;
            }
        }
        for i in 0..count {
            centers[i] = if counts[i] == 0 {
                samples[i * samples.len() / count]
            } else {
                sums[i].map(|v| v / counts[i] as f32)
            };
        }
    }
    Ok(centers)
}

// 표본의 평균 대표색 거리를 이용해 분류 스케일을 계산합니다.
fn affinity(samples: &[Feature], centers: &[Feature], fallback: f32) -> f32 {
    if samples.is_empty() || centers.is_empty() {
        return fallback;
    }
    let average = samples.iter().map(|&p| nearest(p, centers)).sum::<f32>() / samples.len() as f32;
    (average * 2.8 + fallback * 0.4).max(fallback)
}

// 작은 분석 크기에서 Sobel 밝기 경계의 크기를 계산합니다.
fn edge(luma: &[f32], x: usize, y: usize, w: usize, h: usize) -> f32 {
    let (x0, x2) = (x.saturating_sub(1), (x + 1).min(w - 1));
    let (y0, y2) = (y.saturating_sub(1), (y + 1).min(h - 1));
    let at = |x, y: usize| luma[y * w + x];
    let dx = -at(x0, y0) + at(x2, y0) - 2. * at(x0, y) + 2. * at(x2, y) - at(x0, y2) + at(x2, y2);
    let dy = -at(x0, y0) - 2. * at(x, y0) - at(x2, y0) + at(x0, y2) + 2. * at(x, y2) + at(x2, y2);
    (dx.hypot(dy) / 1.35).clamp(0., 1.)
}
