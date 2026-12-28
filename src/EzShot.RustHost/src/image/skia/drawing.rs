use super::{
    Bitmap, Point, Rect, Surface,
    ffi::{Handle, ImageInfo, Sampling},
};
use crate::protocol::HostResult;
use std::ptr::null;

impl Surface {
    // 원본의 삼차·이중선형·최근접 보간과 SourceCopy 합성을 포함한 Skia 이미지 변환을 적용합니다.
    pub(crate) fn draw_sampled_image(
        &mut self,
        bitmap: &Bitmap,
        source: Rect,
        target: Rect,
        alpha: u8,
        sampling: u8,
        source_copy: bool,
    ) -> HostResult<()> {
        if source.empty() || target.empty() {
            return Ok(());
        }
        let s = &self.graphics.sk;
        let info = ImageInfo::bgra(bitmap.width, bitmap.height);
        let data = self.graphics.borrow_bytes(&bitmap.bytes)?;
        let image = Handle::new(
            unsafe { (s.sk_image_new_raster_data)(&info, data.ptr, bitmap.width as usize * 4) },
            s.sk_image_unref,
            "Skia 효과 이미지",
        )?;
        let paint = self.paint(
            (u32::from(alpha) << 24) | 0xff_ffff,
            0.,
            if source_copy { 1 } else { 3 },
        )?;
        let sampling = Sampling::drawing(sampling);
        unsafe {
            (s.sk_canvas_draw_image_rect)(
                self.canvas,
                image.ptr,
                &source,
                &target,
                &sampling,
                paint.ptr,
            );
        }
        Ok(())
    }

    // 동일 타일을 반복하는 Skia 셰이더로 큰 배경도 한 호출에서 그립니다.
    pub(crate) fn draw_tiled_image(
        &mut self,
        bitmap: &Bitmap,
        target: Rect,
        origin: Point,
        alpha: u8,
        sampling: u8,
        source_copy: bool,
    ) -> HostResult<()> {
        if target.empty() {
            return Ok(());
        }
        let s = &self.graphics.sk;
        let info = ImageInfo::bgra(bitmap.width, bitmap.height);
        let data = self.graphics.borrow_bytes(&bitmap.bytes)?;
        let image = Handle::new(
            unsafe { (s.sk_image_new_raster_data)(&info, data.ptr, bitmap.width as usize * 4) },
            s.sk_image_unref,
            "Skia 효과 타일",
        )?;
        let matrix = [1., 0., origin.x, 0., 1., origin.y, 0., 0., 1.];
        let sampling = Sampling::drawing(sampling);
        let shader = Handle::new(
            unsafe { (s.sk_image_make_shader)(image.ptr, 1, 1, &sampling, matrix.as_ptr()) },
            s.sk_shader_unref,
            "Skia 반복 타일 셰이더",
        )?;
        let paint = self.paint(
            (u32::from(alpha) << 24) | 0xff_ffff,
            0.,
            if source_copy { 1 } else { 3 },
        )?;
        unsafe {
            (s.sk_paint_set_shader)(paint.ptr, shader.ptr);
            (s.sk_canvas_draw_rect)(self.canvas, &target, paint.ptr);
        }
        Ok(())
    }

    // 원본 두 색과 Overlay 합성으로 전체 영역에 선형 셰이더를 적용합니다.
    pub(crate) fn draw_linear_overlay(
        &mut self,
        target: Rect,
        start: Point,
        end: Point,
        colors: [u32; 2],
    ) -> HostResult<()> {
        self.draw_linear(target, start, end, &colors, &[0., 1.], 15)
    }

    // 복수 정지점과 지정 합성 모드로 기존 효과의 직선 그라데이션을 그립니다.
    pub(crate) fn draw_linear(
        &mut self,
        target: Rect,
        start: Point,
        end: Point,
        colors: &[u32],
        stops: &[f32],
        blend: i32,
    ) -> HostResult<()> {
        if colors.len() < 2 || colors.len() != stops.len() {
            return Err("그라데이션 경계 값이 올바르지 않습니다.".into());
        }

        let s = &self.graphics.sk;
        let points = [start, end];
        let shader = Handle::new(
            unsafe {
                (s.sk_shader_new_linear_gradient)(
                    points.as_ptr(),
                    colors.as_ptr(),
                    stops.as_ptr(),
                    colors.len() as i32,
                    0,
                    null(),
                )
            },
            s.sk_shader_unref,
            "Skia 선형 셰이더",
        )?;
        let paint = self.paint(u32::MAX, 0., blend)?;
        unsafe {
            (s.sk_paint_set_shader)(paint.ptr, shader.ptr);
            (s.sk_canvas_draw_rect)(self.canvas, &target, paint.ptr);
        }
        Ok(())
    }

    // 밝은 원형 장식에 Skia의 가우스 마스크 필터를 적용합니다.
    pub(crate) fn draw_blurred_circle(
        &mut self,
        center: Point,
        radius: f32,
        color: u32,
        sigma: f32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let filter = Handle::new(
            unsafe { (s.sk_maskfilter_new_blur)(0, sigma) },
            s.sk_maskfilter_unref,
            "Skia 원형 광채",
        )?;
        let rect = Rect::new(
            center.x - radius,
            center.y - radius,
            center.x + radius,
            center.y + radius,
        );
        let paint = self.paint(color, 0., 3)?;
        unsafe {
            (s.sk_paint_set_maskfilter)(paint.ptr, filter.ptr);
            (s.sk_canvas_draw_oval)(self.canvas, &rect, paint.ptr);
        }
        Ok(())
    }

    // 스키아의 실제 획 간격으로 사각 테두리를 그립니다.
    pub(crate) fn draw_dashed_rectangle(
        &mut self,
        rect: Rect,
        color: u32,
        width: f32,
        intervals: &[f32],
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let effect = Handle::new(
            unsafe {
                (s.sk_path_effect_create_dash)(intervals.as_ptr(), intervals.len() as i32, 0.)
            },
            s.sk_path_effect_unref,
            "Skia 테두리 선 형식",
        )?;
        let paint = self.paint(color, width, 3)?;
        unsafe {
            (s.sk_paint_set_stroke_join)(paint.ptr, 0);
            (s.sk_paint_set_stroke_cap)(paint.ptr, 0);
            (s.sk_paint_set_path_effect)(paint.ptr, effect.ptr);
            (s.sk_canvas_draw_rect)(self.canvas, &rect, paint.ptr);
        }
        Ok(())
    }
}

// 이미지 필터와 도형 효과가 사용하는 스키아의 공용 드로잉 기능입니다.
impl Surface {
    // 스키아 이미지의 원본 사각형에서 지정한 합성 모드와 보간법을 적용합니다.
    pub(crate) fn draw_blend_image(
        &mut self,
        bitmap: &Bitmap,
        source: Rect,
        target: Rect,
        alpha: u8,
        sampling: u8,
        blend: i32,
    ) -> HostResult<()> {
        self.draw_filtered_image(
            bitmap,
            source,
            target,
            alpha,
            sampling,
            blend,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
        )
    }

    // 스키아의 가장자리 고정 또는 투명 경계 가우시안으로 필터를 적용합니다.
    pub(crate) fn blur_with_edge(
        graphics: &std::sync::Arc<super::Graphics>,
        bitmap: &Bitmap,
        sigma: f32,
        clamp: bool,
        cancel: &crate::protocol::Cancellation,
    ) -> HostResult<Bitmap> {
        cancel.check()?;
        if sigma <= 0. {
            return Ok(bitmap.clone());
        }
        let s = &graphics.sk;
        let filter = Handle::new(
            unsafe {
                (s.sk_imagefilter_new_blur)(
                    sigma,
                    sigma,
                    if clamp { 0 } else { 3 },
                    std::ptr::null_mut(),
                    null(),
                )
            },
            s.sk_imagefilter_unref,
            "Skia 흐림 필터",
        )?;
        let mut canvas = Surface::bgra(graphics.clone(), bitmap.width, bitmap.height, None)?;
        canvas.draw_filtered_image(
            bitmap,
            bitmap.bounds(),
            bitmap.bounds(),
            255,
            4,
            3,
            std::ptr::null_mut(),
            filter.ptr,
        )?;
        cancel.check()?;
        canvas.into_bitmap()
    }

    // 3×3 커널의 이득과 편향을 적용하고 원본 알파를 보존합니다.
    pub(crate) fn convolution(
        graphics: &std::sync::Arc<super::Graphics>,
        bitmap: &Bitmap,
        kernel: &[f32; 9],
        gain: f32,
        bias: f32,
    ) -> HostResult<Bitmap> {
        Self::convolution_with_alpha(graphics, bitmap, kernel, gain, bias, false)
    }

    // 샤프닝 설정에서만 색 보정과 함께 알파 커널 계산을 허용합니다.
    pub(crate) fn convolution_with_alpha(
        graphics: &std::sync::Arc<super::Graphics>,
        bitmap: &Bitmap,
        kernel: &[f32; 9],
        gain: f32,
        bias: f32,
        alpha: bool,
    ) -> HostResult<Bitmap> {
        let s = &graphics.sk;
        let size = [3i32, 3];
        let offset = [1i32, 1];
        let filter = Handle::new(
            unsafe {
                (s.sk_imagefilter_new_matrix_convolution)(
                    size.as_ptr(),
                    kernel.as_ptr(),
                    gain,
                    bias,
                    offset.as_ptr(),
                    0,
                    alpha,
                    std::ptr::null_mut(),
                    null(),
                )
            },
            s.sk_imagefilter_unref,
            "Skia 컨볼루션",
        )?;
        let mut canvas = Surface::bgra(graphics.clone(), bitmap.width, bitmap.height, None)?;
        canvas.draw_filtered_image(
            bitmap,
            bitmap.bounds(),
            bitmap.bounds(),
            255,
            4,
            3,
            std::ptr::null_mut(),
            filter.ptr,
        )?;
        canvas.into_bitmap()
    }

    // 원본 알파에 고정 색을 채우고 흐림 값이 있으면 같은 스키아 가우시안으로 외곽을 흐립니다.
    pub(crate) fn draw_color_blur(
        &mut self,
        bitmap: &Bitmap,
        target: Rect,
        color: u32,
        sigma: f32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let color = Handle::new(
            unsafe { (s.sk_colorfilter_new_mode)(color, 5) },
            s.sk_colorfilter_unref,
            "Skia 광채 색",
        )?;
        let filter = if sigma > 0. {
            Some(Handle::new(
                unsafe {
                    (s.sk_imagefilter_new_blur)(sigma, sigma, 3, std::ptr::null_mut(), null())
                },
                s.sk_imagefilter_unref,
                "Skia 광채 흐림",
            )?)
        } else {
            None
        };
        self.draw_filtered_image(
            bitmap,
            bitmap.bounds(),
            target,
            255,
            4,
            3,
            color.ptr,
            filter
                .as_ref()
                .map_or(std::ptr::null_mut(), |filter| filter.ptr),
        )
    }

    // 경계에서 투명해지는 방사형 그라데이션을 원하는 합성 모드로 적용합니다.
    pub(crate) fn draw_radial(
        &mut self,
        target: Rect,
        center: Point,
        radius: f32,
        colors: &[u32],
        stops: &[f32],
        blend: i32,
    ) -> HostResult<()> {
        if colors.len() < 2 || colors.len() != stops.len() || radius <= 0. {
            return Err("그라데이션 경계 값이 올바르지 않습니다.".into());
        }
        let s = &self.graphics.sk;
        let shader = Handle::new(
            unsafe {
                (s.sk_shader_new_radial_gradient)(
                    &center,
                    radius,
                    colors.as_ptr(),
                    stops.as_ptr(),
                    colors.len() as i32,
                    0,
                    null(),
                )
            },
            s.sk_shader_unref,
            "Skia 방사형 셰이더",
        )?;
        let paint = self.paint(u32::MAX, 0., blend)?;
        unsafe {
            (s.sk_paint_set_shader)(paint.ptr, shader.ptr);
            (s.sk_canvas_draw_rect)(self.canvas, &target, paint.ptr);
        }
        Ok(())
    }

    // 급격한 픽셀 경계가 필요한 모자이크 다각형에는 스무딩을 사용하지 않습니다.
    pub(crate) fn draw_aliased_polygon(&mut self, points: &[Point], argb: u32) -> HostResult<()> {
        let s = &self.graphics.sk;
        let path = self.path(points, true)?;
        let paint = self.paint(argb, 0., 3)?;
        unsafe {
            (s.sk_paint_set_antialias)(paint.ptr, false);
            (s.sk_canvas_draw_path)(self.canvas, path.ptr, paint.ptr);
        }
        Ok(())
    }

    // 스캔라인처럼 원본이 딱 끊기는 선을 같은 C ABI로 그립니다.
    pub(crate) fn draw_aliased_line(
        &mut self,
        a: Point,
        b: Point,
        argb: u32,
        width: f32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let paint = self.paint(argb, width, 3)?;
        unsafe {
            (s.sk_paint_set_antialias)(paint.ptr, false);
            (s.sk_paint_set_stroke_cap)(paint.ptr, 0);
            (s.sk_canvas_draw_line)(self.canvas, a.x, a.y, b.x, b.y, paint.ptr);
        }
        Ok(())
    }

    // 대형 픽셀을 복제하지 않고 원본 이미지·색·스키아 필터를 한 호출에 전달합니다.
    fn draw_filtered_image(
        &mut self,
        bitmap: &Bitmap,
        source: Rect,
        target: Rect,
        alpha: u8,
        sampling: u8,
        blend: i32,
        color: super::Ptr,
        filter: super::Ptr,
    ) -> HostResult<()> {
        if source.empty() || target.empty() {
            return Ok(());
        }
        let s = &self.graphics.sk;
        let info = ImageInfo::bgra(bitmap.width, bitmap.height);
        let data = self.graphics.borrow_bytes(&bitmap.bytes)?;
        let image = Handle::new(
            unsafe { (s.sk_image_new_raster_data)(&info, data.ptr, bitmap.width as usize * 4) },
            s.sk_image_unref,
            "Skia 효과 원본",
        )?;
        let paint = self.paint((u32::from(alpha) << 24) | 0xff_ffff, 0., blend)?;
        let sampling = Sampling::drawing(sampling);
        unsafe {
            if !color.is_null() {
                (s.sk_paint_set_colorfilter)(paint.ptr, color);
            }
            if !filter.is_null() {
                (s.sk_paint_set_imagefilter)(paint.ptr, filter);
            }
            (s.sk_canvas_draw_image_rect)(
                self.canvas,
                image.ptr,
                &source,
                &target,
                &sampling,
                paint.ptr,
            );
        }
        Ok(())
    }
}

impl Surface {
    // 인쇄 도트 등 원형 도형에 원하는 Skia 합성 모드를 적용합니다.
    pub(crate) fn draw_blend_circle(
        &mut self,
        center: Point,
        radius: f32,
        color: u32,
        blend: i32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let rect = Rect::new(
            center.x - radius,
            center.y - radius,
            center.x + radius,
            center.y + radius,
        );
        let paint = self.paint(color, 0., blend)?;
        unsafe {
            (s.sk_canvas_draw_oval)(self.canvas, &rect, paint.ptr);
        }
        Ok(())
    }
}

impl Surface {
    // 스키아의 원형 모서리와 Clear 합성으로 투명 구멍을 뚫습니다.
    pub(crate) fn clear_rounded(&mut self, rect: Rect, radius: f32) -> HostResult<()> {
        let s = &self.graphics.sk;
        let paint = self.paint(0, 0., 0)?;
        unsafe {
            (s.sk_paint_set_antialias)(paint.ptr, false);
            (s.sk_canvas_draw_round_rect)(self.canvas, &rect, radius, radius, paint.ptr);
        }
        Ok(())
    }

    // 테두리 부드러운 바깥쪽 발광을 기존 마스크 흐림으로 그립니다.
    pub(crate) fn draw_masked_rect(
        &mut self,
        rect: Rect,
        color: u32,
        width: f32,
        sigma: f32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let filter = Handle::new(
            unsafe { (s.sk_maskfilter_new_blur)(0, sigma) },
            s.sk_maskfilter_unref,
            "Skia 테두리 광채",
        )?;
        let paint = self.paint(color, width, 3)?;
        unsafe {
            (s.sk_paint_set_maskfilter)(paint.ptr, filter.ptr);
            (s.sk_canvas_draw_rect)(self.canvas, &rect, paint.ptr);
        }
        Ok(())
    }
}

impl Surface {
    // 기준점을 고정한 반사면 기울기 변환을 지정 작업 동안만 유지합니다.
    pub(crate) fn skewed<T>(
        &mut self,
        pivot: Point,
        skew: Point,
        action: impl FnOnce(&mut Self) -> T,
    ) -> T {
        let s = &self.graphics.sk;
        let save = unsafe {
            let save = (s.sk_canvas_save)(self.canvas);
            (s.sk_canvas_translate)(self.canvas, pivot.x, pivot.y);
            (s.sk_canvas_skew)(self.canvas, skew.x, skew.y);
            (s.sk_canvas_translate)(self.canvas, -pivot.x, -pivot.y);
            save
        };
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, save);
        }
        result
    }

    // 원본 픽셀의 알파를 팽창시키고 외곽선에 지정한 색을 합성합니다.
    pub(crate) fn draw_color_dilate(
        &mut self,
        bitmap: &Bitmap,
        target: Rect,
        color: u32,
        radius: f32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let color = Handle::new(
            unsafe { (s.sk_colorfilter_new_mode)(color, 5) },
            s.sk_colorfilter_unref,
            "Skia 외곽선 색",
        )?;
        let filter = Handle::new(
            unsafe { (s.sk_imagefilter_new_dilate)(radius, radius, std::ptr::null_mut(), null()) },
            s.sk_imagefilter_unref,
            "Skia 외곽선 팽창",
        )?;
        self.draw_filtered_image(
            bitmap,
            bitmap.bounds(),
            target,
            255,
            4,
            3,
            color.ptr,
            filter.ptr,
        )
    }
}

impl Surface {
    // 반복 글리프의 알파를 공유하며 셀마다 실제 원본 색으로 입힙니다.
    pub(crate) fn draw_color_sprite(
        &mut self,
        bitmap: &Bitmap,
        target: Rect,
        color: u32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let filter = Handle::new(
            unsafe { (s.sk_colorfilter_new_mode)(color, 5) },
            s.sk_colorfilter_unref,
            "Skia 표본 색상",
        )?;
        self.draw_filtered_image(
            bitmap,
            bitmap.bounds(),
            target,
            255,
            4,
            3,
            filter.ptr,
            std::ptr::null_mut(),
        )
    }

    // 광선 스트로크에서 시작점과 끝점 사이의 알파를 선형으로 줄입니다.
    pub(crate) fn draw_gradient_line(
        &mut self,
        start: Point,
        end: Point,
        colors: [u32; 2],
        width: f32,
        blend: i32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let points = [start, end];
        let stops = [0., 1.];
        let filter = Handle::new(
            unsafe {
                (s.sk_shader_new_linear_gradient)(
                    points.as_ptr(),
                    colors.as_ptr(),
                    stops.as_ptr(),
                    2,
                    0,
                    null(),
                )
            },
            s.sk_shader_unref,
            "Skia 직선 광선",
        )?;
        let paint = self.paint(u32::MAX, width, blend)?;
        unsafe {
            (s.sk_paint_set_shader)(paint.ptr, filter.ptr);
            (s.sk_canvas_draw_line)(self.canvas, start.x, start.y, end.x, end.y, paint.ptr);
        }
        Ok(())
    }
}

impl Surface {
    // 필터 원본의 경로 방향을 따르는 Skia 다각형 안에 안티앨리어싱으로 그립니다.
    pub(crate) fn clip_polygon_antialiased<T>(
        &mut self,
        points: &[Point],
        action: impl FnOnce(&mut Self) -> T,
    ) -> HostResult<T> {
        let path = self.path(points, true)?;
        let s = &self.graphics.sk;
        let save = unsafe {
            (s.sk_path_set_filltype)(path.ptr, 0);
            let save = (s.sk_canvas_save)(self.canvas);
            (s.sk_canvas_clip_path_with_operation)(self.canvas, path.ptr, 1, true);
            save
        };
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, save);
        }
        Ok(result)
    }
}

impl Surface {
    // 찢긴 종이 모서리의 2차 곡선을 안티앨리어싱 마스크로 적용합니다.
    pub(crate) fn clip_quadratic_antialiased<T>(
        &mut self,
        points: &[Point],
        action: impl FnOnce(&mut Self) -> T,
    ) -> HostResult<T> {
        let s = &self.graphics.sk;
        let path = Handle::new(
            unsafe { (s.sk_path_new)() },
            s.sk_path_delete,
            "Skia 곡선 경계",
        )?;
        if let Some(first) = points.first() {
            let last = points[points.len() - 1];
            unsafe {
                (s.sk_path_move_to)(path.ptr, (first.x + last.x) * 0.5, (first.y + last.y) * 0.5);
            }
            for (index, current) in points.iter().enumerate() {
                let next = points[(index + 1) % points.len()];
                unsafe {
                    (s.sk_path_quad_to)(
                        path.ptr,
                        current.x,
                        current.y,
                        (current.x + next.x) * 0.5,
                        (current.y + next.y) * 0.5,
                    );
                }
            }
            unsafe {
                (s.sk_path_close)(path.ptr);
            }
        }
        let save = unsafe {
            let save = (s.sk_canvas_save)(self.canvas);
            (s.sk_canvas_clip_path_with_operation)(self.canvas, path.ptr, 1, true);
            save
        };
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, save);
        }
        Ok(result)
    }
}

impl Surface {
    // 회로판 도선의 밝은 부분을 스키아 가우스 마스크로 흐립니다.
    pub(crate) fn draw_masked_line(
        &mut self,
        a: Point,
        b: Point,
        color: u32,
        width: f32,
        sigma: f32,
    ) -> HostResult<()> {
        let s = &self.graphics.sk;
        let filter = Handle::new(
            unsafe { (s.sk_maskfilter_new_blur)(0, sigma) },
            s.sk_maskfilter_unref,
            "Skia 도선 광채",
        )?;
        let paint = self.paint(color, width, 3)?;
        unsafe {
            (s.sk_paint_set_maskfilter)(paint.ptr, filter.ptr);
            (s.sk_canvas_draw_line)(self.canvas, a.x, a.y, b.x, b.y, paint.ptr);
        }
        Ok(())
    }
}
