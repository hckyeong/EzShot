use super::{Point, Rect, Surface, ffi::Handle};
use crate::protocol::HostResult;

impl Surface {
    // 원래 창의 둥근 모서리에 Skia 마스크 흐림 그림자를 그립니다.
    pub(crate) fn draw_masked_rounded_rect(
        &mut self,
        rect: Rect,
        radius: f32,
        color: u32,
        sigma: f32,
    ) -> HostResult<()> {
        let sk = &self.graphics.sk;
        let filter = Handle::new(
            unsafe { (sk.sk_maskfilter_new_blur)(0, sigma) },
            sk.sk_maskfilter_unref,
            "Skia 창 그림자",
        )?;
        let paint = self.paint(color, 0., 3)?;
        unsafe {
            (sk.sk_paint_set_maskfilter)(paint.ptr, filter.ptr);
            (sk.sk_canvas_draw_round_rect)(self.canvas, &rect, radius, radius, paint.ptr);
        }
        Ok(())
    }

    // 팔레트의 면과 픽셀 장식을 원래 안티앨리어싱 해제 상태로 그립니다.
    pub(crate) fn aliased_rect(&mut self, rect: Rect, color: u32, width: f32) -> HostResult<()> {
        let sk = &self.graphics.sk;
        let paint = self.paint(color, width, 3)?;
        unsafe {
            (sk.sk_paint_set_antialias)(paint.ptr, false);
            (sk.sk_paint_set_stroke_join)(paint.ptr, 0);
            (sk.sk_canvas_draw_rect)(self.canvas, &rect, paint.ptr);
        }
        Ok(())
    }

    // 장식의 원본 삼차 베지어 제어점과 둥근 선 모서리를 그대로 사용합니다.
    pub(crate) fn stroke_cubic(
        &mut self,
        start: Point,
        curves: &[[Point; 3]],
        color: u32,
        width: f32,
    ) -> HostResult<()> {
        let sk = &self.graphics.sk;
        let path = Handle::new(
            unsafe { (sk.sk_path_new)() },
            sk.sk_path_delete,
            "Skia 곡선 장식",
        )?;
        let paint = self.paint(color, width, 3)?;
        unsafe {
            (sk.sk_path_move_to)(path.ptr, start.x, start.y);
            for [a, b, c] in curves {
                (sk.sk_path_cubic_to)(path.ptr, a.x, a.y, b.x, b.y, c.x, c.y);
            }
            (sk.sk_canvas_draw_path)(self.canvas, path.ptr, paint.ptr);
        }
        Ok(())
    }
}
