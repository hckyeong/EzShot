use crate::{host::{Host, PendingResponse, Result}, windows::Desktop};
use serde_json::{Value, json};
use std::sync::Mutex;
use tauri::{AppHandle, Emitter, Manager};

#[derive(Clone, Copy, PartialEq, Debug)]
enum Target { Recording, Scroll }
struct Session { id: u64, target: Target, cancelled: bool, started: bool, cancellation: tokio::sync::watch::Sender<bool> }
#[derive(Default)]
struct Gate { next: u64, current: Option<Session> }
#[derive(Default)]
pub struct Control(Mutex<Gate>);

impl Gate {
    // 새 촬영마다 별도 식별자를 부여해 이전 Esc가 다음 촬영을 취소하지 않게 합니다.
    fn arm(&mut self, scroll: bool) -> Result<u64> {
        self.next = self.next.checked_add(1).ok_or("촬영 식별자를 갱신할 수 없습니다.")?;
        self.current = Some(Session { id: self.next, target: if scroll { Target::Scroll } else { Target::Recording }, cancelled: false, started: false, cancellation: tokio::sync::watch::channel(false).0 });
        Ok(self.next)
    }
    // 취소된 세션과 오래된 시작 응답은 녹화 엔진으로 보내지 않습니다.
    fn can_start(&self, id: u64) -> bool {
        self.current.as_ref().is_some_and(|s| s.id == id && s.target == Target::Recording && !s.cancelled)
    }
    // 중지 명령보다 먼저 취소 상태를 고정하고 영역 선택에도 같은 취소를 알립니다.
    fn cancel(&mut self, id: u64) -> Option<Target> {
        let session = self.current.as_mut().filter(|s| s.id == id)?;
        session.cancelled = true;
        session.cancellation.send_replace(true);
        Some(session.target)
    }
}
impl Control {
    // 입력 훅을 켜기 전에 녹화 또는 스크롤 캡처의 취소 경계를 준비합니다.
    pub fn arm(&self, scroll: bool) -> Result<u64> {
        self.0.lock().map_err(|_| "촬영 제어 상태가 손상되었습니다.")?.arm(scroll)
    }
    // 영역 선택도 같은 세션의 취소 신호를 받아 키 감지 전환 없이 종료합니다.
    pub fn selection_cancellation(&self, id: u64) -> Result<tokio::sync::watch::Receiver<bool>> {
        let gate = self.0.lock().map_err(|_| "촬영 제어 상태가 손상되었습니다.")?;
        if !gate.can_start(id) { return Err("녹화 준비가 취소되었습니다.".into()); }
        Ok(gate.current.as_ref().unwrap().cancellation.subscribe())
    }
    // 같은 촬영의 종료만 수락하며 늦은 이전 창 정리는 무시합니다.
    pub fn disarm(&self, id: u64) -> Result<bool> {
        let mut gate = self.0.lock().map_err(|_| "촬영 제어 상태가 손상되었습니다.")?;
        if gate.current.as_ref().is_some_and(|s| s.id == id) { gate.current = None; Ok(true) } else { Ok(false) }
    }
    // 시작 검증과 파이프 전송을 한 경계로 묶어 Esc와 시작의 순서를 보장합니다.
    pub fn start(&self, host: &Host, args: Value) -> Result<PendingResponse> {
        let mut gate = self.0.lock().map_err(|_| "촬영 제어 상태가 손상되었습니다.")?;
        let id = args["session"].as_u64().unwrap_or(0);
        if !gate.can_start(id) { return Err("녹화 준비가 취소되었습니다.".into()); }
        let pending = host.begin("main", "recording.start", args)?;
        if let Some(session) = gate.current.as_mut() { session.started = true; }
        Ok(pending)
    }
    // 웹뷰 이벤트 처리 없이 엔진의 우선 제어 큐에 중지·취소를 직접 보냅니다.
    pub fn stop(&self, host: &Host, id: u64) -> Result<Option<PendingResponse>> {
        let mut gate = self.0.lock().map_err(|_| "촬영 제어 상태가 손상되었습니다.")?;
        let Some(target) = gate.cancel(id) else { return Ok(None) };
        if target == Target::Recording && gate.current.as_ref().is_some_and(|s| !s.started) {
            let (send, receive) = tokio::sync::oneshot::channel();
            let _ = send.send(Ok(crate::host::Response { data: json!({"state":"idle","message":"녹화 준비가 취소되었습니다."}), binary: Vec::new() }));
            return Ok(Some(receive));
        }
        let method = if target == Target::Recording { "recording.stop" } else { "capture.cancel" };
        host.begin("main", method, Value::Null).map(Some)
    }
}

// 취소 접수를 먼저 통지하고 엔진의 중지·저장 결과는 완료되는 대로 따로 전달합니다.
pub async fn escape(app: &AppHandle, session: u64) {
    let desktop = app.state::<Desktop>();
    let control = app.state::<Control>();
    let result = match control.stop(&desktop.host, session) {
        Ok(Some(pending)) => {
            let _ = app.emit_to("main", "ezshot:recording-cancel-requested", json!({"session":session}));
            pending.await.map_err(|_| "녹화 중지 응답이 끊겼습니다.".to_string()).and_then(|r| r).map(|r| r.data)
        },
        Ok(None) => return,
        Err(error) => Err(error),
    };
    let result = result.unwrap_or_else(|error| json!({"state":"error","message":error}));
    let _ = app.emit_to("main", "ezshot:recording-stopped", json!({"session":session,"result":result}));
}

#[cfg(test)]
mod tests {
    use super::*;
    // 준비 중 Esc가 먼저 오면 이후 시작은 차단하고 다음 세션에는 영향을 주지 않습니다.
    #[test]
    fn cancel_before_start_rejects_late_start() {
        let mut gate = Gate::default();
        let first = gate.arm(false).unwrap();
        assert!(gate.can_start(first));
        assert_eq!(gate.cancel(first), Some(Target::Recording));
        assert!(!gate.can_start(first));
        let next = gate.arm(false).unwrap();
        assert_eq!(gate.cancel(first), None);
        assert!(gate.can_start(next));
    }
    // 선택창 생성 전·후 취소와 이전 세션 종료를 구별해 다음 선택을 보존합니다.
    #[test]
    fn selection_cancellation_tracks_only_its_recording_session() {
        let control = Control::default();
        let first = control.arm(false).unwrap();
        let first_cancel = control.selection_cancellation(first).unwrap();
        assert!(!*first_cancel.borrow());
        assert_eq!(control.0.lock().unwrap().cancel(first), Some(Target::Recording));
        assert!(*first_cancel.borrow());
        assert!(control.selection_cancellation(first).is_err());
        let next = control.arm(false).unwrap();
        let next_cancel = control.selection_cancellation(next).unwrap();
        assert_eq!(control.0.lock().unwrap().cancel(first), None);
        assert!(!*next_cancel.borrow());
        assert!(!control.disarm(first).unwrap());
        assert!(control.disarm(next).unwrap());
        assert!(control.selection_cancellation(next).is_err());
        let scroll = control.arm(true).unwrap();
        assert!(control.selection_cancellation(scroll).is_err());
    }
    // 스크롤 취소는 녹화 세션으로 재해석하지 않습니다.
    #[test]
    fn scroll_cancel_is_separate() {
        let mut gate = Gate::default();
        let id = gate.arm(true).unwrap();
        assert!(!gate.can_start(id));
        assert_eq!(gate.cancel(id), Some(Target::Scroll));
    }
}
