use crate::{
    ALLOCATION, boundary,
    decimal::Decimal,
    geometry::Rect,
    placement_geometry::{Crop, Placement, ezshot_canvas_bounds},
    placement_group::slice,
    timeline_edit::{Settings, has_frame},
    timeline_history::{FORMAT, MAGIC, Reader, guid, long, real},
    timeline_time::{self, Clip},
};
use std::collections::{HashMap, HashSet};
type Guid = [u8; 16];
const EMPTY: Guid = [0; 16];

struct Project<'a> {
    schema: i32,
    id: Guid,
    settings: &'a [u8],
    view: &'a [u8],
    background: Option<&'a [u8]>,
    retained: Option<&'a [u8]>,
    lists: [Vec<&'a [u8]>; 5],
    layers: Vec<Guid>,
}

// 고정 헤더에서 부호 있는 정수를 읽습니다.
fn integer(data: &[u8], offset: usize) -> i32 {
    i32::from_le_bytes(data[offset..offset + 4].try_into().unwrap())
}

// 의미 검증 전에 레코드의 고정·가변 필드 길이만 확인합니다.
fn shape(kind: usize, data: &[u8]) -> Result<(), i32> {
    if data.is_empty() {
        return Ok(());
    }
    let mut r = Reader { data, position: 0 };
    match kind {
        0 => {
            r.take(104)?;
        }
        // 영상 트랙은 음소거 뒤에 화면 표시 여부가 더 올 수 있습니다.
        1 => {
            r.take(16)?;
            r.nullable_text()?;
            r.boolean()?;
            if r.end().is_err() {
                r.boolean()?;
            }
        }
        4 => {
            r.take(16)?;
            r.nullable_text()?;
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
                r.nullable_text()?;
                r.nullable_text()?;
                r.take(24)?;
                r.nullable_text()?;
                r.nullable_text()?;
                r.nullable_text()?;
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

// 검증 동안만 전달 버퍼를 빌리고 잘못된 길이는 계산 전에 거부합니다.
fn parse(data: &[u8]) -> Result<Project<'_>, i32> {
    let mut r = Reader { data, position: 0 };
    if r.count()? != MAGIC as usize {
        return Err(FORMAT);
    }
    let schema = i32::from_le_bytes(r.array()?);
    let id = r.array()?;
    let settings = r.take(24)?;
    let view = r.take(40)?;
    let background = r.nullable_text()?;
    let retained = if r.boolean()? {
        Some(r.take(24)?)
    } else {
        None
    };
    let mut lists: [Vec<&[u8]>; 5] = std::array::from_fn(|_| Vec::new());
    for (kind, list) in lists.iter_mut().enumerate() {
        let count = r.count()?;
        if count > r.data.len().saturating_sub(r.position) / 4 {
            return Err(FORMAT);
        }
        list.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        for _ in 0..count {
            let length = r.count()?;
            let bytes = r.take(length)?;
            shape(kind, bytes)?;
            list.push(bytes);
        }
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
    Ok(Project {
        schema,
        id,
        settings,
        view,
        background,
        retained,
        lists,
        layers,
    })
}

// .NET의 UTF-16 공백 판정에 해당하는 유니코드 코드 단위를 검사합니다.
fn whitespace(value: u16) -> bool {
    matches!(value, 0x0009..=0x000d | 0x0020 | 0x0085 | 0x00a0 | 0x1680 | 0x2000..=0x200a | 0x2028 | 0x2029 | 0x202f | 0x205f | 0x3000)
}
// 널·빈 문자열·공백 문자열을 같은 이름 오류로 처리합니다.
fn blank(value: Option<&[u8]>) -> bool {
    value.is_none_or(|v| {
        v.as_chunks::<2>()
            .0
            .iter()
            .all(|c| whitespace(u16::from_le_bytes([c[0], c[1]])))
    })
}
// 트랙 이름의 UTF-16 코드 단위만 빌립니다.
fn name(data: &[u8]) -> Result<Option<&[u8]>, i32> {
    Reader { data, position: 16 }.nullable_text()
}
// 널 항목은 호출자가 정한 순서에서 제외하고 식별자 집합을 만듭니다.
fn identifiers(items: &[&[u8]]) -> Result<HashSet<Guid>, i32> {
    let mut ids = HashSet::new();
    ids.try_reserve(items.len()).map_err(|_| ALLOCATION)?;
    for item in items.iter().filter(|item| !item.is_empty()) {
        ids.insert(guid(item, 0));
    }
    Ok(ids)
}
// 기존 색상 검사와 같은 길이·문자 집합을 사용합니다.
fn color(value: Option<&[u8]>) -> bool {
    let Some(value) = value else {
        return false;
    };
    value.len() == 18
        && value[0] == b'#'
        && value[1] == 0
        && value[2..]
            .as_chunks::<2>()
            .0
            .iter()
            .all(|c| c[1] == 0 && c[0].is_ascii_hexdigit())
}
// 정렬 문자열은 대소문자·널을 바꾸지 않고 비교합니다.
fn text_equals(value: Option<&[u8]>, expected: &[u8]) -> bool {
    value.is_some_and(|v| {
        v.len() == expected.len() * 2
            && v.as_chunks::<2>()
                .0
                .iter()
                .zip(expected)
                .all(|(c, b)| c[0] == *b && c[1] == 0)
    })
}
// 클립의 시간 필드를 공통 Rust 시간 계산에 연결합니다.
fn clip(data: &[u8]) -> Clip {
    Clip {
        start: long(data, 88),
        source_in: long(data, 32),
        source_out: long(data, 40),
        speed: real(data, 96),
    }
}
// 도형·배치의 크기와 양 끝점이 유한한 양수 영역인지 확인합니다.
fn valid_rect(x: f64, y: f64, width: f64, height: f64) -> bool {
    [x, y, width, height, x + width, y + height]
        .iter()
        .all(|v| v.is_finite())
        && width > 0.
        && height > 0.
}

// 효과의 스타일 필드를 기존 값 범위와 이름 규칙으로 검증합니다.
fn style(data: &[u8]) -> Result<bool, i32> {
    let mut r = Reader { data, position: 84 };
    if !r.boolean()? {
        return Ok(false);
    }
    let stroke = r.nullable_text()?;
    let fill = r.nullable_text()?;
    let values = r.take(24)?;
    let family = r.nullable_text()?;
    let text = r.nullable_text()?;
    let alignment = r.nullable_text()?;
    let strength = f64::from_le_bytes(r.array()?);
    Ok(color(stroke)
        && color(fill)
        && real(values, 0).is_finite()
        && real(values, 0) >= 0.
        && real(values, 8).is_finite()
        && real(values, 8) >= 0.
        && real(values, 8) <= 1.
        && real(values, 16).is_finite()
        && real(values, 16) > 0.
        && !blank(family)
        && text.is_some()
        && [
            b"Left".as_slice(),
            b"Center".as_slice(),
            b"Right".as_slice(),
        ]
        .iter()
        .any(|v| text_equals(alignment, v))
        && strength.is_finite()
        && strength > 0.)
}

// 같은 트랙의 구간을 안정적인 시작 순서로 비교하여 겹침만 거부합니다.
fn overlaps(items: &[&[u8]], effects: bool) -> Result<(), i32> {
    let mut groups: HashMap<Guid, Vec<usize>> = HashMap::new();
    groups.try_reserve(items.len()).map_err(|_| ALLOCATION)?;
    for (index, item) in items.iter().enumerate() {
        let group = groups
            .entry(guid(item, if effects { 16 } else { 56 }))
            .or_default();
        group.try_reserve(1).map_err(|_| ALLOCATION)?;
        group.push(index);
    }
    for group in groups.values_mut() {
        group.sort_unstable_by_key(|&index| {
            (long(items[index], if effects { 36 } else { 88 }), index)
        });
        let mut end = 0i128;
        for &index in group.iter() {
            let item = items[index];
            let start = i128::from(long(item, if effects { 36 } else { 88 }));
            if start < end {
                return Err(if effects { 62 } else { 55 });
            }
            end = if effects {
                i128::from(long(item, 44))
            } else {
                start + i128::from(timeline_time::base_duration(clip(item))?)
            };
        }
    }
    Ok(())
}

// 모든 배치와 자르기의 공통 검증을 마친 뒤 전체 길이까지 확인합니다.
fn geometry_and_duration(project: &Project<'_>, settings: Settings) -> Result<(), i32> {
    let mut placements = Vec::new();
    placements
        .try_reserve_exact(project.lists[2].len())
        .map_err(|_| ALLOCATION)?;
    for &data in &project.lists[2] {
        let cropped = data[50] != 0;
        placements.push(Placement {
            id: guid(data, 0),
            rect: Rect {
                x: real(data, 16),
                y: real(data, 24),
                width: real(data, 32),
                height: real(data, 40),
            },
            crop: if cropped {
                Crop {
                    left: real(data, 51),
                    top: real(data, 59),
                    right: real(data, 67),
                    bottom: real(data, 75),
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
    references.extend(project.lists[0].iter().map(|c| guid(c, 72)));
    let mut fallback = Rect {
        x: 0.,
        y: 0.,
        width: 0.,
        height: 0.,
    };
    if !project.lists[0].is_empty() || !project.lists[3].is_empty() {
        fallback = if let Some(bounds) = project.retained {
            Rect {
                x: real(bounds, 0),
                y: real(bounds, 8),
                width: f64::from(integer(bounds, 16)),
                height: f64::from(integer(bounds, 20)),
            }
        } else {
            Rect {
                x: 0.,
                y: 0.,
                width: f64::from(integer(project.settings, 0)),
                height: f64::from(integer(project.settings, 4)),
            }
        };
    }
    let mut bounds = fallback;
    let status = unsafe {
        ezshot_canvas_bounds(
            placements.as_ptr(),
            placements.len(),
            references.as_ptr(),
            references.len(),
            fallback,
            &mut bounds,
        )
    };
    if status != 0 {
        return Err(status);
    }
    let mut clips = Vec::new();
    clips
        .try_reserve_exact(project.lists[0].len())
        .map_err(|_| ALLOCATION)?;
    clips.extend(project.lists[0].iter().map(|data| clip(data)));
    timeline_time::output(
        Decimal::integer(i128::from(timeline_time::raw_duration(&clips)?))?,
        settings.speed,
    )?;
    Ok(())
}

// 공개 검증의 오류 우선순서·단락 평가와 기존 메시지 분류를 유지합니다.
fn validate(project: &Project<'_>) -> Result<(), i32> {
    if project.schema != 7 {
        return Err(50);
    }
    let s = project.settings;
    let view = project.view;
    let settings = Settings {
        speed: real(s, 16),
        numerator: integer(s, 8),
        denominator: integer(s, 12),
    };
    if project.id == EMPTY
        || integer(s, 0) <= 0
        || integer(s, 4) <= 0
        || settings.numerator <= 0
        || settings.denominator <= 0
        || !settings.speed.is_finite()
        || settings.speed <= 0.
        || !real(view, 8).is_finite()
        || real(view, 8) <= 0.
        || long(view, 0) < 0
        || !real(view, 16).is_finite()
        || real(view, 16) <= 0.
        || !real(view, 24).is_finite()
        || !real(view, 32).is_finite()
    {
        return Err(51);
    }
    if project.lists[..3]
        .iter()
        .any(|list| list.iter().any(|item| item.is_empty()))
    {
        return Err(52);
    }
    let tracks = identifiers(&project.lists[1])?;
    let placements = identifiers(&project.lists[2])?;
    if tracks.contains(&EMPTY)
        || placements.contains(&EMPTY)
        || tracks.len() != project.lists[1].len()
        || placements.len() != project.lists[2].len()
        || identifiers(&project.lists[0])?.len() != project.lists[0].len()
    {
        return Err(53);
    }
    for track in &project.lists[1] {
        if blank(name(track)?) {
            return Err(53);
        }
    }
    for &data in &project.lists[0] {
        let value = clip(data);
        if guid(data, 0) == EMPTY
            || guid(data, 16) == EMPTY
            || value.source_in < 0
            || value.source_out <= value.source_in
            || long(data, 48) != 0
            || value.start < 0
            || !tracks.contains(&guid(data, 56))
            || !placements.contains(&guid(data, 72))
            || !has_frame(
                value.source_out - value.source_in,
                settings,
                timeline_time::effective(value, settings.speed)?,
            )?
            || i128::from(value.start) + i128::from(timeline_time::base_duration(value)?)
                > i128::from(i64::MAX)
        {
            return Err(54);
        }
    }
    overlaps(&project.lists[0], false)?;
    let effect_tracks = identifiers(&project.lists[4])?;
    let mut all_tracks = tracks.clone();
    all_tracks.extend(effect_tracks.iter().copied());
    let count = project.lists[1].len() + project.lists[4].iter().filter(|t| !t.is_empty()).count();
    let layer_ids: HashSet<_> = project.layers.iter().copied().collect();
    if all_tracks.len() != count
        || project.layers.len() != count
        || layer_ids.len() != count
        || all_tracks != layer_ids
    {
        return Err(56);
    }
    if !color(project.background) {
        return Err(57);
    }
    if project.retained.is_some_and(|b| {
        !valid_rect(
            real(b, 0),
            real(b, 8),
            f64::from(integer(b, 16)),
            f64::from(integer(b, 20)),
        )
    }) {
        return Err(58);
    }
    for data in &project.lists[4] {
        if data.is_empty() || guid(data, 0) == EMPTY || blank(name(data)?) {
            return Err(59);
        }
    }
    if project.lists[3].iter().any(|e| e.is_empty()) {
        return Err(59);
    }
    if effect_tracks.len() != project.lists[4].len()
        || identifiers(&project.lists[3])?.len() != project.lists[3].len()
    {
        return Err(60);
    }
    for &data in &project.lists[3] {
        let start = long(data, 36);
        let end = long(data, 44);
        if guid(data, 0) == EMPTY
            || !effect_tracks.contains(&guid(data, 16))
            || !(0..=6).contains(&integer(data, 32))
            || start < 0
            || end <= start
            || !has_frame(end - start, settings, 1.)?
            || !valid_rect(
                real(data, 52),
                real(data, 60),
                real(data, 68),
                real(data, 76),
            )
            || !style(data)?
        {
            return Err(61);
        }
    }
    overlaps(&project.lists[3], true)?;
    geometry_and_duration(project, settings)
}

// 형식 검증과 의미 검증을 Rust 내부에서 끝내고 예외 분류만 반환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_validate(data: *const u8, length: usize) -> i32 {
    boundary(|| validate(&parse(unsafe { slice(data, length)? })?))
}
