use crate::{ALLOCATION, INVALID, PANIC};
use std::cell::Cell;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicI32, AtomicUsize, Ordering};
use std::sync::{Arc, Condvar, Mutex, OnceLock, mpsc};

thread_local! { static WORKER: Cell<bool> = const { Cell::new(false) }; }
static POOL: OnceLock<Result<Pool, i32>> = OnceLock::new();

#[derive(Clone, Copy)]
struct Task {
    context: usize,
    run: unsafe fn(usize),
}
struct Pool {
    sender: mpsc::SyncSender<Task>,
    count: usize,
    _workers: Vec<std::thread::JoinHandle<()>>,
}
impl Pool {
    // 제한된 큐와 최대 8개 상주 작업자를 만들며 일부 생성 실패도 완전히 정리합니다.
    fn create() -> Result<Self, i32> {
        let count = std::thread::available_parallelism()
            .map_or(1, |n| n.get())
            .min(8);
        let (sender, receiver) = mpsc::sync_channel::<Task>(count * 4);
        let receiver = Arc::new(Mutex::new(receiver));
        let mut workers = Vec::new();
        workers.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        for index in 0..count {
            let queue = receiver.clone();
            let worker = std::thread::Builder::new()
                .name(format!("EzShot 픽셀 작업자 {index}"))
                .spawn(move || {
                    WORKER.with(|value| value.set(true));
                    loop {
                        let next = queue
                            .lock()
                            .unwrap_or_else(std::sync::PoisonError::into_inner)
                            .recv();
                        let Ok(task) = next else {
                            break;
                        };
                        // 작업 등록자는 모든 콜백이 끝날 때까지 해당 문맥을 소유합니다.
                        unsafe {
                            (task.run)(task.context);
                        }
                    }
                });
            match worker {
                Ok(worker) => workers.push(worker),
                Err(_) => {
                    drop(sender);
                    for worker in workers {
                        let _ = worker.join();
                    }
                    return Err(ALLOCATION);
                }
            }
        }
        Ok(Self {
            sender,
            count,
            _workers: workers,
        })
    }
}

struct Batch<F> {
    action: F,
    next: AtomicUsize,
    remaining: AtomicUsize,
    error: AtomicI32,
    count: usize,
    chunk: usize,
    lock: Mutex<()>,
    done: Condvar,
}
impl<F: Fn(usize) -> Result<(), i32> + Sync> Batch<F> {
    // 범위가 겹치지 않는 행 묶음을 배분하고 실패 이후에는 새 묶음을 시작하지 않습니다.
    fn work(&self) {
        let result = catch_unwind(AssertUnwindSafe(|| {
            while self.error.load(Ordering::Relaxed) == 0 {
                let start = self.next.fetch_add(self.chunk, Ordering::Relaxed);
                if start >= self.count {
                    break;
                }
                for index in start..start.saturating_add(self.chunk).min(self.count) {
                    (self.action)(index)?;
                }
            }
            Ok::<(), i32>(())
        }));
        let status = match result {
            Ok(Ok(())) => 0,
            Ok(Err(error)) => error,
            Err(_) => PANIC,
        };
        if status != 0 {
            let _ = self
                .error
                .compare_exchange(0, status, Ordering::Relaxed, Ordering::Relaxed);
        }
        self.complete(1);
    }

    // 완료 알림과 조건 확인에 같은 잠금을 사용해 마지막 알림이 유실되지 않게 합니다.
    fn complete(&self, count: usize) {
        let _lock = self
            .lock
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        if self.remaining.fetch_sub(count, Ordering::AcqRel) == count {
            self.done.notify_all();
        }
    }

    // 성공·취소·예외 모두에서 빌린 문맥을 반환하기 전에 등록한 작업의 종료를 기다립니다.
    fn wait(&self) -> Result<(), i32> {
        let mut lock = self
            .lock
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        while self.remaining.load(Ordering::Acquire) != 0 {
            lock = self
                .done
                .wait(lock)
                .unwrap_or_else(std::sync::PoisonError::into_inner);
        }
        let error = self.error.load(Ordering::Relaxed);
        if error == 0 { Ok(()) } else { Err(error) }
    }
}

// 등록자가 기다리는 동안만 살아 있는 행 작업 문맥을 같은 형식으로 복원합니다.
unsafe fn run_batch<F: Fn(usize) -> Result<(), i32> + Sync>(address: usize) {
    unsafe { &*(address as *const Batch<F>) }.work();
}

// 상주 풀의 모든 작업을 완료한 뒤 반환하며 중첩 호출은 같은 작업자에서 처리합니다.
pub(crate) fn rows<F: Fn(usize) -> Result<(), i32> + Send + Sync>(
    count: usize,
    action: F,
) -> Result<(), i32> {
    if count == 0 {
        return Ok(());
    }
    if count == 1 || WORKER.with(Cell::get) {
        for index in 0..count {
            action(index)?;
        }
        return Ok(());
    }
    let pool = POOL
        .get_or_init(Pool::create)
        .as_ref()
        .map_err(|status| *status)?;
    let jobs = count.min(pool.count);
    let batch = Batch {
        action,
        next: AtomicUsize::new(0),
        remaining: AtomicUsize::new(jobs),
        error: AtomicI32::new(0),
        count,
        chunk: (count / (jobs * 4)).max(1),
        lock: Mutex::new(()),
        done: Condvar::new(),
    };
    let task = Task {
        context: (&batch as *const Batch<F>) as usize,
        run: run_batch::<F>,
    };
    for index in 0..jobs {
        if pool.sender.send(task).is_err() {
            batch.error.store(PANIC, Ordering::Relaxed);
            batch.complete(jobs - index);
            break;
        }
    }
    batch.wait()
}

// 겹치지 않는 가변 행 슬라이스를 분배하고 모든 쓰기가 끝난 뒤 호출자에게 반환합니다.
pub(crate) fn rows_mut<F: Fn(usize, &mut [u8]) -> Result<(), i32> + Send + Sync>(
    pixels: &mut [u8],
    row_bytes: usize,
    action: F,
) -> Result<(), i32> {
    if row_bytes == 0 || !pixels.len().is_multiple_of(row_bytes) {
        return Err(INVALID);
    }
    let count = pixels.len() / row_bytes;
    let address = pixels.as_mut_ptr() as usize;
    rows(count, |row| {
        // 행 번호는 한 작업에만 배정되며 외부 버퍼의 독점 대여는 rows가 끝날 때까지 유지됩니다.
        let output = unsafe {
            std::slice::from_raw_parts_mut((address as *mut u8).add(row * row_bytes), row_bytes)
        };
        action(row, output)
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::CANCELLED;

    // 여러 호출이 겹쳐도 각 행은 한 번만 계산하고 같은 호출의 반환 뒤에는 쓰기가 남지 않습니다.
    #[test]
    fn concurrent_rows_finish_exactly_once() {
        std::thread::scope(|scope| {
            for _ in 0..12 {
                scope.spawn(|| {
                    let counters: Vec<_> = (0..4096).map(|_| AtomicUsize::new(0)).collect();
                    rows(counters.len(), |row| {
                        counters[row].fetch_add(1, Ordering::Relaxed);
                        Ok(())
                    })
                    .unwrap();
                    assert!(
                        counters
                            .iter()
                            .all(|counter| counter.load(Ordering::Relaxed) == 1)
                    );
                });
            }
        });
    }

    // 중첩 병렬 작업은 작업자 고갈로 교착되지 않고 호출 범위 안에서 끝납니다.
    #[test]
    fn nested_rows_do_not_deadlock() {
        let count = AtomicUsize::new(0);
        rows(32, |_| {
            rows(17, |_| {
                count.fetch_add(1, Ordering::Relaxed);
                Ok(())
            })
        })
        .unwrap();
        assert_eq!(count.load(Ordering::Relaxed), 32 * 17);
    }

    // 서로 다른 가변 행의 데이터가 섞이지 않으며 오류 뒤에도 풀을 재사용할 수 있습니다.
    #[test]
    fn disjoint_rows_and_error_reuse() {
        let mut pixels = vec![0; 256 * 16];
        rows_mut(&mut pixels, 16, |row, output| {
            output.fill(row as u8);
            Ok(())
        })
        .unwrap();
        assert!(
            pixels
                .chunks(16)
                .enumerate()
                .all(|(row, bytes)| bytes.iter().all(|b| *b == row as u8))
        );
        assert_eq!(rows(1024, |_| Err(CANCELLED)), Err(CANCELLED));
        assert_eq!(rows(10, |_| Ok(())), Ok(()));
    }
}
