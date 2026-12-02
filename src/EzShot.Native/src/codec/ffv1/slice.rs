use super::{Contexts, Range, check_cancel, parameters::Parameters};
use crate::container::{Error, Result};
use std::sync::atomic::AtomicBool;

pub(super) struct Header {
    pub x: usize,
    pub y: usize,
    pub width: usize,
    pub height: usize,
    grid: [usize; 4],
    pub quantization: Vec<usize>,
}
impl Header {
    // 버전 0·1의 프레임 전체를 단일 예측 영역으로 지정합니다.
    pub fn full(width: usize, height: usize) -> Self {
        Self {
            x: 0,
            y: 0,
            width,
            height,
            grid: [0, 0, 1, 1],
            quantization: vec![0; 3],
        }
    }
    // 영역 좌표와 문맥 표 인덱스를 검증하고 프레임 픽셀 좌표로 변환합니다.
    pub fn read(
        input: &mut Range<'_>,
        parameters: &Parameters,
        width: usize,
        height: usize,
    ) -> Result<Self> {
        let mut states = [128; 32];
        let gx = input.symbol(&mut states, false)? as usize;
        let gy = input.symbol(&mut states, false)? as usize;
        let gw = input.symbol(&mut states, false)? as usize + 1;
        let gh = input.symbol(&mut states, false)? as usize + 1;
        if gx + gw > parameters.slices_x || gy + gh > parameters.slices_y {
            return Err(Error::Invalid("FFV1 영역 좌표"));
        }
        let mut quantization = Vec::new();
        for _ in 0..2 + usize::from(parameters.alpha) {
            let index = input.symbol(&mut states, false)? as usize;
            if index >= parameters.quantization.len() {
                return Err(Error::Invalid("FFV1 영역 양자화 표"));
            }
            quantization.push(index);
        }
        let picture = input.symbol(&mut states, false)?;
        if picture > 3 {
            return Err(Error::Invalid("FFV1 프레임 주사 구조"));
        }
        let _sar_num = input.symbol(&mut states, false)?;
        let _sar_den = input.symbol(&mut states, false)?;
        let x = gx * width / parameters.slices_x;
        let y = gy * height / parameters.slices_y;
        Ok(Self {
            x,
            y,
            width: (gx + gw) * width / parameters.slices_x - x,
            height: (gy + gh) * height / parameters.slices_y - y,
            grid: [gx, gy, gw, gh],
            quantization,
        })
    }
    // 비키프레임에서 이전 프레임과 같은 공간 영역의 문맥을 찾습니다.
    pub fn same_region(&self, other: &Self) -> bool {
        self.grid == other.grid
    }
    // 겹치거나 빠진 분할 영역이 출력 메모리를 중복 덮어쓰지 않도록 격자를 표시합니다.
    pub fn occupy(&self, occupied: &mut [bool], columns: usize) -> Result<()> {
        let [x, y, w, h] = self.grid;
        for row in y..y + h {
            for column in x..x + w {
                let cell = occupied
                    .get_mut(row * columns + column)
                    .ok_or(Error::Invalid("FFV1 영역 격자 범위"))?;
                if std::mem::replace(cell, true) {
                    return Err(Error::Invalid("FFV1 중복 분할 영역"));
                }
            }
        }
        Ok(())
    }
}

pub(super) struct Slice {
    pub header: Header,
    pub contexts: Vec<Contexts>,
}
impl Slice {
    // 독립 분할 영역의 문맥을 만들며 프레임 전체 문맥 예산을 넘으면 거절합니다.
    pub fn new(header: Header, parameters: &Parameters, memory: &mut usize) -> Result<Self> {
        let mut result = Self {
            header,
            contexts: Vec::new(),
        };
        result.ensure(parameters, memory)?;
        Ok(result)
    }
    // 영역은 유지한 채 선택한 양자화 표와 필요한 문맥 용량만 갱신합니다.
    pub fn update(
        &mut self,
        header: Header,
        parameters: &Parameters,
        memory: &mut usize,
    ) -> Result<()> {
        self.header = header;
        self.ensure(parameters, memory)
    }
    // 각 문맥의 실제 예약 크기를 계산해 악성 분할 수에 의한 과다 할당을 방지합니다.
    pub fn bytes(&self) -> usize {
        self.contexts
            .iter()
            .map(|context| context.count() * 32)
            .sum()
    }
    // 더 큰 표로 변경되는 경우만 새 초기 상태를 배정하고 기존 접두 문맥은 재사용합니다.
    fn ensure(&mut self, parameters: &Parameters, memory: &mut usize) -> Result<()> {
        for index in 0..2 + usize::from(parameters.alpha) {
            let quant = &parameters.quantization[self.header.quantization[index]];
            let previous = self.contexts.get(index).map_or(0, Contexts::count);
            if previous < quant.count {
                let next = *memory + (quant.count - previous) * 32;
                if next > 128 * 1024 * 1024 {
                    return Err(Error::Limit);
                }
                let context = Contexts::new(quant, parameters.coder == 0)?;
                if index == self.contexts.len() {
                    self.contexts.push(context);
                } else {
                    self.contexts[index] = context;
                }
                *memory = next;
            }
        }
        Ok(())
    }
}

// 표준 다항식의 한 바이트 CRC 전이를 컴파일 시 생성합니다.
const fn crc_table() -> [u32; 256] {
    let mut table = [0; 256];
    let mut index = 0;
    while index < table.len() {
        let mut value = (index as u32) << 24;
        let mut bit = 0;
        while bit < 8 {
            value = (value << 1)
                ^ if value & 0x80000000 != 0 {
                    0x04c11db7
                } else {
                    0
                };
            bit += 1;
        }
        table[index] = value;
        index += 1;
    }
    table
}

// IEEE 비반사 CRC를 계산하며 큰 패킷에서도 일정 바이트 간격으로 취소를 확인합니다.
pub(super) fn crc32(data: &[u8], cancel: Option<&AtomicBool>) -> Result<u32> {
    const TABLE: [u32; 256] = crc_table();
    let mut crc = 0u32;
    for chunk in data.chunks(65536) {
        if let Some(cancel) = cancel {
            check_cancel(cancel)?;
        }
        for byte in chunk {
            crc = (crc << 8) ^ TABLE[((crc >> 24) as u8 ^ byte) as usize];
        }
    }
    Ok(crc)
}

// 프레임 뒤에서 24비트 길이를 읽어 영역 경계를 복원하고 CRC·오류 상태를 먼저 검증합니다.
pub(super) fn boundaries(
    packet: &[u8],
    parameters: &Parameters,
    cancel: &AtomicBool,
) -> Result<Vec<std::ops::Range<usize>>> {
    let trailer = 3 + 5 * usize::from(parameters.crc);
    let mut end = packet.len();
    let mut result = Vec::new();
    while end > 0 {
        if result.len() >= parameters.slices_x * parameters.slices_y || end < trailer + 2 {
            return Err(Error::Invalid("FFV1 영역 꼬리 크기"));
        }
        let bytes = &packet[end - trailer..];
        let length = u32::from_be_bytes([0, bytes[0], bytes[1], bytes[2]]) as usize;
        let start = end
            .checked_sub(length + trailer)
            .filter(|_| length >= 2)
            .ok_or(Error::Invalid("FFV1 영역 패킷 크기"))?;
        check_cancel(cancel)?;
        if parameters.crc && (bytes[3] != 0 || crc32(&packet[start..end], Some(cancel))? != 0) {
            return Err(Error::Invalid("FFV1 영역 CRC·오류 상태"));
        }
        result.push(start..end);
        end = start;
    }
    if result.is_empty() {
        return Err(Error::Invalid("FFV1 빈 프레임"));
    }
    result.reverse();
    Ok(result)
}
