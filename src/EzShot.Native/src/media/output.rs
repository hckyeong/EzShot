use super::color::ColorTransform;
use super::{FramePixels, MediaInfo, NativeFrame};
use crate::{INVALID, buffer_length};
use std::sync::atomic::AtomicBool;
use std::sync::{Arc, Mutex};
use windows::Win32::Media::MediaFoundation::*;

#[derive(Clone)]
pub(super) struct VideoOutput {
    info: MediaInfo,
    stride: i32,
    storage_height: usize,
    crop_x: usize,
    crop_y: usize,
    color: ColorTransform,
    pixels: Arc<Mutex<Vec<u8>>>,
}
impl VideoOutput {
    // 원본별 색 변환과 한 장의 재사용 픽셀 버퍼를 준비합니다.
    pub(super) fn new(info: MediaInfo, matrix: u32, full: bool) -> Result<Self, i32> {
        Ok(Self {
            info,
            stride: 0,
            storage_height: 0,
            crop_x: 0,
            crop_y: 0,
            color: ColorTransform::new(matrix, full)?,
            pixels: Arc::new(Mutex::new(Vec::new())),
        })
    }
    // 디코더 패딩과 표시 영역을 구분해 원본 바깥의 행·열을 제외합니다.
    pub(super) fn configure(&mut self, format: &IMFMediaType) -> Result<(), i32> {
        unsafe {
            let size = format.GetUINT64(&MF_MT_FRAME_SIZE).map_err(code)?;
            let width = (size >> 32) as u32;
            let height = size as u32;
            if format.GetGUID(&MF_MT_SUBTYPE).map_err(code)? != MFVideoFormat_NV12 {
                return Err(INVALID);
            }
            let mut aperture = None;
            for key in [&MF_MT_MINIMUM_DISPLAY_APERTURE, &MF_MT_GEOMETRIC_APERTURE] {
                let mut bytes = [0u8; size_of::<MFVideoArea>()];
                let mut length = 0;
                match format.GetBlob(key, &mut bytes, Some(&mut length)) {
                    Ok(()) if length as usize == bytes.len() => {
                        aperture = Some(std::ptr::read_unaligned(
                            bytes.as_ptr().cast::<MFVideoArea>(),
                        ));
                        break;
                    }
                    Err(error) if error.code() == MF_E_ATTRIBUTENOTFOUND => (),
                    _ => return Err(INVALID),
                }
            }
            let (x, y) = if let Some(area) = aperture {
                if area.OffsetX.fract != 0
                    || area.OffsetY.fract != 0
                    || area.OffsetX.value < 0
                    || area.OffsetY.value < 0
                    || area.Area.cx != self.info.width as i32
                    || area.Area.cy != self.info.height as i32
                {
                    return Err(INVALID);
                }
                (area.OffsetX.value as usize, area.OffsetY.value as usize)
            } else {
                if width != self.info.width || height != self.info.height {
                    return Err(INVALID);
                }
                (0, 0)
            };
            if x + self.info.width as usize > width as usize
                || y + self.info.height as usize > height as usize
            {
                return Err(INVALID);
            }
            self.stride = format.GetUINT32(&MF_MT_DEFAULT_STRIDE).unwrap_or(width) as i32;
            buffer_length(
                width as usize,
                height as usize,
                self.stride.unsigned_abs() as usize,
                1,
            )?;
            self.storage_height = height as usize;
            self.crop_x = x;
            self.crop_y = y;
            Ok(())
        }
    }
    // 디코딩된 버퍼와 그 시점의 출력 형식을 보관하고 RGB 변환은 선택 후로 미룹니다.
    pub(super) fn retain(
        &self,
        buffer: IMFMediaBuffer,
        timestamp: i64,
        duration: i64,
    ) -> DecodedFrame {
        DecodedFrame {
            storage: Storage::Nv12(buffer, self.clone()),
            timestamp,
            duration,
        }
    }
    // 잠근 원본 YUV 버퍼를 Rust에서 색 변환한 뒤 반드시 잠금을 풉니다.
    pub(super) fn copy_frame(
        &self,
        buffer: &IMFMediaBuffer,
        timestamp: i64,
        duration: i64,
        cancelled: &AtomicBool,
    ) -> Result<NativeFrame, i32> {
        let length = buffer_length(
            self.info.width as usize,
            self.info.height as usize,
            self.info.width as usize * 4,
            4,
        )?;
        let mut pixels = FramePixels::acquire(&self.pixels, length)?;
        let mut pointer = std::ptr::null_mut();
        let mut current = 0;
        unsafe {
            buffer
                .Lock(&mut pointer, None, Some(&mut current))
                .map_err(code)?;
        }
        let locked = LockedBuffer(buffer);
        if pointer.is_null() || self.stride <= 0 || current as usize > 512 * 1024 * 1024 {
            return Err(INVALID);
        }
        let input = unsafe { std::slice::from_raw_parts(pointer, current as usize) };
        self.color.convert(
            input,
            &mut pixels,
            self.info.width as usize,
            self.info.height as usize,
            self.stride as usize,
            self.storage_height,
            self.crop_x,
            self.crop_y,
            cancelled,
        )?;
        drop(locked);
        Ok(NativeFrame {
            alpha: false,
            pixels,
            timestamp,
            duration,
        })
    }
}

struct LockedBuffer<'a>(&'a IMFMediaBuffer);
impl Drop for LockedBuffer<'_> {
    // 오류·취소 경로에서도 원본 픽셀 버퍼 잠금을 해제합니다.
    fn drop(&mut self) {
        unsafe {
            let _ = self.0.Unlock();
        }
    }
}

// Windows 오류를 변경하지 않고 호출 경계까지 전달합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}

// 선택 전 원본을 디코더 작업 스레드 안에서만 보관하며 평면을 강제로 NV12로 줄이지 않습니다.
pub(super) struct DecodedFrame {
    storage: Storage,
    pub(super) timestamp: i64,
    pub(super) duration: i64,
}
enum Storage {
    Nv12(IMFMediaBuffer, VideoOutput),
    Planar(crate::codec::ffv1::Frame, super::planar::PlanarOutput),
}
#[derive(Clone, Copy, PartialEq, Eq)]
pub(super) struct FrameLayout {
    pub width: u32,
    pub height: u32,
    pub alpha: bool,
    pub nv12: Option<crate::raster::nv12::Nv12Source>,
    pub planar: Option<crate::raster::planar::PlanarSource>,
}
impl DecodedFrame {
    // Rust 디코더가 소유한 원본 평면과 재사용 출력 버퍼의 수명을 프레임에 연결합니다.
    pub fn from_planar(
        frame: crate::codec::ffv1::Frame,
        output: super::planar::PlanarOutput,
        timestamp: i64,
        duration: i64,
    ) -> Self {
        Self {
            storage: Storage::Planar(frame, output),
            timestamp,
            duration,
        }
    }
    // 선택된 시점의 디코더 저장 형식과 색상 행렬을 변환 계획에 전달합니다.
    pub(super) fn layout(&self) -> Result<FrameLayout, i32> {
        match &self.storage {
            Storage::Nv12(_, output) => Ok(FrameLayout {
                width: output.info.width,
                height: output.info.height,
                alpha: false,
                planar: None,
                nv12: Some(crate::raster::nv12::Nv12Source {
                    width: output.info.width,
                    height: output.info.height,
                    stride: usize::try_from(output.stride).map_err(|_| INVALID)?,
                    storage_height: output.storage_height,
                    x: output.crop_x,
                    y: output.crop_y,
                    color: output.color,
                }),
            }),
            Storage::Planar(frame, output) => {
                let plane = frame.planes.first().ok_or(INVALID)?;
                Ok(FrameLayout {
                    width: plane.width as u32,
                    height: plane.height as u32,
                    alpha: frame.alpha,
                    nv12: None,
                    planar: output.layout(frame)?,
                })
            }
        }
    }
    // Rust 원본 평면을 복사 없이 빌려 직접 축소 계획에 전달합니다.
    pub(super) fn render_planar(
        &self,
        plan: &mut crate::raster::planar::PlanarPlan,
        pixels: &mut [u8],
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        let Storage::Planar(frame, _) = &self.storage else {
            return Err(INVALID);
        };
        plan.render(frame, pixels, cancel)
    }
    // 선택한 원본 버퍼의 잠금 안에서 직접 축소하고 모든 반환 경로에서 잠금을 해제합니다.
    pub(super) fn render_yuv(
        &self,
        plan: &mut crate::raster::nv12::Nv12Plan,
        pixels: &mut [u8],
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        let Storage::Nv12(buffer, _) = &self.storage else {
            return Err(INVALID);
        };
        let mut pointer = std::ptr::null_mut();
        let mut current = 0;
        unsafe {
            buffer
                .Lock(&mut pointer, None, Some(&mut current))
                .map_err(code)?;
        }
        let _locked = LockedBuffer(buffer);
        if pointer.is_null() || current as usize > 512 * 1024 * 1024 {
            return Err(INVALID);
        }
        let source = unsafe { std::slice::from_raw_parts(pointer, current as usize) };
        plan.render(source, pixels, cancel)
    }
    // 실제 표시 대상으로 선택된 프레임만 BGRA로 변환합니다.
    pub(super) fn render(&self, cancelled: &AtomicBool) -> Result<NativeFrame, i32> {
        match &self.storage {
            Storage::Nv12(buffer, output) => {
                output.copy_frame(buffer, self.timestamp, self.duration, cancelled)
            }
            Storage::Planar(frame, output) => {
                output.render(frame, self.timestamp, self.duration, cancelled)
            }
        }
    }
}
