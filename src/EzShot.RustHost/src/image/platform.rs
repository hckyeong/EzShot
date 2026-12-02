use super::{
    input::unpremul,
    skia::{Bitmap, Graphics, MAX_IMAGE_BYTES, size, zeroes},
};
use crate::protocol::{Cancellation, HostResult};
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::{
    ffi::c_void,
    io,
    path::PathBuf,
    ptr::{self, null, null_mut},
    thread,
    time::Duration,
};

pub(super) mod drag;

const CF_DIB: u32 = 8;
const CF_HDROP: u32 = 15;
const CF_DIBV5: u32 = 17;

#[link(name = "user32")]
unsafe extern "system" {
    fn OpenClipboard(owner: isize) -> i32;
    fn CloseClipboard() -> i32;
    fn EmptyClipboard() -> i32;
    fn GetClipboardData(format: u32) -> isize;
    fn SetClipboardData(format: u32, data: isize) -> isize;
    fn RegisterClipboardFormatW(name: *const u16) -> u32;
    fn CreateWindowExW(
        ex_style: u32,
        class: *const u16,
        name: *const u16,
        style: u32,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        parent: isize,
        menu: isize,
        instance: isize,
        param: *const c_void,
    ) -> isize;
    fn DestroyWindow(window: isize) -> i32;
    fn LoadCursorW(instance: isize, id: usize) -> isize;
    fn DrawIconEx(
        dc: isize,
        x: i32,
        y: i32,
        icon: isize,
        w: i32,
        h: i32,
        frame: u32,
        brush: isize,
        flags: u32,
    ) -> i32;
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GlobalAlloc(flags: u32, length: usize) -> isize;
    fn GlobalSize(memory: isize) -> usize;
    fn GlobalLock(memory: isize) -> *mut u8;
    fn GlobalUnlock(memory: isize) -> i32;
    fn GlobalFree(memory: isize) -> isize;
}

#[link(name = "shell32")]
unsafe extern "system" {
    fn DragQueryFileW(hdrop: isize, index: u32, file: *mut u16, size: u32) -> u32;
}

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateCompatibleDC(dc: isize) -> isize;
    fn CreateDIBSection(
        dc: isize,
        info: *const DibInfo,
        usage: u32,
        bits: *mut *mut u8,
        section: isize,
        offset: u32,
    ) -> isize;
    fn SelectObject(dc: isize, object: isize) -> isize;
    fn DeleteObject(object: isize) -> i32;
    fn DeleteDC(dc: isize) -> i32;
}

struct Clipboard {
    owner: isize,
}
pub(super) struct Global(pub isize);

impl Clipboard {
    // 쓰기는 표시되지 않는 메시지 전용 소유자에서 하며 읽기는 시스템 데이터만 잠급니다.
    fn open(write: bool, cancel: &Cancellation) -> HostResult<Self> {
        let mut state = Self { owner: 0 };
        if write {
            let class = [83, 84, 65, 84, 73, 67, 0];
            state.owner = unsafe {
                CreateWindowExW(0, class.as_ptr(), null(), 0, 0, 0, 0, 0, -3, 0, 0, null())
            };
            if state.owner == 0 {
                return Err(os_error("클립보드 소유자 생성"));
            }
        }
        for _ in 0..5 {
            cancel.check()?;
            if unsafe { OpenClipboard(state.owner) } != 0 {
                return Ok(state);
            }
            thread::sleep(Duration::from_millis(15));
        }
        Err(os_error("클립보드 열기"))
    }
}

impl Drop for Clipboard {
    // 사용자 클립보드의 잠금과 숨은 소유자 핸들을 같은 스레드에서 반환합니다.
    fn drop(&mut self) {
        unsafe {
            CloseClipboard();
            if self.owner != 0 {
                DestroyWindow(self.owner);
            }
        }
    }
}

impl Global {
    // Windows가 소유권을 인수할 이동 가능 메모리에 정확한 바이트를 기록합니다.
    pub(super) fn from_bytes(bytes: &[u8]) -> HostResult<Self> {
        if bytes.is_empty() {
            return Err("비어 있는 데이터는 클립보드로 전송할 수 없습니다.".into());
        }
        let result = Self(unsafe { GlobalAlloc(2, bytes.len()) });
        if result.0 == 0 {
            return Err(os_error("Windows 전송 메모리 할당"));
        }
        let address = unsafe { GlobalLock(result.0) };
        if address.is_null() {
            return Err(os_error("Windows 전송 메모리 잠금"));
        }
        unsafe {
            ptr::copy_nonoverlapping(bytes.as_ptr(), address, bytes.len());
            GlobalUnlock(result.0);
        }
        Ok(result)
    }

    // 성공한 Windows 전송의 메모리 소유권을 운영체제로 넘깁니다.
    pub(super) fn into_raw(mut self) -> isize {
        std::mem::take(&mut self.0)
    }

    // 게시 실패 시에만 Rust 쪽에서 계속 메모리를 소유합니다.
    fn publish(self, format: u32) -> HostResult<()> {
        if unsafe { SetClipboardData(format, self.0) } == 0 {
            return Err(os_error("클립보드 형식 게시"));
        }
        let _ = self.into_raw();
        Ok(())
    }
}

impl Drop for Global {
    // 이미 인수된 OS 전송 블록은 다시 반환하지 않습니다.
    fn drop(&mut self) {
        if self.0 != 0 {
            unsafe {
                GlobalFree(self.0);
            }
        }
    }
}

// Windows 등록 PNG 형식을 반환합니다.
fn png_format() -> HostResult<u32> {
    let name = [80, 78, 71, 0];
    let format = unsafe { RegisterClipboardFormatW(name.as_ptr()) };
    if format == 0 {
        return Err(os_error("PNG 형식 등록"));
    }
    Ok(format)
}

// 공용 캡처와 이미지 복사가 같은 Windows PNG 데이터 전송 경로를 사용합니다.
pub(crate) fn copy_png(png: &[u8], cancel: &Cancellation) -> HostResult<()> {
    let format = png_format()?;
    let png = Global::from_bytes(png)?;
    let _owner = Clipboard::open(true, cancel)?;
    if unsafe { EmptyClipboard() } == 0 {
        return Err(os_error("클립보드 비우기"));
    }
    png.publish(format)
}

// 이미지 픽셀 복사는 기존 앱과 같이 PNG와 표준 DIBv5를 함께 제공합니다.
pub(super) fn copy_bitmap(bitmap: &Bitmap, png: &[u8], cancel: &Cancellation) -> HostResult<()> {
    let format = png_format()?;
    let png = Global::from_bytes(png)?;
    let bitmap = Global::from_bytes(&to_dib(bitmap, cancel)?)?;
    let _owner = Clipboard::open(true, cancel)?;
    if unsafe { EmptyClipboard() } == 0 {
        return Err(os_error("클립보드 비우기"));
    }
    png.publish(format)?;
    bitmap.publish(CF_DIBV5)
}

// 원래 Windows 파일 선택 묶음과 투명 그림을 구분하여 이미지 입력을 복사합니다.
pub(super) fn paste(graphics: &Graphics, cancel: &Cancellation) -> HostResult<Vec<Bitmap>> {
    let format = png_format()?;
    let (paths, bytes) = {
        let _owner = Clipboard::open(false, cancel)?;
        let paths = read_paths()?;
        let image = if paths.is_empty() {
            if let Some(bytes) = read_block(format)? {
                Some(bytes)
            } else {
                read_block(CF_DIBV5)?
                    .or(read_block(CF_DIB)?)
                    .map(as_bitmap_file)
                    .transpose()?
            }
        } else {
            None
        };
        (paths, image)
    };
    if let Some(bytes) = bytes {
        return Ok(vec![graphics.decode(&bytes, true, cancel)?]);
    }
    let mut result = Vec::new();
    let mut total = 0;
    for path in paths {
        cancel.check()?;
        let bytes = bounded_file(&path, MAX_IMAGE_BYTES - total)?;
        total += bytes.len();
        result.push(graphics.decode(&bytes, true, cancel)?);
    }
    Ok(result)
}

// 파일은 정해진 합계 제한 안에서만 복사하고 데이터 성장도 다시 검사합니다.
pub(super) fn bounded_file(path: &std::path::Path, limit: usize) -> HostResult<Vec<u8>> {
    use std::io::Read;
    let file = std::fs::File::open(path).map_err(|error| error.to_string())?;
    let length = file.metadata().map_err(|error| error.to_string())?.len();
    if length == 0 || length > limit as u64 {
        return Err("이미지는 비어 있지 않고 합계 256MiB 이하여야 합니다.".into());
    }
    let mut bytes = Vec::new();
    bytes
        .try_reserve_exact(length as usize)
        .map_err(|_| "이미지 입력 메모리가 부족합니다.")?;
    file.take((limit + 1) as u64)
        .read_to_end(&mut bytes)
        .map_err(|error| error.to_string())?;
    if bytes.is_empty() || bytes.len() > limit {
        return Err("이미지 파일 입력 크기가 올바르지 않습니다.".into());
    }
    Ok(bytes)
}

// OLE와 시스템 파일 복사가 공통으로 사용하는 유니코드 DROPFILES를 만듭니다.
pub(super) fn drop_bytes(paths: &[PathBuf]) -> HostResult<Vec<u8>> {
    if paths.len() > 1024 {
        return Err("한 번에 최대 1024개 파일을 전달할 수 있습니다.".into());
    }
    let mut bytes = vec![0; 20];
    write_i32(&mut bytes, 0, 20);
    write_i32(&mut bytes, 16, 1);
    for path in paths {
        if !path.is_absolute() {
            return Err("캡처 전달 파일의 절대 경로가 필요합니다.".into());
        }
        for unit in path.as_os_str().encode_wide() {
            if unit == 0 {
                return Err("캡처 전달 파일에 널 문자가 있습니다.".into());
            }
            bytes.extend_from_slice(&unit.to_le_bytes());
        }
        bytes.extend_from_slice(&[0, 0]);
    }
    bytes.extend_from_slice(&[0, 0]);
    Ok(bytes)
}

// Windows 탐색기의 파일 복사는 동일한 유니코드 파일 목록을 게시합니다.
pub(super) fn copy_files(paths: &[PathBuf], cancel: &Cancellation) -> HostResult<()> {
    if paths.is_empty() {
        return Ok(());
    }
    let data = Global::from_bytes(&drop_bytes(paths)?)?;
    let _owner = Clipboard::open(true, cancel)?;
    if unsafe { EmptyClipboard() } == 0 {
        return Err(os_error("클립보드 비우기"));
    }
    data.publish(CF_HDROP)
}

// 실제 파일 선택에 포함된 로컬 이미지 경로만 가져옵니다.
fn read_paths() -> HostResult<Vec<PathBuf>> {
    let handle = unsafe { GetClipboardData(CF_HDROP) };
    if handle == 0 {
        return Ok(Vec::new());
    }
    let count = unsafe { DragQueryFileW(handle, u32::MAX, null_mut(), 0) };
    if count > 1024 {
        return Err("클립보드 이미지 파일은 한 번에 최대 1024개입니다.".into());
    }
    let mut result = Vec::new();
    for index in 0..count {
        let length = unsafe { DragQueryFileW(handle, index, null_mut(), 0) };
        if !(1..=32767).contains(&length) {
            continue;
        }
        let mut name = vec![0u16; length as usize + 1];
        if unsafe { DragQueryFileW(handle, index, name.as_mut_ptr(), length + 1) } != length {
            continue;
        }
        let path = PathBuf::from(std::ffi::OsString::from_wide(&name[..length as usize]));
        if path.is_absolute()
            && path
                .extension()
                .and_then(|value| value.to_str())
                .is_some_and(|value| {
                    matches!(
                        value.to_ascii_lowercase().as_str(),
                        "png" | "jpg" | "jpeg" | "bmp" | "gif" | "webp" | "ico"
                    )
                })
        {
            result.push(path);
        }
    }
    Ok(result)
}

// 잠긴 운영체제 공유 블록을 해제하기 전에 원래 바이트를 독립 복사합니다.
fn read_block(format: u32) -> HostResult<Option<Vec<u8>>> {
    let handle = unsafe { GetClipboardData(format) };
    if handle == 0 {
        return Ok(None);
    }
    let length = unsafe { GlobalSize(handle) };
    if length == 0 || length > MAX_IMAGE_BYTES {
        return Err("클립보드 이미지 크기가 올바르지 않습니다.".into());
    }
    let mut bytes = zeroes(length)?;
    let pointer = unsafe { GlobalLock(handle) };
    if pointer.is_null() {
        return Err(os_error("클립보드 이미지 읽기"));
    }
    unsafe {
        ptr::copy_nonoverlapping(pointer, bytes.as_mut_ptr(), length);
        GlobalUnlock(handle);
    }
    Ok(Some(bytes))
}

// 표준 알파 비트맵 헤더에 비선곱 BGRA 픽셀을 적어 다른 앱에서 열 수 있게 합니다.
fn to_dib(bitmap: &Bitmap, cancel: &Cancellation) -> HostResult<Vec<u8>> {
    let length = size(bitmap.width, bitmap.height)?;
    let mut bytes = zeroes(124 + length)?;
    write_i32(&mut bytes, 0, 124);
    write_i32(&mut bytes, 4, bitmap.width as i32);
    write_i32(&mut bytes, 8, -(bitmap.height as i32));
    bytes[12..14].copy_from_slice(&1u16.to_le_bytes());
    bytes[14..16].copy_from_slice(&32u16.to_le_bytes());
    write_i32(&mut bytes, 16, 3);
    write_i32(&mut bytes, 20, length as i32);
    for (offset, value) in [
        (40, 0x00ff0000),
        (44, 0x0000ff00),
        (48, 0x000000ff),
        (52, 0xff000000u32 as i32),
        (56, 0x73524742),
        (108, 4),
    ] {
        write_i32(&mut bytes, offset, value);
    }
    let row_bytes = bitmap.width as usize * 4;
    for (input, output) in bitmap
        .bytes
        .chunks_exact(row_bytes)
        .zip(bytes[124..].chunks_exact_mut(row_bytes))
    {
        cancel.check()?;
        for (from, to) in input.chunks_exact(4).zip(output.chunks_exact_mut(4)) {
            to.copy_from_slice(&[
                unpremul(from[0], from[3]),
                unpremul(from[1], from[3]),
                unpremul(from[2], from[3]),
                from[3],
            ]);
        }
    }
    Ok(bytes)
}

// DIB를 외부 파일 코덱에 전달하기 위해 검증한 BMP 헤더를 앞에 붙입니다.
fn as_bitmap_file(dib: Vec<u8>) -> HostResult<Vec<u8>> {
    if dib.len() < 40 {
        return Err("클립보드 비트맵 헤더가 잘렸습니다.".into());
    }
    let header = read_i32(&dib, 0);
    let width = read_i32(&dib, 4);
    let height = read_i32(&dib, 8);
    size(u32::try_from(width).unwrap_or(0), height.unsigned_abs())?;
    let bits = u16::from_le_bytes([dib[14], dib[15]]);
    let compression = read_i32(&dib, 16);
    let colors = read_i32(&dib, 32);
    if !matches!(header, 40 | 52 | 56 | 108 | 124)
        || !matches!(bits, 1 | 4 | 8 | 16 | 24 | 32)
        || !(0..=256).contains(&colors)
    {
        return Err("지원하지 않는 클립보드 비트맵 형식입니다.".into());
    }
    let palette = if colors != 0 {
        colors
    } else if bits <= 8 {
        1 << bits
    } else {
        0
    };
    let masks = if header == 40 {
        match compression {
            3 => 12,
            6 => 16,
            _ => 0,
        }
    } else {
        0
    };
    let offset = header + palette * 4 + masks;
    if offset as usize >= dib.len() {
        return Err("클립보드 비트맵 픽셀을 찾을 수 없습니다.".into());
    }
    let mut bytes = zeroes(14 + dib.len())?;
    bytes[..2].copy_from_slice(b"BM");
    let length = bytes.len() as i32;
    write_i32(&mut bytes, 2, length);
    write_i32(&mut bytes, 10, 14 + offset);
    bytes[14..].copy_from_slice(&dib);
    Ok(bytes)
}

#[repr(C)]
#[derive(Default)]
struct DibInfo {
    header_size: u32,
    width: i32,
    height: i32,
    planes: u16,
    bits: u16,
    compression: u32,
    image_size: u32,
    x_ppm: i32,
    y_ppm: i32,
    colors: u32,
    important: u32,
    first_color: u32,
}

struct CursorDib {
    dc: isize,
    bmp: isize,
    previous: isize,
    bytes: *mut u8,
}

impl CursorDib {
    // 화면 대신 독립 GDI DIB에 커서 스티커의 픽셀만 준비합니다.
    fn new(width: u32) -> HostResult<Self> {
        let mut state = Self {
            dc: unsafe { CreateCompatibleDC(0) },
            bmp: 0,
            previous: 0,
            bytes: null_mut(),
        };
        if state.dc == 0 {
            return Err(os_error("커서 메모리 장치"));
        }
        let info = DibInfo {
            header_size: 40,
            width: width as i32,
            height: -(width as i32),
            planes: 1,
            bits: 32,
            image_size: size(width, width)? as u32,
            ..Default::default()
        };
        state.bmp = unsafe { CreateDIBSection(state.dc, &info, 0, &mut state.bytes, 0, 0) };
        if state.bmp == 0 || state.bytes.is_null() {
            return Err(os_error("커서 스티커 DIB"));
        }
        state.previous = unsafe { SelectObject(state.dc, state.bmp) };
        if state.previous <= 0 {
            return Err(os_error("커서 스티커 비트맵 선택"));
        }
        Ok(state)
    }

    // 기존의 흑백 배경 커서 합성 방식으로 단색 커서 마스크를 복구합니다.
    fn render(&self, cursor: isize, width: u32, shade: u8) -> HostResult<Vec<u8>> {
        let length = size(width, width)?;
        unsafe {
            self.bytes.write_bytes(shade, length);
            if DrawIconEx(self.dc, 0, 0, cursor, width as i32, width as i32, 0, 0, 3) == 0 {
                return Err(os_error("커서 스티커 그리기"));
            }
            Ok(std::slice::from_raw_parts(self.bytes, length).to_vec())
        }
    }
}

impl Drop for CursorDib {
    // 순서에 맞게 선택 객체를 복원한 뒤 메모리 비트맵과 장치를 해제합니다.
    fn drop(&mut self) {
        unsafe {
            if self.previous > 0 {
                SelectObject(self.dc, self.previous);
            }
            if self.bmp != 0 {
                DeleteObject(self.bmp);
            }
            if self.dc != 0 {
                DeleteDC(self.dc);
            }
        }
    }
}

// 실제 Windows 커서 핸들을 읽어 색과 원래 마스크 알파를 복원합니다.
pub(super) fn cursor_bitmap(kind: &str, width: u32) -> HostResult<Bitmap> {
    let id = match kind {
        "손 모양" => 32649,
        "텍스트 커서" => 32513,
        _ => 32512,
    };
    let cursor = unsafe { LoadCursorW(0, id) };
    if cursor == 0 {
        return Err(os_error("Windows 커서 종류 읽기"));
    }
    let dib = CursorDib::new(width)?;
    let mut black = dib.render(cursor, width, 0)?;
    let white = dib.render(cursor, width, 255)?;
    for (dark, light) in black.chunks_exact_mut(4).zip(white.chunks_exact(4)) {
        let alpha = 255
            - (0..3)
                .map(|i| light[i].saturating_sub(dark[i]))
                .max()
                .unwrap_or(0);
        for channel in &mut dark[..3] {
            *channel = (*channel).min(alpha);
        }
        dark[3] = alpha;
    }
    Bitmap::new(width, width, black)
}

// Windows 전송 구조의 리틀엔디언 정수를 기록합니다.
fn write_i32(bytes: &mut [u8], offset: usize, value: i32) {
    bytes[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
}

// 길이가 검증된 Windows 헤더의 정수를 읽습니다.
fn read_i32(bytes: &[u8], offset: usize) -> i32 {
    i32::from_le_bytes(bytes[offset..offset + 4].try_into().unwrap())
}

// Windows 시스템 오류와 요청한 한국어 작업 이름을 함께 반환합니다.
fn os_error(action: &str) -> String {
    format!(
        "{action} 중 오류가 발생했습니다. {}",
        io::Error::last_os_error()
    )
}
