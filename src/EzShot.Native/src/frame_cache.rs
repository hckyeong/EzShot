use crate::{ALLOCATION, INVALID, boundary, memory_budget::next_sequence};
use std::collections::{BTreeMap, BTreeSet, HashMap, VecDeque};
use std::sync::{Arc, Mutex};

const MAX_ENTRIES: usize = 262_144;
const MAX_PAGES: usize = 16_384;

#[repr(C)]
#[derive(Clone, Copy, Default, PartialEq, Eq, Hash)]
pub struct Identity {
    pub project: [u8; 16],
    pub profile: [i32; 5],
    pub reserved: u32,
}

#[repr(C)]
pub struct KeyInput {
    pub identity: Identity,
    pub frame: i64,
    pub token: *const u16,
    pub length: usize,
}

#[repr(C)]
pub struct SegmentInput {
    pub start: i64,
    pub end: i64,
    pub token: *const u16,
    pub length: usize,
    pub source_start: usize,
    pub source_count: usize,
}

#[repr(C)]
pub struct PlanInput {
    pub identity: Identity,
    pub total: i64,
    pub segments: *const SegmentInput,
    pub count: usize,
    pub sources: *const [u8; 16],
    pub source_count: usize,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Stats {
    pub revision: i64,
    pub hits: i64,
    pub misses: i64,
    pub leases: i64,
    pub count: i64,
    pub pages: i64,
    pub capacity: u32,
    pub closed: u32,
}

#[repr(C)]
#[derive(Default)]
pub struct ResultData {
    pub stats: Stats,
    pub entry: u64,
    pub buffer: u64,
    pub value: i64,
    pub flags: u32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Event {
    pub buffer: u64,
    pub frame: i64,
    pub kind: u32,
    pub reserved: u32,
}

#[repr(C)]
pub struct Command {
    pub kind: u32,
    pub flags: u32,
    pub a: i64,
    pub b: i64,
    pub c: i64,
    pub d: i64,
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
struct Slot {
    identity: Identity,
    frame: i64,
}

struct Content {
    token: Vec<u16>,
    sources: Vec<[u8; 16]>,
}
struct Segment {
    start: i64,
    end: i64,
    content: Arc<Content>,
}
struct Plan {
    identity: Identity,
    total: i64,
    bytes: i64,
    segments: Vec<Segment>,
}
struct Entry {
    slot: Slot,
    content: Arc<Content>,
    buffer: u64,
    references: i64,
    sequence: i64,
    rank: i64,
    retained: bool,
    active: bool,
}

#[derive(Default)]
struct Cache {
    entries: BTreeMap<u64, Entry>,
    slots: HashMap<Slot, Vec<u64>>,
    lru: BTreeSet<(i64, u64)>,
    timeline: BTreeSet<(i64, u64)>,
    stale: bool,
    pages: HashMap<i64, usize>,
    pool: Vec<(u64, i64)>,
    events: VecDeque<Event>,
    plan: Option<Plan>,
    window: (i64, i64),
    next_id: u64,
    stats: Stats,
}

pub struct CacheHandle(Mutex<Cache>);

// 호출 길이·주소 정렬을 확인한 뒤 호출 동안만 사용할 읽기 보기를 만듭니다.
unsafe fn input_slice<'a, T>(pointer: *const T, count: usize) -> Result<&'a [T], i32> {
    if count == 0 {
        return Ok(&[]);
    }
    if pointer.is_null()
        || !(pointer as usize).is_multiple_of(align_of::<T>())
        || count > isize::MAX as usize / size_of::<T>()
    {
        return Err(INVALID);
    }
    Ok(unsafe { std::slice::from_raw_parts(pointer, count) })
}

// 소유한 내용만 복사하고 할당 실패를 호출자에게 반환합니다.
fn copy_slice<T: Copy>(source: &[T]) -> Result<Vec<T>, i32> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(source.len())
        .map_err(|_| ALLOCATION)?;
    result.extend_from_slice(source);
    Ok(result)
}

impl Plan {
    // 불변 구간과 원본 식별자를 검증한 뒤 호출자 메모리에서 독립시킵니다.
    unsafe fn read(input: &PlanInput) -> Result<Self, i32> {
        let profile = input.identity.profile;
        let bytes = i64::from(profile[0])
            .checked_mul(i64::from(profile[1]))
            .and_then(|v| v.checked_mul(4))
            .ok_or(INVALID)?;
        if input.total <= 0
            || input.identity.reserved != 0
            || profile[..4].iter().any(|v| *v <= 0)
            || ![1, 2, 4, 8].contains(&profile[4])
            || bytes > 256 * 1024 * 1024
        {
            return Err(INVALID);
        }
        let sources = unsafe { input_slice(input.sources, input.source_count)? };
        let inputs = unsafe { input_slice(input.segments, input.count)? };
        let mut segments = Vec::new();
        segments
            .try_reserve_exact(inputs.len())
            .map_err(|_| ALLOCATION)?;
        let mut end = 0;
        for segment in inputs {
            if segment.start != end || segment.end <= segment.start || segment.end > input.total {
                return Err(INVALID);
            }
            let source_end = segment
                .source_start
                .checked_add(segment.source_count)
                .ok_or(INVALID)?;
            let selected = sources
                .get(segment.source_start..source_end)
                .ok_or(INVALID)?;
            let token = copy_slice(unsafe { input_slice(segment.token, segment.length)? })?;
            segments.push(Segment {
                start: segment.start,
                end: segment.end,
                content: Arc::new(Content {
                    token,
                    sources: copy_slice(selected)?,
                }),
            });
            end = segment.end;
        }
        if end != input.total {
            return Err(INVALID);
        }
        Ok(Self {
            identity: input.identity,
            total: input.total,
            bytes,
            segments,
        })
    }

    // 프레임의 현재 구간을 이진 검색하고 해시가 아닌 전체 내용으로 비교합니다.
    fn content(&self, slot: Slot, token: &[u16]) -> Option<&Arc<Content>> {
        if slot.identity != self.identity || slot.frame < 0 || slot.frame >= self.total {
            return None;
        }
        let index = self
            .segments
            .partition_point(|segment| segment.end <= slot.frame);
        self.segments
            .get(index)
            .filter(|segment| segment.start <= slot.frame && segment.content.token == token)
            .map(|segment| &segment.content)
    }
}

impl Cache {
    // 현재 지표는 읽기만 하며 사용 순서와 적중 통계를 바꾸지 않습니다.
    fn snapshot(&self) -> Stats {
        Stats {
            pages: self.pages.len() as i64,
            capacity: u32::from(self.has_capacity()),
            ..self.stats
        }
    }

    // 희소 페이지 상한과 회수 가능한 과거 프레임을 함께 고려합니다.
    fn has_capacity(&self) -> bool {
        self.stats.closed == 0
            && self.pages.len() < MAX_PAGES
            && (self.stats.count < MAX_ENTRIES as i64
                || self
                    .entries
                    .values()
                    .any(|entry| entry.retained && !entry.active && entry.references == 0))
    }

    // 같은 프레임의 편집 이력들을 전체 내용 서술자로 구분합니다.
    fn find(&self, slot: Slot, token: &[u16]) -> Option<u64> {
        self.slots.get(&slot)?.iter().copied().find(|id| {
            self.entries
                .get(id)
                .is_some_and(|entry| entry.content.token == token)
        })
    }

    // 호스트는 이벤트에 따라 픽셀 소유권과 표시용 네이티브 인덱스만 연결합니다.
    fn event(&mut self, kind: u32, buffer: u64, frame: i64) {
        self.events.push_back(Event {
            kind,
            buffer,
            frame,
            reserved: 0,
        });
    }

    // 현재 완성 프레임만 페이지 수와 표시 인덱스에 등록합니다.
    fn add_index(&mut self, frame: i64) {
        *self.pages.entry(frame >> 12).or_insert(0) += 1;
        self.event(2, 0, frame);
    }

    // 과거 키를 회수할 때 현재 프레임의 표시까지 지우지 않도록 활성 항목만 제거합니다.
    fn remove_index(&mut self, frame: i64) {
        let page = frame >> 12;
        if let Some(count) = self.pages.get_mut(&page) {
            *count -= 1;
            if *count == 0 {
                self.pages.remove(&page);
            }
        }
        self.event(3, 0, frame);
    }

    // 조회에서 즉시 제외하되 살아 있는 읽기 임대의 픽셀은 보존합니다.
    fn remove(&mut self, id: u64, recycle: bool) {
        let Some(mut entry) = self.entries.remove(&id) else {
            return;
        };
        if entry.retained {
            if let Some(ids) = self.slots.get_mut(&entry.slot) {
                ids.retain(|value| *value != id);
                if ids.is_empty() {
                    self.slots.remove(&entry.slot);
                }
            }
            self.lru.remove(&(entry.rank, id));
            self.timeline.remove(&(entry.slot.frame, id));
            if entry.active {
                self.remove_index(entry.slot.frame);
            }
            self.stats.count -= 1;
            self.stats.revision += 1;
            entry.retained = false;
        }
        if entry.references == 0 {
            self.event(u32::from(recycle), entry.buffer, 0);
        } else {
            self.entries.insert(id, entry);
        }
    }

    // 조회·복제는 같은 픽셀을 고정하고 실제 조회만 전역 사용 순서를 갱신합니다.
    fn acquire(&mut self, id: u64, access: bool) -> Result<ResultData, i32> {
        let sequence = if access { next_sequence()? } else { 0 };
        let entry = self.entries.get_mut(&id).ok_or(INVALID)?;
        entry.references = entry.references.checked_add(1).ok_or(INVALID)?;
        self.stats.leases = self.stats.leases.checked_add(1).ok_or(INVALID)?;
        if access {
            self.stats.hits += 1;
            if entry.retained {
                self.lru.remove(&(entry.rank, id));
                self.lru.insert((sequence, id));
            }
            entry.rank = sequence;
            entry.sequence = sequence;
        }
        Ok(ResultData {
            entry: id,
            buffer: entry.buffer,
            ..ResultData::default()
        })
    }

    // 보호 구간보다 과거 편집본과 사용하지 않은 프레임을 먼저 회수합니다.
    fn candidate(&self, protected: bool) -> Option<u64> {
        if !protected {
            for &(_, id) in &self.lru {
                let entry = &self.entries[&id];
                if entry.references == 0 && !entry.active {
                    return Some(id);
                }
            }
        }
        self.lru.iter().find_map(|&(_, id)| {
            let entry = &self.entries[&id];
            let inside = entry.slot.frame >= self.window.0 && entry.slot.frame < self.window.1;
            (entry.references == 0 && entry.active && inside == protected).then_some(id)
        })
    }

    // 버려진 편집본, 재생 위치보다 앞선 시간의 가장 이른 프레임, 대상보다 먼 뒤쪽 프레임 순으로 하나를 회수합니다.
    fn reclaim_timeline(&mut self, focus: i64, target: i64, required: bool) -> bool {
        if !self.pool.is_empty() {
            self.clear_pool();
            return true;
        }
        let mut found = None;
        if self.stale {
            let mut remaining = false;
            for &(_, id) in &self.lru {
                let entry = &self.entries[&id];
                if !entry.active {
                    remaining = true;
                    if entry.references == 0 {
                        found = Some(id);
                        break;
                    }
                }
            }
            self.stale = remaining;
        }
        // 재생 위치 뒤쪽을 채우는 선행 프레임은 이미 준비된 앞쪽 구간을 밀어내지 않습니다.
        if found.is_none() && target >= focus {
            let free = |&&(_, id): &&(i64, u64)| {
                self.entries
                    .get(&id)
                    .is_some_and(|entry| entry.active && entry.references == 0)
            };
            found = self
                .timeline
                .range(..(focus, 0))
                .find(free)
                .or_else(|| {
                    self.timeline
                        .range((target.saturating_add(1), 0)..)
                        .rev()
                        .find(free)
                })
                .map(|&(_, id)| id);
        }
        if found.is_none() && required {
            found = self.candidate(false).or_else(|| self.candidate(true));
        }
        if let Some(id) = found {
            self.remove(id, false);
        }
        found.is_some()
    }

    // 사용하지 않는 풀의 실제 픽셀 소유권을 모두 반환합니다.
    fn clear_pool(&mut self) {
        while let Some((buffer, _)) = self.pool.pop() {
            self.event(0, buffer, 0);
        }
    }

    // 변경된 계획의 유효성을 다시 계산하며 실행 취소용 과거 픽셀은 남깁니다.
    fn apply(&mut self, plan: Plan) -> Result<(), i32> {
        if self.stats.closed != 0 {
            return Err(INVALID);
        }
        self.events
            .try_reserve(self.entries.len().saturating_mul(2).saturating_add(4))
            .map_err(|_| ALLOCATION)?;
        self.pages = HashMap::new();
        self.event(4, 0, 0);
        self.stats.revision += 1;
        self.stale = true;
        let ids: Vec<_> = self
            .entries
            .iter()
            .filter_map(|(&id, entry)| entry.retained.then_some(id))
            .collect();
        for id in ids {
            let entry = self.entries.get_mut(&id).ok_or(INVALID)?;
            entry.active = plan.content(entry.slot, &entry.content.token).is_some();
            if !entry.active {
                continue;
            }
            let frame = entry.slot.frame;
            if self.pages.len() >= MAX_PAGES && !self.pages.contains_key(&(frame >> 12)) {
                entry.active = false;
                self.remove(id, false);
            } else {
                self.add_index(frame);
            }
        }
        let old = std::mem::take(&mut self.pool);
        for value in old {
            if value.1 == plan.bytes {
                self.pool.push(value);
            } else {
                self.event(0, value.0, 0);
            }
        }
        self.plan = Some(plan);
        Ok(())
    }

    // 중복 결과는 기존 저장소를 공유하고 유효한 새 결과만 완성 목록에 보관합니다.
    fn publish(&mut self, slot: Slot, token: &[u16], buffer: u64) -> Result<ResultData, i32> {
        if self.stats.closed != 0 || buffer == 0 {
            return Err(INVALID);
        }
        if let Some(id) = self.find(slot, token) {
            self.event(1, buffer, 0);
            return self.acquire(id, false);
        }
        while self.stats.count >= MAX_ENTRIES as i64 {
            let old = self.lru.iter().find_map(|&(_, id)| {
                let entry = &self.entries[&id];
                (!entry.active && entry.references == 0).then_some(id)
            });
            if let Some(id) = old {
                self.remove(id, false);
            } else {
                break;
            }
        }
        let valid = self
            .plan
            .as_ref()
            .and_then(|plan| plan.content(slot, token))
            .cloned();
        let retained = valid.is_some() && self.has_capacity();
        self.next_id = self
            .next_id
            .checked_add(1)
            .filter(|id| *id <= i64::MAX as u64)
            .ok_or(INVALID)?;
        let id = self.next_id;
        let rank = -(id as i64);
        let content = valid.clone().unwrap_or_else(|| {
            Arc::new(Content {
                token: Vec::new(),
                sources: Vec::new(),
            })
        });
        if retained {
            self.slots.try_reserve(1).map_err(|_| ALLOCATION)?;
            let ids = self.slots.entry(slot).or_default();
            ids.try_reserve(1).map_err(|_| ALLOCATION)?;
            ids.push(id);
            self.lru.insert((rank, id));
            self.timeline.insert((slot.frame, id));
            self.add_index(slot.frame);
            self.stats.count += 1;
            self.stats.revision += 1;
        }
        self.entries.insert(
            id,
            Entry {
                slot,
                content,
                buffer,
                references: 0,
                sequence: 0,
                rank,
                retained,
                active: valid.is_some(),
            },
        );
        self.acquire(id, false)
    }

    // 캐시 상태 전이를 직렬화하고 픽셀 해제는 반환 이벤트로 잠금 밖에 전달합니다.
    unsafe fn execute(
        &mut self,
        command: &Command,
        key: Option<&KeyInput>,
    ) -> Result<ResultData, i32> {
        let count = if [1, 2, 9, 13, 14].contains(&command.kind) {
            self.entries.len().saturating_mul(2).saturating_add(4)
        } else {
            8
        };
        self.events.try_reserve(count).map_err(|_| ALLOCATION)?;
        let mut result = ResultData::default();
        match command.kind {
            0 => {}
            1 => {
                if self.stats.closed != 0 {
                    return Err(INVALID);
                }
                self.plan = None;
                self.pages.clear();
                self.stats.revision += 1;
                self.stale = true;
                self.event(4, 0, 0);
                for entry in self.entries.values_mut() {
                    entry.active = false;
                }
            }
            2 | 14 => {
                self.plan = None;
                self.stats.revision += 1;
                if command.kind == 14 {
                    self.stats.closed = 1;
                }
                let ids: Vec<_> = self
                    .entries
                    .iter()
                    .filter_map(|(&id, entry)| entry.retained.then_some(id))
                    .collect();
                for id in ids {
                    self.remove(id, false);
                }
                self.clear_pool();
                if self.stats.closed != 0 {
                    self.slots = HashMap::new();
                    self.pages = HashMap::new();
                }
            }
            3 => self.window = (command.a, command.b),
            4..=6 => {
                let key = key.ok_or(INVALID)?;
                let slot = Slot {
                    identity: key.identity,
                    frame: key.frame,
                };
                let token = unsafe { input_slice(key.token, key.length)? };
                if command.kind == 4 {
                    result.flags = u32::from(
                        self.stats.closed == 0
                            && self
                                .plan
                                .as_ref()
                                .and_then(|plan| plan.content(slot, token))
                                .is_some()
                            && self.find(slot, token).is_some(),
                    );
                } else if command.kind == 6 {
                    result = self.publish(slot, token, command.a as u64)?;
                } else {
                    if self.stats.closed != 0 {
                        return Err(INVALID);
                    }
                    if let Some(id) = self.find(slot, token) {
                        result = self.acquire(id, command.flags != 0)?;
                    } else if command.flags != 0 {
                        self.stats.misses += 1;
                    }
                }
            }
            7 => {
                let id = command.a as u64;
                if !self
                    .entries
                    .get(&id)
                    .is_some_and(|entry| entry.references > 0)
                {
                    return Err(INVALID);
                }
                result = self.acquire(id, false)?;
            }
            8 => {
                let id = command.a as u64;
                let entry = self.entries.get_mut(&id).ok_or(INVALID)?;
                if entry.references <= 0 {
                    return Err(INVALID);
                }
                entry.references -= 1;
                self.stats.leases -= 1;
                if entry.references == 0 && !entry.retained {
                    self.remove(id, true);
                }
            }
            9 => {
                let source = key.ok_or(INVALID)?.identity.project;
                let ids: Vec<_> = self
                    .entries
                    .iter()
                    .filter_map(|(&id, entry)| {
                        (entry.retained && entry.content.sources.contains(&source)).then_some(id)
                    })
                    .collect();
                for id in ids {
                    self.remove(id, false);
                }
            }
            10 => {
                if !self.pool.is_empty() {
                    result.flags = 1;
                } else if let Some(id) = self.candidate(false).or_else(|| self.candidate(true)) {
                    let entry = &self.entries[&id];
                    result.entry = id;
                    result.value = entry.sequence;
                    result.flags = 1
                        | (u32::from(
                            entry.active
                                && entry.slot.frame >= self.window.0
                                && entry.slot.frame < self.window.1,
                        ) << 1);
                }
            }
            11 => {
                if !self.pool.is_empty() && command.a == 0 {
                    self.clear_pool();
                    result.flags = 1;
                } else if let Some(id) = self.candidate(false).or_else(|| self.candidate(true))
                    && self.entries[&id].sequence == command.a
                {
                    self.remove(id, false);
                    result.flags = 1;
                }
            }
            13 => {
                let ids: Vec<_> = self
                    .lru
                    .iter()
                    .filter_map(|&(_, id)| {
                        let entry = &self.entries[&id];
                        (entry.references == 0
                            && (!entry.active
                                || entry.slot.frame < self.window.0
                                || entry.slot.frame >= self.window.1))
                            .then_some(id)
                    })
                    .collect();
                for id in ids {
                    self.remove(id, true);
                }
            }
            15 => {
                if self.stats.closed != 0 {
                    return Err(INVALID);
                }
                if let Some(index) = self.pool.iter().rposition(|value| value.1 == command.a) {
                    result.buffer = self.pool.remove(index).0;
                }
            }
            16 => {
                if command.a <= 0 || command.b <= 0 {
                    return Err(INVALID);
                }
                if self.stats.closed != 0
                    || command.flags != 0
                    || self.pool.len() >= 2
                    || self.plan.as_ref().map(|plan| plan.bytes) != Some(command.b)
                {
                    self.event(0, command.a as u64, 0);
                } else {
                    self.pool.push((command.a as u64, command.b));
                }
            }
            17 => self.clear_pool(),
            18 => {
                if command.a <= 0 || command.b <= 0 || command.c < 0 || command.d < 0 {
                    return Err(INVALID);
                }
                if command.flags == 0 {
                    let protected = command
                        .d
                        .max(command.b.min(command.a.checked_mul(2).ok_or(INVALID)?));
                    let required = command.a.checked_add(protected).ok_or(INVALID)?;
                    if command.b - command.c >= required {
                        result.value = 1;
                    } else if !self.pool.is_empty() {
                        self.clear_pool();
                        result.value = 2;
                    } else if let Some(id) = self.candidate(false) {
                        self.remove(id, false);
                        result.value = 2;
                    }
                }
            }
            19 => self.pool.retain(|value| value.0 != command.a as u64),
            20 => {
                if command.a < 0 || command.b < 0 || command.flags > 1 {
                    return Err(INVALID);
                }
                result.flags =
                    u32::from(self.reclaim_timeline(command.a, command.b, command.flags != 0));
            }
            _ => return Err(INVALID),
        }
        result.stats = self.snapshot();
        Ok(result)
    }
}

// ABI 포인터를 읽기 전에 널과 정렬을 검사합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 캐시 카탈로그를 생성하며 픽셀 저장소는 별도 소유권으로 연결합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_cache_create(output: *mut *mut CacheHandle) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let pointer = unsafe { std::alloc::alloc(std::alloc::Layout::new::<CacheHandle>()) }
            .cast::<CacheHandle>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(CacheHandle(Mutex::new(Cache::default())));
            *output = pointer;
        }
        Ok(())
    })
}

// 더 이상 호출자가 없는 카탈로그의 모든 메타데이터를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_cache_destroy(handle: *mut CacheHandle) -> i32 {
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

// 새 계획을 완전히 읽은 뒤 기존 캐시의 활성 프레임을 재구성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_cache_plan(
    handle: *mut CacheHandle,
    input: *const PlanInput,
    output: *mut ResultData,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(input) || !aligned(output) {
            return Err(INVALID);
        }
        let plan = unsafe { Plan::read(&*input)? };
        let mut cache = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        cache.apply(plan)?;
        unsafe {
            *output = ResultData {
                stats: cache.snapshot(),
                ..ResultData::default()
            };
        }
        Ok(())
    })
}

// 키와 작은 제어 구조체만 전달받아 캐시 상태를 변경합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_cache_command(
    handle: *mut CacheHandle,
    command: *const Command,
    key: *const KeyInput,
    output: *mut ResultData,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || !aligned(command)
            || !aligned(output)
            || (!key.is_null() && !aligned(key))
        {
            return Err(INVALID);
        }
        let mut cache = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let result = unsafe { cache.execute(&*command, key.as_ref())? };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}

// 호스트가 잠금 밖에서 실행할 픽셀 해제·표시 인덱스 변경을 묶어서 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_cache_drain(
    handle: *mut CacheHandle,
    output: *mut Event,
    capacity: usize,
    written: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle)
            || !aligned(written)
            || capacity == 0
            || !aligned(output)
            || capacity > isize::MAX as usize / size_of::<Event>()
        {
            return Err(INVALID);
        }
        let mut cache = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let count = capacity.min(cache.events.len());
        for index in 0..count {
            unsafe {
                output
                    .add(index)
                    .write(cache.events.pop_front().ok_or(INVALID)?);
            }
        }
        unsafe {
            *written = count;
        }
        if cache.stats.closed != 0 && cache.events.is_empty() {
            cache.events = VecDeque::new();
        }
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    const TOKEN: [u16; 1] = [7];

    // 한 구간짜리 계획을 적용해 같은 키의 프레임이 활성 상태로 남게 합니다.
    fn plan(cache: &mut Cache, token: u16) -> Identity {
        let identity = Identity {
            project: [1; 16],
            profile: [2, 2, 30, 1, 1],
            reserved: 0,
        };
        let content = Arc::new(Content {
            token: vec![token],
            sources: Vec::new(),
        });
        cache
            .apply(Plan {
                identity,
                total: 100,
                bytes: 16,
                segments: vec![Segment {
                    start: 0,
                    end: 100,
                    content,
                }],
            })
            .unwrap();
        identity
    }

    // 호스트처럼 게시 직후 임대를 반환해 회수할 수 있는 완성 프레임만 남깁니다.
    fn publish(cache: &mut Cache, identity: Identity, token: u16, frames: &[i64]) {
        for &frame in frames {
            let buffer = cache.next_id + 1;
            let entry = cache
                .publish(Slot { identity, frame }, &[token], buffer)
                .unwrap()
                .entry;
            command(cache, 8, 0, entry as i64, 0);
        }
    }

    // 키가 필요 없는 캐시 명령을 실행하고 결과 플래그만 돌려줍니다.
    fn command(cache: &mut Cache, kind: u32, flags: u32, a: i64, b: i64) -> u32 {
        let input = Command {
            kind,
            flags,
            a,
            b,
            c: 0,
            d: 0,
        };
        unsafe { cache.execute(&input, None) }.unwrap().flags
    }

    // 남아 있는 완성 프레임을 타임라인 순서로 읽습니다.
    fn frames(cache: &Cache) -> Vec<i64> {
        cache.timeline.iter().map(|value| value.0).collect()
    }

    // 선행 프레임은 재생 위치보다 앞선 시간의 가장 이른 프레임부터 밀어내고 앞쪽은 지킵니다.
    #[test]
    fn prefetch_releases_earliest_past_frame_first() {
        let mut cache = Cache::default();
        let identity = plan(&mut cache, TOKEN[0]);
        publish(&mut cache, identity, TOKEN[0], &[12, 10, 50, 11, 51]);
        assert_eq!(command(&mut cache, 20, 0, 50, 52), 1);
        assert_eq!(frames(&cache), [11, 12, 50, 51]);
        assert_eq!(command(&mut cache, 20, 0, 50, 52), 1);
        assert_eq!(command(&mut cache, 20, 0, 50, 52), 1);
        assert_eq!(frames(&cache), [50, 51]);
        assert_eq!(command(&mut cache, 20, 0, 50, 52), 0);
        assert_eq!(frames(&cache), [50, 51]);
    }

    // 과거 프레임이 없으면 만들 프레임보다 먼 뒤쪽부터 비워 재생 위치 바로 뒤를 채웁니다.
    #[test]
    fn prefetch_without_past_releases_farthest_later_frame() {
        let mut cache = Cache::default();
        let identity = plan(&mut cache, TOKEN[0]);
        publish(&mut cache, identity, TOKEN[0], &[60, 61, 90, 91]);
        assert_eq!(command(&mut cache, 20, 0, 60, 62), 1);
        assert_eq!(frames(&cache), [60, 61, 90]);
        assert_eq!(command(&mut cache, 20, 0, 60, 62), 1);
        assert_eq!(command(&mut cache, 20, 0, 60, 62), 0);
        assert_eq!(frames(&cache), [60, 61]);
    }

    // 재생 위치 뒤쪽을 채우는 선행 프레임은 아무것도 밀어내지 않고 필수 프레임만 끝까지 회수합니다.
    #[test]
    fn only_required_frames_release_outside_the_sliding_window() {
        let mut cache = Cache::default();
        let identity = plan(&mut cache, TOKEN[0]);
        publish(&mut cache, identity, TOKEN[0], &[10, 50]);
        assert_eq!(command(&mut cache, 20, 0, 50, 5), 0);
        assert_eq!(frames(&cache), [10, 50]);
        assert_eq!(command(&mut cache, 20, 1, 50, 50), 1);
        assert_eq!(frames(&cache), [50]);
        assert_eq!(command(&mut cache, 20, 1, 50, 50), 1);
        assert_eq!(command(&mut cache, 20, 1, 50, 50), 0);
        assert!(frames(&cache).is_empty());
    }

    // 편집으로 쓸 수 없게 된 프레임을 현재 편집본의 과거 프레임보다 먼저 버립니다.
    #[test]
    fn stale_edits_release_before_current_frames() {
        let mut cache = Cache::default();
        let identity = plan(&mut cache, TOKEN[0]);
        publish(&mut cache, identity, TOKEN[0], &[70, 71]);
        plan(&mut cache, 8);
        publish(&mut cache, identity, 8, &[5]);
        assert_eq!(command(&mut cache, 20, 0, 50, 60), 1);
        assert_eq!(command(&mut cache, 20, 0, 50, 60), 1);
        assert_eq!(frames(&cache), [5]);
        assert_eq!(command(&mut cache, 20, 0, 50, 60), 1);
        assert!(frames(&cache).is_empty());
        assert!(!cache.stale);
    }
}
