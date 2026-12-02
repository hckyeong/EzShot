use crate::container::{Error, Result, binary::Atoms, check_cancel};
use std::fs::{File, OpenOptions};
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;

const MAX_HEADER: usize = 64 * 1024 * 1024;

struct Pending(PathBuf);
impl Drop for Pending {
    // 이 작업이 새로 만든 중간 파일만 실패·취소 뒤 제거합니다.
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

// 중첩 메타데이터를 재작성하고 32비트 청크 위치도 64비트 표로 바꿔 큰 파일을 지원합니다.
fn rewrite(bytes: &[u8], shift: u64, media: std::ops::Range<u64>, depth: usize) -> Result<Vec<u8>> {
    if depth > 8 {
        return Err(Error::Limit);
    }
    let mut result = Vec::new();
    for atom in Atoms::new(bytes) {
        let atom = atom?;
        let (kind, data) = match &atom.kind {
            b"moov" | b"trak" | b"mdia" | b"minf" | b"stbl" => (
                atom.kind,
                rewrite(atom.data, shift, media.clone(), depth + 1)?,
            ),
            b"stco" | b"co64" => {
                if atom.data.len() < 8 {
                    return Err(Error::Invalid("잘린 청크 위치 표"));
                }
                let count = u32::from_be_bytes(atom.data[4..8].try_into().unwrap()) as usize;
                let width = if atom.kind == *b"stco" { 4 } else { 8 };
                if count > MAX_HEADER / 8 || atom.data.len() != 8 + count * width {
                    return Err(Error::Limit);
                }
                let mut data = Vec::new();
                data.try_reserve_exact(8 + count * 8)
                    .map_err(|_| Error::Limit)?;
                data.extend_from_slice(&atom.data[..8]);
                for index in 0..count {
                    let value = &atom.data[8 + index * width..8 + (index + 1) * width];
                    let offset = if width == 4 {
                        u64::from(u32::from_be_bytes(value.try_into().unwrap()))
                    } else {
                        u64::from_be_bytes(value.try_into().unwrap())
                    };
                    if !media.contains(&offset) {
                        return Err(Error::Invalid("영상 데이터 밖 청크 위치"));
                    }
                    data.extend_from_slice(
                        &offset.checked_add(shift).ok_or(Error::Limit)?.to_be_bytes(),
                    );
                }
                (*b"co64", data)
            }
            _ => (atom.kind, atom.data.to_vec()),
        };
        let size = data.len().checked_add(8).ok_or(Error::Limit)?;
        if result
            .len()
            .checked_add(size)
            .is_none_or(|n| n > MAX_HEADER)
        {
            return Err(Error::Limit);
        }
        result.try_reserve(size).map_err(|_| Error::Limit)?;
        result.extend_from_slice(&(size as u32).to_be_bytes());
        result.extend_from_slice(&kind);
        result.extend_from_slice(&data);
    }
    Ok(result)
}

// 고정 크기 버퍼로 파일 범위를 복사하며 취소를 매 청크 경계에서 확인합니다.
fn copy(
    source: &mut File,
    output: &mut File,
    start: u64,
    end: u64,
    buffer: &mut [u8],
    cancel: &AtomicBool,
) -> Result<()> {
    source.seek(SeekFrom::Start(start))?;
    let mut left = end.checked_sub(start).ok_or(Error::Limit)?;
    while left > 0 {
        check_cancel(cancel)?;
        let count = left.min(buffer.len() as u64) as usize;
        source.read_exact(&mut buffer[..count])?;
        output.write_all(&buffer[..count])?;
        left -= count as u64;
    }
    Ok(())
}

// 직접 생성한 단일 mdat MP4의 인덱스를 앞으로 옮기고 청크 위치를 새 파일 구조에 맞춥니다.
pub(crate) fn relocate(path: &Path, cancel: &AtomicBool) -> Result<()> {
    check_cancel(cancel)?;
    let mut source = File::open(path)?;
    let length = source.metadata()?.len();
    let mut position = 0;
    let mut metadata = None;
    let mut media = None;
    while position < length {
        check_cancel(cancel)?;
        source.seek(SeekFrom::Start(position))?;
        let mut header = [0; 8];
        source.read_exact(&mut header)?;
        let short = u32::from_be_bytes(header[..4].try_into().unwrap());
        let (size, head) = match short {
            0 => (length - position, 8),
            1 => {
                let mut big = [0; 8];
                source.read_exact(&mut big)?;
                (u64::from_be_bytes(big), 16)
            }
            value => (u64::from(value), 8),
        };
        let end = position.checked_add(size).ok_or(Error::Limit)?;
        if size < head || end > length {
            return Err(Error::Invalid("출력 MP4 상자 범위"));
        }
        match &header[4..] {
            b"moov" => {
                if metadata.replace(position..end).is_some() {
                    return Err(Error::Invalid("중복 출력 인덱스"));
                }
            }
            b"mdat" if media.replace((position, position + head..end)).is_some() => {
                return Err(Error::Invalid("중복 출력 데이터"));
            }
            _ => (),
        }
        position = end;
    }
    let metadata = metadata.ok_or(Error::Invalid("출력 인덱스 없음"))?;
    let (media_start, data) = media.ok_or(Error::Invalid("출력 데이터 없음"))?;
    if metadata.start < media_start {
        return Ok(());
    }
    let size = usize::try_from(metadata.end - metadata.start).map_err(|_| Error::Limit)?;
    if size > MAX_HEADER {
        return Err(Error::Limit);
    }
    let mut header = Vec::new();
    header.try_reserve_exact(size).map_err(|_| Error::Limit)?;
    header.resize(size, 0);
    source.seek(SeekFrom::Start(metadata.start))?;
    source.read_exact(&mut header)?;
    let normalized = rewrite(&header, 0, data.clone(), 0)?;
    let moved = rewrite(&normalized, normalized.len() as u64, data, 0)?;
    let mut temporary = path.as_os_str().to_os_string();
    temporary.push(".faststart");
    let temporary = PathBuf::from(temporary);
    let mut output = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&temporary)?;
    let _pending = Pending(temporary.clone());
    let mut buffer = vec![0; 1024 * 1024];
    copy(
        &mut source,
        &mut output,
        0,
        media_start,
        &mut buffer,
        cancel,
    )?;
    output.write_all(&moved)?;
    copy(
        &mut source,
        &mut output,
        media_start,
        metadata.start,
        &mut buffer,
        cancel,
    )?;
    copy(
        &mut source,
        &mut output,
        metadata.end,
        length,
        &mut buffer,
        cancel,
    )?;
    output.sync_all()?;
    drop(output);
    drop(source);
    check_cancel(cancel)?;
    std::fs::rename(&temporary, path)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    // 4GiB 경계를 넘는 청크 이동도 잘림 없이 64비트 표로 변환합니다.
    #[test]
    fn promote_offsets_and_reject_outside_media() {
        let mut atom = Vec::from(20u32.to_be_bytes());
        atom.extend_from_slice(b"stco");
        atom.extend_from_slice(&0u32.to_be_bytes());
        atom.extend_from_slice(&1u32.to_be_bytes());
        atom.extend_from_slice(&u32::MAX.to_be_bytes());
        let result = rewrite(&atom, 1024, 0..u64::MAX, 0).unwrap();
        assert_eq!(&result[4..8], b"co64");
        assert_eq!(
            u64::from_be_bytes(result[16..24].try_into().unwrap()),
            u32::MAX as u64 + 1024
        );
        assert!(rewrite(&atom, 1024, 0..100, 0).is_err());
    }
}
