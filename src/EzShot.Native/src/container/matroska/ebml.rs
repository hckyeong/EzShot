use crate::container::{Error, Result, check_cancel};
use std::fs::File;
use std::io::{BufReader, Read, Seek, SeekFrom};
use std::path::Path;
use std::sync::atomic::AtomicBool;

#[derive(Clone, Copy, Debug)]
pub(super) struct Element {
    pub id: u32,
    pub header: u64,
    pub data: u64,
    pub end: u64,
    pub unknown: bool,
}
struct MeasuredFile {
    file: File,
    read_bytes: u64,
}
impl Read for MeasuredFile {
    // 실제 파일에서 가져온 바이트만 세어 선행 읽기 비용까지 포함합니다.
    fn read(&mut self, bytes: &mut [u8]) -> std::io::Result<usize> {
        let count = self.file.read(bytes)?;
        self.read_bytes = self.read_bytes.saturating_add(count as u64);
        Ok(count)
    }
}
impl Seek for MeasuredFile {
    // 파일 탐색을 운영체제에 전달하고 데이터 읽기로 세지 않습니다.
    fn seek(&mut self, position: SeekFrom) -> std::io::Result<u64> {
        self.file.seek(position)
    }
}

pub(super) struct Reader {
    input: BufReader<MeasuredFile>,
    pub position: u64,
    pub length: u64,
}
impl Reader {
    // 작은 헤더 읽기를 묶어 시스템 호출을 줄이고 실제 파일 크기를 고정합니다.
    pub fn open(path: &Path) -> Result<Self> {
        let file = File::open(path)?;
        let length = file.metadata()?.len();
        Ok(Self {
            input: BufReader::with_capacity(
                64 * 1024,
                MeasuredFile {
                    file,
                    read_bytes: 0,
                },
            ),
            position: 0,
            length,
        })
    }
    // 열린 원본에서 실제로 읽은 누적 바이트 수를 제공합니다.
    pub fn read_bytes(&self) -> u64 {
        self.input.get_ref().read_bytes
    }
    // 현재 버퍼 안의 이동은 재사용하고 파일 경계 밖 탐색은 거절합니다.
    pub fn seek(&mut self, position: u64) -> Result<()> {
        if position > self.length {
            return Err(Error::Invalid("EBML 탐색이 파일 범위를 벗어났습니다."));
        }
        let delta = position as i128 - self.position as i128;
        if let Ok(delta) = i64::try_from(delta) {
            self.input.seek_relative(delta)?;
        } else {
            self.input.seek(SeekFrom::Start(position))?;
        }
        self.position = position;
        Ok(())
    }
    // 상위 요소 경계 안에서만 고정 길이 데이터를 읽고 위치를 갱신합니다.
    pub fn read(&mut self, bytes: &mut [u8], end: u64) -> Result<()> {
        let next = self
            .position
            .checked_add(bytes.len() as u64)
            .ok_or(Error::Limit)?;
        if next > end || next > self.length {
            return Err(Error::Invalid("EBML 요소가 잘렸습니다."));
        }
        self.input.read_exact(bytes)?;
        self.position = next;
        Ok(())
    }
    // 최대 8바이트의 가변 길이 정수를 읽으며 길이 미지정 표식을 별도로 반환합니다.
    pub fn vint(&mut self, end: u64, identifier: bool) -> Result<(u64, usize, bool)> {
        let mut bytes = [0; 8];
        self.read(&mut bytes[..1], end)?;
        let length = bytes[0].leading_zeros() as usize + 1;
        if length > if identifier { 4 } else { 8 } {
            return Err(Error::Invalid("EBML 가변 정수의 길이가 잘못됐습니다."));
        }
        self.read(&mut bytes[1..length], end)?;
        let mut value = if identifier {
            bytes[0] as u64
        } else {
            (bytes[0] & (0xffu16 >> length) as u8) as u64
        };
        for byte in &bytes[1..length] {
            value = (value << 8) | *byte as u64;
        }
        Ok((
            value,
            length,
            !identifier && value == (1u64 << (length * 7)) - 1,
        ))
    }
    // 허용된 상위 영역에서 요소 헤더를 읽고 덧셈 오버플로와 길이를 확인합니다.
    pub fn element(&mut self, end: u64) -> Result<Element> {
        let header = self.position;
        let id = self.vint(end, true)?.0 as u32;
        let (length, _, unknown) = self.vint(end, false)?;
        let data = self.position;
        let next = if unknown {
            end
        } else {
            data.checked_add(length).ok_or(Error::Limit)?
        };
        if next > end || next > self.length {
            return Err(Error::Invalid("EBML 요소가 부모 범위를 벗어났습니다."));
        }
        Ok(Element {
            id,
            header,
            data,
            end: next,
            unknown,
        })
    }
    // 최대 8바이트 메타데이터 정수를 읽고 미지정 길이를 거절합니다.
    pub fn unsigned(&mut self, item: Element) -> Result<u64> {
        let length = self.field_size(item, 8)?;
        let mut bytes = [0; 8];
        self.read(&mut bytes[8 - length..], item.end)?;
        Ok(u64::from_be_bytes(bytes))
    }
    // 부호 확장한 정수를 읽어 음수 블록 참조·트랙 오프셋을 보존합니다.
    pub fn signed(&mut self, item: Element) -> Result<i64> {
        let length = self.field_size(item, 8)?;
        if length == 0 {
            return Ok(0);
        }
        let value = self.unsigned(item)?;
        let shift = 64 - length * 8;
        Ok(((value << shift) as i64) >> shift)
    }
    // 32·64비트 실수만 읽고 NaN과 무한대는 거절합니다.
    pub fn float(&mut self, item: Element) -> Result<f64> {
        let length = self.field_size(item, 8)?;
        let mut bytes = [0; 8];
        self.read(&mut bytes[..length], item.end)?;
        let value = match length {
            4 => f32::from_bits(u32::from_be_bytes(bytes[..4].try_into().unwrap())) as f64,
            8 => f64::from_bits(u64::from_be_bytes(bytes)),
            _ => return Err(Error::Invalid("EBML 실수 길이가 잘못됐습니다.")),
        };
        if !value.is_finite() {
            return Err(Error::Invalid("EBML 실수가 유한하지 않습니다."));
        }
        Ok(value)
    }
    // 길이가 알려진 작은 필드만 할당하여 문자열·초기화 데이터를 읽습니다.
    pub fn bytes(&mut self, item: Element, limit: usize, cancel: &AtomicBool) -> Result<Vec<u8>> {
        let length = self.field_size(item, limit)?;
        let mut output = Vec::new();
        self.read_buffer(&mut output, length, item.end, cancel)?;
        Ok(output)
    }
    // 재사용 버퍼를 늘리고 작은 구간 사이에서 취소하며 본문을 읽습니다.
    pub fn read_buffer(
        &mut self,
        output: &mut Vec<u8>,
        length: usize,
        end: u64,
        cancel: &AtomicBool,
    ) -> Result<()> {
        if length > 64 * 1024 * 1024 {
            return Err(Error::Limit);
        }
        if output.len() < length {
            output
                .try_reserve_exact(length - output.len())
                .map_err(|_| Error::Limit)?;
        }
        output.resize(length, 0);
        for chunk in output.chunks_mut(64 * 1024) {
            check_cancel(cancel)?;
            self.read(chunk, end)?;
        }
        check_cancel(cancel)
    }
    // 크기 미지정 스칼라와 상한 밖 메모리 요청을 차단합니다.
    pub fn field_size(&self, item: Element, limit: usize) -> Result<usize> {
        if item.unknown {
            return Err(Error::Invalid("값 필드의 길이가 지정되지 않았습니다."));
        }
        let length = usize::try_from(item.end - item.data).map_err(|_| Error::Limit)?;
        if length > limit {
            return Err(Error::Limit);
        }
        Ok(length)
    }
}
