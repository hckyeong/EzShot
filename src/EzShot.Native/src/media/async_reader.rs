use crate::{CANCELLED, INVALID};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::time::Duration;
use windows::Win32::Media::MediaFoundation::*;
use windows::core::{HRESULT, Ref, Result as WinResult, implement};

pub(super) struct MtaSample(pub(super) IMFSample);
// Media Foundation 표본은 스레드 안전하며 콜백과 소비자 모두 MTA 안에서만 접근합니다.
unsafe impl Send for MtaSample {}

pub(super) struct ReadCompletion {
    pub(super) status: i32,
    pub(super) flags: u32,
    pub(super) timestamp: i64,
    pub(super) sample: Option<MtaSample>,
}

#[derive(Default)]
struct State {
    pending: bool,
    flushing: bool,
    flushed: bool,
    error: Option<i32>,
    sample: Option<ReadCompletion>,
}

#[derive(Default)]
pub(super) struct ReaderEvents {
    state: Mutex<State>,
    ready: Condvar,
}
impl ReaderEvents {
    // 콜백 객체는 잠금으로 보호된 단일 결과 슬롯만 공유합니다.
    pub(super) fn callback(self: &Arc<Self>) -> IMFSourceReaderCallback {
        ReaderCallback {
            events: self.clone(),
        }
        .into()
    }

    // 한 요청의 결과를 기다리며 취소 시 Flush 완료까지 이전 표본을 폐기합니다.
    pub(super) fn next(
        &self,
        reader: &IMFSourceReader,
        stream: u32,
        cancel: &AtomicBool,
    ) -> Result<ReadCompletion, i32> {
        {
            let mut state = self.state.lock().map_err(|_| INVALID)?;
            if state.pending || state.flushing || state.sample.is_some() {
                return Err(INVALID);
            }
            if let Some(error) = state.error.take() {
                return Err(error);
            }
            state.pending = true;
            state.flushed = false;
        }

        let start = unsafe { reader.ReadSample(stream, 0, None, None, None, None) };

        if let Err(error) = start {
            self.state.lock().map_err(|_| INVALID)?.pending = false;
            return Err(error.code().0);
        }
        loop {
            let mut state = self.state.lock().map_err(|_| INVALID)?;
            if cancel.load(Ordering::Relaxed) && !state.flushing {
                state.flushing = true;
                state.sample = None;
                drop(state);
                // Flush는 콜백을 호출할 수 있으므로 상태 잠금을 잡은 채 호출하지 않습니다.

                let flush = unsafe { reader.Flush(stream) };

                if let Err(error) = flush {
                    let mut state = self.state.lock().map_err(|_| INVALID)?;
                    state.error = Some(error.code().0);
                    state.flushing = false;
                    return Err(error.code().0);
                }
                continue;
            }
            if state.flushing {
                if state.flushed {
                    state.pending = false;
                    state.flushing = false;
                    state.flushed = false;
                    state.sample = None;
                    return Err(CANCELLED);
                }
            } else if let Some(sample) = state.sample.take() {
                state.pending = false;
                if sample.status < 0 {
                    return Err(sample.status);
                }
                return Ok(sample);
            } else if let Some(error) = state.error.take() {
                state.pending = false;
                return Err(error);
            }
            let _ = self
                .ready
                .wait_timeout(state, Duration::from_millis(2))
                .map_err(|_| INVALID)?;
        }
    }

    // 콜백에서는 고정 슬롯만 갱신하고 대기 작업자를 깨웁니다.
    fn update(&self, action: impl FnOnce(&mut State)) {
        let mut state = self
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        action(&mut state);
        self.ready.notify_all();
    }
}

#[implement(IMFSourceReaderCallback)]
struct ReaderCallback {
    events: Arc<ReaderEvents>,
}

impl IMFSourceReaderCallback_Impl for ReaderCallback_Impl {
    // 읽기 결과의 참조를 MTA 작업자에게 넘기며 취소 중 표본은 즉시 반환합니다.
    fn OnReadSample(
        &self,
        status: HRESULT,
        _stream: u32,
        flags: u32,
        timestamp: i64,
        sample: Ref<IMFSample>,
    ) -> WinResult<()> {
        self.events.update(|state| {
            if state.pending && !state.flushing {
                if state.sample.is_some() {
                    state.error = Some(INVALID);
                    return;
                }
                state.sample = Some(ReadCompletion {
                    status: status.0,
                    flags,
                    timestamp,
                    sample: sample.as_ref().cloned().map(MtaSample),
                });
            }
        });
        Ok(())
    }

    // 취소 완료는 표본 수신과 구분하여 다음 탐색의 시작 조건으로 사용합니다.
    fn OnFlush(&self, _stream: u32) -> WinResult<()> {
        self.events.update(|state| {
            state.flushed = true;
        });
        Ok(())
    }

    // 원본에서 발생한 비동기 오류도 대기 중 읽기에 전달합니다.
    fn OnEvent(&self, _stream: u32, event: Ref<IMFMediaEvent>) -> WinResult<()> {
        if let Some(event) = event.as_ref() {
            let status = unsafe { event.GetStatus()? };
            if status.is_err() {
                self.events.update(|state| {
                    state.error = Some(status.0);
                });
            }
        }
        Ok(())
    }
}
