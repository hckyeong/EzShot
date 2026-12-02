use crate::{INVALID, audio_dsp::wave_write::io_code};
use std::fs::{File, OpenOptions};
use std::io::{Seek, SeekFrom, Write};
use std::path::Path;

pub(super) struct Wave {
    file: File,
    data_start: u64,
    bytes: u64,
    finished: bool,
}

// 장치에서 받은 형식 정보를 변환하지 않고 기록할 수 있는지 확인합니다.
pub(super) fn validate_format(format: &[u8]) -> Result<u16, i32> {
    if format.len() < 18
        || format.len() != 18 + u16::from_le_bytes([format[16], format[17]]) as usize
    {
        return Err(INVALID);
    }
    let align = u16::from_le_bytes([format[12], format[13]]);
    if align == 0 {
        return Err(INVALID);
    }
    Ok(align)
}

impl Wave {
    // 기존 파일을 보존하며 장치 형식 그대로 RIFF 헤더와 새 녹음 파일을 만듭니다.
    pub(super) fn create(path: &Path, format: &[u8]) -> Result<Self, i32> {
        validate_format(format)?;
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(path)
            .map_err(io_code)?;
        file.write_all(b"RIFF\0\0\0\0WAVEfmt ").map_err(io_code)?;
        file.write_all(&(format.len() as u32).to_le_bytes())
            .map_err(io_code)?;
        file.write_all(format).map_err(io_code)?;
        if !format.len().is_multiple_of(2) {
            file.write_all(&[0]).map_err(io_code)?;
        }
        file.write_all(b"data\0\0\0\0").map_err(io_code)?;
        let data_start = file.stream_position().map_err(io_code)?;
        Ok(Self {
            file,
            data_start,
            bytes: 0,
            finished: false,
        })
    }

    // 정상 기록량을 반환하며 전체 파일을 메모리에 올리지 않습니다.
    pub(super) fn bytes(&self) -> u64 {
        self.bytes
    }

    // RIFF 길이 제한을 쓰기 전에 검사하여 길이 필드가 넘치는 파일 생성을 막습니다.
    fn reserve(&self, length: usize) -> Result<(), i32> {
        if self.finished {
            return Err(INVALID);
        }
        let total = self.bytes.checked_add(length as u64).ok_or(INVALID)?;
        let riff = total
            .checked_add(total % 2)
            .and_then(|x| x.checked_add(self.data_start - 8))
            .ok_or(INVALID)?;
        if riff > u32::MAX as u64 {
            return Err(INVALID);
        }
        Ok(())
    }

    // WASAPI의 빌린 버퍼를 관리 배열 복사 없이 파일에 직접 기록합니다.
    pub(super) fn write(&mut self, data: &[u8]) -> Result<(), i32> {
        self.reserve(data.len())?;
        self.file.write_all(data).map_err(io_code)?;
        self.bytes += data.len() as u64;
        Ok(())
    }

    // 무음 패킷은 고정 크기 영 버퍼를 반복해서 기록합니다.
    pub(super) fn silence(&mut self, mut length: usize) -> Result<(), i32> {
        self.reserve(length)?;
        let zeros = [0u8; 8192];
        while length > 0 {
            let count = length.min(zeros.len());
            self.write(&zeros[..count])?;
            length -= count;
        }
        Ok(())
    }

    // 마지막 패딩·실제 길이를 확정하고 디스크 쓰기 오류까지 확인합니다.
    pub(super) fn finish(&mut self) -> Result<u64, i32> {
        if !self.finished {
            let end = self.data_start + self.bytes;
            self.file.seek(SeekFrom::Start(end)).map_err(io_code)?;
            if !self.bytes.is_multiple_of(2) {
                self.file.write_all(&[0]).map_err(io_code)?;
            }
            let size = u32::try_from(end + self.bytes % 2 - 8).map_err(|_| INVALID)?;
            self.file.seek(SeekFrom::Start(4)).map_err(io_code)?;
            self.file.write_all(&size.to_le_bytes()).map_err(io_code)?;
            self.file
                .seek(SeekFrom::Start(self.data_start - 4))
                .map_err(io_code)?;
            self.file
                .write_all(&(self.bytes as u32).to_le_bytes())
                .map_err(io_code)?;
            self.file.sync_all().map_err(io_code)?;
            self.finished = true;
        }
        Ok(self.bytes)
    }
}

impl Drop for Wave {
    // 장치 오류나 호출 중단에도 이미 기록한 원본과 읽을 수 있는 헤더를 최대한 남깁니다.
    fn drop(&mut self) {
        let _ = self.finish();
    }
}
