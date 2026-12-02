use crate::{ALLOCATION, INVALID, boundary};
use std::collections::HashSet;
use std::sync::Mutex;

const CHANGED: u32 = 1;
const REMOVE_OPTIONAL: u32 = 2;
const CAN_SCHEDULE: u32 = 4;
const NEED_RANGE: u32 = 8;
const HAS_FRAME: u32 = 16;
const DECISION: u32 = 32;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Environment {
    pub limit: i64,
    pub used: i64,
    pub reserve: i64,
    pub paused: u32,
    pub capacity: u32,
    pub observed_pause: u32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Snapshot {
    pub focus: i64,
    pub cursor: i64,
    pub window_start: i64,
    pub window_end: i64,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Default)]
pub struct ResultData {
    pub state: Snapshot,
    pub start: i64,
    pub end: i64,
    pub frame: i64,
    pub flags: u32,
    pub reserved: u32,
}

struct Schedule {
    total: i64,
    bytes: i64,
    maximum: i64,
    focus: i64,
    cursor: i64,
    window_end: i64,
    initialized: bool,
    pauses: u32,
    initial_pause: bool,
    pressure_observed: bool,
    blocked: bool,
    blocked_limit: i64,
    blocked_available: i64,
    disabled: bool,
    closed: bool,
    near_reclaims: HashSet<i64>,
    scan_remaining: i64,
    scan_range: Option<(i64, i64, bool)>,
}
pub struct ScheduleHandle(Mutex<Schedule>);

impl Schedule {
    // 불변 분량·프레임 크기와 생성 시 조작 보류를 검증해 독립 예약 상태를 만듭니다.
    fn new(total: i64, bytes: i64, maximum: u32, paused: u32) -> Result<Self, i32> {
        if total <= 0
            || bytes <= 0
            || bytes > 256 * 1024 * 1024
            || maximum == 0
            || maximum > 128
            || paused > 1
        {
            return Err(INVALID);
        }
        Ok(Self {
            total,
            bytes,
            maximum: i64::from(maximum),
            focus: 0,
            cursor: 0,
            window_end: 0,
            initialized: false,
            pauses: paused,
            initial_pause: paused != 0,
            pressure_observed: false,
            blocked: false,
            blocked_limit: 0,
            blocked_available: 0,
            disabled: false,
            closed: false,
            near_reclaims: HashSet::new(),
            scan_remaining: 0,
            scan_range: None,
        })
    }

    // 호스트에는 조회용 값만 반환하며 정책 상태의 수정 권한은 Rust가 소유합니다.
    fn snapshot(&self) -> Snapshot {
        Snapshot {
            focus: self.focus,
            cursor: self.cursor,
            window_start: self.focus,
            window_end: self.window_end,
            flags: u32::from(self.initialized)
                | (u32::from(self.pauses != 0) << 1)
                | (u32::from(self.closed) << 2)
                | (u32::from(self.blocked) << 3)
                | (u32::from(self.disabled) << 4),
            reserved: 0,
        }
    }

    // 재생 가능한 프레임 범위를 벗어난 상태 변경을 거절합니다.
    fn check_frame(&self, frame: i64) -> Result<(), i32> {
        if frame < 0 || frame >= self.total {
            Err(INVALID)
        } else {
            Ok(())
        }
    }

    // 필수 두 프레임의 여유를 제외한 가까운 세 프레임까지 보호하고 누적 커서를 이동합니다.
    fn focus(&mut self, frame: i64, environment: Environment) -> Result<bool, i32> {
        self.check_frame(frame)?;
        if self.focus == frame && self.window_end > self.focus {
            return Ok(false);
        }
        let reserve = (2 * self.bytes).max(environment.reserve);
        let capacity = ((environment.limit - reserve) / self.bytes).clamp(0, 3);
        self.focus = frame;
        self.cursor = frame;
        self.window_end = frame + capacity.min(self.total - frame);
        self.initialized = true;
        self.near_reclaims.clear();
        self.blocked = false;
        self.scan_range = None;
        Ok(true)
    }

    // 마지막 조작 보류만 해제될 때 메모리 부족 이후의 예약을 다시 허용합니다.
    fn release_pause(&mut self) {
        if self.pauses > 0 {
            self.pauses -= 1;
            if self.pauses == 0 {
                self.blocked = false;
            }
        }
    }

    // 실제 선택 작업을 실행할 수 있는지 압박·조작·메타데이터 조건으로 판단합니다.
    fn optional_blocked(&self, environment: Environment) -> bool {
        self.pauses > 0 || environment.paused != 0 || environment.capacity == 0
    }

    // 보류와 예산 상태를 반영하고 이번 호출에서 검사할 후보 수를 제한합니다.
    fn begin(&mut self, environment: Environment, result: &mut ResultData) -> Result<(), i32> {
        self.scan_remaining = 0;
        self.scan_range = None;
        if environment.paused != 0 {
            self.pressure_observed = true;
        } else if self.pressure_observed || environment.observed_pause != 0 {
            self.pressure_observed = false;
            self.blocked = false;
        }
        if self.optional_blocked(environment) {
            result.flags = REMOVE_OPTIONAL;
            return Ok(());
        }
        if self.disabled || self.closed || self.blocked {
            return Ok(());
        }
        if self.window_end == self.focus && self.focus(self.focus, environment)? {
            result.flags |= CHANGED;
        }
        if self.window_end == self.focus {
            return Ok(());
        }
        self.scan_remaining = self.maximum + 1;
        result.flags |= CAN_SCHEDULE;
        Ok(())
    }

    // C#은 캐시 조회만 수행하도록 다음 검색 구간을 상태와 함께 내보냅니다.
    fn range(&mut self, start: i64, end: i64, wrapped: bool, result: &mut ResultData) {
        self.scan_range = Some((start, end, wrapped));
        result.start = start;
        result.end = end;
        result.flags |= NEED_RANGE;
    }

    // 검색 끝에 도달하면 앞부분으로 한 번 돌아가고 완성된 전체 구간에서는 멈춥니다.
    fn accept_missing(&mut self, frame: i64, result: &mut ResultData) -> Result<(), i32> {
        let (start, end, wrapped) = self.scan_range.ok_or(INVALID)?;
        if frame < start || frame > end {
            return Err(INVALID);
        }
        self.scan_range = None;
        if frame == end {
            if !wrapped {
                self.range(0, self.cursor, true, result);
            } else {
                self.scan_remaining = 0;
            }
        } else {
            self.cursor = frame + 1;
            result.frame = frame;
            result.flags |= HAS_FRAME;
        }
        Ok(())
    }

    // 작은 명령으로 예약 상태를 바꾸고 실제 렌더와 완료 콜백은 잠금 밖 호스트에 남깁니다.
    fn execute(
        &mut self,
        kind: u32,
        argument: i64,
        flags: u32,
        environment: Environment,
    ) -> Result<ResultData, i32> {
        if [1, 5, 10, 11, 12, 13].contains(&kind)
            && (environment.limit <= 0
                || environment.used < 0
                || environment.reserve < 0
                || environment.paused > 1
                || environment.capacity > 1
                || environment.observed_pause > 1
                || environment.reserved != 0)
        {
            return Err(INVALID);
        }
        if (kind == 13 && flags > 7)
            || ([11, 12].contains(&kind) && flags > 1)
            || (![11, 12, 13].contains(&kind) && flags != 0)
        {
            return Err(INVALID);
        }
        let mut result = ResultData::default();
        match kind {
            0 => {}
            1 => {
                if self.focus(argument, environment)? {
                    result.flags = CHANGED;
                }
            }
            2 => {
                self.pauses = self.pauses.checked_add(1).ok_or(INVALID)?;
            }
            3 => self.release_pause(),
            4 => {
                if self.initial_pause {
                    self.initial_pause = false;
                    self.release_pause();
                    result.flags = DECISION;
                }
            }
            5 => self.begin(environment, &mut result)?,
            6 => {
                if argument < 0 || argument > self.maximum {
                    return Err(INVALID);
                }
                if argument < self.maximum && self.scan_remaining > 0 {
                    self.scan_remaining -= 1;
                    self.range(self.cursor, self.total, false, &mut result);
                }
            }
            7 => self.accept_missing(argument, &mut result)?,
            8 => {
                self.check_frame(argument)?;
                self.cursor = self.cursor.min(argument);
            }
            9 => self.blocked = false,
            10 => {
                if self.blocked
                    && (environment.limit != self.blocked_limit
                        || environment.limit - environment.used > self.blocked_available)
                {
                    self.blocked = false;
                }
            }
            11 => {
                if flags != 0 && self.optional_blocked(environment) {
                    result.flags = DECISION;
                }
            }
            12 => {
                self.check_frame(argument)?;
                if flags != 0
                    && !self.optional_blocked(environment)
                    && argument >= self.focus
                    && argument < self.window_end
                    && !self.near_reclaims.contains(&argument)
                {
                    self.near_reclaims.try_reserve(1).map_err(|_| ALLOCATION)?;
                    self.near_reclaims.insert(argument);
                    result.flags = DECISION;
                }
            }
            13 => {
                self.check_frame(argument)?;
                if flags & 4 != 0 {
                    self.disabled = true;
                }
                if flags & 3 == 3 {
                    self.blocked = true;
                    self.blocked_limit = environment.limit;
                    self.blocked_available = environment.limit - environment.used;
                    self.cursor = argument;
                    result.flags = REMOVE_OPTIONAL;
                }
            }
            14 => {
                self.check_frame(argument)?;
                result.start = (argument - 2).max(0);
                result.end = argument + (self.total - argument).min(3);
            }
            15 => {
                self.closed = true;
                self.scan_remaining = 0;
                self.scan_range = None;
            }
            _ => return Err(INVALID),
        }
        result.state = self.snapshot();
        Ok(result)
    }
}

// ABI 구조체 주소를 읽기 전에 널과 정렬을 확인합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 렌더 작업자에 종속되는 예약 상태를 생성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_schedule_create(
    total: i64,
    bytes: i64,
    maximum: u32,
    paused: u32,
    output: *mut *mut ScheduleHandle,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let schedule = Schedule::new(total, bytes, maximum, paused)?;
        let pointer = unsafe { std::alloc::alloc(std::alloc::Layout::new::<ScheduleHandle>()) }
            .cast::<ScheduleHandle>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(ScheduleHandle(Mutex::new(schedule)));
            *output = pointer;
        }
        Ok(())
    })
}

// 작업자 종료 후 예약 상태와 가까운 프레임 회수 기록을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_schedule_destroy(handle: *mut ScheduleHandle) -> i32 {
    boundary(|| {
        if !handle.is_null() {
            if !aligned(handle) {
                return Err(INVALID);
            }
            unsafe {
                drop(Box::from_raw(handle));
            }
        }
        Ok(())
    })
}

// 예산 스냅샷과 명령을 동기적으로 적용하고 조회용 상태와 후속 동작을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_schedule_execute(
    handle: *mut ScheduleHandle,
    kind: u32,
    argument: i64,
    flags: u32,
    environment: *const Environment,
    output: *mut ResultData,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(environment) || !aligned(output) {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let result = state.execute(kind, argument, flags, unsafe { *environment })?;
        unsafe {
            *output = result;
        }
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 작은 실제 예산과 캐시 여유를 가진 독립 입력을 만듭니다.
    fn environment() -> Environment {
        Environment {
            limit: 80,
            capacity: 1,
            ..Environment::default()
        }
    }

    // 보류 중에도 필수 프레임은 허용하고 마지막 보류 해제 뒤에만 선행 예약을 재개합니다.
    #[test]
    fn nested_pause_keeps_required_requests_available() {
        let mut state = Schedule::new(100, 16, 128, 1).unwrap();
        let env = environment();
        state.execute(1, 10, 0, env).unwrap();
        state.execute(2, 0, 0, env).unwrap();
        assert_ne!(state.execute(4, 0, 0, env).unwrap().flags & DECISION, 0);
        assert_eq!(state.execute(4, 0, 0, env).unwrap().flags, 0);
        assert_eq!(state.execute(5, 0, 0, env).unwrap().flags, REMOVE_OPTIONAL);
        assert_eq!(state.execute(11, 0, 0, env).unwrap().flags, 0);
        assert_eq!(state.execute(11, 0, 1, env).unwrap().flags, DECISION);
        state.execute(3, 0, 0, env).unwrap();
        assert_ne!(state.execute(5, 0, 0, env).unwrap().flags & CAN_SCHEDULE, 0);
        assert_eq!(state.execute(12, 10, 1, env).unwrap().flags, DECISION);
        assert_eq!(state.execute(12, 10, 1, env).unwrap().flags, 0);
    }

    // 끝에서 한 번만 되돌아오며 손상된 조회 결과는 누적 위치를 변경하지 않습니다.
    #[test]
    fn scans_wrap_and_validate_cache_results_without_moving_focus() {
        let mut state = Schedule::new(10, 16, 128, 0).unwrap();
        let env = environment();
        state.execute(1, 9, 0, env).unwrap();
        state.execute(5, 0, 0, env).unwrap();
        let first = state.execute(6, 0, 0, env).unwrap();
        assert_eq!((first.start, first.end), (9, 10));
        assert!(state.execute(7, 8, 0, env).is_err());
        let wrapped = state.execute(7, 10, 0, env).unwrap();
        assert_eq!((wrapped.start, wrapped.end), (0, 9));
        let missing = state.execute(7, 8, 0, env).unwrap();
        assert_eq!(missing.flags, HAS_FRAME);
        assert_eq!(missing.frame, 8);
        assert_eq!(missing.state.focus, 9);
        state.execute(6, 0, 0, env).unwrap();
        state.execute(7, 10, 0, env).unwrap();
        assert_eq!(state.execute(7, 9, 0, env).unwrap().flags, 0);
        assert_eq!(state.execute(6, 0, 0, env).unwrap().flags, 0);
    }

    // 동일한 사용량에서도 압박 해제 알림은 막힌 예약을 재개하고 종료 뒤에는 예약하지 않습니다.
    #[test]
    fn pressure_release_resumes_unchanged_budget_and_close_stops_scheduling() {
        let mut state = Schedule::new(i64::MAX, 16, 128, 0).unwrap();
        let mut env = environment();
        state.execute(1, i64::MAX - 1, 0, env).unwrap();
        let protected = state.execute(14, i64::MAX - 1, 0, env).unwrap();
        assert_eq!(protected.end, i64::MAX);
        state.execute(13, i64::MAX - 1, 3, env).unwrap();
        state.execute(10, 0, 0, env).unwrap();
        assert_eq!(state.execute(5, 0, 0, env).unwrap().flags, 0);
        env.observed_pause = 1;
        assert_eq!(state.execute(5, 0, 0, env).unwrap().flags, CAN_SCHEDULE);
        state.execute(15, 0, 0, env).unwrap();
        assert_eq!(state.execute(5, 0, 0, env).unwrap().flags, 0);
    }
}
