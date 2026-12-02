use crate::{ALLOCATION, INVALID, boundary, frame_cache::Identity, preview_time};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Text {
    pub pointer: *const u16,
    pub length: usize,
}
#[repr(C)]
pub struct EntryInput {
    pub track: [u8; 16],
    pub source: [u8; 16],
    pub start: i64,
    pub end: i64,
    pub effect: u32,
    pub reserved: u32,
    pub descriptor: Text,
}
#[repr(C)]
pub struct Input {
    pub identity: Identity,
    pub duration: i64,
    pub global: Text,
    pub entries: *const EntryInput,
    pub count: usize,
    pub layers: *const [u8; 16],
    pub layer_count: usize,
    pub effect_ends: *const i64,
    pub effect_count: usize,
}
#[repr(C)]
#[derive(Default)]
pub struct Metadata {
    pub total: i64,
    pub count: usize,
}
#[repr(C)]
#[derive(Default)]
pub struct SegmentInfo {
    pub start: i64,
    pub end: i64,
    pub token_length: usize,
    pub source_count: usize,
}

struct Entry {
    source: [u8; 16],
    effect: bool,
    escaped: Vec<u16>,
}
struct Segment {
    start: i64,
    end: i64,
    token: Vec<u16>,
    sources: Vec<[u8; 16]>,
}
pub struct Plan {
    identity: Identity,
    total: i64,
    segments: Vec<Segment>,
}

// 포인터 정렬과 바이트 길이를 검증한 호출 동안만 빌린 보기를 생성합니다.
unsafe fn slice<'a, T>(pointer: *const T, count: usize) -> Result<&'a [T], i32> {
    if count == 0 {
        return Ok(&[]);
    }
    if !aligned(pointer) || count > isize::MAX as usize / size_of::<T>() {
        return Err(INVALID);
    }
    Ok(unsafe { std::slice::from_raw_parts(pointer, count) })
}

// 고정된 ASCII 문법을 UTF-16 결과에 추가합니다.
fn ascii(output: &mut Vec<u16>, value: &str) {
    output.extend(value.bytes().map(u16::from));
}

// 기본 JSON 문자열의 숫자 이스케이프를 대문자 16진수로 기록합니다.
fn hex(output: &mut Vec<u16>, value: u16) {
    ascii(output, "\\u");
    for shift in [12, 8, 4, 0] {
        output.push(u16::from(
            b"0123456789ABCDEF"[((value >> shift) & 15) as usize],
        ));
    }
}

// 기존 기본 JSON 인코더의 문자열 규칙을 유지하고 입력별 이스케이프는 한 번만 만듭니다.
fn escaped(input: &[u16]) -> Result<Vec<u16>, i32> {
    let length = input
        .len()
        .checked_mul(6)
        .and_then(|value| value.checked_add(2))
        .ok_or(ALLOCATION)?;
    let mut result = Vec::new();
    result.try_reserve_exact(length).map_err(|_| ALLOCATION)?;
    result.push(34);
    let mut index = 0;
    while index < input.len() {
        let value = input[index];
        index += 1;
        match value {
            8 => ascii(&mut result, "\\b"),
            9 => ascii(&mut result, "\\t"),
            10 => ascii(&mut result, "\\n"),
            12 => ascii(&mut result, "\\f"),
            13 => ascii(&mut result, "\\r"),
            92 => ascii(&mut result, "\\\\"),
            32..=126 if ![34, 38, 39, 43, 60, 62, 96].contains(&value) => result.push(value),
            0xd800..=0xdbff if index < input.len() && (0xdc00..=0xdfff).contains(&input[index]) => {
                hex(&mut result, value);
                hex(&mut result, input[index]);
                index += 1;
            }
            0xd800..=0xdfff => hex(&mut result, 0xfffd),
            _ => hex(&mut result, value),
        }
    }
    result.push(34);
    Ok(result)
}

impl Plan {
    // 경계 이벤트로 활성 레이어를 갱신하여 구간마다 전체 원본을 다시 검색하지 않습니다.
    unsafe fn read(input: &Input) -> Result<Self, i32> {
        let profile = input.identity.profile;
        let bytes = i64::from(profile[0])
            .checked_mul(i64::from(profile[1]))
            .and_then(|value| value.checked_mul(4))
            .ok_or(INVALID)?;
        if input.identity.reserved != 0
            || profile[..4].iter().any(|value| *value <= 0)
            || ![1, 2, 4, 8].contains(&profile[4])
            || bytes > 256 * 1024 * 1024
        {
            return Err(INVALID);
        }
        let mut total = preview_time::calculate(0, input.duration, profile[2], profile[3])?.max(1);
        for &end in unsafe { slice(input.effect_ends, input.effect_count)? } {
            total = total.max(preview_time::calculate(2, end, profile[2], profile[3])?);
        }
        let global = escaped(unsafe { slice(input.global.pointer, input.global.length)? })?;
        let inputs = unsafe { slice(input.entries, input.count)? };
        let layers = unsafe { slice(input.layers, input.layer_count)? };
        let mut entries = Vec::new();
        entries
            .try_reserve_exact(inputs.len())
            .map_err(|_| ALLOCATION)?;
        let mut groups: HashMap<[u8; 16], Vec<usize>> = HashMap::new();
        groups.try_reserve(inputs.len()).map_err(|_| ALLOCATION)?;
        let mut boundaries = BTreeSet::from([0, total]);
        let mut events: BTreeMap<i64, Vec<(usize, bool)>> = BTreeMap::new();
        for (index, item) in inputs.iter().enumerate() {
            if item.effect > 1 || item.reserved != 0 {
                return Err(INVALID);
            }
            let kind = if item.effect == 0 { 0 } else { 2 };
            let start = preview_time::calculate(kind, item.start, profile[2], profile[3])?;
            let end = preview_time::calculate(kind, item.end, profile[2], profile[3])?;
            for edge in [start, end] {
                if (0..=total).contains(&edge) {
                    boundaries.insert(edge);
                }
            }
            if start < end && end > 0 && start < total {
                events.entry(start.max(0)).or_default().push((index, true));
                events
                    .entry(end.min(total))
                    .or_default()
                    .push((index, false));
            }
            groups.entry(item.track).or_default().push(index);
            entries.push(Entry {
                source: item.source,
                effect: item.effect != 0,
                escaped: escaped(unsafe {
                    slice(item.descriptor.pointer, item.descriptor.length)?
                })?,
            });
        }
        let mut display = Vec::new();
        let mut references: Vec<Vec<usize>> = (0..entries.len()).map(|_| Vec::new()).collect();
        for layer in layers {
            if let Some(indices) = groups.get(layer) {
                display.try_reserve(indices.len()).map_err(|_| ALLOCATION)?;
                for &index in indices {
                    references[index].push(display.len());
                    display.push(index);
                }
            }
        }
        let boundaries: Vec<_> = boundaries.into_iter().collect();
        let mut segments = Vec::new();
        segments
            .try_reserve_exact(boundaries.len() - 1)
            .map_err(|_| ALLOCATION)?;
        let mut visible = BTreeSet::new();
        let mut sources = BTreeSet::new();
        for pair in boundaries.windows(2) {
            let start = pair[0];
            if let Some(changes) = events.get(&start) {
                for &(index, add) in changes {
                    for &order in &references[index] {
                        if add {
                            visible.insert(order);
                        } else {
                            visible.remove(&order);
                        }
                    }
                    if !entries[index].effect {
                        if add {
                            sources.insert(index);
                        } else {
                            sources.remove(&index);
                        }
                    }
                }
            }
            let mut length = global.len().checked_add(25).ok_or(ALLOCATION)?;
            for &order in &visible {
                length = length
                    .checked_add(entries[display[order]].escaped.len())
                    .and_then(|value| value.checked_add(1))
                    .ok_or(ALLOCATION)?;
            }
            let mut token = Vec::new();
            token.try_reserve_exact(length).map_err(|_| ALLOCATION)?;
            ascii(&mut token, "{\"Global\":");
            token.extend_from_slice(&global);
            ascii(&mut token, ",\"Layers\":[");
            for (index, &order) in visible.iter().enumerate() {
                if index != 0 {
                    token.push(44);
                }
                token.extend_from_slice(&entries[display[order]].escaped);
            }
            ascii(&mut token, "]}");
            let mut seen = HashSet::new();
            seen.try_reserve(sources.len()).map_err(|_| ALLOCATION)?;
            let mut ids = Vec::new();
            ids.try_reserve_exact(sources.len())
                .map_err(|_| ALLOCATION)?;
            for &index in &sources {
                let id = entries[index].source;
                if seen.insert(id) {
                    ids.push(id);
                }
            }
            segments.push(Segment {
                start,
                end: pair[1],
                token,
                sources: ids,
            });
        }
        Ok(Self {
            identity: input.identity,
            total,
            segments,
        })
    }

    // 정렬된 구간에서 프레임을 포함하는 항목을 이진 검색합니다.
    fn index(&self, frame: i64) -> Result<usize, i32> {
        if frame < 0 || frame >= self.total {
            return Err(INVALID);
        }
        Ok(self
            .segments
            .partition_point(|segment| segment.end <= frame))
    }
}

// 구조체 포인터를 읽기 전에 널과 정렬을 확인합니다.
fn aligned<T>(pointer: *const T) -> bool {
    !pointer.is_null() && (pointer as usize).is_multiple_of(align_of::<T>())
}

// 호출자 데이터를 독립 구간·문자열로 변환한 후 불변 계획을 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_plan_create(
    input: *const Input,
    output: *mut *mut Plan,
    metadata: *mut Metadata,
) -> i32 {
    boundary(|| {
        if !aligned(input) || !aligned(output) || !aligned(metadata) {
            return Err(INVALID);
        }
        unsafe {
            *output = std::ptr::null_mut();
        }
        let plan = unsafe { Plan::read(&*input)? };
        let pointer =
            unsafe { std::alloc::alloc(std::alloc::Layout::new::<Plan>()) }.cast::<Plan>();
        if pointer.is_null() {
            return Err(ALLOCATION);
        }
        unsafe {
            *metadata = Metadata {
                total: plan.total,
                count: plan.segments.len(),
            };
            pointer.write(plan);
            *output = pointer;
        }
        Ok(())
    })
}

// 계획 객체의 마지막 관리 참조가 끝났을 때 독립 네이티브 데이터를 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_plan_destroy(handle: *mut Plan) -> i32 {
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

// 생성 후 한 번 사용할 구간 길이와 내용 사본을 호출자 버퍼에 전달합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_plan_segment(
    handle: *const Plan,
    index: usize,
    copy: u32,
    info: *mut SegmentInfo,
    token: *mut u16,
    token_capacity: usize,
    sources: *mut [u8; 16],
    source_capacity: usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(info) || copy > 1 {
            return Err(INVALID);
        }
        let segment = unsafe { &*handle }.segments.get(index).ok_or(INVALID)?;
        if copy != 0 {
            if token_capacity < segment.token.len()
                || source_capacity < segment.sources.len()
                || (!segment.token.is_empty() && !aligned(token))
                || (!segment.sources.is_empty() && !aligned(sources))
            {
                return Err(INVALID);
            }
            unsafe {
                if !segment.token.is_empty() {
                    std::ptr::copy_nonoverlapping(
                        segment.token.as_ptr(),
                        token,
                        segment.token.len(),
                    );
                }
                if !segment.sources.is_empty() {
                    std::ptr::copy_nonoverlapping(
                        segment.sources.as_ptr(),
                        sources,
                        segment.sources.len(),
                    );
                }
            }
        }
        unsafe {
            *info = SegmentInfo {
                start: segment.start,
                end: segment.end,
                token_length: segment.token.len(),
                source_count: segment.sources.len(),
            };
        }
        Ok(())
    })
}

// 같은 픽셀의 전체 시간축인지 해시 없이 비교합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_plan_equal(
    left: *const Plan,
    right: *const Plan,
    output: *mut u32,
) -> i32 {
    boundary(|| {
        if !aligned(left) || !aligned(right) || !aligned(output) {
            return Err(INVALID);
        }
        let (left, right) = unsafe { (&*left, &*right) };
        let equal = left.identity == right.identity
            && left.total == right.total
            && left.segments.len() == right.segments.len()
            && left
                .segments
                .iter()
                .zip(&right.segments)
                .all(|(a, b)| a.start == b.start && a.end == b.end && a.token == b.token);
        unsafe {
            *output = u32::from(equal);
        }
        Ok(())
    })
}

// 프레임에 해당하는 구간의 번호만 조회하여 문자열 사본을 반복 생성하지 않습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_preview_plan_index(
    handle: *const Plan,
    frame: i64,
    output: *mut usize,
) -> i32 {
    boundary(|| {
        if !aligned(handle) || !aligned(output) {
            return Err(INVALID);
        }
        let index = unsafe { &*handle }.index(frame)?;
        unsafe {
            *output = index;
        }
        Ok(())
    })
}
