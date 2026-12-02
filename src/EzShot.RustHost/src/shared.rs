use crate::{
    paths::{self, backup, read_settings_json, store_json},
    protocol::{Cancellation, HostResponse, HostResult},
};
use ezshot_native::{settings_policy as native, timeline_selection::Range};
use serde_json::{Map, Value, json};
use std::{
    fs,
    path::{Path, PathBuf},
    sync::{Arc, Mutex},
};

pub struct CaptureRecord {
    pub id: String,
    pub capture_mode: String,
    pub captured_at: String,
    pub clipboard_copied: bool,
    pub png: Arc<[u8]>,
    pub edited_png: Option<Arc<[u8]>>,
    pub original_is_empty_canvas: bool,
}

pub struct Shared {
    pub app_dir: PathBuf,
    frontend_path: PathBuf,
    pub config_root: PathBuf,
    pub workspace_root: PathBuf,
    pub history: Mutex<Vec<CaptureRecord>>,
    settings: JsonStore,
    preferences: JsonStore,
    windows: JsonStore,
    startup: Mutex<()>,
}

const HOTKEYS: &[&str] = &[
    "directCaptureHotkey",
    "regionCaptureHotkey",
    "fullscreenCaptureHotkey",
    "monitorCaptureHotkey",
    "unitRegionCaptureHotkey",
    "areaRecordingHotkey",
    "unitRegionRecordingHotkey",
    "monitorRecordingHotkey",
    "captureHistoryHotkey",
    "showMainWindowHotkey",
];

struct JsonStore {
    path: PathBuf,
    value: Mutex<Value>,
    sanitize: fn(Value) -> HostResult<Value>,
    disk: fn(Value, bool) -> Value,
}

impl JsonStore {
    // 주 설정이나 정상 백업을 읽고 조회에 사용할 DTO를 생성합니다.
    fn new(
        root: &Path,
        name: &str,
        sanitize: fn(Value) -> HostResult<Value>,
        disk: fn(Value, bool) -> Value,
    ) -> HostResult<Self> {
        let path = root.join(name);
        let candidate = |path| -> HostResult<Option<Value>> {
            Ok(read_settings_json(path)?.and_then(|value| sanitize(disk(value, false)).ok()))
        };
        let current = match candidate(&path)? {
            Some(primary) => primary,
            None => candidate(&backup(&path))?.unwrap_or(sanitize(json!({}))?),
        };
        Ok(Self {
            path,
            value: Mutex::new(current),
            sanitize,
            disk,
        })
    }

    // 공유 상태의 일관된 스냅샷만 호출자에게 반환합니다.
    fn read(&self) -> HostResult<Value> {
        self.value
            .lock()
            .map(|value| value.clone())
            .map_err(|_| "앱 설정 상태가 손상되었습니다.".into())
    }

    // 현재 설정에 변경분을 병합하고 저장이 확정된 뒤 메모리에 게시합니다.
    fn update(
        &self,
        action: impl FnOnce(&mut Value) -> HostResult<()>,
        cancel: &Cancellation,
    ) -> HostResult<Value> {
        let mut state = self
            .value
            .lock()
            .map_err(|_| "앱 설정 상태가 손상되었습니다.")?;
        let mut next = state.clone();
        action(&mut next)?;
        let next = (self.sanitize)(next)?;
        cancel.check()?;
        if next != *state {
            let previous = read_settings_json(&self.path)?
                .and_then(|value| (self.sanitize)((self.disk)(value, false)).ok());
            read_settings_json(&backup(&self.path))?;
            store_json(
                &self.path,
                &(self.disk)(next.clone(), true),
                if previous.is_some() { 3 } else { 1 },
                cancel,
            )?;
            *state = next;
        }
        Ok(state.clone())
    }
}

impl Shared {
    // 실제 실행 경로와 사용자별 설정·작업 루트를 앱 디렉터리 아래에 보관합니다.
    pub fn new(app_dir: PathBuf, frontend_path: PathBuf) -> HostResult<Self> {
        let config_root = paths::user_config(&app_dir)?;
        let workspace_root = config_root.join("Workspace");
        paths::reject_links(&workspace_root)?;
        fs::create_dir_all(&workspace_root).map_err(paths::io_error)?;
        let settings = JsonStore::new(&config_root, "settings.json", normalize_settings, app_keys)?;
        let preferences = JsonStore::new(
            &config_root,
            "editor-preferences.json",
            normalize_preferences,
            preference_keys,
        )?;
        let windows = JsonStore::new(
            &config_root,
            "window-state.json",
            normalize_windows,
            window_keys,
        )?;
        Ok(Self {
            app_dir,
            frontend_path,
            config_root,
            workspace_root,
            history: Mutex::new(Vec::new()),
            settings,
            preferences,
            windows,
            startup: Mutex::new(()),
        })
    }

    // 편집기와 설정 화면에 현재 앱 기본값을 반환합니다.
    pub fn read_settings(&self) -> HostResult<Value> {
        self.settings.read()
    }

    // 여러 창의 앱 설정 변경을 동일한 원자 저장으로 합칩니다.
    pub fn update_settings(
        &self,
        action: impl FnOnce(&mut Value) -> HostResult<()>,
    ) -> HostResult<Value> {
        self.settings.update(action, &Cancellation::new())
    }

    // 편집기 설정의 최신 스냅샷을 반환합니다.
    pub fn read_preferences(&self) -> HostResult<Value> {
        self.preferences.read()
    }

    // 편집기 간 설정 갱신을 순서대로 확정합니다.
    pub fn update_preferences(
        &self,
        action: impl FnOnce(&mut Value) -> HostResult<()>,
    ) -> HostResult<Value> {
        self.preferences.update(action, &Cancellation::new())
    }

    // 앱 설정과 논리 창 크기에 대한 기존 Tauri 요청을 적용합니다.
    pub fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        let result = match method {
            "settings.get" => self.read_settings()?,
            "settings.update" => self
                .settings
                .update(|value| apply_setting(value, args), cancel)?,
            "settings.startupStatus" => {
                let _gate = self
                    .startup
                    .lock()
                    .map_err(|_| "시작프로그램 상태가 손상되었습니다.")?;
                json!({"registered": crate::win::startup_registered(&self.frontend_path)?})
            }
            "settings.startup" => {
                let enabled = args["enabled"]
                    .as_bool()
                    .ok_or("시작프로그램 설정이 올바르지 않습니다.")?;
                let _gate = self
                    .startup
                    .lock()
                    .map_err(|_| "시작프로그램 상태가 손상되었습니다.")?;
                crate::win::change_startup(&self.frontend_path, enabled, || {
                    self.settings.update(
                        |settings| {
                            settings["startWithWindows"] = json!(enabled);
                            Ok(())
                        },
                        cancel,
                    )
                })?
            }
            "settings.keyboard" => {
                crate::win::shell_open(Path::new("ms-settings:easeofaccess-keyboard"))?;
                Value::Null
            }
            "window.default" => default_window(args)?,
            "window.get" => self.windows.read()?["windows"][window_key(args)?].clone(),
            "window.update" => {
                let key = window_key(args)?;
                let mut next = Value::Null;
                self.windows.update(|value| {
                    let maximized = args["maximized"].as_bool().ok_or("창 상태 값이 올바르지 않습니다.")?;
                    next = if maximized {
                        let mut old = value["windows"][key].clone();
                        if old.is_null() {
                            let (width, height) = if key == "Main" { (540, 650) } else { (1150, 760) };
                            old = json!({ "width": width, "height": height, "dpi": 96 });
                        }
                        old["maximized"] = json!(true);
                        old
                    } else {
                        json!({ "width": args["width"], "height": args["height"], "dpi": args["dpi"], "maximized": false })
                    };
                    if valid_window(&next) { value["windows"][key] = next.clone(); }
                    Ok(())
                }, cancel)?;
                next
            }
            _ => return Err("지원하지 않는 설정 요청입니다.".into()),
        };
        Ok(HostResponse::json(result))
    }
}

// IPC 키를 기존 설정 파일의 창 식별자로 변환합니다.
fn window_key(args: &Value) -> HostResult<&'static str> {
    match args["key"].as_str() {
        Some("main") => Ok("Main"),
        Some("image") => Ok("ImageEditor"),
        Some("video") => Ok("VideoEditor"),
        _ => Err("지원하지 않는 창 크기 설정입니다.".into()),
    }
}

// 기존 네이티브 모니터 적응 정책으로 초기 창 크기를 구합니다.
fn default_window(args: &Value) -> HostResult<Value> {
    let width = required_i32(&args["workWidth"])?;
    let height = required_i32(&args["workHeight"])?;
    if width <= 0 || height <= 0 {
        return Err("모니터 작업 영역이 올바르지 않습니다.".into());
    }
    let kind = u32::from(window_key(args)? != "Main");
    let mut size = native::Size {
        width: 0,
        height: 0,
    };
    let code = unsafe {
        native::ezshot_settings_window_size(native::Size { width, height }, kind, &mut size)
    };
    if code != 0 {
        return Err("창의 초기 크기를 계산할 수 없습니다.".into());
    }
    Ok(json!({ "width": size.width, "height": size.height }))
}

// 저장된 논리 크기의 유효성은 기존 Rust 정책으로 판단합니다.
fn valid_window(value: &Value) -> bool {
    let (Some(width), Some(height), Some(dpi)) = (
        value["width"].as_f64(),
        value["height"].as_f64(),
        value["dpi"].as_u64().and_then(|v| u32::try_from(v).ok()),
    ) else {
        return false;
    };
    let mut result = 0;
    unsafe {
        native::ezshot_settings_window_valid(width, height, dpi, &mut result) == 0 && result != 0
    }
}

// 손상된 창 하나를 제외하고 정상인 다른 창 크기를 보존합니다.
fn normalize_windows(value: Value) -> HostResult<Value> {
    let mut normalized =
        json!({ "schemaVersion": value["schemaVersion"].as_i64().unwrap_or(1), "windows": {} });
    if let Some(windows) = value["windows"].as_object() {
        for (key, entry) in windows {
            let mut entry = entry.clone();
            if entry.is_object() {
                if entry["dpi"].is_null() {
                    entry["dpi"] = json!(96);
                }
                if entry["maximized"].is_null() {
                    entry["maximized"] = json!(false);
                }
                if valid_window(&entry) && entry["maximized"].is_boolean() {
                    normalized["windows"][key] = entry;
                }
            }
        }
    }
    Ok(normalized)
}

// 타입과 범위를 확인한 설정 화면의 단일 변경만 적용합니다.
fn apply_setting(settings: &mut Value, args: &Value) -> HostResult<()> {
    let key = args["key"]
        .as_str()
        .ok_or("요청에 필요한 설정 이름이 없습니다.")?;
    let value = &args["value"];
    let next = match key {
        "recordingFrameRate" | "recordingQualityProfile" => json!(required_i32(value)?),
        "includeSystemAudio" => json!(
            value
                .as_bool()
                .ok_or("오디오 설정 값이 올바르지 않습니다.")?
        ),
        _ if HOTKEYS.contains(&key) => normalized_hotkey(value)?,
        _ => return Err("지원하지 않는 설정입니다.".into()),
    };
    settings[key] = next;
    Ok(())
}

// JSON의 정수만 설정의 i32 입력으로 허용합니다.
fn required_i32(value: &Value) -> HostResult<i32> {
    value
        .as_i64()
        .and_then(|number| i32::try_from(number).ok())
        .ok_or_else(|| "정수 설정 값이 올바르지 않습니다.".into())
}

// 기존 별칭과 단일 문자 규칙으로 단축키 제스처를 보정합니다.
fn normalized_hotkey(value: &Value) -> HostResult<Value> {
    if !value.is_object() && !value.is_null() {
        return Err("단축키 제스처가 올바르지 않습니다.".into());
    }
    let mut key = value["key"].as_str().unwrap_or("").trim().to_uppercase();
    let compact = key.replace(' ', "");
    if matches!(
        compact.as_str(),
        "PRINTSCREEN" | "PRINTSCREENSHOT" | "PRTSC" | "PRTSCR" | "PRTSCN" | "SNAPSHOT"
    ) {
        key = "PrintScreen".into();
    } else if key.encode_utf16().count() > 1 {
        return Err("지원하지 않는 단축키입니다.".into());
    }
    Ok(
        json!({ "ctrl": value["ctrl"].as_bool().unwrap_or(false), "shift": value["shift"].as_bool().unwrap_or(false), "alt": value["alt"].as_bool().unwrap_or(false), "win": value["win"].as_bool().unwrap_or(false), "key": key }),
    )
}

// 기록·미리보기의 기존 숫자 정책을 적용하고 누락된 브로드캐스트 설정을 기본값으로 채웁니다.
fn normalize_settings(mut value: Value) -> HostResult<Value> {
    let defaults = json!({
        "schemaVersion": 1, "recordingFrameRate": 30, "recordingQualityProfile": 0,
        "copyScreenshotToClipboard": true, "includeSystemAudio": false, "startWithWindows": false,
        "videoPreviewRamPercent": 20, "videoPreviewDivisor": 2, "videoPreviewFrameRateLimit": 0
    });
    apply_defaults(&mut value, &defaults)?;
    let mut settings = native::App {
        recording_fps: required_i32(&value["recordingFrameRate"])?,
        quality: required_i32(&value["recordingQualityProfile"])?,
        ram: required_i32(&value["videoPreviewRamPercent"])?,
        divisor: required_i32(&value["videoPreviewDivisor"])?,
        preview_fps: required_i32(&value["videoPreviewFrameRateLimit"])?,
    };
    if unsafe { native::ezshot_settings_app(settings, &mut settings) } != 0 {
        return Err("앱 설정을 해석할 수 없습니다.".into());
    }
    value["recordingFrameRate"] = json!(settings.recording_fps);
    value["recordingQualityProfile"] = json!(settings.quality);
    value["videoPreviewRamPercent"] = json!(settings.ram);
    value["videoPreviewDivisor"] = json!(settings.divisor);
    value["videoPreviewFrameRateLimit"] = json!(settings.preview_fps);
    for key in HOTKEYS {
        value[*key] = normalized_hotkey(&value[*key])?;
    }
    Ok(value)
}

// 객체에 없던 기본 설정만 병합하고 이미 있는 값은 그대로 검증 단계에 넘깁니다.
fn apply_defaults(value: &mut Value, defaults: &Value) -> HostResult<()> {
    let value = value
        .as_object_mut()
        .ok_or("설정 JSON의 형식이 올바르지 않습니다.")?;
    for (key, default) in defaults.as_object().unwrap() {
        value.entry(key).or_insert_with(|| default.clone());
    }
    Ok(())
}

const IMAGE_NUMBERS: &[(&str, f64, f64)] = &[
    ("Eraser.size", 1., 512.),
    ("thickness", 1., 100.),
    ("fontSize", 1., 1000.),
    ("Step.number", 1., 999.),
    ("Emoji.size", 8., 256.),
    ("Cursor.size", 8., 256.),
    ("Highlight.opacity", 1., 100.),
    ("Blur.strength", 1., 100.),
    ("Pixelate.blockSize", 2., 100.),
    ("Magnify.scale", 1., 10.),
    ("Spotlight.darkness", 0., 100.),
    ("AutoCrop.tolerance", 0., 100.),
    ("BucketFill.tolerance", 0., 255.),
    ("BucketFill.opacity", 0., 100.),
    ("Padding.padding", 0., 512.),
    ("RoundedCorners.radius", 0., 256.),
    ("Shadow.blur", 0., 100.),
    ("Shadow.opacity", 0., 100.),
];
const FILL: &[&str] = &["없음", "단색"];
const ALIGN: &[&str] = &["왼쪽", "가운데", "오른쪽"];
const IMAGE_CHOICES: &[(&str, &[&str])] = &[
    ("Eraser.mode", &["획 지우기", "픽셀 지우기"]),
    ("Rectangle.fill", FILL),
    ("Ellipse.fill", FILL),
    ("Arrow.arrowhead", &["끝에 표시", "양쪽에 표시"]),
    ("Text.alignment", ALIGN),
    ("SpeechBalloon.alignment", ALIGN),
    ("Text.fontFamily", &[]),
    ("SpeechBalloon.fontFamily", &[]),
    ("Emoji.emoji", &["미소", "확인", "주의", "별"]),
    ("Cursor.cursor", &["화살표", "손 모양", "텍스트 커서"]),
    ("Crop.ratio", &["자유", "원본", "1:1", "16:9", "4:3"]),
    ("Background.background", &["단색", "그라데이션", "투명"]),
    ("BucketFill.region", &["인접 영역", "같은 색 전체"]),
];

// 지우개 크기·방식·배경 체크를 포함한 유효한 편집기 설정만 저장합니다.
fn normalize_preferences(mut value: Value) -> HostResult<Value> {
    let defaults = json!({
        "schemaVersion": 1, "imageNumbers": {}, "imageChoices": {}, "imageColors": {}, "imageChecks": {}, "videoStyle": {},
        "snap": true, "preserveAspect": true, "timelineHeight": 252, "exportPreset": 0, "exportFormat": 0,
        "exportScale": 0, "exportFps": 0, "exportMbps": 8, "exportPalette": 0, "exportDirectory": null,
        "recordingSaveDirectory": null, "recordingLibraryDirectory": null, "recordingExportFormat": 0,
        "recordingExportScale": 0, "recordingExportFps": 0, "recordingExportPalette": 0, "recordingExportMbps": 0
    });
    apply_defaults(&mut value, &defaults)?;
    retain_map(&mut value["imageNumbers"], |key, value| {
        IMAGE_NUMBERS.iter().any(|(name, min, max)| {
            *name == key && value.as_f64().is_some_and(|v| (*min..=*max).contains(&v))
        })
    });
    retain_map(&mut value["imageChoices"], |key, value| {
        IMAGE_CHOICES.iter().any(|(name, values)| {
            *name == key
                && value.as_str().is_some_and(|text| {
                    !text.trim().is_empty()
                        && text.encode_utf16().count() <= 128
                        && (values.is_empty() || values.contains(&text))
                })
        })
    });
    retain_map(&mut value["imageChecks"], |key, value| key == "Eraser.background" && value.is_boolean());
    retain_map(&mut value["imageColors"], |key, value| {
        matches!(
            key,
            "color" | "Background.color" | "Background.color2" | "BucketFill.color"
        ) && value.as_str().is_some_and(|text| {
            matches!(text.len(), 7 | 9)
                && text.starts_with('#')
                && text[1..].bytes().all(|b| b.is_ascii_hexdigit())
        })
    });
    let style_defaults = json!({
        "strokeColor": "#FFFF453A", "fillColor": "#00FFFFFF", "strokeWidth": 4, "opacity": 1,
        "fontSize": 32, "fontFamily": "Noto Sans KR", "text": "", "textAlignment": "Left",
        "strength": 16, "ellipseMask": false, "arrowAtStart": false, "arrowAtEnd": true,
    });
    if value["videoStyle"].is_null() {
        value["videoStyle"] = json!({});
    }
    apply_defaults(&mut value["videoStyle"], &style_defaults)?;
    let style = &value["videoStyle"];
    let number = |key: &str| value[key].as_f64().unwrap_or(f64::NAN);
    let style_number = |key: &str| style[key].as_f64().unwrap_or(f64::NAN);
    let integer = |key: &str| required_i32(&value[key]);
    let mut normalized = native::Video {
        stroke_width: style_number("strokeWidth"),
        opacity: style_number("opacity"),
        font_size: style_number("fontSize"),
        strength: style_number("strength"),
        timeline_height: number("timelineHeight"),
        export_fps: number("exportFps"),
        export_mbps: number("exportMbps"),
        recording_mbps: number("recordingExportMbps"),
        export_preset: integer("exportPreset")?,
        export_format: integer("exportFormat")?,
        export_scale: integer("exportScale")?,
        export_palette: integer("exportPalette")?,
        recording_format: integer("recordingExportFormat")?,
        recording_scale: integer("recordingExportScale")?,
        recording_palette: integer("recordingExportPalette")?,
        recording_fps: integer("recordingExportFps")?,
        alignment: 0,
        stroke_valid: 0,
        fill_valid: 0,
        reserved: 0,
    };
    let stroke: Vec<u16> = style["strokeColor"]
        .as_str()
        .unwrap_or("")
        .encode_utf16()
        .collect();
    let fill: Vec<u16> = style["fillColor"]
        .as_str()
        .unwrap_or("")
        .encode_utf16()
        .collect();
    let alignment: Vec<u16> = style["textAlignment"]
        .as_str()
        .unwrap_or("")
        .encode_utf16()
        .collect();
    let code = unsafe {
        native::ezshot_settings_video(
            normalized,
            range(&stroke),
            range(&fill),
            range(&alignment),
            &mut normalized,
        )
    };
    if code != 0 {
        return Err("영상 편집 설정을 해석할 수 없습니다.".into());
    }
    let style = &mut value["videoStyle"];
    if normalized.stroke_valid == 0 {
        style["strokeColor"] = style_defaults["strokeColor"].clone();
    }
    if normalized.fill_valid == 0 {
        style["fillColor"] = style_defaults["fillColor"].clone();
    }
    style["textAlignment"] = json!(match normalized.alignment {
        1 => "Center",
        2 => "Right",
        _ => "Left",
    });
    style["strokeWidth"] = json!(normalized.stroke_width);
    style["opacity"] = json!(normalized.opacity);
    style["fontSize"] = json!(normalized.font_size);
    style["strength"] = json!(normalized.strength);
    style["text"] = json!("");
    style["fontFamily"] = json!("Noto Sans KR");
    style["ellipseMask"] = json!(false);
    value["timelineHeight"] = json!(normalized.timeline_height);
    value["exportFps"] = json!(normalized.export_fps);
    value["exportMbps"] = json!(normalized.export_mbps);
    value["recordingExportMbps"] = json!(normalized.recording_mbps);
    value["exportPreset"] = json!(normalized.export_preset);
    value["exportFormat"] = json!(normalized.export_format);
    value["exportScale"] = json!(normalized.export_scale);
    value["exportPalette"] = json!(normalized.export_palette);
    value["recordingExportFormat"] = json!(normalized.recording_format);
    value["recordingExportScale"] = json!(normalized.recording_scale);
    value["recordingExportPalette"] = json!(normalized.recording_palette);
    value["recordingExportFps"] = json!(normalized.recording_fps);
    Ok(value)
}

// 설정의 접근 범위 내에서 유효한 사전 값만 유지합니다.
fn retain_map(value: &mut Value, keep: impl Fn(&str, &Value) -> bool) {
    if let Some(map) = value.as_object_mut() {
        map.retain(|key, value| keep(key, value));
    } else {
        *value = json!({});
    }
}

// 네이티브 설정 정책에 읽기 범위를 빌려줍니다.
fn range<T>(value: &[T]) -> Range<T> {
    Range {
        data: value.as_ptr(),
        length: value.len(),
    }
}

// .NET 디스크 속성과 기존 Tauri JSON 속성의 첫 글자만 변환합니다.
fn case_key(key: &str, to_disk: bool) -> String {
    let mut chars = key.chars();
    if let Some(first) = chars.next() {
        let first = if to_disk {
            first.to_ascii_uppercase()
        } else {
            first.to_ascii_lowercase()
        };
        std::iter::once(first).chain(chars).collect()
    } else {
        String::new()
    }
}

// 객체 한 단계의 키를 변환하고 설정 사전의 사용자 키는 유지합니다.
fn keys(value: Value, to_disk: bool, child: impl Fn(&str, Value) -> Value) -> Value {
    match value {
        Value::Object(map) => Value::Object(
            map.into_iter()
                .map(|(key, value)| {
                    let name = case_key(&key, to_disk);
                    (name, child(&key, value))
                })
                .collect::<Map<_, _>>(),
        ),
        value => value,
    }
}

// 앱 단축키의 내부 필드만 추가로 변환합니다.
fn app_keys(value: Value, to_disk: bool) -> Value {
    keys(value, to_disk, |key, value| {
        if key.ends_with("Hotkey") {
            keys(value, to_disk, |_, v| v)
        } else {
            value
        }
    })
}

// 편집 도구별 사전과 영상 스타일의 속성 규칙을 디스크에 맞춥니다.
fn preference_keys(value: Value, to_disk: bool) -> Value {
    keys(value, to_disk, |key, value| {
        if key.eq_ignore_ascii_case("videoStyle") {
            keys(value, to_disk, |_, v| v)
        } else {
            value
        }
    })
}

// 저장된 창 이름을 보존하고 창 엔트리의 속성만 변환합니다.
fn window_keys(value: Value, to_disk: bool) -> Value {
    keys(value, to_disk, |key, value| {
        if !key.eq_ignore_ascii_case("windows") {
            return value;
        }
        match value {
            Value::Object(entries) => Value::Object(
                entries
                    .into_iter()
                    .map(|(name, entry)| (name, keys(entry, to_disk, |_, v| v)))
                    .collect(),
            ),
            value => value,
        }
    })
}
