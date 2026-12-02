pub mod ffi;
mod lzw;
mod palette;
use crate::{ALLOCATION, Cancel, INVALID, check_cancel};
use std::{
    fs::{File, OpenOptions},
    io::{BufWriter, Write},
    sync::Mutex,
};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Settings {
    pub width: u32,
    pub height: u32,
    pub numerator: u32,
    pub denominator: u32,
    pub colors: u32,
    pub reserve_transparent: u32,
    pub frames: u64,
}
pub struct Writer {
    settings: Settings,
    state: Mutex<State>,
}
struct State {
    histogram: Option<palette::Histogram>,
    palette: Option<palette::Palette>,
    file: Option<BufWriter<File>>,
    scanned: u64,
    written: u64,
    previous: Vec<u8>,
    current: Vec<u8>,
    failed: bool,
}

// 운영체제 파일 오류의 원래 코드를 관리 계층까지 전달합니다.
fn io_error(error: std::io::Error) -> i32 {
    (0x80070000u32 | (error.raw_os_error().unwrap_or(31) as u32 & 0xffff)) as i32
}
impl Settings {
    // GIF 화면 크기·색상 수·프레임률과 집계 정수의 최대 범위를 확인합니다.
    fn validate(self) -> Result<usize, i32> {
        if self.width == 0
            || self.height == 0
            || self.width > 8192
            || self.height > 8192
            || self.numerator == 0
            || self.denominator == 0
            || u64::from(self.numerator) < u64::from(self.denominator)
            || u64::from(self.numerator) > u64::from(self.denominator) * 240
            || !(2..=256).contains(&self.colors)
            || self.reserve_transparent > 1
            || self.frames == 0
            || self.frames > u64::from(u32::MAX)
        {
            return Err(INVALID);
        }
        u64::from(self.width)
            .checked_mul(u64::from(self.height))
            .and_then(|n| n.checked_mul(self.frames))
            .and_then(|n| n.checked_mul(255))
            .ok_or(INVALID)?;
        Ok(self.width as usize * self.height as usize * 4)
    }
    // 누적 반올림 오차 없이 GIF의 1/100초 시간축으로 변환합니다.
    fn clock(self, frame: u64) -> u64 {
        ((u128::from(frame) * 100 * u128::from(self.denominator) + u128::from(self.numerator) / 2)
            / u128::from(self.numerator)) as u64
    }
}
impl Writer {
    // 출력 파일은 아직 열지 않고 전역 색상 집계 상태를 준비합니다.
    pub(crate) fn new(settings: Settings) -> Result<Self, i32> {
        settings.validate()?;
        Ok(Self {
            settings,
            state: Mutex::new(State {
                histogram: Some(palette::Histogram::new()?),
                palette: None,
                file: None,
                scanned: 0,
                written: 0,
                previous: Vec::new(),
                current: Vec::new(),
                failed: false,
            }),
        })
    }
    // 첫 통과에서 모든 프레임의 색을 집계하며 중단된 상태의 재사용을 막습니다.
    pub(crate) fn analyze(&self, pixels: &[u8], cancel: Cancel, context: usize) -> Result<(), i32> {
        let mut s = self.state.lock().map_err(|_| crate::PANIC)?;
        if s.failed || s.scanned >= self.settings.frames || s.histogram.is_none() {
            return Err(INVALID);
        }
        let result = s.histogram.as_mut().unwrap().add(pixels, cancel, context);
        if result.is_err() {
            s.failed = true;
        } else {
            s.scanned += 1;
        }
        result
    }
    // 집계가 끝난 뒤 공통 팔레트·무한 반복 헤더와 두 색인 프레임만 준비합니다.
    pub(crate) fn begin(&self, path: &str, cancel: Cancel, context: usize) -> Result<(), i32> {
        let mut s = self.state.lock().map_err(|_| crate::PANIC)?;
        if s.failed || s.scanned != self.settings.frames || s.histogram.is_none() {
            return Err(INVALID);
        }
        s.failed = true;
        let palette = s.histogram.take().unwrap().build(
            (self.settings.colors - self.settings.reserve_transparent) as usize,
            cancel,
            context,
        )?;
        check_cancel(cancel, context)?;
        let area = self.settings.validate()? / 4;
        s.previous.try_reserve_exact(area).map_err(|_| ALLOCATION)?;
        s.previous.resize(area, 0);
        s.current.try_reserve_exact(area).map_err(|_| ALLOCATION)?;
        s.current.resize(area, 0);
        let mut file = BufWriter::new(
            OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(path)
                .map_err(io_error)?,
        );
        let bits = ((palette.colors.len() + self.settings.reserve_transparent as usize)
            .max(2)
            .next_power_of_two()
            .ilog2())
        .max(1);
        file.write_all(b"GIF89a").map_err(io_error)?;
        file.write_all(&(self.settings.width as u16).to_le_bytes())
            .map_err(io_error)?;
        file.write_all(&(self.settings.height as u16).to_le_bytes())
            .map_err(io_error)?;
        file.write_all(&[0xf0 | (bits - 1) as u8, 0, 0])
            .map_err(io_error)?;
        for i in 0..1usize << bits {
            file.write_all(palette.colors.get(i).unwrap_or(&[0, 0, 0]))
                .map_err(io_error)?;
        }
        file.write_all(b"\x21\xff\x0bNETSCAPE2.0\x03\x01\x00\x00\x00")
            .map_err(io_error)?;
        s.file = Some(file);
        s.palette = Some(palette);
        s.failed = false;
        Ok(())
    }
    // 두 번째 통과에서 변경된 사각 영역만 기록하고 지난 색인 프레임을 재사용합니다.
    pub(crate) fn write(&self, pixels: &[u8], cancel: Cancel, context: usize) -> Result<(), i32> {
        let mut s = self.state.lock().map_err(|_| crate::PANIC)?;
        if s.failed || s.file.is_none() || s.written >= self.settings.frames {
            return Err(INVALID);
        }
        s.failed = true;
        let State {
            palette,
            current,
            previous,
            file,
            written,
            ..
        } = &mut *s;
        let palette = palette.as_ref().unwrap();
        palette.map(pixels, current, cancel, context)?;
        let (w, h) = (self.settings.width as usize, self.settings.height as usize);
        let mut rect = [0, 0, w, h];
        if *written > 0 {
            let (mut left, mut top, mut right, mut bottom) = (w, h, 0, 0);
            for y in 0..h {
                check_cancel(cancel, context)?;
                for x in 0..w {
                    let i = y * w + x;
                    if current[i] != previous[i] {
                        left = left.min(x);
                        top = top.min(y);
                        right = right.max(x + 1);
                        bottom = bottom.max(y + 1);
                    }
                }
            }
            rect = if right == 0 {
                [0, 0, 1, 1]
            } else {
                [left, top, right - left, bottom - top]
            };
        }
        let file = file.as_mut().unwrap();
        let delay = (self.settings.clock(*written + 1) - self.settings.clock(*written)) as u16;
        file.write_all(&[
            0x21,
            0xf9,
            4,
            4,
            delay as u8,
            (delay >> 8) as u8,
            0,
            0,
            0x2c,
        ])
        .map_err(io_error)?;
        for value in rect {
            file.write_all(&(value as u16).to_le_bytes())
                .map_err(io_error)?;
        }
        file.write_all(&[0]).map_err(io_error)?;
        let bits = ((palette.colors.len() + self.settings.reserve_transparent as usize)
            .max(2)
            .next_power_of_two()
            .ilog2())
        .max(2);
        lzw::write(file, current, w, rect, bits, cancel, context)?;
        std::mem::swap(current, previous);
        *written += 1;
        s.failed = false;
        Ok(())
    }
    // 정확한 프레임 수를 확인하고 종료 바이트·디스크 반영·파일 닫기를 완료합니다.
    pub(crate) fn finish(&self, cancel: Cancel, context: usize) -> Result<(), i32> {
        let mut s = self.state.lock().map_err(|_| crate::PANIC)?;
        if s.failed || s.written != self.settings.frames || s.file.is_none() {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        s.failed = true;
        let mut file = s.file.take().unwrap();
        file.write_all(&[0x3b]).map_err(io_error)?;
        file.flush().map_err(io_error)?;
        file.get_ref().sync_all().map_err(io_error)?;
        drop(file);
        s.palette = None;
        s.previous.clear();
        s.current.clear();
        Ok(())
    }
}
