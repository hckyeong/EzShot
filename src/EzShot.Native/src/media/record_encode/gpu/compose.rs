use super::device::{Device, code};
use crate::INVALID;
use windows::Win32::Graphics::Direct3D::{D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST, Fxc::*, ID3DBlob};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::{Common::*, *};
use windows::core::{PCSTR, s};

pub(super) struct Composer {
    pub target: ID3D11Texture2D,
    render: ID3D11RenderTargetView,
    vertex: ID3D11VertexShader,
    pixel: ID3D11PixelShader,
    constants: ID3D11Buffer,
    pointer: ID3D11ShaderResourceView,
    shape: DXGI_OUTDUPL_POINTER_SHAPE_INFO,
    width: u32,
    height: u32,
}

// 제품에 포함한 고정 셰이더만 Windows 컴파일러로 준비합니다.
fn shader(entry: PCSTR, target: PCSTR) -> Result<ID3DBlob, i32> {
    let source = include_bytes!("compose.hlsl");
    let mut blob = None;
    unsafe {
        D3DCompile(
            source.as_ptr().cast(),
            source.len(),
            PCSTR::null(),
            None,
            None,
            entry,
            target,
            D3DCOMPILE_OPTIMIZATION_LEVEL3,
            0,
            &mut blob,
            None,
        )
        .map_err(code)?;
    }
    blob.ok_or(INVALID)
}

// GPU 셰이더 생성에만 컴파일 결과의 바이트를 빌립니다.
fn bytes(blob: &ID3DBlob) -> &[u8] {
    unsafe { std::slice::from_raw_parts(blob.GetBufferPointer().cast(), blob.GetBufferSize()) }
}

// 텍스처 참조를 소유하는 읽기 뷰를 생성합니다.
pub(super) fn view(
    gpu: &Device,
    texture: &ID3D11Texture2D,
) -> Result<ID3D11ShaderResourceView, i32> {
    let mut view = None;
    unsafe {
        gpu.device
            .CreateShaderResourceView(texture, None, Some(&mut view))
            .map_err(code)?;
    }
    view.ok_or(INVALID)
}

impl Composer {
    // 자르기·패딩·커서 합성에 필요한 GPU 자원을 녹화 동안 재사용합니다.
    pub(super) fn open(gpu: &Device, width: u32, height: u32) -> Result<Self, i32> {
        let target = gpu.texture(
            width,
            height,
            DXGI_FORMAT_B8G8R8A8_UNORM,
            (D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE).0 as u32,
            None,
        )?;
        let mut render = None;
        let mut vertex = None;
        let mut pixel = None;
        let mut constants = None;
        unsafe {
            gpu.device
                .CreateRenderTargetView(&target, None, Some(&mut render))
                .map_err(code)?;
            gpu.device
                .CreateVertexShader(
                    bytes(&shader(s!("vertex"), s!("vs_5_0"))?),
                    None,
                    Some(&mut vertex),
                )
                .map_err(code)?;
            gpu.device
                .CreatePixelShader(
                    bytes(&shader(s!("pixel"), s!("ps_5_0"))?),
                    None,
                    Some(&mut pixel),
                )
                .map_err(code)?;
            gpu.device
                .CreateBuffer(
                    &D3D11_BUFFER_DESC {
                        ByteWidth: 48,
                        Usage: D3D11_USAGE_DEFAULT,
                        BindFlags: D3D11_BIND_CONSTANT_BUFFER.0 as u32,
                        ..Default::default()
                    },
                    None,
                    Some(&mut constants),
                )
                .map_err(code)?;
        }
        let empty = [0u8; 4];
        let texture = gpu.texture(
            1,
            1,
            DXGI_FORMAT_R8G8B8A8_UINT,
            D3D11_BIND_SHADER_RESOURCE.0 as u32,
            Some(&D3D11_SUBRESOURCE_DATA {
                pSysMem: empty.as_ptr().cast(),
                SysMemPitch: 4,
                SysMemSlicePitch: 4,
            }),
        )?;
        Ok(Self {
            target,
            render: render.ok_or(INVALID)?,
            vertex: vertex.ok_or(INVALID)?,
            pixel: pixel.ok_or(INVALID)?,
            constants: constants.ok_or(INVALID)?,
            pointer: view(gpu, &texture)?,
            shape: Default::default(),
            width,
            height,
        })
    }

    // 커서 모양이 변경된 경우에만 작은 커서 텍스처를 갱신합니다.
    pub(super) fn pointer(
        &mut self,
        gpu: &Device,
        info: DXGI_OUTDUPL_POINTER_SHAPE_INFO,
        data: &[u8],
    ) -> Result<(), i32> {
        let (height, pixels) = pointer_pixels(&info, data)?;
        let texture = gpu.texture(
            info.Width,
            height,
            DXGI_FORMAT_R8G8B8A8_UINT,
            D3D11_BIND_SHADER_RESOURCE.0 as u32,
            Some(&D3D11_SUBRESOURCE_DATA {
                pSysMem: pixels.as_ptr().cast(),
                SysMemPitch: info.Width * 4,
                SysMemSlicePitch: 0,
            }),
        )?;
        self.pointer = view(gpu, &texture)?;
        self.shape = info;
        self.shape.Height = height;
        Ok(())
    }

    // 화면 전체를 CPU로 읽지 않고 지정 영역과 커서를 출력 텍스처에 그립니다.
    pub(super) fn draw(
        &self,
        gpu: &Device,
        desktop: &ID3D11ShaderResourceView,
        crop: [i32; 4],
        pointer: DXGI_OUTDUPL_POINTER_POSITION,
        include_cursor: bool,
    ) {
        let parameters = [
            crop[0],
            crop[1],
            crop[2],
            crop[3],
            pointer.Position.x,
            pointer.Position.y,
            self.shape.Width as i32,
            self.shape.Height as i32,
            i32::from(include_cursor && pointer.Visible.as_bool()),
            self.shape.Type as i32,
            0,
            0,
        ];
        unsafe {
            gpu.context.UpdateSubresource(
                &self.constants,
                0,
                None,
                parameters.as_ptr().cast(),
                0,
                0,
            );
            gpu.context
                .IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            gpu.context.VSSetShader(&self.vertex, None);
            gpu.context.PSSetShader(&self.pixel, None);
            gpu.context
                .PSSetConstantBuffers(0, Some(&[Some(self.constants.clone())]));
            gpu.context.PSSetShaderResources(
                0,
                Some(&[Some(desktop.clone()), Some(self.pointer.clone())]),
            );
            gpu.context
                .OMSetRenderTargets(Some(&[Some(self.render.clone())]), None);
            gpu.context.RSSetViewports(Some(&[D3D11_VIEWPORT {
                Width: self.width as f32,
                Height: self.height as f32,
                MaxDepth: 1.0,
                ..Default::default()
            }]));
            gpu.context.Draw(3, 0);
            gpu.context.OMSetRenderTargets(None, None);
            gpu.context.PSSetShaderResources(0, Some(&[None, None]));
        }
    }
}

// 커서의 마스크와 색상만 변환하며 화면 크기의 CPU 픽셀 작업은 하지 않습니다.
fn pointer_pixels(
    info: &DXGI_OUTDUPL_POINTER_SHAPE_INFO,
    data: &[u8],
) -> Result<(u32, Vec<u8>), i32> {
    let mono = info.Type == DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME.0 as u32;
    let height = if mono { info.Height / 2 } else { info.Height };
    if info.Width == 0
        || height == 0
        || info.Width > 2048
        || height > 2048
        || (mono && !info.Height.is_multiple_of(2))
        || ![1, 2, 4].contains(&info.Type)
        || info.Pitch
            < if mono {
                info.Width.div_ceil(8)
            } else {
                info.Width * 4
            }
        || u64::from(info.Pitch) * u64::from(info.Height) > data.len() as u64
    {
        return Err(INVALID);
    }
    let mut pixels = vec![0; info.Width as usize * height as usize * 4];
    for y in 0..height as usize {
        for x in 0..info.Width as usize {
            let offset = (y * info.Width as usize + x) * 4;
            if mono {
                let and = data[y * info.Pitch as usize + x / 8] & (0x80 >> (x % 8)) != 0;
                let xor = data[(y + height as usize) * info.Pitch as usize + x / 8]
                    & (0x80 >> (x % 8))
                    != 0;
                pixels[offset] = if and { 255 } else { 0 };
                pixels[offset + 1] = if xor { 255 } else { 0 };
            } else {
                let from = y * info.Pitch as usize + x * 4;
                pixels[offset..offset + 4].copy_from_slice(&[
                    data[from + 2],
                    data[from + 1],
                    data[from],
                    data[from + 3],
                ]);
            }
        }
    }
    Ok((height, pixels))
}

#[cfg(test)]
mod tests {
    use super::*;
    // 단색 커서의 투명·검정·흰색·반전 조합을 보존합니다.
    #[test]
    fn monochrome_pointer_preserves_masks() {
        let info = DXGI_OUTDUPL_POINTER_SHAPE_INFO {
            Type: 1,
            Width: 4,
            Height: 2,
            Pitch: 1,
            ..Default::default()
        };
        let (height, pixels) = pointer_pixels(&info, &[0b1010_0000, 0b0011_0000]).unwrap();
        assert_eq!(height, 1);
        assert_eq!(
            pixels,
            [255, 0, 0, 0, 0, 0, 0, 0, 255, 255, 0, 0, 0, 255, 0, 0]
        );
        assert!(pointer_pixels(&info, &[0]).is_err());
    }
    // 컬러와 반전 컬러 커서의 알파·채널 순서를 보존합니다.
    #[test]
    fn color_pointer_preserves_alpha_and_channel_order() {
        for kind in [2, 4] {
            let info = DXGI_OUTDUPL_POINTER_SHAPE_INFO {
                Type: kind,
                Width: 1,
                Height: 1,
                Pitch: 4,
                ..Default::default()
            };
            assert_eq!(
                pointer_pixels(&info, &[10, 20, 30, 255]).unwrap().1,
                [30, 20, 10, 255]
            );
        }
    }
}
