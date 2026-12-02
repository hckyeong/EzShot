// IETF RFC 9043의 부호화 표·규칙을 Rust로 구현했습니다. 출처·이용 조건은 licenses/rfc9043/NOTICE.txt에 보존합니다.
mod entropy;
mod frame;
mod parallel;
mod parameters;
mod plane;
mod slice;

use crate::container::{Error, Result};
use entropy::{Bits, Range};
use parameters::Parameters;
use plane::{Contexts, Entropy};
use slice::{Header, Slice};
use std::sync::atomic::{AtomicBool, Ordering};

pub struct Plane {
    pub width: usize,
    pub height: usize,
    pub pixels: Vec<u16>,
}
pub struct Frame {
    // YUV는 Y·Cb·Cr·알파, RGB는 G·B·R·알파 순서로 원래 비트 깊이를 유지합니다.
    pub planes: Vec<Plane>,
    pub rgb: bool,
    pub bits: u32,
    pub chroma: bool,
    pub alpha: bool,
    pub shift_x: u32,
    pub shift_y: u32,
}
pub struct Decoder {
    width: usize,
    height: usize,
    parameters: Option<Parameters>,
    slices: Vec<Slice>,
    valid: bool,
    #[cfg(test)]
    parallel: Option<bool>,
}
impl Decoder {
    // 컨테이너 크기와 전역 CRC를 검증하고 실제 영역의 문맥 할당은 첫 키프레임까지 미룹니다.
    pub fn new(width: usize, height: usize, configuration: &[u8]) -> Result<Self> {
        if width == 0
            || height == 0
            || width > 32768
            || height > 32768
            || width
                .checked_mul(height)
                .is_none_or(|n| n > 64 * 1024 * 1024)
        {
            return Err(Error::Limit);
        }
        let parameters = if configuration.is_empty() {
            None
        } else {
            if configuration.len() < 6
                || configuration.len() > 4 * 1024 * 1024
                || slice::crc32(configuration, None)? != 0
            {
                return Err(Error::Invalid("FFV1 전역 설정 CRC·크기"));
            }
            Some(Parameters::read(
                &mut Range::new(&configuration[..configuration.len() - 4])?,
                true,
                width,
                height,
            )?)
        };
        Ok(Self {
            width,
            height,
            parameters,
            slices: Vec::new(),
            valid: false,
            #[cfg(test)]
            parallel: None,
        })
    }

    // 탐색·취소 뒤에는 다음 키프레임에서만 문맥을 다시 사용할 수 있게 합니다.
    pub fn reset(&mut self) {
        self.valid = false;
    }

    // 버전별 영역을 복원하고 실패·취소된 문맥은 다음 키프레임 전까지 폐기합니다.
    pub fn decode(&mut self, packet: &[u8], cancel: &AtomicBool) -> Result<Frame> {
        check_cancel(cancel)?;
        let previous_valid = std::mem::replace(&mut self.valid, false);
        if packet.len() > 256 * 1024 * 1024 {
            return Err(Error::Limit);
        }
        let modern = self.parameters.as_ref().is_some_and(|p| p.version == 3);
        let boundaries = if modern {
            slice::boundaries(packet, self.parameters.as_ref().unwrap(), cancel)?
        } else {
            std::iter::once(0..packet.len()).collect()
        };
        let mut first = Range::new(&packet[boundaries[0].clone()])?;
        let keyframe = first.bit(&mut 128)?;
        if !keyframe && !previous_valid {
            return Err(Error::Invalid("FFV1 선행 키프레임 없음"));
        }
        if keyframe && !modern {
            let parameters = Parameters::read(&mut first, false, self.width, self.height)?;
            if let Some(old) = &self.parameters
                && (old.rgb != parameters.rgb
                    || old.bits != parameters.bits
                    || old.chroma != parameters.chroma
                    || old.alpha != parameters.alpha
                    || old.shift_x != parameters.shift_x
                    || old.shift_y != parameters.shift_y
                    || old.version != parameters.version)
            {
                return Err(Error::Invalid("FFV1 프레임 간 영상 형식 변경"));
            }
            self.parameters = Some(parameters);
        }
        let parameters = self
            .parameters
            .as_ref()
            .ok_or(Error::Invalid("FFV1 매개변수 없음"))?;
        if parameters.intra && !keyframe {
            return Err(Error::Invalid("FFV1 독립 영상의 비키프레임"));
        }
        if keyframe {
            self.slices.clear();
        }
        let mut frame = Frame::new(self.width, self.height, parameters)?;
        let mut occupied = vec![false; parameters.slices_x * parameters.slices_y];
        let mut memory = self.slices.iter().map(Slice::bytes).sum::<usize>();
        let mut first = Some(first);
        let mut pending = Vec::new();
        for boundary in boundaries {
            check_cancel(cancel)?;
            let mut input = match first.take() {
                Some(input) => input,
                None => Range::new(&packet[boundary])?,
            };
            input.set_transitions(&parameters.transitions);
            let header = if modern {
                Header::read(&mut input, parameters, self.width, self.height)?
            } else {
                Header::full(self.width, self.height)
            };
            header.occupy(&mut occupied, parameters.slices_x)?;
            let index = if keyframe {
                self.slices
                    .push(Slice::new(header, parameters, &mut memory)?);
                self.slices.len() - 1
            } else {
                let index = self
                    .slices
                    .iter()
                    .position(|slice| slice.header.same_region(&header))
                    .ok_or(Error::Invalid("FFV1 비키프레임 영역 변경"))?;
                self.slices[index].update(header, parameters, &mut memory)?;
                index
            };
            pending.push((input, index));
        }
        if occupied.iter().any(|filled| !filled) {
            return Err(Error::Invalid("FFV1 누락된 분할 영역"));
        }
        let tiles = self
            .slices
            .iter()
            .map(|slice| {
                parallel::storage_bytes(slice.header.width, slice.header.height, parameters)
            })
            .sum::<usize>();
        let parallel = modern
            && pending.len() > 1
            && self.width * self.height >= 262144
            && tiles <= 64 * 1024 * 1024;
        #[cfg(test)]
        let parallel = self.parallel.unwrap_or(parallel);
        if parallel {
            parallel::decode(pending, &mut self.slices, parameters, &mut frame, cancel)?;
        } else {
            for (mut input, index) in pending {
                decode_region(
                    &mut input,
                    &mut self.slices[index],
                    parameters,
                    &mut frame,
                    (0, 0),
                    cancel,
                )?;
            }
        }
        self.valid = true;
        Ok(frame)
    }
}

// 범위·골롬 경계와 종료 위치를 같은 규칙으로 확인하며 하나의 공간 영역을 복원합니다.
fn decode_region(
    input: &mut Range<'_>,
    slice: &mut Slice,
    parameters: &Parameters,
    frame: &mut Frame,
    origin: (usize, usize),
    cancel: &AtomicBool,
) -> Result<()> {
    let modern = parameters.version == 3;
    if modern && parameters.coder == 0 {
        input.bit(&mut 129)?;
    }
    let trailer = if modern {
        3 + 5 * usize::from(parameters.crc)
    } else {
        0
    };
    let mut entropy = if parameters.coder == 0 {
        Entropy::Rice(Bits::new(input.golomb_bytes(trailer)?))
    } else {
        Entropy::Range(input)
    };
    frame.decode_slice(parameters, slice, &mut entropy, cancel, origin)?;
    if modern {
        match entropy {
            Entropy::Range(input) => input.finish_slice(parameters.crc)?,
            Entropy::Rice(mut input) => input.finish()?,
        }
    }
    Ok(())
}

// 평면·행 경계에서 취소해 손상된 부분 결과가 출력에 노출되지 않도록 합니다.
fn check_cancel(cancel: &AtomicBool) -> Result<()> {
    if cancel.load(Ordering::Relaxed) {
        Err(Error::Cancelled)
    } else {
        Ok(())
    }
}

#[cfg(test)]
mod tests;
