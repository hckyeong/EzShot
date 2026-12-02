use super::{
    fft::{Complex, Fft},
    resample::Progress,
};
use crate::{ALLOCATION, Cancel, INVALID, check_cancel};

// 모든 작업 배열은 생성할 때 한 번만 예약하며 입력 길이에 비례해 늘리지 않습니다.
fn filled<T: Clone>(size: usize, value: T) -> Result<Vec<T>, i32> {
    let mut result = Vec::new();
    result.try_reserve_exact(size).map_err(|_| ALLOCATION)?;
    result.resize(size, value);
    Ok(result)
}

struct Stage {
    speed: f64,
    channels: usize,
    hop: usize,
    search: usize,
    ring: Vec<f32>,
    capacity: usize,
    received: u64,
    keep: u64,
    generated: u64,
    delivered: u64,
    ended: bool,
    tail: Vec<f32>,
    pending: Vec<f32>,
    pending_at: usize,
    pending_frames: usize,
    weights: Vec<f32>,
    fft: Fft,
    spectrum: Vec<Complex>,
    correlation: Vec<Complex>,
    energy: Vec<f64>,
}

impl Stage {
    // 고정 출력 간격과 제한된 입력 탐색 범위를 가진 한 단계 WSOLA를 준비합니다.
    fn new(rate: u32, channels: usize, speed: f64) -> Result<Self, i32> {
        let window = (rate as usize / 24).max(32).next_power_of_two();
        let hop = window / 2;
        let search = hop / 2;
        // 매 표본의 정수 나눗셈을 없애도록 고정 순환 용량을 2의 거듭제곱으로 둡니다.
        let capacity = (window * 4 + 4096).next_power_of_two();
        let count = (hop * 2 + search * 2).next_power_of_two();
        let mut weights = filled(hop, 0.0f32)?;
        for (i, value) in weights.iter_mut().enumerate() {
            *value = (0.5 - 0.5 * (std::f64::consts::PI * i as f64 / hop as f64).cos()) as f32;
        }
        Ok(Self {
            speed,
            channels,
            hop,
            search,
            capacity,
            ring: filled(capacity * channels, 0.0)?,
            received: 0,
            keep: 0,
            generated: 0,
            delivered: 0,
            ended: false,
            tail: filled(hop * channels, 0.0)?,
            pending: filled(hop * channels, 0.0)?,
            pending_at: 0,
            pending_frames: 0,
            weights,
            fft: Fft::new(count)?,
            spectrum: filled(count, Complex::default())?,
            correlation: filled(count, Complex::default())?,
            energy: filled(hop + search * 2 + 1, 0.0)?,
        })
    }

    // 전역 원본 위치를 고정 순환 버퍼에 매핑하고 파일 끝의 부족한 표본은 무음으로 둡니다.
    fn sample(&self, frame: u64, channel: usize) -> f32 {
        if frame >= self.received {
            return 0.0;
        }
        debug_assert!(frame >= self.keep);
        self.ring[(frame as usize & (self.capacity - 1)) * self.channels + channel]
    }

    // 두 채널을 복소수 실수부·허수부로 묶어 위상 상쇄 없이 공통 상관도를 계산합니다.
    fn best_start(&mut self, ideal: u64) -> u64 {
        let low = ideal.saturating_sub(self.search as u64);
        let high = ideal + self.search as u64;
        let length = (high - low) as usize + self.hop;
        self.spectrum.fill(Complex::default());
        self.correlation.fill(Complex::default());
        self.energy[0] = 0.0;
        for i in 0..length {
            let re = self.sample(low + i as u64, 0);
            let im = if self.channels == 2 {
                self.sample(low + i as u64, 1)
            } else {
                0.0
            };
            self.spectrum[i] = Complex { re, im };
            self.energy[i + 1] = self.energy[i] + f64::from(re).powi(2) + f64::from(im).powi(2);
        }
        let mut previous_energy = 0.0;
        for i in 0..self.hop {
            let re = self.tail[i * self.channels];
            let im = if self.channels == 2 {
                self.tail[i * 2 + 1]
            } else {
                0.0
            };
            self.correlation[i] = Complex { re, im };
            previous_energy += f64::from(re).powi(2) + f64::from(im).powi(2);
        }
        if previous_energy < 1e-20 {
            return ideal;
        }
        self.fft.transform(&mut self.spectrum, false);
        self.fft.transform(&mut self.correlation, false);
        for (a, b) in self.spectrum.iter_mut().zip(&self.correlation) {
            *a = Complex {
                re: a.re * b.re + a.im * b.im,
                im: a.im * b.re - a.re * b.im,
            };
        }
        self.fft.transform(&mut self.spectrum, true);
        let mut best = ideal;
        let mut metric = f64::NEG_INFINITY;
        for offset in 0..=(high - low) as usize {
            let energy = self.energy[offset + self.hop] - self.energy[offset];
            let normalized = if energy > 1e-20 {
                f64::from(self.spectrum[offset].re) / (energy * previous_energy).sqrt()
            } else {
                0.0
            };
            let distance = (low + offset as u64).abs_diff(ideal) as f64 / self.search as f64;
            let score = normalized - 0.0001 * distance * distance;
            if score > metric {
                metric = score;
                best = low + offset as u64;
            }
        }
        best
    }

    // 겹침 창의 중심을 원본 시간에 맞춰 느린 배속에서 시작음이 앞당겨지는 시차를 줄입니다.
    fn ideal(&self) -> u64 {
        (((self.generated as f64 + self.hop as f64) * self.speed - self.hop as f64).max(0.0))
            .round() as u64
    }

    // 원본 시간에 고정한 탐색으로 누적 시차를 막고 겹치는 구간을 부드럽게 합칩니다.
    fn generate(&mut self) -> Result<bool, i32> {
        let ideal = self.ideal();
        let required = ideal
            .checked_add((self.search + self.hop * 2) as u64)
            .ok_or(INVALID)?;
        if !self.ended && self.received < required {
            return Ok(false);
        }
        let target = length(self.received, self.speed)?;
        if self.ended && self.generated >= target {
            return Ok(false);
        }
        let start = if self.generated == 0 {
            0
        } else {
            self.best_start(ideal)
        };
        let count = if self.ended {
            (target - self.generated).min(self.hop as u64) as usize
        } else {
            self.hop
        };
        for i in 0..self.hop {
            for channel in 0..self.channels {
                let index = i * self.channels + channel;
                let incoming = self.sample(start + i as u64, channel);
                self.pending[index] = if self.generated == 0 {
                    incoming
                } else {
                    self.tail[index] * (1.0 - self.weights[i]) + incoming * self.weights[i]
                };
                self.tail[index] = self.sample(start + (i + self.hop) as u64, channel);
            }
        }
        self.pending_at = 0;
        self.pending_frames = count;
        self.generated = self.generated.checked_add(count as u64).ok_or(INVALID)?;
        let next = self.ideal();
        self.keep = next.saturating_sub(self.search as u64).min(self.received);
        Ok(true)
    }

    // 대기 출력을 먼저 전달하고 필요한 만큼만 새 원본을 수용합니다.
    fn process(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        let mut p = Progress::default();
        let frames = input.len() / self.channels;
        let capacity = output.len() / self.channels;
        loop {
            check_cancel(cancel, context)?;
            let take =
                (frames - p.consumed).min(self.capacity - (self.received - self.keep) as usize);
            // 순환 경계의 최대 두 연속 구간만 복사해 표본별 작은 복사를 없앱니다.
            let at = self.received as usize & (self.capacity - 1);
            let first = take.min(self.capacity - at);
            let source = &input[p.consumed * self.channels..(p.consumed + take) * self.channels];
            self.ring[at * self.channels..(at + first) * self.channels]
                .copy_from_slice(&source[..first * self.channels]);
            self.ring[..(take - first) * self.channels]
                .copy_from_slice(&source[first * self.channels..]);
            self.received = self.received.checked_add(take as u64).ok_or(INVALID)?;
            p.consumed += take;
            self.ended |= finish && p.consumed == frames;
            let copy = (self.pending_frames - self.pending_at).min(capacity - p.produced);
            let from = self.pending_at * self.channels;
            let to = p.produced * self.channels;
            output[to..to + copy * self.channels]
                .copy_from_slice(&self.pending[from..from + copy * self.channels]);
            self.pending_at += copy;
            p.produced += copy;
            self.delivered += copy as u64;
            if self.ended && self.delivered == length(self.received, self.speed)? {
                p.finished = 1;
                break;
            }
            if p.produced == capacity {
                break;
            }
            if self.pending_at == self.pending_frames && !self.generate()? {
                if p.consumed == frames {
                    break;
                }
                if take == 0 {
                    return Err(INVALID);
                }
            }
        }
        Ok(p)
    }

    // 할당된 배열을 유지하면서 이전 음원의 모든 진행 상태를 초기화합니다.
    fn reset(&mut self) {
        self.received = 0;
        self.keep = 0;
        self.generated = 0;
        self.delivered = 0;
        self.ended = false;
        self.pending_at = 0;
        self.pending_frames = 0;
        self.tail.fill(0.0);
    }
}

// 타임라인과 같은 최근접 양수 반올림으로 최종 표본 프레임 수를 계산합니다.
fn length(input: u64, speed: f64) -> Result<u64, i32> {
    let frames = input as f64 / speed;
    if !frames.is_finite() || frames > i64::MAX as f64 || input > (1u64 << 52) {
        return Err(INVALID);
    }
    Ok(frames.round() as u64)
}

struct Link {
    data: Vec<f32>,
    at: usize,
    count: usize,
    finished: bool,
}
pub(crate) struct Tempo {
    stages: Vec<Stage>,
    links: Vec<Link>,
    channels: usize,
    speed: f64,
    received: u64,
    delivered: u64,
    ended: bool,
    failed: bool,
}

impl Tempo {
    // 큰 배속을 0.5~2배 단계로 분해하고 총 작업 배열을 64MiB 이내로 제한합니다.
    pub(crate) fn new(rate: u32, channels: u32, speed: f64) -> Result<Self, i32> {
        if !(1000..=384000).contains(&rate)
            || !(1..=2).contains(&channels)
            || !speed.is_finite()
            || speed <= 0.0
        {
            return Err(INVALID);
        }
        let mut factors = Vec::new();
        let mut remaining = speed;
        while remaining > 2.0 {
            factors.push(2.0);
            remaining /= 2.0;
        }
        while remaining < 0.5 {
            factors.push(0.5);
            remaining *= 2.0;
        }
        if remaining != 1.0 {
            factors.push(remaining);
        }
        let window = (rate as usize / 24).max(32).next_power_of_two();
        // 두 FFT 작업 배열·계수·위치 표·순환 버퍼를 포함한 보수적 예약 상한입니다.
        if factors
            .len()
            .checked_mul(window * 128 + 131072)
            .is_none_or(|bytes| bytes > 64 * 1024 * 1024)
        {
            return Err(ALLOCATION);
        }
        let mut stages = Vec::new();
        stages
            .try_reserve_exact(factors.len())
            .map_err(|_| ALLOCATION)?;
        let mut links = Vec::new();
        links
            .try_reserve_exact(factors.len())
            .map_err(|_| ALLOCATION)?;
        for factor in factors {
            stages.push(Stage::new(rate, channels as usize, factor)?);
            links.push(Link {
                data: filled(4096 * channels as usize, 0.0)?,
                at: 0,
                count: 0,
                finished: false,
            });
        }
        Ok(Self {
            stages,
            links,
            channels: channels as usize,
            speed,
            received: 0,
            delivered: 0,
            ended: false,
            failed: false,
        })
    }

    // 입력 종료·부분 소비·최종 표본 수를 한 번만 적용하며 단계 간 반올림 오차를 제거합니다.
    pub(crate) fn process(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        if self.failed
            || output.is_empty()
            || !input.len().is_multiple_of(self.channels)
            || !output.len().is_multiple_of(self.channels)
            || (self.ended && !input.is_empty())
            || input.iter().any(|x| !x.is_finite())
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        let result = self.process_inner(input, output, finish, cancel, context);
        if result.is_err() {
            self.failed = true;
        }
        result
    }

    // 마지막 단계부터 출력 공간을 비워 입력 처리와 출력 배출이 서로 막히지 않게 합니다.
    fn process_inner(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        let mut result = Progress::default();
        let capacity = output.len() / self.channels;
        if self.stages.is_empty() {
            let count = capacity.min(input.len() / self.channels);
            output[..count * self.channels].copy_from_slice(&input[..count * self.channels]);
            self.received += count as u64;
            self.delivered += count as u64;
            self.ended |= finish && count * self.channels == input.len();
            return Ok(Progress {
                consumed: count,
                produced: count,
                finished: u32::from(self.ended),
                reserved: 0,
            });
        }
        loop {
            check_cancel(cancel, context)?;
            let mut changed = false;
            self.ended |= finish && result.consumed * self.channels == input.len();
            if self.ended && self.delivered == length(self.received, self.speed)? {
                result.finished = 1;
                break;
            }
            let last = self.links.len() - 1;
            let limit = if self.ended {
                (length(self.received, self.speed)? - self.delivered)
                    .min((capacity - result.produced) as u64) as usize
            } else {
                capacity - result.produced
            };
            let take = (self.links[last].count - self.links[last].at).min(limit);
            let link = &mut self.links[last];
            let from = link.at * self.channels;
            let to = result.produced * self.channels;
            output[to..to + take * self.channels]
                .copy_from_slice(&link.data[from..from + take * self.channels]);
            link.at += take;
            result.produced += take;
            self.delivered += take as u64;
            changed |= take > 0;
            if result.produced == capacity {
                break;
            }
            if self.ended && link.finished && link.at == link.count {
                let count = (length(self.received, self.speed)? - self.delivered)
                    .min((capacity - result.produced) as u64) as usize;
                output[result.produced * self.channels..(result.produced + count) * self.channels]
                    .fill(0.0);
                result.produced += count;
                self.delivered += count as u64;
                result.finished = u32::from(self.delivered == length(self.received, self.speed)?);
                break;
            }
            for index in (0..self.stages.len()).rev() {
                if self.links[index].finished || self.links[index].at < self.links[index].count {
                    continue;
                }
                let p = if index == 0 {
                    self.stages[0].process(
                        &input[result.consumed * self.channels..],
                        &mut self.links[0].data,
                        finish,
                        cancel,
                        context,
                    )?
                } else {
                    let (previous, next) = self.links.split_at_mut(index);
                    let source = &mut previous[index - 1];
                    let p = self.stages[index].process(
                        &source.data[source.at * self.channels..source.count * self.channels],
                        &mut next[0].data,
                        source.finished,
                        cancel,
                        context,
                    )?;
                    source.at += p.consumed;
                    p
                };
                if index == 0 {
                    result.consumed += p.consumed;
                    self.received = self
                        .received
                        .checked_add(p.consumed as u64)
                        .ok_or(INVALID)?;
                }
                let link = &mut self.links[index];
                link.at = 0;
                link.count = p.produced;
                link.finished = p.finished != 0;
                changed |= p.consumed + p.produced > 0 || p.finished != 0;
            }
            if !changed {
                break;
            }
        }
        Ok(result)
    }

    // 모든 단계의 배열을 재사용하며 취소·새 원본에 필요한 시계와 대기 표본만 비웁니다.
    pub(crate) fn reset(&mut self) {
        for stage in &mut self.stages {
            stage.reset();
        }
        for link in &mut self.links {
            link.at = 0;
            link.count = 0;
            link.finished = false;
        }
        self.received = 0;
        self.delivered = 0;
        self.ended = false;
        self.failed = false;
    }
}
