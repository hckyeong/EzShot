use crate::{
    ALLOCATION, INVALID, boundary,
    decimal::Decimal,
    placement_group::{aligned, slice},
    timeline_time::{self, Clip},
};
use std::{
    collections::{HashMap, HashSet},
    sync::{
        Arc, Mutex,
        atomic::{AtomicI64, Ordering},
    },
};

pub(crate) const FORMAT: i32 = 40;
pub(crate) const MAGIC: u32 = 0x32535a45;
static NEXT_ID: AtomicI64 = AtomicI64::new(0);
type Guid = [u8; 16];
type Nodes = Arc<Vec<Arc<Node>>>;
struct Node {
    id: Guid,
    data: Box<[u8]>,
}
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct View {
    pub playhead: i64,
    pub pixels: f64,
    pub zoom: f64,
    pub x: f64,
    pub y: f64,
}
#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Info {
    pub id: i64,
    pub undo: u32,
    pub redo: u32,
}
#[derive(Clone)]
struct Snapshot {
    id: Guid,
    schema: i32,
    settings: [u8; 24],
    view: View,
    background: Arc<[u8]>,
    retained: Option<[u8; 24]>,
    lists: [Nodes; 5],
    layers: Arc<Vec<Guid>>,
}
#[derive(Clone)]
struct Entry {
    id: i64,
    project: Arc<Snapshot>,
}
struct State {
    current: Entry,
    undo: Vec<Entry>,
    redo: Vec<Entry>,
}
pub struct History(Mutex<State>);
pub struct Bytes(Vec<u8>);
pub(crate) struct Reader<'a> {
    pub(crate) data: &'a [u8],
    pub(crate) position: usize,
}

impl<'a> Reader<'a> {
    // 검증한 구간만 빌리고 덧셈 오버플로와 잘린 데이터를 거부합니다.
    pub(crate) fn take(&mut self, count: usize) -> Result<&'a [u8], i32> {
        let end = self.position.checked_add(count).ok_or(FORMAT)?;
        let value = self.data.get(self.position..end).ok_or(FORMAT)?;
        self.position = end;
        Ok(value)
    }
    // 고정 크기 값을 정렬되지 않은 직렬화 바이트에서 복사합니다.
    pub(crate) fn array<const N: usize>(&mut self) -> Result<[u8; N], i32> {
        self.take(N)?.try_into().map_err(|_| FORMAT)
    }
    // 길이는 부호 없는 32비트 범위 안에서만 읽습니다.
    pub(crate) fn count(&mut self) -> Result<usize, i32> {
        Ok(u32::from_le_bytes(self.array()?) as usize)
    }
    // UTF-16 코드 단위를 그대로 유지하여 단독 서로게이트도 손실 없이 보관합니다.
    fn text(&mut self) -> Result<&'a [u8], i32> {
        let count = self.count()?.checked_mul(2).ok_or(FORMAT)?;
        self.take(count)
    }
    // 검증 단계에서는 널 문자열도 입력값으로 구분합니다.
    pub(crate) fn nullable_text(&mut self) -> Result<Option<&'a [u8]>, i32> {
        let count = self.count()?;
        if count == u32::MAX as usize {
            return Ok(None);
        }
        Ok(Some(self.take(count.checked_mul(2).ok_or(FORMAT)?)?))
    }
    // 불리언의 두 값 이외는 내부 전달 형식 오류로 처리합니다.
    pub(crate) fn boolean(&mut self) -> Result<bool, i32> {
        match self.take(1)?[0] {
            0 => Ok(false),
            1 => Ok(true),
            _ => Err(FORMAT),
        }
    }
    // 모든 필드를 정확히 읽었는지 확인합니다.
    pub(crate) fn end(&self) -> Result<(), i32> {
        if self.position == self.data.len() {
            Ok(())
        } else {
            Err(FORMAT)
        }
    }
}

// 내부 고정 위치의 숫자를 정렬 가정 없이 읽습니다.
pub(crate) fn long(data: &[u8], offset: usize) -> i64 {
    i64::from_le_bytes(data[offset..offset + 8].try_into().unwrap())
}
// 내부 고정 위치의 실수를 정렬 가정 없이 읽습니다.
pub(crate) fn real(data: &[u8], offset: usize) -> f64 {
    f64::from_le_bytes(data[offset..offset + 8].try_into().unwrap())
}
// 내부 고정 위치의 식별자를 그대로 읽습니다.
pub(crate) fn guid(data: &[u8], offset: usize) -> Guid {
    data[offset..offset + 16].try_into().unwrap()
}
// 보관할 레코드의 길이·문자열·선택 필드를 종류별로 검증합니다.
fn validate_node(kind: usize, data: &[u8]) -> Result<(), i32> {
    let mut r = Reader { data, position: 0 };
    match kind {
        0 => {
            r.take(104)?;
        }
        // 영상 트랙은 음소거 뒤에 화면 표시 여부가 더 올 수 있습니다.
        1 => {
            r.take(16)?;
            r.text()?;
            r.boolean()?;
            if r.end().is_err() {
                r.boolean()?;
            }
        }
        4 => {
            r.take(16)?;
            r.text()?;
            r.boolean()?;
        }
        2 => {
            r.take(48)?;
            r.boolean()?;
            r.boolean()?;
            if r.boolean()? {
                r.take(32)?;
            }
        }
        3 => {
            r.take(84)?;
            if r.boolean()? {
                r.text()?;
                r.text()?;
                r.take(24)?;
                r.text()?;
                r.text()?;
                r.text()?;
                r.take(8)?;
                for _ in 0..3 {
                    r.boolean()?;
                }
            }
            for _ in 0..3 {
                r.boolean()?;
            }
        }
        _ => return Err(FORMAT),
    }
    r.end()
}

// 동일 식별자의 변경되지 않은 레코드는 이전 이력의 메모리를 공유합니다.
fn read_nodes(
    reader: &mut Reader<'_>,
    kind: usize,
    previous: Option<&Nodes>,
) -> Result<Nodes, i32> {
    let count = reader.count()?;
    if count > reader.data.len().saturating_sub(reader.position) / 20 {
        return Err(FORMAT);
    }
    let mut old = HashMap::new();
    let mut seen = HashSet::new();
    old.try_reserve(previous.map_or(0, |p| p.len()))
        .map_err(|_| ALLOCATION)?;
    if let Some(previous) = previous {
        for node in previous.iter() {
            old.insert(node.id, node);
        }
    }
    seen.try_reserve(count).map_err(|_| ALLOCATION)?;
    let mut values = Vec::new();
    values.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
    for _ in 0..count {
        let length = reader.count()?;
        let data = reader.take(length)?;
        validate_node(kind, data)?;
        let id = guid(data, 0);
        if !seen.insert(id) {
            return Err(FORMAT);
        }
        let node = match old.get(&id) {
            Some(node) if node.data.as_ref() == data => Arc::clone(node),
            _ => {
                let mut bytes = Vec::new();
                bytes.try_reserve_exact(length).map_err(|_| ALLOCATION)?;
                bytes.extend_from_slice(data);
                Arc::new(Node {
                    id,
                    data: bytes.into_boxed_slice(),
                })
            }
        };
        values.push(node);
    }
    if let Some(previous) = previous
        && values.len() == previous.len()
        && values
            .iter()
            .zip(previous.iter())
            .all(|(a, b)| Arc::ptr_eq(a, b))
    {
        return Ok(Arc::clone(previous));
    }
    Ok(Arc::new(values))
}

// 편집용 내부 전달 형식을 독립 소유 스냅샷으로 읽습니다.
fn decode(data: &[u8], previous: Option<&Snapshot>) -> Result<Snapshot, i32> {
    let mut r = Reader { data, position: 0 };
    if r.count()? != MAGIC as usize {
        return Err(FORMAT);
    }
    let schema = i32::from_le_bytes(r.array()?);
    let id = r.array()?;
    let settings = r.array()?;
    let view = View {
        playhead: i64::from_le_bytes(r.array()?),
        pixels: f64::from_le_bytes(r.array()?),
        zoom: f64::from_le_bytes(r.array()?),
        x: f64::from_le_bytes(r.array()?),
        y: f64::from_le_bytes(r.array()?),
    };
    let background: Arc<[u8]> = Arc::from(r.text()?);
    let retained = if r.boolean()? { Some(r.array()?) } else { None };
    let mut lists: [Nodes; 5] = std::array::from_fn(|_| Arc::new(Vec::new()));
    for (kind, list) in lists.iter_mut().enumerate() {
        *list = read_nodes(&mut r, kind, previous.map(|p| &p.lists[kind]))?;
    }
    let count = r.count()?;
    if count > r.data.len().saturating_sub(r.position) / 16 {
        return Err(FORMAT);
    }
    let mut layers = Vec::new();
    layers.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
    for _ in 0..count {
        layers.push(r.array()?);
    }
    r.end()?;
    Ok(Snapshot {
        id,
        schema,
        settings,
        view,
        background,
        retained,
        lists,
        layers: Arc::new(layers),
    })
}

// 출력 버퍼의 크기를 확인하며 바이트를 덧붙입니다.
fn append(result: &mut Vec<u8>, bytes: &[u8]) -> Result<(), i32> {
    result.try_reserve(bytes.len()).map_err(|_| ALLOCATION)?;
    result.extend_from_slice(bytes);
    Ok(())
}
// 길이를 내부 전달 규약의 32비트로 기록합니다.
fn count(result: &mut Vec<u8>, value: usize) -> Result<(), i32> {
    append(
        result,
        &u32::try_from(value).map_err(|_| FORMAT)?.to_le_bytes(),
    )
}
// 화면 복원용 스냅샷만 직렬화하며 이력 보관에는 직렬화 전체 복사본을 만들지 않습니다.
fn encode(project: &Snapshot) -> Result<Vec<u8>, i32> {
    let mut out = Vec::new();
    append(&mut out, &MAGIC.to_le_bytes())?;
    append(&mut out, &project.schema.to_le_bytes())?;
    append(&mut out, &project.id)?;
    append(&mut out, &project.settings)?;
    append(&mut out, &project.view.playhead.to_le_bytes())?;
    for value in [
        project.view.pixels,
        project.view.zoom,
        project.view.x,
        project.view.y,
    ] {
        append(&mut out, &value.to_le_bytes())?;
    }
    count(&mut out, project.background.len() / 2)?;
    append(&mut out, &project.background)?;
    append(&mut out, &[u8::from(project.retained.is_some())])?;
    if let Some(bounds) = project.retained {
        append(&mut out, &bounds)?;
    }
    for list in &project.lists {
        count(&mut out, list.len())?;
        for node in list.iter() {
            count(&mut out, node.data.len())?;
            append(&mut out, &node.data)?;
        }
    }
    count(&mut out, project.layers.len())?;
    for id in project.layers.iter() {
        append(&mut out, id)?;
    }
    Ok(out)
}

// 보기 상태를 제외한 실제 편집값만 비교하여 빈 실행 취소 기록을 막습니다.
fn same(a: &Snapshot, b: &Snapshot) -> bool {
    a.settings == b.settings
        && a.background == b.background
        && a.retained == b.retained
        && a.layers == b.layers
        && a.lists.iter().zip(&b.lists).all(|(x, y)| {
            Arc::ptr_eq(x, y)
                || (x.len() == y.len() && x.iter().zip(y.iter()).all(|(x, y)| x.data == y.data))
        })
}

// 저장한 클립에서 공통 시간 계산에 필요한 필드를 읽습니다.
fn clip(node: &Node) -> Clip {
    Clip {
        start: long(&node.data, 88),
        source_in: long(&node.data, 32),
        source_out: long(&node.data, 40),
        speed: real(&node.data, 96),
    }
}
// 스냅샷의 전체 길이를 공통 Rust 시간 계산으로 구합니다.
fn duration(project: &Snapshot) -> Result<i64, i32> {
    let mut maximum = None;
    for node in project.lists[0].iter() {
        let clip = clip(node);
        let end = i128::from(clip.start) + i128::from(timeline_time::base_duration(clip)?);
        maximum = Some(maximum.map_or(end, |v: i128| v.max(end)));
    }
    let raw = i64::try_from(maximum.unwrap_or(0)).map_err(|_| 6)?;
    let video = timeline_time::output(
        Decimal::integer(i128::from(raw))?,
        real(&project.settings, 16),
    )?;
    Ok(video.max(
        project.lists[3]
            .iter()
            .map(|e| long(&e.data, 44))
            .max()
            .unwrap_or(0),
    ))
}
// 현재 보기의 재생 시각만 복원된 길이 안으로 제한합니다.
fn clamp_view(project: &mut Snapshot) -> Result<(), i32> {
    project.view.playhead = project.view.playhead.max(0).min(duration(project)?);
    Ok(())
}
// 현재 이력 식별자와 두 스택의 사용 가능 여부를 반환합니다.
fn info(state: &State) -> Info {
    Info {
        id: state.current.id,
        undo: u32::from(!state.undo.is_empty()),
        redo: u32::from(!state.redo.is_empty()),
    }
}
// 편집기 전체에서 중복되지 않는 이력 식별자를 발급합니다.
fn next_id() -> i64 {
    NEXT_ID.fetch_add(1, Ordering::Relaxed).wrapping_add(1)
}

// 보관된 크기와 원점의 내부 바이트 표현을 만듭니다.
fn bounds_bytes(rect: crate::geometry::Rect) -> [u8; 24] {
    let mut bytes = [0; 24];
    bytes[..8].copy_from_slice(&rect.x.to_le_bytes());
    bytes[8..16].copy_from_slice(&rect.y.to_le_bytes());
    bytes[16..20].copy_from_slice(&(rect.width as i32).to_le_bytes());
    bytes[20..].copy_from_slice(&(rect.height as i32).to_le_bytes());
    bytes
}
// 캔버스 계산은 앞서 검증한 공통 네이티브 좌표 경로를 재사용합니다.
fn bounds(project: &Snapshot) -> Result<crate::geometry::Rect, i32> {
    use crate::{
        geometry::Rect,
        placement_geometry::{Crop, Placement, ezshot_canvas_bounds},
    };
    let mut placements = Vec::new();
    placements
        .try_reserve_exact(project.lists[2].len())
        .map_err(|_| ALLOCATION)?;
    for node in project.lists[2].iter() {
        let d = &node.data;
        let cropped = d[50] != 0;
        placements.push(Placement {
            id: node.id,
            rect: Rect {
                x: real(d, 16),
                y: real(d, 24),
                width: real(d, 32),
                height: real(d, 40),
            },
            crop: if cropped {
                Crop {
                    left: real(d, 51),
                    top: real(d, 59),
                    right: real(d, 67),
                    bottom: real(d, 75),
                }
            } else {
                Crop {
                    left: 0.,
                    top: 0.,
                    right: 1.,
                    bottom: 1.,
                }
            },
            cropped: u32::from(cropped),
            reserved: 0,
        });
    }
    let mut references = Vec::new();
    references
        .try_reserve_exact(project.lists[0].len())
        .map_err(|_| ALLOCATION)?;
    references.extend(project.lists[0].iter().map(|c| guid(&c.data, 72)));
    let mut fallback = Rect {
        x: 0.,
        y: 0.,
        width: 0.,
        height: 0.,
    };
    if !project.lists[0].is_empty() || !project.lists[3].is_empty() {
        fallback = if let Some(b) = project.retained {
            Rect {
                x: real(&b, 0),
                y: real(&b, 8),
                width: f64::from(i32::from_le_bytes(b[16..20].try_into().unwrap())),
                height: f64::from(i32::from_le_bytes(b[20..24].try_into().unwrap())),
            }
        } else {
            Rect {
                x: 0.,
                y: 0.,
                width: f64::from(i32::from_le_bytes(
                    project.settings[..4].try_into().unwrap(),
                )),
                height: f64::from(i32::from_le_bytes(
                    project.settings[4..8].try_into().unwrap(),
                )),
            }
        };
    }
    let mut result = fallback;
    let status = unsafe {
        ezshot_canvas_bounds(
            placements.as_ptr(),
            placements.len(),
            references.as_ptr(),
            references.len(),
            fallback,
            &mut result,
        )
    };
    if status != 0 {
        return Err(status);
    }
    Ok(result)
}
// 원본 제거 후 참조를 잃은 영상 트랙·배치와 레이어만 정리합니다.
fn without_assets(source: &Arc<Snapshot>, ids: &HashSet<Guid>) -> Result<Arc<Snapshot>, i32> {
    if !source.lists[0]
        .iter()
        .any(|c| ids.contains(&guid(&c.data, 16)))
    {
        return Ok(Arc::clone(source));
    }
    let mut project = source.as_ref().clone();
    let clips: Vec<_> = source.lists[0]
        .iter()
        .filter(|c| !ids.contains(&guid(&c.data, 16)))
        .cloned()
        .collect();
    let tracks: HashSet<_> = clips.iter().map(|c| guid(&c.data, 56)).collect();
    let placements: HashSet<_> = clips.iter().map(|c| guid(&c.data, 72)).collect();
    if clips.is_empty() {
        project.retained = Some(bounds_bytes(bounds(source)?));
    }
    project.lists[0] = Arc::new(clips);
    project.lists[1] = Arc::new(
        source.lists[1]
            .iter()
            .filter(|n| tracks.contains(&n.id))
            .cloned()
            .collect(),
    );
    project.lists[2] = Arc::new(
        source.lists[2]
            .iter()
            .filter(|n| placements.contains(&n.id))
            .cloned()
            .collect(),
    );
    let layers: HashSet<_> = project.lists[1]
        .iter()
        .chain(project.lists[4].iter())
        .map(|n| n.id)
        .collect();
    project.layers = Arc::new(
        source
            .layers
            .iter()
            .filter(|id| layers.contains(*id))
            .copied()
            .collect(),
    );
    if project.schema == 7 && !project.lists[0].is_empty() && !project.lists[2].is_empty() {
        let rect = bounds(&project)?;
        project.settings[..4].copy_from_slice(&(rect.width as i32).to_le_bytes());
        project.settings[4..8].copy_from_slice(&(rect.height as i32).to_le_bytes());
    }
    clamp_view(&mut project)?;
    Ok(Arc::new(project))
}

// 원본 삭제를 모든 이력에 원자적으로 반영하여 실행 취소로 파일 참조가 되살아나지 않게 합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_forget(
    handle: *const History,
    ids: *const Guid,
    count: usize,
    status: *mut Info,
    changed: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(status) || !aligned(changed) {
            return Err(INVALID);
        }
        let input = unsafe { slice(ids, count)? };
        let mut ids = HashSet::new();
        ids.try_reserve(count).map_err(|_| ALLOCATION)?;
        ids.extend(input.iter().copied());
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let current = without_assets(&state.current.project, &ids)?;
        let current_changed = !Arc::ptr_eq(&current, &state.current.project);
        let mut difference = current_changed;
        let mut undo = Vec::new();
        let mut redo = Vec::new();
        undo.try_reserve_exact(state.undo.len())
            .map_err(|_| ALLOCATION)?;
        redo.try_reserve_exact(state.redo.len())
            .map_err(|_| ALLOCATION)?;
        for (input, output) in [(&state.undo, &mut undo), (&state.redo, &mut redo)] {
            for entry in input {
                let project = without_assets(&entry.project, &ids)?;
                difference |= !Arc::ptr_eq(&project, &entry.project);
                output.push(Entry {
                    id: entry.id,
                    project,
                });
            }
        }
        if difference {
            state.current = Entry {
                id: next_id(),
                project: current,
            };
            state.undo = undo;
            state.redo = redo;
        }
        unsafe {
            *status = info(&state);
            *changed = u32::from(difference) | (u32::from(current_changed) << 1);
        }
        Ok(())
    })
}

// 초기 스냅샷과 이력 수명을 네이티브에서 시작합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_create(
    data: *const u8,
    length: usize,
    output: *mut *mut History,
    status: *mut Info,
) -> i32 {
    boundary(|| {
        if !aligned(output) || !aligned(status) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let project = decode(unsafe { slice(data, length)? }, None)?;
        let state = State {
            current: Entry {
                id: next_id(),
                project: Arc::new(project),
            },
            undo: Vec::new(),
            redo: Vec::new(),
        };
        unsafe {
            *status = info(&state);
            *output = Box::into_raw(Box::new(History(Mutex::new(state))));
        }
        Ok(())
    })
}

// 변경이 있는 편집만 이력에 추가하고 다시 실행 상태를 정리합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_commit(
    handle: *const History,
    data: *const u8,
    length: usize,
    status: *mut Info,
    changed: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(status) || !aligned(changed) {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let project = decode(
            unsafe { slice(data, length)? },
            Some(&state.current.project),
        )?;
        let difference = !same(&state.current.project, &project);
        if difference {
            state.undo.try_reserve(1).map_err(|_| ALLOCATION)?;
            let old = state.current.clone();
            state.undo.push(old);
            state.redo.clear();
            state.current = Entry {
                id: next_id(),
                project: Arc::new(project),
            };
        }
        unsafe {
            *status = info(&state);
            *changed = u32::from(difference);
        }
        Ok(())
    })
}

// 탐색·화면 이동은 실행 취소를 만들지 않고 현재 보기 상태만 갱신합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_view(handle: *const History, view: View) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        Arc::make_mut(&mut state.current.project).view = view;
        Ok(())
    })
}

// 두 이력 스택을 이동하고 현재 보기와 복원 대상의 편집값을 결합합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_step(
    handle: *const History,
    redo: u32,
    status: *mut Info,
    changed: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || redo > 1 || !aligned(status) || !aligned(changed) {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let entry = if redo != 0 {
            state.redo.last()
        } else {
            state.undo.last()
        }
        .cloned();
        let difference = entry.is_some();
        if let Some(mut entry) = entry {
            let project = Arc::make_mut(&mut entry.project);
            project.view = state.current.project.view;
            clamp_view(project)?;
            let current = state.current.clone();
            if redo != 0 {
                state.undo.try_reserve(1).map_err(|_| ALLOCATION)?;
                state.undo.push(current);
                state.redo.pop();
            } else {
                state.redo.try_reserve(1).map_err(|_| ALLOCATION)?;
                state.redo.push(current);
                state.undo.pop();
            }
            state.current = entry;
        }
        unsafe {
            *status = info(&state);
            *changed = u32::from(difference);
        }
        Ok(())
    })
}

// 현재 스냅샷·이력 식별자·사용 중 원본을 독립 결과로 읽습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_read(
    handle: *const History,
    kind: u32,
    output: *mut *mut Bytes,
    length: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) || !aligned(length) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
            *length = 0;
        }
        let state = unsafe { &*handle }.0.lock().map_err(|_| INVALID)?;
        let bytes = if kind == 0 {
            encode(&state.current.project)?
        } else {
            let mut bytes = Vec::new();
            let entries = std::iter::once(&state.current)
                .chain(state.undo.iter())
                .chain(state.redo.iter());
            if kind == 1 {
                let mut ids = HashSet::new();
                for entry in entries {
                    for clip in entry.project.lists[0].iter() {
                        let id = guid(&clip.data, 16);
                        if ids.insert(id) {
                            append(&mut bytes, &id)?;
                        }
                    }
                }
            } else if kind == 2 {
                for entry in entries {
                    append(&mut bytes, &entry.id.to_le_bytes())?;
                }
            } else {
                return Err(INVALID);
            }
            bytes
        };
        unsafe {
            *length = bytes.len();
            *output = Box::into_raw(Box::new(Bytes(bytes)));
        }
        Ok(())
    })
}

// 결과 배열의 정확한 길이를 검사한 뒤 관리 계층에 복사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_bytes_copy(
    handle: *const Bytes,
    output: *mut u8,
    length: usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        let data = &unsafe { &*handle }.0;
        if length != data.len() || (length > 0 && !aligned(output)) {
            return Err(INVALID);
        }
        if length > 0 {
            unsafe {
                std::ptr::copy_nonoverlapping(data.as_ptr(), output, length);
            }
        }
        Ok(())
    })
}
// 복원·조회에 사용한 임시 바이트 배열을 해제합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_bytes_destroy(handle: *mut Bytes) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(handle) });
        Ok(())
    })
}
// 현재 상태와 양쪽 이력 및 공유 레코드의 소유권을 함께 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_history_destroy(handle: *mut History) -> i32 {
    boundary(|| {
        if !aligned(handle) {
            return Err(INVALID);
        }
        drop(unsafe { Box::from_raw(handle) });
        Ok(())
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 공유 소유권 검사에 사용할 최소 두 클립의 스냅샷을 만듭니다.
    fn snapshot() -> Snapshot {
        let mut lists: [Nodes; 5] = std::array::from_fn(|_| Arc::new(Vec::new()));
        let clips = (1u8..=2)
            .map(|value| {
                let id = [value; 16];
                let mut data = vec![0; 104];
                data[..16].copy_from_slice(&id);
                data[16..32].copy_from_slice(&[3; 16]);
                data[40..48].copy_from_slice(&10_000_000i64.to_le_bytes());
                data[96..104].copy_from_slice(&1f64.to_le_bytes());
                Arc::new(Node {
                    id,
                    data: data.into_boxed_slice(),
                })
            })
            .collect();
        lists[0] = Arc::new(clips);
        let mut settings = [0; 24];
        settings[16..24].copy_from_slice(&1f64.to_le_bytes());
        Snapshot {
            id: [7; 16],
            schema: 7,
            settings,
            view: View::default(),
            background: Arc::from([]),
            retained: None,
            lists,
            layers: Arc::new(Vec::new()),
        }
    }

    // 바뀐 조각만 새로 소유하고 편집기 해제 시 공유 참조도 모두 끝나는지 확인합니다.
    #[test]
    fn unchanged_nodes_are_shared_and_destroy_releases_all_history() {
        let before = Arc::new(snapshot());
        let mut edited = before.as_ref().clone();
        let mut nodes = edited.lists[0].as_ref().clone();
        let mut data = nodes[0].data.to_vec();
        data[40..48].copy_from_slice(&20_000_000i64.to_le_bytes());
        nodes[0] = Arc::new(Node {
            id: nodes[0].id,
            data: data.into_boxed_slice(),
        });
        edited.lists[0] = Arc::new(nodes);
        let after = Arc::new(decode(&encode(&edited).unwrap(), Some(&before)).unwrap());
        drop(edited);
        assert!(!Arc::ptr_eq(&before.lists[0][0], &after.lists[0][0]));
        assert!(Arc::ptr_eq(&before.lists[0][1], &after.lists[0][1]));
        assert!(Arc::ptr_eq(&before.lists[1], &after.lists[1]));
        let shared = Arc::downgrade(&after.lists[0][1]);
        let changed = Arc::downgrade(&after.lists[0][0]);
        let handle = Box::into_raw(Box::new(History(Mutex::new(State {
            current: Entry {
                id: 2,
                project: after,
            },
            undo: vec![Entry {
                id: 1,
                project: before,
            }],
            redo: Vec::new(),
        }))));
        assert_eq!(unsafe { ezshot_history_destroy(handle) }, 0);
        assert!(shared.upgrade().is_none());
        assert!(changed.upgrade().is_none());
    }

    // 화면 표시 여부는 영상 트랙에서만 더 읽고 바뀌면 새 이력으로 구분하는지 확인합니다.
    #[test]
    fn video_track_accepts_optional_visibility() {
        // 식별자·한 글자 이름 뒤에 주어진 불리언을 붙인 트랙 레코드를 만듭니다.
        let track = |flags: &[u8]| {
            let mut data = vec![5; 16];
            data.extend(1u32.to_le_bytes());
            data.extend([b'a', 0]);
            data.extend(flags);
            data
        };
        assert_eq!(validate_node(1, &track(&[1])), Ok(()));
        assert_eq!(validate_node(1, &track(&[1, 0])), Ok(()));
        assert_eq!(validate_node(1, &track(&[1, 2])), Err(FORMAT));
        assert_eq!(validate_node(1, &track(&[1, 0, 0])), Err(FORMAT));
        assert_eq!(validate_node(4, &track(&[1, 0])), Err(FORMAT));
        let mut shown = snapshot();
        shown.lists[1] = Arc::new(vec![Arc::new(Node {
            id: [5; 16],
            data: track(&[0, 1]).into_boxed_slice(),
        })]);
        let mut hidden = shown.clone();
        hidden.lists[1] = Arc::new(vec![Arc::new(Node {
            id: [5; 16],
            data: track(&[0, 0]).into_boxed_slice(),
        })]);
        assert!(!same(&shown, &hidden));
        assert!(same(
            &hidden,
            &decode(&encode(&hidden).unwrap(), Some(&shown)).unwrap()
        ));
    }
}
