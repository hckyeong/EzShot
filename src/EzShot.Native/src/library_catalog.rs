use crate::{
    ALLOCATION, INVALID, boundary, library_files::same_path, placement_group::aligned,
    timeline_selection::Range,
};
use std::{
    collections::HashMap,
    ffi::OsString,
    os::windows::ffi::{OsStrExt, OsStringExt},
    path::{Path, PathBuf},
    sync::Mutex,
};

type Id = [u8; 16];
#[repr(C)]
#[derive(Clone, Copy)]
pub struct Identity {
    pub bytes: Id,
}
const REMOVED: u32 = 1;
const DELETED: u32 = 2;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Input {
    pub id: Id,
    pub ownership: i32,
    pub flags: u32,
    pub audio_kind: i32,
    pub video_start: u32,
    pub video_length: u32,
    pub audio_start: u32,
    pub audio_length: u32,
}

struct Asset {
    id: Id,
    ownership: i32,
    flags: u32,
    audio_kind: i32,
    video: PathBuf,
    audio: Option<PathBuf>,
}
#[derive(Default)]
struct Snapshot {
    assets: Vec<Asset>,
    index: HashMap<Id, usize>,
}
#[derive(Default)]
struct State {
    snapshot: Snapshot,
    leases: HashMap<Id, i32>,
}
pub struct Catalog(Mutex<State>);
pub struct Prepared(Mutex<Option<Snapshot>>);

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Choice {
    pub id: Id,
    pub index: i32,
    pub flags: u32,
}
pub struct Plan(Vec<Choice>);

// 문자열 묶음 안의 경로 범위를 검증하고 Windows UTF-16을 그대로 보존합니다.
fn path(text: &[u16], start: u32, length: u32) -> Result<PathBuf, i32> {
    let end = (start as usize)
        .checked_add(length as usize)
        .ok_or(INVALID)?;
    let value = text.get(start as usize..end).ok_or(INVALID)?;
    if value.is_empty() || value.contains(&0) {
        return Err(INVALID);
    }
    let path = PathBuf::from(OsString::from_wide(value));
    if !path.is_absolute() {
        return Err(INVALID);
    }
    Ok(path)
}

impl Asset {
    // 영상·별도 오디오 경로를 순서대로 열거합니다.
    fn paths(&self) -> impl Iterator<Item = &PathBuf> {
        std::iter::once(&self.video).chain(self.audio.iter())
    }
    // 영구 삭제 상태와 실제 파일 존재를 함께 판정합니다.
    fn available(&self) -> bool {
        self.flags & DELETED == 0
            && self.video.is_file()
            && (self.audio_kind != 2 || self.audio.as_ref().is_some_and(|path| path.is_file()))
    }
    // 복구 기록이나 다른 항목의 어느 파일과도 겹치는지 확인합니다.
    fn shares(&self, video: &Path, audio: Option<&Path>) -> bool {
        self.paths()
            .any(|path| same_path(path, video) || audio.is_some_and(|audio| same_path(path, audio)))
    }
}

impl Snapshot {
    // 새 목록과 식별자 색인을 완전히 준비한 뒤에만 공개 상태로 사용할 수 있게 합니다.
    fn prepare(inputs: &[Input], text: &[u16]) -> Result<Self, i32> {
        if inputs.len() > i32::MAX as usize {
            return Err(INVALID);
        }
        let mut assets = Vec::new();
        let mut index = HashMap::new();
        assets
            .try_reserve_exact(inputs.len())
            .map_err(|_| ALLOCATION)?;
        index.try_reserve(inputs.len()).map_err(|_| ALLOCATION)?;
        for input in inputs {
            if input.flags > 3
                || !(0..=1).contains(&input.ownership)
                || !(0..=2).contains(&input.audio_kind)
            {
                return Err(INVALID);
            }
            if index.insert(input.id, assets.len()).is_some() {
                return Err(249);
            }
            assets.push(Asset {
                id: input.id,
                ownership: input.ownership,
                flags: input.flags,
                audio_kind: input.audio_kind,
                video: path(text, input.video_start, input.video_length)?,
                audio: if input.audio_length == 0 {
                    None
                } else {
                    Some(path(text, input.audio_start, input.audio_length)?)
                },
            });
        }
        Ok(Self { assets, index })
    }

    // 기존 목록 순서를 보존하며 삭제·제외·필터 결과만 만들어 현재 상태는 변경하지 않습니다.
    fn plan(&self, mode: u32, id: Id) -> Result<(Plan, i32), i32> {
        if mode > 6 {
            return Err(INVALID);
        }
        let target = self.index.get(&id).copied();
        if mode < 2 {
            let Some(index) = target else {
                return Ok((Plan(vec![]), -1));
            };
            let asset = &self.assets[index];
            if asset.flags & REMOVED != 0 {
                return Ok((Plan(vec![]), -1));
            }
            if mode == 0 && asset.ownership != 1 {
                return Err(240);
            }
            if mode == 1 && asset.available() {
                return Err(241);
            }
        }
        let mut choices = Vec::new();
        choices
            .try_reserve(self.assets.len())
            .map_err(|_| ALLOCATION)?;
        for (index, asset) in self.assets.iter().enumerate() {
            let selected = asset.id == id;
            let include = match mode {
                2 => !selected,
                4 => asset.ownership == 0 && asset.flags & DELETED == 0,
                5 => asset.flags & DELETED != 0,
                6 => {
                    asset.flags & DELETED != 0
                        || (asset.ownership == 1 && asset.flags & REMOVED != 0)
                }
                _ => true,
            };
            if !include {
                continue;
            }
            let flags = if selected && mode < 2 {
                asset.flags | REMOVED
            } else if selected && mode == 3 {
                asset.flags | REMOVED | DELETED
            } else {
                asset.flags
            };
            choices.push(Choice {
                id: asset.id,
                index: index as i32,
                flags,
            });
        }
        Ok((Plan(choices), target.map_or(-1, |index| index as i32)))
    }
}

impl State {
    // 사용권 발급·삭제 예약·전체 세션 예약을 같은 잠금 안에서 원자적으로 결정합니다.
    fn lease(&mut self, mode: u32, id: Id, flags: u32) -> Result<i32, i32> {
        match mode {
            0 => {
                let asset = self
                    .snapshot
                    .index
                    .get(&id)
                    .map(|&index| &self.snapshot.assets[index]);
                if asset.is_none_or(|asset| {
                    asset.flags & DELETED != 0
                        || (asset.ownership == 1 && asset.flags & REMOVED != 0)
                }) || self.leases.get(&id).is_some_and(|&count| count < 0)
                {
                    return Err(244);
                }
                self.leases.try_reserve(1).map_err(|_| ALLOCATION)?;
                let count = self.leases.entry(id).or_default();
                *count = count.wrapping_add(1);
                Ok(*count)
            }
            1 => {
                if let Some(count) = self.leases.get_mut(&id) {
                    *count = count.wrapping_sub(1);
                    if *count == 0 {
                        self.leases.remove(&id);
                    }
                }
                Ok(0)
            }
            2 => {
                let Some(&index) = self.snapshot.index.get(&id) else {
                    return Ok(-1);
                };
                let asset = &self.snapshot.assets[index];
                if asset.flags & DELETED != 0 {
                    return Ok(-1);
                }
                if flags & 1 != 0 && asset.ownership != 0 {
                    return Err(242);
                }
                if flags & 2 != 0 || self.leases.contains_key(&id) {
                    return Err(243);
                }
                self.leases.try_reserve(1).map_err(|_| ALLOCATION)?;
                self.leases.insert(id, -1);
                Ok(index as i32)
            }
            3 => {
                self.leases.remove(&id);
                Ok(0)
            }
            4 => {
                if !self.leases.is_empty() {
                    return Err(245);
                }
                self.leases
                    .try_reserve(self.snapshot.assets.len())
                    .map_err(|_| ALLOCATION)?;
                for asset in &self.snapshot.assets {
                    self.leases.insert(asset.id, -1);
                }
                Ok(0)
            }
            5 => {
                self.leases.retain(|_, value| *value >= 0);
                Ok(0)
            }
            _ => Err(INVALID),
        }
    }
}

// 목록과 사용권을 소유할 빈 네이티브 상태를 생성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_create(output: *mut *mut Catalog) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = Box::into_raw(Box::new(Catalog(Mutex::new(State::default()))));
        }
        Ok(())
    })
}

// 호출자 데이터의 복사·색인 준비 실패가 현재 목록에 영향을 주지 않게 합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_prepare(
    input: Range<Input>,
    text: Range<u16>,
    output: *mut *mut Prepared,
) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let snapshot = Snapshot::prepare(unsafe { input.read()? }, unsafe { text.read()? })?;
        unsafe {
            *output = Box::into_raw(Box::new(Prepared(Mutex::new(Some(snapshot)))));
        }
        Ok(())
    })
}

// 디스크 저장이 성공한 뒤 준비된 목록으로 교체하며 기존 사용권은 그대로 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_publish(
    handle: *const Catalog,
    prepared: *const Prepared,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(prepared) {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let mut prepared = unsafe { &*prepared }.0.lock().map_err(|_| INVALID)?;
        state.snapshot = prepared.take().ok_or(INVALID)?;
        Ok(())
    })
}

// 준비 상태를 사용했는지와 무관하게 남은 메모리를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_prepared_destroy(handle: *mut Prepared) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}

// 목록과 사용권 상태의 최종 소유권을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_destroy(handle: *mut Catalog) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}

// 짧은 잠금 구간에서 사용권과 삭제 예약의 충돌을 처리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_lease(
    handle: *const Catalog,
    mode: u32,
    id: Identity,
    flags: u32,
    output: *mut i32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || flags > 3 {
            return Err(INVALID);
        }
        let value = unsafe { &*handle }
            .0
            .lock()
            .map_err(|_| INVALID)?
            .lease(mode, id.bytes, flags)?;
        unsafe {
            *output = value;
        }
        Ok(())
    })
}

// 조회 또는 편집 계획은 식별자를 포함한 독립 결과로 반환하여 게시 경쟁과 분리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_plan(
    handle: *const Catalog,
    mode: u32,
    id: Identity,
    output: *mut *mut Plan,
    length: *mut usize,
    target: *mut i32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || !aligned(length) || !aligned(target) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
            *length = 0;
            *target = -1;
        }
        let (plan, index) = unsafe { &*handle }
            .0
            .lock()
            .map_err(|_| INVALID)?
            .snapshot
            .plan(mode, id.bytes)?;
        unsafe {
            *length = plan.0.len();
            *target = index;
            *output = Box::into_raw(Box::new(plan));
        }
        Ok(())
    })
}

// 독립 계획을 호출자가 준비한 고정 배열에 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_plan_copy(
    handle: *const Plan,
    output: *mut Choice,
    length: usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        let plan = unsafe { &*handle };
        if length != plan.0.len() || (length != 0 && !aligned(output)) {
            return Err(INVALID);
        }
        if length != 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(plan.0.as_ptr(), output, length);
            }
        }
        Ok(())
    })
}

// 임시 계획 배열을 최종 소유자가 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_plan_destroy(handle: *mut Plan) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        unsafe {
            drop(Box::from_raw(handle));
        }
        Ok(())
    })
}

// 등록·경로 공유·복구 판단을 저장된 식별자 색인과 목록 상태로 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_query(
    handle: *const Catalog,
    kind: u32,
    id: Identity,
    video: Range<u16>,
    audio: Range<u16>,
    output: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || kind > 6 {
            return Err(INVALID);
        }
        let id = id.bytes;
        let video = if kind >= 3 {
            Some(path(
                unsafe { video.read()? },
                0,
                video.length.try_into().map_err(|_| INVALID)?,
            )?)
        } else {
            None
        };
        let audio = if kind >= 3 && audio.length != 0 {
            Some(path(
                unsafe { audio.read()? },
                0,
                audio.length.try_into().map_err(|_| INVALID)?,
            )?)
        } else {
            None
        };
        let state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let index = state.snapshot.index.get(&id);
        let value = match kind {
            0 => {
                if index.is_some() {
                    return Err(247);
                }
                false
            }
            1 => index.is_some_and(|&index| state.snapshot.assets[index].flags & REMOVED == 0),
            2 => index.is_some(),
            _ => state.snapshot.assets.iter().any(|asset| {
                let allowed = match kind {
                    3 => asset.id != id && asset.flags & DELETED == 0,
                    5 => asset.flags & DELETED == 0,
                    6 => asset.id != id,
                    _ => true,
                };
                allowed
                    && ((kind == 5 && asset.id == id)
                        || asset.shares(video.as_ref().unwrap(), audio.as_deref()))
            }),
        };
        unsafe {
            *output = u32::from(value);
        }
        Ok(())
    })
}

// 관리 원본의 실제 길이는 경로 중복을 제거한 뒤 잠금 밖에서 합산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_library_catalog_storage_bytes(
    handle: *const Catalog,
    output: *mut i64,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) {
            return Err(INVALID);
        }
        let mut paths = {
            let state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
            state
                .snapshot
                .assets
                .iter()
                .filter(|asset| asset.ownership == 0)
                .flat_map(|asset| asset.paths())
                .map(|path| {
                    (
                        path.as_os_str().encode_wide().collect::<Vec<_>>(),
                        path.clone(),
                    )
                })
                .collect::<Vec<_>>()
        };
        let mut valid = true;
        paths.sort_by(|a, b| {
            match unsafe { windows::Win32::Globalization::CompareStringOrdinal(&a.0, &b.0, true) }.0
            {
                1 => std::cmp::Ordering::Less,
                2 => std::cmp::Ordering::Equal,
                3 => std::cmp::Ordering::Greater,
                _ => {
                    valid = false;
                    std::cmp::Ordering::Equal
                }
            }
        });
        if !valid {
            return Err(INVALID);
        }
        paths.dedup_by(|a, b| unsafe { windows::Win32::Globalization::CompareStringOrdinal(&a.0, &b.0, true) }.0 == 2);
        let mut total = 0i64;
        for (_, path) in paths {
            if let Ok(info) = std::fs::metadata(&path)
                && info.is_file()
            {
                total = total
                    .checked_add(info.len().try_into().map_err(|_| 250)?)
                    .ok_or(250)?;
            }
        }
        unsafe {
            *output = total;
        }
        Ok(())
    })
}
