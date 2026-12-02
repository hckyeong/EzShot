use super::{FramePixels, NativeFrame, color::ColorTransform};
use crate::codec::ffv1::Frame;
use crate::raster::{
    Transform,
    planar::{PlanarPlan, PlanarSource},
};
use crate::{CANCELLED, INVALID, buffer_length};
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, Ordering},
};

#[cfg(test)]
#[path = "planar_tests.rs"]
mod tests;

#[derive(Clone)]
pub(super) struct PlanarOutput {
    color: ColorTransform,
    pixels: Arc<Mutex<Vec<u8>>>,
    plan: Arc<Mutex<Option<(PlanarSource, PlanarPlan)>>>,
}
impl PlanarOutput {
    // 원본 색상 신호와 결과 한 장의 재사용 메모리를 디코더 수명에 묶습니다.
    pub fn new(matrix: u32, full: bool) -> Result<Self, i32> {
        Ok(Self {
            color: ColorTransform::new(matrix, full)?,
            pixels: Arc::new(Mutex::new(Vec::new())),
            plan: Arc::new(Mutex::new(None)),
        })
    }
    // 고비트·회색·색차 원본의 형식을 표시 변환과 직접 축소 경로에 동일하게 전달합니다.
    pub fn layout(&self, frame: &Frame) -> Result<Option<PlanarSource>, i32> {
        if frame.rgb && frame.bits == 8 {
            return Ok(None);
        }
        let plane = frame.planes.first().ok_or(INVALID)?;
        Ok(Some(PlanarSource {
            width: plane.width as u32,
            height: plane.height as u32,
            bits: frame.bits,
            shift_x: frame.shift_x,
            shift_y: frame.shift_y,
            alpha: frame.alpha,
            rgb: frame.rgb,
            chroma: frame.chroma,
            color: self.color,
        }))
    }
    // 선택된 원본 평면만 표시 픽셀로 변환하며 알파는 독립 성분으로 유지합니다.
    pub fn render(
        &self,
        frame: &Frame,
        timestamp: i64,
        duration: i64,
        cancel: &AtomicBool,
    ) -> Result<NativeFrame, i32> {
        let luma = frame.planes.first().ok_or(INVALID)?;
        let length = buffer_length(luma.width, luma.height, luma.width * 4, 4)?;
        let mut pixels = FramePixels::acquire(&self.pixels, length)?;
        if let Some(layout) = self.layout(frame)? {
            let mut state = self.plan.lock().map_err(|_| crate::PANIC)?;
            if state.as_ref().is_none_or(|(source, _)| *source != layout) {
                let request = Transform {
                    left: 0.0,
                    top: 0.0,
                    right: 1.0,
                    bottom: 1.0,
                    rotation: 0,
                    width: layout.width,
                    height: layout.height,
                    stride: layout.width * 4,
                };
                *state = Some((layout, PlanarPlan::new(layout, request, true)?));
            }
            state
                .as_mut()
                .ok_or(INVALID)?
                .1
                .render(frame, &mut pixels, cancel)?;
            return Ok(NativeFrame {
                alpha: frame.alpha,
                pixels,
                timestamp,
                duration,
            });
        }
        if !frame.rgb
            || frame.bits != 8
            || frame.planes.len() != if frame.alpha { 4 } else { 3 }
            || frame.planes.iter().any(|plane| {
                plane.width != luma.width
                    || plane.height != luma.height
                    || plane.pixels.len() != luma.width * luma.height
            })
        {
            return Err(INVALID);
        }
        let convert = |y: usize, row: &mut [u8]| -> Result<(), i32> {
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            for (x, pixel) in row.as_chunks_mut::<4>().0.iter_mut().enumerate() {
                let position = y * luma.width + x;
                *pixel = [
                    frame.planes[1].pixels[position] as u8,
                    frame.planes[0].pixels[position] as u8,
                    frame.planes[2].pixels[position] as u8,
                    255,
                ];
                if frame.alpha {
                    pixel[3] = frame.planes[3].pixels[position] as u8;
                }
            }
            Ok(())
        };
        if luma.width * luma.height >= 262144 {
            crate::work_pool::rows_mut(&mut pixels, luma.width * 4, convert)?;
        } else {
            for (y, row) in pixels.chunks_exact_mut(luma.width * 4).enumerate() {
                convert(y, row)?;
            }
        }
        Ok(NativeFrame {
            alpha: frame.alpha,
            pixels,
            timestamp,
            duration,
        })
    }
}
