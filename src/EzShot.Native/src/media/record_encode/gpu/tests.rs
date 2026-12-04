use super::super::{Settings, transform::Encoder};
use super::*;
use crate::media::decoder::Runtime;
use std::os::windows::ffi::OsStrExt;
use std::path::PathBuf;
use std::sync::atomic::AtomicBool;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
use windows::Win32::Media::MediaFoundation::*;

// 실제 디스플레이 어댑터를 사용하되 사용자 화면 픽셀은 읽지 않습니다.
fn device() -> (Device, u32) {
    let factory: IDXGIFactory1 = unsafe { CreateDXGIFactory1().unwrap() };
    for index in 0..16 {
        let Ok(adapter) = (unsafe { factory.EnumAdapters1(index) }) else {
            break;
        };
        let desc = unsafe { adapter.GetDesc1().unwrap() };
        let kind = match desc.VendorId {
            0x10de => 1,
            0x8086 => 2,
            0x1002 => 3,
            _ => continue,
        };
        return (Device::open(&adapter).unwrap(), kind);
    }
    panic!("검사에 사용할 하드웨어 GPU가 없습니다.");
}

// 비교 조건에 같은 H.264·BT.601·프레임 시계를 적용합니다.
fn settings(width: u32, height: u32, kind: u32) -> Settings {
    Settings {
        width,
        height,
        fps: 60,
        bitrate: 20_000_000,
        maximum: 30_000_000,
        quality: 75,
        gop: 120,
        kind,
        mode: 1,
        reserved: 0,
    }
}

// 합성 화면을 한 번만 올려 제품의 GPU 내부 프레임 전달을 검사합니다.
fn texture(gpu: &Device, width: u32, height: u32) -> (ID3D11Texture2D, Vec<u8>) {
    let mut pixels = vec![0; width as usize * height as usize * 4];
    let colors = [
        [0, 0, 255, 255],
        [0, 255, 0, 255],
        [255, 0, 0, 255],
        [255, 255, 255, 255],
    ];
    for y in 0..height as usize {
        for x in 0..width as usize {
            let at = (y * width as usize + x) * 4;
            pixels[at..at + 4].copy_from_slice(&colors[(x * 4 / width as usize).min(3)]);
        }
    }
    let texture = gpu
        .texture(
            width,
            height,
            DXGI_FORMAT_B8G8R8A8_UNORM,
            D3D11_BIND_SHADER_RESOURCE.0 as u32,
            Some(&D3D11_SUBRESOURCE_DATA {
                pSysMem: pixels.as_ptr().cast(),
                SysMemPitch: width * 4,
                SysMemSlicePitch: 0,
            }),
        )
        .unwrap();
    (texture, pixels)
}

// 검증에서만 GPU 출력의 행 간격을 제거해 CPU 기준값과 비교합니다.
fn readback(gpu: &Device, sample: &IMFSample, width: u32, height: u32) -> Vec<u8> {
    unsafe {
        let buffer = sample
            .GetBufferByIndex(0)
            .unwrap()
            .cast::<IMFDXGIBuffer>()
            .unwrap();
        let mut raw = std::ptr::null_mut();
        buffer.GetResource(&ID3D11Texture2D::IID, &mut raw).unwrap();
        let texture = ID3D11Texture2D::from_raw(raw);
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        texture.GetDesc(&mut desc);
        desc.ArraySize = 1;
        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.MiscFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ.0 as u32;
        let mut staging = None;
        gpu.device
            .CreateTexture2D(&desc, None, Some(&mut staging))
            .unwrap();
        let staging = staging.unwrap();
        gpu.context.CopySubresourceRegion(
            &staging,
            0,
            0,
            0,
            0,
            &texture,
            buffer.GetSubresourceIndex().unwrap(),
            None,
        );
        let mut mapped = D3D11_MAPPED_SUBRESOURCE::default();
        gpu.context
            .Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut mapped))
            .unwrap();
        let mut result = Vec::with_capacity(width as usize * height as usize * 3 / 2);
        for y in 0..height as usize * 3 / 2 {
            result.extend_from_slice(std::slice::from_raw_parts(
                mapped.pData.cast::<u8>().add(y * mapped.RowPitch as usize),
                width as usize,
            ));
        }
        gpu.context.Unmap(&staging, 0);
        result
    }
}

// GPU 자르기·패딩·BT.601 변환과 표본 풀의 사용 중 덮어쓰기 방지를 확인합니다.
#[test]
#[ignore = "실제 Windows GPU에서 명시적으로 실행하는 검사입니다."]
fn gpu_color_and_bounded_pool() {
    let _runtime = Runtime::start().unwrap();
    let (gpu, kind) = device();
    let (desktop, pixels) = texture(&gpu, 192, 128);
    let view = compose::view(&gpu, &desktop).unwrap();
    let mut composer = compose::Composer::open(&gpu, 192, 128).unwrap();
    let converter = Converter::open(&gpu, settings(192, 128, kind), &composer.target).unwrap();
    composer.draw(&gpu, &view, [0, 0, 191, 127], Default::default(), false);
    let sample = converter.frame().unwrap().unwrap();
    let actual = readback(&gpu, &sample, 192, 128);
    let mut padded = pixels;
    for y in 0..128 {
        padded[(y * 192 + 191) * 4..(y * 192 + 192) * 4].fill(0);
    }
    padded[127 * 192 * 4..].fill(0);
    let mut expected = vec![0; actual.len()];
    crate::media::encode::color::nv12(&padded, 192, 128, &mut expected, &AtomicBool::new(false))
        .unwrap();
    let maximum = actual
        .iter()
        .zip(&expected)
        .map(|(a, b)| a.abs_diff(*b))
        .max()
        .unwrap();
    assert!(
        maximum <= 3,
        "GPU 색상 차이 {maximum}, 실제 {:?}, 기준 {:?}",
        &actual[..16],
        &expected[..16]
    );
    // 반투명 컬러 커서의 알파 합성이 밝게 번지지 않는지 픽셀로 확인합니다.
    let pointer_data = [0u8, 255, 0, 128].repeat(8 * 8);
    composer
        .pointer(
            &gpu,
            DXGI_OUTDUPL_POINTER_SHAPE_INFO {
                Type: 2,
                Width: 8,
                Height: 8,
                Pitch: 32,
                ..Default::default()
            },
            &pointer_data,
        )
        .unwrap();
    composer.draw(
        &gpu,
        &view,
        [0, 0, 191, 127],
        DXGI_OUTDUPL_POINTER_POSITION {
            Position: windows::Win32::Foundation::POINT { x: 16, y: 16 },
            Visible: true.into(),
        },
        true,
    );
    let pointer_sample = converter.frame().unwrap().unwrap();
    let actual_pointer = readback(&gpu, &pointer_sample, 192, 128);
    for y in 16..24 {
        for x in 16..24 {
            let at = (y * 192 + x) * 4;
            padded[at..at + 4].copy_from_slice(&[0, 128, 127, 255]);
        }
    }
    crate::media::encode::color::nv12(&padded, 192, 128, &mut expected, &AtomicBool::new(false))
        .unwrap();
    assert!(
        actual_pointer
            .iter()
            .zip(&expected)
            .all(|(a, b)| a.abs_diff(*b) <= 3)
    );
    drop(pointer_sample);
    let mut samples = vec![sample];
    for _ in 1..8 {
        samples.push(converter.frame().unwrap().unwrap());
    }
    assert!(converter.frame().unwrap().is_none());
    samples.pop();
    let start = Instant::now();
    loop {
        if converter.frame().unwrap().is_some() {
            break;
        }
        assert!(start.elapsed() < Duration::from_secs(2));
        std::thread::sleep(Duration::from_millis(2));
    }
}

struct TestFile(PathBuf);
impl Drop for TestFile {
    // 검사에서 생성한 합성 영상만 종료 시 삭제합니다.
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}

// GPU 표본을 실제 하드웨어 인코더·MKV·제품 디코더까지 통과시킵니다.
#[test]
#[ignore = "실제 Windows GPU 인코더에서 명시적으로 실행하는 검사입니다."]
fn gpu_surface_encoder_roundtrip() {
    let _runtime = Runtime::start().unwrap();
    let (gpu, kind) = device();
    let config = settings(192, 128, kind);
    let (desktop, _) = texture(&gpu, 192, 128);
    let view = compose::view(&gpu, &desktop).unwrap();
    let composer = compose::Composer::open(&gpu, 192, 128).unwrap();
    let converter = Converter::open(&gpu, config, &composer.target).unwrap();
    let stamp = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap()
        .as_nanos();
    let path = TestFile(std::env::temp_dir().join(format!("EzShot-gpu-roundtrip-{stamp}.mkv")));
    let cancel = AtomicBool::new(false);
    let mut encoder = Encoder::open_device(config, path.0.clone(), Some(&gpu))
        .unwrap_or_else(|e| panic!("GPU 인코더 준비: {e:#x}"));
    for index in 0..30 {
        encoder.poll().unwrap();
        composer.draw(&gpu, &view, [0, 0, 192, 128], Default::default(), false);
        let start = Instant::now();
        let sample = loop {
            if let Some(sample) = converter.frame().unwrap() {
                break sample;
            }
            encoder.poll().unwrap();
            assert!(start.elapsed() < Duration::from_secs(3));
            std::thread::sleep(Duration::from_millis(1));
        };
        unsafe {
            gpu.context.Flush();
        }
        encoder
            .write_surface(&sample, index, &cancel)
            .unwrap_or_else(|e| panic!("GPU 입력 {index}: {e:#x}"));
    }
    assert_eq!(encoder.finish_at(&cancel, 5_000_000).unwrap(), 30);
    drop(encoder);
    let reader = crate::media::MediaReader::open(
        path.0.as_os_str().encode_wide().chain(Some(0)).collect(),
        true,
        true,
        None,
        0,
    )
    .unwrap();
    assert_eq!(reader.info.width, 192);
    assert_eq!(reader.info.height, 128);
    let mut count = 0;
    while let Some(frame) = reader.read(None, None, 0).unwrap() {
        assert!((frame.timestamp - count * 10_000_000 / 60).abs() <= 10_000);
        count += 1;
    }
    assert_eq!(count, 30);
}

// 실제 화면을 짧게 GPU로 수집하되 화면 파일을 저장하거나 창·입력을 조작하지 않습니다.
#[test]
#[ignore = "현재 모니터의 GPU 화면 수집을 명시적으로 확인하는 검사입니다."]
fn gpu_desktop_capture_stays_on_device() {
    let _runtime = Runtime::start().unwrap();
    let factory: IDXGIFactory1 = unsafe { CreateDXGIFactory1().unwrap() };
    let mut selected = None;
    for a in 0..16 {
        let Ok(adapter) = (unsafe { factory.EnumAdapters1(a) }) else {
            break;
        };
        let kind = match unsafe { adapter.GetDesc1().unwrap().VendorId } {
            0x10de => 1,
            0x8086 => 2,
            0x1002 => 3,
            _ => continue,
        };
        for index in 0..16 {
            let Ok(output) = (unsafe { adapter.EnumOutputs(index) }) else {
                break;
            };
            let desc = unsafe { output.GetDesc().unwrap() };
            if desc.AttachedToDesktop.as_bool() && desc.Rotation == DXGI_MODE_ROTATION_IDENTITY {
                selected = Some((desc.DesktopCoordinates, kind));
                break;
            }
        }
        if selected.is_some() {
            break;
        }
    }
    let (rect, kind) = selected.expect("일반 방향 모니터가 필요합니다.");
    let mut capture = Capture::open(Options {
        encoding: settings(162, 98, kind),
        left: rect.left,
        top: rect.top,
        width: 161,
        height: 97,
        cursor: 1,
        reserved: 0,
    })
    .unwrap_or_else(|e| panic!("GPU 화면 준비 {e:#x}"));
    let started = Instant::now();
    let mut frames = 0;
    while frames < 12 {
        if let Some(sample) = capture.frame().unwrap() {
            assert!(
                unsafe { sample.GetBufferByIndex(0) }
                    .unwrap()
                    .cast::<IMFDXGIBuffer>()
                    .is_ok()
            );
            frames += 1;
        }
        assert!(started.elapsed() < Duration::from_secs(3));
        std::thread::sleep(Duration::from_millis(16));
    }
}

// 같은 합성 화면과 인코더로 CPU 변환과 GPU 직접 전달의 처리 시간을 비교합니다.
#[test]
#[ignore = "최적화 빌드에서 수행하는 짧은 합성 녹화 비교입니다."]
fn gpu_recording_cost_comparison() {
    let _runtime = Runtime::start().unwrap();
    let (gpu, kind) = device();
    let cancel = AtomicBool::new(false);
    for (width, height) in [(1920, 1080), (3840, 2160)] {
        let config = settings(width, height, kind);
        let (desktop, pixels) = texture(&gpu, width, height);
        let view = compose::view(&gpu, &desktop).unwrap();
        let composer = compose::Composer::open(&gpu, width, height).unwrap();
        let converter = Converter::open(&gpu, config, &composer.target).unwrap();
        for gpu_input in [false, true] {
            let stamp = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let path = TestFile(std::env::temp_dir().join(format!("EzShot-gpu-cost-{stamp}.mkv")));
            let mut encoder =
                Encoder::open_device(config, path.0.clone(), gpu_input.then_some(&gpu)).unwrap();
            let cpu_start = cpu_time();
            let start = Instant::now();
            for index in 0..90 {
                if gpu_input {
                    encoder.poll().unwrap();
                    composer.draw(
                        &gpu,
                        &view,
                        [0, 0, width as i32, height as i32],
                        Default::default(),
                        false,
                    );
                    let wait = Instant::now();
                    let sample = loop {
                        if let Some(sample) = converter.frame().unwrap() {
                            break sample;
                        }
                        encoder.poll().unwrap();
                        assert!(wait.elapsed() < Duration::from_secs(3));
                        std::thread::sleep(Duration::from_millis(1));
                    };
                    unsafe {
                        gpu.context.Flush();
                    }
                    encoder.write_surface(&sample, index, &cancel).unwrap();
                } else {
                    encoder.write_at(&pixels, index, &cancel).unwrap();
                }
            }
            assert_eq!(encoder.finish(&cancel).unwrap(), 90);
            let elapsed = start.elapsed().as_secs_f64() * 1000.0;
            let cpu = (cpu_time() - cpu_start) as f64 / 10_000.0;
            println!(
                "비교 {width}x{height} {}: 90프레임 경과 {elapsed:.2}ms, CPU 합산 {cpu:.2}ms",
                if gpu_input { "GPU" } else { "CPU" }
            );
        }
    }
}

// 비교 프로세스의 모든 스레드가 소비한 CPU 시간을 합산합니다.
fn cpu_time() -> u64 {
    use windows::Win32::Foundation::FILETIME;
    unsafe extern "system" {
        fn GetCurrentProcess() -> *mut std::ffi::c_void;
        fn GetProcessTimes(
            process: *mut std::ffi::c_void,
            create: *mut FILETIME,
            exit: *mut FILETIME,
            kernel: *mut FILETIME,
            user: *mut FILETIME,
        ) -> i32;
    }
    let mut times = [FILETIME::default(); 4];
    unsafe {
        assert_ne!(
            GetProcessTimes(
                GetCurrentProcess(),
                &mut times[0],
                &mut times[1],
                &mut times[2],
                &mut times[3]
            ),
            0
        );
    }
    times[2..]
        .iter()
        .map(|t| (u64::from(t.dwHighDateTime) << 32) | u64::from(t.dwLowDateTime))
        .sum()
}
