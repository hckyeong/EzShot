use crate::protocol::HostResult;
use std::{
    ffi::{c_char, c_void},
    io,
    os::windows::ffi::OsStrExt,
    path::Path,
};

pub(super) type Ptr = *mut c_void;
type Release = Option<unsafe extern "C" fn(Ptr, Ptr)>;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn LoadLibraryExW(path: *const u16, file: usize, flags: u32) -> usize;
    fn GetProcAddress(module: usize, symbol: *const c_char) -> Option<unsafe extern "system" fn()>;
    fn FreeLibrary(module: usize) -> i32;
}

struct Module(usize);

impl Module {
    // 배포 폴더의 절대 DLL 경로만 사용하고 운영체제 검색 범위를 제한합니다.
    fn load(path: &Path) -> HostResult<Self> {
        let utf16: Vec<_> = path.as_os_str().encode_wide().collect();
        if !path.is_absolute() || utf16.contains(&0) {
            return Err("렌더러 라이브러리 경로가 올바르지 않습니다.".into());
        }
        let name: Vec<_> = utf16.into_iter().chain(Some(0)).collect();
        let module = unsafe { LoadLibraryExW(name.as_ptr(), 0, 0x100 | 0x800) };
        if module == 0 {
            return Err(format!(
                "렌더러 라이브러리를 열 수 없습니다. {}: {}",
                path.display(),
                io::Error::last_os_error()
            ));
        }
        Ok(Self(module))
    }

    // 현재 배포 버전의 C ABI로 확인된 내보내기만 함수 포인터로 연결합니다.
    unsafe fn symbol<T: Copy>(&self, name: &'static str) -> HostResult<T> {
        let bytes = name.as_ptr().cast::<c_char>();
        let address = unsafe { GetProcAddress(self.0, bytes) }.ok_or_else(|| {
            format!(
                "렌더러 내보내기를 찾을 수 없습니다. {}",
                name.trim_end_matches('\0')
            )
        })?;
        if size_of::<T>() != size_of_val(&address) {
            return Err("렌더러 ABI 주소 크기가 다릅니다.".into());
        }
        Ok(unsafe { std::mem::transmute_copy(&address) })
    }
}

impl Drop for Module {
    // 마지막 렌더링 객체와 API 사용권이 사라질 때 배포 DLL을 반환합니다.
    fn drop(&mut self) {
        unsafe {
            FreeLibrary(self.0);
        }
    }
}

macro_rules! native_api {
    ($name:ident { $( $field:ident : $ty:ty ),+ $(,)? }) => {
        pub(super) struct $name {
            _module: Module,
            $(pub(super) $field: $ty),+
        }
        impl $name {
            // 단일 배포 버전의 C 호출 규약과 내보내기를 모두 확인합니다.
            pub(super) fn load(path: &Path) -> HostResult<Self> {
                let module = Module::load(path)?;
                Ok(Self {
                    $($field: unsafe { module.symbol(concat!(stringify!($field), "\0"))? },)+
                    _module: module,
                })
            }
        }
    };
}

#[derive(Clone, Copy)]
#[repr(C)]
pub(super) struct ImageInfo {
    pub color_space: Ptr,
    pub width: i32,
    pub height: i32,
    pub color_type: i32,
    pub alpha_type: i32,
}

impl ImageInfo {
    // SkiaSharp 3.119.4에서 사용하는 BGRA 미리 곱한 알파 래스터 형식을 만듭니다.
    pub(super) fn bgra(width: u32, height: u32) -> Self {
        Self {
            color_space: std::ptr::null_mut(),
            width: width as i32,
            height: height as i32,
            color_type: 6,
            alpha_type: 2,
        }
    }
}

#[repr(C)]
pub(super) struct Sampling {
    max_aniso: i32,
    use_cubic: u8,
    cubic_b: f32,
    cubic_c: f32,
    filter: i32,
    mipmap: i32,
}
impl Sampling {
    // 공유 스키아 디코더에서 효과별 Catmull-Rom·Mitchell·선형·최근접 보간을 선택합니다.
    pub(super) fn drawing(mode: u8) -> Self {
        match mode {
            1 | 2 => Self {
                max_aniso: 0,
                use_cubic: 1,
                cubic_b: 1. / 3.,
                cubic_c: 1. / 3.,
                filter: 0,
                mipmap: 0,
            },
            3 => Self::linear(),
            4 => Self {
                filter: 0,
                ..Self::linear()
            },
            _ => Self {
                max_aniso: 0,
                use_cubic: 1,
                cubic_b: 0.,
                cubic_c: 0.5,
                filter: 0,
                mipmap: 0,
            },
        }
    }

    // 미리보기와 일반 이미지 스케일에서 Skia 이중선형 보간을 사용합니다.
    pub(super) fn linear() -> Self {
        Self {
            max_aniso: 0,
            use_cubic: 0,
            cubic_b: 0.,
            cubic_c: 0.,
            filter: 1,
            mipmap: 0,
        }
    }
}

#[repr(C)]
pub(super) struct PngOptions {
    pub filters: i32,
    pub level: i32,
    pub comments: Ptr,
    pub icc: Ptr,
    pub description: Ptr,
}

#[repr(C)]
pub(super) struct JpegOptions {
    pub quality: i32,
    pub downsample: i32,
    pub alpha: i32,
    pub xmp: Ptr,
    pub icc: Ptr,
    pub description: Ptr,
}

#[repr(C)]
pub(super) struct WebpOptions {
    pub compression: i32,
    pub quality: f32,
    pub icc: Ptr,
    pub description: Ptr,
}

#[repr(C)]
#[derive(Default)]
pub(super) struct FontMetrics {
    pub flags: u32,
    pub top: f32,
    pub ascent: f32,
    pub descent: f32,
    pub bottom: f32,
    pub leading: f32,
    pub remaining: [f32; 10],
}

#[repr(C)]
#[derive(Default)]
pub(super) struct RunBuffer {
    pub glyphs: *mut u16,
    pub positions: *mut super::Point,
    pub text: Ptr,
    pub clusters: Ptr,
}

#[repr(C)]
pub(super) struct GlyphInfo {
    pub codepoint: u32,
    pub mask: u32,
    pub cluster: u32,
    pub vars: [u32; 2],
}
#[repr(C)]
pub(super) struct GlyphPosition {
    pub x_advance: i32,
    pub y_advance: i32,
    pub x_offset: i32,
    pub y_offset: i32,
    pub var: u32,
}

native_api!(Skia {
    sk_surface_new_raster_direct: unsafe extern "C" fn(*const ImageInfo, Ptr, usize, Release, Ptr, Ptr) -> Ptr,
    sk_surface_get_canvas: unsafe extern "C" fn(Ptr) -> Ptr,
    sk_surface_unref: unsafe extern "C" fn(Ptr),
    sk_canvas_save: unsafe extern "C" fn(Ptr) -> i32,
    sk_canvas_restore_to_count: unsafe extern "C" fn(Ptr, i32),
    sk_canvas_skew: unsafe extern "C" fn(Ptr, f32, f32),
    sk_canvas_translate: unsafe extern "C" fn(Ptr, f32, f32),
    sk_canvas_scale: unsafe extern "C" fn(Ptr, f32, f32),
    sk_canvas_rotate_degrees: unsafe extern "C" fn(Ptr, f32),
    sk_canvas_clear: unsafe extern "C" fn(Ptr, u32),
    sk_canvas_clip_rect_with_operation: unsafe extern "C" fn(Ptr, *const super::Rect, i32, bool),
    sk_canvas_clip_path_with_operation: unsafe extern "C" fn(Ptr, Ptr, i32, bool),
    sk_canvas_clip_rrect_with_operation: unsafe extern "C" fn(Ptr, Ptr, i32, bool),
    sk_rrect_new: unsafe extern "C" fn() -> Ptr,
    sk_rrect_set_rect_xy: unsafe extern "C" fn(Ptr, *const super::Rect, f32, f32),
    sk_rrect_delete: unsafe extern "C" fn(Ptr),
    sk_canvas_draw_line: unsafe extern "C" fn(Ptr, f32, f32, f32, f32, Ptr),
    sk_canvas_draw_path: unsafe extern "C" fn(Ptr, Ptr, Ptr),
    sk_canvas_draw_oval: unsafe extern "C" fn(Ptr, *const super::Rect, Ptr),
    sk_canvas_draw_rect: unsafe extern "C" fn(Ptr, *const super::Rect, Ptr),
    sk_canvas_draw_round_rect: unsafe extern "C" fn(Ptr, *const super::Rect, f32, f32, Ptr),
    sk_canvas_draw_image_rect: unsafe extern "C" fn(Ptr, Ptr, *const super::Rect, *const super::Rect, *const Sampling, Ptr),
    sk_canvas_draw_text_blob: unsafe extern "C" fn(Ptr, Ptr, f32, f32, Ptr),
    sk_codec_new_from_data: unsafe extern "C" fn(Ptr) -> Ptr,
    sk_codec_destroy: unsafe extern "C" fn(Ptr),
    sk_codec_get_info: unsafe extern "C" fn(Ptr, *mut ImageInfo),
    sk_codec_get_origin: unsafe extern "C" fn(Ptr) -> i32,
    sk_codec_get_frame_count: unsafe extern "C" fn(Ptr) -> i32,
    sk_codec_get_pixels: unsafe extern "C" fn(Ptr, *const ImageInfo, Ptr, usize, Ptr) -> i32,
    sk_colorspace_new_srgb: unsafe extern "C" fn() -> Ptr,
    sk_colorspace_unref: unsafe extern "C" fn(Ptr),
    sk_data_new_with_proc: unsafe extern "C" fn(Ptr, usize, Release, Ptr) -> Ptr,
    sk_data_get_data: unsafe extern "C" fn(Ptr) -> *const u8,
    sk_data_get_size: unsafe extern "C" fn(Ptr) -> usize,
    sk_data_unref: unsafe extern "C" fn(Ptr),
    sk_image_new_raster_data: unsafe extern "C" fn(*const ImageInfo, Ptr, usize) -> Ptr,
    sk_image_unref: unsafe extern "C" fn(Ptr),
    sk_colorfilter_new_color_matrix: unsafe extern "C" fn(*const f32) -> Ptr,
    sk_colorfilter_new_compose: unsafe extern "C" fn(Ptr,Ptr)->Ptr,
    sk_colorfilter_new_mode: unsafe extern "C" fn(u32,i32)->Ptr,
    sk_colorfilter_new_table_argb: unsafe extern "C" fn(*const u8,*const u8,*const u8,*const u8)->Ptr,
    sk_colorfilter_unref: unsafe extern "C" fn(Ptr),
    sk_imagefilter_new_matrix_convolution: unsafe extern "C" fn(*const i32, *const f32, f32, f32, *const i32, i32, bool, Ptr, *const super::Rect) -> Ptr,
    sk_imagefilter_new_dilate: unsafe extern "C" fn(f32, f32, Ptr, *const super::Rect) -> Ptr,
    sk_imagefilter_new_blur: unsafe extern "C" fn(f32,f32,i32,Ptr,*const super::Rect)->Ptr,
    sk_imagefilter_unref: unsafe extern "C" fn(Ptr),
    sk_paint_set_colorfilter: unsafe extern "C" fn(Ptr,Ptr),
    sk_paint_set_imagefilter: unsafe extern "C" fn(Ptr,Ptr),
    sk_shader_new_radial_gradient: unsafe extern "C" fn(*const super::Point,f32,*const u32,*const f32,i32,i32,*const f32)->Ptr,
    sk_shader_new_linear_gradient: unsafe extern "C" fn(*const super::Point, *const u32, *const f32, i32, i32, *const f32) -> Ptr,
    sk_image_make_shader: unsafe extern "C" fn(Ptr, i32, i32, *const Sampling, *const f32) -> Ptr,
    sk_maskfilter_new_blur: unsafe extern "C" fn(i32, f32) -> Ptr,
    sk_maskfilter_unref: unsafe extern "C" fn(Ptr),
    sk_paint_set_maskfilter: unsafe extern "C" fn(Ptr, Ptr),
    sk_path_effect_create_dash: unsafe extern "C" fn(*const f32, i32, f32) -> Ptr,
    sk_path_effect_unref: unsafe extern "C" fn(Ptr),
    sk_paint_set_path_effect: unsafe extern "C" fn(Ptr, Ptr),
    sk_shader_unref: unsafe extern "C" fn(Ptr),
    sk_paint_set_shader: unsafe extern "C" fn(Ptr,Ptr),
    sk_paint_new: unsafe extern "C" fn() -> Ptr,
    sk_paint_delete: unsafe extern "C" fn(Ptr),
    sk_paint_set_antialias: unsafe extern "C" fn(Ptr, bool),
    sk_paint_set_color: unsafe extern "C" fn(Ptr, u32),
    sk_paint_set_stroke_width: unsafe extern "C" fn(Ptr, f32),
    sk_paint_set_style: unsafe extern "C" fn(Ptr, i32),
    sk_paint_set_stroke_cap: unsafe extern "C" fn(Ptr, i32),
    sk_paint_set_stroke_join: unsafe extern "C" fn(Ptr, i32),
    sk_paint_set_blendmode: unsafe extern "C" fn(Ptr, i32),
    sk_path_new: unsafe extern "C" fn() -> Ptr,
    sk_path_delete: unsafe extern "C" fn(Ptr),
    sk_path_get_bounds: unsafe extern "C" fn(Ptr, *mut super::Rect),
    sk_path_transform: unsafe extern "C" fn(Ptr, *const f32),
    sk_path_set_filltype: unsafe extern "C" fn(Ptr, i32),
    sk_path_move_to: unsafe extern "C" fn(Ptr, f32, f32),
    sk_path_quad_to: unsafe extern "C" fn(Ptr, f32, f32, f32, f32),
    sk_path_line_to: unsafe extern "C" fn(Ptr, f32, f32),
    sk_path_cubic_to: unsafe extern "C" fn(Ptr, f32, f32, f32, f32, f32, f32),
    sk_path_close: unsafe extern "C" fn(Ptr),
    sk_pixmap_new_with_params: unsafe extern "C" fn(*const ImageInfo, *const c_void, usize) -> Ptr,
    sk_pixmap_destructor: unsafe extern "C" fn(Ptr),
    sk_dynamicmemorywstream_new: unsafe extern "C" fn() -> Ptr,
    sk_dynamicmemorywstream_destroy: unsafe extern "C" fn(Ptr),
    sk_dynamicmemorywstream_detach_as_data: unsafe extern "C" fn(Ptr) -> Ptr,
    sk_jpegencoder_encode: unsafe extern "C" fn(Ptr, Ptr, *const JpegOptions) -> bool,
    sk_pngencoder_encode: unsafe extern "C" fn(Ptr, Ptr, *const PngOptions) -> bool,
    sk_webpencoder_encode: unsafe extern "C" fn(Ptr, Ptr, *const WebpOptions) -> bool,
    sk_fontmgr_ref_default: unsafe extern "C" fn() -> Ptr,
    sk_fontmgr_unref: unsafe extern "C" fn(Ptr),
    sk_fontmgr_count_families: unsafe extern "C" fn(Ptr) -> i32,
    sk_fontmgr_get_family_name: unsafe extern "C" fn(Ptr, i32, Ptr),
    sk_fontmgr_match_family_style: unsafe extern "C" fn(Ptr, *const c_char, Ptr) -> Ptr,
    sk_fontmgr_match_family_style_character: unsafe extern "C" fn(Ptr, *const c_char, Ptr, *const *const c_char, i32, i32) -> Ptr,
    sk_fontstyle_new: unsafe extern "C" fn(i32, i32, i32) -> Ptr,
    sk_fontstyle_delete: unsafe extern "C" fn(Ptr),
    sk_typeface_open_stream: unsafe extern "C" fn(Ptr, *mut i32) -> Ptr,
    sk_typeface_get_family_name: unsafe extern "C" fn(Ptr) -> Ptr,
    sk_string_new_empty: unsafe extern "C" fn() -> Ptr,
    sk_string_destructor: unsafe extern "C" fn(Ptr),
    sk_string_get_c_str: unsafe extern "C" fn(Ptr) -> *const c_char,
    sk_typeface_unref: unsafe extern "C" fn(Ptr),
    sk_font_new_with_values: unsafe extern "C" fn(Ptr, f32, f32, f32) -> Ptr,
    sk_font_delete: unsafe extern "C" fn(Ptr),
    sk_font_get_metrics: unsafe extern "C" fn(Ptr, *mut FontMetrics) -> f32,
    sk_font_get_path: unsafe extern "C" fn(Ptr, u16, Ptr) -> bool,
    sk_font_unichar_to_glyph: unsafe extern "C" fn(Ptr, i32) -> u16,
    sk_font_set_edging: unsafe extern "C" fn(Ptr, i32),
    sk_stream_destroy: unsafe extern "C" fn(Ptr),
    sk_stream_get_length: unsafe extern "C" fn(Ptr) -> usize,
    sk_stream_read: unsafe extern "C" fn(Ptr, Ptr, usize) -> usize,
    sk_textblob_builder_new: unsafe extern "C" fn() -> Ptr,
    sk_textblob_builder_delete: unsafe extern "C" fn(Ptr),
    sk_textblob_builder_alloc_run_pos: unsafe extern "C" fn(Ptr, Ptr, i32, *const super::Rect, *mut RunBuffer),
    sk_textblob_builder_make: unsafe extern "C" fn(Ptr) -> Ptr,
    sk_textblob_unref: unsafe extern "C" fn(Ptr),
});

native_api!(HarfBuzz {
    hb_blob_create: unsafe extern "C" fn(*const c_void, u32, i32, Ptr, Option<unsafe extern "C" fn(Ptr)>) -> Ptr,
    hb_blob_destroy: unsafe extern "C" fn(Ptr),
    hb_face_create: unsafe extern "C" fn(Ptr, u32) -> Ptr,
    hb_face_destroy: unsafe extern "C" fn(Ptr),
    hb_font_create: unsafe extern "C" fn(Ptr) -> Ptr,
    hb_font_destroy: unsafe extern "C" fn(Ptr),
    hb_font_set_scale: unsafe extern "C" fn(Ptr, i32, i32),
    hb_ot_font_set_funcs: unsafe extern "C" fn(Ptr),
    hb_buffer_create: unsafe extern "C" fn() -> Ptr,
    hb_buffer_destroy: unsafe extern "C" fn(Ptr),
    hb_buffer_add_utf8: unsafe extern "C" fn(Ptr, *const c_char, i32, u32, i32),
    hb_buffer_guess_segment_properties: unsafe extern "C" fn(Ptr),
    hb_buffer_get_glyph_infos: unsafe extern "C" fn(Ptr, *mut u32) -> *const GlyphInfo,
    hb_buffer_get_glyph_positions: unsafe extern "C" fn(Ptr, *mut u32) -> *const GlyphPosition,
    hb_shape: unsafe extern "C" fn(Ptr, Ptr, Ptr, u32),
});

pub(super) struct Handle {
    pub ptr: Ptr,
    drop_fn: unsafe extern "C" fn(Ptr),
}

impl Handle {
    // 하나의 C 핸들을 한 소유자에 묶고 실패한 할당은 오류로 돌려줍니다.
    pub(super) fn new(
        ptr: Ptr,
        drop_fn: unsafe extern "C" fn(Ptr),
        kind: &str,
    ) -> HostResult<Self> {
        if ptr.is_null() {
            return Err(format!("{kind}을(를) 준비할 수 없습니다."));
        }
        Ok(Self { ptr, drop_fn })
    }
}

impl Drop for Handle {
    // 참조 수명과 삭제 규칙에 맞는 C 해제 함수가 한 번만 실행됩니다.
    fn drop(&mut self) {
        unsafe {
            (self.drop_fn)(self.ptr);
        }
    }
}
