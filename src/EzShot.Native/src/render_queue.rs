use crate::{ALLOCATION, INVALID, boundary};
use std::cmp::Reverse;
use std::collections::{BTreeSet, HashMap};
use std::sync::Mutex;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Request {
    pub id: u64,
    pub frame: i64,
    pub optional: u32,
    pub current: u32,
}

type Priority = (u8, i64, u64, u64);
struct Queue {
    maximum: usize,
    sequence: u64,
    next_id: u64,
    pending: HashMap<i64, u64>,
    frames: HashMap<u64, i64>,
    entries: HashMap<u64, Priority>,
    ordered: BTreeSet<Priority>,
}
pub struct QueueHandle(Mutex<Queue>);

impl Queue {
    // 실제 요청 수와 같은 상한을 가진 독립 대기열을 만듭니다.
    fn new(maximum: usize, sequence: u64) -> Self {
        Self {
            maximum,
            sequence,
            next_id: 0,
            pending: HashMap::new(),
            frames: HashMap::new(),
            entries: HashMap::new(),
            ordered: BTreeSet::new(),
        }
    }

    // 같은 작업의 기존 순서를 제거한 뒤 현재 화면·재생·앞쪽·뒤쪽 순서로 등록합니다.
    fn update(&mut self, request: Request, focus: i64) -> Result<(), i32> {
        if request.id == 0
            || request.frame < 0
            || focus < 0
            || request.optional > 1
            || request.current > 1
        {
            return Err(INVALID);
        }
        if !self.entries.contains_key(&request.id) {
            if self.entries.len() >= self.maximum {
                return Err(INVALID);
            }
            self.entries.try_reserve(1).map_err(|_| ALLOCATION)?;
        }
        let sequence = self.sequence.checked_add(1).ok_or(INVALID)?;
        let rank = if request.optional != 0 {
            if request.frame >= focus { 2 } else { 3 }
        } else if request.current != 0 {
            0
        } else {
            1
        };
        let distance = if rank == 3 {
            request.frame
        } else {
            (request.frame - focus).abs()
        };
        let priority = (rank, distance, sequence, request.id);
        if let Some(old) = self.entries.insert(request.id, priority) {
            self.ordered.remove(&old);
        }
        self.ordered.insert(priority);
        self.sequence = sequence;
        Ok(())
    }

    // 탐색 후 살아 있는 작업만 재구성하며 잘못된 입력은 기존 대기열을 변경하지 않습니다.
    fn rebuild(&mut self, requests: &[Request], focus: i64) -> Result<(), i32> {
        if requests.len() > self.maximum || focus < 0 {
            return Err(INVALID);
        }
        let mut next = Self::new(self.maximum, self.sequence);
        for &request in requests {
            if next.entries.contains_key(&request.id) {
                return Err(INVALID);
            }
            next.update(request, focus)?;
        }
        self.sequence = next.sequence;
        self.entries = next.entries;
        self.ordered = next.ordered;
        Ok(())
    }

    // 불변 계획 안에서는 프레임 번호로 중복 요청을 합치고 실행 중 요청도 등록부에 남깁니다.
    fn reserve(&mut self, frame: i64) -> Result<u64, i32> {
        if frame < 0 {
            return Err(INVALID);
        }
        if let Some(&id) = self.pending.get(&frame) {
            return Ok(id);
        }
        if self.pending.len() >= self.maximum {
            return Err(INVALID);
        }
        self.pending.try_reserve(1).map_err(|_| ALLOCATION)?;
        self.frames.try_reserve(1).map_err(|_| ALLOCATION)?;
        let id = self.next_id.checked_add(1).ok_or(INVALID)?;
        self.pending.insert(frame, id);
        self.frames.insert(id, frame);
        self.next_id = id;
        Ok(id)
    }

    // 완료·취소된 요청만 등록부에서 제거하여 늦은 취소가 새 요청에 영향을 주지 않게 합니다.
    fn release(&mut self, id: u64) {
        self.remove(id);
        if let Some(frame) = self.frames.remove(&id) {
            self.pending.remove(&frame);
        }
    }

    // 한 작업을 선택하면 조회 목록과 정렬 목록에서 함께 제거합니다.
    fn take(&mut self) -> u64 {
        let Some(priority) = self.ordered.pop_first() else {
            return 0;
        };
        self.entries.remove(&priority.3);
        priority.3
    }

    // 취소된 작업의 오래된 노드가 대기열에 남지 않게 즉시 제거합니다.
    fn remove(&mut self, id: u64) {
        if let Some(priority) = self.entries.remove(&id) {
            self.ordered.remove(&priority);
        }
    }

    // 필수 요청의 자리가 부족하면 가장 먼 선택 작업 하나만 제거합니다.
    fn take_farthest_optional(&mut self, focus: i64) -> u64 {
        let selected = self
            .ordered
            .iter()
            .filter(|priority| priority.0 >= 2)
            .min_by_key(|priority| {
                let distance = if priority.0 == 3 {
                    (focus - priority.1).abs()
                } else {
                    priority.1
                };
                (Reverse(distance), priority.2)
            })
            .map_or(0, |priority| priority.3);
        self.remove(selected);
        selected
    }

    // 실행 중 작업은 큐에 없으므로 예약된 선택 작업만 한 번에 분리합니다.
    fn remove_optional(&mut self, output: &mut [u64]) -> Result<usize, i32> {
        let count = self
            .ordered
            .iter()
            .filter(|priority| priority.0 >= 2)
            .count();
        if output.len() < count {
            return Err(INVALID);
        }
        for (index, priority) in self
            .ordered
            .iter()
            .filter(|priority| priority.0 >= 2)
            .enumerate()
        {
            output[index] = priority.3;
        }
        for &id in &output[..count] {
            self.remove(id);
        }
        Ok(count)
    }
}

// 구조체 포인터를 읽기 전에 널과 정렬을 확인합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 작업자별 대기열을 할당하고 독립 소유 핸들을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_create(
    maximum: u32,
    output: *mut *mut QueueHandle,
) -> i32 {
    boundary(|| {
        if !aligned(output) || maximum == 0 || maximum > 128 {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let pointer = unsafe { std::alloc::alloc(std::alloc::Layout::new::<QueueHandle>()) }
            .cast::<QueueHandle>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(QueueHandle(Mutex::new(Queue::new(maximum as usize, 0))));
            *output = pointer;
        }
        Ok(())
    })
}

// 호출자가 모두 반환한 대기열의 네이티브 메모리를 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_destroy(handle: *mut QueueHandle) -> i32 {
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

// 필수 승격과 현재 화면 요청 변경을 같은 작업의 순서에 반영합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_update(
    handle: *mut QueueHandle,
    request: *const Request,
    focus: i64,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(request) {
            return Err(INVALID);
        }
        let mut queue = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        queue.update(unsafe { *request }, focus)
    })
}

// 현재 포커스의 살아 있는 작업 배열을 동기 호출 동안만 읽어 재정렬합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_rebuild(
    handle: *mut QueueHandle,
    requests: *const Request,
    count: usize,
    focus: i64,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || count > 128 || (count != 0 && !aligned(requests)) {
            return Err(INVALID);
        }
        let inputs = if count == 0 {
            &[]
        } else {
            unsafe { std::slice::from_raw_parts(requests, count) }
        };
        let mut queue = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        queue.rebuild(inputs, focus)
    })
}

// 다음 작업의 식별자만 반환하고 실제 렌더·취소 콜백은 호스트에서 실행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_take(
    handle: *mut QueueHandle,
    output: *mut u64,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) {
            return Err(INVALID);
        }
        let mut queue = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        unsafe {
            *output = queue.take();
        }
        Ok(())
    })
}

// 예약에서 제거한 작업이 다시 선택되지 않도록 대기열에서도 제거합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_remove(handle: *mut QueueHandle, id: u64) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        unsafe { &*handle }
            .0
            .lock()
            .map_err(|_| INVALID)?
            .remove(id);
        Ok(())
    })
}

// 멀리 있는 선택 예약을 제거하고 호스트가 정리할 작업 식별자를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_make_room(
    handle: *mut QueueHandle,
    focus: i64,
    output: *mut u64,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || focus < 0 {
            return Err(INVALID);
        }
        let mut queue = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        unsafe {
            *output = queue.take_farthest_optional(focus);
        }
        Ok(())
    })
}

// 보류·탐색 시 실제 완료 객체를 정리할 선택 예약 식별자를 묶어서 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_remove_optional(
    handle: *mut QueueHandle,
    output: *mut u64,
    capacity: usize,
    written: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || !aligned(written)
            || capacity > 128
            || (capacity != 0 && !aligned(output))
        {
            return Err(INVALID);
        }
        let items = if capacity == 0 {
            &mut []
        } else {
            unsafe { std::slice::from_raw_parts_mut(output, capacity) }
        };
        let mut queue = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let count = queue.remove_optional(items)?;
        unsafe {
            *written = count;
        }
        Ok(())
    })
}

// 같은 프레임의 진행 중 요청을 조회하거나 새 요청의 독립 식별자를 등록합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_pending(
    handle: *mut QueueHandle,
    frame: i64,
    reserve: u32,
    output: *mut u64,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || frame < 0 || reserve > 1 {
            return Err(INVALID);
        }
        let mut queue = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let id = if reserve != 0 {
            queue.reserve(frame)?
        } else {
            queue.pending.get(&frame).copied().unwrap_or(0)
        };
        unsafe {
            *output = id;
        }
        Ok(())
    })
}

// 호스트의 마지막 작업 연결을 제거할 때 대기·진행 중 등록도 함께 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_render_queue_release(handle: *mut QueueHandle, id: u64) -> i32 {
    boundary(|| {
        if !aligned(handle) || id == 0 {
            return Err(INVALID);
        }
        unsafe { &*handle }
            .0
            .lock()
            .map_err(|_| INVALID)?
            .release(id);
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 반복 승격으로 노드를 늘리지 않고 현재 화면·재생·선행 순서를 유지합니다.
    #[test]
    fn repeated_promotions_stay_bounded_and_keep_required_order() {
        let mut queue = Queue::new(4, 0);
        let request = |id, frame, optional, current| Request {
            id,
            frame,
            optional,
            current,
        };
        queue.update(request(1, 49, 1, 0), 50).unwrap();
        queue.update(request(2, 51, 1, 0), 50).unwrap();
        queue.update(request(3, 52, 0, 0), 50).unwrap();
        for _ in 0..10_000 {
            queue.update(request(4, 80, 0, 1), 50).unwrap();
        }
        assert_eq!(queue.entries.len(), 4);
        assert_eq!(queue.ordered.len(), 4);
        assert_eq!(
            [
                queue.take(),
                queue.take(),
                queue.take(),
                queue.take(),
                queue.take()
            ],
            [4, 3, 2, 1, 0]
        );
    }

    // 잘못된 재구성이 기존 요청을 잃지 않게 하고 현재 요청 취소는 순서만 낮춥니다.
    #[test]
    fn invalid_rebuild_preserves_jobs_and_demotion_keeps_shared_playback() {
        let mut queue = Queue::new(3, 0);
        let request = |id, frame, current| Request {
            id,
            frame,
            optional: 0,
            current,
        };
        queue
            .rebuild(&[request(1, 2, 1), request(2, 3, 0)], 0)
            .unwrap();
        assert!(
            queue
                .rebuild(&[request(3, 5, 0), request(3, 8, 0)], 0)
                .is_err()
        );
        queue.update(request(1, 8, 0), 0).unwrap();
        assert_eq!(queue.take(), 2);
        assert_eq!(queue.take(), 1);
        assert_eq!(queue.take(), 0);
    }

    // 필수 요청과 실행 중인 작업을 보존하며 먼 선택 예약과 보류 대상만 제거합니다.
    #[test]
    fn admission_and_pause_remove_only_queued_optional_work() {
        let mut queue = Queue::new(4, 0);
        let request = |id, frame, optional| Request {
            id,
            frame,
            optional,
            current: 0,
        };
        queue.update(request(1, 49, 1), 50).unwrap();
        queue.update(request(2, 80, 1), 50).unwrap();
        queue.update(request(3, 100, 0), 50).unwrap();
        assert_eq!(queue.take_farthest_optional(50), 2);
        let mut removed = [0; 4];
        assert!(queue.remove_optional(&mut []).is_err());
        assert_eq!(queue.remove_optional(&mut removed).unwrap(), 1);
        assert_eq!(removed[0], 1);
        assert_eq!(queue.take_farthest_optional(50), 0);
        assert_eq!(queue.take(), 3);
        queue.update(request(4, 51, 1), 50).unwrap();
        assert_eq!(queue.take(), 4);
        assert_eq!(queue.remove_optional(&mut removed).unwrap(), 0);
    }

    // 실행 시작·큐 재정렬 뒤에도 같은 프레임은 합쳐지고 이전 요청 반환은 새 요청을 지우지 않습니다.
    #[test]
    fn registry_survives_dispatch_and_rebuild_until_completion() {
        let mut queue = Queue::new(2, 0);
        let first = queue.reserve(10).unwrap();
        queue
            .update(
                Request {
                    id: first,
                    frame: 10,
                    optional: 0,
                    current: 1,
                },
                10,
            )
            .unwrap();
        assert_eq!(queue.take(), first);
        assert_eq!(queue.reserve(10).unwrap(), first);
        let second = queue.reserve(11).unwrap();
        queue
            .rebuild(
                &[Request {
                    id: second,
                    frame: 11,
                    optional: 1,
                    current: 0,
                }],
                10,
            )
            .unwrap();
        assert_eq!(queue.reserve(10).unwrap(), first);
        assert!(queue.reserve(12).is_err());
        queue.release(first);
        let replacement = queue.reserve(10).unwrap();
        assert_ne!(replacement, first);
        queue.release(first);
        assert_eq!(queue.reserve(10).unwrap(), replacement);
        assert_eq!(queue.take(), second);
        queue.release(second);
        queue.release(replacement);
        assert!(queue.pending.is_empty());
        assert!(queue.frames.is_empty());
    }
}
