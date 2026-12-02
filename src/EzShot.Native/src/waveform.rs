use crate::{ALLOCATION, Cancel, INVALID, boundary, check_cancel};
use std::sync::Mutex;

const MAX_INPUT: usize = 65_536;
const BATCH: usize = 256;
pub(crate) type Emit = Option<extern "C" fn(usize, *const Record, usize) -> i32>;

#[derive(Clone, Copy, Default, Debug, PartialEq)]
#[repr(C)]
pub struct Statistics {
    pub(crate) minimum: f32,
    pub(crate) maximum: f32,
    pub(crate) square_sum: f64,
    pub(crate) count: i64,
}
impl Statistics {
    // 채널 순서와 배정밀도 덧셈 순서를 유지하여 기존 파형 에너지를 보존합니다.
    pub(crate) fn add(&mut self, sample: f32) -> Result<(), i32> {
        let sample = if sample.is_finite() {
            sample.clamp(-1.0, 1.0)
        } else {
            0.0
        };
        if sample < self.minimum
            || (sample == 0.0 && self.minimum == 0.0 && sample.is_sign_negative())
        {
            self.minimum = sample;
        }
        if sample > self.maximum
            || (sample == 0.0 && self.maximum == 0.0 && sample.is_sign_positive())
        {
            self.maximum = sample;
        }
        self.square_sum += f64::from(sample) * f64::from(sample);
        self.count = self.count.checked_add(1).ok_or(INVALID)?;
        Ok(())
    }
}

#[derive(Clone, Copy, Default, Debug, PartialEq)]
#[repr(C)]
pub struct Record {
    pub(crate) index: i64,
    pub(crate) value: Statistics,
}

pub(crate) struct Delivery {
    records: [Record; BATCH],
    count: usize,
    emit: Emit,
    cancel: Cancel,
    context: usize,
}
impl Delivery {
    // 여러 디코딩 경로가 같은 고정 크기 완료 구간 버퍼를 사용합니다.
    pub(crate) fn new(emit: Emit, cancel: Cancel, context: usize) -> Self {
        Self {
            records: [Record::default(); BATCH],
            count: 0,
            emit,
            cancel,
            context,
        }
    }
    // 완료된 구간만 고정 크기 묶음으로 모아 호출 경계 왕복을 줄입니다.
    fn add(&mut self, record: Record) -> Result<(), i32> {
        self.records[self.count] = record;
        self.count += 1;
        if self.count == BATCH {
            self.flush()?;
        }
        Ok(())
    }

    // 관리 콜백은 동기 호출 중에만 버퍼를 빌리며 오류는 상태 코드로 돌려줍니다.
    fn flush(&mut self) -> Result<(), i32> {
        check_cancel(self.cancel, self.context)?;
        if self.count != 0 {
            let status = self.emit.ok_or(INVALID)?(self.context, self.records.as_ptr(), self.count);
            if status != 0 {
                return Err(status);
            }
            self.count = 0;
        }
        Ok(())
    }
}

pub(crate) struct Accumulator {
    channels: usize,
    denominator: f64,
    detailed: bool,
    peaks: [f32; 1024],
    partial: [u8; 256],
    partial_len: usize,
    frame: i64,
    current: i64,
    value: Statistics,
    ended: bool,
}
impl Accumulator {
    // 요약은 예상 표본 수를, 상세는 한 구간의 표본 수를 동일한 실수 계산 순서로 받습니다.
    pub(crate) fn new(channels: u32, denominator: f64, detailed: u32) -> Result<Self, i32> {
        if !(1..=64).contains(&channels)
            || !denominator.is_finite()
            || denominator <= 0.0
            || detailed > 1
            || (detailed == 0 && channels != 1)
        {
            return Err(INVALID);
        }
        Ok(Self {
            channels: channels as usize,
            denominator,
            detailed: detailed == 1,
            peaks: [0.0; 1024],
            partial: [0; 256],
            partial_len: 0,
            frame: 0,
            current: 0,
            value: Statistics::default(),
            ended: false,
        })
    }

    // 바이트 조각의 경계에 잘린 한 프레임만 보관하고 나머지는 입력을 직접 읽습니다.
    pub(crate) fn push(&mut self, mut bytes: &[u8], delivery: &mut Delivery) -> Result<(), i32> {
        let frame_bytes = self.channels * 4;
        if self.partial_len != 0 {
            let take = bytes.len().min(frame_bytes - self.partial_len);
            self.partial[self.partial_len..self.partial_len + take].copy_from_slice(&bytes[..take]);
            self.partial_len += take;
            bytes = &bytes[take..];
            if self.partial_len == frame_bytes {
                let copied = self.partial;
                self.consume(&copied[..frame_bytes], delivery)?;
                self.partial_len = 0;
            }
        }
        for (index, frame) in bytes.chunks_exact(frame_bytes).enumerate() {
            if index.is_multiple_of(1024) {
                check_cancel(delivery.cancel, delivery.context)?;
            }
            self.consume(frame, delivery)?;
        }
        let tail = bytes.chunks_exact(frame_bytes).remainder();
        if !tail.is_empty() {
            self.partial[..tail.len()].copy_from_slice(tail);
            self.partial_len = tail.len();
        }
        delivery.flush()
    }

    // 역상 채널을 섞지 않고 시간 구간별 최솟값·최댓값·제곱합을 누적합니다.
    fn consume(&mut self, bytes: &[u8], delivery: &mut Delivery) -> Result<(), i32> {
        if self.detailed {
            let index = (self.frame as f64 / self.denominator).floor();
            if index >= i64::MAX as f64 {
                return Err(INVALID);
            }
            let index = index as i64;
            if index != self.current {
                delivery.add(Record {
                    index: self.current,
                    value: self.value,
                })?;
                self.current = index;
                self.value = Statistics::default();
            }
            for channel in bytes.as_chunks::<4>().0 {
                self.value.add(f32::from_le_bytes(*channel))?;
            }
        } else {
            let sample = f32::from_le_bytes(bytes.try_into().map_err(|_| INVALID)?);
            let index = (self.frame as f64 / self.denominator * 1024.0).min(1023.0) as usize;
            if sample.is_finite() {
                self.peaks[index] = self.peaks[index].max(sample.abs().min(1.0));
            }
        }
        self.frame = self.frame.checked_add(1).ok_or(INVALID)?;
        Ok(())
    }

    // 불완전한 마지막 표본을 거절하고 남은 상세 구간 또는 요약 배열을 공개합니다.
    pub(crate) fn finish(&mut self, delivery: &mut Delivery) -> Result<(), i32> {
        if self.partial_len != 0 {
            return Err(INVALID);
        }
        if self.detailed {
            if self.value.count != 0 {
                delivery.add(Record {
                    index: self.current,
                    value: self.value,
                })?;
            }
        } else {
            for (index, &peak) in self.peaks.iter().enumerate() {
                delivery.add(Record {
                    index: index as i64,
                    value: Statistics {
                        maximum: peak,
                        ..Statistics::default()
                    },
                })?;
            }
        }
        delivery.flush()
    }
}

pub struct Waveform(Mutex<Accumulator>);

// 길이와 모드를 검증한 뒤 고정 크기 파형 상태를 생성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_create(
    channels: u32,
    denominator: f64,
    detailed: u32,
    output: *mut *mut Waveform,
) -> i32 {
    boundary(|| {
        if output.is_null() || !(output as usize).is_multiple_of(align_of::<*mut Waveform>()) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let state = Accumulator::new(channels, denominator, detailed)?;
        let pointer =
            unsafe { std::alloc::alloc(std::alloc::Layout::new::<Waveform>()) } as *mut Waveform;
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(Waveform(Mutex::new(state)));
            *output = pointer;
        }
        Ok(())
    })
}

// SafeHandle의 마지막 참조가 반환될 때 파형 상태를 한 번 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_destroy(handle: *mut Waveform) -> i32 {
    boundary(|| {
        if !handle.is_null() {
            unsafe {
                drop(Box::from_raw(handle));
            }
        }
        Ok(())
    })
}

// 고정 크기 입력을 처리하고 취소·콜백 오류 후에는 부분 상태의 재사용을 차단합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_wave_push(
    handle: *mut Waveform,
    input: *const u8,
    length: usize,
    finish: u32,
    emit: Emit,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if handle.is_null()
            || !(handle as usize).is_multiple_of(align_of::<Waveform>())
            || length > MAX_INPUT
            || (length != 0 && input.is_null())
            || finish > 1
            || emit.is_none()
        {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.try_lock().map_err(|_| INVALID)?;
        if state.ended {
            return Err(INVALID);
        }
        let bytes = if length == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(input, length) }
        };
        let mut delivery = Delivery::new(emit, cancel, context);
        let result = (|| {
            check_cancel(cancel, context)?;
            state.push(bytes, &mut delivery)?;
            if finish == 1 {
                state.finish(&mut delivery)?;
            }
            Ok(())
        })();
        if result.is_err() || finish == 1 {
            state.ended = true;
        }
        result
    })
}

#[cfg(test)]
mod tests;
