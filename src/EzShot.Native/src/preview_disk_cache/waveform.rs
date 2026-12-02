use super::{INVALID_INPUT, Job, Kind, Result, file_metadata, io_error, with_error};
use crate::{
    placement_group::{aligned, slice},
    timeline_selection::Range,
};
use std::{
    fmt::Write as _,
    fs::OpenOptions,
    io::{Read, Write},
    os::windows::fs::OpenOptionsExt,
    path::Path,
};
use windows::Win32::Storage::FileSystem::FILE_SHARE_READ;

const BUCKET_COUNT: usize = 1024;
const MAX_JSON_BYTES: u64 = 65_536;

// JSON 공백으로 허용되는 네 문자만 제거합니다.
fn trim_json(text: &str) -> &str {
    text.trim_matches([' ', '\t', '\r', '\n'])
}

// 기존 JSON 숫자 문법과 유한한 단정밀도 진폭 범위를 검사합니다.
fn parse_peak(text: &str) -> Option<f32> {
    let text = trim_json(text);
    let mut parts = text.strip_prefix('-').unwrap_or(text).split(['e', 'E']);
    let mantissa = parts.next()?;
    if let Some(exponent) = parts.next() {
        let digits = exponent.strip_prefix(['+', '-']).unwrap_or(exponent);
        if digits.is_empty()
            || !digits.bytes().all(|byte| byte.is_ascii_digit())
            || parts.next().is_some()
        {
            return None;
        }
    }
    let (integer, fractional) = mantissa
        .split_once('.')
        .map_or((mantissa, None), |(a, b)| (a, Some(b)));
    if integer.is_empty()
        || (integer.len() > 1 && integer.starts_with('0'))
        || !integer.bytes().all(|byte| byte.is_ascii_digit())
        || fractional.is_some_and(|digits| {
            digits.is_empty() || !digits.bytes().all(|byte| byte.is_ascii_digit())
        })
    {
        return None;
    }
    text.parse::<f32>()
        .ok()
        .filter(|value| (0.0..=1.0).contains(value))
}

// 기존 UTF-8 배열에 있는 1024개 표본이 모두 올바를 때만 재사용합니다.
fn parse_summary(bytes: &[u8]) -> Option<[f32; BUCKET_COUNT]> {
    let text = std::str::from_utf8(bytes.strip_prefix(b"\xef\xbb\xbf").unwrap_or(bytes)).ok()?;
    let body = trim_json(text).strip_prefix('[')?.strip_suffix(']')?;
    let mut values = body.split(',');
    let mut peaks = [0.0; BUCKET_COUNT];
    for peak in &mut peaks {
        *peak = parse_peak(values.next()?)?;
    }
    values.next().is_none().then_some(peaks)
}

// 크기가 바뀌는 파일도 한도를 넘겨 읽지 않고 손상된 내용은 캐시 미스로 처리합니다.
fn read_summary(path: &Path) -> Result<Option<[f32; BUCKET_COUNT]>> {
    let Some(metadata) = file_metadata(path).filter(|metadata| metadata.len() <= MAX_JSON_BYTES)
    else {
        return Ok(None);
    };
    let file = OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ.0)
        .open(path)
        .map_err(io_error)?;
    let mut bytes = Vec::with_capacity(metadata.len() as usize);
    file.take(MAX_JSON_BYTES + 1)
        .read_to_end(&mut bytes)
        .map_err(io_error)?;
    if bytes.len() as u64 > MAX_JSON_BYTES {
        return Ok(None);
    }
    Ok(parse_summary(&bytes))
}

// 원본 진폭 배열을 기존 배열 형식으로만 저장해 앞선 버전에서도 읽을 수 있게 합니다.
fn write_summary(path: &Path, peaks: &[f32]) -> Result<()> {
    let mut json = String::from("[");
    for (index, value) in peaks.iter().enumerate() {
        if !(0.0..=1.0).contains(value) {
            return Err(INVALID_INPUT);
        }
        if index != 0 {
            json.push(',');
        }
        write!(&mut json, "{value}").unwrap();
    }
    json.push(']');
    OpenOptions::new()
        .write(true)
        .create_new(true)
        .share_mode(0)
        .open(path)
        .and_then(|mut file| file.write_all(json.as_bytes()))
        .map_err(io_error)
}

// 기존 정수 인덱스 비율을 그대로 사용해 구간별 최고 진폭을 반환합니다.
fn reduce(peaks: &[f32], output: &mut [f32]) {
    output.fill(0.0);
    for (index, peak) in peaks.iter().copied().enumerate() {
        let bucket = index * output.len() / peaks.len();
        if peak > output[bucket] {
            output[bucket] = peak;
        }
    }
}

// 캐시 읽기·기록과 고정 길이 파형의 구간 집계를 같은 규약으로 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_waveform(
    job: *const Job,
    input: Range<f32>,
    output: *mut f32,
    length: usize,
    hit: *mut u32,
    error: *mut u32,
) -> i32 {
    with_error(error, || {
        if !aligned(job)
            || !aligned(hit)
            || !aligned(output)
            || !(1..=BUCKET_COUNT).contains(&length)
        {
            return Err(INVALID_INPUT);
        }
        let job = unsafe { &*job };
        if !matches!(job.kind, Kind::Waveform) {
            return Err(INVALID_INPUT);
        }
        let output = unsafe { std::slice::from_raw_parts_mut(output, length) };
        match input.length {
            0 => {
                let peaks = read_summary(&job.target)?;
                unsafe { *hit = u32::from(peaks.is_some()) };
                if let Some(peaks) = peaks {
                    reduce(&peaks, output);
                }
            }
            BUCKET_COUNT => {
                let peaks = unsafe { slice(input.data, input.length) }.map_err(|code| (code, 0))?;
                write_summary(job.pending.as_deref().ok_or(INVALID_INPUT)?, peaks)?;
                reduce(peaks, output);
                unsafe { *hit = 1 };
            }
            _ => return Err(INVALID_INPUT),
        }
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 기존 공백·BOM·지수 수 표기를 읽고 손상된 배열은 재사용하지 않습니다.
    #[test]
    fn summary_reads_legacy_json() {
        let input = format!("\u{feff} [1e-1, 1E+0, -0, {}0]\r\n", "0,".repeat(1020));
        let peaks = parse_summary(input.as_bytes()).unwrap();
        assert_eq!(&peaks[..4], &[0.1, 1.0, -0.0, 0.0]);
        assert!(parse_summary(input.replace("1e-1", "01").as_bytes()).is_none());
        assert!(parse_summary(input.replace("1e-1", "1.").as_bytes()).is_none());
        assert!(parse_summary(input.replace("1E+0", "2").as_bytes()).is_none());
        assert!(parse_summary(input.replace("0]\r\n", "0,]\r\n").as_bytes()).is_none());
    }
}
