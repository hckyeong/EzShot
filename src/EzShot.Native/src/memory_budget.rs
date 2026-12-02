use crate::{ALLOCATION, INVALID, boundary};
use std::alloc::{Layout, alloc};
use std::sync::atomic::{AtomicI64, Ordering};
use std::sync::{Arc, Mutex};

static USE_SEQUENCE: AtomicI64 = AtomicI64::new(0);

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Snapshot {
    limit: i64,
    used: i64,
    peak: i64,
    optional_reserve: i64,
    optional_paused: u32,
    reserved: u32,
}

struct State {
    snapshot: Snapshot,
    last_reclaimer: i64,
}

struct Budget {
    parent: Option<Arc<Budget>>,
    state: Mutex<State>,
}

pub struct BudgetHandle(Arc<Budget>);

pub struct Reservation {
    owners: Vec<Arc<Budget>>,
    bytes: i64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Candidate {
    id: i64,
    sequence: i64,
    protected: u32,
    reserved: u32,
}

#[repr(C)]
pub struct WindowInput {
    budget: i64,
    current: i64,
    total: i64,
    frame_bytes: i64,
    required: i64,
    available: i64,
    maximum_frame_bytes: i64,
}

#[repr(C)]
pub struct CacheWindow {
    start: i64,
    end: i64,
    capacity: i64,
}

// 필수 공급 공간을 제외하고 현재 위치 뒤쪽을 우선하는 보호 구간을 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_cache_window(
    input: *const WindowInput,
    output: *mut CacheWindow,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(output) {
            return Err(INVALID);
        }
        let input = unsafe { &*input };
        if input.budget < 0
            || input.current < 0
            || input.total < 0
            || (input.total > 0 && input.current >= input.total)
            || input.frame_bytes <= 0
            || input.required < 0
            || input.available < 0
            || input.maximum_frame_bytes <= 0
        {
            return Err(INVALID);
        }
        let budget = input.budget.min(input.available);
        let usable = budget - budget.min(input.required);
        let capacity = if input.frame_bytes > input.maximum_frame_bytes {
            0
        } else {
            input.total.min(usable / input.frame_bytes)
        };
        let window = if capacity == 0 {
            CacheWindow {
                start: input.current,
                end: input.current,
                capacity: 0,
            }
        } else {
            let behind = (capacity - 1) / 4;
            let start = (input.current - behind).max(0);
            let end = start + capacity.min(input.total - start);
            CacheWindow {
                start: (end - capacity).max(0),
                end,
                capacity,
            }
        };
        unsafe {
            *output = window;
        }
        Ok(())
    })
}

impl Budget {
    // 부모 연결과 개별 상한을 가진 예산을 생성하며 픽셀 메모리는 할당하지 않습니다.
    fn new(limit: i64, parent: Option<Arc<Self>>) -> Arc<Self> {
        Arc::new(Self {
            parent,
            state: Mutex::new(State {
                snapshot: Snapshot {
                    limit,
                    ..Snapshot::default()
                },
                last_reclaimer: 0,
            }),
        })
    }

    // 자식부터 부모까지 모두 잠근 뒤 전체 상한을 확인하고 한 번에 청구합니다.
    fn reserve(
        self: &Arc<Self>,
        bytes: i64,
        minimum_free: i64,
    ) -> Result<Option<Reservation>, i32> {
        let mut owners = Vec::new();
        let mut current = Some(Arc::clone(self));
        while let Some(owner) = current {
            current = owner.parent.clone();
            owners.try_reserve(1).map_err(|_| ALLOCATION)?;
            owners.push(owner);
        }
        let mut guards = Vec::new();
        guards
            .try_reserve_exact(owners.len())
            .map_err(|_| ALLOCATION)?;
        for owner in &owners {
            guards.push(owner.state.lock().map_err(|_| INVALID)?);
        }
        for state in &guards {
            let value = state.snapshot;
            let reserve = if minimum_free > 0 {
                minimum_free.max(value.optional_reserve)
            } else {
                0
            };
            let available = value.limit - value.used;
            if (minimum_free > 0 && value.optional_paused != 0)
                || bytes > available
                || reserve > available - bytes
            {
                return Ok(None);
            }
        }
        for state in &mut guards {
            state.snapshot.used += bytes;
            state.snapshot.peak = state.snapshot.peak.max(state.snapshot.used);
        }
        drop(guards);
        Ok(Some(Reservation { owners, bytes }))
    }
}

impl Drop for Reservation {
    // 소유 핸들이 먼저 닫혀도 살아 있는 예산에 마지막 예약량을 정확히 반환합니다.
    fn drop(&mut self) {
        for owner in &self.owners {
            let mut state = owner
                .state
                .lock()
                .unwrap_or_else(|error| error.into_inner());
            state.snapshot.used -= self.bytes;
        }
    }
}

// 작은 소유 핸들의 할당 실패도 값의 해제를 거쳐 오류로 반환합니다.
fn owned_pointer<T>(value: T) -> Result<*mut T, i32> {
    let pointer = unsafe { alloc(Layout::new::<T>()) }.cast::<T>();
    if pointer.is_null() {
        return Err(ALLOCATION);
    }
    unsafe {
        pointer.write(value);
    }
    Ok(pointer)
}

// 비어 있거나 정렬이 맞지 않는 ABI 포인터를 역참조 전에 거부합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 예산 소유권을 생성하고 부모가 있으면 같은 계층에 연결합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_create(
    limit: i64,
    parent: *const BudgetHandle,
    output: *mut *mut BudgetHandle,
) -> i32 {
    boundary(|| {
        if limit <= 0 || !aligned(output) || (!parent.is_null() && !aligned(parent)) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let parent = if parent.is_null() {
            None
        } else {
            Some(Arc::clone(&unsafe { &*parent }.0))
        };
        let handle = owned_pointer(BudgetHandle(Budget::new(limit, parent)))?;
        unsafe {
            *output = handle;
        }
        Ok(())
    })
}

// 핸들만 반환하고 자식·진행 중 예약이 가진 예산 참조는 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_destroy(handle: *mut BudgetHandle) -> i32 {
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

// 사용량·최고 사용량·상한·보호 공간을 같은 잠금에서 읽습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_snapshot(
    handle: *const BudgetHandle,
    output: *mut Snapshot,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) {
            return Err(INVALID);
        }
        let state = unsafe { &*handle }.0.state.lock().map_err(|_| INVALID)?;
        unsafe {
            *output = state.snapshot;
        }
        Ok(())
    })
}

// 실행 중 상한·필수 여유·선택적 할당 상태와 마지막 회수자를 변경합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_update(
    handle: *const BudgetHandle,
    kind: u32,
    value: i64,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || kind > 3
            || value < 0
            || (kind == 0 && value == 0)
            || (kind == 2 && value > 1)
        {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.state.lock().map_err(|_| INVALID)?;
        match kind {
            0 => state.snapshot.limit = value,
            1 => state.snapshot.optional_reserve = value,
            2 => state.snapshot.optional_paused = value as u32,
            _ => state.last_reclaimer = value,
        }
        Ok(())
    })
}

// 실패 시 아무 계층도 청구하지 않고 성공한 예약만 독립 소유 핸들로 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_reserve(
    handle: *const BudgetHandle,
    bytes: i64,
    minimum_free: i64,
    output: *mut *mut Reservation,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || bytes <= 0 || minimum_free < 0 {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        if let Some(reservation) = unsafe { &*handle }.0.reserve(bytes, minimum_free)? {
            unsafe {
                *output = owned_pointer(reservation)?;
            }
        }
        Ok(())
    })
}

// 예약 핸들의 단 한 번 해제가 부모와 자식의 사용량을 함께 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_release(reservation: *mut Reservation) -> i32 {
    boundary(|| {
        if !reservation.is_null() {
            if !aligned(reservation) {
                return Err(INVALID);
            }
            unsafe {
                drop(Box::from_raw(reservation));
            }
        }
        Ok(())
    })
}

// 여러 편집창의 실제 사용 순서를 같은 원자적 순번으로 기록합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_next_sequence(output: *mut i64) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = next_sequence()?;
        }
        Ok(())
    })
}

// 캐시와 회수 등록이 동일한 전역 순번을 사용하도록 공통 연산을 제공합니다.
pub(crate) fn next_sequence() -> Result<i64, i32> {
    USE_SEQUENCE
        .try_update(Ordering::Relaxed, Ordering::Relaxed, |value| {
            value.checked_add(1)
        })
        .map(|previous| previous + 1)
        .map_err(|_| INVALID)
}

// 보호 여부·실사용 순서·창별 순환 순서로 회수 대상을 고릅니다.
fn choose(candidates: &[Candidate], last: i64, include_protected: bool) -> Option<usize> {
    candidates
        .iter()
        .enumerate()
        .filter(|(_, candidate)| include_protected || candidate.protected == 0)
        .min_by_key(|(_, candidate)| {
            (
                candidate.protected,
                candidate.sequence,
                candidate.id <= last,
                candidate.id,
            )
        })
        .map(|(index, _)| index)
}

// 호출 시점의 후보만 비교하며 실제 버퍼 반환 콜백은 잠금 밖의 호스트가 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_budget_choose(
    handle: *const BudgetHandle,
    candidates: *const Candidate,
    count: usize,
    include_protected: u32,
    output: *mut i64,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || !aligned(output)
            || include_protected > 1
            || count > isize::MAX as usize / size_of::<Candidate>()
            || (count > 0 && !aligned(candidates))
        {
            return Err(INVALID);
        }
        let candidates = if count == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(candidates, count) }
        };
        if candidates.iter().any(|candidate| {
            candidate.id <= 0
                || candidate.sequence < 0
                || candidate.protected > 1
                || candidate.reserved != 0
        }) {
            return Err(INVALID);
        }
        let last = unsafe { &*handle }
            .0
            .state
            .lock()
            .map_err(|_| INVALID)?
            .last_reclaimer;
        unsafe {
            *output =
                choose(candidates, last, include_protected != 0).map_or(-1, |index| index as i64);
        }
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 부모 핸들 소멸 후에도 예약 반환과 자식 예산의 소유권이 유효합니다.
    #[test]
    fn reservation_keeps_disposed_owners_alive() {
        let root = Budget::new(64, None);
        let child = Budget::new(64, Some(Arc::clone(&root)));
        let weak = Arc::downgrade(&root);
        let held = child.reserve(32, 0).unwrap().unwrap();
        drop(root);
        drop(child);
        assert_eq!(
            weak.upgrade().unwrap().state.lock().unwrap().snapshot.used,
            32
        );
        drop(held);
        assert!(weak.upgrade().is_none());
    }

    // 여러 자식의 동시 예약과 반환은 공통 상한을 넘지 않습니다.
    #[test]
    fn concurrent_children_charge_root_atomically() {
        let root = Budget::new(256, None);
        let children = [
            Budget::new(256, Some(Arc::clone(&root))),
            Budget::new(256, Some(Arc::clone(&root))),
        ];
        let held = std::thread::scope(|scope| {
            let workers: Vec<_> = (0..64)
                .map(|index| {
                    let child = &children[index % 2];
                    scope.spawn(move || child.reserve(8, 0).unwrap())
                })
                .collect();
            workers
                .into_iter()
                .filter_map(|worker| worker.join().unwrap())
                .collect::<Vec<_>>()
        });
        assert_eq!(held.len(), 32);
        assert_eq!(root.state.lock().unwrap().snapshot.used, 256);
        drop(held);
        assert_eq!(root.state.lock().unwrap().snapshot.used, 0);
        assert_eq!(root.state.lock().unwrap().snapshot.peak, 256);
    }
}
