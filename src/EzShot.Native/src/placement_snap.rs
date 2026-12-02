use crate::{
    ALLOCATION, INVALID, PANIC, boundary,
    geometry::{Rect, direction, handle_position, max, min, with_size},
    placement_group::{Item, aligned, slice},
};
use std::{collections::HashSet, sync::Mutex};

const ACQUIRE: f64 = 6.;
const RELEASE: f64 = 10.;

#[repr(C)]
pub struct Input {
    pub selected: [u8; 16],
    pub placements: *const Item,
    pub count: usize,
    pub active: *const [u8; 16],
    pub active_count: usize,
    pub excluded: *const [u8; 16],
    pub excluded_count: usize,
    pub canvas: Rect,
}

#[repr(C)]
pub struct Request {
    pub mode: u32,
    pub reserved: u32,
    pub original_id: [u8; 16],
    pub placement_id: [u8; 16],
    pub original: Rect,
    pub placement: Rect,
    pub zoom: f64,
    pub handle: i32,
    pub flags: u32,
}

#[repr(C)]
#[derive(Default)]
pub struct Guide {
    pub position: f64,
    pub start: f64,
    pub end: f64,
}
#[repr(C)]
pub struct ResultData {
    pub rect: Rect,
    pub vertical: Guide,
    pub horizontal: Guide,
    pub flags: u32,
    pub reserved: u32,
}

#[derive(Clone, Copy)]
struct Target {
    position: f64,
    start: f64,
    end: f64,
    center: bool,
}
#[derive(Clone, Copy)]
struct Match {
    target: usize,
    offset: f64,
}
#[derive(Clone, Copy)]
struct ResizeMatch {
    target: usize,
    rect: Rect,
    distance: f64,
}

struct State {
    selected: [u8; 16],
    targets: [Vec<Target>; 2],
    matches: [Option<Match>; 2],
    resizing: [Option<usize>; 2],
}
pub struct Session(Mutex<State>);

// 한 번 전달한 식별자 목록을 네이티브 조회 집합으로 고정합니다.
fn ids(input: &[[u8; 16]]) -> Result<HashSet<[u8; 16]>, i32> {
    let mut set = HashSet::new();
    set.try_reserve(input.len()).map_err(|_| ALLOCATION)?;
    set.extend(input.iter().copied());
    Ok(set)
}

// 원본 순서대로 양끝·중앙 목표와 반대 축의 안내선 범위를 만듭니다.
fn add_targets(output: &mut Vec<Target>, start: f64, size: f64, cross: f64, cross_size: f64) {
    output.push(Target {
        position: start,
        start: cross,
        end: cross + cross_size,
        center: false,
    });
    output.push(Target {
        position: start + size,
        start: cross,
        end: cross + cross_size,
        center: false,
    });
    output.push(Target {
        position: start + size / 2.,
        start: cross,
        end: cross + cross_size,
        center: true,
    });
}

// 실제로 맞은 축만 두 객체를 잇는 안내선을 생성합니다.
fn guide(target: Option<Target>, start: f64, size: f64) -> Guide {
    target.map_or_else(Guide::default, |target| Guide {
        position: target.position,
        start: min(target.start, start),
        end: max(target.end, start + size),
    })
}

// 이전 정렬을 해제 거리까지 유지하고 새 정렬은 가장 가까운 같은 종류의 앵커로 선택합니다.
fn find_move(
    start: f64,
    size: f64,
    zoom: f64,
    targets: &[Target],
    previous: Option<Match>,
) -> Option<Match> {
    if let Some(previous) = previous
        && (start + previous.offset - targets[previous.target].position).abs() * zoom <= RELEASE
    {
        return Some(previous);
    }
    let mut best = None;
    let mut distance = ACQUIRE;
    for (index, target) in targets.iter().enumerate() {
        for anchor in 0..if target.center { 1 } else { 2 } {
            let offset = if target.center {
                size / 2.
            } else {
                f64::from(anchor) * size
            };
            let candidate = (start + offset - target.position).abs() * zoom;
            if candidate > distance || (best.is_some() && candidate >= distance) {
                continue;
            }
            best = Some(Match {
                target: index,
                offset,
            });
            distance = candidate;
        }
    }
    best
}

struct ResizeContext {
    original: Rect,
    raw: Rect,
    handle: i32,
    zoom: f64,
    centered: bool,
    locked: bool,
}

impl ResizeContext {
    // 움직이는 변이 목표에 닿는 크기를 역산하고 최소 크기·고정점·비율을 보존합니다.
    fn candidate(
        &self,
        index: usize,
        target: Target,
        horizontal: bool,
    ) -> Result<Option<ResizeMatch>, i32> {
        let (sx, sy) = direction(self.handle)?;
        let (direction, start, length) = if horizontal {
            (sx, self.original.x, self.original.width)
        } else {
            (sy, self.original.y, self.original.height)
        };
        let anchor = start
            + if self.centered {
                length / 2.
            } else if direction < 0. {
                length
            } else {
                0.
            };
        let size = (target.position - anchor) * direction * if self.centered { 2. } else { 1. };
        let width = if horizontal {
            size
        } else if self.locked {
            size * self.original.width / self.original.height
        } else {
            self.raw.width
        };
        let height = if !horizontal {
            size
        } else if self.locked {
            size * self.original.height / self.original.width
        } else {
            self.raw.height
        };
        if !width.is_finite() || !height.is_finite() || width < 1. || height < 1. {
            return Ok(None);
        }
        let rect = with_size(self.original, self.handle, width, height, self.centered)?;
        let before = handle_position(self.raw, self.handle)?;
        let after = handle_position(rect, self.handle)?;
        let distance = max((after.0 - before.0).abs(), (after.1 - before.1).abs()) * self.zoom;
        Ok(Some(ResizeMatch {
            target: index,
            rect,
            distance,
        }))
    }

    // 이전 크기 기준은 해제 거리로, 새 기준은 실제 손잡이 보정 거리로 판정합니다.
    fn find(
        &self,
        horizontal: bool,
        targets: &[Target],
        previous: Option<usize>,
    ) -> Result<Option<ResizeMatch>, i32> {
        if let Some(index) = previous
            && let Some(held) = self.candidate(index, targets[index], horizontal)?
            && held.distance <= RELEASE
        {
            return Ok(Some(held));
        }
        let mut best: Option<ResizeMatch> = None;
        for (index, target) in targets.iter().enumerate() {
            if let Some(candidate) = self.candidate(index, *target, horizontal)?
                && candidate.distance <= ACQUIRE
                && best.is_none_or(|best| candidate.distance < best.distance)
            {
                best = Some(candidate);
            }
        }
        Ok(best)
    }
}

impl State {
    // 드래그 시작 시 활성·미선택 배치와 캔버스만 정렬 대상으로 보관합니다.
    unsafe fn create(input: &Input) -> Result<Self, i32> {
        let placements = unsafe { slice(input.placements, input.count)? };
        let active = ids(unsafe { slice(input.active, input.active_count)? })?;
        let excluded = ids(unsafe { slice(input.excluded, input.excluded_count)? })?;
        let count = placements
            .iter()
            .filter(|p| active.contains(&p.id) && !excluded.contains(&p.id))
            .count();
        let capacity = count
            .checked_add(1)
            .and_then(|n| n.checked_mul(3))
            .ok_or(ALLOCATION)?;
        let mut targets = [Vec::new(), Vec::new()];
        for axis in &mut targets {
            axis.try_reserve_exact(capacity).map_err(|_| ALLOCATION)?;
        }
        for rect in placements
            .iter()
            .filter(|p| active.contains(&p.id) && !excluded.contains(&p.id))
            .map(|p| p.rect)
            .chain((input.canvas.width > 0. && input.canvas.height > 0.).then_some(input.canvas))
        {
            add_targets(&mut targets[0], rect.x, rect.width, rect.y, rect.height);
            add_targets(&mut targets[1], rect.y, rect.height, rect.x, rect.width);
        }
        Ok(Self {
            selected: input.selected,
            targets,
            matches: [None; 2],
            resizing: [None; 2],
        })
    }

    // 각 축의 활성 여부와 임시 해제를 적용하여 이동 좌표·상태를 함께 갱신합니다.
    fn move_rect(&mut self, request: &Request) -> ResultData {
        let p = request.placement;
        let bypass = request.flags & 4 != 0;
        let x = if bypass || request.flags & 1 == 0 {
            None
        } else {
            find_move(
                p.x,
                p.width,
                request.zoom,
                &self.targets[0],
                self.matches[0],
            )
        };
        let y = if bypass || request.flags & 2 == 0 {
            None
        } else {
            find_move(
                p.y,
                p.height,
                request.zoom,
                &self.targets[1],
                self.matches[1],
            )
        };
        self.matches = [x, y];
        let rect = Rect {
            x: x.map_or(p.x, |m| self.targets[0][m.target].position - m.offset),
            y: y.map_or(p.y, |m| self.targets[1][m.target].position - m.offset),
            ..p
        };
        ResultData {
            rect,
            vertical: guide(x.map(|m| self.targets[0][m.target]), rect.y, rect.height),
            horizontal: guide(y.map(|m| self.targets[1][m.target]), rect.x, rect.width),
            flags: u32::from(x.is_some()) | (u32::from(y.is_some()) << 1),
            reserved: 0,
        }
    }

    // 모서리는 동일 비율 후보 하나를 선택하고 자유 변형은 각 축을 독립적으로 맞춥니다.
    fn resize(&mut self, request: &Request) -> Result<ResultData, i32> {
        let (sx, sy) = direction(request.handle)?;
        let locked = sx != 0. && sy != 0. && request.flags & (8 | 16) != 0;
        let context = ResizeContext {
            original: request.original,
            raw: request.placement,
            handle: request.handle,
            zoom: request.zoom,
            centered: request.flags & 32 != 0,
            locked,
        };
        let bypass = request.flags & 4 != 0;
        let mut x = if sx == 0. || bypass {
            None
        } else {
            context.find(true, &self.targets[0], self.resizing[0])?
        };
        let mut y = if sy == 0. || bypass {
            None
        } else {
            context.find(false, &self.targets[1], self.resizing[1])?
        };
        let mut rect = request.placement;
        let mut from_original = false;
        if locked {
            let best = match (x, y) {
                (None, y) => y,
                (x, None) => x,
                (Some(x), Some(y)) => Some(if x.distance <= y.distance { x } else { y }),
            };
            if let Some(best) = best {
                rect = best.rect;
                from_original = true;
            }
            let edge = handle_position(rect, request.handle)?;
            if x.is_some_and(|m| (edge.0 - self.targets[0][m.target].position).abs() > 0.000001) {
                x = None;
            }
            if y.is_some_and(|m| (edge.1 - self.targets[1][m.target].position).abs() > 0.000001) {
                y = None;
            }
        } else if x.is_some() || y.is_some() {
            rect = with_size(
                request.original,
                request.handle,
                x.map_or(request.placement.width, |m| m.rect.width),
                y.map_or(request.placement.height, |m| m.rect.height),
                context.centered,
            )?;
            from_original = true;
        }
        self.resizing = [x.map(|m| m.target), y.map(|m| m.target)];
        Ok(ResultData {
            rect,
            vertical: guide(x.map(|m| self.targets[0][m.target]), rect.y, rect.height),
            horizontal: guide(y.map(|m| self.targets[1][m.target]), rect.x, rect.width),
            flags: u32::from(x.is_some())
                | (u32::from(y.is_some()) << 1)
                | (u32::from(from_original) << 2),
            reserved: 0,
        })
    }
}

// 입력 데이터를 소유하는 드래그별 스냅 세션을 생성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_placement_snap_create(
    input: *const Input,
    output: *mut *mut Session,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(output) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let state = unsafe { State::create(&*input)? };
        let pointer =
            unsafe { std::alloc::alloc(std::alloc::Layout::new::<Session>()) }.cast::<Session>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            pointer.write(Session(Mutex::new(state)));
            *output = pointer;
        }
        Ok(())
    })
}

// 스냅 상태와 목표 배열의 소유권을 마지막 호출 뒤 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_placement_snap_destroy(handle: *mut Session) -> i32 {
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

// 동일 세션의 호출을 직렬화하고 이동·크기 스냅의 상태와 결과를 원자적으로 갱신합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_placement_snap_update(
    handle: *const Session,
    request: *const Request,
    output: *mut ResultData,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(request) || !aligned(output) {
            return Err(INVALID);
        }
        let request = unsafe { &*request };
        if request.reserved != 0
            || request.mode > 1
            || request.flags & !63 != 0
            || !request.zoom.is_finite()
            || request.zoom <= 0.
        {
            return Err(INVALID);
        }
        let mut state = unsafe { &*handle }.0.lock().map_err(|_| PANIC)?;
        if request.placement_id != state.selected
            || (request.mode == 1 && request.original_id != state.selected)
        {
            return Err(INVALID);
        }
        let result = if request.mode == 0 {
            state.move_rect(request)
        } else {
            state.resize(request)?
        };
        unsafe {
            *output = result;
        }
        Ok(())
    })
}
