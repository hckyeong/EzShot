use super::{
    FramePixels, NativeFrame,
    output::{DecodedFrame, FrameLayout},
};
use crate::raster::{Layout, RasterPlan, Transform, nv12::Nv12Plan};
use crate::{CANCELLED, INVALID};
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, Ordering},
};

#[derive(Default)]
pub(super) struct FrameTransform {
    source: Option<FrameLayout>,
    request: Option<Transform>,
    plan: Option<Plan>,
    pixels: Arc<Mutex<Vec<u8>>>,
}
enum Plan {
    Yuv(Nv12Plan),
    Planar(Box<crate::raster::planar::PlanarPlan>),
    Rgb(Box<RasterPlan>),
}

// 변환 요청의 출력 크기와 행 간격을 원본 디코딩 전에 검사합니다.
pub(super) fn output_length(request: Transform) -> Result<usize, i32> {
    if !matches!(request.rotation, 0 | 90 | 180 | 270)
        || [request.left, request.top, request.right, request.bottom]
            .iter()
            .any(|v| !v.is_finite() || !(0.0..=1.0).contains(v))
        || request.left >= request.right
        || request.top >= request.bottom
    {
        return Err(INVALID);
    }
    crate::buffer_length(
        request.width as usize,
        request.height as usize,
        request.stride as usize,
        4,
    )
}

impl FrameTransform {
    // 원본 형식이나 배치가 바뀔 때만 계획을 갱신하고 표시 프레임의 메모리를 재사용합니다.
    pub fn render(
        &mut self,
        frame: &DecodedFrame,
        request: Transform,
        cancel: &AtomicBool,
    ) -> Result<NativeFrame, i32> {
        let length = output_length(request)?;
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        let source = frame.layout()?;
        if self.source != Some(source) || self.request != Some(request) {
            let cropped = request.left != 0.0
                || request.top != 0.0
                || request.right != 1.0
                || request.bottom != 1.0;
            let plan = if !cropped && source.planar.is_some() {
                Plan::Planar(Box::new(crate::raster::planar::PlanarPlan::new(
                    source.planar.ok_or(INVALID)?,
                    request,
                    false,
                )?))
            } else if cropped || source.nv12.is_none() {
                let layout = Layout {
                    width: source.width,
                    height: source.height,
                    stride: source.width * 4,
                    alpha: if source.alpha { 0 } else { 2 },
                };
                Plan::Rgb(Box::new(if source.alpha {
                    RasterPlan::video_with_alpha(layout, request)?
                } else {
                    RasterPlan::video(layout, request)?
                }))
            } else {
                Plan::Yuv(Nv12Plan::new(source.nv12.ok_or(INVALID)?, request)?)
            };
            self.plan = Some(plan);
            self.source = Some(source);
            self.request = Some(request);
        }
        let mut pixels = FramePixels::acquire(&self.pixels, length)?;
        // 행 간격이 바뀌어도 재사용 버퍼의 이전 영상이 출력 패딩으로 노출되지 않게 합니다.
        if request.stride > request.width * 4 {
            for row in pixels.chunks_exact_mut(request.stride as usize) {
                row[request.width as usize * 4..].fill(0);
            }
        }
        match self.plan.as_mut().ok_or(INVALID)? {
            Plan::Planar(plan) => frame.render_planar(plan, &mut pixels, cancel)?,
            Plan::Yuv(plan) => frame.render_yuv(plan, &mut pixels, cancel)?,
            Plan::Rgb(plan) => {
                let source = frame.render(cancel)?;
                plan.render(
                    &source.pixels,
                    &mut pixels,
                    Some(cancelled),
                    cancel as *const AtomicBool as usize,
                )?;
            }
        }
        Ok(NativeFrame {
            alpha: source.alpha,
            pixels,
            timestamp: frame.timestamp,
            duration: frame.duration,
        })
    }
}

// 프레임 작업의 내부 취소 상태를 같은 수명 범위의 래스터 작업자로 전달합니다.
extern "C" fn cancelled(context: usize) -> i32 {
    i32::from(unsafe { &*(context as *const AtomicBool) }.load(Ordering::Relaxed))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::media::{decoder, packet_decoder::PacketDecoder, tests::sample};
    use std::time::{Duration, Instant};

    // 변환 전 디코딩·출력 메모리 준비·Windows 처리·최종 축소 시간을 분리 측정합니다.
    #[test]
    #[ignore = "4K 표본과 EZSHOT_MEDIA_OUTPUT 측정 폴더가 필요합니다."]
    fn rendered_source_stage_benchmark() {
        let _runtime = decoder::Runtime::start().unwrap();
        let cancel = AtomicBool::new(false);
        let path = sample("seek-2160-h264.mkv");
        let request = Transform {
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
            rotation: 0,
            width: 960,
            height: 540,
            stride: 3840,
        };
        let mut rows = String::from(
            "반복,열기_ms,디코딩합계_ms,버퍼준비_ms,입력API_ms,출력API_ms,축소_ms,전체_ms,원본프레임,출력프레임\n",
        );
        for iteration in 0..7 {
            let clock = Instant::now();
            let mut decoder = PacketDecoder::try_open(&path, &cancel).unwrap().unwrap();
            let open = clock.elapsed();
            let mut renderer = FrameTransform::default();
            let mut decode = Duration::ZERO;
            let mut render = Duration::ZERO;
            let mut count = 0;
            let mut rendered = 0;
            loop {
                let started = Instant::now();
                let frame = decoder
                    .read_raw(if count == 0 { Some(0) } else { None }, true, &cancel)
                    .unwrap();
                decode += started.elapsed();
                let Some(frame) = frame else { break };
                if count % 3 == 1 {
                    let started = Instant::now();
                    let output = renderer.render(&frame, request, &cancel).unwrap();
                    render += started.elapsed();
                    assert_eq!(output.pixels.len(), 960 * 540 * 4);
                    rendered += 1;
                }
                count += 1;
            }
            assert_eq!((count, rendered), (150, 50));
            rows.push_str(&format!(
                "{iteration},{:.4},{:.4},{:.4},{:.4},{:.4},{:.4},{:.4},{count},{rendered}\n",
                open.as_secs_f64() * 1000.0,
                decode.as_secs_f64() * 1000.0,
                decoder.allocation_time.as_secs_f64() * 1000.0,
                decoder.input_time.as_secs_f64() * 1000.0,
                decoder.output_time.as_secs_f64() * 1000.0,
                render.as_secs_f64() * 1000.0,
                clock.elapsed().as_secs_f64() * 1000.0
            ));
        }
        let root = std::env::var_os("EZSHOT_MEDIA_OUTPUT").expect("측정 폴더가 필요합니다.");
        std::fs::write(std::path::Path::new(&root).join("render-stages.csv"), rows).unwrap();
    }
}
