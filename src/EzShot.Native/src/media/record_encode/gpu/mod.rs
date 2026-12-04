mod compose;
mod device;
#[cfg(test)]
mod tests;

use super::screen::Options;
use crate::INVALID;
pub(crate) use device::Device;
use device::{Converter, code};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::{Common::*, *};
use windows::Win32::Media::MediaFoundation::IMFSample;
use windows::core::Interface;

pub(super) struct Capture {
    pub device: Device,
    converter: Converter,
    composer: compose::Composer,
    output: IDXGIOutput1,
    duplicate: Option<IDXGIOutputDuplication>,
    desktop: ID3D11Texture2D,
    view: ID3D11ShaderResourceView,
    pointer: DXGI_OUTDUPL_POINTER_POSITION,
    crop: [i32; 4],
    cursor: bool,
    ready: bool,
}

struct Acquired<'a>(&'a IDXGIOutputDuplication);
impl Drop for Acquired<'_> {
    // 실패하거나 커서 처리가 중단되어도 운영체제 프레임을 즉시 반환합니다.
    fn drop(&mut self) {
        let _ = unsafe { self.0.ReleaseFrame() };
    }
}

impl Capture {
    // 같은 GPU의 화면·합성·NV12 표본 풀을 한 녹화 세션으로 준비합니다.
    pub(super) fn open(options: Options) -> Result<Self, i32> {
        let (device, output, rect) = Device::output(
            options.left,
            options.top,
            options.width,
            options.height,
            options.encoding.kind,
        )?;
        let duplicate = unsafe { output.DuplicateOutput(&device.device).map_err(code)? };
        let desktop = device.texture(
            (rect.right - rect.left) as u32,
            (rect.bottom - rect.top) as u32,
            DXGI_FORMAT_B8G8R8A8_UNORM,
            D3D11_BIND_SHADER_RESOURCE.0 as u32,
            None,
        )?;
        let view = compose::view(&device, &desktop)?;
        let composer =
            compose::Composer::open(&device, options.encoding.width, options.encoding.height)?;
        let converter = Converter::open(&device, options.encoding, &composer.target)?;
        Ok(Self {
            device,
            output,
            duplicate: Some(duplicate),
            desktop,
            view,
            composer,
            converter,
            pointer: Default::default(),
            crop: [
                options.left - rect.left,
                options.top - rect.top,
                options.width as i32,
                options.height as i32,
            ],
            cursor: options.cursor != 0,
            ready: false,
        })
    }

    // 새 화면이 없으면 마지막 GPU 화면을 유지하고 커서 메타데이터만 갱신합니다.
    fn refresh(&mut self) -> Result<(), i32> {
        if self.duplicate.is_none() {
            self.duplicate = match unsafe { self.output.DuplicateOutput(&self.device.device) } {
                Ok(value) => Some(value),
                Err(error)
                    if matches!(
                        error.code(),
                        DXGI_ERROR_ACCESS_LOST
                            | DXGI_ERROR_NOT_CURRENTLY_AVAILABLE
                            | windows::Win32::Foundation::E_ACCESSDENIED
                    ) =>
                {
                    return Ok(());
                }
                Err(error) => return Err(code(error)),
            };
        }
        let duplicate = self.duplicate.as_ref().ok_or(INVALID)?;
        let mut info = DXGI_OUTDUPL_FRAME_INFO::default();
        let mut resource = None;
        match unsafe { duplicate.AcquireNextFrame(0, &mut info, &mut resource) } {
            Ok(()) => (),
            Err(error) if error.code() == DXGI_ERROR_WAIT_TIMEOUT => return Ok(()),
            Err(error) if error.code() == DXGI_ERROR_ACCESS_LOST => {
                self.ready = false;
                self.duplicate.take();
                return Ok(());
            }
            Err(error) => return Err(code(error)),
        }
        let _held = Acquired(duplicate);
        if !self.ready || info.LastPresentTime != 0 {
            let texture = resource
                .ok_or(INVALID)?
                .cast::<ID3D11Texture2D>()
                .map_err(code)?;
            let mut desc = D3D11_TEXTURE2D_DESC::default();
            let mut expected = D3D11_TEXTURE2D_DESC::default();
            unsafe {
                texture.GetDesc(&mut desc);
                self.desktop.GetDesc(&mut expected);
            }
            if desc.Width != expected.Width
                || desc.Height != expected.Height
                || desc.Format != expected.Format
            {
                return Err(DXGI_ERROR_ACCESS_LOST.0);
            }
            unsafe {
                self.device.context.CopyResource(&self.desktop, &texture);
            }
            self.ready = true;
        }
        if info.LastMouseUpdateTime != 0 {
            self.pointer = info.PointerPosition;
        }
        if self.cursor && info.PointerShapeBufferSize > 0 {
            if info.PointerShapeBufferSize > 32 * 1024 * 1024 {
                return Err(INVALID);
            }
            let mut shape = DXGI_OUTDUPL_POINTER_SHAPE_INFO::default();
            let mut bytes = vec![0; info.PointerShapeBufferSize as usize];
            let mut required = 0;
            unsafe {
                duplicate
                    .GetFramePointerShape(
                        info.PointerShapeBufferSize,
                        bytes.as_mut_ptr().cast(),
                        &mut required,
                        &mut shape,
                    )
                    .map_err(code)?;
            }
            let data = bytes.get(..required as usize).ok_or(INVALID)?;
            self.composer.pointer(&self.device, shape, data)?;
        }
        Ok(())
    }

    // 완성된 GPU 표본만 반환하며 초기 화면 대기·풀 고갈은 호출자에게 양보합니다.
    pub(super) fn frame(&mut self) -> Result<Option<IMFSample>, i32> {
        self.refresh()?;
        if !self.ready {
            return Ok(None);
        }
        self.composer.draw(
            &self.device,
            &self.view,
            self.crop,
            self.pointer,
            self.cursor,
        );
        let frame = self.converter.frame()?;
        // 공유 장치를 읽는 하드웨어 MFT가 제출된 GPU 명령을 볼 수 있게 보냅니다.
        unsafe {
            self.device.context.Flush();
        }
        Ok(frame)
    }
}
