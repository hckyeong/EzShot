use super::{HostResult, check, model::*};
use ezshot_native::{timeline_history as native, timeline_validate};
use std::ptr::{self, NonNull};
use uuid::Uuid;

const MAGIC: u32 = 0x32535a45;
const BAD_STATE: &str = "영상 편집 상태의 내부 형식이 유효하지 않습니다.";

#[derive(Default)]
struct Writer(Vec<u8>);
impl Writer {
    // 네이티브 이력의 32비트 정수를 씁니다.
    fn int(&mut self, value: i32) {
        self.0.extend(value.to_le_bytes());
    }
    // 네이티브 이력의 부호 있는 64비트 틱을 씁니다.
    fn long(&mut self, value: i64) {
        self.0.extend(value.to_le_bytes());
    }
    // 값 비교에서 동일한 양·음의 0을 정규화합니다.
    fn real(&mut self, value: f64) {
        self.0
            .extend((if value == 0.0 { 0.0 } else { value }).to_le_bytes());
    }
    // 윈도우 방식의 GUID 바이트를 씁니다.
    fn id(&mut self, value: Uuid) {
        self.0.extend(value.to_bytes_le());
    }
    // 네이티브가 검사할 한 바이트 불리언을 씁니다.
    fn flag(&mut self, value: bool) {
        self.0.push(u8::from(value));
    }
    // 기존 이력 포맷의 길이 있는 UTF-16 문자열을 씁니다.
    fn text(&mut self, value: &str) {
        self.int(value.encode_utf16().count() as i32);
        for unit in value.encode_utf16() {
            self.0.extend(unit.to_le_bytes());
        }
    }
    // 각 항목에 독립 길이를 부여해 기존 노드 공유 형식을 유지합니다.
    fn list<T>(&mut self, input: &[T], encode: impl Fn(&mut Self, &T)) {
        self.int(input.len() as i32);
        for value in input {
            let start = self.0.len();
            self.int(0);
            encode(self, value);
            let size = (self.0.len() - start - 4) as i32;
            self.0[start..start + 4].copy_from_slice(&size.to_le_bytes());
        }
    }
    // 배치 또는 효과의 세계 좌표 네 개를 기록합니다.
    fn rect(&mut self, rect: Rect) {
        for value in [rect.x, rect.y, rect.width, rect.height] {
            self.real(value);
        }
    }
    // 단일 효과의 문자열과 도형 설정을 기록합니다.
    fn style(&mut self, style: &Style) {
        self.text(&style.stroke_color);
        self.text(&style.fill_color);
        for value in [style.stroke_width, style.opacity, style.font_size] {
            self.real(value);
        }
        self.text(&style.font_family);
        self.text(&style.text);
        self.text(&style.text_alignment);
        self.real(style.strength);
        for value in [style.ellipse_mask, style.arrow_at_start, style.arrow_at_end] {
            self.flag(value);
        }
    }
}

struct Reader<'a>(&'a [u8]);
impl<'a> Reader<'a> {
    // 남은 길이가 충분할 때만 다음 레코드를 빌립니다.
    fn take(&mut self, length: usize) -> HostResult<&'a [u8]> {
        let (head, tail) = self
            .0
            .split_at_checked(length)
            .ok_or_else(|| BAD_STATE.to_owned())?;
        self.0 = tail;
        Ok(head)
    }
    // 길이가 고정된 원시 값을 정렬에 의존하지 않고 읽습니다.
    fn array<const N: usize>(&mut self) -> HostResult<[u8; N]> {
        self.take(N)?.try_into().map_err(|_| BAD_STATE.into())
    }
    // 32비트 필드를 읽습니다.
    fn int(&mut self) -> HostResult<i32> {
        Ok(i32::from_le_bytes(self.array()?))
    }
    // 64비트 시간 필드를 읽습니다.
    fn tick(&mut self) -> HostResult<Tick> {
        Ok(Tick(i64::from_le_bytes(self.array()?)))
    }
    // 기존 상태의 배속·좌표 실수 필드를 읽습니다.
    fn real(&mut self) -> HostResult<f64> {
        Ok(f64::from_le_bytes(self.array()?))
    }
    // 윈도우 GUID의 혼합 엔디언을 표준 UUID로 돌려놓습니다.
    fn id(&mut self) -> HostResult<Uuid> {
        Ok(Uuid::from_bytes_le(self.array()?))
    }
    // 불리언 이외의 비트를 손상된 레코드로 처리합니다.
    fn flag(&mut self) -> HostResult<bool> {
        match self.array::<1>()?[0] {
            0 => Ok(false),
            1 => Ok(true),
            _ => Err(BAD_STATE.into()),
        }
    }
    // 요청 길이의 곱이 남은 입력 안에 드는지 검사합니다.
    fn count(&mut self, size: usize) -> HostResult<usize> {
        let count = usize::try_from(self.int()?).map_err(|_| BAD_STATE.to_owned())?;
        if count > self.0.len() / size {
            return Err(BAD_STATE.into());
        }
        Ok(count)
    }
    // 저장된 UTF-16 텍스트를 엄격하게 복원합니다.
    fn text(&mut self) -> HostResult<String> {
        let length = self.count(2)?;
        let units: Vec<_> = self
            .take(length * 2)?
            .chunks_exact(2)
            .map(|c| u16::from_le_bytes([c[0], c[1]]))
            .collect();
        String::from_utf16(&units).map_err(|_| BAD_STATE.into())
    }
    // 각 항목이 자신의 길이를 정확히 소비한 경우에만 복원합니다.
    fn list<T>(&mut self, decode: impl Fn(&mut Reader<'_>) -> HostResult<T>) -> HostResult<Vec<T>> {
        let count = self.count(4)?;
        let mut values = Vec::with_capacity(count);
        for _ in 0..count {
            let length = self.count(1)?;
            let mut item = Reader(self.take(length)?);
            values.push(decode(&mut item)?);
            if !item.0.is_empty() {
                return Err(BAD_STATE.into());
            }
        }
        Ok(values)
    }
    // 도형 및 영상 배치의 네 실수 경계를 복원합니다.
    fn rect(&mut self) -> HostResult<Rect> {
        Ok(Rect {
            x: self.real()?,
            y: self.real()?,
            width: self.real()?,
            height: self.real()?,
        })
    }
    // 기존 효과의 글꼴, 색상 및 필터값을 복원합니다.
    fn style(&mut self) -> HostResult<Style> {
        Ok(Style {
            stroke_color: self.text()?,
            fill_color: self.text()?,
            stroke_width: self.real()?,
            opacity: self.real()?,
            font_size: self.real()?,
            font_family: self.text()?,
            text: self.text()?,
            text_alignment: self.text()?,
            strength: self.real()?,
            ellipse_mask: self.flag()?,
            arrow_at_start: self.flag()?,
            arrow_at_end: self.flag()?,
        })
    }
}

// 공개 저장 모델을 기존 네이티브 상태 전달 규약으로 기록합니다.
fn encode(project: &Project) -> Vec<u8> {
    let mut w = Writer::default();
    w.int(MAGIC as i32);
    w.int(project.schema_version);
    w.id(project.project_id);
    let settings = project.settings;
    for value in [
        settings.width,
        settings.height,
        settings.frame_rate_numerator,
        settings.frame_rate_denominator,
    ] {
        w.int(value);
    }
    w.real(settings.playback_speed);
    w.long(project.playhead.0);
    w.real(project.pixels_per_second);
    let view = project.composition_view;
    for value in [view.zoom, view.offset_x, view.offset_y] {
        w.real(value);
    }
    w.text(&project.background_color);
    w.flag(project.retained_canvas_bounds.is_some());
    if let Some(rect) = project.retained_canvas_bounds {
        w.real(rect.x);
        w.real(rect.y);
        w.int(rect.width as i32);
        w.int(rect.height as i32);
    }
    w.list(&project.clips, |w, c| {
        w.id(c.id);
        w.id(c.asset_id);
        w.long(c.source_in.0);
        w.long(c.source_out.0);
        w.long(c.gap_before.0);
        w.id(c.track_id);
        w.id(c.placement_id);
        w.long(c.start.0);
        w.real(c.playback_speed);
    });
    w.list(&project.tracks, |w, t| {
        w.id(t.id);
        w.text(&t.name);
        w.flag(t.is_muted);
        w.flag(t.is_visible);
    });
    w.list(&project.placements, |w, p| {
        w.id(p.id);
        w.rect(p.rect);
        w.flag(p.preserve_aspect);
        w.flag(p.stretch);
        w.flag(p.crop.is_some());
        if let Some(c) = p.crop {
            for value in [c.left, c.top, c.right, c.bottom] {
                w.real(value);
            }
        }
    });
    w.list(&project.effects, |w, e| {
        w.id(e.id);
        w.id(e.track_id);
        w.int(e.kind);
        w.long(e.start.0);
        w.long(e.end.0);
        w.rect(e.rect);
        w.flag(true);
        w.style(&e.style);
        for value in [e.is_visible, e.flip_x, e.flip_y] {
            w.flag(value);
        }
    });
    w.list(&project.effect_tracks, |w, t| {
        w.id(t.id);
        w.text(&t.name);
        w.flag(t.is_visible);
    });
    w.int(project.layer_order.len() as i32);
    for &id in &project.layer_order {
        w.id(id);
    }
    w.0
}

// 실행 취소·다시 실행 결과를 현재 조립 모델로 복원합니다.
fn decode(data: &[u8]) -> HostResult<Project> {
    let mut r = Reader(data);
    if r.int()? as u32 != MAGIC {
        return Err(BAD_STATE.into());
    }
    let schema_version = r.int()?;
    let project_id = r.id()?;
    let settings = Settings {
        width: r.int()?,
        height: r.int()?,
        frame_rate_numerator: r.int()?,
        frame_rate_denominator: r.int()?,
        playback_speed: r.real()?,
    };
    let playhead = r.tick()?;
    let pixels_per_second = r.real()?;
    let composition_view = View {
        zoom: r.real()?,
        offset_x: r.real()?,
        offset_y: r.real()?,
    };
    let background_color = r.text()?;
    let retained_canvas_bounds = if r.flag()? {
        Some(Rect {
            x: r.real()?,
            y: r.real()?,
            width: f64::from(r.int()?),
            height: f64::from(r.int()?),
        })
    } else {
        None
    };
    let clips = r.list(|r| {
        Ok(Clip {
            id: r.id()?,
            asset_id: r.id()?,
            source_in: r.tick()?,
            source_out: r.tick()?,
            gap_before: r.tick()?,
            track_id: r.id()?,
            placement_id: r.id()?,
            start: r.tick()?,
            playback_speed: r.real()?,
        })
    })?;
    let tracks = r.list(|r| {
        Ok(Track {
            id: r.id()?,
            name: r.text()?,
            is_muted: r.flag()?,
            is_visible: r.flag()?,
        })
    })?;
    let placements = r.list(|r| {
        let id = r.id()?;
        let rect = r.rect()?;
        let preserve_aspect = r.flag()?;
        let stretch = r.flag()?;
        let crop = if r.flag()? {
            Some(Crop {
                left: r.real()?,
                top: r.real()?,
                right: r.real()?,
                bottom: r.real()?,
            })
        } else {
            None
        };
        Ok(Placement {
            id,
            rect,
            preserve_aspect,
            stretch,
            crop,
        })
    })?;
    let effects = r.list(|r| {
        let id = r.id()?;
        let track_id = r.id()?;
        let kind = r.int()?;
        let start = r.tick()?;
        let end = r.tick()?;
        let rect = r.rect()?;
        if !r.flag()? {
            return Err(BAD_STATE.into());
        }
        Ok(Effect {
            id,
            track_id,
            kind,
            start,
            end,
            rect,
            style: r.style()?,
            is_visible: r.flag()?,
            flip_x: r.flag()?,
            flip_y: r.flag()?,
        })
    })?;
    let effect_tracks = r.list(|r| {
        Ok(EffectTrack {
            id: r.id()?,
            name: r.text()?,
            is_visible: r.flag()?,
        })
    })?;
    let layer_order = (0..r.count(16)?)
        .map(|_| r.id())
        .collect::<HostResult<Vec<_>>>()?;
    if !r.0.is_empty() {
        return Err(BAD_STATE.into());
    }
    Ok(Project {
        project_id,
        schema_version,
        settings,
        clips,
        tracks,
        placements,
        playhead,
        pixels_per_second,
        composition_view,
        effects,
        effect_tracks,
        background_color,
        retained_canvas_bounds,
        layer_order,
    })
}

// 보관본과 새 편집의 모델 불변식을 동일한 Rust 엔진으로 검사합니다.
pub(super) fn validate(project: &Project) -> HostResult<()> {
    let bytes = encode(project);
    check(
        unsafe { timeline_validate::ezshot_timeline_validate(bytes.as_ptr(), bytes.len()) },
        "영상 프로젝트 검사",
    )
}

pub(super) struct History {
    handle: NonNull<native::History>,
    pub info: native::Info,
}

// 핸들은 독점 소유하며 작업공간 잠금 아래에서만 이동하고 호출합니다.
unsafe impl Send for History {}

impl History {
    // 유효한 프로젝트에서 기존 네이티브 실행 취소 이력을 시작합니다.
    pub fn new(project: &Project) -> HostResult<Self> {
        validate(project)?;
        let data = encode(project);
        let mut handle = ptr::null_mut();
        let mut info = native::Info::default();
        check(
            unsafe {
                native::ezshot_history_create(data.as_ptr(), data.len(), &mut handle, &mut info)
            },
            "영상 이력 준비",
        )?;
        Ok(Self {
            handle: NonNull::new(handle).ok_or_else(|| BAD_STATE.to_owned())?,
            info,
        })
    }

    // 실제로 변한 편집만 기존 이력의 한 항목으로 추가합니다.
    pub fn commit(&mut self, project: &Project) -> HostResult<bool> {
        validate(project)?;
        let data = encode(project);
        let mut changed = 0;
        check(
            unsafe {
                native::ezshot_history_commit(
                    self.handle.as_ptr(),
                    data.as_ptr(),
                    data.len(),
                    &mut self.info,
                    &mut changed,
                )
            },
            "영상 이력 확정",
        )?;
        Ok(changed != 0)
    }

    // 재생 시각, 타임라인 확대, 캔버스 보기를 편집 이력과 독립 갱신합니다.
    pub fn view(&mut self, project: &Project) -> HostResult<()> {
        let view = project.composition_view;
        check(
            unsafe {
                native::ezshot_history_view(
                    self.handle.as_ptr(),
                    native::View {
                        playhead: project.playhead.0,
                        pixels: project.pixels_per_second,
                        zoom: view.zoom,
                        x: view.offset_x,
                        y: view.offset_y,
                    },
                )
            },
            "영상 보기 갱신",
        )
    }

    // 실행 취소와 다시 실행을 기존 네이티브 상태에서 복구합니다.
    pub fn step(&mut self, redo: bool) -> HostResult<Option<Project>> {
        let mut changed = 0;
        check(
            unsafe {
                native::ezshot_history_step(
                    self.handle.as_ptr(),
                    u32::from(redo),
                    &mut self.info,
                    &mut changed,
                )
            },
            "영상 이력 복구",
        )?;
        if changed == 0 {
            Ok(None)
        } else {
            self.project().map(Some)
        }
    }

    // 현재와 양쪽 이력에서 보관소가 제거한 원본을 모두 지웁니다.
    pub fn forget(&mut self, ids: &[Uuid]) -> HostResult<Option<Project>> {
        if ids.is_empty() {
            return Ok(None);
        }
        let ids: Vec<_> = ids.iter().map(Uuid::to_bytes_le).collect();
        let mut changed = 0;
        check(
            unsafe {
                native::ezshot_history_forget(
                    self.handle.as_ptr(),
                    ids.as_ptr(),
                    ids.len(),
                    &mut self.info,
                    &mut changed,
                )
            },
            "편집 이력의 원본 정리",
        )?;
        if changed & 1 == 0 {
            Ok(None)
        } else {
            self.project().map(Some)
        }
    }

    // 네이티브에 남은 선택 이력 기준점만 조회합니다.
    pub fn ids(&self) -> HostResult<Vec<i64>> {
        Ok(self
            .read(2)?
            .chunks_exact(8)
            .map(|chunk| i64::from_le_bytes(chunk.try_into().expect("고정 길이 이력 식별자")))
            .collect())
    }

    // 네이티브에서 복원한 프로젝트의 모든 편집 값을 읽습니다.
    fn project(&self) -> HostResult<Project> {
        decode(&self.read(0)?)
    }

    // 읽기 버퍼의 소유권을 받아 Rust 값으로 복사하고 즉시 반환합니다.
    fn read(&self, kind: u32) -> HostResult<Vec<u8>> {
        let mut handle = ptr::null_mut();
        let mut length = 0;
        check(
            unsafe {
                native::ezshot_history_read(self.handle.as_ptr(), kind, &mut handle, &mut length)
            },
            "영상 이력 조회",
        )?;
        let mut result = vec![0; length];
        let status =
            unsafe { native::ezshot_history_bytes_copy(handle, result.as_mut_ptr(), result.len()) };
        unsafe { native::ezshot_history_bytes_destroy(handle) };
        check(status, "영상 이력 복사")?;
        Ok(result)
    }
}

impl Drop for History {
    // 이력에서 공유된 현재·과거 프로젝트를 함께 해제합니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_history_destroy(self.handle.as_ptr()) };
    }
}
