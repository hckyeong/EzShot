// 기존 alimiter의 선형 감쇠 규약을 Rust의 제한된 이벤트 큐로 구현합니다.
// 동작 유래와 LGPL-2.1-or-later 권리 고지는 licenses/ffmpeg-alimiter/NOTICE.txt에 보존합니다.
use super::resample::Progress;
use crate::{ALLOCATION, Cancel, INVALID, check_cancel};
use std::collections::VecDeque;

struct Event {
    position: usize,
    slope: f64,
}

pub(crate) struct Limiter {
    channels: usize,
    frames: usize,
    limit: f64,
    release: f64,
    ring: Vec<f32>,
    events: VecDeque<Event>,
    position: usize,
    gain: f64,
    slope: f64,
    trim: usize,
    received: u64,
    delivered: u64,
    ended: bool,
    failed: bool,
}

impl Limiter {
    // 제품의 5ms 미리 읽기·50ms 복원·좌우 연동 음량 제한을 준비합니다.
    pub(crate) fn new(rate: u32, channels: u32, limit: f64) -> Result<Self, i32> {
        if !(1000..=384000).contains(&rate)
            || !(1..=2).contains(&channels)
            || !limit.is_finite()
            || !(0.0625..=1.0).contains(&limit)
        {
            return Err(INVALID);
        }
        let frames = (f64::from(rate) * 0.005) as usize;
        let mut ring = Vec::new();
        ring.try_reserve_exact(frames * channels as usize)
            .map_err(|_| ALLOCATION)?;
        ring.resize(frames * channels as usize, 0.0);
        let mut events = VecDeque::new();
        events
            .try_reserve_exact(frames + 1)
            .map_err(|_| ALLOCATION)?;
        Ok(Self {
            channels: channels as usize,
            frames,
            limit,
            release: f64::from(rate) * 0.050,
            ring,
            events,
            position: 0,
            gain: 1.0,
            slope: 0.0,
            trim: frames - 1,
            received: 0,
            delivered: 0,
            ended: false,
            failed: false,
        })
    }

    // 한 시점의 모든 채널 중 최댓값을 사용해 좌우 음상 변화를 막습니다.
    fn peak(&self, position: usize) -> f64 {
        self.ring[position * self.channels..(position + 1) * self.channels]
            .iter()
            .map(|x| f64::from(x.abs()))
            .fold(0.0, f64::max)
    }

    // 미래 피크를 만족하는 감쇠 구간을 연결하고 지난 피크는 즉시 큐에서 제거합니다.
    fn step(&mut self, samples: &[f32], output: &mut [f32]) {
        let begin = self.position * self.channels;
        self.ring[begin..begin + self.channels].copy_from_slice(samples);
        let peak = self.peak(self.position);
        if peak > self.limit {
            let target = self.limit / peak;
            let release_slope = (1.0 - target) / self.release;
            let slope =
                (target - self.gain) / (self.frames * self.channels) as f64 * self.channels as f64;
            if slope < self.slope {
                self.slope = slope;
                self.events.clear();
                self.events.push_back(Event {
                    position: self.position,
                    slope: release_slope,
                });
            } else {
                for index in 0..self.events.len() {
                    let position = self.events[index].position;
                    let distance = (self.frames + self.position - position) % self.frames;
                    let next = (target - self.limit / self.peak(position)) / distance as f64;
                    if next < self.events[index].slope {
                        self.events[index].slope = next;
                        self.events.truncate(index + 1);
                        self.events.push_back(Event {
                            position: self.position,
                            slope: release_slope,
                        });
                        break;
                    }
                }
            }
        }
        let next = (self.position + 1) % self.frames;
        self.gain += self.slope;
        for (channel, sample) in output.iter_mut().enumerate() {
            *sample = (f64::from(self.ring[next * self.channels + channel]) * self.gain)
                .clamp(-self.limit, self.limit) as f32;
        }
        if let Some(event) = self.events.pop_front_if(|event| event.position == next) {
            self.slope = event.slope;
            self.gain = self.limit / self.peak(next);
        }
        if self.gain > 1.0 {
            self.gain = 1.0;
            self.slope = 0.0;
            self.events.clear();
        }
        if self.gain <= 0.0 {
            self.gain = 1e-13;
            self.slope = (1.0 - self.gain) / self.release;
        }
        if self.gain != 1.0 && 1.0 - self.gain < 1e-13 {
            self.gain = 1.0;
        }
        if self.slope != 0.0 && self.slope.abs() < 1e-14 {
            self.slope = 0.0;
        }
        self.position = next;
        debug_assert!(self.events.len() <= self.frames);
    }

    // 시작 지연을 버리고 마지막 버퍼를 배출하여 입력과 출력의 길이·시각을 보존합니다.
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

    // 출력 공간이 찰 때만 멈추고 종료 후에는 남은 실제 입력 수만큼 무음으로 밀어냅니다.
    fn process_inner(
        &mut self,
        input: &[f32],
        output: &mut [f32],
        finish: bool,
        cancel: Cancel,
        context: usize,
    ) -> Result<Progress, i32> {
        let mut result = Progress::default();
        let mut scratch = [0.0f32; 2];
        loop {
            if result.consumed.is_multiple_of(256) {
                check_cancel(cancel, context)?;
            }
            self.ended |= finish && result.consumed * self.channels == input.len();
            if self.ended && self.received == self.delivered {
                result.finished = 1;
                break;
            }
            if result.produced * self.channels == output.len() {
                break;
            }
            let source = if result.consumed * self.channels < input.len() {
                let begin = result.consumed * self.channels;
                self.received = self.received.checked_add(1).ok_or(INVALID)?;
                result.consumed += 1;
                &input[begin..begin + self.channels]
            } else if self.ended {
                &[0.0, 0.0][..self.channels]
            } else {
                break;
            };
            self.step(source, &mut scratch[..self.channels]);
            if self.trim > 0 {
                self.trim -= 1;
            } else {
                let begin = result.produced * self.channels;
                output[begin..begin + self.channels].copy_from_slice(&scratch[..self.channels]);
                result.produced += 1;
                self.delivered += 1;
            }
        }
        Ok(result)
    }

    // 재할당 없이 다른 원본이나 취소 이후 처리를 처음부터 시작합니다.
    pub(crate) fn reset(&mut self) {
        self.ring.fill(0.0);
        self.events.clear();
        self.position = 0;
        self.gain = 1.0;
        self.slope = 0.0;
        self.trim = self.frames - 1;
        self.received = 0;
        self.delivered = 0;
        self.ended = false;
        self.failed = false;
    }
}
