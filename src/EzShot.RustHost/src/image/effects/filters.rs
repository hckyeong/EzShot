use super::remove_background;
use crate::{
    image::skia::{Bitmap, Graphics},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

// 필터의 원래 ID를 해당 효과 실행기로 전달합니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    bitmap: &Bitmap,
    id: &str,
    values: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    match id {
        "remove_background" => Some(remove_background::apply(graphics, bitmap, values, cancel)),
        _ => super::filters_a::apply(graphics, bitmap, id, values, cancel)
            .or_else(|| super::filters_b::apply(graphics, bitmap, id, values, cancel)),
    }
}
