use super::dot;
use crate::{ALLOCATION, Cancel, INVALID, check_cancel};

pub(crate) struct Resampler {
    input_rate: u32,
    output_rate: u32,
    channels: usize,
    taps: usize,
    phases: usize,
    filter: Vec<f32>,
    edge: Vec<f32>,
    vector: bool,
    buffer: Vec<f32>,
    head: usize,
    origin: u64,
    received: u64,
    delivered: u64,
    source_frame: u64,
    fraction: u32,
    denominator: u32,
    step: u32,
    step_remainder: u32,
    ended: bool,
    failed: bool,
}

#[repr(C)]
#[derive(Default, Debug)]
pub(crate) struct Progress {
    pub consumed: usize,
    pub produced: usize,
    pub finished: u32,
    pub reserved: u32,
}

impl Resampler {
    // 파형 입력의 최대 768kHz까지 유리수 위상 시계와 정규화한 Kaiser 창 sinc 필터를 준비합니다.
    pub(crate) fn new(input_rate: u32, output_rate: u32, channels: u32) -> Result<Self, i32> {
        if !(1000..=768000).contains(&input_rate)
            || !(1000..=384000).contains(&output_rate)
            || !(1..=32).contains(&channels)
        {
            return Err(INVALID);
        }
        let factor = (f64::from(output_rate) * 0.97 / f64::from(input_rate)).min(1.0);
        let taps = if input_rate == output_rate {
            1
        } else {
            ((32.0 / factor).ceil() as usize).next_multiple_of(2)
        };
        let divisor = gcd(input_rate, output_rate);
        let denominator = output_rate / divisor;
        let phases = denominator.min(1024) as usize;
        let count = taps
            .checked_mul(phases + 1)
            .filter(|&n| n <= 16 * 1024 * 1024)
            .ok_or(INVALID)?;
        let mut filter = Vec::new();
        filter.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        let centre = (taps - 1) / 2;
        let mut normalization = 0.0;
        for phase in 0..=phases {
            for index in 0..taps {
                let distance = index as f64 - centre as f64 - phase as f64 / phases as f64;
                let argument = std::f64::consts::PI * factor * distance;
                let sinc = if argument == 0.0 {
                    1.0
                } else if factor == 1.0 && phase % phases == 0 {
                    0.0
                } else {
                    argument.sin() / argument
                };
                let width = 2.0 * distance / taps as f64;
                let value = sinc * bessel(9.0 * (1.0 - width * width).max(0.0).sqrt());
                if phase == 0 {
                    normalization += value;
                }
                filter.push(value as f32);
            }
        }
        for coefficient in &mut filter {
            *coefficient = (f64::from(*coefficient) / normalization) as f32;
        }
        let mut buffer = Vec::new();
        buffer
            .try_reserve_exact((taps * 2 + 4096) * channels as usize)
            .map_err(|_| ALLOCATION)?;
        let mut edge = Vec::new();
        edge.try_reserve_exact(taps * channels as usize)
            .map_err(|_| ALLOCATION)?;
        edge.resize(taps * channels as usize, 0.0);
        Ok(Self {
            input_rate,
            output_rate,
            channels: channels as usize,
            taps,
            phases,
            filter,
            edge,
            vector: dot::available(),
            buffer,
            head: 0,
            origin: 0,
            received: 0,
            delivered: 0,
            source_frame: 0,
            fraction: 0,
            denominator,
            step: (input_rate / divisor) / denominator,
            step_remainder: (input_rate / divisor) % denominator,
            ended: false,
            failed: false,
        })
    }

    // 작은 블록을 순차 처리하고 실패한 세션은 명시적 초기화까지 재사용하지 않습니다.
    pub(crate) fn process(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        check_cancel(cancel, context)?;
        if self.failed
            || !input.len().is_multiple_of(self.channels)
            || !output.len().is_multiple_of(self.channels)
            || output.is_empty()
            || input.iter().any(|sample| !sample.is_finite())
            || (self.ended && !input.is_empty())
        {
            return Err(INVALID);
        }
        let result = self.process_inner(input, output, finish, cancel, context);
        if result.is_err() {
            self.failed = true;
        }
        result
    }

    // 준비된 출력과 제한된 입력 수용을 교대로 수행해 전체 음원을 저장하지 않습니다.
    fn process_inner(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        let frames = input.len() / self.channels;
        let capacity = output.len() / self.channels;
        let mut progress = Progress::default();
        if self.input_rate == self.output_rate {
            let count = frames.min(capacity);
            let values = count * self.channels;
            output[..values].copy_from_slice(&input[..values]);
            self.received = self.received.checked_add(count as u64).ok_or(INVALID)?;
            self.delivered = self.received;
            self.ended |= finish && count == frames;
            return Ok(Progress {
                consumed: count,
                produced: count,
                finished: u32::from(self.ended),
                reserved: 0,
            });
        }
        loop {
            check_cancel(cancel, context)?;
            let buffered = (self.buffer.len() - self.head) / self.channels;
            let take = (frames - progress.consumed).min(self.taps * 2 + 4096 - buffered);
            if take > 0 {
                if self.head > 0 {
                    self.buffer.copy_within(self.head.., 0);
                    self.buffer.truncate(self.buffer.len() - self.head);
                    self.head = 0;
                }
                let begin = progress.consumed * self.channels;
                self.buffer
                    .extend_from_slice(&input[begin..begin + take * self.channels]);
                self.received = self.received.checked_add(take as u64).ok_or(INVALID)?;
                progress.consumed += take;
            }
            self.ended |= finish && progress.consumed == frames;
            let target = self.output_end();
            while progress.produced < capacity {
                if progress.produced.is_multiple_of(256) {
                    check_cancel(cancel, context)?;
                }
                let centre = i128::from(self.source_frame);
                let left = centre - ((self.taps - 1) / 2) as i128;
                if self.delivered == 0 && !self.ended && self.received <= self.taps as u64 {
                    break;
                }
                if (self.ended && u128::from(self.delivered) >= target)
                    || (!self.ended && (left + self.taps as i128 > i128::from(self.received)))
                {
                    break;
                }
                let (phase, blend) = if self.denominator as usize == self.phases {
                    (self.fraction as usize, 0.0)
                } else {
                    let fraction = u64::from(self.fraction) * self.phases as u64;
                    (
                        (fraction / u64::from(self.denominator)) as usize,
                        (fraction % u64::from(self.denominator)) as f64
                            / f64::from(self.denominator),
                    )
                };
                let source = if left >= i128::from(self.origin)
                    && left + self.taps as i128 <= i128::from(self.received)
                {
                    let at = self.head + (left as u64 - self.origin) as usize * self.channels;
                    self.buffer
                        .get(at..at + self.taps * self.channels)
                        .ok_or(INVALID)?
                } else {
                    for tap in 0..self.taps {
                        let sample = reflect(left + tap as i128, self.received)?;
                        let frame =
                            usize::try_from(sample.checked_sub(self.origin).ok_or(INVALID)?)
                                .map_err(|_| INVALID)?;
                        let at = self.head + frame * self.channels;
                        self.edge[tap * self.channels..(tap + 1) * self.channels].copy_from_slice(
                            self.buffer.get(at..at + self.channels).ok_or(INVALID)?,
                        );
                    }
                    &self.edge
                };
                let begin = progress.produced * self.channels;
                dot::apply(
                    source,
                    &self.filter[phase * self.taps..(phase + 1) * self.taps],
                    &self.filter[(phase + 1) * self.taps..(phase + 2) * self.taps],
                    blend,
                    &mut output[begin..begin + self.channels],
                    self.vector,
                );
                for sample in &output[begin..begin + self.channels] {
                    if !sample.is_finite() {
                        return Err(INVALID);
                    }
                }
                self.delivered = self.delivered.checked_add(1).ok_or(INVALID)?;
                self.fraction += self.step_remainder;
                let carry = u32::from(self.fraction >= self.denominator);
                if carry != 0 {
                    self.fraction -= self.denominator;
                }
                self.source_frame = self
                    .source_frame
                    .checked_add(u64::from(self.step + carry))
                    .ok_or(INVALID)?;
                progress.produced += 1;
            }
            let next = u128::from(self.source_frame);
            let discard_to = next
                .saturating_sub(((self.taps - 1) / 2) as u128)
                .min(u128::from(self.received)) as u64;
            let discard =
                usize::try_from(discard_to.saturating_sub(self.origin)).map_err(|_| INVALID)?;
            self.head += discard * self.channels;
            self.origin += discard as u64;
            if self.ended && u128::from(self.delivered) == target {
                progress.finished = 1;
            }
            if progress.produced == capacity
                || progress.consumed == frames
                || progress.finished != 0
            {
                break;
            }
        }
        Ok(progress)
    }

    // 마지막 완전한 필터 창 뒤에 남은 표본의 반사량으로 실제 출력 가능한 끝을 계산합니다.
    fn output_end(&self) -> u128 {
        let count = u128::from(self.received);
        let left = ((self.taps - 1) / 2) as u128;
        let right = self.taps as u128 - left - 1;
        let remaining = if count > self.taps as u128 {
            let normal = ((count - right) * u128::from(self.output_rate))
                .div_ceil(u128::from(self.input_rate));
            let consumed = (normal * u128::from(self.input_rate) / u128::from(self.output_rate))
                .saturating_sub(left);
            count - consumed
        } else {
            count
        };
        let padded = count + remaining.min(self.taps as u128).div_ceil(2);
        if padded <= self.taps as u128 {
            return 0;
        }
        ((padded - right) * u128::from(self.output_rate)).div_ceil(u128::from(self.input_rate))
    }

    // 필터 계수는 유지하고 취소·탐색 후 시작 상태와 입력 버퍼를 비웁니다.
    pub(super) fn reset(&mut self) {
        self.buffer.clear();
        self.head = 0;
        self.origin = 0;
        self.received = 0;
        self.delivered = 0;
        self.source_frame = 0;
        self.fraction = 0;
        self.ended = false;
        self.failed = false;
    }

    // 메모리 회귀 검사에서 필터·반사 창·입력 버퍼의 실제 예약량을 합산합니다.
    #[cfg(test)]
    pub(super) fn allocated_bytes(&self) -> usize {
        (self.filter.capacity() + self.edge.capacity() + self.buffer.capacity()) * 4
    }
}

// 첫 표본과 마지막 표본의 반사 경계를 아주 짧은 입력에서도 유효 범위로 접습니다.
fn reflect(position: i128, length: u64) -> Result<u64, i32> {
    if length == 0 {
        return Err(INVALID);
    }
    let period = i128::from(length) * 2 - 1;
    let reflected = position.rem_euclid(period);
    Ok(if reflected >= i128::from(length) {
        (period - reflected) as u64
    } else {
        reflected as u64
    })
}

// 두 표본률의 공약수를 구해 반복되는 실제 위상 수를 제한합니다.
fn gcd(mut a: u32, mut b: u32) -> u32 {
    while b != 0 {
        let remainder = a % b;
        a = b;
        b = remainder;
    }
    a
}

// Kaiser 창에 필요한 수정 베셀 함수의 수렴 급수를 계산합니다.
fn bessel(value: f64) -> f64 {
    let square = value * value / 4.0;
    let mut sum = 1.0;
    let mut term = 1.0;
    for order in 1..64 {
        term *= square / f64::from(order * order);
        sum += term;
        if term < sum * 1e-16 {
            break;
        }
    }
    sum
}
