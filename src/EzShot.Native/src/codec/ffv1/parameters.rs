use super::entropy::{DEFAULT_TRANSITION, Range};
use crate::container::{Error, Result};

pub(super) struct Quantization {
    pub tables: [[i32; 256]; 5],
    pub count: usize,
    pub initial: Vec<[u8; 32]>,
}
impl Quantization {
    // 양의 차이 절반을 반복 길이로 읽고 음의 차이를 대칭 복원합니다.
    pub fn read(input: &mut Range<'_>) -> Result<Self> {
        let mut tables = [[0; 256]; 5];
        let mut scale = 1i32;
        for table in &mut tables {
            let mut states = [128; 32];
            let mut offset = 0usize;
            let mut level = 0;
            while offset < 128 {
                let length = input.symbol(&mut states, false)? as usize + 1;
                if length > 128 - offset {
                    return Err(Error::Invalid("FFV1 양자화 반복 길이"));
                }
                table[offset..offset + length].fill(scale * level);
                level += 1;
                offset += length;
            }
            for i in 1..128 {
                table[256 - i] = -table[i];
            }
            table[128] = -table[127];
            scale = scale.checked_mul(2 * level - 1).ok_or(Error::Limit)?;
            if scale > 65535 {
                return Err(Error::Invalid("FFV1 문맥 수"));
            }
        }
        let count = (scale as usize).div_ceil(2);
        let mut initial = Vec::new();
        initial.try_reserve_exact(count).map_err(|_| Error::Limit)?;
        initial.resize(count, [128; 32]);
        Ok(Self {
            tables,
            count,
            initial,
        })
    }
}

pub(super) struct Parameters {
    pub version: u32,
    pub coder: u32,
    pub rgb: bool,
    pub bits: u32,
    pub chroma: bool,
    pub shift_x: u32,
    pub shift_y: u32,
    pub alpha: bool,
    pub transitions: [u8; 256],
    pub quantization: Vec<Quantization>,
    pub slices_x: usize,
    pub slices_y: usize,
    pub crc: bool,
    pub intra: bool,
}
impl Parameters {
    // 키프레임 또는 버전 3 전역 매개변수를 읽고 픽셀·문맥 메모리 상한을 검증합니다.
    pub fn read(input: &mut Range<'_>, global: bool, width: usize, height: usize) -> Result<Self> {
        let mut states = [128; 32];
        let version = input.symbol(&mut states, false)? as u32;
        if (global && version != 3) || (!global && version > 1) {
            return Err(Error::Unsupported("FFV1 설정 버전"));
        }
        if global {
            let micro = input.symbol(&mut states, false)?;
            if !(4..=65535).contains(&micro) {
                return Err(Error::Unsupported("FFV1 실험 설정 버전"));
            }
        }
        let coder = input.symbol(&mut states, false)? as u32;
        if coder > 2 {
            return Err(Error::Invalid("FFV1 엔트로피 부호"));
        }
        let mut transitions = DEFAULT_TRANSITION;
        if coder == 2 {
            for transition in &mut transitions[1..] {
                let value = (*transition as i32)
                    .checked_add(input.symbol(&mut states, true)?)
                    .ok_or(Error::Invalid("FFV1 사용자 확률표 범위"))?;
                if !(1..=255).contains(&value) {
                    return Err(Error::Invalid("FFV1 사용자 확률표"));
                }
                *transition = value as u8;
            }
        }
        let space = input.symbol(&mut states, false)?;
        if space > 1 {
            return Err(Error::Invalid("FFV1 색 공간"));
        }
        let bits = if version == 0 {
            8
        } else {
            input.symbol(&mut states, false)? as u32
        };
        let bits = if bits == 0 { 8 } else { bits };
        if !(8..=16).contains(&bits) {
            return Err(Error::Unsupported("FFV1 표본 비트 수"));
        }
        let chroma = input.bit(&mut states[0])?;
        let shift_x = input.symbol(&mut states, false)? as u32;
        let shift_y = input.symbol(&mut states, false)? as u32;
        let alpha = input.bit(&mut states[0])?;
        if shift_x > 4 || shift_y > 4 || (space == 1 && (shift_x != 0 || shift_y != 0 || !chroma)) {
            return Err(Error::Invalid("FFV1 색 표본 구성"));
        }
        let (slices_x, slices_y, count) = if global {
            (
                input.symbol(&mut states, false)? as usize + 1,
                input.symbol(&mut states, false)? as usize + 1,
                input.symbol(&mut states, false)? as usize,
            )
        } else {
            (1, 1, 1)
        };
        if slices_x > width
            || slices_y > height
            || slices_x.checked_mul(slices_y).is_none_or(|n| n > 1024)
            || !(1..=8).contains(&count)
        {
            return Err(Error::Invalid("FFV1 분할 영역·양자화 표 개수"));
        }
        let mut quantization = Vec::new();
        for _ in 0..count {
            quantization.push(Quantization::read(input)?);
        }
        let mut crc = false;
        let mut intra = false;
        if global {
            let mut delta_states = [[128; 32]; 32];
            for quant in &mut quantization {
                if input.bit(&mut states[0])? {
                    let mut predicted = [128u8; 32];
                    for initial in &mut quant.initial {
                        for (column, state) in initial.iter_mut().enumerate() {
                            *state = predicted[column]
                                .wrapping_add(input.symbol(&mut delta_states[column], true)? as u8);
                        }
                        predicted = *initial;
                    }
                }
            }
            let error_control = input.symbol(&mut states, false)?;
            if error_control > 1 {
                return Err(Error::Unsupported("FFV1 CRC 방식"));
            }
            crc = error_control == 1;
            let intra_value = input.symbol(&mut states, false)?;
            if intra_value > 1 {
                return Err(Error::Invalid("FFV1 프레임 독립 설정"));
            }
            intra = intra_value == 1;
        }
        Ok(Self {
            version,
            coder,
            rgb: space == 1,
            bits,
            chroma,
            shift_x,
            shift_y,
            alpha,
            transitions,
            quantization,
            slices_x,
            slices_y,
            crc,
            intra,
        })
    }
}
