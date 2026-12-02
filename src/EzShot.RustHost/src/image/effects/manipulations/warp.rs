use super::super::map;
use crate::{
    image::{
        input::{choice, number, parse_color, unpremul},
        platform::bounded_file,
        skia::{Bitmap, Graphics, MAX_IMAGE_BYTES},
    },
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::{ffi::OsString, os::windows::ffi::OsStringExt, path::PathBuf, sync::Arc};

type Pixel = [u8; 4];
type Coord = [f32; 2];

#[link(name = "kernel32")]
unsafe extern "system" {
    fn ExpandEnvironmentStringsW(source: *const u16, destination: *mut u16, size: u32) -> u32;
}

struct Source<'a> {
    bitmap: &'a Bitmap,
    width: f32,
    height: f32,
    right: f32,
    bottom: f32,
}

impl<'a> Source<'a> {
    // 원본 픽셀 접근과 경계 검사를 왜곡 효과에서 공유합니다.
    fn new(bitmap: &'a Bitmap) -> Self {
        Self {
            bitmap,
            width: bitmap.width as f32,
            height: bitmap.height as f32,
            right: (bitmap.width - 1) as f32,
            bottom: (bitmap.height - 1) as f32,
        }
    }

    // 행 우선 Skia 버퍼의 픽셀을 비선곱 색으로 읽습니다.
    fn at(&self, x: u32, y: u32) -> Pixel {
        let p = &self.bitmap.bytes[((self.bitmap.width * y + x) * 4) as usize..];
        [
            unpremul(p[2], p[3]),
            unpremul(p[1], p[3]),
            unpremul(p[0], p[3]),
            p[3],
        ]
    }

    // 주어진 연속 좌표가 투명 경계 밖으로 나갔는지 판단합니다.
    fn contains(&self, [x, y]: Coord) -> bool {
        x >= 0. && x <= self.right && y >= 0. && y <= self.bottom
    }

    // 정수 좌표를 사용하는 원래 왜곡 효과의 표본을 경계에서 제한합니다.
    fn nearest(&self, [x, y]: Coord) -> Pixel {
        self.at(
            x.clamp(0., self.right).round_ties_even() as u32,
            y.clamp(0., self.bottom).round_ties_even() as u32,
        )
    }

    // 보간하는 왜곡에는 원래 RGB 및 알파의 네 점 보간을 사용합니다.
    fn bilinear(&self, [x, y]: Coord) -> Pixel {
        let x = x.clamp(0., self.right);
        let y = y.clamp(0., self.bottom);
        let a = x.floor() as u32;
        let b = y.floor() as u32;
        let c = (a + 1).min(self.bitmap.width - 1);
        let d = (b + 1).min(self.bitmap.height - 1);
        let p = [self.at(a, b), self.at(c, b), self.at(a, d), self.at(c, d)];
        std::array::from_fn(|i| {
            let lo = lerp(p[0][i] as f32, p[1][i] as f32, x - a as f32);
            let hi = lerp(p[2][i] as f32, p[3][i] as f32, x - a as f32);
            byte(lerp(lo, hi, y - b as f32))
        })
    }

    // 각 출력 픽셀을 원본 위치로 역변환하고 행 단위로 취소를 확인합니다.
    fn resample(
        &self,
        cancel: &Cancellation,
        mut filter: impl FnMut(Coord, Pixel) -> Pixel,
    ) -> HostResult<Bitmap> {
        map(self.bitmap, cancel, |pixel, x, y| {
            filter([x as f32, y as f32], pixel)
        })
    }
}

// 원본 왜곡 효과의 포인트 사상, 보간 및 투명 경계를 적용합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    id: &str,
    values: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    let s = Source::new(bitmap);
    let n = |key: &str| number(values, key, 0.) as f32;
    let center = [
        s.right * n("center_x_percentage") / 100.,
        s.bottom * n("center_y_percentage") / 100.,
    ];
    let min = s.width.min(s.height);
    let radius = (min * n("radius_percentage") / 100.).max(1.);
    let angle = n("angle").to_radians();
    let rotation = n("rotation").to_radians();
    let strength = n("strength") / 100.;
    let width = s.right.max(1.);
    let height = s.bottom.max(1.);
    let axis = usize::from(n("orientation") != 0.);
    let lengths = [width, height];

    Some(match id {
        "cylinder_wrap" => {
            let curvature = n("curvature") / 100.;
            if curvature <= 0. {
                return Some(Ok(bitmap.clone()));
            }
            let shading = n("edge_shading") / 100.;
            let max_angle = 0.12 + curvature * 1.28;
            let sine = max_angle.sin();
            s.resample(cancel, |mut p, _| {
                let arc = ((p[axis] / lengths[axis] * 2. - 1.) * sine)
                    .clamp(-1., 1.)
                    .asin();
                p[axis] = (arc / max_angle + 1.) * 0.5 * lengths[axis];
                shade(s.bilinear(p), 1. - shading * (1. - arc.cos()) * 0.65)
            })
        }
        "fold_crease_warp" => {
            let depth = n("fold_depth") / 100.;
            if depth <= 0. {
                return Some(Ok(bitmap.clone()));
            }
            let shadow = n("shadow_strength") / 100.;
            let span = lengths[axis] / n("fold_count");
            let displacement = span * (0.06 + depth * 0.22);
            s.resample(cancel, |mut p, _| {
                let (sin, cos) = (p[axis] / span.max(1.) * std::f32::consts::PI).sin_cos();
                p[axis] += sin * displacement;
                shade(
                    s.bilinear(p),
                    1. - shadow * sin.abs() * 0.22 + shadow * cos * 0.08,
                )
            })
        }
        "fisheye_lens" => {
            if strength <= 0. {
                return Some(Ok(bitmap.clone()));
            }
            s.resample(cancel, |p, pixel| {
                let (d, r) = relative(p, center);
                if r <= 0.0001 || r >= radius {
                    return pixel;
                }
                let scale = (r / radius).powf(1. + strength * 2.4) * radius / r;
                s.bilinear(scaled(center, d, scale))
            })
        }
        "pinch_bulge" => {
            if strength.abs() < 0.0001 {
                return Some(Ok(bitmap.clone()));
            }
            s.resample(cancel, |p, pixel| {
                let (d, r) = relative(p, center);
                if r <= 0.0001 || r >= radius {
                    return pixel;
                }
                let scale = (1. + strength * (1. - (r / radius).powi(2)))
                    .max(0.05)
                    .recip();
                s.nearest(scaled(center, d, scale))
            })
        }
        "twirl" => {
            if angle.abs() < 0.0001 {
                return Some(Ok(bitmap.clone()));
            }
            s.resample(cancel, |p, pixel| {
                let ([x, y], r) = relative(p, center);
                if r <= 0.0001 || r >= radius {
                    return pixel;
                }
                s.nearest(polar(center, y.atan2(x) - angle * (1. - r / radius), r))
            })
        }
        "glass_sphere" => {
            let radius = min * n("radius") / 200.;
            let center = [s.width / 2., s.height / 2.];
            let refraction = n("refraction");
            s.resample(cancel, |p, pixel| {
                let (d, r) = relative(p, center);
                if r >= radius {
                    return pixel;
                }
                let arc = (r / radius).asin();
                let ratio = if r > 0.0001 {
                    radius * (arc * refraction).sin() / (arc + 0.0001).sin() / r
                } else {
                    1.
                };
                let q = scaled(center, d, ratio).map(f32::trunc);
                if s.contains(q) { s.nearest(q) } else { pixel }
            })
        }
        "kaleidoscope" => {
            let zoom = n("zoom") / 100.;
            let segment = std::f32::consts::TAU / n("segments");
            s.resample(cancel, |p, _| {
                let ([x, y], r) = relative(p, center);
                let arc = (y.atan2(x) - rotation).rem_euclid(std::f32::consts::TAU);
                let section = (arc / segment).floor() as u32;
                let local = arc - section as f32 * segment;
                let local = if section % 2 == 0 {
                    local
                } else {
                    segment - local
                };
                s.bilinear(polar(center, rotation + local, r / zoom))
            })
        }
        "ripple_refraction" => {
            let amplitude = n("amplitude");
            if amplitude <= 0.01 {
                return Some(Ok(bitmap.clone()));
            }
            let phase = n("phase").to_radians();
            let scale = std::f32::consts::TAU / n("wavelength");
            let refraction = n("refraction") / 100.;
            s.resample(cancel, |p, pixel| {
                let (d, r) = relative(p, center);
                if r <= 0.0001 {
                    return pixel;
                }
                let (sin, cos) = (r * scale + phase).sin_cos();
                s.bilinear(scaled(
                    center,
                    d,
                    (r + sin * amplitude + cos * amplitude * refraction * 0.35) / r,
                ))
            })
        }
        "wave_distortion" => {
            let amplitude = n("amplitude");
            if amplitude <= 0. {
                return Some(Ok(bitmap.clone()));
            }
            let wave = std::f32::consts::TAU / n("wavelength").max(10.);
            let mode = n("direction") as u8;
            s.resample(cancel, |[x, y], _| {
                let dx = if mode != 1 {
                    (amplitude * (y * wave).sin()).trunc()
                } else {
                    0.
                };
                let dy = if mode != 0 {
                    (amplitude * (x * wave).sin()).trunc()
                } else {
                    0.
                };
                let q = [x + dx, y + dy];
                if s.contains(q) { s.nearest(q) } else { [0; 4] }
            })
        }
        "polar_warp" => {
            let max_radius = s.right.min(s.bottom) * 0.5 * n("radius_scale") / 100.;
            let forward = n("mode") == 0.;
            if max_radius <= 0.5 {
                return Some(Ok(bitmap.clone()));
            }
            s.resample(cancel, |p, _| {
                if forward {
                    let q = polar(
                        center,
                        p[0] / width * std::f32::consts::TAU + rotation,
                        p[1] / height * max_radius,
                    );
                    return if s.contains(q) { s.bilinear(q) } else { [0; 4] };
                }
                let ([x, y], r) = relative(p, center);
                if r > max_radius {
                    return [0; 4];
                }
                let arc = (y.atan2(x) - rotation).rem_euclid(std::f32::consts::TAU);
                s.bilinear([arc / std::f32::consts::TAU * width, r / max_radius * height])
            })
        }
        "mirror_tiles" => {
            let count = [n("columns"), n("rows")];
            let mirror = ["mirror_alternate_columns", "mirror_alternate_rows"]
                .map(|key| values[key].as_bool() == Some(true));
            if count == [1.; 2] && mirror == [false; 2] {
                return Some(Ok(bitmap.clone()));
            }
            let size = [s.width, s.height];
            s.resample(cancel, |p, _| {
                s.bilinear(std::array::from_fn(|i| {
                    let t = (p[i] + 0.5) / size[i] * count[i];
                    let tile = t.floor().clamp(0., count[i] - 1.);
                    let local = (t - tile).min(1.);
                    let local = if mirror[i] && tile as u32 % 2 == 1 {
                        1. - local
                    } else {
                        local
                    };
                    local * (size[i] - 1.)
                }))
            })
        }
        "liquify_push_smudge" => {
            let push = n("distance");
            if push.abs() <= 0.01 {
                return Some(Ok(bitmap.clone()));
            }
            let smudge = n("smudge") / 100.;
            let samples = 1 + (smudge * 5.).round_ties_even() as u32;
            let (sin, cos) = angle.sin_cos();
            s.resample(cancel, |p, pixel| {
                let (_, r) = relative(p, center);
                if r >= radius {
                    return pixel;
                }
                let magnitude = push * (1. - smooth(r / radius)).powi(2);
                let mut sum = [0f32; 4];
                for i in 0..samples {
                    let t = i as f32 / (samples - 1).max(1) as f32;
                    let q = s.bilinear(scaled(p, [cos, sin], -magnitude * (1. - t * smudge)));
                    for (value, channel) in sum.iter_mut().zip(q) {
                        *value += f32::from(channel);
                    }
                }
                sum.map(|v| byte(v / samples as f32))
            })
        }
        "page_curl" => {
            let corner = n("corner") as u8;
            let size = (min * n("curl_size") / 100.).max(12.);
            let depth = n("curl_depth") / 100.;
            let shadow = n("shadow_strength") / 100.;
            let fold = size * (0.78 + depth * 0.22);
            let spread = (size * (0.08 + shadow * 0.20 + depth * 0.10)).max(4.);
            let [a, r, g, b] = parse_color(choice(values, "back_color", "#FFF8F4EC"))
                .unwrap_or(0xfff8f4ec)
                .to_be_bytes();
            let from_corner = |[x, y]: Coord| {
                [
                    if corner == 1 || corner == 2 {
                        s.right - x
                    } else {
                        x
                    },
                    if corner >= 2 { s.bottom - y } else { y },
                ]
            };
            s.resample(cancel, |p, pixel| {
                let [x, y] = from_corner(p);
                if x > size + spread || y > size + spread {
                    return pixel;
                }
                let d = x + y;
                if d <= fold {
                    let reflect = s.bilinear(from_corner([fold - y, fold - x]));
                    let amount = 0.28 + depth * 0.28 + (1. - d / fold) * 0.18;
                    let curl = blend(reflect, [r, g, b, a], amount);
                    let shine = (0.05 + depth * 0.09) * smooth(1. - d / (fold * 0.55));
                    blend(curl, [255, 255, 255, curl[3]], shine)
                } else if d < fold + spread {
                    shade(pixel, 1. - shadow * (1. - (d - fold) / spread) * 0.42)
                } else {
                    pixel
                }
            })
        }
        "perspective_warp" => perspective(&s, values, cancel),
        "displacement_map" => displacement(graphics, &s, values, cancel),
        _ => return None,
    })
}

// 두 좌표의 차이 벡터와 원래 거리입니다.
fn relative([x, y]: Coord, [cx, cy]: Coord) -> (Coord, f32) {
    let dx = x - cx;
    let dy = y - cy;
    ([dx, dy], dx.hypot(dy))
}

// 중심에서 벡터 방향으로 필요한 만큼 표본 좌표를 구합니다.
fn scaled([x, y]: Coord, [dx, dy]: Coord, scale: f32) -> Coord {
    [x + dx * scale, y + dy * scale]
}

// 극좌표를 이미지 평면 위치로 변환합니다.
fn polar(center: Coord, angle: f32, radius: f32) -> Coord {
    let (s, c) = angle.sin_cos();
    scaled(center, [c, s], radius)
}

// 색과 알파에 같은 두 표본의 보간을 적용합니다.
fn blend(a: Pixel, b: Pixel, t: f32) -> Pixel {
    std::array::from_fn(|i| byte(lerp(a[i] as f32, b[i] as f32, t.clamp(0., 1.))))
}

// 원래 알파를 보존하며 조명 변화만 곱합니다.
fn shade([r, g, b, a]: Pixel, f: f32) -> Pixel {
    [
        byte(r as f32 * f),
        byte(g as f32 * f),
        byte(b as f32 * f),
        a,
    ]
}

// 기존 가장자리 보간용 선형 함수입니다.
fn lerp(a: f32, b: f32, t: f32) -> f32 {
    a + (b - a) * t
}

// 리퀴파이와 종이 접힘의 부드러운 힘 변화를 계산합니다.
fn smooth(t: f32) -> f32 {
    let t = t.clamp(0., 1.);
    t * t * (3. - 2. * t)
}

// 원본 왜곡의 중간값 반올림 방식으로 색을 제한합니다.
fn byte(value: f32) -> u8 {
    value.round_ties_even().clamp(0., 255.) as u8
}

// 네 꼭짓점의 역 호모그래피로 원본에서 직접 표본을 구합니다.
fn perspective(s: &Source<'_>, values: &Value, cancel: &Cancellation) -> HostResult<Bitmap> {
    let reference = [[0., 0.], [s.right, 0.], [s.right, s.bottom], [0., s.bottom]];
    let displaced = std::array::from_fn(|i| {
        let key = ["top_left", "top_right", "bottom_right", "bottom_left"][i];
        [
            reference[i][0] + number(values, &format!("{key}_x"), 0.) as f32,
            reference[i][1] + number(values, &format!("{key}_y"), 0.) as f32,
        ]
    });
    if displaced == reference {
        return Ok(s.bitmap.clone());
    }
    let mut equations = [[0f64; 9]; 8];
    for (i, ([x, y], [u, v])) in displaced.into_iter().zip(reference).enumerate() {
        let [x, y, u, v] = [x, y, u, v].map(f64::from);
        equations[i * 2] = [x, y, 1., 0., 0., 0., -u * x, -u * y, u];
        equations[i * 2 + 1] = [0., 0., 0., x, y, 1., -v * x, -v * y, v];
    }
    for col in 0..8 {
        let pivot = (col..8)
            .max_by(|&a, &b| equations[a][col].abs().total_cmp(&equations[b][col].abs()))
            .unwrap_or(col);
        if equations[pivot][col].abs() < 1e-12 {
            return Ok(s.bitmap.clone());
        }
        equations.swap(col, pivot);
        let scale = equations[col][col];
        for value in &mut equations[col][col..] {
            *value /= scale;
        }
        let basis = equations[col];
        for (i, row) in equations.iter_mut().enumerate() {
            if i == col {
                continue;
            }
            let amount = row[col];
            for j in col..9 {
                row[j] -= basis[j] * amount;
            }
        }
    }
    let h = equations.map(|row| row[8]);
    s.resample(cancel, |[x, y], _| {
        let (x, y) = (f64::from(x), f64::from(y));
        let f = h[6] * x + h[7] * y + 1.;
        if f.abs() < 1e-8 {
            return [0; 4];
        }
        let q = [
            ((h[0] * x + h[1] * y + h[2]) / f) as f32,
            ((h[3] * x + h[4] * y + h[5]) / f) as f32,
        ];
        if s.contains(q) { s.nearest(q) } else { [0; 4] }
    })
}

// 외부 변위 맵을 읽을 수 없는 경우 원래 효과와 같이 입력 이미지로 대체합니다.
fn displacement(
    graphics: &Arc<Graphics>,
    s: &Source<'_>,
    values: &Value,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    let dx = number(values, "amount_x", 0.) as f32;
    let dy = number(values, "amount_y", 0.) as f32;
    if dx.abs() < 0.0001 && dy.abs() < 0.0001 {
        return Ok(s.bitmap.clone());
    }
    let bitmap = expanded_path(choice(values, "map_file_path", ""))
        .and_then(|path| bounded_file(&path, MAX_IMAGE_BYTES).ok())
        .and_then(|bytes| graphics.decode(&bytes, true, cancel).ok());
    cancel.check()?;
    let m = Source::new(bitmap.as_ref().unwrap_or(s.bitmap));
    s.resample(cancel, |[x, y], _| {
        let [r, g, _, _] = m.nearest([
            x * m.right / s.right.max(1.),
            y * m.bottom / s.bottom.max(1.),
        ]);
        let dx = (r as f32 / 255. - 0.5) * 2. * dx;
        let dy = (g as f32 / 255. - 0.5) * 2. * dy;
        s.nearest([x + dx, y + dy])
    })
}

// 기존 변위 맵의 Windows 환경 변수 경로를 운영체제와 동일하게 풉니다.
fn expanded_path(text: &str) -> Option<PathBuf> {
    if text.trim().is_empty() {
        return None;
    }
    let source: Vec<_> = text.encode_utf16().chain(Some(0)).collect();
    let count = unsafe { ExpandEnvironmentStringsW(source.as_ptr(), std::ptr::null_mut(), 0) };
    if !(2..=32768).contains(&count) {
        return None;
    }
    let mut buffer = vec![0u16; count as usize];
    let result = unsafe { ExpandEnvironmentStringsW(source.as_ptr(), buffer.as_mut_ptr(), count) };
    if result == 0 || result > count {
        return None;
    }
    Some(PathBuf::from(OsString::from_wide(
        &buffer[..result as usize - 1],
    )))
}
