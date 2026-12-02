use super::{
    Bitmap, Graphics, Point, Surface,
    ffi::{Handle, ImageInfo, Ptr, Sampling},
};
use crate::protocol::{Cancellation, HostResult};
use std::ptr::null_mut;
use std::sync::Arc;

impl Surface {
    // 원래 조정 효과의 Skia 색상 행렬을 이미지 전체에 적용합니다.
    pub(crate) fn color_matrix(
        graphics: &Arc<Graphics>,
        bitmap: &Bitmap,
        matrix: &[f32; 20],
    ) -> HostResult<Bitmap> {
        let sk = &graphics.sk;
        let filter = Handle::new(
            unsafe { (sk.sk_colorfilter_new_color_matrix)(matrix.as_ptr()) },
            sk.sk_colorfilter_unref,
            "Skia 색상 행렬",
        )?;
        Self::filtered(graphics, bitmap, filter.ptr, null_mut(), 255, false)
    }

    // RGB 감마에만 256개 보정값을 적용하고 알파 테이블은 항등으로 둡니다.
    pub(crate) fn rgb_table(
        graphics: &Arc<Graphics>,
        bitmap: &Bitmap,
        table: &[u8; 256],
    ) -> HostResult<Bitmap> {
        let sk = &graphics.sk;
        let alpha: [u8; 256] = std::array::from_fn(|i| i as u8);
        let filter = Handle::new(
            unsafe {
                (sk.sk_colorfilter_new_table_argb)(
                    alpha.as_ptr(),
                    table.as_ptr(),
                    table.as_ptr(),
                    table.as_ptr(),
                )
            },
            sk.sk_colorfilter_unref,
            "Skia 색상 테이블",
        )?;
        Self::filtered(graphics, bitmap, filter.ptr, null_mut(), 255, false)
    }

    // 회색 변환 뒤 원래 Modulate 색과 강도로 다시 합성합니다.
    pub(crate) fn colorize(
        graphics: &Arc<Graphics>,
        bitmap: &Bitmap,
        matrix: &[f32; 20],
        color: u32,
        opacity: u8,
    ) -> HostResult<Bitmap> {
        if opacity == 0 {
            return Ok(bitmap.clone());
        }
        let sk = &graphics.sk;
        let gray = Handle::new(
            unsafe { (sk.sk_colorfilter_new_color_matrix)(matrix.as_ptr()) },
            sk.sk_colorfilter_unref,
            "Skia 회색 행렬",
        )?;
        let tint = Handle::new(
            unsafe { (sk.sk_colorfilter_new_mode)(color, 13) },
            sk.sk_colorfilter_unref,
            "Skia 색조 필터",
        )?;
        let filter = Handle::new(
            unsafe { (sk.sk_colorfilter_new_compose)(tint.ptr, gray.ptr) },
            sk.sk_colorfilter_unref,
            "Skia 색조 합성",
        )?;
        Self::filtered(
            graphics,
            bitmap,
            filter.ptr,
            null_mut(),
            opacity,
            opacity < 255,
        )
    }

    // Skia 가우시안 필터는 원래 저주파 효과와 동일한 표준편차를 받습니다.
    pub(crate) fn blur(
        graphics: &Arc<Graphics>,
        bitmap: &Bitmap,
        sigma: f32,
        cancel: &Cancellation,
    ) -> HostResult<Bitmap> {
        cancel.check()?;
        if sigma <= 0. {
            return Ok(bitmap.clone());
        }
        let sk = &graphics.sk;
        let filter = Handle::new(
            unsafe { (sk.sk_imagefilter_new_blur)(sigma, sigma, 3, null_mut(), std::ptr::null()) },
            sk.sk_imagefilter_unref,
            "Skia 흐림 필터",
        )?;
        let result = Self::filtered(graphics, bitmap, null_mut(), filter.ptr, 255, false)?;
        cancel.check()?;
        Ok(result)
    }

    // 이미지를 빌려 한 번만 그리면서 지정된 네이티브 페인트 필터를 결합합니다.
    fn filtered(
        graphics: &Arc<Graphics>,
        bitmap: &Bitmap,
        color: Ptr,
        effect: Ptr,
        opacity: u8,
        overlay: bool,
    ) -> HostResult<Bitmap> {
        let canvas = Self::bgra(
            graphics.clone(),
            bitmap.width,
            bitmap.height,
            overlay.then_some(&bitmap.bytes),
        )?;
        let sk = &graphics.sk;
        let info = ImageInfo::bgra(bitmap.width, bitmap.height);
        let data = graphics.borrow_bytes(&bitmap.bytes)?;
        let image = Handle::new(
            unsafe { (sk.sk_image_new_raster_data)(&info, data.ptr, bitmap.width as usize * 4) },
            sk.sk_image_unref,
            "Skia 필터 원본",
        )?;
        let paint = canvas.paint(u32::from(opacity) << 24 | 0x00ff_ffff, 0., 3)?;
        let bounds = bitmap.bounds();
        unsafe {
            if !color.is_null() {
                (sk.sk_paint_set_colorfilter)(paint.ptr, color);
            }
            if !effect.is_null() {
                (sk.sk_paint_set_imagefilter)(paint.ptr, effect);
            }
            (sk.sk_canvas_draw_image_rect)(
                canvas.canvas,
                image.ptr,
                &bounds,
                &bounds,
                &Sampling::linear(),
                paint.ptr,
            );
        }
        canvas.into_bitmap()
    }

    // 렌즈 효과의 방사형 오버레이를 Skia 그라디언트로 합성합니다.
    pub(crate) fn radial_overlay(
        &mut self,
        center: Point,
        radius: f32,
        end: u32,
    ) -> HostResult<()> {
        let bounds = super::Rect::image(self.width, self.height);
        let sk = &self.graphics.sk;
        let stops = [0.5, 1.0];
        let colors = [0, end];
        let shader = Handle::new(
            unsafe {
                (sk.sk_shader_new_radial_gradient)(
                    &center,
                    radius,
                    colors.as_ptr(),
                    stops.as_ptr(),
                    2,
                    0,
                    std::ptr::null(),
                )
            },
            sk.sk_shader_unref,
            "Skia 방사형 그라디언트",
        )?;
        let paint = self.paint(0xffff_ffff, 0., 3)?;
        unsafe {
            (sk.sk_paint_set_shader)(paint.ptr, shader.ptr);
            (sk.sk_canvas_draw_rect)(self.canvas, &bounds, paint.ptr);
        }
        Ok(())
    }
}

impl Surface {
    // 원본 Skia의 경사 행렬로 현재 래스터에 이미지를 그립니다.
    pub(crate) fn skew_image(
        &mut self,
        bitmap: &Bitmap,
        offset: Point,
        factor: Point,
    ) -> HostResult<()> {
        let restore = unsafe { (self.graphics.sk.sk_canvas_save)(self.canvas) };
        unsafe {
            (self.graphics.sk.sk_canvas_translate)(self.canvas, offset.x, offset.y);
            (self.graphics.sk.sk_canvas_skew)(self.canvas, factor.x, factor.y);
        }
        let drawn =
            self.draw_sampled_image(bitmap, bitmap.bounds(), bitmap.bounds(), 255, 4, false);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, restore);
        }
        drawn
    }
}
