use crate::{boundary, INVALID, library_files::same_path, placement_group::aligned, timeline_selection::Range};
use std::{ffi::OsString, os::windows::{ffi::OsStringExt, fs::MetadataExt}, path::PathBuf};

#[repr(C)]
pub struct Identity { pub bytes: [u8; 16] }

#[repr(C)]
pub struct Fingerprint { pub length: i64, pub modified: i64 }

// 같은 파일 정보 스냅샷에서 길이·수정 시각을 읽고 분석 전후 변경을 판정합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_fingerprint(value: Range<u16>, mode: u32, expected: *const Fingerprint, flags: u32, output: *mut Fingerprint) -> i32 {
    boundary(|| {
        if !aligned(expected) || !aligned(output) { return Err(INVALID); }
        let file = unsafe { path(&value)? };
        if mode == 3 {
            if !file.extension().is_some_and(|extension| same_path(std::path::Path::new(extension), std::path::Path::new("mp4"))) { return Err(282); }
            unsafe { *output = Fingerprint { length: 0, modified: 0 }; }
            return Ok(());
        }
        let metadata = std::fs::metadata(&file).ok().filter(|metadata| metadata.is_file());
        let Some(metadata) = metadata else { return Err(if mode == 1 { 280 } else { 279 }); };
        let actual = Fingerprint { length: i64::try_from(metadata.len()).map_err(|_| INVALID)?,
            modified: i64::try_from(metadata.last_write_time()).map_err(|_| INVALID)?.checked_add(504_911_232_000_000_000).ok_or(INVALID)? };
        let expected = unsafe { &*expected };
        if mode == 1 && (flags != 3 || actual.length != expected.length || actual.modified != expected.modified) { return Err(280); }
        unsafe { *output = actual; }
        Ok(())
    })
}

#[repr(C)]
pub struct Descriptor {
    pub id: [u8; 16],
    pub duration: i64,
    pub offset: i64,
    pub width: i32,
    pub height: i32,
    pub numerator: i32,
    pub denominator: i32,
    pub ownership: i32,
    pub audio_kind: i32,
    pub flags: u32,
}

// UTF-16 문자열을 손실 없이 경로로 변환하고 빌린 메모리를 보관하지 않습니다.
unsafe fn path(value: &Range<u16>) -> Result<PathBuf, i32> {
    Ok(PathBuf::from(OsString::from_wide(unsafe { value.read()? })))
}

// .NET의 필수 문자열 검사와 동일하게 유니코드 공백만 있는 값을 거부합니다.
unsafe fn blank(value: &Range<u16>) -> Result<bool, i32> {
    Ok(unsafe { value.read()? }.iter().all(|unit| matches!(*unit, 0x9..=0xd | 0x20 | 0x85 | 0xa0 | 0x1680 | 0x2000..=0x200a | 0x2028 | 0x2029 | 0x202f | 0x205f | 0x3000)))
}

// 기존 .NET의 드라이브·UNC·장치 경로 판정을 파일 존재와 분리하여 보존합니다.
unsafe fn fully_qualified(value: &Range<u16>) -> Result<bool, i32> {
    let text = unsafe { value.read()? };
    let separator = |unit: u16| unit == 47 || unit == 92;
    Ok(text.len() >= 2 && if separator(text[0]) {
        text[1] == 63 || separator(text[1])
    } else {
        text.len() >= 3 && text[1] == 58 && separator(text[2])
            && matches!(text[0], 65..=90 | 97..=122)
    })
}

// 공개 원본 DTO의 필수 값과 오디오·삭제 기록의 불변식을 검사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_asset_validate(input: *const Descriptor, video: Range<u16>, audio: Range<u16>, name: Range<u16>) -> i32 {
    boundary(|| {
        if !aligned(input) { return Err(INVALID); }
        let item = unsafe { &*input };
        let video_path = unsafe { path(&video)? };
        if item.id == [0; 16] || item.duration <= 0 || item.width <= 0 || item.height <= 0
            || item.numerator <= 0 || item.denominator <= 0 || unsafe { blank(&name)? }
            || unsafe { blank(&video)? } || !unsafe { fully_qualified(&video)? }
            || !(0..=1).contains(&item.ownership) || !(0..=2).contains(&item.audio_kind) { return Err(270); }
        if item.flags & 2 != 0 && (item.ownership != 0 || item.flags & 1 == 0) { return Err(271); }
        if item.audio_kind == 2 {
            let audio_path = unsafe { path(&audio)? };
            if unsafe { blank(&audio)? } || !unsafe { fully_qualified(&audio)? } || same_path(&video_path, &audio_path) { return Err(272); }
        } else if item.flags & 4 != 0 || item.offset != 0 { return Err(273); }
        Ok(())
    })
}

// 메타데이터 필수 값·크기·파일 상태 검사를 같은 Rust 경계에서 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_metadata(mode: u32, id: Identity, expected: Identity, flags: u32, first: Range<u16>, second: Range<u16>, limit: i64, output: *mut i64, error: *mut u32) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(error) { return Err(INVALID); }
        unsafe { *output = 0; *error = 0; }
        let file = unsafe { path(&first)? };
        match mode {
            0 | 1 => {
                if id.bytes == [0; 16] || unsafe { blank(&first)? } || (mode == 1 && (!unsafe { fully_qualified(&first)? } || flags == 0)) { return Err(if mode == 0 { 274 } else { 275 }); }
            }
            2 => {
                let metadata = std::fs::metadata(&file).map_err(|failure| { unsafe { *error = failure.raw_os_error().unwrap_or(31) as u32; } 100 })?;
                let length = i64::try_from(metadata.len()).map_err(|_| INVALID)?;
                unsafe { *output = length; }
                if limit >= 0 && length > limit { return Err(276); }
            }
            3 | 4 => {
                let audio = unsafe { path(&second)? };
                let available = flags & 2 == 0 && file.is_file() && (flags & 1 == 0 || audio.is_file());
                if mode == 3 { unsafe { *output = available as i64; } }
                else {
                    if !available { return Err(277); }
                    let length = |path: &PathBuf| std::fs::metadata(path).map(|m| m.len()).map_err(|failure| {
                        unsafe { *error = failure.raw_os_error().unwrap_or(31) as u32; }
                        100
                    });
                    if length(&file)? == 0 || (flags & 4 != 0 && length(&audio)? == 0) { return Err(277); }
                }
            }
            5 => {
                if id.bytes != expected.bytes || flags != 0 { return Err(278); }
            }
            7 => {
                let journal = unsafe { path(&second)? };
                if !file.parent().zip(journal.parent()).is_some_and(|(a,b)| same_path(a,b)) { return Err(278); }
            }
            6 => if unsafe { blank(&first)? } { return Err(275); },
            _ => return Err(INVALID),
        }
        Ok(())
    })
}
