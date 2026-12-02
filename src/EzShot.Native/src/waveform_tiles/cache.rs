use super::{
    BAD_CACHE, CACHE_BUDGET, Callbacks, Fingerprint, Grid, IN_USE_CACHE, INVALID, MIN_RESOLUTION,
    NO_CACHE_SPACE, PANIC, Result, Source, Statistics, TILE_SECONDS, merge,
};
use crate::atomic_file::wide;
use std::{
    collections::HashSet,
    ffi::OsStr,
    fs::{self, File, OpenOptions},
    io::{BufReader, BufWriter, Read, Seek, SeekFrom, Write},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
    sync::{Condvar, Mutex, OnceLock},
    time::{Duration, SystemTime},
};
use windows::{
    Win32::{
        Foundation::GENERIC_READ,
        Storage::FileSystem::{
            FILE_ATTRIBUTE_DIRECTORY, FILE_ATTRIBUTE_REPARSE_POINT, FILE_FLAG_OPEN_REPARSE_POINT,
            FILE_SHARE_READ, FILE_SHARE_WRITE, FILE_WRITE_ATTRIBUTES, GetDiskFreeSpaceExW,
            MOVEFILE_REPLACE_EXISTING, MoveFileExW,
        },
        System::Com::CoCreateGuid,
    },
    core::PCWSTR,
};

const MAGIC: i32 = 0x57415635;
const HEADER_BYTES: u64 = 12;
const RECORD_BYTES: usize = 24;
const BUFFER_BYTES: usize = 65_536;
const DISK_HEADROOM: u64 = 16 * 1024 * 1024;
const MAX_RECORDS: u64 = (TILE_SECONDS / MIN_RESOLUTION) as u64;

struct ActiveDirectories {
    paths: Mutex<HashSet<PathBuf>>,
    changed: Condvar,
}
static ACTIVE: OnceLock<ActiveDirectories> = OnceLock::new();

pub(super) struct Guard {
    pub(super) path: PathBuf,
    active: &'static ActiveDirectories,
}
impl Guard {
    // 같은 물리 폴더를 쓰는 서비스는 타일을 하나씩 처리하고 대기 중에도 취소를 확인합니다.
    pub(super) fn acquire(path: &Path, create: bool, callbacks: Callbacks) -> Result<Self> {
        callbacks.check()?;
        if create {
            fs::create_dir_all(path)?;
        }
        let path = fs::canonicalize(path)?;
        let active = ACTIVE.get_or_init(|| ActiveDirectories {
            paths: Mutex::new(HashSet::new()),
            changed: Condvar::new(),
        });
        let mut paths = active.paths.lock().map_err(|_| PANIC)?;
        while paths.contains(&path) {
            callbacks.check()?;
            paths = active
                .changed
                .wait_timeout(paths, Duration::from_millis(25))
                .map_err(|_| PANIC)?
                .0;
        }
        callbacks.check()?;
        paths.insert(path.clone());
        Ok(Self { path, active })
    }
}
impl Drop for Guard {
    // 실패하거나 취소해도 폴더 사용권을 돌려주어 후속 요청을 깨웁니다.
    fn drop(&mut self) {
        if let Ok(mut paths) = self.active.paths.lock() {
            paths.remove(&self.path);
            self.active.changed.notify_all();
        }
    }
}

#[derive(Clone, Copy)]
pub(super) struct Tile {
    start: f64,
    end: f64,
    resolution: f64,
    records: u64,
}
impl Tile {
    // 기존 1ms·요약 해상도로 저장할 기본 단계의 정확한 크기를 구합니다.
    pub(super) fn new(start: f64, end: f64, resolution: f64) -> Result<Self> {
        let records = ((end - start) / resolution).ceil() as u64;
        if !(1..=MAX_RECORDS).contains(&records) {
            return Err(INVALID.into());
        }
        Ok(Self {
            start,
            end,
            resolution,
            records,
        })
    }

    // v5 파일에는 기본 단계와 인접한 두 구간을 합친 모든 상위 단계가 순서대로 놓입니다.
    fn file_bytes(self) -> u64 {
        let mut length = HEADER_BYTES;
        let mut records = self.records;
        loop {
            length += records * RECORD_BYTES as u64;
            if records == 1 {
                return length;
            }
            records = records.div_ceil(2);
        }
    }
}

struct Pending(PathBuf);
impl Pending {
    // 같은 폴더에서 이름이 겹치지 않는 미완성 파일을 배타적으로 생성합니다.
    fn open(target: &Path) -> Result<(Self, File)> {
        let id = unsafe { CoCreateGuid() }?;
        let mut temporary = target.as_os_str().to_owned();
        temporary.push(format!(".{:032x}.pending", id.to_u128()));
        let temporary = PathBuf::from(temporary);
        let output = OpenOptions::new()
            .write(true)
            .create_new(true)
            .share_mode(FILE_SHARE_READ.0)
            .open(&temporary)?;
        Ok((Self(temporary), output))
    }

    // 같은 디스크에서 완성된 임시 파일만 원자적으로 대상 이름으로 이동합니다.
    fn publish(&self, target: &Path) -> Result<()> {
        let temporary = wide(&self.0);
        let target = wide(target);
        unsafe {
            MoveFileExW(
                PCWSTR(temporary.as_ptr()),
                PCWSTR(target.as_ptr()),
                MOVEFILE_REPLACE_EXISTING,
            )?;
        }
        Ok(())
    }
}
impl Drop for Pending {
    // 실패한 시도에서 생성한 미완성 파일만 닫힌 뒤 정리합니다.
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}

// 가시 타일을 생성할 때만 공간을 확보하고 읽기 성공 뒤 사용 시간을 갱신합니다.
pub(super) fn accumulate(
    path: &Path,
    tile: Tile,
    grid: Grid,
    columns: &mut [Statistics],
    source: &Source<'_>,
    fingerprint: &Fingerprint,
) -> Result<()> {
    match fs::symlink_metadata(path) {
        Ok(_) => {}
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => {
            create(path, tile, source, fingerprint)?
        }
        Err(e) => return Err(e.into()),
    }
    read(path, tile, grid, columns, source.callbacks)
}

// 디스크 여유 공간을 확인하고 원본이 유효한 완성 타일만 공개합니다.
fn create(path: &Path, tile: Tile, source: &Source<'_>, fingerprint: &Fingerprint) -> Result<()> {
    let parent = path.parent().ok_or(INVALID)?;
    let reserve = tile.records * RECORD_BYTES as u64 * 2 + 4096;
    trim(
        parent,
        reserve,
        path.file_name(),
        CACHE_BUDGET,
        source.callbacks,
    )?;
    let name = wide(parent);
    let mut available = 0;
    unsafe {
        GetDiskFreeSpaceExW(PCWSTR(name.as_ptr()), Some(&mut available), None, None)?;
    }
    if available < reserve + DISK_HEADROOM {
        return Err(NO_CACHE_SPACE.into());
    }

    let (pending, output) = Pending::open(path)?;
    let mut output = BufWriter::with_capacity(BUFFER_BYTES, output);
    output.write_all(&MAGIC.to_le_bytes())?;
    output.write_all(&(tile.records as i64).to_le_bytes())?;
    let mut position = 0;
    source.decode(tile.start, tile.end, tile.resolution, |records| {
        for record in records {
            let index = u64::try_from(record.index).map_err(|_| INVALID)?;
            fill_gaps(
                &mut output,
                &mut position,
                index.min(tile.records),
                source.callbacks,
            )?;
            if index < tile.records {
                if index != position {
                    return Err(INVALID.into());
                }
                write_record(&mut output, record.value)?;
                position += 1;
            }
        }
        Ok(())
    })?;
    fill_gaps(&mut output, &mut position, tile.records, source.callbacks)?;
    output.flush()?;
    append_levels(&pending.0, &mut output, tile.records, source.callbacks)?;
    output.get_ref().sync_all()?;
    drop(output);
    source.callbacks.verify(fingerprint)?;
    pending.publish(path)
}

// 비어 있는 기본 구간은 제한된 묶음으로 채우고 각 묶음에서 취소를 확인합니다.
fn fill_gaps(
    output: &mut impl Write,
    position: &mut u64,
    end: u64,
    callbacks: Callbacks,
) -> Result<()> {
    let silence = [0u8; RECORD_BYTES * 256];
    while *position < end {
        callbacks.check()?;
        let count = (end - *position).min(256);
        output.write_all(&silence[..count as usize * RECORD_BYTES])?;
        *position += count;
    }
    Ok(())
}

// 디스크의 직전 단계를 순차 읽고 두 레코드씩 합쳐 완성 단계 뒤에 붙입니다.
fn append_levels(
    path: &Path,
    output: &mut BufWriter<File>,
    mut count: u64,
    callbacks: Callbacks,
) -> Result<()> {
    let input = OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ.0 | FILE_SHARE_WRITE.0)
        .open(path)?;
    let mut input = BufReader::with_capacity(BUFFER_BYTES, input);
    let mut offset = HEADER_BYTES;
    while count > 1 {
        input.seek(SeekFrom::Start(offset))?;
        for index in (0..count).step_by(2) {
            if index.is_multiple_of(256) {
                callbacks.check()?;
            }
            let first = read_record(&mut input)?;
            let value = if index + 1 < count {
                merge(first, read_record(&mut input)?)?
            } else {
                first
            };
            write_record(output, value)?;
        }
        output.flush()?;
        offset += count * RECORD_BYTES as u64;
        count = count.div_ceil(2);
    }
    Ok(())
}

// 타일 헤더와 길이를 확인하고 표시 해상도에 맞는 단계의 구간을 각 열로 합칩니다.
fn read(
    path: &Path,
    tile: Tile,
    grid: Grid,
    columns: &mut [Statistics],
    callbacks: Callbacks,
) -> Result<()> {
    let input = OpenOptions::new()
        .read(true)
        .access_mode(GENERIC_READ.0 | FILE_WRITE_ATTRIBUTES.0)
        .share_mode(FILE_SHARE_READ.0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0)
        .open(path)?;
    let metadata = input.metadata()?;
    if metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT.0 != 0
        || metadata.len() != tile.file_bytes()
    {
        return Err(BAD_CACHE.into());
    }
    let mut input = BufReader::with_capacity(BUFFER_BYTES, input);
    let mut header = [0; HEADER_BYTES as usize];
    input.read_exact(&mut header)?;
    if i32::from_le_bytes(header[..4].try_into().map_err(|_| BAD_CACHE)?) != MAGIC
        || i64::from_le_bytes(header[4..].try_into().map_err(|_| BAD_CACHE)?) != tile.records as i64
    {
        return Err(BAD_CACHE.into());
    }

    let (mut count, mut offset, mut resolution) = (tile.records, HEADER_BYTES, tile.resolution);
    while count > 1 && resolution * 2.0 <= grid.column_seconds {
        offset += count * RECORD_BYTES as u64;
        count = count.div_ceil(2);
        resolution *= 2.0;
    }

    let first =
        (((tile.start - grid.start) / grid.column_seconds).floor() as usize).min(columns.len());
    let end = (((tile.end - grid.start) / grid.column_seconds).ceil() as usize).min(columns.len());
    let mut cursor = HEADER_BYTES;
    for (index, value) in columns.iter_mut().enumerate().take(end).skip(first) {
        if index.is_multiple_of(64) {
            callbacks.check()?;
        }
        let start = grid.start + index as f64 * grid.column_seconds;
        let end = grid.start + (index + 1) as f64 * grid.column_seconds;
        let first = (((start - tile.start) / resolution).floor() as u64).min(count);
        let end = (((end - tile.start) / resolution).ceil() as u64).min(count);
        if first < end {
            let position = offset + first * RECORD_BYTES as u64;
            input.seek_relative(position as i64 - cursor as i64)?;
            for _ in first..end {
                *value = merge(*value, read_record(&mut input)?)?;
            }
            cursor = offset + end * RECORD_BYTES as u64;
        }
    }
    callbacks.check()?;
    input.get_ref().set_modified(SystemTime::now())?;
    Ok(())
}

// 기존 24바이트 리틀엔디언 통계 형식을 변환 없이 순서대로 씁니다.
fn write_record(output: &mut impl Write, value: Statistics) -> Result<()> {
    let mut bytes = [0; RECORD_BYTES];
    bytes[..4].copy_from_slice(&value.minimum.to_le_bytes());
    bytes[4..8].copy_from_slice(&value.maximum.to_le_bytes());
    bytes[8..16].copy_from_slice(&value.square_sum.to_le_bytes());
    bytes[16..].copy_from_slice(&value.count.to_le_bytes());
    output.write_all(&bytes)?;
    Ok(())
}

// 디스크 통계의 크기와 진폭·표본 수의 유효 범위를 검사합니다.
fn read_record(input: &mut impl Read) -> Result<Statistics> {
    let mut bytes = [0; RECORD_BYTES];
    input.read_exact(&mut bytes)?;
    let value = Statistics {
        minimum: f32::from_le_bytes(bytes[..4].try_into().map_err(|_| BAD_CACHE)?),
        maximum: f32::from_le_bytes(bytes[4..8].try_into().map_err(|_| BAD_CACHE)?),
        square_sum: f64::from_le_bytes(bytes[8..16].try_into().map_err(|_| BAD_CACHE)?),
        count: i64::from_le_bytes(bytes[16..].try_into().map_err(|_| BAD_CACHE)?),
    };
    if !(-1.0..=0.0).contains(&value.minimum)
        || !(0.0..=1.0).contains(&value.maximum)
        || !(0.0..=value.count as f64).contains(&value.square_sum)
        || value.count < 0
    {
        return Err(BAD_CACHE.into());
    }
    Ok(value)
}

// 소문자 64자리 지문이 앞에 있는 기존 파형 파일명만 퇴출 후보로 선택합니다.
fn is_cache_name(name: &OsStr) -> bool {
    let bytes = name.as_encoded_bytes();
    bytes.get(..64).is_some_and(|prefix| {
        prefix
            .iter()
            .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(byte))
    }) && bytes
        .windows(6)
        .any(|part| part.eq_ignore_ascii_case(b".wave-"))
        && !bytes.ends_with(b".pending")
}

// 오래된 완성 파일부터 회수하고 열려 있거나 재분석점을 가진 파일은 보존합니다.
pub(super) fn trim(
    directory: &Path,
    reserve: u64,
    protected: Option<&OsStr>,
    limit: u64,
    callbacks: Callbacks,
) -> Result<()> {
    let capacity = limit.checked_sub(reserve).ok_or(IN_USE_CACHE)?;
    let mut files = Vec::new();
    let mut bytes = 0u64;
    for entry in fs::read_dir(directory)? {
        callbacks.check()?;
        let entry = entry?;
        let name = entry.file_name();
        if !is_cache_name(&name) {
            continue;
        }
        let metadata = match entry.metadata() {
            Ok(metadata) => metadata,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => continue,
            Err(error) => return Err(error.into()),
        };
        if metadata.file_attributes() & FILE_ATTRIBUTE_DIRECTORY.0 != 0 {
            continue;
        }
        bytes = bytes.checked_add(metadata.len()).ok_or(IN_USE_CACHE)?;
        if metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT.0 == 0
            && !protected.is_some_and(|file| name.eq_ignore_ascii_case(file))
        {
            files.push((metadata.modified()?, entry.path(), metadata.len()));
        }
    }
    files.sort_unstable();
    for (_, path, length) in files {
        if bytes <= capacity {
            break;
        }
        callbacks.check()?;
        match fs::remove_file(path) {
            Ok(()) => bytes -= length,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => bytes -= length,
            Err(_) => {}
        }
    }
    if bytes > capacity {
        return Err(IN_USE_CACHE.into());
    }
    Ok(())
}
