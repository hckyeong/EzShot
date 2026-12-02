use crate::{
    ALLOCATION, INVALID, boundary,
    geometry::Rect,
    placement_group::{Item, aligned},
    timeline_selection::{Guid, Range, ids, publish},
};

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Effect {
    pub rect: Rect,
    pub font: f64,
    pub stroke: f64,
    pub strength: f64,
}
#[repr(C)]
pub struct Input {
    pub placements: Range<Item>,
    pub effects: Range<Effect>,
    pub referenced: Range<Guid>,
    pub bounds: Rect,
    pub width: i32,
    pub height: i32,
}

// 오른쪽·아래쪽 덧셈 반올림이 목표 경계를 넘으면 길이를 한 실수 단위 줄입니다.
fn extent(start: f64, end: f64) -> f64 {
    let length = end - start;
    if start + length > end {
        length.next_down()
    } else {
        length
    }
}
// 정수 출력 패딩을 제외한 참조 배치 합집합과 모든 효과 스타일을 함께 변환합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_timeline_canvas_resize(
    input: *const Input,
    placements: *mut Rect,
    effects: *mut Effect,
) -> i32 {
    boundary(|| {
        if !aligned(input) {
            return Err(INVALID);
        }
        let input = unsafe { &*input };
        if (input.placements.length > 0 && !aligned(placements))
            || (input.effects.length > 0 && !aligned(effects))
        {
            return Err(INVALID);
        }
        let items = unsafe { input.placements.read()? };
        let shapes = unsafe { input.effects.read()? };
        let referenced = ids(unsafe { input.referenced.read()? })?;
        let mut union: Option<(f64, f64, f64, f64)> = None;
        for item in items.iter().filter(|i| referenced.contains(&i.id)) {
            let p = item.rect;
            let right = p.x + p.width;
            let bottom = p.y + p.height;
            union = Some(match union {
                None => (p.x, p.y, right, bottom),
                Some((x, y, r, b)) => (
                    if p.x < x { p.x } else { x },
                    if p.y < y { p.y } else { y },
                    if right > r { right } else { r },
                    if bottom > b { bottom } else { b },
                ),
            });
        }
        let (left, top, source_width, source_height) = union.map_or(
            (
                input.bounds.x,
                input.bounds.y,
                input.bounds.width,
                input.bounds.height,
            ),
            |(l, t, r, b)| (l, t, r - l, b - t),
        );
        let width = f64::from(input.width);
        let height = f64::from(input.height);
        let sx = width / source_width;
        let sy = height / source_height;
        let style_scale = (sx * sy).sqrt();
        let mut result = Vec::new();
        result
            .try_reserve_exact(items.len())
            .map_err(|_| ALLOCATION)?;
        for item in items {
            let p = item.rect;
            let x = (p.x - left) / source_width * width;
            let y = (p.y - top) / source_height * height;
            let right = (p.x + p.width - left) / source_width * width;
            let bottom = (p.y + p.height - top) / source_height * height;
            result.push(Rect {
                x,
                y,
                width: extent(x, right),
                height: extent(y, bottom),
            });
        }
        let mut result_effects = Vec::new();
        result_effects
            .try_reserve_exact(shapes.len())
            .map_err(|_| ALLOCATION)?;
        for effect in shapes {
            let e = effect.rect;
            result_effects.push(Effect {
                rect: Rect {
                    x: (e.x - left) * sx,
                    y: (e.y - top) * sy,
                    width: e.width * sx,
                    height: e.height * sy,
                },
                font: effect.font * sy,
                stroke: effect.stroke * style_scale,
                strength: effect.strength * style_scale,
            });
        }
        unsafe {
            publish(placements, &result)?;
            publish(effects, &result_effects)?;
        }
        Ok(())
    })
}
