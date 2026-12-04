use super::super::Settings;
use crate::INVALID;
use windows::Win32::Foundation::{HMODULE, LUID, RECT};
use windows::Win32::Graphics::Direct3D::{D3D_DRIVER_TYPE_UNKNOWN, D3D_FEATURE_LEVEL_11_0};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::{Common::*, *};
use windows::Win32::Media::MediaFoundation::*;
use windows::core::Interface;

// Windows 오류를 원래 번호로 전달합니다.
pub(super) fn code(error: windows::core::Error) -> i32 {
    error.code().0
}

pub(crate) struct Device {
    pub device: ID3D11Device,
    pub context: ID3D11DeviceContext,
    pub manager: IMFDXGIDeviceManager,
    pub luid: LUID,
}
impl Device {
    // 한 어댑터에 장치와 미디어 관리자를 한 번 생성하고 인코더와 공유합니다.
    pub(super) fn open(adapter: &IDXGIAdapter1) -> Result<Self, i32> {
        unsafe {
            let mut device = None;
            let mut context = None;
            D3D11CreateDevice(
                adapter,
                D3D_DRIVER_TYPE_UNKNOWN,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
                Some(&[D3D_FEATURE_LEVEL_11_0]),
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                Some(&mut context),
            )
            .map_err(code)?;
            let device = device.ok_or(INVALID)?;
            let context = context.ok_or(INVALID)?;
            let _ = context
                .cast::<ID3D11Multithread>()
                .map_err(code)?
                .SetMultithreadProtected(true);
            let mut token = 0;
            let mut manager = None;
            MFCreateDXGIDeviceManager(&mut token, &mut manager).map_err(code)?;
            let manager = manager.ok_or(INVALID)?;
            manager.ResetDevice(&device, token).map_err(code)?;
            Ok(Self {
                device,
                context,
                manager,
                luid: adapter.GetDesc1().map_err(code)?.AdapterLuid,
            })
        }
    }

    // 녹화 영역 전체가 포함된 같은 제조사의 모니터를 선택합니다.
    pub(super) fn output(
        left: i32,
        top: i32,
        width: u32,
        height: u32,
        kind: u32,
    ) -> Result<(Self, IDXGIOutput1, RECT), i32> {
        let vendor = match kind {
            1 => 0x10de,
            2 => 0x8086,
            3 => 0x1002,
            _ => return Err(MF_E_UNSUPPORTED_D3D_TYPE.0),
        };
        let factory: IDXGIFactory1 = unsafe { CreateDXGIFactory1().map_err(code)? };
        let mut a = 0;
        while let Ok(adapter) = unsafe { factory.EnumAdapters1(a) } {
            a += 1;
            if unsafe { adapter.GetDesc1().map_err(code)?.VendorId } != vendor {
                continue;
            }
            let mut i = 0;
            while let Ok(output) = unsafe { adapter.EnumOutputs(i) } {
                i += 1;
                let desc = unsafe { output.GetDesc().map_err(code)? };
                if desc.AttachedToDesktop.as_bool()
                    && desc.Rotation == DXGI_MODE_ROTATION_IDENTITY
                    && contains(desc.DesktopCoordinates, left, top, width, height)
                {
                    return Ok((
                        Self::open(&adapter)?,
                        output.cast().map_err(code)?,
                        desc.DesktopCoordinates,
                    ));
                }
            }
        }
        Err(MF_E_UNSUPPORTED_D3D_TYPE.0)
    }

    // GPU 전용 텍스처를 만들며 화면 전체의 CPU 읽기 버퍼는 만들지 않습니다.
    pub(super) fn texture(
        &self,
        width: u32,
        height: u32,
        format: DXGI_FORMAT,
        bind: u32,
        data: Option<&D3D11_SUBRESOURCE_DATA>,
    ) -> Result<ID3D11Texture2D, i32> {
        let mut texture = None;
        unsafe {
            self.device
                .CreateTexture2D(
                    &D3D11_TEXTURE2D_DESC {
                        Width: width,
                        Height: height,
                        MipLevels: 1,
                        ArraySize: 1,
                        Format: format,
                        SampleDesc: DXGI_SAMPLE_DESC {
                            Count: 1,
                            Quality: 0,
                        },
                        Usage: D3D11_USAGE_DEFAULT,
                        BindFlags: bind,
                        ..Default::default()
                    },
                    data.map(|v| v as *const _),
                    Some(&mut texture),
                )
                .map_err(code)?;
        }
        texture.ok_or(INVALID)
    }
}

// 음수 모니터 좌표와 끝 좌표의 정수 넘침을 함께 처리합니다.
fn contains(rect: RECT, left: i32, top: i32, width: u32, height: u32) -> bool {
    width > 0
        && height > 0
        && left >= rect.left
        && top >= rect.top
        && i64::from(left) + i64::from(width) <= i64::from(rect.right)
        && i64::from(top) + i64::from(height) <= i64::from(rect.bottom)
}

pub(super) struct Converter {
    allocator: IMFVideoSampleAllocatorEx,
    video: ID3D11VideoDevice,
    context: ID3D11VideoContext,
    enumerator: ID3D11VideoProcessorEnumerator,
    processor: ID3D11VideoProcessor,
    input: ID3D11VideoProcessorInputView,
}
impl Converter {
    // 색상 변환기와 최대 여덟 개 NV12 표본 풀을 녹화 시작 시 한 번 준비합니다.
    pub(super) fn open(
        gpu: &Device,
        settings: Settings,
        source: &ID3D11Texture2D,
    ) -> Result<Self, i32> {
        unsafe {
            let video = gpu.device.cast::<ID3D11VideoDevice>().map_err(code)?;
            let context = gpu.context.cast::<ID3D11VideoContext>().map_err(code)?;
            let rate = DXGI_RATIONAL {
                Numerator: settings.fps,
                Denominator: 1,
            };
            let enumerator = video
                .CreateVideoProcessorEnumerator(&D3D11_VIDEO_PROCESSOR_CONTENT_DESC {
                    InputFrameFormat: D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
                    InputFrameRate: rate,
                    InputWidth: settings.width,
                    InputHeight: settings.height,
                    OutputFrameRate: rate,
                    OutputWidth: settings.width,
                    OutputHeight: settings.height,
                    Usage: D3D11_VIDEO_USAGE_PLAYBACK_NORMAL,
                })
                .map_err(code)?;
            if enumerator
                .CheckVideoProcessorFormat(DXGI_FORMAT_B8G8R8A8_UNORM)
                .map_err(code)?
                & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT.0 as u32
                == 0
                || enumerator
                    .CheckVideoProcessorFormat(DXGI_FORMAT_NV12)
                    .map_err(code)?
                    & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT.0 as u32
                    == 0
            {
                return Err(MF_E_UNSUPPORTED_D3D_TYPE.0);
            }
            let processor = video.CreateVideoProcessor(&enumerator, 0).map_err(code)?;
            context.VideoProcessorSetStreamFrameFormat(
                &processor,
                0,
                D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,
            );
            context.VideoProcessorSetStreamAutoProcessingMode(&processor, 0, false);
            // RGB 전범위에서 기존 CPU 경로와 같은 BT.601 제한 범위로 변환합니다.
            context.VideoProcessorSetStreamColorSpace(
                &processor,
                0,
                &D3D11_VIDEO_PROCESSOR_COLOR_SPACE { _bitfield: 0 },
            );
            context.VideoProcessorSetOutputColorSpace(
                &processor,
                &D3D11_VIDEO_PROCESSOR_COLOR_SPACE { _bitfield: 1 << 4 },
            );
            let rect = RECT {
                left: 0,
                top: 0,
                right: settings.width as i32,
                bottom: settings.height as i32,
            };
            context.VideoProcessorSetStreamSourceRect(&processor, 0, true, Some(&rect));
            context.VideoProcessorSetStreamDestRect(&processor, 0, true, Some(&rect));
            context.VideoProcessorSetOutputTargetRect(&processor, true, Some(&rect));
            let mut input = None;
            video
                .CreateVideoProcessorInputView(
                    source,
                    &enumerator,
                    &D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC {
                        FourCC: 0,
                        ViewDimension: D3D11_VPIV_DIMENSION_TEXTURE2D,
                        Anonymous: D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC_0 {
                            Texture2D: D3D11_TEX2D_VPIV {
                                MipSlice: 0,
                                ArraySlice: 0,
                            },
                        },
                    },
                    Some(&mut input),
                )
                .map_err(code)?;
            let mut raw = std::ptr::null_mut();
            MFCreateVideoSampleAllocatorEx(&IMFVideoSampleAllocatorEx::IID, &mut raw)
                .map_err(code)?;
            let allocator = IMFVideoSampleAllocatorEx::from_raw(raw);
            allocator.SetDirectXManager(&gpu.manager).map_err(code)?;
            let mut attributes = None;
            MFCreateAttributes(&mut attributes, 2).map_err(code)?;
            let attributes = attributes.ok_or(INVALID)?;
            attributes
                .SetUINT32(&MF_SA_D3D11_BINDFLAGS, D3D11_BIND_RENDER_TARGET.0 as u32)
                .map_err(code)?;
            let format = super::super::super::encode::sink::video_type(settings.video(), false)?;
            allocator
                .InitializeSampleAllocatorEx(3, 8, &attributes, &format)
                .map_err(code)?;
            Ok(Self {
                allocator,
                video,
                context,
                enumerator,
                processor,
                input: input.ok_or(INVALID)?,
            })
        }
    }

    // 인코더가 사용 중인 표본은 풀에서 재발급하지 않으며 고갈 시 프레임을 건너뜁니다.
    pub(super) fn frame(&self) -> Result<Option<IMFSample>, i32> {
        unsafe {
            let sample = match self.allocator.AllocateSample() {
                Ok(sample) => sample,
                Err(error) if error.code() == MF_E_SAMPLEALLOCATOR_EMPTY => return Ok(None),
                Err(error) => return Err(code(error)),
            };
            let buffer = sample
                .GetBufferByIndex(0)
                .map_err(code)?
                .cast::<IMFDXGIBuffer>()
                .map_err(code)?;
            let mut raw = std::ptr::null_mut();
            buffer
                .GetResource(&ID3D11Texture2D::IID, &mut raw)
                .map_err(code)?;
            let texture = ID3D11Texture2D::from_raw(raw);
            let slice = buffer.GetSubresourceIndex().map_err(code)?;
            let mut view = None;
            self.video
                .CreateVideoProcessorOutputView(
                    &texture,
                    &self.enumerator,
                    &D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC {
                        ViewDimension: D3D11_VPOV_DIMENSION_TEXTURE2DARRAY,
                        Anonymous: D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC_0 {
                            Texture2DArray: D3D11_TEX2D_ARRAY_VPOV {
                                MipSlice: 0,
                                FirstArraySlice: slice,
                                ArraySize: 1,
                            },
                        },
                    },
                    Some(&mut view),
                )
                .map_err(code)?;
            let view = view.ok_or(INVALID)?;
            let mut stream = D3D11_VIDEO_PROCESSOR_STREAM {
                Enable: true.into(),
                pInputSurface: std::mem::ManuallyDrop::new(Some(self.input.clone())),
                ..Default::default()
            };
            let result = self.context.VideoProcessorBlt(
                &self.processor,
                &view,
                0,
                std::slice::from_ref(&stream),
            );
            std::mem::ManuallyDrop::drop(&mut stream.pInputSurface);
            result.map_err(code)?;
            Ok(Some(sample))
        }
    }
}
impl Drop for Converter {
    // 인코더 종료 뒤 표본 풀의 장치 참조를 해제합니다.
    fn drop(&mut self) {
        let _ = unsafe { self.allocator.UninitializeSampleAllocator() };
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    // 음수 모니터, 홀수 크기, 화면 경계와 넘침을 확인합니다.
    #[test]
    fn region_membership_preserves_physical_coordinates() {
        let r = RECT {
            left: -1920,
            top: -100,
            right: 0,
            bottom: 980,
        };
        assert!(contains(r, -1920, -100, 1919, 1079));
        assert!(!contains(r, -1, 0, 2, 2));
        assert!(!contains(r, i32::MAX, 0, u32::MAX, 2));
    }
}
