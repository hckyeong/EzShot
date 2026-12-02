use super::io_error;
use crate::{Cancel, check_cancel};
use std::io::Write;

struct Bits<'a, W: Write> {
    output: &'a mut W,
    pending: u32,
    count: u32,
    block: [u8; 255],
    used: usize,
}
impl<W: Write> Bits<'_, W> {
    // GIF의 최하위 비트 우선 코드를 최대 255바이트 데이터 블록으로 기록합니다.
    fn code(&mut self, value: u16, width: u32) -> Result<(), i32> {
        self.pending |= u32::from(value) << self.count;
        self.count += width;
        while self.count >= 8 {
            self.block[self.used] = self.pending as u8;
            self.used += 1;
            self.pending >>= 8;
            self.count -= 8;
            if self.used == 255 {
                self.flush()?;
            }
        }
        Ok(())
    }
    // 완성한 하위 블록을 쓰고 작은 고정 버퍼를 재사용합니다.
    fn flush(&mut self) -> Result<(), i32> {
        if self.used > 0 {
            self.output
                .write_all(&[self.used as u8])
                .map_err(io_error)?;
            self.output
                .write_all(&self.block[..self.used])
                .map_err(io_error)?;
            self.used = 0;
        }
        Ok(())
    }
    // 남은 비트를 채우고 이미지 데이터 종료 블록을 기록합니다.
    fn finish(mut self) -> Result<(), i32> {
        if self.count > 0 {
            self.block[self.used] = self.pending as u8;
            self.used += 1;
        }
        self.flush()?;
        self.output.write_all(&[0]).map_err(io_error)
    }
}
// 12비트 사전을 재사용하여 선택 사각형만 GIF LZW로 압축합니다.
pub(super) fn write<W: Write>(
    output: &mut W,
    pixels: &[u8],
    stride: usize,
    rect: [usize; 4],
    min: u32,
    cancel: Cancel,
    context: usize,
) -> Result<(), i32> {
    let [left, top, width, height] = rect;
    output.write_all(&[min as u8]).map_err(io_error)?;
    let clear = 1u16 << min;
    let mut next = clear + 2;
    let mut bits = min + 1;
    let mut keys = [u32::MAX; 8192];
    let mut codes = [0u16; 8192];
    let mut stream = Bits {
        output,
        pending: 0,
        count: 0,
        block: [0; 255],
        used: 0,
    };
    stream.code(clear, bits)?;
    let mut prefix = None;
    for y in top..top + height {
        check_cancel(cancel, context)?;
        for &value in &pixels[y * stride + left..y * stride + left + width] {
            let Some(previous) = prefix else {
                prefix = Some(u16::from(value));
                continue;
            };
            let key = (u32::from(previous) << 8) | u32::from(value);
            let mut slot = (key.wrapping_mul(2654435761) >> 19) as usize;
            while keys[slot] != u32::MAX && keys[slot] != key {
                slot = (slot + 1) & 8191;
            }
            if keys[slot] == key {
                prefix = Some(codes[slot]);
                continue;
            }
            stream.code(previous, bits)?;
            if next >= (1 << bits) && bits < 12 {
                bits += 1;
            }
            if next < 4096 {
                keys[slot] = key;
                codes[slot] = next;
                next += 1;
            } else {
                stream.code(clear, bits)?;
                keys.fill(u32::MAX);
                next = clear + 2;
                bits = min + 1;
            }
            prefix = Some(u16::from(value));
        }
    }
    if let Some(value) = prefix {
        stream.code(value, bits)?;
        if next >= (1 << bits) && bits < 12 {
            bits += 1;
        }
    }
    stream.code(clear + 1, bits)?;
    stream.finish()
}
