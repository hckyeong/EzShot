use super::{HostResult, check};
use ezshot_native::{
    geometry, placement_geometry as spatial, timeline_edit, timeline_migrate,
    timeline_query as query, timeline_selection::Range, timeline_time as time,
};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use uuid::Uuid;

pub(super) const SECOND: i64 = 10_000_000;

#[derive(Default, Debug, PartialEq, Eq, Clone, Copy, PartialOrd, Ord)]
pub(super) struct Tick(pub(super) i64);

impl Serialize for Tick {
    // 기존 프로젝트 JSON과 같은 고정 TimeSpan 문자열을 씁니다.
    fn serialize<S: serde::Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        let value = self.0.unsigned_abs();
        let seconds = value / SECOND as u64;
        let fraction = value % SECOND as u64;
        let mut result = String::new();
        if self.0 < 0 {
            result.push('-');
        }
        if seconds >= 86_400 {
            result.push_str(&format!("{}.", seconds / 86_400));
        }
        result.push_str(&format!(
            "{:02}:{:02}:{:02}",
            seconds / 3600 % 24,
            seconds / 60 % 60,
            seconds % 60
        ));
        if fraction != 0 {
            result.push_str(&format!(".{fraction:07}"));
        }
        serializer.serialize_str(&result)
    }
}

impl<'de> Deserialize<'de> for Tick {
    // 보관된 일·시·분·초·소수 틱을 범위 검사 후 읽습니다.
    fn deserialize<D: serde::Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        let text = String::deserialize(deserializer)?;
        parse_ticks(&text)
            .map(Self)
            .ok_or_else(|| serde::de::Error::custom("영상 시간 형식이 유효하지 않습니다."))
    }
}

// TimeSpan의 부호와 정밀도, 길이 한계를 그대로 보존합니다.
fn parse_ticks(text: &str) -> Option<i64> {
    let negative = text.starts_with('-');
    let text = text.strip_prefix('-').unwrap_or(text);
    let mut parts = text.split(':');
    let hours = parts.next()?;
    let minutes = parts.next()?.parse::<u32>().ok()?;
    let seconds = parts.next()?;
    if minutes > 59 || parts.next().is_some() {
        return None;
    }
    let (days, hours) = match hours.split_once('.') {
        Some((d, h)) => (d.parse::<u64>().ok()?, h),
        None => (0, hours),
    };
    let hours = hours.parse::<u32>().ok()?;
    let (seconds, fraction) = seconds.split_once('.').unwrap_or((seconds, ""));
    let seconds = seconds.parse::<u32>().ok()?;
    if hours > 23
        || seconds > 59
        || fraction.len() > 7
        || !fraction.bytes().all(|c| c.is_ascii_digit())
    {
        return None;
    }
    let fraction = if fraction.is_empty() {
        0
    } else {
        fraction.parse::<u32>().ok()? * 10u32.pow(7 - fraction.len() as u32)
    };
    let result = ((i128::from(days) * 24 + i128::from(hours)) * 3600
        + i128::from(minutes * 60 + seconds))
        * i128::from(SECOND)
        + i128::from(fraction);
    i64::try_from(if negative { -result } else { result }).ok()
}

// 화면의 초 단위를 편집 모델의 100나노초 틱으로 변환합니다.
pub(super) fn ticks(value: f64) -> HostResult<i64> {
    let value = (value * SECOND as f64).round_ties_even();
    if !value.is_finite() || value < i64::MIN as f64 || value >= -(i64::MIN as f64) {
        return Err("영상 시간이 허용 범위를 벗어났습니다.".into());
    }
    Ok(value as i64)
}

// 편집 모델의 틱을 화면에 전달할 초 단위로 변환합니다.
pub(super) fn seconds(value: i64) -> f64 {
    value as f64 / SECOND as f64
}

// 기존 네이티브 배열에 살아 있는 슬라이스의 범위를 전달합니다.
pub(super) fn range<T>(values: &[T]) -> Range<T> {
    Range {
        data: values.as_ptr(),
        length: values.len(),
    }
}

// 생략된 기존 불리언 설정의 기본값을 제공합니다.
fn yes() -> bool {
    true
}

// 생략된 기존 배속 설정의 기본값을 제공합니다.
fn one() -> f64 {
    1.0
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Settings {
    pub width: i32,
    pub height: i32,
    pub frame_rate_numerator: i32,
    pub frame_rate_denominator: i32,
    #[serde(default = "one")]
    pub playback_speed: f64,
}

impl Default for Settings {
    // 빈 작업공간의 출력 기본값을 반환합니다.
    fn default() -> Self {
        Self {
            width: 1920,
            height: 1080,
            frame_rate_numerator: 30,
            frame_rate_denominator: 1,
            playback_speed: 1.0,
        }
    }
}

impl Settings {
    // Rust 타임라인 엔진의 배속·분수 프레임률 입력을 반환합니다.
    pub fn native(self) -> timeline_edit::Settings {
        timeline_edit::Settings {
            speed: self.playback_speed,
            numerator: self.frame_rate_numerator,
            denominator: self.frame_rate_denominator,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Clip {
    pub id: Uuid,
    pub asset_id: Uuid,
    pub source_in: Tick,
    pub source_out: Tick,
    #[serde(default)]
    pub gap_before: Tick,
    #[serde(default)]
    pub track_id: Uuid,
    #[serde(default)]
    pub placement_id: Uuid,
    #[serde(default)]
    pub start: Tick,
    #[serde(default = "one")]
    pub playback_speed: f64,
}

impl Clip {
    // 원본 경계 및 개별 배속을 기존 시간 엔진에 전달합니다.
    pub fn time(&self) -> time::Clip {
        time::Clip {
            start: self.start.0,
            source_in: self.source_in.0,
            source_out: self.source_out.0,
            speed: self.playback_speed,
        }
    }
    // 레이어와 클립 식별자를 기존 편집 엔진 입력으로 바꿉니다.
    pub fn item(&self) -> timeline_edit::Item {
        timeline_edit::Item {
            id: self.id.to_bytes_le(),
            track: self.track_id.to_bytes_le(),
            time: self.time(),
        }
    }
    // 편집 엔진이 반환한 시간 값만 변경합니다.
    pub fn set_time(&mut self, value: time::Clip) {
        self.start = Tick(value.start);
        self.source_in = Tick(value.source_in);
        self.source_out = Tick(value.source_out);
        self.playback_speed = value.speed;
    }
    // 클립 시작·끝·배속을 원래 반올림 방식으로 계산합니다.
    pub fn at(&self, kind: u32, speed: f64, position: i64) -> HostResult<time::Value> {
        let mut value = time::Value::default();
        check(
            unsafe { time::ezshot_timeline_time(kind, self.time(), speed, position, &mut value) },
            "영상 시간 계산",
        )?;
        Ok(value)
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Track {
    pub id: Uuid,
    pub name: String,
    #[serde(default)]
    pub is_muted: bool,
    // 끄면 소리는 그대로 두고 화면에서만 뺍니다. 값이 없는 이전 편집본은 켜진 것으로 읽습니다.
    #[serde(default = "yes")]
    pub is_visible: bool,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct EffectTrack {
    pub id: Uuid,
    pub name: String,
    #[serde(default = "yes")]
    pub is_visible: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Crop {
    pub left: f64,
    pub top: f64,
    pub right: f64,
    pub bottom: f64,
}

impl Crop {
    // 자르지 않은 원본을 포함해 영상 엔진에 전달할 경계를 반환합니다.
    pub fn native(value: Option<Self>) -> spatial::Crop {
        let Self {
            left,
            top,
            right,
            bottom,
        } = value.unwrap_or(Self {
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
        });
        spatial::Crop {
            left,
            top,
            right,
            bottom,
        }
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Rect {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

impl Rect {
    // 영상 엔진의 사각형에 좌표를 그대로 전달합니다.
    pub fn native(self) -> geometry::Rect {
        geometry::Rect {
            x: self.x,
            y: self.y,
            width: self.width,
            height: self.height,
        }
    }
    // 영상 엔진에서 계산한 실제 캔버스·배치 경계를 읽습니다.
    pub fn from_native(value: geometry::Rect) -> Self {
        Self {
            x: value.x,
            y: value.y,
            width: value.width,
            height: value.height,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Placement {
    pub id: Uuid,
    #[serde(flatten)]
    pub rect: Rect,
    #[serde(default = "yes")]
    pub preserve_aspect: bool,
    #[serde(default = "yes")]
    pub stretch: bool,
    #[serde(default)]
    pub crop: Option<Crop>,
}

impl Placement {
    // 참조된 실제 배치 영역과 자르기 비율을 영상 엔진에 전달합니다.
    pub fn native(&self) -> spatial::Placement {
        spatial::Placement {
            id: self.id.to_bytes_le(),
            rect: self.rect.native(),
            crop: Crop::native(self.crop),
            cropped: u32::from(self.crop.is_some()),
            reserved: 0,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct View {
    pub zoom: f64,
    pub offset_x: f64,
    pub offset_y: f64,
}

impl Default for View {
    // 기존 편집본의 화면 맞춤 보기 값을 반환합니다.
    fn default() -> Self {
        Self {
            zoom: 1.0,
            offset_x: 0.0,
            offset_y: 0.0,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "PascalCase")]
pub(super) struct Style {
    pub stroke_color: String,
    pub fill_color: String,
    pub stroke_width: f64,
    pub opacity: f64,
    pub font_size: f64,
    pub font_family: String,
    pub text: String,
    pub text_alignment: String,
    pub strength: f64,
    pub ellipse_mask: bool,
    pub arrow_at_start: bool,
    pub arrow_at_end: bool,
}

impl Default for Style {
    // 기존 영상 효과 기본 색상과 글꼴을 제공합니다.
    fn default() -> Self {
        Self {
            stroke_color: "#FFFF453A".into(),
            fill_color: "#00FFFFFF".into(),
            stroke_width: 4.0,
            opacity: 1.0,
            font_size: 32.0,
            font_family: "Noto Sans KR".into(),
            text: String::new(),
            text_alignment: "Left".into(),
            strength: 16.0,
            ellipse_mask: false,
            arrow_at_start: false,
            arrow_at_end: true,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Effect {
    pub id: Uuid,
    pub track_id: Uuid,
    pub kind: i32,
    pub start: Tick,
    pub end: Tick,
    #[serde(flatten)]
    pub rect: Rect,
    pub style: Style,
    #[serde(default = "yes")]
    pub is_visible: bool,
    #[serde(default)]
    pub flip_x: bool,
    #[serde(default)]
    pub flip_y: bool,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Project {
    pub project_id: Uuid,
    pub schema_version: i32,
    pub settings: Settings,
    pub clips: Vec<Clip>,
    pub playhead: Tick,
    pub pixels_per_second: f64,
    #[serde(default)]
    pub tracks: Vec<Track>,
    #[serde(default)]
    pub placements: Vec<Placement>,
    #[serde(default)]
    pub composition_view: View,
    #[serde(default)]
    pub effects: Vec<Effect>,
    #[serde(default)]
    pub effect_tracks: Vec<EffectTrack>,
    #[serde(default)]
    pub layer_order: Vec<Uuid>,
    #[serde(default = "black")]
    pub background_color: String,
    #[serde(default)]
    pub retained_canvas_bounds: Option<Rect>,
}

// 기존 합성 캔버스의 기본 배경색을 반환합니다.
fn black() -> String {
    "#FF000000".into()
}

impl Project {
    // 독립 실행 취소 이력을 시작할 빈 일곱 번째 스키마를 생성합니다.
    pub fn new(settings: Settings) -> Self {
        Self {
            project_id: Uuid::new_v4(),
            schema_version: 7,
            settings,
            clips: vec![],
            playhead: Tick(0),
            pixels_per_second: 80.0,
            tracks: vec![],
            placements: vec![],
            composition_view: View::default(),
            effects: vec![],
            effect_tracks: vec![],
            layer_order: vec![],
            background_color: black(),
            retained_canvas_bounds: None,
        }
    }

    // 이전 저장본에 Rust가 반환한 스키마 변환 계획을 적용합니다.
    pub fn migrate(mut self) -> HostResult<Self> {
        if self.schema_version == 7 {
            return Ok(self);
        }
        let clips: Vec<_> = self
            .clips
            .iter()
            .map(|c| timeline_migrate::Clip {
                source_in: c.source_in.0,
                source_out: c.source_out.0,
                gap: c.gap_before.0,
                present: 1,
                reserved: 0,
            })
            .collect();
        let mut starts = vec![0; clips.len()];
        let mut mode = 0;
        check(
            unsafe {
                timeline_migrate::ezshot_timeline_migrate(
                    self.schema_version,
                    range(&clips),
                    starts.as_mut_ptr(),
                    &mut mode,
                )
            },
            "영상 프로젝트 이전",
        )?;
        if mode == 0 {
            return Err("지원하지 않는 영상 프로젝트 버전입니다.".into());
        }
        if mode == 1 && !self.clips.is_empty() {
            let track = Uuid::new_v4();
            self.tracks = vec![Track {
                id: track,
                name: "영상 1".into(),
                is_muted: false,
                is_visible: true,
            }];
            self.placements.clear();
            for (clip, start) in self.clips.iter_mut().zip(starts) {
                let id = Uuid::new_v4();
                self.placements.push(Placement {
                    id,
                    rect: Rect {
                        x: 0.0,
                        y: 0.0,
                        width: f64::from(self.settings.width),
                        height: f64::from(self.settings.height),
                    },
                    preserve_aspect: true,
                    stretch: false,
                    crop: None,
                });
                clip.start = Tick(start);
                clip.gap_before = Tick(0);
                clip.playback_speed = 1.0;
                clip.track_id = track;
                clip.placement_id = id;
            }
        }
        if mode == 2 {
            for clip in &mut self.clips {
                clip.playback_speed = 1.0;
            }
        }
        self.layer_order = self
            .tracks
            .iter()
            .map(|t| t.id)
            .chain(self.effect_tracks.iter().map(|t| t.id))
            .collect();
        self.schema_version = 7;
        Ok(self)
    }

    // 영상이나 독립 효과가 편집본에 있는지 반환합니다.
    pub fn has_content(&self) -> bool {
        !self.clips.is_empty() || !self.effects.is_empty()
    }

    // 선택과 합성에 공통인 참조 배치의 짝수 경계를 구합니다.
    pub fn canvas(&self) -> HostResult<Rect> {
        let placements: Vec<_> = self.placements.iter().map(Placement::native).collect();
        let referenced: Vec<_> = self
            .clips
            .iter()
            .map(|c| c.placement_id.to_bytes_le())
            .collect();
        let fallback = if self.has_content() {
            self.retained_canvas_bounds.unwrap_or(Rect {
                x: 0.0,
                y: 0.0,
                width: f64::from(self.settings.width),
                height: f64::from(self.settings.height),
            })
        } else {
            Rect::default()
        };
        let mut rect = Rect::default().native();
        check(
            unsafe {
                spatial::ezshot_canvas_bounds(
                    placements.as_ptr(),
                    placements.len(),
                    referenced.as_ptr(),
                    referenced.len(),
                    fallback.native(),
                    &mut rect,
                )
            },
            "영상 캔버스 계산",
        )?;
        Ok(Rect::from_native(rect))
    }

    // 전체 영상 및 효과 구간의 끝을 기존 타임라인 엔진에서 구합니다.
    pub fn duration(&self) -> HostResult<i64> {
        let clips: Vec<_> = self.clips.iter().map(Clip::time).collect();
        let ends: Vec<_> = self.effects.iter().map(|e| e.end.0).collect();
        let mut duration = 0;
        check(
            unsafe {
                time::ezshot_timeline_duration(
                    clips.as_ptr(),
                    clips.len(),
                    ends.as_ptr(),
                    ends.len(),
                    self.settings.playback_speed,
                    0,
                    &mut duration,
                )
            },
            "영상 길이 계산",
        )?;
        Ok(duration)
    }

    // 영상 트랙이 화면에 표시되는지 확인합니다.
    pub fn track_visible(&self, id: Uuid) -> bool {
        self.tracks
            .iter()
            .find(|track| track.id == id)
            .is_none_or(|track| track.is_visible)
    }

    // 현재 프레임과 합성 레이어 순서에서 활성 요소의 인덱스를 얻습니다.
    pub fn active(&self, position: i64, effects: bool) -> HostResult<Vec<usize>> {
        let items: Vec<_> = if effects {
            self.effects
                .iter()
                .map(|e| query::Item {
                    track: e.track_id.to_bytes_le(),
                    time: time::Clip {
                        start: 0,
                        source_in: e.start.0,
                        source_out: e.end.0,
                        speed: 1.0,
                    },
                    visible: u32::from(e.is_visible),
                    is_null: 0,
                })
                .collect()
        } else {
            self.clips
                .iter()
                .map(|c| query::Item {
                    track: c.track_id.to_bytes_le(),
                    time: c.time(),
                    visible: 1,
                    is_null: 0,
                })
                .collect()
        };
        let tracks: Vec<_> = if effects {
            self.effect_tracks
                .iter()
                .map(|t| query::Track {
                    id: t.id.to_bytes_le(),
                    visible: u32::from(t.is_visible),
                    is_null: 0,
                })
                .collect()
        } else {
            vec![]
        };
        let layers: Vec<_> = self.layer_order.iter().map(Uuid::to_bytes_le).collect();
        let input = query::Input {
            items: items.as_ptr(),
            count: items.len(),
            layers: layers.as_ptr(),
            layer_count: layers.len(),
            tracks: tracks.as_ptr(),
            track_count: tracks.len(),
            speed: self.settings.playback_speed,
            position,
            numerator: self.settings.frame_rate_numerator,
            denominator: self.settings.frame_rate_denominator,
            effects: u32::from(effects),
            reserved: 0,
        };
        let mut batch = std::ptr::null_mut();
        let mut count = 0;
        check(
            unsafe { query::ezshot_timeline_query(&input, &mut batch, &mut count) },
            "활성 영상 레이어 조회",
        )?;
        let mut result = vec![0; count];
        let copied =
            unsafe { query::ezshot_timeline_query_copy(batch, result.as_mut_ptr(), count) };
        unsafe { query::ezshot_timeline_query_destroy(batch) };
        check(copied, "활성 영상 레이어 복사")?;
        Ok(result)
    }
}

// 저장 형식의 속성명을 기존 HTML 계약의 카멜 대소문자로 전달합니다.
pub(super) fn web<T: Serialize>(value: &T) -> HostResult<Value> {
    serde_json::to_value(value)
        .map(|value| change_case(value, false))
        .map_err(|e| e.to_string())
}

// HTML의 카멜 대소문자 효과 설정을 저장 모델에 연결합니다.
pub(super) fn from_web<T: serde::de::DeserializeOwned>(value: Value) -> HostResult<T> {
    serde_json::from_value(change_case(value, true))
        .map_err(|e| format!("영상 속성이 유효하지 않습니다. {e}"))
}

// 컨테이너의 구조와 문자열은 보존하고 객체 속성 첫 글자만 변환합니다.
fn change_case(value: Value, upper: bool) -> Value {
    match value {
        Value::Object(map) => Value::Object(
            map.into_iter()
                .map(|(mut key, value)| {
                    if let Some(first) = key.get_mut(..1) {
                        if upper {
                            first.make_ascii_uppercase();
                        } else {
                            first.make_ascii_lowercase();
                        }
                    }
                    (key, change_case(value, upper))
                })
                .collect(),
        ),
        Value::Array(values) => {
            Value::Array(values.into_iter().map(|x| change_case(x, upper)).collect())
        }
        value => value,
    }
}

impl Project {
    // 연속 컷의 원본 표본·픽셀 경계를 기존 Rust 정규화로 유지합니다.
    pub fn normalize_clips(&self, audio: bool) -> HostResult<Vec<Clip>> {
        use ezshot_native::timeline_normalize as native;
        let entries: Vec<_> = self
            .clips
            .iter()
            .map(|c| native::Entry {
                track: c.track_id.to_bytes_le(),
                asset: c.asset_id.to_bytes_le(),
                placement: c.placement_id.to_bytes_le(),
                time: c.time(),
            })
            .collect();
        let tracks: Vec<_> = self.tracks.iter().map(|t| t.id.to_bytes_le()).collect();
        let placements: Vec<_> = self
            .placements
            .iter()
            .map(|p| {
                let crop = Crop::native(p.crop);
                native::Placement {
                    id: p.id.to_bytes_le(),
                    rect: p.rect.native(),
                    crop: [crop.left, crop.top, crop.right, crop.bottom],
                    flags: u32::from(p.stretch) | (u32::from(p.crop.is_some()) << 1),
                    reserved: 0,
                }
            })
            .collect();
        let input = native::Input {
            entries: entries.as_ptr(),
            count: entries.len(),
            tracks: tracks.as_ptr(),
            track_count: tracks.len(),
            placements: placements.as_ptr(),
            placement_count: placements.len(),
            speed: self.settings.playback_speed,
            audio: u32::from(audio),
            reserved: 0,
        };
        let mut handle = std::ptr::null_mut();
        let mut count = 0;
        check(
            unsafe { native::ezshot_timeline_normalize(&input, &mut handle, &mut count) },
            "영상 연속 구간 정규화",
        )?;
        let mut values = vec![
            native::Normalized {
                index: 0,
                source_out: 0
            };
            count
        ];
        let status =
            unsafe { native::ezshot_timeline_normalized_copy(handle, values.as_mut_ptr(), count) };
        unsafe { native::ezshot_timeline_normalized_destroy(handle) };
        check(status, "정규화한 영상 구간 읽기")?;
        Ok(values
            .into_iter()
            .map(|v| {
                let mut clip = self.clips[v.index].clone();
                clip.source_out = Tick(v.source_out);
                clip
            })
            .collect())
    }
}
