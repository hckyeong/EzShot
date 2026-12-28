use super::render::{Profile, Scene};
use super::*;
use ezshot_native::{
    frame_cache as native, memory_budget as budget, preview_plan as plan,
    preview_schedule as schedule,
};
use std::{
    collections::BTreeSet,
    os::windows::fs::MetadataExt,
    ptr,
    sync::atomic::{AtomicBool, Ordering},
    thread::JoinHandle,
};

const MAX_PREFETCH_FRAMES: u32 = 128;
const MIN_RAM_HEADROOM: u64 = 256 * 1024 * 1024;

struct PlanHandle(*mut plan::Plan);
impl Drop for PlanHandle {
    // 구간 정보의 복사를 마친 뒤 임시 네이티브 계획을 반환합니다.
    fn drop(&mut self) {
        unsafe { plan::ezshot_preview_plan_destroy(self.0) };
    }
}

struct Segment {
    start: i64,
    end: i64,
    token: Vec<u16>,
    sources: Vec<[u8; 16]>,
}
pub(super) struct Plan {
    identity: native::Identity,
    segments: Vec<Segment>,
    pub total: i64,
    pub profile: Profile,
}

impl Plan {
    // 실제 원본 지문, 시간 위상, 배치와 겹치는 효과만으로 네이티브 구간 키를 구성합니다.
    pub fn new(input: &MediaInput, profile: Profile) -> HostResult<Self> {
        let project = &input.project;
        let identity = native::Identity {
            project: project.project_id.to_bytes_le(),
            profile: [
                profile.width as i32,
                profile.height as i32,
                profile.numerator,
                profile.denominator,
                profile.divisor,
            ],
            reserved: 0,
        };
        let global = json!({"bounds":project.canvas()?,"speed":project.settings.playback_speed,"background":project.background_color});
        let versions: HashMap<_, _> = input
            .assets
            .iter()
            .map(|(&id, asset)| {
                let metadata = std::fs::metadata(&asset.video_path)
                    .map_err(|e| format!("영상 원본 버전을 확인할 수 없습니다. {e}"))?;
                Ok((
                    id,
                    (
                        asset.video_path.clone(),
                        metadata.len(),
                        metadata.last_write_time(),
                    ),
                ))
            })
            .collect::<HostResult<_>>()?;
        let mut descriptors = Vec::new();
        for clip in &project.normalize_clips(false)? {
            if !project.track_visible(clip.track_id) {
                continue;
            }
            let position = project
                .placements
                .iter()
                .find(|p| p.id == clip.placement_id)
                .ok_or("영상 배치가 없습니다.")?;
            let speed = project.settings.playback_speed;
            let origin = clip.at(5, 1.0, 0)?.origin;
            let key = json!([
                clip.asset_id,
                versions[&clip.asset_id],
                [origin.low, origin.middle, origin.high, origin.flags],
                clip.at(6, speed, 0)?.speed,
                position.rect,
                position.stretch,
                position.crop
            ]);
            descriptors.push((
                clip.track_id,
                clip.asset_id,
                clip.at(0, speed, 0)?.ticks,
                clip.at(1, speed, 0)?.ticks,
                false,
                key,
            ));
        }
        for effect in &project.effects {
            if !effect.is_visible
                || effect.style.opacity <= 0.0
                || !project
                    .effect_tracks
                    .iter()
                    .any(|t| t.id == effect.track_id && t.is_visible)
            {
                continue;
            }
            let key = json!([
                effect.kind,
                effect.rect,
                pixel_style(effect.kind, &effect.style),
                effect.flip_x,
                effect.flip_y
            ]);
            descriptors.push((
                effect.track_id,
                Uuid::nil(),
                effect.start.0,
                effect.end.0,
                true,
                key,
            ));
        }
        let mut encoded = Vec::with_capacity(descriptors.len());
        for (_, _, _, _, _, data) in &descriptors {
            encoded.push(data.to_string().encode_utf16().collect::<Vec<_>>());
        }
        let entries: Vec<_> = descriptors
            .into_iter()
            .zip(&encoded)
            .map(
                |((track, source, start, end, effect, _), descriptor)| plan::EntryInput {
                    track: track.to_bytes_le(),
                    source: source.to_bytes_le(),
                    start,
                    end,
                    effect: u32::from(effect),
                    reserved: 0,
                    descriptor: text(descriptor),
                },
            )
            .collect();
        let global: Vec<_> = global.to_string().encode_utf16().collect();
        let layers: Vec<_> = project.layer_order.iter().map(Uuid::to_bytes_le).collect();
        let ends: Vec<_> = project.effects.iter().map(|e| e.end.0).collect();
        let settings = plan::Input {
            identity,
            duration: project.duration()?,
            global: text(&global),
            entries: entries.as_ptr(),
            count: entries.len(),
            layers: layers.as_ptr(),
            layer_count: layers.len(),
            effect_ends: ends.as_ptr(),
            effect_count: ends.len(),
        };
        let mut handle = ptr::null_mut();
        let mut metadata = plan::Metadata::default();
        check(
            unsafe { plan::ezshot_preview_plan_create(&settings, &mut handle, &mut metadata) },
            "영상 미리보기 구간 준비",
        )?;
        let owner = PlanHandle(handle);
        let mut segments = Vec::with_capacity(metadata.count);
        for index in 0..metadata.count {
            let mut info = plan::SegmentInfo::default();
            check(
                unsafe {
                    plan::ezshot_preview_plan_segment(
                        owner.0,
                        index,
                        0,
                        &mut info,
                        ptr::null_mut(),
                        0,
                        ptr::null_mut(),
                        0,
                    )
                },
                "영상 미리보기 구간 조회",
            )?;
            let mut token = vec![0; info.token_length];
            let mut sources = vec![[0; 16]; info.source_count];
            check(
                unsafe {
                    plan::ezshot_preview_plan_segment(
                        owner.0,
                        index,
                        1,
                        &mut info,
                        token.as_mut_ptr(),
                        token.len(),
                        sources.as_mut_ptr(),
                        sources.len(),
                    )
                },
                "영상 미리보기 구간 읽기",
            )?;
            segments.push(Segment {
                start: info.start,
                end: info.end,
                token,
                sources,
            });
        }
        Ok(Self {
            identity,
            segments,
            total: metadata.total,
            profile,
        })
    }

    // 프레임 번호로 이미 계산한 구간 키를 빌립니다.
    fn key(&self, frame: i64) -> HostResult<native::KeyInput> {
        let index = self.segments.partition_point(|value| value.end <= frame);
        let segment = self
            .segments
            .get(index)
            .filter(|s| s.start <= frame)
            .ok_or("영상 캐시 프레임 범위가 유효하지 않습니다.")?;
        Ok(native::KeyInput {
            identity: self.identity,
            frame,
            token: segment.token.as_ptr(),
            length: segment.token.len(),
        })
    }
}

// 네이티브 호출 동안 살아 있는 UTF-16 지시자를 빌립니다.
fn text(words: &[u16]) -> plan::Text {
    plan::Text {
        pointer: words.as_ptr(),
        length: words.len(),
    }
}

struct Budget(*mut budget::BudgetHandle);
// 예산과 예약은 네이티브 잠금으로 동기화됩니다.
unsafe impl Send for Budget {}
impl Drop for Budget {
    // 남은 프레임 예약이 독립 수명을 마치도록 예산 핸들만 해제합니다.
    fn drop(&mut self) {
        unsafe { budget::ezshot_budget_destroy(self.0) };
    }
}

pub(super) struct Reservation(*mut budget::Reservation);
// 예약은 할당과 마지막 참조 해제가 다른 작업 스레드에서 일어날 수 있습니다.
unsafe impl Send for Reservation {}
unsafe impl Sync for Reservation {}
impl Drop for Reservation {
    // 네이티브 메모리 한도에 할당을 돌려줍니다.
    fn drop(&mut self) {
        unsafe { budget::ezshot_budget_release(self.0) };
    }
}

pub(super) struct Pixels {
    pub bytes: Vec<u8>,
    _budget: Reservation,
}

pub(super) struct Cache {
    handle: *mut native::CacheHandle,
    budget: Budget,
    buffers: HashMap<u64, Arc<Pixels>>,
    sequence: u64,
    frames: BTreeSet<i64>,
    profile: Option<Profile>,
    limit: i64,
    used: i64,
    paused: bool,
    focus: i64,
}

// 프레임 키·예산 핸들은 호스트의 단일 캐시 잠금 아래에서 접근합니다.
unsafe impl Send for Cache {}
impl Drop for Cache {
    // 버퍼 소유권은 Rust 값으로 회수하고 네이티브 캐시 상태를 반환합니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_cache_destroy(self.handle) };
    }
}

impl Cache {
    // RAM의 공유 예산과 네이티브 프레임 색인을 구성합니다.
    pub fn new(ram: i32) -> HostResult<Self> {
        let limit = memory_limit(ram, 0)?;
        let mut budget = ptr::null_mut();
        check(
            unsafe { budget::ezshot_budget_create(limit, ptr::null(), &mut budget) },
            "영상 메모리 예산 준비",
        )?;
        let budget = Budget(budget);
        let mut handle = ptr::null_mut();
        check(
            unsafe { native::ezshot_cache_create(&mut handle) },
            "영상 RAM 캐시 준비",
        )?;
        Ok(Self {
            handle,
            budget,
            buffers: HashMap::new(),
            sequence: 0,
            frames: BTreeSet::new(),
            profile: None,
            limit,
            used: 0,
            paused: false,
            focus: 0,
        })
    }

    // 한도가 찼을 때 어느 쪽을 비울지 정하는 현재 재생 위치의 프레임을 기록합니다.
    pub fn focus(&mut self, frame: i64) {
        self.focus = frame.max(0);
    }

    // 하드웨어의 현재 여유와 사용자 비율에 맞춰 캐시 예산을 조정합니다.
    pub fn set_limit(&mut self, ram: i32) -> HostResult<()> {
        self.limit = memory_limit(ram, self.used)?;
        check(
            unsafe { budget::ezshot_budget_update(self.budget.0, 0, self.limit) },
            "영상 캐시 메모리 한도 변경",
        )?;
        while self.used > self.limit && self.reclaim(None)? {}
        Ok(())
    }

    // 조작 중에는 필수 프레임의 메모리를 유지하며 선택적 할당만 보류합니다.
    pub fn pause(&mut self, pause: bool) {
        self.paused = pause;
    }

    // 현재 구간에 해당하는 버퍼만 표시 범위에 활성화합니다.
    pub fn apply(&mut self, plan: &Plan) -> HostResult<()> {
        let mut sources = Vec::new();
        let mut items = Vec::with_capacity(plan.segments.len());
        for segment in &plan.segments {
            let start = sources.len();
            sources.extend(&segment.sources);
            items.push(native::SegmentInput {
                start: segment.start,
                end: segment.end,
                token: segment.token.as_ptr(),
                length: segment.token.len(),
                source_start: start,
                source_count: segment.sources.len(),
            });
        }
        let input = native::PlanInput {
            identity: plan.identity,
            total: plan.total,
            segments: items.as_ptr(),
            count: items.len(),
            sources: sources.as_ptr(),
            source_count: sources.len(),
        };
        let mut output = native::ResultData::default();
        self.profile = Some(plan.profile);
        check(
            unsafe { native::ezshot_cache_plan(self.handle, &input, &mut output) },
            "영상 캐시 구간 적용",
        )?;
        self.events()
    }

    // 현재 표시 범위를 비워 이전 계획의 값이 녹색 막대로 노출되지 않게 합니다.
    pub fn clear(&mut self) -> HostResult<()> {
        self.profile = None;
        self.command(2, 0, 0, 0, None).map(|_| ())
    }

    // 네이티브 캐시 명령과 픽셀 해제·표시 이벤트를 순서대로 처리합니다.
    fn command(
        &mut self,
        kind: u32,
        flags: u32,
        a: i64,
        b: i64,
        key: Option<&native::KeyInput>,
    ) -> HostResult<native::ResultData> {
        let input = native::Command {
            kind,
            flags,
            a,
            b,
            c: 0,
            d: 0,
        };
        let mut output = native::ResultData::default();
        let key = key.map_or(ptr::null(), |key| key);
        check(
            unsafe { native::ezshot_cache_command(self.handle, &input, key, &mut output) },
            "영상 RAM 캐시 처리",
        )?;
        self.events()?;
        Ok(output)
    }

    // 캐시가 제거한 픽셀 및 새로 변경된 표시 프레임 이벤트를 회수합니다.
    fn events(&mut self) -> HostResult<()> {
        let mut values = [native::Event::default(); 128];
        loop {
            let mut count = 0;
            check(
                unsafe {
                    native::ezshot_cache_drain(
                        self.handle,
                        values.as_mut_ptr(),
                        values.len(),
                        &mut count,
                    )
                },
                "영상 캐시 상태 읽기",
            )?;
            for value in &values[..count] {
                match value.kind {
                    0 | 1 => {
                        if let Some(pixels) = self.buffers.remove(&value.buffer) {
                            self.used -= pixels.bytes.len() as i64;
                        }
                    }
                    2 => {
                        self.frames.insert(value.frame);
                    }
                    3 => {
                        self.frames.remove(&value.frame);
                    }
                    4 => self.frames.clear(),
                    _ => {}
                }
            }
            if count < values.len() {
                return Ok(());
            }
        }
    }

    // 실사용 픽셀의 크기만 한도에 예약하고 한도가 차면 재생 위치 기준으로 기존 프레임을 회수합니다.
    // ahead는 선행 렌더가 만들 프레임 번호이며 필수 프레임은 None으로 요청합니다.
    pub fn allocate(&mut self, length: usize, ahead: Option<i64>) -> HostResult<Option<Pixels>> {
        let optional = ahead.is_some();
        if optional && self.paused {
            return Ok(None);
        }
        let bytes = i64::try_from(length).map_err(|_| "영상 프레임이 너무 큽니다.")?;
        let remain = if optional { bytes.saturating_mul(2) } else { 0 };
        let mut handle = ptr::null_mut();
        loop {
            check(
                unsafe { budget::ezshot_budget_reserve(self.budget.0, bytes, remain, &mut handle) },
                "영상 프레임 메모리 예약",
            )?;
            if !handle.is_null() {
                break;
            }
            if !self.reclaim(ahead)? {
                return Ok(None);
            }
        }
        let reserve = Reservation(handle);
        let mut output = Vec::new();
        output
            .try_reserve_exact(length)
            .map_err(|_| "영상 프레임 메모리가 부족합니다.")?;
        output.resize(length, 0);
        Ok(Some(Pixels {
            bytes: output,
            _budget: reserve,
        }))
    }

    // 재생 위치보다 앞선 시간의 가장 이른 프레임부터 하나를 회수하며 필수 프레임만 남은 후보까지 씁니다.
    fn reclaim(&mut self, ahead: Option<i64>) -> HostResult<bool> {
        let target = ahead.unwrap_or(self.focus).max(0);
        let released = self.command(20, u32::from(ahead.is_none()), self.focus, target, None)?;
        Ok(released.flags & 1 != 0)
    }

    // 현재 요청 프레임을 캐시에서 참조 카운트와 함께 빌립니다.
    pub fn get(
        &mut self,
        plan: &Plan,
        frame: i64,
        access: bool,
    ) -> HostResult<Option<Arc<Pixels>>> {
        let key = plan.key(frame)?;
        let result = self.command(5, u32::from(access), 0, 0, Some(&key))?;
        if result.entry == 0 {
            return Ok(None);
        }
        let output = self.buffers.get(&result.buffer).cloned();
        self.command(8, 0, result.entry as i64, 0, None)?;
        Ok(output)
    }

    // 완성 프레임을 RAM 캐시와 기존 구간 표시 상태에 게시합니다.
    pub fn publish(&mut self, plan: &Plan, frame: i64, pixels: Arc<Pixels>) -> HostResult<()> {
        let key = plan.key(frame)?;
        self.sequence += 1;
        let id = self.sequence;
        self.used += pixels.bytes.len() as i64;
        self.buffers.insert(id, pixels);
        match self.command(6, 0, id as i64, 0, Some(&key)) {
            Ok(result) => {
                if result.entry != 0 {
                    self.command(8, 0, result.entry as i64, 0, None)?;
                }
            }
            Err(error) => {
                if let Some(pixels) = self.buffers.remove(&id) {
                    self.used -= pixels.bytes.len() as i64;
                }
                return Err(error);
            }
        }
        Ok(())
    }

    // 현재 위치 주변의 네이티브 스케줄러 보호 구간을 캐시 정책에 적용합니다.
    fn protect(&mut self, start: i64, end: i64) -> HostResult<()> {
        self.command(3, 0, start, end, None).map(|_| ())
    }

    // 완성 프레임 색인만 연속 구간으로 표현해 기존 표시 계약으로 돌려줍니다.
    pub fn snapshot(&mut self, old: i64) -> HostResult<Value> {
        let status = self.command(0, 0, 0, 0, None)?.stats;
        if status.revision == old {
            return Ok(Value::Null);
        }
        let mut ranges = Vec::new();
        if let Some(profile) = self.profile {
            let mut start = None;
            let mut end = 0;
            for &frame in &self.frames {
                if let Some(first) = start {
                    if frame > end {
                        ranges.push(frame_range(profile, first, end)?);
                        start = Some(frame);
                    }
                } else {
                    start = Some(frame);
                }
                end = frame + 1;
            }
            if let Some(first) = start {
                ranges.push(frame_range(profile, first, end)?);
            }
        }
        Ok(json!({"revision":status.revision,"ranges":ranges,"bytes":self.used,"limit":self.limit}))
    }

    // 선행 프레임 정책에 읽기 시점의 실제 사용량과 필요한 현재 작업 여유를 전달합니다.
    fn environment(&mut self, frame_bytes: usize) -> HostResult<schedule::Environment> {
        let snapshot = self.command(0, 0, 0, 0, None)?.stats;
        Ok(schedule::Environment {
            limit: self.limit,
            used: self.used,
            reserve: (frame_bytes as i64).saturating_mul(2),
            paused: u32::from(self.paused),
            capacity: snapshot.capacity,
            observed_pause: 0,
            reserved: 0,
        })
    }
}

// 프레임의 동일한 반올림 규칙으로 메모리에 준비된 표시 범위를 변환합니다.
fn frame_range(profile: Profile, start: i64, end: i64) -> HostResult<Value> {
    Ok(json!({"start":seconds(profile.time(1,start)?),"end":seconds(profile.time(1,end)?)}))
}

// 물리 RAM 비율에 현재 가용량 및 운영체제 여유 공간을 함께 적용합니다.
fn memory_limit(percent: i32, used: i64) -> HostResult<i64> {
    use windows::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};
    let mut status = MEMORYSTATUSEX {
        dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    unsafe { GlobalMemoryStatusEx(&mut status) }
        .map_err(|e| format!("시스템 영상 메모리 용량을 읽을 수 없습니다. {e}"))?;
    let percent = percent.clamp(1, 100) as u64;
    let target = status.ullTotalPhys / 100 * percent;
    let available = status
        .ullAvailPhys
        .saturating_sub(MIN_RAM_HEADROOM)
        .saturating_add(used as u64);
    Ok(target.min(available).clamp(1, i64::MAX as u64) as i64)
}

struct Schedule(*mut schedule::ScheduleHandle);
impl Drop for Schedule {
    // 선행 작업 종료에서 네이티브 포커스 상태를 해제합니다.
    fn drop(&mut self) {
        unsafe { schedule::ezshot_preview_schedule_destroy(self.0) };
    }
}
impl Schedule {
    // 기존 선행 렌더 정책의 현재 프레임과 시작 보호 구간을 등록합니다.
    fn new(total: i64, bytes: usize) -> HostResult<Self> {
        let mut handle = ptr::null_mut();
        check(
            unsafe {
                schedule::ezshot_preview_schedule_create(
                    total,
                    bytes as i64,
                    MAX_PREFETCH_FRAMES,
                    0,
                    &mut handle,
                )
            },
            "영상 선행 일정 준비",
        )?;
        Ok(Self(handle))
    }
    // 현재 포커스와 메모리 압박을 네이티브 상태 기계에 전달합니다.
    fn execute(
        &self,
        kind: u32,
        at: i64,
        env: schedule::Environment,
    ) -> HostResult<schedule::ResultData> {
        let mut result = schedule::ResultData::default();
        check(
            unsafe {
                schedule::ezshot_preview_schedule_execute(self.0, kind, at, 0, &env, &mut result)
            },
            "영상 선행 일정 처리",
        )?;
        Ok(result)
    }
}

pub(super) struct Session {
    pub plan: Plan,
    pub scene: Scene,
    pub input: MediaInput,
}

pub(super) struct Worker {
    pub cancel: Cancellation,
    frame: i64,
    starved: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}
impl Worker {
    // 사용자 요청 뒤 남은 유휴 시간에만 기존 정책에 따라 필요한 프레임을 선행합니다.
    pub fn start(session: Arc<Session>, cache: Arc<Mutex<Cache>>, frame: i64) -> HostResult<Self> {
        let cancel = Cancellation::new();
        let worker = cancel.clone();
        let starved = Arc::new(AtomicBool::new(false));
        let flag = starved.clone();
        let thread = std::thread::Builder::new()
            .name("EzShot 영상 선행 렌더".into())
            .spawn(move || {
                if let Ok(true) = prefetch(&session, &cache, frame, &worker) {
                    flag.store(true, Ordering::Release);
                }
            })
            .map_err(|error| format!("영상 선행 작업을 시작할 수 없습니다. {error}"))?;
        Ok(Self {
            cancel,
            frame,
            starved,
            thread: Some(thread),
        })
    }

    // 메모리가 없어 멈춘 작업은 재생 위치가 옮겨져 비울 과거 프레임이 생기면 다시 시작합니다.
    pub fn resumable(&self, frame: i64) -> bool {
        self.frame != frame && self.starved.load(Ordering::Acquire)
    }
}
impl Drop for Worker {
    // 필요한 현재 프레임이 대기할 때 즉시 취소하고 진행 중 인코더 결과를 회수합니다.
    fn drop(&mut self) {
        self.cancel.cancel();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

// 빈 캐시 범위는 네이티브 일정 우선 순서대로 채우고 어느 취소 지점에서도 게시하지 않습니다.
// 채울 프레임이 남았는데 메모리를 얻지 못해 멈췄을 때만 true를 반환합니다.
fn prefetch(
    session: &Session,
    cache: &Mutex<Cache>,
    frame: i64,
    cancel: &Cancellation,
) -> HostResult<bool> {
    let plan = &session.plan;
    let bytes = plan.profile.bytes();
    let schedule = Schedule::new(plan.total, bytes)?;
    let env = lock(cache)?.environment(bytes)?;
    let focus = schedule.execute(1, frame, env)?;
    lock(cache)?.protect(focus.state.window_start, focus.state.window_end)?;
    loop {
        cancel.check()?;
        let env = lock(cache)?.environment(bytes)?;
        if schedule.execute(5, 0, env)?.flags & 4 == 0 {
            return Ok(false);
        }
        let mut next = schedule.execute(6, 0, env)?;
        let found = loop {
            if next.flags & 8 == 0 {
                return Ok(false);
            }
            let missing = {
                let cache = lock(cache)?;
                let mut frame = next.start;
                for &present in cache.frames.range(next.start..next.end) {
                    if present != frame {
                        break;
                    }
                    frame += 1;
                }
                frame
            };
            next = schedule.execute(7, missing, env)?;
            if next.flags & 16 != 0 {
                break next.frame;
            }
        };
        let Some(mut pixels) = lock(cache)?.allocate(bytes, Some(found))? else {
            return Ok(true);
        };
        session.scene.render(found, &mut pixels.bytes, cancel)?;
        cancel.check()?;
        lock(cache)?.publish(plan, found, Arc::new(pixels))?;
    }
}

// 배포본처럼 렌더러가 읽지 않는 종류별 스타일은 캐시 키의 기본값으로 정규화합니다.
fn pixel_style(kind: i32, style: &Style) -> Style {
    let defaults = Style::default();
    if matches!(kind, 5 | 6) {
        return Style { opacity: style.opacity, strength: style.strength, ellipse_mask: style.ellipse_mask, ..defaults };
    }
    let mut result = style.clone();
    result.strength = defaults.strength;
    result.ellipse_mask = defaults.ellipse_mask;
    if kind != 4 {
        result.font_size = defaults.font_size;
        result.font_family = defaults.font_family;
        result.text = defaults.text;
        result.text_alignment = defaults.text_alignment;
    }
    if kind != 3 {
        result.arrow_at_start = defaults.arrow_at_start;
        result.arrow_at_end = defaults.arrow_at_end;
    }
    result
}

#[cfg(test)]
mod parity_tests {
    use super::*;

    // 픽셀에 영향 없는 스타일만 동일 키로 합치고 실제 필터 강도는 구별합니다.
    #[test]
    fn irrelevant_effect_style_reuses_pixels() {
        let original = Style::default();
        let mut changed = original.clone();
        changed.text = "캐시와 무관한 글자".into();
        changed.stroke_color = "#FF000000".into();
        assert_eq!(pixel_style(5,&original),pixel_style(5,&changed));
        changed.strength += 1.0;
        assert_ne!(pixel_style(5,&original),pixel_style(5,&changed));
        assert_ne!(pixel_style(4,&original),pixel_style(4,&changed));
    }

    // 선행 렌더처럼 빈 프레임을 순서대로 채우다가 메모리를 얻지 못하면 멈춥니다.
    fn fill(cache: &mut Cache, plan: &Plan, from: i64) {
        for frame in from..plan.total {
            if cache.frames.contains(&frame) {
                continue;
            }
            let Some(pixels) = cache.allocate(plan.profile.bytes(), Some(frame)).unwrap() else {
                return;
            };
            cache.publish(plan, frame, Arc::new(pixels)).unwrap();
        }
    }

    // 한도가 찬 캐시는 재생 위치를 따라 가장 이른 과거 프레임을 비우며 앞쪽을 계속 채웁니다.
    #[test]
    fn full_cache_slides_with_timeline_position() {
        let profile = Profile { width: 4, height: 4, numerator: 30, denominator: 1, divisor: 1 };
        let plan = Plan {
            identity: native::Identity { project: [1; 16], profile: [4, 4, 30, 1, 1], reserved: 0 },
            segments: vec![Segment { start: 0, end: 100, token: vec![7], sources: Vec::new() }],
            total: 100,
            profile,
        };
        let bytes = profile.bytes() as i64;
        let mut cache = Cache::new(50).unwrap();
        cache.limit = bytes * 10;
        check(unsafe { budget::ezshot_budget_update(cache.budget.0, 0, cache.limit) }, "검사용 한도").unwrap();
        cache.apply(&plan).unwrap();
        let held = |cache: &Cache| cache.frames.iter().copied().collect::<Vec<_>>();

        // 필수 프레임 두 장의 여유를 남기고 여덟 장에서 멈춥니다.
        fill(&mut cache, &plan, 0);
        assert_eq!(held(&cache), (0..8).collect::<Vec<_>>());

        // 재생 위치가 4로 가면 0~3을 이른 순서로 비우고 같은 수만큼 앞쪽을 채웁니다.
        cache.focus(4);
        fill(&mut cache, &plan, 4);
        assert_eq!(held(&cache), (4..12).collect::<Vec<_>>());
        assert_eq!(cache.used, bytes * 8);

        // 처음으로 되돌아가면 과거가 없으므로 가장 먼 뒤쪽을 비워 재생 위치 바로 뒤를 채웁니다.
        cache.focus(0);
        let current = cache.allocate(profile.bytes(), None).unwrap().unwrap();
        cache.publish(&plan, 0, Arc::new(current)).unwrap();
        fill(&mut cache, &plan, 1);
        assert_eq!(held(&cache), (0..8).collect::<Vec<_>>());
        assert_eq!(cache.used, bytes * 8);

        // 조작 중에는 선행 프레임이 아무것도 밀어내지 않습니다.
        cache.focus(6);
        cache.pause(true);
        fill(&mut cache, &plan, 6);
        assert_eq!(held(&cache), (0..8).collect::<Vec<_>>());
    }
}
