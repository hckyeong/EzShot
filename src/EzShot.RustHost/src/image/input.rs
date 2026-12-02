use super::skia::{Point, Rect};
use crate::protocol::HostResult;
use serde_json::{Value, json};
use std::sync::OnceLock;

static CATALOG: OnceLock<Value> = OnceLock::new();

// 기존 편집기의 고정 도구·효과 및 옵션 정의를 관리 런타임 없이 읽습니다.
pub(super) fn catalog() -> &'static Value {
    CATALOG.get_or_init(|| {
        serde_json::from_str(include_str!("catalog.json")).expect("이미지 카탈로그 형식")
    })
}

// 공용·도구별 입력 실제 정의를 찾습니다.
pub(super) fn parameter(tool: &str, name: &str) -> Option<&'static Value> {
    let data = catalog();
    data["common"]
        .as_array()?
        .iter()
        .chain(data["parameters"][tool].as_array().into_iter().flatten())
        .find(|item| item["key"].as_str() == Some(name))
}

// 도구를 기존 ID 목록으로 검증합니다.
pub(super) fn tool(id: &str) -> bool {
    catalog()["tools"]
        .as_array()
        .is_some_and(|all| all.iter().any(|item| item["id"].as_str() == Some(id)))
}

// 문자·색상·숫자는 기존 파라미터 형식과 범위에 맞을 때만 받습니다.
pub(super) fn validate(parameter: &Value, value: &Value) -> HostResult<()> {
    let kind = parameter["kind"].as_str().unwrap_or("");
    let valid = match kind {
        "number" | "slider" => value.as_f64().is_some_and(|n| {
            n.is_finite()
                && n >= parameter["min"].as_f64().unwrap_or(f64::NEG_INFINITY)
                && n <= parameter["max"].as_f64().unwrap_or(f64::INFINITY)
        }),
        "choice" => value.as_str().is_some_and(|name| {
            parameter["choices"]
                .as_array()
                .is_some_and(|choices| choices.iter().any(|choice| choice.as_str() == Some(name)))
        }),
        "enum" => value.as_u64().is_some_and(|index| {
            parameter["choices"]
                .as_array()
                .is_some_and(|choices| index < choices.len() as u64)
        }),
        "color" => value
            .as_str()
            .is_some_and(|text| parse_color(text).is_some()),
        "check" => value.is_boolean(),
        "text" | "file" => value
            .as_str()
            .is_some_and(|text| text.len() <= 131072 && !text.contains('\0')),
        _ => false,
    };
    if valid {
        Ok(())
    } else {
        Err(format!(
            "'{}' 설정값이 올바르지 않습니다.",
            parameter["label"].as_str().unwrap_or("")
        ))
    }
}

// Windows 및 Skia에서 동일하게 사용하는 #RGB 또는 #ARGB 전체 문자열을 해석합니다.
pub(super) fn parse_color(value: &str) -> Option<u32> {
    let text = value.strip_prefix('#')?;
    match text.len() {
        6 => u32::from_str_radix(text, 16).ok().map(|v| v | 0xff00_0000),
        8 => u32::from_str_radix(text, 16).ok(),
        _ => None,
    }
}

// ARGB의 색상은 보존하고 실제 효과 강도만 알파에 적용합니다.
pub(super) fn alpha(color: u32, opacity: f64) -> u32 {
    (color & 0x00ff_ffff) | ((((color >> 24) as f64 * opacity.clamp(0., 1.)).round() as u32) << 24)
}

// UI 및 도형에 정해진 입력값이 없으면 고정 기본값을 사용합니다.
pub(super) fn number(value: &Value, name: &str, fallback: f64) -> f64 {
    value[name].as_f64().unwrap_or(fallback)
}

// 도구 설정 문자열은 이미 검증한 원래 선택지로만 분기합니다.
pub(super) fn choice<'a>(value: &'a Value, name: &str, fallback: &'a str) -> &'a str {
    value[name].as_str().unwrap_or(fallback)
}

// 작은 JSON의 필수 문자열과 길이를 검사합니다.
pub(super) fn string<'a>(value: &'a Value, name: &str, limit: usize) -> HostResult<&'a str> {
    value[name]
        .as_str()
        .filter(|text| !text.contains('\0') && text.len() <= limit)
        .ok_or_else(|| format!("'{name}' 입력값이 올바르지 않습니다."))
}

// 클릭·변형의 실수 좌표가 캔버스와 이동 여백을 벗어나지 않는지 확인합니다.
pub(super) fn point(value: &Value) -> HostResult<Point> {
    let x = value["x"]
        .as_f64()
        .filter(|x| x.abs() <= 98304.)
        .ok_or("이미지 가로 좌표가 올바르지 않습니다.")?;
    let y = value["y"]
        .as_f64()
        .filter(|y| y.abs() <= 98304.)
        .ok_or("이미지 세로 좌표가 올바르지 않습니다.")?;
    Ok(Point::new(x as f32, y as f32))
}

// 편집기 작은 상태의 좌표를 기존 JSON 이름으로 내보냅니다.
pub(super) fn point_json(point: Point) -> Value {
    json!({ "x": point.x, "y": point.y })
}

// 사각형 경계의 위치와 크기를 DOM과 동일한 모양으로 내보냅니다.
pub(super) fn rect_json(rect: Rect) -> Value {
    json!({ "x": rect.left, "y": rect.top, "width": rect.width(), "height": rect.height() })
}

// 색상은 캔버스 BGRA 픽셀의 실제 비선곱 값으로 복원합니다.
pub(super) fn unpremul(channel: u8, alpha: u8) -> u8 {
    if alpha == 0 {
        0
    } else {
        ((channel as u32 * 255 + alpha as u32 / 2) / alpha as u32).min(255) as u8
    }
}
