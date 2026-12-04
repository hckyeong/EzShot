use super::{Settings, mkv::Mkv};
use crate::{CANCELLED, INVALID};
use std::mem::ManuallyDrop;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance, CoTaskMemFree};
use windows::Win32::System::Variant::VARIANT;
use windows::core::{GUID, Interface};

const SOFTWARE: GUID = GUID::from_u128(0x6ca50344_051a_4ded_9779_a43305165e35);

// Windows 미디어 오류 번호를 그대로 보존합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}

// 지정한 어댑터 또는 전체 하드웨어 H.264 변환기를 열거하고 COM 배열을 회수합니다.
fn hardware(gpu: Option<&super::gpu::Device>) -> Result<Vec<IMFActivate>, i32> {
    let format = MFT_REGISTER_TYPE_INFO {
        guidMajorType: MFMediaType_Video,
        guidSubtype: MFVideoFormat_H264,
    };
    let mut pointer = std::ptr::null_mut();
    let mut count = 0;
    unsafe {
        if let Some(gpu) = gpu {
            let mut attributes = None;
            MFCreateAttributes(&mut attributes, 1).map_err(code)?;
            let attributes = attributes.ok_or(INVALID)?;
            let mut luid = [0u8; 8];
            luid[..4].copy_from_slice(&gpu.luid.LowPart.to_le_bytes());
            luid[4..].copy_from_slice(&gpu.luid.HighPart.to_le_bytes());
            attributes
                .SetBlob(&MFT_ENUM_ADAPTER_LUID, &luid)
                .map_err(code)?;
            MFTEnum2(
                MFT_CATEGORY_VIDEO_ENCODER,
                MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
                None,
                Some(&format),
                &attributes,
                &mut pointer,
                &mut count,
            )
            .map_err(code)?;
        } else {
            MFTEnumEx(
                MFT_CATEGORY_VIDEO_ENCODER,
                MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
                None,
                Some(&format),
                &mut pointer,
                &mut count,
            )
            .map_err(code)?;
        }
        if count == 0 {
            CoTaskMemFree(Some(pointer.cast()));
            return Ok(Vec::new());
        }
        if pointer.is_null() {
            return Err(INVALID);
        }
        let entries = std::slice::from_raw_parts_mut(pointer, count as usize);
        let result = entries.iter_mut().filter_map(Option::take).collect();
        CoTaskMemFree(Some(pointer.cast()));
        Ok(result)
    }
}

// 제조사 식별자를 사용하며 이름 추측으로 다른 GPU를 지정하지 않습니다.
fn kind(activation: &IMFActivate) -> Option<u32> {
    let mut value = [0u16; 128];
    let mut count = 0;
    unsafe {
        activation
            .GetString(
                &MFT_ENUM_HARDWARE_VENDOR_ID_Attribute,
                &mut value,
                Some(&mut count),
            )
            .ok()?;
    }
    let text = String::from_utf16_lossy(value.get(..count as usize)?).to_ascii_uppercase();
    match text.as_str() {
        "VEN_10DE" => Some(1),
        "VEN_8086" => Some(2),
        "VEN_1002" => Some(3),
        _ => None,
    }
}

// 제조사별 등록 상태만 반환하고 실제 준비·저장 성공은 별도 검사로 판단합니다.
pub(super) fn available() -> Result<u32, i32> {
    let mut mask = 1;
    for item in hardware(None)? {
        if let Some(kind) = kind(&item) {
            mask |= 1 << kind;
        }
    }
    Ok(mask)
}

struct Activation(Option<IMFActivate>);
impl Drop for Activation {
    // 하드웨어 변환기와 비동기 이벤트 참조 해제 뒤 활성화 객체를 종료합니다.
    fn drop(&mut self) {
        if let Some(item) = self.0.as_ref() {
            let _ = unsafe { item.ShutdownObject() };
        }
    }
}

pub(super) struct Encoder {
    transform: IMFTransform,
    events: Option<IMFMediaEventGenerator>,
    _activation: Activation,
    settings: Settings,
    path: PathBuf,
    writer: Option<Mkv>,
    input: u64,
    credits: u32,
    drained: bool,
    timestamp_origin: Option<i64>,
    storage_failure: bool,
    _device_manager: Option<IMFDXGIDeviceManager>,
}

// 필수 인코더 속성을 설정하고 지원하지 않는 설정을 조용히 무시하지 않습니다.
fn property(api: &ICodecAPI, key: &GUID, value: u32) -> Result<(), i32> {
    unsafe { api.SetValue(key, &VARIANT::from(value)).map_err(code) }
}

impl Encoder {
    // 지정한 제조사의 변환기 또는 MF 소프트웨어를 동일 NV12 입력 계약으로 준비합니다.
    pub(super) fn open(settings: Settings, path: PathBuf) -> Result<Self, i32> {
        Self::open_device(settings, path, None)
    }

    // 화면과 같은 어댑터의 D3D11 인코더에만 장치 관리자를 연결합니다.
    pub(super) fn open_device(
        settings: Settings,
        path: PathBuf,
        gpu: Option<&super::gpu::Device>,
    ) -> Result<Self, i32> {
        let activation = if settings.kind == 0 {
            None
        } else {
            hardware(gpu)?
                .into_iter()
                .find(|item| kind(item) == Some(settings.kind))
        };
        if settings.kind != 0 && activation.is_none() {
            return Err(MF_E_TOPO_CODEC_NOT_FOUND.0);
        }
        let activation = Activation(activation);
        let transform: IMFTransform = unsafe {
            if let Some(item) = activation.0.as_ref() {
                item.ActivateObject().map_err(code)?
            } else {
                CoCreateInstance(&SOFTWARE, None, CLSCTX_INPROC_SERVER).map_err(code)?
            }
        };
        let attributes = unsafe { transform.GetAttributes().map_err(code)? };
        let asynchronous = unsafe { attributes.GetUINT32(&MF_TRANSFORM_ASYNC).unwrap_or(0) != 0 };
        if asynchronous {
            unsafe {
                attributes
                    .SetUINT32(&MF_TRANSFORM_ASYNC_UNLOCK, 1)
                    .map_err(code)?;
            }
        }
        let events = if asynchronous {
            Some(transform.cast::<IMFMediaEventGenerator>().map_err(code)?)
        } else {
            None
        };
        if let Some(gpu) = gpu {
            if unsafe { attributes.GetUINT32(&MF_SA_D3D11_AWARE).unwrap_or(0) } == 0 {
                return Err(MF_E_UNSUPPORTED_D3D_TYPE.0);
            }
            unsafe {
                transform
                    .ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, gpu.manager.as_raw() as usize)
                    .map_err(code)?;
            }
        }
        let api = transform.cast::<ICodecAPI>().map_err(code)?;
        property(
            &api,
            &CODECAPI_AVEncCommonRateControlMode,
            match settings.mode {
                0 => 0,
                1 => 1,
                2 => 3,
                _ => return Err(INVALID),
            },
        )?;
        if settings.mode == 2 {
            property(&api, &CODECAPI_AVEncCommonQuality, settings.quality)?;
        }
        property(&api, &CODECAPI_AVEncCommonMeanBitRate, settings.bitrate)?;
        if settings.mode == 1 {
            property(&api, &CODECAPI_AVEncCommonMaxBitRate, settings.maximum)?;
        }
        property(&api, &CODECAPI_AVEncMPVGOPSize, settings.gop)?;
        // 기존 녹화 옵션에 없는 B 프레임 개수는 강제하지 않고 출력 PTS와 디코딩 순서를 보존합니다.
        let output = super::super::encode::sink::video_type(settings.video(), true)?;
        let input = super::super::encode::sink::video_type(settings.video(), false)?;
        unsafe {
            output
                .SetUINT32(&MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_Main.0 as u32)
                .map_err(code)?;
            transform.SetOutputType(0, &output, 0).map_err(code)?;
            transform.SetInputType(0, &input, 0).map_err(code)?;
            transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)
                .map_err(code)?;
            transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
        }
        Ok(Self {
            transform,
            events,
            _activation: activation,
            settings,
            path,
            writer: None,
            input: 0,
            credits: 0,
            drained: false,
            timestamp_origin: None,
            storage_failure: false,
            _device_manager: gpu.map(|gpu| gpu.manager.clone()),
        })
    }

    // 첫 실제 출력 프레임의 준비 상태를 호출자에게 전달합니다.
    pub(super) fn frames(&self) -> u64 {
        self.writer.as_ref().map_or(0, Mkv::frames)
    }

    // 인코더 오류와 파일 기록 오류를 구분하여 저장 실패에 인코더 재시도를 하지 않습니다.
    pub(super) fn failure_stage(&self) -> u32 {
        if self.storage_failure { 4 } else { 2 }
    }

    // 비동기 MFT의 입력 허가·출력 준비·배출 완료 이벤트를 하나씩 처리합니다.
    fn event(&mut self) -> Result<bool, i32> {
        let events = self.events.as_ref().ok_or(INVALID)?;
        let event = match unsafe { events.GetEvent(MF_EVENT_FLAG_NO_WAIT) } {
            Ok(value) => value,
            Err(error) if error.code() == MF_E_NO_EVENTS_AVAILABLE => return Ok(false),
            Err(error) => return Err(code(error)),
        };
        unsafe {
            event.GetStatus().map_err(code)?.ok().map_err(code)?;
        }
        match unsafe { event.GetType().map_err(code)? } as i32 {
            value if value == METransformNeedInput.0 => {
                self.credits = self.credits.checked_add(1).ok_or(INVALID)?
            }
            value if value == METransformHaveOutput.0 => {
                self.output()?;
            }
            value if value == METransformDrainComplete.0 => self.drained = true,
            _ => (),
        }
        Ok(true)
    }

    // 장치 이벤트 대기는 취소와 제한 시간을 확인하여 끝없는 준비 대기를 막습니다.
    fn wait(&mut self, cancel: &AtomicBool, drain: bool) -> Result<(), i32> {
        let start = Instant::now();
        while if drain {
            !self.drained
        } else {
            self.credits == 0
        } {
            if cancel.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            if start.elapsed() > Duration::from_secs(10) {
                return Err(0x800705b4u32 as i32);
            }
            if !self.event()? {
                std::thread::sleep(Duration::from_millis(1));
            }
        }
        Ok(())
    }

    // 연속 프레임 입력은 기존 고정 FPS 시각을 사용합니다.
    pub(super) fn write(&mut self, pixels: &[u8], cancel: &AtomicBool) -> Result<u64, i32> {
        self.write_at(pixels, self.input, cancel)
    }

    // 실제 캡처 시계의 프레임 번호를 유지하여 지연된 녹화가 빠르게 재생되지 않게 합니다.
    pub(super) fn write_at(
        &mut self,
        pixels: &[u8],
        index: u64,
        cancel: &AtomicBool,
    ) -> Result<u64, i32> {
        if index < self.input || index == u64::MAX {
            return Err(INVALID);
        }
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        if self.events.is_some() {
            self.wait(cancel, false)?;
        }
        let from = super::super::encode::sink::clock(index, self.settings.fps, 1)?;
        let to = super::super::encode::sink::clock(index + 1, self.settings.fps, 1)?;
        let bytes = self.settings.width as usize * self.settings.height as usize * 3 / 2;
        let sample = super::super::encode::sink::sample(bytes, from, to, |buffer| {
            super::super::encode::color::nv12(
                pixels,
                self.settings.width as usize,
                self.settings.height as usize,
                buffer,
                cancel,
            )
        })?;
        self.submit(&sample, index, cancel)
    }

    // GPU 표본을 CPU로 읽지 않고 기존 입력 시각·출력 처리 경로에 전달합니다.
    pub(super) fn write_surface(
        &mut self,
        sample: &IMFSample,
        index: u64,
        cancel: &AtomicBool,
    ) -> Result<u64, i32> {
        if index < self.input || index == u64::MAX || self._device_manager.is_none() {
            return Err(INVALID);
        }
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        if self.events.is_some() {
            self.wait(cancel, false)?;
        }
        let from = super::super::encode::sink::clock(index, self.settings.fps, 1)?;
        let to = super::super::encode::sink::clock(index + 1, self.settings.fps, 1)?;
        unsafe {
            sample.SetSampleTime(from).map_err(code)?;
            sample.SetSampleDuration(to - from).map_err(code)?;
        }
        self.submit(sample, index, cancel)
    }

    // 풀에서 반환된 GPU 표본을 다시 얻기 전에 완료 이벤트를 배출합니다.
    pub(super) fn poll(&mut self) -> Result<(), i32> {
        if self.events.is_some() {
            while self.event()? {}
        }
        Ok(())
    }

    // 메모리·GPU 입력에 같은 소유권과 시각 갱신 규칙을 적용합니다.
    fn submit(&mut self, sample: &IMFSample, index: u64, cancel: &AtomicBool) -> Result<u64, i32> {
        unsafe {
            self.transform.ProcessInput(0, sample, 0).map_err(code)?;
        }
        self.input = index + 1;
        if self.events.is_some() {
            self.credits -= 1;
            while self.event()? {
                if cancel.load(Ordering::Relaxed) {
                    return Err(CANCELLED);
                }
            }
        } else {
            while self.output()? {
                if cancel.load(Ordering::Relaxed) {
                    return Err(CANCELLED);
                }
            }
        }
        Ok(self.frames())
    }

    // 출력 표본과 부수 이벤트의 COM 소유권을 모두 회수합니다.
    fn output(&mut self) -> Result<bool, i32> {
        let info = unsafe { self.transform.GetOutputStreamInfo(0).map_err(code)? };
        let sample = if info.dwFlags & MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 as u32 != 0 {
            None
        } else {
            if info.cbSize == 0
                || info.cbSize > 64 * 1024 * 1024
                || (info.cbAlignment > 0 && !info.cbAlignment.is_power_of_two())
            {
                return Err(INVALID);
            }
            unsafe {
                let sample = MFCreateSample().map_err(code)?;
                sample
                    .AddBuffer(
                        &MFCreateAlignedMemoryBuffer(
                            info.cbSize,
                            info.cbAlignment.saturating_sub(1),
                        )
                        .map_err(code)?,
                    )
                    .map_err(code)?;
                Some(sample)
            }
        };
        let mut output = [MFT_OUTPUT_DATA_BUFFER {
            dwStreamID: 0,
            pSample: ManuallyDrop::new(sample),
            dwStatus: 0,
            pEvents: ManuallyDrop::new(None),
        }];
        let mut status = 0;
        let result = unsafe { self.transform.ProcessOutput(0, &mut output, &mut status) };
        let sample = unsafe { ManuallyDrop::take(&mut output[0].pSample) };
        drop(unsafe { ManuallyDrop::take(&mut output[0].pEvents) });
        match result {
            Ok(()) => {
                self.emit(sample.ok_or(INVALID)?)?;
                Ok(true)
            }
            Err(error) if error.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => Ok(false),
            Err(error) => Err(code(error)),
        }
    }

    // 첫 출력에서 확정된 SPS·PPS를 기록한 뒤 압축 바이트와 시각을 저장합니다.
    fn emit(&mut self, sample: IMFSample) -> Result<(), i32> {
        let buffer = unsafe { sample.ConvertToContiguousBuffer().map_err(code)? };
        let mut pointer = std::ptr::null_mut();
        let mut length = 0;
        unsafe {
            buffer
                .Lock(&mut pointer, None, Some(&mut length))
                .map_err(code)?;
        }
        let locked = Locked(&buffer);
        if pointer.is_null() || length == 0 || length > 64 * 1024 * 1024 {
            return Err(INVALID);
        }
        let data = unsafe { std::slice::from_raw_parts(pointer, length as usize) };
        if self.writer.is_none() {
            let format = unsafe { self.transform.GetOutputCurrentType(0).map_err(code)? };
            let mut config = None;
            if let Ok(length) = unsafe { format.GetBlobSize(&MF_MT_MPEG_SEQUENCE_HEADER) } {
                if length > 1024 * 1024 {
                    return Err(INVALID);
                }
                let mut header = vec![0u8; length as usize];
                unsafe {
                    format
                        .GetBlob(&MF_MT_MPEG_SEQUENCE_HEADER, &mut header, None)
                        .map_err(code)?;
                }
                config = Some(super::mkv::configuration(&header)?);
            }
            let config = config.map_or_else(|| super::mkv::configuration(data), Ok)?;
            self.storage_failure = true;
            self.writer = Some(Mkv::create(
                &self.path,
                self.settings.width,
                self.settings.height,
                self.settings.fps,
                &config,
            )?);
            self.storage_failure = false;
        }
        let timestamp = unsafe { sample.GetSampleTime().map_err(code)? };
        // B 프레임 인코더가 더하는 초기 지연을 첫 입력의 0초에 맞추고 재정렬 간격은 유지합니다.
        let origin = *self.timestamp_origin.get_or_insert(timestamp);
        let pts = timestamp
            .checked_sub(origin)
            .filter(|&value| value >= 0)
            .ok_or(INVALID)?;
        let duration =
            unsafe { sample.GetSampleDuration() }.unwrap_or(10_000_000 / self.settings.fps as i64);
        let key = unsafe { sample.GetUINT32(&MFSampleExtension_CleanPoint).unwrap_or(0) != 0 };
        self.storage_failure = true;
        self.writer
            .as_mut()
            .ok_or(INVALID)?
            .write(data, pts, duration, key)?;
        self.storage_failure = false;
        drop(locked);
        Ok(())
    }

    // 프레임 순서대로 입력한 기록은 표본의 마지막 시각까지 확정합니다.
    pub(super) fn finish(&mut self, cancel: &AtomicBool) -> Result<u64, i32> {
        self.finish_at(cancel, 0)
    }

    // 지연된 출력을 배출하고 실제 중지 시각까지 마지막 화면을 유지하도록 MKV를 확정합니다.
    pub(super) fn finish_at(&mut self, cancel: &AtomicBool, end: i64) -> Result<u64, i32> {
        if cancel.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        unsafe {
            self.transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0)
                .map_err(code)?;
            self.transform
                .ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0)
                .map_err(code)?;
        }
        if self.events.is_some() {
            self.wait(cancel, true)?;
        } else {
            while self.output()? {
                if cancel.load(Ordering::Relaxed) {
                    return Err(CANCELLED);
                }
            }
        }
        let writer = self.writer.as_mut().ok_or(INVALID)?;
        self.storage_failure = true;
        writer.retain_until(end)?;
        writer.finish()?;
        self.storage_failure = false;
        Ok(writer.frames())
    }
}

struct Locked<'a>(&'a IMFMediaBuffer);
impl Drop for Locked<'_> {
    // 출력 저장이 실패해도 인코더 표본의 메모리 잠금을 해제합니다.
    fn drop(&mut self) {
        let _ = unsafe { self.0.Unlock() };
    }
}
impl Drop for Encoder {
    // 모든 종료 경로에서 인코더 스트리밍을 끝내고 남아 있는 프레임을 버립니다.
    fn drop(&mut self) {
        unsafe {
            let _ = self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
            let _ = self
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        }
    }
}
