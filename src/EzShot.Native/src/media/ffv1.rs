use super::{
    MediaInfo, NativeFrame,
    output::DecodedFrame,
    packet_decoder::{container_code, open_source},
    packet_source::{Codec, PacketSource},
    planar::PlanarOutput,
};
use crate::codec::ffv1::Decoder;
use crate::{CANCELLED, INVALID, buffer_length};
use std::sync::atomic::{AtomicBool, Ordering};

pub(super) struct Ffv1Decoder {
    source: PacketSource,
    decoder: Decoder,
    output: PlanarOutput,
    packet: Vec<u8>,
    pub info: MediaInfo,
    reset: bool,
    resume: i64,
}
impl Ffv1Decoder {
    // Rust 컨테이너와 무손실 디코더를 연결하고 원본 평면의 색차·알파를 보존합니다.
    pub fn try_open(path: &[u16], cancel: &AtomicBool) -> Result<Option<Self>, i32> {
        let Some(source) = open_source(path, cancel)? else {
            return Ok(None);
        };
        if source.codec != Codec::Ffv1 {
            return Ok(None);
        }
        let info = source.info;
        buffer_length(
            info.width as usize,
            info.height as usize,
            info.width as usize * 4,
            4,
        )?;
        let decoder = Decoder::new(
            info.width as usize,
            info.height as usize,
            &source.configuration,
        )
        .map_err(container_code)?;
        let output = PlanarOutput::new(source.matrix, source.full_range)?;
        Ok(Some(Self {
            source,
            decoder,
            output,
            packet: Vec::new(),
            info,
            reset: true,
            resume: 0,
        }))
    }

    // 선택된 프레임만 표시용 BGRA로 변환하고 취소되면 다음 호출에서 원본 탐색을 복구합니다.
    pub fn read(
        &mut self,
        time: Option<i64>,
        cancel: &AtomicBool,
    ) -> Result<Option<NativeFrame>, i32> {
        let result = self
            .read_raw(time, false, cancel)?
            .map(|frame| frame.render(cancel))
            .transpose();
        if result.is_err() {
            self.reset = true;
        }
        result
    }

    // 프리롤은 원본 평면으로 전달하며 실패한 문맥을 다음 요청에 사용하지 않습니다.
    pub fn read_raw(
        &mut self,
        time: Option<i64>,
        include_preroll: bool,
        cancel: &AtomicBool,
    ) -> Result<Option<DecodedFrame>, i32> {
        let result = self.read_inner(time, include_preroll, cancel);
        if result.is_err() {
            self.reset = true;
        }
        result
    }

    // 이전 키프레임부터 문맥을 복원하고 음수 시각·숨김 표본·원본 끝을 공통 규약으로 처리합니다.
    fn read_inner(
        &mut self,
        time: Option<i64>,
        include_preroll: bool,
        cancel: &AtomicBool,
    ) -> Result<Option<DecodedFrame>, i32> {
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        let target = time.or(if self.reset { Some(self.resume) } else { None });
        if let Some(target) = target {
            if target < 0 {
                return Err(INVALID);
            }
            if target >= self.info.duration {
                return Ok(None);
            }
            self.source.seek(target, cancel).map_err(container_code)?;
            self.decoder.reset();
            self.reset = false;
        }
        loop {
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            let Some(packet) = self
                .source
                .read(&mut self.packet, cancel)
                .map_err(container_code)?
            else {
                return Ok(None);
            };
            let frame = self
                .decoder
                .decode(&self.packet, cancel)
                .map_err(container_code)?;
            let mut timestamp = packet.presentation_ticks;
            let mut duration = packet.duration_ticks;
            if !packet.visible {
                continue;
            }
            if timestamp < 0 {
                let end = timestamp.checked_add(duration).ok_or(INVALID)?;
                if end <= 0 {
                    continue;
                }
                timestamp = 0;
                duration = end;
            }
            if timestamp >= self.info.duration {
                return Ok(None);
            }
            if !include_preroll && target.is_some_and(|target| timestamp < target) {
                continue;
            }
            self.resume = timestamp.saturating_add(duration);
            return Ok(Some(DecodedFrame::from_planar(
                frame,
                self.output.clone(),
                timestamp,
                duration,
            )));
        }
    }
}
