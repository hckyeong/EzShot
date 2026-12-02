use super::{INVALID_INPUT, Result, file_metadata, path, with_error};
use crate::{placement_group::aligned, timeline_selection::Range};
use std::{fmt::Write, os::windows::fs::MetadataExt, path::Path};
use windows::Win32::Security::Cryptography::{BCRYPT_SHA256_ALG_HANDLE, BCryptHash};

const VIDEO_MISSING: i32 = 289;
const AUDIO_MISSING: i32 = 290;
const HASH_ERROR: i32 = 291;
const FILETIME_OFFSET: u64 = 504_911_232_000_000_000;

#[repr(C)]
pub struct Text {
    pub start: u32,
    pub length: u32,
}

#[repr(C)]
pub struct Asset {
    pub duration: i64,
    pub offset: i64,
    pub width: i32,
    pub height: i32,
    pub numerator: i32,
    pub denominator: i32,
    pub audio_kind: i32,
    pub video: Text,
    pub audio: Text,
}

#[repr(C)]
pub struct Clip {
    pub asset: Asset,
    pub start: i64,
    pub source_in: i64,
    pub source_out: i64,
    pub speed: Text,
}

struct KeyWriter<'a> {
    fingerprint: String,
    negative_sign: &'a str,
}

impl Text {
    // 고정 문자열 배열에 저장된 문자열 하나의 범위를 빌립니다.
    fn read<'a>(&self, text: &'a [u16]) -> Result<&'a [u16]> {
        let start = self.start as usize;
        let end = start
            .checked_add(self.length as usize)
            .ok_or(INVALID_INPUT)?;
        text.get(start..end).ok_or(INVALID_INPUT)
    }
}

impl KeyWriter<'_> {
    // 현재 문화권의 음수 부호와 .NET 기본 정수 자릿수를 보존합니다.
    fn number(&mut self, value: i64) {
        if value < 0 {
            self.fingerprint.push_str(self.negative_sign);
        }
        write!(&mut self.fingerprint, "{}", value.unsigned_abs()).unwrap();
    }

    // 필드 구분자로 정수 필드를 추가합니다.
    fn field(&mut self, value: i64) {
        self.fingerprint.push('|');
        self.number(value);
    }

    // 실제 파일 속성의 경로·길이·수정 시각을 동일한 순서로 기록합니다.
    fn file(&mut self, file: &Path, missing_status: i32, clip_index: u32) -> Result<()> {
        let metadata = file_metadata(file).ok_or((missing_status, clip_index))?;
        let modified = metadata
            .last_write_time()
            .checked_add(FILETIME_OFFSET)
            .ok_or(INVALID_INPUT)?;
        self.fingerprint.push('|');
        self.fingerprint.push_str(&file.to_string_lossy());
        self.field(i64::try_from(metadata.len()).map_err(|_| INVALID_INPUT)?);
        self.field(i64::try_from(modified).map_err(|_| INVALID_INPUT)?);
        Ok(())
    }
}

// Windows의 SHA-256으로 기존 캐시와 같은 소문자 64자리 키를 만듭니다.
fn hash(text: &str) -> Result<String> {
    if text.len() > u32::MAX as usize {
        return Err(INVALID_INPUT);
    }
    let mut digest = [0; 32];
    let status =
        unsafe { BCryptHash(BCRYPT_SHA256_ALG_HANDLE, None, text.as_bytes(), &mut digest) };
    if status.is_err() {
        return Err((HASH_ERROR, status.0 as u32));
    }
    let mut encoded = String::with_capacity(64);
    for byte in digest {
        write!(&mut encoded, "{byte:02x}").unwrap();
    }
    Ok(encoded)
}

// 프록시와 파형·대표 이미지가 공유하는 원본 지문을 계산합니다.
fn preview(asset: &Asset, text: &[u16], sign: &str, clip_index: u32) -> Result<String> {
    let mut writer = KeyWriter {
        fingerprint: String::from("preview-v2"),
        negative_sign: sign,
    };
    writer.file(&path(asset.video.read(text)?)?, VIDEO_MISSING, clip_index)?;
    writer.field(asset.duration);
    writer.field(i64::from(asset.width));
    writer.field(i64::from(asset.height));
    writer.field(i64::from(asset.numerator));
    writer.fingerprint.push('/');
    writer.number(i64::from(asset.denominator));
    writer.fingerprint.push('|');
    match asset.audio_kind {
        0 => writer.fingerprint.push_str("None"),
        1 => writer.fingerprint.push_str("Embedded"),
        2 => writer.fingerprint.push_str("Sidecar"),
        kind => write!(&mut writer.fingerprint, "{kind}").unwrap(),
    }
    writer.field(asset.offset);
    if asset.audio.length != 0 {
        writer.file(&path(asset.audio.read(text)?)?, AUDIO_MISSING, clip_index)?;
    }
    hash(&writer.fingerprint)
}

// 클립 순서를 비롯해 실제로 들리는 오디오의 시간축·배속·원본 키를 기록합니다.
fn audio(clips: &[Clip], text: &[u16], duration: i64, speed: &[u16], sign: &str) -> Result<String> {
    let mut writer = KeyWriter {
        fingerprint: String::from(
            "composition-audio-rust-v1|48000|stereo|gain=1|limit=.95|latency=1",
        ),
        negative_sign: sign,
    };
    writer.field(duration);
    writer.fingerprint.push('|');
    writer
        .fingerprint
        .push_str(&String::from_utf16_lossy(speed));
    for (index, clip) in clips.iter().enumerate() {
        let asset = preview(
            &clip.asset,
            text,
            sign,
            u32::try_from(index).map_err(|_| INVALID_INPUT)?,
        )?;
        writer.fingerprint.push('|');
        writer.fingerprint.push_str(&asset);
        writer.field(clip.start);
        writer.field(clip.source_in);
        writer.field(clip.source_out);
        writer.fingerprint.push('|');
        writer
            .fingerprint
            .push_str(&String::from_utf16_lossy(clip.speed.read(text)?));
    }
    hash(&writer.fingerprint)
}

// 입력 DTO 전체를 호출 중에만 빌리고 고정 길이 키 또는 누락 원본 위치를 돌려줍니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_cache_key(
    mode: u32,
    clips: Range<Clip>,
    text: Range<u16>,
    duration: i64,
    speed: Range<u16>,
    sign: Range<u16>,
    output: *mut [u8; 64],
    error: *mut u32,
) -> i32 {
    with_error(error, || {
        if !aligned(output) {
            return Err(INVALID_INPUT);
        }
        let (clips, text, speed, sign) =
            unsafe { (clips.read(), text.read(), speed.read(), sign.read()) };
        let (clips, text, speed, sign) = (
            clips.map_err(|code| (code, 0))?,
            text.map_err(|code| (code, 0))?,
            speed.map_err(|code| (code, 0))?,
            sign.map_err(|code| (code, 0))?,
        );
        let sign = String::from_utf16_lossy(sign);
        let key = match mode {
            0 | 1 if clips.len() == 1 => {
                let key = preview(&clips[0].asset, text, &sign, 0)?;
                if mode == 1 {
                    hash(&format!("native-disk-preview-v1|{key}"))?
                } else {
                    key
                }
            }
            2 => audio(clips, text, duration, speed, &sign)?,
            _ => return Err(INVALID_INPUT),
        };
        unsafe { (*output).copy_from_slice(key.as_bytes()) };
        Ok(())
    })
}
