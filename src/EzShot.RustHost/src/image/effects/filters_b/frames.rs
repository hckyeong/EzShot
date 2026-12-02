// ShareX.ImageEditor 테두리와 창 효과. Copyright (c) 2007-2026 ShareX Team. GPL-2.0-or-later.
use super::{
    Rgba, argb, byte, color_at, hash, integer, lerp, number, packed, percent, smooth, write_rgba,
};
use crate::{
    image::skia::{Align, Bitmap, Graphics, Point, Rect, Style, Surface, TextStyle, size, zeroes},
    protocol::{Cancellation, HostResult},
};
use serde_json::Value;
use std::sync::Arc;

mod textures;
mod vector;
mod window;

// 카탈로그의 열다섯 액자·창 효과를 각각 기존 연산으로 보냅니다.
pub(super) fn apply(
    graphics: &Arc<Graphics>,
    source: &Bitmap,
    id: &str,
    args: &Value,
    cancel: &Cancellation,
) -> Option<HostResult<Bitmap>> {
    Some(match id {
        "macos_window" | "windows11_window" => {
            window::desktop(graphics, source, args, id == "macos_window")
        }
        "polaroid_frame" => window::polaroid(graphics, source, args),
        "marble_border" => textures::marble(graphics, source, args, cancel),
        "mosaic_tile_border" => textures::mosaic(graphics, source, args, cancel),
        "rainbow_border" => textures::rainbow(graphics, source, args, cancel),
        "rope_border" => textures::rope(graphics, source, args, cancel),
        "starfield_border" => textures::starfield(graphics, source, args, cancel),
        "watercolor_border" => textures::watercolor(source, args, cancel),
        "wooden_frame" => textures::wood(graphics, source, args, cancel),
        "neon_glow_border" => vector::neon(graphics, source, args),
        "ornate_scroll_border" => vector::ornate(graphics, source, args),
        "stained_glass_border" => vector::stained_glass(graphics, source, args, cancel),
        "zigzag_border" => vector::zigzag(graphics, source, args),
        "minecraft_grass" => vector::grass(graphics, source, args, cancel),
        _ => return None,
    })
}

#[derive(Clone, Copy)]
struct Frame {
    border: i32,
    width: i32,
    height: i32,
    source_width: i32,
    source_height: i32,
}

#[derive(Clone, Copy)]
enum Side {
    Top,
    Bottom,
    Left,
    Right,
}

impl Frame {
    // 원본 픽셀을 중앙에 두고 양쪽에 동일한 두께의 액자를 추가합니다.
    fn new(source: &Bitmap, border: i32) -> Self {
        let (w, h) = (source.width as i32, source.height as i32);
        Self {
            border,
            width: w + border * 2,
            height: h + border * 2,
            source_width: w,
            source_height: h,
        }
    }

    // 원본과 겹치지 않는 밴드는 윗면·아랫면·왼쪽·오른쪽 순으로 분류합니다.
    fn side(self, x: i32, y: i32) -> Option<Side> {
        if y < self.border {
            Some(Side::Top)
        } else if y >= self.height - self.border {
            Some(Side::Bottom)
        } else if x < self.border {
            Some(Side::Left)
        } else if x >= self.width - self.border {
            Some(Side::Right)
        } else {
            None
        }
    }

    // 그래디언트와 Skia 도형이 모두 같은 실제 출력 크기를 사용합니다.
    fn bounds(self) -> Rect {
        box_xy(0., 0., self.width as f32, self.height as f32)
    }

    // 별도 원본 합성 없이 액자 면을 새로 구성할 캔버스를 엽니다.
    fn surface(self, graphics: &Arc<Graphics>) -> HostResult<Surface> {
        Surface::bgra(
            graphics.clone(),
            self.width as u32,
            self.height as u32,
            None,
        )
    }

    // 장식의 안쪽 경계를 원본 크기 그대로 반환합니다.
    fn inner(self) -> Rect {
        box_xy(
            self.border as f32,
            self.border as f32,
            self.source_width as f32,
            self.source_height as f32,
        )
    }

    // 절차적으로 생성된 액자 밴드만 방문하고 큰 결과는 행 단위로 취소합니다.
    fn texture(
        self,
        graphics: &Arc<Graphics>,
        cancel: &Cancellation,
        mut shade: impl FnMut(i32, i32, Side) -> Rgba,
    ) -> HostResult<Surface> {
        let (w, h) = (self.width as u32, self.height as u32);
        let mut pixels = zeroes(size(w, h)?)?;
        for (y, row) in pixels.chunks_exact_mut(w as usize * 4).enumerate() {
            cancel.check()?;
            for (x, pixel) in row.chunks_exact_mut(4).enumerate() {
                if let Some(side) = self.side(x as i32, y as i32) {
                    write_rgba(pixel, shade(x as i32, y as i32, side));
                }
            }
        }
        Surface::bgra(graphics.clone(), w, h, Some(&pixels))
    }

    // 원본 사진을 현재 프레임의 안쪽에 좌표 변환 없이 그립니다.
    fn photo(self, target: &mut Surface, source: &Bitmap) -> HostResult<()> {
        target.draw_sampled_image(source, source.bounds(), self.inner(), 255, 4, false)
    }
}

// 원래 효과의 위치와 폭·높이 인자를 Skia 끝점 좌표로 바꿉니다.
fn box_xy(x: f32, y: f32, w: f32, h: f32) -> Rect {
    Rect::new(x, y, x + w, y + h)
}

// 색상별 원래 알파 대신 마스크의 지정 알파를 설정합니다.
fn alpha(color: u32, value: u8) -> u32 {
    (color & 0x00ff_ffff) | ((value as u32) << 24)
}

// 독립 ARGB를 공용 픽셀 순서로 가져옵니다.
fn rgba(color: u32) -> Rgba {
    let [a, r, g, b] = color.to_be_bytes();
    [r, g, b, a]
}

// HSV로 지정된 유리·도자기·무지개의 원래 색상환을 구합니다.
fn hsv(h: f32, s: f32, v: f32) -> Rgba {
    let h = h.rem_euclid(360.) / 60.;
    let c = v * s / 10000.;
    let x = c * (1. - (h % 2. - 1.).abs());
    let m = v / 100. - c;
    let channels = match h as i32 {
        0 => [c, x, 0.],
        1 => [x, c, 0.],
        2 => [0., c, x],
        3 => [0., x, c],
        4 => [x, 0., c],
        _ => [c, 0., x],
    };
    [
        byte((channels[0] + m) * 255.),
        byte((channels[1] + m) * 255.),
        byte((channels[2] + m) * 255.),
        255,
    ]
}

// Skia 면 그리기에 사용되는 한 색을 준비합니다.
fn fill(color: u32) -> Style {
    Style {
        stroke: color,
        fill: Some(color),
        width: 0.,
    }
}

// 테두리 및 아이콘의 선색과 원래 선폭을 준비합니다.
fn stroke(color: u32, width: f32) -> Style {
    Style {
        stroke: color,
        fill: None,
        width,
    }
}

// 이미지 촬영을 모사하는 창·인화지의 실제 글꼴과 정렬을 만듭니다.
fn font(family: &str, size: f32, color: u32, align: Align) -> TextStyle {
    TextStyle {
        font: family.into(),
        size,
        color,
        wrap: None,
        align,
        bold: false,
    }
}

// 원래 카탈로그의 기본값까지 정규화된 체크 상태를 읽습니다.
fn check(args: &Value, key: &str) -> bool {
    args[key].as_bool().unwrap_or(false)
}
