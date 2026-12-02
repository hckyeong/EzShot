use crate::{ALLOCATION, Cancel, INVALID, check_cancel};
use std::io::{Seek, SeekFrom, Write};

pub(crate) struct WaveWriter<W: Write + Seek> {
    writer: W,
    rate: u32,
    channels: u32,
    mask: u32,
    bits: u32,
    samples: u64,
    bytes: Vec<u8>,
    failed: bool,
    finished: bool,
}

// 파일 입출력 오류 번호를 Windows HRESULT로 보존합니다.
pub(crate) fn io_code(error: std::io::Error) -> i32 {
    (0x80070000u32 | (error.raw_os_error().unwrap_or(31) as u32 & 0xffff)) as i32
}

// 작은 파일은 RIFF, 4GiB 경계를 넘은 파일은 같은 헤더 공간의 RF64로 기록합니다.
fn header(rate: u32, channels: u32, mask: u32, bits: u32, samples: u64) -> Result<Vec<u8>, i32> {
    let length = if bits == 32 { 116u64 } else { 104u64 };
    let bytes = samples.checked_mul(u64::from(bits / 8)).ok_or(INVALID)?;
    let riff = bytes
        .checked_add(length - 8)
        .filter(|&n| n < i64::MAX as u64)
        .ok_or(INVALID)?;
    let rf64 = riff >= u64::from(u32::MAX);
    let mut result = Vec::new();
    result
        .try_reserve_exact(length as usize)
        .map_err(|_| ALLOCATION)?;
    result.extend_from_slice(if rf64 { b"RF64" } else { b"RIFF" });
    result.extend_from_slice(&(if rf64 { u32::MAX } else { riff as u32 }).to_le_bytes());
    result.extend_from_slice(b"WAVE");
    result.extend_from_slice(if rf64 { b"ds64" } else { b"JUNK" });
    result.extend_from_slice(&28u32.to_le_bytes());
    result.extend_from_slice(&(if rf64 { riff } else { 0 }).to_le_bytes());
    result.extend_from_slice(&(if rf64 { bytes } else { 0 }).to_le_bytes());
    result.extend_from_slice(
        &(if rf64 {
            samples / u64::from(channels)
        } else {
            0
        })
        .to_le_bytes(),
    );
    result.extend_from_slice(&0u32.to_le_bytes());
    result.extend_from_slice(b"fmt ");
    result.extend_from_slice(&40u32.to_le_bytes());
    result.extend_from_slice(&0xfffeu16.to_le_bytes());
    result.extend_from_slice(&(channels as u16).to_le_bytes());
    result.extend_from_slice(&rate.to_le_bytes());
    result.extend_from_slice(&(rate * channels * (bits / 8)).to_le_bytes());
    result.extend_from_slice(&((channels * bits / 8) as u16).to_le_bytes());
    result.extend_from_slice(&(bits as u16).to_le_bytes());
    result.extend_from_slice(&22u16.to_le_bytes());
    result.extend_from_slice(&(bits as u16).to_le_bytes());
    result.extend_from_slice(&mask.to_le_bytes());
    result.extend_from_slice(&(if bits == 32 { 3u32 } else { 1u32 }).to_le_bytes());
    result.extend_from_slice(&[0, 0, 0x10, 0, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71]);
    if bits == 32 {
        result.extend_from_slice(b"fact");
        result.extend_from_slice(&4u32.to_le_bytes());
        result.extend_from_slice(
            &((samples / u64::from(channels)).min(u64::from(u32::MAX)) as u32).to_le_bytes(),
        );
    }
    result.extend_from_slice(b"data");
    result.extend_from_slice(&(if rf64 { u32::MAX } else { bytes as u32 }).to_le_bytes());
    Ok(result)
}

impl<W: Write + Seek> WaveWriter<W> {
    // 파일 생성 전에도 형식 오류를 확인할 수 있도록 설정 검증을 분리합니다.
    pub(crate) fn validate(rate: u32, channels: u32, mask: u32, bits: u32) -> Result<(), i32> {
        if !(1000..=384000).contains(&rate)
            || !(1..=32).contains(&channels)
            || ![16, 32].contains(&bits)
            || (mask != 0 && mask.count_ones() != channels)
        {
            return Err(INVALID);
        }
        Ok(())
    }

    // 출력 형식을 검증한 뒤 완료 전에는 빈 데이터 길이를 가진 임시 헤더를 기록합니다.
    pub(crate) fn new(
        mut writer: W,
        rate: u32,
        channels: u32,
        mask: u32,
        bits: u32,
    ) -> Result<Self, i32> {
        Self::validate(rate, channels, mask, bits)?;
        let mut bytes = Vec::new();
        bytes.try_reserve_exact(65536).map_err(|_| ALLOCATION)?;
        writer
            .write_all(&header(rate, channels, mask, bits, 0)?)
            .map_err(io_code)?;
        Ok(Self {
            writer,
            rate,
            channels,
            mask,
            bits,
            samples: 0,
            bytes,
            failed: false,
            finished: false,
        })
    }

    // 64KiB 작업 버퍼로 실수 PCM 또는 최근접 짝수 반올림한 16비트 PCM을 기록합니다.
    pub(crate) fn write(
        &mut self,
        input: &[f32],
        cancel: Cancel,
        context: usize,
    ) -> Result<(), i32> {
        if self.failed
            || self.finished
            || !input.len().is_multiple_of(self.channels as usize)
            || input.iter().any(|x| !x.is_finite())
        {
            return Err(INVALID);
        }
        let count = self
            .samples
            .checked_add(input.len() as u64)
            .ok_or(INVALID)?;
        if count
            .checked_mul(u64::from(self.bits / 8))
            .and_then(|x| x.checked_add(116))
            .is_none_or(|x| x > i64::MAX as u64)
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let result = self.write_inner(input, cancel, context);
        if result.is_err() {
            self.failed = true;
        } else {
            self.samples = count;
        }
        result
    }

    // 취소·디스크 오류 이후 부분 결과가 정상 완료되는 것을 방지합니다.
    fn write_inner(&mut self, input: &[f32], cancel: Cancel, context: usize) -> Result<(), i32> {
        for chunk in input.chunks(65536 / (self.bits as usize / 8)) {
            check_cancel(cancel, context)?;
            self.bytes.clear();
            if self.bits == 32 {
                for value in chunk {
                    self.bytes.extend_from_slice(&value.to_le_bytes());
                }
            } else {
                for value in chunk {
                    let sample = (value.clamp(-1.0, 1.0) * 32768.0)
                        .round_ties_even()
                        .clamp(-32768.0, 32767.0) as i16;
                    self.bytes.extend_from_slice(&sample.to_le_bytes());
                }
            }
            self.writer.write_all(&self.bytes).map_err(io_code)?;
        }
        Ok(())
    }

    // 실제 표본 수와 RIFF/RF64 길이를 확정하고 출력 버퍼의 쓰기 오류까지 확인합니다.
    pub(crate) fn finish(&mut self, cancel: Cancel, context: usize) -> Result<u64, i32> {
        if self.failed {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        if !self.finished {
            let bytes = header(self.rate, self.channels, self.mask, self.bits, self.samples)?;
            self.failed = true;
            self.writer.seek(SeekFrom::Start(0)).map_err(io_code)?;
            self.writer.write_all(&bytes).map_err(io_code)?;
            self.writer.flush().map_err(io_code)?;
            self.failed = false;
            self.finished = true;
        }
        Ok(self.samples / u64::from(self.channels))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::{Cursor, Error, ErrorKind};
    use std::sync::atomic::{AtomicUsize, Ordering};

    // 첫 출력 블록을 기록한 다음 취소시켜 부분 파일 상태를 확인합니다.
    extern "C" fn cancel_third(context: usize) -> i32 {
        let calls = unsafe { &*(context as *const AtomicUsize) };
        i32::from(calls.fetch_add(1, Ordering::Relaxed) >= 2)
    }

    // 중간 취소 시 헤더를 확정하지 않고 출력 작업 버퍼의 예약량도 늘리지 않습니다.
    #[test]
    fn cancellation_keeps_file_unfinished() {
        let mut writer = WaveWriter::new(Cursor::new(Vec::new()), 48000, 2, 3, 16).unwrap();
        let reserved = writer.bytes.capacity();
        let count = AtomicUsize::new(0);
        assert_eq!(
            writer.write(
                &vec![0.5; 65536],
                Some(cancel_third),
                &count as *const _ as usize
            ),
            Err(crate::CANCELLED)
        );
        assert!(writer.finish(None, 0).is_err());
        assert!(writer.write(&[], None, 0).is_err());
        assert_eq!(writer.bytes.capacity(), reserved);
        let bytes = writer.writer.into_inner();
        assert_eq!(bytes.len(), 104 + 65536);
        assert_eq!(&bytes[100..104], &[0, 0, 0, 0]);
    }

    // 음량 포화·짝수 반올림·길이 확정·완료 후 쓰기 거절을 검증합니다.
    #[test]
    fn quantization_and_finish() {
        let mut writer = WaveWriter::new(Cursor::new(Vec::new()), 48000, 2, 3, 16).unwrap();
        writer
            .write(
                &[
                    -2.0,
                    -1.0,
                    0.5 / 32768.0,
                    1.5 / 32768.0,
                    2.5 / 32768.0,
                    -2.5 / 32768.0,
                    1.0,
                    2.0,
                ],
                None,
                0,
            )
            .unwrap();
        assert_eq!(writer.finish(None, 0).unwrap(), 4);
        assert_eq!(writer.finish(None, 0).unwrap(), 4);
        assert!(writer.write(&[], None, 0).is_err());
        let bytes = writer.writer.into_inner();
        assert_eq!(&bytes[..4], b"RIFF");
        assert_eq!(
            u32::from_le_bytes(bytes[4..8].try_into().unwrap()) as usize,
            bytes.len() - 8
        );
        let values: Vec<i16> = bytes[104..]
            .as_chunks::<2>()
            .0
            .iter()
            .map(|x| i16::from_le_bytes(*x))
            .collect();
        assert_eq!(values, [-32768, -32768, 0, 2, 2, -2, 32767, 32767]);
    }

    // 4GiB 경계와 큰 표본 수의 RF64 필드를 실제 파일 할당 없이 검증합니다.
    #[test]
    fn large_headers() {
        for bits in [16, 32] {
            for samples in [0, 17, (1u64 << 31) - 48, 1u64 << 31, 1u64 << 34] {
                let bytes = header(48000, 1, 4, bits, samples).unwrap();
                let data = samples * u64::from(bits / 8);
                let riff = data + bytes.len() as u64 - 8;
                if riff >= u64::from(u32::MAX) {
                    assert_eq!(&bytes[..4], b"RF64");
                    assert_eq!(&bytes[12..16], b"ds64");
                    assert_eq!(u64::from_le_bytes(bytes[20..28].try_into().unwrap()), riff);
                    assert_eq!(u64::from_le_bytes(bytes[28..36].try_into().unwrap()), data);
                    assert_eq!(
                        u64::from_le_bytes(bytes[36..44].try_into().unwrap()),
                        samples
                    );
                    assert_eq!(&bytes[bytes.len() - 4..], &u32::MAX.to_le_bytes());
                } else {
                    assert_eq!(&bytes[..4], b"RIFF");
                    assert_eq!(&bytes[12..16], b"JUNK");
                }
            }
        }
        assert!(header(48000, 1, 4, 32, u64::MAX).is_err());
    }

    // 실수 표본은 부호 있는 영점과 1을 넘는 믹싱 중간값까지 그대로 저장합니다.
    #[test]
    fn float_and_rejected_input() {
        let mut writer = WaveWriter::new(Cursor::new(Vec::new()), 44100, 1, 4, 32).unwrap();
        assert!(writer.write(&[f32::NAN], None, 0).is_err());
        let values = [-0.0f32, 0.125, -1.25, f32::MAX];
        writer.write(&values, None, 0).unwrap();
        writer.finish(None, 0).unwrap();
        let bytes = writer.writer.into_inner();
        for (expected, actual) in values.iter().zip(bytes[116..].as_chunks::<4>().0.iter()) {
            assert_eq!(expected.to_le_bytes(), *actual);
        }
    }

    struct Broken {
        bytes: Cursor<Vec<u8>>,
        remaining: usize,
        flush_fails: bool,
    }
    impl Write for Broken {
        // 제한된 쓰기 후 오류를 내어 실제 부분 파일 실패를 재현합니다.
        fn write(&mut self, data: &[u8]) -> std::io::Result<usize> {
            if self.remaining == 0 {
                return Err(Error::new(ErrorKind::WriteZero, "검사용 쓰기 실패"));
            }
            let count = data.len().min(self.remaining);
            self.remaining -= count;
            self.bytes.write(&data[..count])
        }
        // 최종 버퍼 배출 단계에서 디스크 오류가 나는 경우를 재현합니다.
        fn flush(&mut self) -> std::io::Result<()> {
            if self.flush_fails {
                Err(Error::other("검사용 배출 실패"))
            } else {
                Ok(())
            }
        }
    }
    impl Seek for Broken {
        // 검사 저장소에서 헤더 갱신을 위한 위치 이동을 제공합니다.
        fn seek(&mut self, position: SeekFrom) -> std::io::Result<u64> {
            self.bytes.seek(position)
        }
    }

    // 쓰기·최종 배출 실패가 발생한 파일은 이후 완료 처리하지 못하게 합니다.
    #[test]
    fn failed_files_cannot_finish() {
        let mut writer = WaveWriter::new(
            Broken {
                bytes: Cursor::new(Vec::new()),
                remaining: 106,
                flush_fails: false,
            },
            48000,
            2,
            3,
            16,
        )
        .unwrap();
        assert!(writer.write(&[1.0; 8], None, 0).is_err());
        assert!(writer.finish(None, 0).is_err());
        let mut writer = WaveWriter::new(
            Broken {
                bytes: Cursor::new(Vec::new()),
                remaining: 10000,
                flush_fails: true,
            },
            48000,
            2,
            3,
            16,
        )
        .unwrap();
        writer.write(&[0.0; 8], None, 0).unwrap();
        assert!(writer.finish(None, 0).is_err());
        assert!(writer.finish(None, 0).is_err());
    }
}
