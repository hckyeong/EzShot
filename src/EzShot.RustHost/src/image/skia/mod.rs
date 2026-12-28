mod color;
mod drawing;
mod ffi;
mod frame_shapes;
mod text;

use crate::protocol::{Cancellation, HostResult};
use ffi::{Handle, HarfBuzz, ImageInfo, JpegOptions, PngOptions, Ptr, Sampling, Skia, WebpOptions};
use std::{
    collections::HashMap,
    fs::{self, File},
    io::Read,
    path::Path,
    ptr::null_mut,
    sync::{Arc, Mutex},
};

pub(crate) use text::{Align, TextStyle};

pub(crate) const MAX_IMAGE_BYTES: usize = 256 * 1024 * 1024;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub(crate) struct Point {
    pub x: f32,
    pub y: f32,
}

impl Point {
    // 화면 위치를 픽셀 좌표로 만듭니다.
    pub(crate) fn new(x: f32, y: f32) -> Self {
        Self { x, y }
    }

    // 두 픽셀 위치의 화면상 거리를 구합니다.
    pub(crate) fn distance(self, other: Self) -> f32 {
        (self.x - other.x).hypot(self.y - other.y)
    }
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub(crate) struct Rect {
    pub left: f32,
    pub top: f32,
    pub right: f32,
    pub bottom: f32,
}

impl Rect {
    // 원본 기준 왼쪽·위·오른쪽·아래 경계 사각형을 만듭니다.
    pub(crate) fn new(left: f32, top: f32, right: f32, bottom: f32) -> Self {
        Self {
            left,
            top,
            right,
            bottom,
        }
    }

    // 방향에 관계없이 두 포인터가 이루는 사각형을 만듭니다.
    pub(crate) fn between(a: Point, b: Point) -> Self {
        Self::new(a.x.min(b.x), a.y.min(b.y), a.x.max(b.x), a.y.max(b.y))
    }

    // 실제 이미지 픽셀 전체를 포함하는 사각형을 반환합니다.
    pub(crate) fn image(width: u32, height: u32) -> Self {
        Self::new(0., 0., width as f32, height as f32)
    }

    // 사각형의 가로 길이를 반환합니다.
    pub(crate) fn width(self) -> f32 {
        self.right - self.left
    }

    // 사각형의 세로 길이를 반환합니다.
    pub(crate) fn height(self) -> f32 {
        self.bottom - self.top
    }

    // 가로·세로가 모두 양수인지 확인합니다.
    pub(crate) fn empty(self) -> bool {
        self.width() <= 0. || self.height() <= 0.
    }

    // 손잡이와 회전의 기준 중앙점을 구합니다.
    pub(crate) fn center(self) -> Point {
        Point::new(
            (self.left + self.right) * 0.5,
            (self.top + self.bottom) * 0.5,
        )
    }

    // 동일 크기를 유지하면서 픽셀 오프셋을 더합니다.
    pub(crate) fn offset(self, x: f32, y: f32) -> Self {
        Self::new(self.left + x, self.top + y, self.right + x, self.bottom + y)
    }

    // 앞뒤 프레임의 변경 영역을 한 사각형으로 합칩니다.
    pub(crate) fn union(self, other: Self) -> Self {
        if self.empty() {
            return other;
        }
        if other.empty() {
            return self;
        }
        Self::new(
            self.left.min(other.left),
            self.top.min(other.top),
            self.right.max(other.right),
            self.bottom.max(other.bottom),
        )
    }

    // 영역을 실제 캔버스의 표시 경계로 제한합니다.
    pub(crate) fn intersect(self, other: Self) -> Self {
        Self::new(
            self.left.max(other.left),
            self.top.max(other.top),
            self.right.min(other.right),
            self.bottom.min(other.bottom),
        )
    }

    // 도형 선과 안티앨리어싱까지 표시 변경 영역에 포함합니다.
    pub(crate) fn inflate(self, amount: f32) -> Self {
        Self::new(
            self.left - amount,
            self.top - amount,
            self.right + amount,
            self.bottom + amount,
        )
    }

    // 선택 클릭이 현재 도형의 바운드 안에 있는지 확인합니다.
    pub(crate) fn contains(self, point: Point) -> bool {
        point.x >= self.left
            && point.x <= self.right
            && point.y >= self.top
            && point.y <= self.bottom
    }
}

#[derive(Clone, Copy)]
pub(crate) struct Style {
    pub stroke: u32,
    pub fill: Option<u32>,
    pub width: f32,
}

#[derive(Clone)]
pub(crate) struct Bitmap {
    pub width: u32,
    pub height: u32,
    pub bytes: Arc<Vec<u8>>,
}

impl Bitmap {
    // 길이가 정확한 미리 곱한 BGRA 픽셀을 문서와 실행 취소가 공유하도록 소유합니다.
    pub(crate) fn new(width: u32, height: u32, bytes: Vec<u8>) -> HostResult<Self> {
        if bytes.len() != size(width, height)? {
            return Err("이미지 픽셀 길이가 올바르지 않습니다.".into());
        }
        Ok(Self {
            width,
            height,
            bytes: Arc::new(bytes),
        })
    }

    // 투명 바탕을 엔진의 크기 제한 안에서 한 번 할당합니다.
    pub(crate) fn blank(width: u32, height: u32) -> HostResult<Self> {
        Self::new(width, height, zeroes(size(width, height)?)?)
    }

    // 합성 바운드의 기본 사진 영역을 가져옵니다.
    pub(crate) fn bounds(&self) -> Rect {
        Rect::image(self.width, self.height)
    }
}

pub(crate) struct Graphics {
    sk: Skia,
    hb: HarfBuzz,
    fonts: Mutex<HashMap<(String, bool, bool), Arc<text::FontBytes>>>,
}

impl Graphics {
    // 배포된 Skia와 HarfBuzz 네이티브 C API를 같은 수명으로 준비합니다.
    pub(crate) fn load(app_dir: &Path) -> HostResult<Arc<Self>> {
        Ok(Arc::new(Self {
            sk: Skia::load(&app_dir.join("libSkiaSharp.dll"))?,
            hb: HarfBuzz::load(&app_dir.join("libHarfBuzzSharp.dll"))?,
            fonts: Mutex::new(HashMap::new()),
        }))
    }

    // 입력 파일의 실제 헤더와 데이터 길이를 검사한 뒤 기존 Skia 코덱으로 읽습니다.
    pub(crate) fn read(self: &Arc<Self>, path: &Path, cancel: &Cancellation) -> HostResult<Bitmap> {
        if !path.is_absolute()
            || !fs::metadata(path)
                .map_err(|error| error.to_string())?
                .is_file()
        {
            return Err("올바른 이미지 파일 경로를 선택하세요.".into());
        }
        let mut bytes = Vec::new();
        let file = File::open(path).map_err(|error| error.to_string())?;
        let length = file.metadata().map_err(|error| error.to_string())?.len();
        if length == 0 || length > MAX_IMAGE_BYTES as u64 {
            return Err("이미지 파일은 비어 있지 않고 256MiB 이하여야 합니다.".into());
        }
        bytes
            .try_reserve_exact(length as usize)
            .map_err(|_| "이미지 입력 메모리가 부족합니다.")?;
        let mut input = file.take((MAX_IMAGE_BYTES + 1) as u64);
        let mut buffer = [0; 65536];
        loop {
            cancel.check()?;
            let read = input.read(&mut buffer).map_err(|error| error.to_string())?;
            if read == 0 {
                break;
            }
            bytes.extend_from_slice(&buffer[..read]);
        }
        self.decode(&bytes, false, cancel)
    }

    // 픽셀을 디코딩하지 않고 코덱의 원본 치수와 회전 방향만 조회합니다.
    pub(crate) fn dimensions(&self, bytes: &[u8], cancel: &Cancellation) -> HostResult<(u32, u32)> {
        if bytes.is_empty() || bytes.len() > MAX_IMAGE_BYTES {
            return Err("이미지 입력 용량이 올바르지 않습니다.".into());
        }
        cancel.check()?;
        let data = self.borrow_bytes(bytes)?;
        let codec = Handle::new(unsafe { (self.sk.sk_codec_new_from_data)(data.ptr) },
            self.sk.sk_codec_destroy, "이미지 코덱")?;
        let mut info = ImageInfo::bgra(0, 0);
        unsafe { (self.sk.sk_codec_get_info)(codec.ptr, &mut info); }
        if info.width <= 0 || info.height <= 0 { return Err("이미지 치수가 올바르지 않습니다.".into()); }
        let (width, height) = (info.width as u32, info.height as u32);
        size(width, height)?;
        let rotated = unsafe { (self.sk.sk_codec_get_origin)(codec.ptr) } >= 5;
        Ok(if rotated { (height, width) } else { (width, height) })
    }

    // 한 프레임을 미리 곱한 BGRA로 읽고 EXIF 방향을 원본 좌표에 반영합니다.
    pub(crate) fn decode(
        &self,
        bytes: &[u8],
        first_frame: bool,
        cancel: &Cancellation,
    ) -> HostResult<Bitmap> {
        if bytes.is_empty() || bytes.len() > MAX_IMAGE_BYTES {
            return Err("이미지 입력 용량이 올바르지 않습니다.".into());
        }
        cancel.check()?;
        let s = &self.sk;
        let data = self.borrow_bytes(bytes)?;
        let codec = Handle::new(
            unsafe { (s.sk_codec_new_from_data)(data.ptr) },
            s.sk_codec_destroy,
            "이미지 코덱",
        )?;
        if !first_frame && unsafe { (s.sk_codec_get_frame_count)(codec.ptr) } > 1 {
            return Err(
                "여러 프레임이 있는 사진은 지원하지 않습니다. 정지 이미지로 저장해 주세요.".into(),
            );
        }
        let mut encoded = ImageInfo::bgra(0, 0);
        unsafe {
            (s.sk_codec_get_info)(codec.ptr, &mut encoded);
        }
        if encoded.width <= 0 || encoded.height <= 0 {
            return Err("이미지 치수가 올바르지 않습니다.".into());
        }
        let w = encoded.width as u32;
        let h = encoded.height as u32;
        let mut pixels = zeroes(size(w, h)?)?;
        let srgb = Handle::new(
            unsafe { (s.sk_colorspace_new_srgb)() },
            s.sk_colorspace_unref,
            "표준 이미지 색 공간",
        )?;
        let info = ImageInfo {
            color_space: srgb.ptr,
            ..ImageInfo::bgra(w, h)
        };
        let code = unsafe {
            (s.sk_codec_get_pixels)(
                codec.ptr,
                &info,
                pixels.as_mut_ptr().cast(),
                w as usize * 4,
                null_mut(),
            )
        };
        if code != 0 {
            return Err(format!("이미지를 디코딩할 수 없습니다. ({code})"));
        }
        cancel.check()?;
        let origin = unsafe { (s.sk_codec_get_origin)(codec.ptr) };
        if origin == 1 {
            return Bitmap::new(w, h, pixels);
        }
        orient(pixels, w, h, origin, cancel)
    }

    // 픽셀을 다시 복사하지 않고 검증된 Skia PNG·JPEG·WebP 인코더에 전달합니다.
    pub(crate) fn encode(&self, bitmap: &Bitmap, format: &str) -> HostResult<Vec<u8>> {
        let s = &self.sk;
        let info = ImageInfo::bgra(bitmap.width, bitmap.height);
        let pixmap = Handle::new(
            unsafe {
                (s.sk_pixmap_new_with_params)(
                    &info,
                    bitmap.bytes.as_ptr().cast(),
                    bitmap.width as usize * 4,
                )
            },
            s.sk_pixmap_destructor,
            "출력 이미지 픽셀",
        )?;
        let stream = Handle::new(
            unsafe { (s.sk_dynamicmemorywstream_new)() },
            s.sk_dynamicmemorywstream_destroy,
            "출력 이미지 스트림",
        )?;
        let result = unsafe {
            match format {
                "jpg" | "jpeg" => (s.sk_jpegencoder_encode)(
                    stream.ptr,
                    pixmap.ptr,
                    &JpegOptions {
                        quality: 95,
                        downsample: 0,
                        alpha: 1,
                        xmp: null_mut(),
                        icc: null_mut(),
                        description: null_mut(),
                    },
                ),
                "png" => (s.sk_pngencoder_encode)(
                    stream.ptr,
                    pixmap.ptr,
                    &PngOptions {
                        filters: 248,
                        level: 6,
                        comments: null_mut(),
                        icc: null_mut(),
                        description: null_mut(),
                    },
                ),
                "webp" => (s.sk_webpencoder_encode)(
                    stream.ptr,
                    pixmap.ptr,
                    &WebpOptions {
                        compression: 1,
                        quality: 95.,
                        icc: null_mut(),
                        description: null_mut(),
                    },
                ),
                _ => return Err("저장 형식은 PNG, JPEG, WebP입니다.".into()),
            }
        };
        if !result {
            return Err("이미지를 인코딩할 수 없습니다.".into());
        }
        let data = Handle::new(
            unsafe { (s.sk_dynamicmemorywstream_detach_as_data)(stream.ptr) },
            s.sk_data_unref,
            "출력 이미지",
        )?;
        let length = unsafe { (s.sk_data_get_size)(data.ptr) };
        let pointer = unsafe { (s.sk_data_get_data)(data.ptr) };
        if length == 0 || length > MAX_IMAGE_BYTES || pointer.is_null() {
            return Err("출력 이미지 크기가 올바르지 않습니다.".into());
        }
        Ok(unsafe { std::slice::from_raw_parts(pointer, length) }.to_vec())
    }

    // C 핸들의 범위 동안 호출자의 원본 바이트를 빌려 Skia의 두 번째 픽셀 배열을 피합니다.
    fn borrow_bytes<'a>(&self, bytes: &'a [u8]) -> HostResult<BorrowedData<'a>> {
        let s = &self.sk;
        let ptr = unsafe {
            (s.sk_data_new_with_proc)(
                bytes.as_ptr().cast_mut().cast(),
                bytes.len(),
                Some(borrowed_release),
                null_mut(),
            )
        };
        Ok(BorrowedData {
            handle: Handle::new(ptr, s.sk_data_unref, "이미지 데이터")?,
            _lifetime: bytes,
        })
    }
}

struct BorrowedData<'a> {
    handle: Handle,
    _lifetime: &'a [u8],
}
impl std::ops::Deref for BorrowedData<'_> {
    type Target = Handle;
    // 빌린 바이트와 함께 네이티브 데이터 핸들을 제공합니다.
    fn deref(&self) -> &Handle {
        &self.handle
    }
}

// 원본 데이터는 Rust 슬라이스가 소유하므로 Skia가 별도로 해제하지 않습니다.
unsafe extern "C" fn borrowed_release(_: Ptr, _: Ptr) {}

pub(crate) struct Surface {
    surface: Option<Handle>,
    canvas: Ptr,
    pixels: Vec<u8>,
    width: u32,
    height: u32,
    graphics: Arc<Graphics>,
}

impl Surface {
    // Skia 래스터는 고정 크기 Rust BGRA 버퍼에 직접 그립니다.
    pub(crate) fn bgra(
        graphics: Arc<Graphics>,
        width: u32,
        height: u32,
        initial: Option<&[u8]>,
    ) -> HostResult<Self> {
        let length = size(width, height)?;
        let mut pixels = zeroes(length)?;
        if let Some(input) = initial {
            if input.len() != length {
                return Err("캔버스 픽셀 길이가 올바르지 않습니다.".into());
            }
            pixels.copy_from_slice(input);
        }
        let s = &graphics.sk;
        let info = ImageInfo::bgra(width, height);
        let surface = Handle::new(
            unsafe {
                (s.sk_surface_new_raster_direct)(
                    &info,
                    pixels.as_mut_ptr().cast(),
                    width as usize * 4,
                    None,
                    null_mut(),
                    null_mut(),
                )
            },
            s.sk_surface_unref,
            "Skia 래스터 캔버스",
        )?;
        let canvas = unsafe { (s.sk_surface_get_canvas)(surface.ptr) };
        if canvas.is_null() {
            return Err("Skia 캔버스를 가져올 수 없습니다.".into());
        }
        Ok(Self {
            surface: Some(surface),
            canvas,
            pixels,
            width,
            height,
            graphics,
        })
    }

    // 렌더 완료 픽셀을 복사하지 않고 미리 곱한 BGRA로 읽습니다.
    pub(crate) fn pixels(&self) -> &[u8] {
        &self.pixels
    }

    // 지금까지 그린 픽셀 가운데 정수 영역만 독립 비트맵으로 복사합니다.
    pub(crate) fn part(&self, area: Rect) -> HostResult<Bitmap> {
        if area.empty() || area.intersect(Rect::image(self.width, self.height)) != area {
            return Err("복사할 캔버스 영역이 올바르지 않습니다.".into());
        }
        let (width, height) = (area.width() as u32, area.height() as u32);
        let mut bytes = zeroes(size(width, height)?)?;
        let rows = self
            .pixels
            .chunks_exact(self.width as usize * 4)
            .skip(area.top as usize);
        let left = area.left as usize * 4;
        for (target, source) in bytes.chunks_exact_mut(width as usize * 4).zip(rows) {
            target.copy_from_slice(&source[left..left + target.len()]);
        }
        Bitmap::new(width, height, bytes)
    }

    // 모든 C 캔버스 참조를 놓은 뒤 픽셀만 새 문서 비트맵으로 이동합니다.
    pub(crate) fn into_bitmap(mut self) -> HostResult<Bitmap> {
        self.surface.take();
        Bitmap::new(self.width, self.height, std::mem::take(&mut self.pixels))
    }

    // 배경 전체를 전달받은 ARGB 색으로 설정합니다.
    pub(crate) fn clear(&mut self, argb: u32) {
        unsafe {
            (self.graphics.sk.sk_canvas_clear)(self.canvas, argb);
        }
    }

    // 한 도형의 이동·중심회전·크기 조절을 다른 도형과 격리합니다.
    pub(crate) fn transform<T>(
        &mut self,
        offset: Point,
        center: Point,
        rotation: f32,
        scale: Point,
        action: impl FnOnce(&mut Self) -> T,
    ) -> T {
        let count = unsafe { (self.graphics.sk.sk_canvas_save)(self.canvas) };
        unsafe {
            let s = &self.graphics.sk;
            (s.sk_canvas_translate)(self.canvas, offset.x + center.x, offset.y + center.y);
            (s.sk_canvas_rotate_degrees)(self.canvas, rotation);
            (s.sk_canvas_scale)(self.canvas, scale.x, scale.y);
            (s.sk_canvas_translate)(self.canvas, -center.x, -center.y);
        }
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, count);
        }
        result
    }

    // 현재 호출 중에만 주어진 이미지 영역으로 렌더링을 제한합니다.
    pub(crate) fn clip<T>(&mut self, rect: Rect, action: impl FnOnce(&mut Self) -> T) -> T {
        let count = unsafe { (self.graphics.sk.sk_canvas_save)(self.canvas) };
        unsafe {
            (self.graphics.sk.sk_canvas_clip_rect_with_operation)(self.canvas, &rect, 1, false);
        }
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, count);
        }
        result
    }

    // 기존 둥근 모서리의 Skia 알파 마스크 안에만 후속 이미지를 그립니다.
    pub(crate) fn clip_rounded<T>(
        &mut self,
        rect: Rect,
        radius: f32,
        action: impl FnOnce(&mut Self) -> T,
    ) -> HostResult<T> {
        let s = &self.graphics.sk;
        let outline = Handle::new(
            unsafe { (s.sk_rrect_new)() },
            s.sk_rrect_delete,
            "둥근 모서리 마스크",
        )?;
        let count = unsafe { (s.sk_canvas_save)(self.canvas) };
        unsafe {
            (s.sk_rrect_set_rect_xy)(outline.ptr, &rect, radius, radius);
            (s.sk_canvas_clip_rrect_with_operation)(self.canvas, outline.ptr, 1, true);
        }
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, count);
        }
        Ok(result)
    }

    // 올가미의 홀짝 경로 안쪽에만 실제 픽셀을 합성합니다.
    pub(crate) fn clip_polygon<T>(
        &mut self,
        points: &[Point],
        action: impl FnOnce(&mut Self) -> T,
    ) -> HostResult<T> {
        let path = self.path(points, true)?;
        let count = unsafe { (self.graphics.sk.sk_canvas_save)(self.canvas) };
        unsafe {
            (self.graphics.sk.sk_canvas_clip_path_with_operation)(self.canvas, path.ptr, 1, false);
        }
        let result = action(self);
        unsafe {
            (self.graphics.sk.sk_canvas_restore_to_count)(self.canvas, count);
        }
        Ok(result)
    }

    // 선 또는 내부 채움에 공통으로 사용하는 Skia 페인트를 준비합니다.
    fn paint(&self, color: u32, width: f32, blend: i32) -> HostResult<Handle> {
        let s = &self.graphics.sk;
        let paint = Handle::new(
            unsafe { (s.sk_paint_new)() },
            s.sk_paint_delete,
            "Skia 페인트",
        )?;
        unsafe {
            (s.sk_paint_set_antialias)(paint.ptr, true);
            (s.sk_paint_set_color)(paint.ptr, color);
            (s.sk_paint_set_stroke_width)(paint.ptr, width);
            (s.sk_paint_set_style)(paint.ptr, i32::from(width > 0.));
            (s.sk_paint_set_stroke_cap)(paint.ptr, 1);
            (s.sk_paint_set_stroke_join)(paint.ptr, 1);
            (s.sk_paint_set_blendmode)(paint.ptr, blend);
        }
        Ok(paint)
    }

    // 선택 영역을 투명하게 지우되 뒤에 있는 이미지 값은 바꾸지 않습니다.
    pub(crate) fn erase_polygon(&mut self, points: &[Point]) -> HostResult<()> {
        let path = self.path(points, true)?;
        let paint = self.paint(0, 0., 0)?;
        unsafe {
            (self.graphics.sk.sk_paint_set_antialias)(paint.ptr, false);
            (self.graphics.sk.sk_canvas_draw_path)(self.canvas, path.ptr, paint.ptr);
        }
        Ok(())
    }

    // 채움과 외곽선을 각각 정해진 순서로 같은 도형에 적용합니다.
    fn styled(&mut self, style: Style, draw: impl Fn(&Skia, Ptr, Ptr)) -> HostResult<()> {
        if let Some(color) = style.fill {
            let paint = self.paint(color, 0., 3)?;
            draw(&self.graphics.sk, self.canvas, paint.ptr);
        }
        if style.width > 0. {
            let paint = self.paint(style.stroke, style.width, 3)?;
            draw(&self.graphics.sk, self.canvas, paint.ptr);
        }
        Ok(())
    }

    // 일반 사각형과 둥근 모서리 사각형을 같은 Skia 안티앨리어싱으로 그립니다.
    pub(crate) fn rectangle(&mut self, rect: Rect, radius: f32, style: Style) -> HostResult<()> {
        self.styled(style, |s, canvas, paint| unsafe {
            if radius > 0. {
                (s.sk_canvas_draw_round_rect)(canvas, &rect, radius, radius, paint);
            } else {
                (s.sk_canvas_draw_rect)(canvas, &rect, paint);
            }
        })
    }

    // 지정한 사각형에 타원을 그립니다.
    pub(crate) fn ellipse(&mut self, rect: Rect, style: Style) -> HostResult<()> {
        self.styled(style, |s, canvas, paint| unsafe {
            (s.sk_canvas_draw_oval)(canvas, &rect, paint);
        })
    }

    // 두 표본을 잇는 선을 실제 원본 굵기로 그립니다.
    pub(crate) fn line(&mut self, from: Point, to: Point, style: Style) -> HostResult<()> {
        let paint = self.paint(style.stroke, style.width.max(0.1), 3)?;
        unsafe {
            (self.graphics.sk.sk_canvas_draw_line)(
                self.canvas,
                from.x,
                from.y,
                to.x,
                to.y,
                paint.ptr,
            );
        }
        Ok(())
    }

    // 몸통과 한쪽 또는 양쪽 화살촉을 한 면으로 채워 화살촉 꼭짓점이 항상 가장 바깥에 오게 합니다.
    pub(crate) fn arrow(
        &mut self,
        from: Point,
        to: Point,
        style: Style,
        both: bool,
    ) -> HostResult<()> {
        let distance = from.distance(to);
        if distance < 0.01 {
            return Ok(());
        }
        let dx = (to.x - from.x) / distance;
        let dy = (to.y - from.y) / distance;
        // 시작점에서 끝점 쪽으로 간 거리와 옆으로 벗어난 거리를 원본 좌표로 바꿉니다.
        let at = |along: f32, side: f32| {
            Point::new(
                from.x + dx * along - dy * side,
                from.y + dy * along + dx * side,
            )
        };
        // 양쪽 화살촉은 짧은 화살표에서도 서로 겹치지 않게 길이를 더 줄입니다.
        let limit = distance * if both { 0.4 } else { 0.75 };
        let length = (style.width * 4.).min(limit).max(1.);
        let spread = length * 0.46;
        let base = distance - length;
        let path = self.path(
            &[at(distance, 0.), at(base, spread), at(base, -spread)],
            true,
        )?;
        if both {
            let head = [at(0., 0.), at(length, -spread), at(length, spread)];
            self.trace(&path, &head, true);
        }
        // 몸통은 화살촉 안쪽에서 끝내고 짧은 화살표에서도 화살촉보다 좁게 둡니다.
        let half = (style.width.max(0.1) * 0.5).min(spread * 0.5);
        let start = if both { length * 0.75 } else { 0. };
        let end = distance - length * 0.75;
        let s = &self.graphics.sk;
        if start < end {
            let shaft = [
                at(start, -half),
                at(end, -half),
                at(end, half),
                at(start, half),
            ];
            self.trace(&path, &shaft, both);
            if !both {
                // 화살촉이 없는 꼬리는 선처럼 반원으로 마무리합니다.
                let bend = half * 0.5523;
                for [a, b, c] in [
                    [at(-bend, half), at(-half, bend), at(-half, 0.)],
                    [at(-half, -bend), at(-bend, -half), at(0., -half)],
                ] {
                    unsafe { (s.sk_path_cubic_to)(path.ptr, a.x, a.y, b.x, b.y, c.x, c.y) };
                }
            }
        }
        let paint = self.paint(style.stroke, 0., 3)?;
        unsafe {
            // 방향이 같은 윤곽들의 겹친 자리를 비우거나 두 번 칠하지 않습니다.
            (s.sk_path_set_filltype)(path.ptr, 0);
            (s.sk_canvas_draw_path)(self.canvas, path.ptr, paint.ptr);
        }
        Ok(())
    }

    // 순서를 잃지 않은 펜 표본 또는 닫힌 다각형을 네이티브 경로로 그립니다.
    pub(crate) fn polyline(
        &mut self,
        points: &[Point],
        closed: bool,
        style: Style,
    ) -> HostResult<()> {
        if points.len() < 2 {
            return Ok(());
        }
        let path = self.path(points, closed)?;
        self.styled(style, |s, canvas, paint| unsafe {
            (s.sk_canvas_draw_path)(canvas, path.ptr, paint);
        })
    }

    // Skia 경로는 선택 마스크와 펜 이동의 공통 좌표 표현을 사용합니다.
    fn path(&self, points: &[Point], closed: bool) -> HostResult<Handle> {
        let s = &self.graphics.sk;
        let path = Handle::new(unsafe { (s.sk_path_new)() }, s.sk_path_delete, "Skia 경로")?;
        unsafe { (s.sk_path_set_filltype)(path.ptr, 1) };
        self.trace(&path, points, closed);
        Ok(path)
    }

    // 이미 만든 경로에 점을 차례로 잇는 윤곽 하나를 덧붙입니다.
    fn trace(&self, path: &Handle, points: &[Point], closed: bool) {
        let s = &self.graphics.sk;
        if let Some((start, tail)) = points.split_first() {
            unsafe {
                (s.sk_path_move_to)(path.ptr, start.x, start.y);
                for point in tail {
                    (s.sk_path_line_to)(path.ptr, point.x, point.y);
                }
                if closed {
                    (s.sk_path_close)(path.ptr);
                }
            }
        }
    }

    // 공유 문서 픽셀을 빌려 Skia 이미지로 제공하고 사각형과 투명도만 바꿉니다.
    pub(crate) fn image(
        &mut self,
        bitmap: &Bitmap,
        source: Rect,
        target: Rect,
        opacity: u8,
    ) -> HostResult<()> {
        if target.empty() || source.empty() || opacity == 0 {
            return Ok(());
        }
        let s = &self.graphics.sk;
        let info = ImageInfo::bgra(bitmap.width, bitmap.height);
        let data = self.graphics.borrow_bytes(&bitmap.bytes)?;
        let image = Handle::new(
            unsafe { (s.sk_image_new_raster_data)(&info, data.ptr, bitmap.width as usize * 4) },
            s.sk_image_unref,
            "Skia 원본 이미지",
        )?;
        let paint = self.paint((opacity as u32) << 24 | 0x00ff_ffff, 0., 3)?;
        unsafe {
            (s.sk_canvas_draw_image_rect)(
                self.canvas,
                image.ptr,
                &source,
                &target,
                &Sampling::linear(),
                paint.ptr,
            );
        }
        Ok(())
    }
}

impl Drop for Surface {
    // Vec 픽셀을 반환하기에 앞서 해당 버퍼가 연결된 Skia 캔버스를 해제합니다.
    fn drop(&mut self) {
        self.surface.take();
    }
}

// 기존 한 변·전체 픽셀 한도와 Rust 버퍼 크기를 같이 검증합니다.
pub(crate) fn size(width: u32, height: u32) -> HostResult<usize> {
    if width == 0
        || height == 0
        || width > 32768
        || height > 32768
        || u64::from(width) * u64::from(height) > 64_000_000
    {
        return Err("이미지는 한 변 32768px, 전체 6400만 픽셀 이하여야 합니다.".into());
    }
    Ok(width as usize * height as usize * 4)
}

// 도중 할당 실패를 복구할 수 있는 이미지 버퍼로 바꿉니다.
pub(crate) fn zeroes(length: usize) -> HostResult<Vec<u8>> {
    let mut bytes = Vec::new();
    bytes
        .try_reserve_exact(length)
        .map_err(|_| "이미지 픽셀 메모리가 부족합니다.")?;
    bytes.resize(length, 0);
    Ok(bytes)
}

// EXIF의 8개 방향을 보존하며 도중 취소는 부분 픽셀을 폐기합니다.
fn orient(
    pixels: Vec<u8>,
    width: u32,
    height: u32,
    origin: i32,
    cancel: &Cancellation,
) -> HostResult<Bitmap> {
    if !(1..=8).contains(&origin) {
        return Err("이미지 EXIF 방향이 올바르지 않습니다.".into());
    }
    let (ow, oh) = if origin > 4 {
        (height, width)
    } else {
        (width, height)
    };
    let mut output = zeroes(size(ow, oh)?)?;
    for y in 0..height {
        cancel.check()?;
        for x in 0..width {
            let (tx, ty) = match origin {
                2 => (width - 1 - x, y),
                3 => (width - 1 - x, height - 1 - y),
                4 => (x, height - 1 - y),
                5 => (y, x),
                6 => (height - 1 - y, x),
                7 => (height - 1 - y, width - 1 - x),
                8 => (y, width - 1 - x),
                _ => (x, y),
            };
            let input = (y as usize * width as usize + x as usize) * 4;
            let target = (ty as usize * ow as usize + tx as usize) * 4;
            output[target..target + 4].copy_from_slice(&pixels[input..input + 4]);
        }
    }
    Bitmap::new(ow, oh, output)
}
