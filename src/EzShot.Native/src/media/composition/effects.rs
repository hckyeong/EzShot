use super::{Composition, PixelRegion, Settings, overlap, valid};
use crate::{ALLOCATION, Cancel, INVALID, PANIC, boundary, buffer_length, check_cancel};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct EffectSpec {
    pub before_video: u32,
    // 0은 독립 알파 비트맵, 1은 모자이크, 2는 흐림입니다.
    pub kind: u32,
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
    pub stride: u32,
    pub block_width: u32,
    pub block_height: u32,
    pub start_frame: i64,
    pub end_frame: i64,
    pub sigma_x: f64,
    pub sigma_y: f64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct EffectInput {
    pub spec: EffectSpec,
    pub pixels: *const u8,
    pub length: usize,
}

pub(super) struct Effect {
    spec: EffectSpec,
    pixels: Vec<u8>,
}

#[derive(Clone, Copy)]
pub(super) struct Window {
    patch: PixelRegion,
    pub(super) input: PixelRegion,
}

#[derive(Default)]
pub(super) struct Workspace {
    work: Vec<u8>,
    mask: Vec<u8>,
    plane: Vec<f32>,
}

impl EffectSpec {
    // 흐림 주변 픽셀을 포함한 작업 영역을 캔버스 안으로 제한합니다.
    fn region(self, settings: Settings) -> [u32; 4] {
        let pad_x = if self.kind == 2 {
            (self.sigma_x * 3.0).ceil().min(settings.width as f64) as u32
        } else {
            0
        };
        let pad_y = if self.kind == 2 {
            (self.sigma_y * 3.0).ceil().min(settings.height as f64) as u32
        } else {
            0
        };
        let x = self.x.saturating_sub(pad_x);
        let y = self.y.saturating_sub(pad_y);
        [
            x,
            y,
            (self.x + self.width + pad_x).min(settings.width) - x,
            (self.y + self.height + pad_y).min(settings.height) - y,
        ]
    }

    // 준비된 효과 영역·필터 값·시간 경계를 검사하며 원본 마스크의 행 패딩을 허용합니다.
    fn length(self, settings: Settings, videos: usize) -> Result<usize, i32> {
        if self.before_video as usize > videos
            || self.kind > 2
            || self.start_frame < 0
            || self.end_frame <= self.start_frame
            || self.x as u64 + self.width as u64 > settings.width as u64
            || self.y as u64 + self.height as u64 > settings.height as u64
            || (self.kind != 0
                && (!(1..=1024).contains(&self.block_width)
                    || !(1..=1024).contains(&self.block_height)
                    || !self.sigma_x.is_finite()
                    || !self.sigma_y.is_finite()
                    || !(0.01..=1024.0).contains(&self.sigma_x)
                    || !(0.01..=1024.0).contains(&self.sigma_y)))
        {
            return Err(INVALID);
        }
        buffer_length(
            self.width as usize,
            self.height as usize,
            self.stride as usize,
            4,
        )
    }
}

impl Effect {
    // 영상 레이어 사이에서 이 효과를 합성할 정렬 위치를 반환합니다.
    pub fn before_video(&self) -> usize {
        self.spec.before_video as usize
    }

    // 현재 효과가 실제로 바꿀 영역과 그 영역의 모자이크·흐림 입력을 구합니다.
    pub(super) fn window(
        &self,
        frame: i64,
        visible: PixelRegion,
        canvas: PixelRegion,
        settings: Settings,
    ) -> Option<Window> {
        let s = self.spec;
        if frame < s.start_frame || frame >= s.end_frame {
            return None;
        }
        let mask = PixelRegion {
            left: s.x,
            top: s.y,
            right: s.x + s.width,
            bottom: s.y + s.height,
        }
        .intersection(canvas)?;
        let patch = mask.intersection(visible)?;
        let input = match s.kind {
            1 => PixelRegion {
                left: mask.left + (patch.left - mask.left) / s.block_width * s.block_width,
                top: mask.top + (patch.top - mask.top) / s.block_height * s.block_height,
                right: (mask.left
                    + (patch.right - mask.left).div_ceil(s.block_width) * s.block_width)
                    .min(mask.right),
                bottom: (mask.top
                    + (patch.bottom - mask.top).div_ceil(s.block_height) * s.block_height)
                    .min(mask.bottom),
            },
            2 => {
                let [x, y, w, h] = s.region(settings);
                PixelRegion {
                    left: x,
                    top: y,
                    right: x + w,
                    bottom: y + h,
                }
                .intersection(canvas)?
            }
            _ => patch,
        };
        Some(Window { patch, input })
    }

    // 같은 필터 블록 원점과 3σ 입력을 사용하되 지정된 마스크 패치만 합성합니다.
    pub(super) fn render_window(
        &self,
        output: &mut [u8],
        area: PixelRegion,
        stride: u32,
        window: Window,
        cancel: Cancel,
        context: usize,
        workspace: &mut Workspace,
    ) -> Result<(), i32> {
        check_cancel(cancel, context)?;
        let Window { patch, input } = window;
        let s = self.spec;
        let stride = stride as usize;
        let mask_width = patch.width();
        let mask_height = patch.height();
        let tight = mask_width as usize * 4;
        let mask_left = (patch.left - s.x) as usize * 4;
        let mask_top = (patch.top - s.y) as usize * s.stride as usize;
        let (pixels, mask_stride) = if s.kind == 0 {
            (&self.pixels[mask_top + mask_left..], s.stride as usize)
        } else {
            let w = input.width();
            let h = input.height();
            let work_width = w as usize * 4;
            let work_bytes = buffer_length(w as usize, h as usize, work_width, 4)?;
            let mask_bytes = buffer_length(mask_width as usize, mask_height as usize, tight, 4)?;
            if work_bytes.saturating_mul(if s.kind == 2 { 2 } else { 1 }) + mask_bytes
                > 512 * 1024 * 1024
            {
                return Err(INVALID);
            }
            resize(&mut workspace.work, work_bytes)?;
            resize(&mut workspace.mask, mask_bytes)?;
            for (y, row) in workspace.mask.chunks_exact_mut(tight).enumerate() {
                let source = mask_top + y * s.stride as usize + mask_left;
                row.copy_from_slice(&self.pixels[source..source + tight]);
            }
            for (y, row) in workspace.work.chunks_exact_mut(work_width).enumerate() {
                check_cancel(cancel, context)?;
                let source = ((input.top - area.top) as usize + y) * stride
                    + (input.left - area.left) as usize * 4;
                row.copy_from_slice(&output[source..source + work_width]);
            }
            if s.kind == 2 {
                resize(&mut workspace.plane, w as usize * h as usize)?;
            }
            let status = unsafe {
                crate::filter::filter(
                    workspace.work.as_mut_ptr(),
                    workspace.work.len(),
                    w,
                    h,
                    workspace.mask.as_mut_ptr(),
                    workspace.mask.len(),
                    mask_width,
                    mask_height,
                    tight as u32,
                    patch.left - input.left,
                    patch.top - input.top,
                    s.kind - 1,
                    s.block_width,
                    s.block_height,
                    s.sigma_x,
                    s.sigma_y,
                    workspace.plane.as_mut_ptr(),
                    workspace.plane.len(),
                    cancel,
                    context,
                    false,
                )
            };
            if status != 0 {
                return Err(status);
            }
            (workspace.mask.as_slice(), tight)
        };
        let first = (patch.top - area.top) as usize * stride;
        let last = (patch.bottom - area.top) as usize * stride;
        let column = (patch.left - area.left) as usize * 4;
        crate::work_pool::rows_mut(&mut output[first..last], stride, |y, row| {
            check_cancel(cancel, context)?;
            let from = y * mask_stride;
            for (source, destination) in pixels[from..from + tight]
                .as_chunks::<4>()
                .0
                .iter()
                .zip(row[column..column + tight].as_chunks_mut::<4>().0)
            {
                blend(source, destination);
            }
            Ok(())
        })
    }
}

// 부족한 작업 메모리만 늘려 반복 프레임의 임시 할당을 없앱니다.
fn resize<T: Default + Clone>(values: &mut Vec<T>, length: usize) -> Result<(), i32> {
    if values.len() < length {
        values
            .try_reserve_exact(length - values.len())
            .map_err(|_| ALLOCATION)?;
    }
    values.resize(length, T::default());
    Ok(())
}

// 기존 영상 합성의 독립 알파 반올림을 보존하여 투명 배경에서도 색이 어두워지지 않게 합니다.
pub(super) fn blend(source: &[u8; 4], output: &mut [u8; 4]) {
    let sa = source[3] as u32;
    if sa == 0 {
        return;
    }
    let da = output[3] as u32;
    let coverage = if sa == 255 {
        255
    } else {
        65025 * sa / (255 * (sa + da) - sa * da)
    };
    if coverage == 255 {
        *output = *source;
        return;
    }
    for c in 0..3 {
        output[c] =
            ((output[c] as u32 * (255 - coverage) + source[c] as u32 * coverage + 127) / 255) as u8;
    }
    output[3] = (da + ((255 - da) * sa + 127) / 255) as u8;
}

// 새 마스크들을 모두 검증·복사한 뒤 교체하여 실패 시 이전 합성 계획을 그대로 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_composition_effects(
    handle: *const Composition,
    inputs: *const EffectInput,
    count: usize,
) -> i32 {
    boundary(|| {
        if !valid(handle)
            || count > 100_000
            || (count > 0 && !valid(inputs))
            || overlap(
                handle as usize,
                size_of::<Composition>(),
                inputs as usize,
                count * size_of::<EffectInput>(),
            )
        {
            return Err(INVALID);
        }
        let mut scene = unsafe { &*handle }.0.lock().map_err(|_| PANIC)?;
        let inputs = if count == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(inputs, count) }
        };
        let mut effects = Vec::new();
        effects.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        let mut total = 0usize;
        let mut previous = 0;
        for input in inputs {
            let length = input.spec.length(scene.settings, scene.layers.len())?;
            total = total.checked_add(length).ok_or(INVALID)?;
            if total > 256 * 1024 * 1024
                || input.pixels.is_null()
                || input.length < length
                || input.spec.before_video < previous
                || overlap(
                    handle as usize,
                    size_of::<Composition>(),
                    input.pixels as usize,
                    length,
                )
            {
                return Err(INVALID);
            }
            previous = input.spec.before_video;
            let mut pixels = Vec::new();
            pixels.try_reserve_exact(length).map_err(|_| ALLOCATION)?;
            pixels.extend_from_slice(unsafe { std::slice::from_raw_parts(input.pixels, length) });
            effects.push(Effect {
                spec: input.spec,
                pixels,
            });
        }
        let (mut work, mut mask, mut plane) = (0usize, 0usize, 0usize);
        for effect in &effects {
            if effect.spec.kind == 0 {
                continue;
            }
            let [_, _, w, h] = effect.spec.region(scene.settings);
            let bytes = buffer_length(w as usize, h as usize, w as usize * 4, 4)?;
            work = work.max(bytes);
            mask = mask.max(effect.pixels.len());
            if effect.spec.kind == 2 {
                plane = plane.max(bytes);
            }
        }
        if work + mask + plane > 512 * 1024 * 1024 {
            return Err(INVALID);
        }
        scene.effects = effects;
        scene.effect_workspace = Workspace::default();
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::media::composition::{
        ezshot_composition_close, ezshot_composition_create, ezshot_composition_render,
    };

    // 마스크 복사·실패 시 원자성·효과의 시작과 끝 프레임 및 범위 검사를 확인합니다.
    #[test]
    fn effect_input_is_owned_and_transactional() {
        assert_eq!(size_of::<EffectSpec>(), 72);
        assert_eq!(size_of::<EffectInput>(), 88);
        let settings = Settings {
            width: 4,
            height: 2,
            stride: 19,
            fps_numerator: 10,
            fps_denominator: 1,
            background_argb: 0x00000000,
            bounds_x: 0.0,
            bounds_y: 0.0,
            bounds_width: 4.0,
            bounds_height: 2.0,
        };
        let mut handle = std::ptr::null_mut();
        assert_eq!(
            unsafe {
                ezshot_composition_create(
                    settings,
                    std::ptr::null(),
                    0,
                    std::ptr::null(),
                    0,
                    &mut handle,
                )
            },
            0
        );
        let mut source = [20u8, 40, 80, 128, 200, 100, 50, 255];
        let spec = EffectSpec {
            before_video: 0,
            kind: 0,
            x: 1,
            y: 1,
            width: 2,
            height: 1,
            stride: 8,
            block_width: 1,
            block_height: 1,
            start_frame: 1,
            end_frame: 2,
            sigma_x: 1.0,
            sigma_y: 1.0,
        };
        let input = EffectInput {
            spec,
            pixels: source.as_ptr(),
            length: source.len(),
        };
        assert_eq!(unsafe { ezshot_composition_effects(handle, &input, 1) }, 0);
        source.fill(0);
        let invalid = EffectInput {
            spec: EffectSpec { width: 5, ..spec },
            ..input
        };
        assert_eq!(
            unsafe { ezshot_composition_effects(handle, [input, invalid].as_ptr(), 2) },
            INVALID
        );
        let mut pixels = [91u8; 38];
        for frame in [0, 1, 2, 1] {
            assert_eq!(
                unsafe {
                    ezshot_composition_render(
                        handle,
                        frame,
                        pixels.as_mut_ptr(),
                        pixels.len(),
                        None,
                        0,
                    )
                },
                0
            );
            assert_eq!(&pixels[16..19], &[91; 3]);
            assert_eq!(&pixels[35..], &[91; 3]);
            if frame == 1 {
                assert_eq!(&pixels[23..31], &[20, 40, 80, 128, 200, 100, 50, 255]);
            } else {
                assert_eq!(&pixels[23..31], &[0; 8]);
            }
        }
        let mask = [255u8; 8];
        for invalid_spec in [
            EffectSpec {
                before_video: 1,
                ..spec
            },
            EffectSpec { kind: 3, ..spec },
            EffectSpec {
                kind: 2,
                sigma_x: f64::NAN,
                ..spec
            },
            EffectSpec {
                kind: 1,
                block_width: 0,
                ..spec
            },
            EffectSpec { stride: 7, ..spec },
            EffectSpec {
                end_frame: 1,
                ..spec
            },
        ] {
            let invalid = EffectInput {
                spec: invalid_spec,
                pixels: mask.as_ptr(),
                length: mask.len(),
            };
            assert_eq!(
                unsafe { ezshot_composition_effects(handle, &invalid, 1) },
                INVALID
            );
        }
        assert_eq!(
            unsafe { ezshot_composition_effects(handle, std::ptr::null(), 0) },
            0
        );
        assert_eq!(
            unsafe {
                ezshot_composition_render(handle, 1, pixels.as_mut_ptr(), pixels.len(), None, 0)
            },
            0
        );
        assert_eq!(&pixels[23..31], &[0; 8]);
        assert_eq!(unsafe { ezshot_composition_close(handle) }, 0);
    }

    // 투명 배경·불투명 원본·무효 마스크의 알파 경계는 숨겨진 색까지 정확하게 보존합니다.
    #[test]
    fn straight_alpha_boundaries() {
        for alpha in [1, 32, 127, 128, 254, 255] {
            let source = [100, 200, 20, alpha];
            let mut empty = [200, 10, 90, 0];
            blend(&source, &mut empty);
            assert_eq!(empty, source);
            let mut opaque = [13, 87, 193, 255];
            blend(&source, &mut opaque);
            assert_eq!(opaque[3], 255);
            if alpha == 255 {
                assert_eq!(opaque, source);
            }
            let previous = opaque;
            blend(&[20, 30, 40, 0], &mut opaque);
            assert_eq!(opaque, previous);
        }
    }

    // 사각형을 한 번 옮긴 장면의 부분 모자이크·흐림 결과를 같은 전체 합성과 비교합니다.
    #[test]
    fn interaction_region_matches_full_mosaic_and_blur_after_move() {
        let settings = Settings {
            width: 80,
            height: 56,
            stride: 320,
            fps_numerator: 30,
            fps_denominator: 1,
            background_argb: 0xff1c0314,
            bounds_x: 0.,
            bounds_y: 0.,
            bounds_width: 80.,
            bounds_height: 56.,
        };
        let mut handle = std::ptr::null_mut();
        assert_eq!(
            unsafe {
                ezshot_composition_create(
                    settings,
                    std::ptr::null(),
                    0,
                    std::ptr::null(),
                    0,
                    &mut handle,
                )
            },
            0
        );
        let spec = |kind, x, y, width, height| EffectSpec {
            before_video: 0,
            kind,
            x,
            y,
            width,
            height,
            stride: width * 4,
            block_width: 7,
            block_height: 5,
            start_frame: 0,
            end_frame: 1,
            sigma_x: 3.,
            sigma_y: 2.5,
        };
        let marker = [171u8, 72, 214, 191].repeat(18 * 12);
        let mosaic = [0u8, 0, 0, 170].repeat(64 * 44);
        let blur = [0u8, 0, 0, 214].repeat(44 * 38);
        let set = |x| {
            let snapshots = [
                (spec(0, x, 18, 18, 12), marker.as_slice()),
                (spec(1, 7, 4, 64, 44), mosaic.as_slice()),
                (spec(2, 14, 9, 44, 38), blur.as_slice()),
            ];
            let inputs = snapshots.map(|(spec, bytes)| EffectInput {
                spec,
                pixels: bytes.as_ptr(),
                length: bytes.len(),
            });
            assert_eq!(
                unsafe { ezshot_composition_effects(handle, inputs.as_ptr(), inputs.len()) },
                0
            );
        };
        let grid = super::super::InteractionGrid {
            x: 0,
            y: 0,
            sx: 1.,
            sy: 1.,
        };
        let canvas = PixelRegion::full(settings);
        let region = PixelRegion {
            left: 11,
            top: 12,
            right: 47,
            bottom: 40,
        };
        let mut original = vec![0; region.width() as usize * region.height() as usize * 4];
        set(16);
        assert_eq!(
            unsafe {
                super::super::render_interaction_region(
                    handle,
                    0,
                    grid,
                    canvas,
                    region,
                    &mut original,
                    None,
                    0,
                )
            },
            0
        );
        set(29);
        let mut full = vec![0; settings.stride as usize * settings.height as usize];
        let mut partial = vec![0; original.len()];
        assert_eq!(
            unsafe { ezshot_composition_render(handle, 0, full.as_mut_ptr(), full.len(), None, 0) },
            0
        );
        assert_eq!(
            unsafe {
                super::super::render_interaction_region(
                    handle,
                    0,
                    grid,
                    canvas,
                    region,
                    &mut partial,
                    None,
                    0,
                )
            },
            0
        );
        assert_ne!(original, partial);
        let stride = settings.stride as usize;
        let width = region.width() as usize * 4;
        let cropped: Vec<_> = (region.top..region.bottom)
            .flat_map(|y| {
                let offset = y as usize * stride + region.left as usize * 4;
                full[offset..offset + width].iter().copied()
            })
            .collect();
        assert_eq!(partial, cropped);
        assert_eq!(unsafe { ezshot_composition_close(handle) }, 0);
    }
}
