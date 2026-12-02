use super::async_reader::ReaderEvents;
use super::output::{DecodedFrame, VideoOutput};
use super::{MediaInfo, NativeFrame};
use crate::{CANCELLED, INVALID, buffer_length};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::StructuredStorage::{PROPVARIANT, PropVariantToInt64};
use windows::Win32::System::Com::{COINIT_MULTITHREADED, CoInitializeEx, CoUninitialize};
use windows::core::{GUID, PCWSTR};

const VIDEO: u32 = MF_SOURCE_READER_FIRST_VIDEO_STREAM.0 as u32;
const AUDIO: u32 = MF_SOURCE_READER_FIRST_AUDIO_STREAM.0 as u32;

pub(super) struct Runtime;
impl Runtime {
    // 전용 작업 스레드에서 COM과 미디어 런타임을 한 번 준비합니다.
    pub(super) fn start() -> Result<Self, i32> {
        unsafe {
            CoInitializeEx(None, COINIT_MULTITHREADED)
                .ok()
                .map_err(code)?;
            if let Err(error) = MFStartup(MF_VERSION, MFSTARTUP_FULL) {
                CoUninitialize();
                return Err(code(error));
            }
        }
        Ok(Self)
    }
}
impl Drop for Runtime {
    // 디코더가 해제된 뒤 같은 작업 스레드에서 런타임 참조를 반환합니다.
    fn drop(&mut self) {
        unsafe {
            let _ = MFShutdown();
            CoUninitialize();
        }
    }
}

pub(super) struct Decoder {
    reader: IMFSourceReader,
    events: Arc<ReaderEvents>,
    pub(super) info: MediaInfo,
    output: VideoOutput,
}
impl Decoder {
    // 로컬 원본의 첫 영상·오디오 정보를 읽고 필요할 때만 영상 출력을 준비합니다.
    pub(super) fn open(path: &[u16], decode: bool) -> Result<Self, i32> {
        unsafe {
            let mut attributes = None;
            MFCreateAttributes(&mut attributes, 2).map_err(code)?;
            let attributes = attributes.ok_or(INVALID)?;
            let events = Arc::new(ReaderEvents::default());
            if decode {
                attributes
                    .SetUnknown(&MF_SOURCE_READER_ASYNC_CALLBACK, &events.callback())
                    .map_err(code)?;
            }
            attributes
                .SetUINT32(&MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1)
                .map_err(code)?;
            attributes
                .SetUINT32(&MF_SOURCE_READER_DISABLE_DXVA, 1)
                .map_err(code)?;
            let reader =
                MFCreateSourceReaderFromURL(PCWSTR(path.as_ptr()), &attributes).map_err(code)?;
            let native = reader.GetNativeMediaType(VIDEO, 0).map_err(code)?;
            let size = native.GetUINT64(&MF_MT_FRAME_SIZE).map_err(code)?;
            let rate = native.GetUINT64(&MF_MT_FRAME_RATE).map_err(code)?;
            let (fps_numerator, fps_denominator) =
                super::matroska::frame_rate(path)?.unwrap_or(((rate >> 32) as u32, rate as u32));
            let aspect = native
                .GetUINT64(&MF_MT_PIXEL_ASPECT_RATIO)
                .unwrap_or((1u64 << 32) | 1);
            let duration = reader
                .GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE.0 as u32, &MF_PD_DURATION)
                .map_err(code)?;
            let info = MediaInfo {
                width: (size >> 32) as u32,
                height: size as u32,
                fps_numerator,
                fps_denominator,
                duration: PropVariantToInt64(&duration).map_err(code)?,
                aspect_numerator: (aspect >> 32) as u32,
                aspect_denominator: aspect as u32,
                rotation: native.GetUINT32(&MF_MT_VIDEO_ROTATION).unwrap_or(0),
                has_audio: u32::from(reader.GetNativeMediaType(AUDIO, 0).is_ok()),
            };
            buffer_length(
                info.width as usize,
                info.height as usize,
                info.width as usize * 4,
                4,
            )?;
            if info.duration < 0
                || info.fps_numerator == 0
                || info.fps_denominator == 0
                || info.aspect_numerator == 0
                || info.aspect_denominator == 0
            {
                return Err(INVALID);
            }
            let mut result = Self {
                reader,
                events,
                info,
                output: VideoOutput::new(
                    info,
                    native.GetUINT32(&MF_MT_YUV_MATRIX).unwrap_or(0),
                    native.GetUINT32(&MF_MT_VIDEO_NOMINAL_RANGE).unwrap_or(0)
                        == MFNominalRange_0_255.0 as u32,
                )?,
            };
            if decode {
                result
                    .reader
                    .SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS.0 as u32, false)
                    .map_err(code)?;
                result
                    .reader
                    .SetStreamSelection(VIDEO, true)
                    .map_err(code)?;
                let output = MFCreateMediaType().map_err(code)?;
                output
                    .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)
                    .map_err(code)?;
                output
                    .SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12)
                    .map_err(code)?;
                result
                    .reader
                    .SetCurrentMediaType(VIDEO, None, &output)
                    .map_err(code)?;
                result.refresh_format()?;
            }
            Ok(result)
        }
    }

    // 소스 리더가 선택한 픽셀 형식을 공통 출력 변환기에 전달합니다.
    fn refresh_format(&mut self) -> Result<(), i32> {
        let format = unsafe { self.reader.GetCurrentMediaType(VIDEO) }.map_err(code)?;
        self.output.configure(&format)
    }
    // 기존 공개 읽기는 목표 이후 프레임을 선택하고 BGRA 결과를 반환합니다.
    pub(super) fn read(
        &mut self,
        time: Option<i64>,
        cancelled: &AtomicBool,
    ) -> Result<Option<NativeFrame>, i32> {
        self.read_raw(time, false, cancelled)?
            .map(|frame| frame.render(cancelled))
            .transpose()
    }

    // 필요할 때 탐색 전 키프레임도 반환하여 출력 FPS 선택기가 이전 표본을 보존하게 합니다.
    pub(super) fn read_raw(
        &mut self,
        time: Option<i64>,
        include_preroll: bool,
        cancelled: &AtomicBool,
    ) -> Result<Option<DecodedFrame>, i32> {
        if cancelled.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        if let Some(ticks) = time {
            if ticks >= self.info.duration {
                return Ok(None);
            }
            if ticks < 0 {
                return Err(INVALID);
            }

            unsafe {
                self.reader
                    .SetCurrentPosition(&GUID::zeroed(), &PROPVARIANT::from(ticks))
                    .map_err(code)?;
            }
        }
        loop {
            if cancelled.load(Ordering::Relaxed) {
                return Err(CANCELLED);
            }
            let completion = self.events.next(&self.reader, VIDEO, cancelled)?;
            let flags = completion.flags;
            let mut timestamp = completion.timestamp;
            let sample = completion.sample.map(|value| value.0);
            if flags & MF_SOURCE_READERF_ERROR.0 as u32 != 0 {
                return Err(INVALID);
            }
            if flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED.0 as u32 != 0 {
                self.refresh_format()?;
            }
            if let Some(sample) = sample {
                let mut duration = unsafe { sample.GetSampleDuration() }.unwrap_or(0);
                // 0초를 포함하는 음수 시작 프레임은 프리롤 전체와 구분해 표시 구간만 보존합니다.
                if timestamp < 0 {
                    let end = timestamp.checked_add(duration).ok_or(INVALID)?;
                    if end <= 0 {
                        continue;
                    }
                    timestamp = 0;
                    duration = end;
                }
                if include_preroll || time.is_none_or(|target| timestamp >= target) {
                    let buffer = unsafe { sample.ConvertToContiguousBuffer() }.map_err(code)?;
                    return Ok(Some(self.output.retain(buffer, timestamp, duration)));
                }
            }
            if flags & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0 {
                return Ok(None);
            }
        }
    }
}

// Windows 오류를 변경하지 않고 호출 경계까지 전달합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}
