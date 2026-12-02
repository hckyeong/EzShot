use super::output::DecodedFrame;
use super::{FrameDecoder, NativeFrame};
use crate::raster::Transform;
use crate::{CANCELLED, INVALID};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct SampleRequest {
    pub frame: i64,
    pub origin_ticks: f64,
    pub speed: f64,
    pub fps_numerator: u32,
    pub fps_denominator: u32,
}
impl SampleRequest {
    // 출력 격자와 원본 시간 변환에 필요한 유한 범위를 검증합니다.
    pub(super) fn validate(&self) -> Result<(), i32> {
        if self.frame < 0
            || !self.origin_ticks.is_finite()
            || !self.speed.is_finite()
            || self.speed <= 0.0
            || self.fps_numerator == 0
            || self.fps_denominator == 0
        {
            return Err(INVALID);
        }
        self.source_time()?;
        Ok(())
    }
    // 같은 시간 변환을 사용하는 요청인지 비교하여 컷 식별자와 독립적으로 프레임을 재사용합니다.
    fn same_clock(&self, other: &Self) -> bool {
        self.origin_ticks == other.origin_ticks
            && self.speed == other.speed
            && self.fps_numerator == other.fps_numerator
            && self.fps_denominator == other.fps_denominator
    }
    // 기존 AVTB·배속 처리의 마이크로초 변환 순서를 보존합니다.
    fn adjusted_us(&self, ticks: i64) -> Result<i64, i32> {
        let value =
            (((ticks as f64 / 10.0).round() - self.origin_ticks / 10.0) / self.speed).trunc();
        if !value.is_finite() || value < i64::MIN as f64 || value >= i64::MAX as f64 {
            return Err(INVALID);
        }
        Ok(value as i64)
    }
    // 표시 시각을 가장 가까운 출력 프레임 번호로 반올림하며 절반은 0에서 먼 쪽으로 보냅니다.
    pub(super) fn index(&self, ticks: i64) -> Result<i64, i32> {
        let numerator = self.adjusted_us(ticks)? as i128 * self.fps_numerator as i128;
        let denominator = 1_000_000i128 * self.fps_denominator as i128;
        let rounded = (numerator.abs() + denominator / 2) / denominator * numerator.signum();
        i64::try_from(rounded).map_err(|_| INVALID)
    }
    // 원본 EOF는 올림하여 끝 직전의 표시 가능한 출력 프레임을 보존합니다.
    fn end_index(&self, ticks: i64) -> Result<i64, i32> {
        let numerator = self.adjusted_us(ticks)? as i128 * self.fps_numerator as i128;
        let denominator = 1_000_000i128 * self.fps_denominator as i128;
        let result = -(-numerator).div_euclid(denominator);
        i64::try_from(result).map_err(|_| INVALID)
    }
    // 요청한 출력 프레임 중심을 원본 시각으로 역변환해 이전 키프레임 탐색의 기준으로 씁니다.
    fn source_time(&self) -> Result<i64, i32> {
        let value = self.origin_ticks
            + self.frame as f64 * self.fps_denominator as f64 * 10_000_000.0
                / self.fps_numerator as f64
                * self.speed;
        if !value.is_finite() || value < i64::MIN as f64 || value >= i64::MAX as f64 {
            return Err(INVALID);
        }
        Ok(value.round() as i64)
    }
}

#[derive(Default)]
pub(super) struct FrameSampler {
    current: Option<DecodedFrame>,
    next: Option<DecodedFrame>,
    converted: Option<Arc<NativeFrame>>,
    rendered: Option<(Transform, Arc<NativeFrame>)>,
    renderer: super::transform::FrameTransform,
    previous: Option<SampleRequest>,
    eof: bool,
    #[cfg(test)]
    pub(super) decoded_count: usize,
    #[cfg(test)]
    pub(super) converted_count: usize,
}
impl FrameSampler {
    // 원본 위치가 바뀌면 보관 중인 미디어 버퍼를 먼저 반환합니다.
    pub(super) fn reset(&mut self) {
        self.current = None;
        self.next = None;
        self.converted = None;
        self.rendered = None;
        self.previous = None;
        self.eof = false;
    }
    // 일반 순차 읽기로 전환할 때 마지막 표시 프레임 바로 다음 시각을 제공합니다.
    pub(super) fn next_read_time(&self) -> Option<i64> {
        self.current
            .as_ref()
            .and_then(|frame| frame.timestamp.checked_add(1))
    }
    // 기존 원본 크기 표본 API를 변환 없는 요청으로 유지합니다.
    pub(super) fn frame(
        &mut self,
        decoder: &mut FrameDecoder,
        request: SampleRequest,
        cancel: &AtomicBool,
    ) -> Result<Option<Arc<NativeFrame>>, i32> {
        self.frame_rendered(decoder, request, None, cancel)
    }
    // 취소·오류가 난 요청의 표본을 다음 요청에서 사용하지 않습니다.
    pub(super) fn frame_rendered(
        &mut self,
        decoder: &mut FrameDecoder,
        request: SampleRequest,
        transform: Option<Transform>,
        cancel: &AtomicBool,
    ) -> Result<Option<Arc<NativeFrame>>, i32> {
        let result = self.frame_inner(decoder, request, transform, cancel);
        if result.is_err() {
            self.reset();
        }
        result
    }
    // 현재·다음 원본 평면 두 장만 비교하고 선택된 프레임만 한 번 색 변환합니다.
    fn frame_inner(
        &mut self,
        decoder: &mut FrameDecoder,
        request: SampleRequest,
        transform: Option<Transform>,
        cancel: &AtomicBool,
    ) -> Result<Option<Arc<NativeFrame>>, i32> {
        request.validate()?;
        if let Some(transform) = transform {
            super::transform::output_length(transform)?;
        }
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        if decoder.info().duration <= 0
            || request.frame >= request.end_index(decoder.info().duration)?
        {
            return Ok(None);
        }
        let mut reuse = false;
        if let Some(previous) = self.previous
            && request.same_clock(&previous)
        {
            reuse = request.frame == previous.frame
                || request.frame == previous.frame.saturating_add(1);
            if !reuse && let (Some(current), Some(next)) = (&self.current, &self.next) {
                reuse = request.index(current.timestamp)? <= request.frame
                    && request.index(next.timestamp)? > request.frame;
            }
        }
        if !reuse {
            self.reset();
            let seek = request
                .source_time()?
                .clamp(0, decoder.info().duration.saturating_sub(1));
            self.current = decoder.read_raw(Some(seek), true, cancel)?;
            #[cfg(test)]
            {
                self.decoded_count += usize::from(self.current.is_some());
            }
        }
        if self.current.is_none() {
            self.previous = Some(request);
            return Ok(None);
        }
        loop {
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            if self.next.is_none() && !self.eof {
                self.next = decoder.read_raw(None, true, cancel)?;
                self.eof = self.next.is_none();
                #[cfg(test)]
                {
                    self.decoded_count += usize::from(self.next.is_some());
                }
                if let Some(next) = &self.next
                    && next.timestamp < self.current.as_ref().unwrap().timestamp
                {
                    return Err(INVALID);
                }
            }
            if let Some(next) = &self.next
                && request.index(next.timestamp)? <= request.frame
            {
                self.current = self.next.take();
                self.converted = None;
                self.rendered = None;
            } else {
                break;
            }
        }
        let current = self.current.as_ref().unwrap();
        let end = if current.duration > 0 {
            current
                .timestamp
                .checked_add(current.duration)
                .ok_or(INVALID)?
        } else {
            decoder.info().duration
        };
        if self.eof && request.frame >= request.end_index(end)? {
            self.previous = Some(request);
            return Ok(None);
        }
        if let Some(transform) = transform {
            if self
                .rendered
                .as_ref()
                .is_none_or(|(previous, _)| *previous != transform)
            {
                self.rendered = None;
                self.rendered = Some((
                    transform,
                    Arc::new(self.renderer.render(current, transform, cancel)?),
                ));
            }
            self.previous = Some(request);
            return Ok(self.rendered.as_ref().map(|(_, frame)| frame.clone()));
        }
        if self.converted.is_none() {
            self.converted = Some(Arc::new(current.render(cancel)?));
            #[cfg(test)]
            {
                self.converted_count += 1;
            }
        }
        self.previous = Some(request);
        Ok(self.converted.clone())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    // 요청 구조체 크기와 잘못된 핸들·프레임률의 거절을 확인합니다.
    #[test]
    fn sample_abi_rejects_invalid_inputs() {
        assert_eq!(size_of::<SampleRequest>(), 32);
        let request = SampleRequest {
            frame: 0,
            origin_ticks: 0.0,
            speed: 1.0,
            fps_numerator: 10,
            fps_denominator: 1,
        };
        for request in [
            request,
            SampleRequest {
                fps_denominator: 0,
                ..request
            },
        ] {
            assert_eq!(
                unsafe {
                    crate::media::ezshot_media_sample(
                        std::ptr::null(),
                        request,
                        std::ptr::null_mut(),
                        0,
                        None,
                        0,
                        std::ptr::null_mut(),
                    )
                },
                INVALID
            );
        }
    }
    // 배속·음수 원점·절반 반올림과 EOF 올림을 정수 격자 기준으로 검사합니다.
    #[test]
    fn clock_rounding_and_end_are_distinct() {
        let clock = SampleRequest {
            frame: 0,
            origin_ticks: 0.0,
            speed: 1.0,
            fps_numerator: 10,
            fps_denominator: 1,
        };
        assert_eq!(clock.index(499_990).unwrap(), 0);
        assert_eq!(clock.index(500_000).unwrap(), 1);
        assert_eq!(clock.index(-500_000).unwrap(), -1);
        assert_eq!(clock.end_index(49_500_000).unwrap(), 50);
        assert_eq!(clock.index(49_500_000).unwrap(), 50);
        let clock = SampleRequest {
            frame: 12,
            origin_ticks: -3_000_000.0,
            speed: 2.0,
            ..clock
        };
        assert_eq!(clock.source_time().unwrap(), 21_000_000);
        assert_eq!(clock.index(21_000_000).unwrap(), 12);
        for invalid in [
            SampleRequest {
                speed: 0.0,
                ..clock
            },
            SampleRequest {
                origin_ticks: f64::NAN,
                ..clock
            },
            SampleRequest {
                fps_numerator: 0,
                ..clock
            },
            SampleRequest {
                frame: i64::MAX,
                ..clock
            },
        ] {
            assert!(invalid.validate().is_err());
        }
    }
}

#[cfg(test)]
mod media_tests {
    use super::*;
    use crate::media::{decoder, tests::sample};
    use std::time::{Duration, Instant};

    // 반복 프레임의 변환을 공유하고 크기 변경·일반 읽기·취소 이후에도 이전 출력 소유권을 보존합니다.
    #[test]
    #[ignore = "EZSHOT_MEDIA_SAMPLES의 30 FPS AVC 표본이 필요합니다."]
    fn rendered_sampler_reuses_and_recovers() {
        let _runtime = decoder::Runtime::start().unwrap();
        let cancel = AtomicBool::new(false);
        let mut decoder = FrameDecoder::open(&sample("capture-h264.mkv"), true, &cancel).unwrap();
        let mut sampler = FrameSampler::default();
        let request = SampleRequest {
            frame: 0,
            origin_ticks: 0.0,
            speed: 1.0,
            fps_numerator: 60,
            fps_denominator: 1,
        };
        let geometry = Transform {
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
            rotation: 0,
            width: 160,
            height: 90,
            stride: 640,
        };
        let mut padding_sampler = FrameSampler::default();
        for stride in [640, 656] {
            let output = padding_sampler
                .frame_rendered(
                    &mut decoder,
                    request,
                    Some(Transform { stride, ..geometry }),
                    &cancel,
                )
                .unwrap()
                .unwrap();
            assert!(
                output
                    .pixels
                    .chunks_exact(stride as usize)
                    .all(|row| row[640..].iter().all(|v| *v == 0)),
                "변환 버퍼 재사용 후 패딩에 이전 픽셀이 남았습니다."
            );
        }
        let first = sampler
            .frame_rendered(&mut decoder, request, Some(geometry), &cancel)
            .unwrap()
            .unwrap();
        let baseline = first.pixels.to_vec();
        let decoded = sampler.decoded_count;
        for frame in [0, 1, 0] {
            let repeated = sampler
                .frame_rendered(
                    &mut decoder,
                    SampleRequest { frame, ..request },
                    Some(geometry),
                    &cancel,
                )
                .unwrap()
                .unwrap();
            assert!(Arc::ptr_eq(&first, &repeated));
            assert_eq!(sampler.decoded_count, decoded);
            assert_eq!(sampler.converted_count, 0);
        }
        let cropped = Transform {
            left: 0.25,
            top: 0.25,
            right: 0.75,
            bottom: 0.75,
            width: 80,
            height: 45,
            stride: 320,
            ..geometry
        };
        let resized = sampler
            .frame_rendered(&mut decoder, request, Some(cropped), &cancel)
            .unwrap()
            .unwrap();
        assert_eq!(resized.pixels.len(), 80 * 45 * 4);
        assert_eq!(sampler.decoded_count, decoded);
        assert_eq!(&*first.pixels, &baseline);
        let raw = sampler
            .frame(&mut decoder, request, &cancel)
            .unwrap()
            .unwrap();
        assert_eq!(raw.pixels.len(), 640 * 360 * 4);
        assert_eq!(sampler.decoded_count, decoded);
        assert_eq!(sampler.converted_count, 1);
        let restored = sampler
            .frame_rendered(&mut decoder, request, Some(geometry), &cancel)
            .unwrap()
            .unwrap();
        assert_eq!(&*restored.pixels, &baseline);
        cancel.store(true, Ordering::Relaxed);
        assert!(matches!(
            sampler.frame_rendered(&mut decoder, request, Some(geometry), &cancel),
            Err(CANCELLED)
        ));
        assert!(
            sampler.current.is_none()
                && sampler.next.is_none()
                && sampler.rendered.is_none()
                && sampler.converted.is_none()
        );
        cancel.store(false, Ordering::Relaxed);
        let restored = sampler
            .frame_rendered(&mut decoder, request, Some(geometry), &cancel)
            .unwrap()
            .unwrap();
        assert_eq!(&*restored.pixels, &baseline);
        assert_eq!(&*first.pixels, &baseline);
        assert!(
            sampler
                .frame_rendered(
                    &mut decoder,
                    SampleRequest {
                        frame: 300,
                        ..request
                    },
                    Some(geometry),
                    &cancel
                )
                .unwrap()
                .is_none()
        );
    }

    // 낮은 FPS에서는 누락 프레임을 변환하지 않고 높은 FPS에서는 같은 변환 결과를 재사용합니다.
    #[test]
    #[ignore = "EZSHOT_MEDIA_SAMPLES의 30 FPS AVC 표본이 필요합니다."]
    fn sampler_converts_only_selected_frames() {
        let _runtime = decoder::Runtime::start().unwrap();
        let cancel = AtomicBool::new(false);
        for (fps, count, converted) in [(10, 50, 50), (60, 300, 150)] {
            let mut decoder =
                FrameDecoder::open(&sample("capture-h264.mkv"), true, &cancel).unwrap();
            let mut sampler = FrameSampler::default();
            let mut request = SampleRequest {
                frame: 0,
                origin_ticks: 0.0,
                speed: 1.0,
                fps_numerator: fps,
                fps_denominator: 1,
            };
            let first = sampler
                .frame(&mut decoder, request, &cancel)
                .unwrap()
                .unwrap();
            assert!(Arc::ptr_eq(
                &first,
                &sampler
                    .frame(&mut decoder, request, &cancel)
                    .unwrap()
                    .unwrap()
            ));
            for frame in 1..count {
                request.frame = frame;
                assert!(
                    sampler
                        .frame(&mut decoder, request, &cancel)
                        .unwrap()
                        .is_some()
                );
            }
            assert_eq!(sampler.converted_count, converted);
            assert_eq!(sampler.decoded_count, 150);
            request.frame = count;
            assert!(
                sampler
                    .frame(&mut decoder, request, &cancel)
                    .unwrap()
                    .is_none()
            );
            request.frame = 0;
            assert_eq!(
                &*first.pixels,
                &*sampler
                    .frame(&mut decoder, request, &cancel)
                    .unwrap()
                    .unwrap()
                    .pixels
            );
        }
    }

    // 진행 중 탐색을 취소한 뒤 앞 프레임의 시각·픽셀이 정확히 복구되는지 검사합니다.
    #[test]
    #[ignore = "EZSHOT_MEDIA_SAMPLES의 4K AVC 표본이 필요합니다."]
    fn sampler_cancel_releases_lookahead_and_recovers() {
        let _runtime = decoder::Runtime::start().unwrap();
        let cancel = AtomicBool::new(false);
        let mut decoder = FrameDecoder::open(&sample("seek-2160-h264.mkv"), true, &cancel).unwrap();
        let mut sampler = FrameSampler::default();
        let first = SampleRequest {
            frame: 0,
            origin_ticks: 0.0,
            speed: 1.0,
            fps_numerator: 10,
            fps_denominator: 1,
        };
        let baseline = sampler
            .frame(&mut decoder, first, &cancel)
            .unwrap()
            .unwrap();
        let mut measurements = String::from(
            "취소신호_ms,취소완료_ms
",
        );
        for _ in 0..8 {
            let flag = Arc::new(AtomicBool::new(false));
            let shared = flag.clone();
            let start = Instant::now();
            let timer = std::thread::spawn(move || {
                std::thread::sleep(Duration::from_millis(3));
                shared.store(true, Ordering::Relaxed);
                start.elapsed()
            });
            let result = sampler.frame(&mut decoder, SampleRequest { frame: 25, ..first }, &flag);
            let elapsed = start.elapsed();
            let signal = timer.join().unwrap();
            assert!(matches!(result, Err(CANCELLED)));
            assert!(
                sampler.current.is_none() && sampler.next.is_none() && sampler.converted.is_none()
            );
            let restored = sampler
                .frame(&mut decoder, first, &cancel)
                .unwrap()
                .unwrap();
            assert_eq!(baseline.timestamp, restored.timestamp);
            assert_eq!(&*baseline.pixels, &*restored.pixels);
            measurements.push_str(&format!(
                "{:.4},{:.4}
",
                signal.as_secs_f64() * 1000.0,
                elapsed.as_secs_f64() * 1000.0
            ));
        }
        if let Some(root) = std::env::var_os("EZSHOT_MEDIA_OUTPUT") {
            std::fs::write(
                std::path::Path::new(&root).join("sampler-cancellation.csv"),
                measurements,
            )
            .unwrap();
        }
    }
}

#[cfg(test)]
mod benchmarks {
    use super::*;
    use crate::media::{decoder, tests::sample};
    use std::time::Instant;

    // 표본 시각과 고르게 분산된 픽셀을 작은 비교 지문으로 묶어 측정 중 전체 영상 보관을 피합니다.
    fn signature(frame: &NativeFrame) -> (i64, u64) {
        let mut hash = 14695981039346656037u64;
        for index in 0..1024 {
            hash = (hash ^ frame.pixels[index * frame.pixels.len() / 1024] as u64)
                .wrapping_mul(1099511628211);
        }
        (frame.timestamp, hash)
    }

    // 종전처럼 모든 디코딩 프레임을 RGB 변환한 뒤 같은 출력 격자의 표본을 고릅니다.
    fn eager(decoder: &mut FrameDecoder, mut request: SampleRequest) -> (Vec<(i64, u64)>, usize) {
        let cancel = AtomicBool::new(false);
        let mut current = decoder.read(Some(0), &cancel).unwrap().unwrap();
        let mut next = decoder.read(None, &cancel).unwrap();
        let mut decoded = 1 + usize::from(next.is_some());
        let mut result = Vec::new();
        for frame in 0..50 {
            request.frame = frame;
            while next
                .as_ref()
                .is_some_and(|next| request.index(next.timestamp).unwrap() <= frame)
            {
                current = next.take().unwrap();
                next = decoder.read(None, &cancel).unwrap();
                decoded += usize::from(next.is_some());
            }
            result.push(signature(&current));
        }
        (result, decoded)
    }

    // 선택 후 색 변환과 전 프레임 색 변환을 교차 측정하고 같은 원본 표본이 선택되는지 확인합니다.
    #[test]
    #[ignore = "EZSHOT_MEDIA_SAMPLES의 4K AVC 표본과 EZSHOT_MEDIA_OUTPUT 결과 폴더가 필요합니다."]
    fn sampler_conversion_benchmark() {
        let _runtime = decoder::Runtime::start().unwrap();
        let path = sample("seek-2160-h264.mkv");
        let request = SampleRequest {
            frame: 0,
            origin_ticks: 0.0,
            speed: 1.0,
            fps_numerator: 10,
            fps_denominator: 1,
        };
        let mut rows = String::from(
            "반복,경로,처리_ms,디코딩수,색변환수
",
        );
        let mut reference = None;
        for iteration in 0..7 {
            for selected in if iteration % 2 == 0 {
                [false, true]
            } else {
                [true, false]
            } {
                let mut decoder = FrameDecoder::open(&path, true, &AtomicBool::new(false)).unwrap();
                let start = Instant::now();
                let (frames, decoded, converted) = if selected {
                    let mut sampler = FrameSampler::default();
                    let mut frames = Vec::new();
                    for frame in 0..50 {
                        let output = sampler
                            .frame(
                                &mut decoder,
                                SampleRequest { frame, ..request },
                                &AtomicBool::new(false),
                            )
                            .unwrap()
                            .unwrap();
                        frames.push(signature(&output));
                    }
                    (frames, sampler.decoded_count, sampler.converted_count)
                } else {
                    {
                        let (frames, decoded) = eager(&mut decoder, request);
                        (frames, decoded, decoded)
                    }
                };
                let ms = start.elapsed().as_secs_f64() * 1000.0;
                if let Some(reference) = &reference {
                    assert_eq!(&frames, reference);
                } else {
                    reference = Some(frames);
                }
                rows.push_str(&format!(
                    "{iteration},{},{ms:.4},{decoded},{converted}
",
                    if selected {
                        "선택후변환"
                    } else {
                        "전체변환"
                    }
                ));
            }
        }
        let output = std::env::var_os("EZSHOT_MEDIA_OUTPUT").expect("측정 결과 폴더가 필요합니다.");
        std::fs::write(
            std::path::Path::new(&output).join("sampler-conversion.csv"),
            rows,
        )
        .unwrap();
    }
}
