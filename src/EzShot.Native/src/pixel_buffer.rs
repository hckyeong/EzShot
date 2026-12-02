use crate::{ALLOCATION, INVALID, boundary};
use std::alloc::{Layout, alloc, alloc_zeroed, dealloc};
use std::sync::Arc;
use windows::Win32::System::Memory::{
    MEM_COMMIT, MEM_RELEASE, MEM_RESERVE, PAGE_READWRITE, VirtualAlloc, VirtualFree,
};

const MAXIMUM_BYTES: usize = 256 * 1024 * 1024;
const VIRTUAL_THRESHOLD: usize = 64 * 1024;

struct Storage {
    pointer: usize,
    length: usize,
}

pub struct BufferHandle(Arc<Storage>);

impl Storage {
    // 큰 픽셀은 운영체제 페이지로, 작은 픽셀은 정렬된 힙으로 0 초기화해 할당합니다.
    fn new(length: usize) -> Result<Self, i32> {
        if length == 0 || length > MAXIMUM_BYTES {
            return Err(INVALID);
        }
        let pointer = if length >= VIRTUAL_THRESHOLD {
            unsafe { VirtualAlloc(None, length, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE) }
                .cast::<u8>()
        } else {
            let layout = Layout::from_size_align(length, 16).map_err(|_| INVALID)?;
            unsafe { alloc_zeroed(layout) }
        };
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        Ok(Self {
            pointer: pointer as usize,
            length,
        })
    }
}

impl Drop for Storage {
    // 마지막 공유 소유권이 끝나면 예약 주소와 실제 페이지를 함께 반환합니다.
    fn drop(&mut self) {
        if self.length >= VIRTUAL_THRESHOLD {
            // 생성 시 받은 기준 주소 전체를 반환하므로 부분 해제나 페이지 상태 추측이 없습니다.
            unsafe { VirtualFree(self.pointer as *mut _, 0, MEM_RELEASE) }
                .expect("픽셀 페이지 반환 실패");
        } else {
            let layout = Layout::from_size_align(self.length, 16).expect("검증된 픽셀 배치");
            unsafe {
                dealloc(self.pointer as *mut u8, layout);
            }
        }
    }
}

// 공유 소유 핸들 자체의 할당 실패도 원래 픽셀의 수명을 보존합니다.
fn into_handle(storage: Arc<Storage>) -> Result<*mut BufferHandle, i32> {
    let pointer = unsafe { alloc(Layout::new::<BufferHandle>()) }.cast::<BufferHandle>();
    if pointer.is_null() {
        return Err(ALLOCATION);
    }
    unsafe {
        pointer.write(BufferHandle(storage));
    }
    Ok(pointer)
}

// ABI 포인터는 정렬과 널 여부를 먼저 확인합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 픽셀 저장소와 고정 주소를 생성하며 실패 시 소유권을 남기지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pixel_buffer_create(
    length: usize,
    output: *mut *mut BufferHandle,
    pixels: *mut *mut u8,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(pixels) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
            *pixels = std::ptr::null_mut();
        }
        let storage = Arc::new(Storage::new(length)?);
        let data = storage.pointer as *mut u8;
        let handle = into_handle(storage)?;
        unsafe {
            *output = handle;
            *pixels = data;
        }
        Ok(())
    })
}

// 고정 요청마다 같은 픽셀의 독립 소유권을 만들며 데이터는 복사하지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pixel_buffer_clone(
    handle: *const BufferHandle,
    output: *mut *mut BufferHandle,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let clone = into_handle(Arc::clone(&unsafe { &*handle }.0))?;
        unsafe {
            *output = clone;
        }
        Ok(())
    })
}

// 읽기 고정이 남은 저장소를 렌더용 풀에서 다시 쓰지 못하도록 알립니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pixel_buffer_is_pinned(
    handle: *const BufferHandle,
    output: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = u32::from(Arc::strong_count(&(*handle).0) > 1);
        }
        Ok(())
    })
}

// 경쟁하는 반환 중 실제 마지막 소유자만 픽셀과 예산 반환을 확정합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_pixel_buffer_release(
    handle: *mut BufferHandle,
    freed: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(freed) {
            return Err(INVALID);
        }
        unsafe {
            *freed = 0;
        }
        let BufferHandle(storage) = *unsafe { Box::from_raw(handle) };
        if let Some(storage) = Arc::into_inner(storage) {
            drop(storage);
            unsafe {
                *freed = 1;
            }
        }
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use windows::Win32::System::Memory::{MEM_FREE, MEMORY_BASIC_INFORMATION, VirtualQuery};

    // 큰 프레임은 마지막 소유자 반환 직후 실제 가상 메모리 영역이 해제됩니다.
    #[test]
    fn final_owner_releases_operating_system_pages() {
        let storage = Arc::new(Storage::new(1024 * 1024).unwrap());
        let pointer = storage.pointer;
        unsafe {
            (pointer as *mut u8).write(71);
        }
        let first = into_handle(Arc::clone(&storage)).unwrap();
        let last = into_handle(storage).unwrap();
        let mut freed = 0;
        assert_eq!(unsafe { ezshot_pixel_buffer_release(first, &mut freed) }, 0);
        assert_eq!(freed, 0);
        assert_eq!(unsafe { (pointer as *const u8).read() }, 71);
        assert_eq!(unsafe { ezshot_pixel_buffer_release(last, &mut freed) }, 0);
        assert_eq!(freed, 1);
        let mut information = MEMORY_BASIC_INFORMATION::default();
        assert_ne!(
            unsafe {
                VirtualQuery(
                    Some(pointer as *const _),
                    &mut information,
                    size_of::<MEMORY_BASIC_INFORMATION>(),
                )
            },
            0
        );
        assert_eq!(information.State, MEM_FREE);
    }
}
