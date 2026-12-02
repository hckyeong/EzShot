use super::output::{DecodedFrame, VideoOutput};
use super::packet_source::PacketSource;
use super::{MediaInfo, NativeFrame};
use crate::container::{Error as ContainerError, avc::AvcConfiguration};
use crate::{ALLOCATION, CANCELLED, INVALID, buffer_length};
use std::collections::BTreeSet;
use std::mem::ManuallyDrop;
use std::os::windows::ffi::OsStringExt;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance};
use windows::core::GUID;

const H264_DECODER: GUID = GUID::from_u128(0x62ce7e72_4c71_4d20_b15d_452831a87d9d);

pub(super) struct PacketDecoder {
    reader: PacketSource,
    transform: IMFTransform,
    config: AvcConfiguration,
    output: VideoOutput,
    pub(super) info: MediaInfo,
    packet: Vec<u8>,
    annex: Vec<u8>,
    invisible: BTreeSet<i64>,
    draining: bool,
    discontinuity: bool,
    resume: i64,
    reset: bool,
    #[cfg(test)]
    pub(super) allocation_time: std::time::Duration,
    #[cfg(test)]
    pub(super) output_time: std::time::Duration,
    #[cfg(test)]
    pub(super) input_time: std::time::Duration,
}
impl PacketDecoder {
    // 디코더 준비 없이 헤더를 읽고 요청한 경우 목록용 컨테이너 전체 길이를 반환합니다.
    pub(super) fn probe(
        path: &[u16],
        cancelled: &AtomicBool,
        container_duration: bool,
    ) -> Result<Option<MediaInfo>, i32> {
        open_source(path, cancelled).map(|source| {
            source.map(|source| {
                let mut info = source.info;
                if container_duration {
                    info.duration = source.container_duration;
                }
                info
            })
        })
    }
    // AVC의 SPS 색 신호를 컨테이너 기본값보다 우선 적용하고 직접 패킷을 공급합니다.
    pub(super) fn try_open(path: &[u16], cancelled: &AtomicBool) -> Result<Option<Self>, i32> {
        let Some(reader) = open_source(path, cancelled)? else {
            return Ok(None);
        };
        if reader.codec != super::packet_source::Codec::Avc {
            return Ok(None);
        }
        let config = match AvcConfiguration::parse(&reader.configuration) {
            Ok(config) => config,
            Err(ContainerError::Unsupported(_)) => return Ok(None),
            Err(error) => return Err(container_code(error)),
        };
        let info = reader.info;
        buffer_length(
            info.width as usize,
            info.height as usize,
            info.width as usize * 4,
            4,
        )?;
        let colour = config.colour().map_err(container_code)?;
        let (matrix, full) = colour.map_or((reader.matrix, reader.full_range), |colour| {
            (
                colour
                    .matrix
                    .filter(|v| *v != 2)
                    .map_or(reader.matrix, super::packet_source::colour_matrix),
                colour.full_range,
            )
        });
        let transform: IMFTransform =
            unsafe { CoCreateInstance(&H264_DECODER, None, CLSCTX_INPROC_SERVER) }.map_err(code)?;
        unsafe {
            // 자동 스레드 수에서 확인된 탐색 비우기 지연을 줄이고 원본별 병렬 작업량을 제한합니다.
            let workers = std::thread::available_parallelism()
                .map_or(1, |count| count.get())
                .min(4) as u32;
            transform
                .GetAttributes()
                .map_err(code)?
                .SetUINT32(&CODECAPI_AVDecNumWorkerThreads, workers)
                .map_err(code)?;
            let input = MFCreateMediaType().map_err(code)?;
            input
                .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)
                .map_err(code)?;
            input
                .SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_H264)
                .map_err(code)?;
            input
                .SetUINT64(&MF_MT_FRAME_SIZE, pair(info.width, info.height))
                .map_err(code)?;
            input
                .SetUINT64(
                    &MF_MT_FRAME_RATE,
                    pair(info.fps_numerator, info.fps_denominator),
                )
                .map_err(code)?;
            input
                .SetUINT64(
                    &MF_MT_PIXEL_ASPECT_RATIO,
                    pair(info.aspect_numerator, info.aspect_denominator),
                )
                .map_err(code)?;
            input
                .SetUINT32(
                    &MF_MT_INTERLACE_MODE,
                    MFVideoInterlace_MixedInterlaceOrProgressive.0 as u32,
                )
                .map_err(code)?;
            input
                .SetBlob(&MF_MT_MPEG_SEQUENCE_HEADER, &config.parameter_sets)
                .map_err(code)?;
            transform.SetInputType(0, &input, 0).map_err(code)?;
        }
        let mut result = Self {
            reader,
            transform,
            config,
            output: VideoOutput::new(info, matrix, full)?,
            info,
            packet: Vec::new(),
            annex: Vec::new(),
            invisible: BTreeSet::new(),
            draining: false,
            discontinuity: true,
            resume: 0,
            reset: false,
            #[cfg(test)]
            allocation_time: std::time::Duration::ZERO,
            #[cfg(test)]
            output_time: std::time::Duration::ZERO,
            #[cfg(test)]
            input_time: std::time::Duration::ZERO,
        };
        result.configure_output()?;
        unsafe {
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)
                .map_err(code)?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
        }
        Ok(Some(result))
    }

    // 디코더가 지원하는 NV12 형식을 골라 패딩·표시 영역과 출력 버퍼 크기를 갱신합니다.
    fn configure_output(&mut self) -> Result<(), i32> {
        unsafe {
            for index in 0..256 {
                let format = self
                    .transform
                    .GetOutputAvailableType(0, index)
                    .map_err(code)?;
                if format.GetGUID(&MF_MT_SUBTYPE).map_err(code)? == MFVideoFormat_NV12 {
                    self.transform.SetOutputType(0, &format, 0).map_err(code)?;
                    return self.output.configure(&format);
                }
            }
        }
        Err(INVALID)
    }

    // 기존 압축 프레임을 폐기하고 목표보다 앞선 키프레임부터 다시 공급합니다.
    fn seek(&mut self, ticks: i64, cancelled: &AtomicBool) -> Result<(), i32> {
        unsafe {
            self.transform
                .ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0)
                .map_err(code)?;
            self.transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
        }
        self.reader.seek(ticks, cancelled).map_err(container_code)?;
        self.invisible.clear();
        self.draining = false;
        self.discontinuity = true;
        self.reset = false;
        Ok(())
    }

    // 기존 공개 읽기의 색 변환 중 취소도 다음 요청에서 안전하게 복구합니다.
    pub(super) fn read(
        &mut self,
        time: Option<i64>,
        cancelled: &AtomicBool,
    ) -> Result<Option<NativeFrame>, i32> {
        let result = self
            .read_raw(time, false, cancelled)?
            .map(|frame| frame.render(cancelled))
            .transpose();
        if matches!(result, Err(CANCELLED)) {
            self.reset = true;
        }
        result
    }

    // 선택 전 프레임은 변환하지 않고 모든 취소 경로를 동일하게 복구합니다.
    pub(super) fn read_raw(
        &mut self,
        time: Option<i64>,
        include_preroll: bool,
        cancelled: &AtomicBool,
    ) -> Result<Option<DecodedFrame>, i32> {
        let result = self.read_inner(time, include_preroll, cancelled);
        if matches!(result, Err(CANCELLED)) {
            self.reset = true;
        }
        result
    }
    // 출력 한 장 사이에 압축 패킷을 공급하고 표시 전 프리롤은 색 변환하지 않습니다.
    fn read_inner(
        &mut self,
        time: Option<i64>,
        include_preroll: bool,
        cancelled: &AtomicBool,
    ) -> Result<Option<DecodedFrame>, i32> {
        if cancelled.load(Ordering::Relaxed) {
            return Err(CANCELLED);
        }
        let target = time.or(if self.reset { Some(self.resume) } else { None });
        if let Some(target) = target {
            if target < 0 {
                return Err(INVALID);
            }
            if target >= self.info.duration {
                return Ok(None);
            }
            self.seek(target, cancelled)?;
        }
        loop {
            if cancelled.load(Ordering::Relaxed) {
                self.reset = true;
                return Err(CANCELLED);
            }
            match self.take_output()? {
                Some(sample) => {
                    let mut timestamp = unsafe { sample.GetSampleTime() }.map_err(code)?;
                    let mut duration = unsafe { sample.GetSampleDuration() }.map_err(code)?;
                    if self.invisible.remove(&timestamp) {
                        continue;
                    }
                    if timestamp < 0 {
                        let end = timestamp.checked_add(duration).ok_or(INVALID)?;
                        if end <= 0 {
                            continue;
                        }
                        timestamp = 0;
                        duration = end;
                    }
                    if timestamp >= self.info.duration {
                        return Ok(None);
                    }
                    if !include_preroll && target.is_some_and(|target| timestamp < target) {
                        continue;
                    }
                    let buffer = unsafe { sample.ConvertToContiguousBuffer() }.map_err(code)?;
                    self.resume = timestamp.saturating_add(duration);
                    return Ok(Some(self.output.retain(buffer, timestamp, duration)));
                }
                None if self.draining => return Ok(None),
                None => {
                    let Some(sample) = self
                        .reader
                        .read(&mut self.packet, cancelled)
                        .map_err(container_code)?
                    else {
                        unsafe {
                            self.transform
                                .ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0)
                                .map_err(code)?;
                            self.transform
                                .ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0)
                                .map_err(code)?;
                        }
                        self.draining = true;
                        continue;
                    };
                    self.config
                        .annex_b(&self.packet, &mut self.annex, self.discontinuity)
                        .map_err(container_code)?;
                    let input = input_sample(
                        &self.annex,
                        sample.presentation_ticks,
                        sample.decode_ticks,
                        sample.duration_ticks,
                        sample.keyframe,
                        self.discontinuity,
                    )?;
                    if cancelled.load(Ordering::Relaxed) {
                        self.reset = true;
                        return Err(CANCELLED);
                    }
                    #[cfg(test)]
                    let started = std::time::Instant::now();
                    unsafe { self.transform.ProcessInput(0, &input, 0) }.map_err(code)?;
                    #[cfg(test)]
                    {
                        self.input_time += started.elapsed();
                    }
                    if !sample.visible {
                        if self.invisible.len() >= 256 {
                            return Err(INVALID);
                        }
                        self.invisible.insert(sample.presentation_ticks);
                    }
                    self.discontinuity = false;
                }
            }
        }
    }

    // 출력 소유권 규칙을 지키며 형식 변경·추가 입력 요청·반환 이벤트를 처리합니다.
    fn take_output(&mut self) -> Result<Option<IMFSample>, i32> {
        for _ in 0..32 {
            #[cfg(test)]
            let started = std::time::Instant::now();
            let info = unsafe { self.transform.GetOutputStreamInfo(0) }.map_err(code)?;
            let sample = if info.dwFlags & MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 as u32 != 0 {
                None
            } else {
                if info.cbSize == 0
                    || info.cbSize > 512 * 1024 * 1024
                    || (info.cbAlignment > 0 && !info.cbAlignment.is_power_of_two())
                {
                    return Err(INVALID);
                }
                unsafe {
                    let sample = MFCreateSample().map_err(code)?;
                    let buffer = MFCreateAlignedMemoryBuffer(
                        info.cbSize,
                        info.cbAlignment.saturating_sub(1),
                    )
                    .map_err(code)?;
                    sample.AddBuffer(&buffer).map_err(code)?;
                    Some(sample)
                }
            };
            let mut outputs = [MFT_OUTPUT_DATA_BUFFER {
                dwStreamID: 0,
                pSample: ManuallyDrop::new(sample),
                dwStatus: 0,
                pEvents: ManuallyDrop::new(None),
            }];
            let mut status = 0;
            #[cfg(test)]
            {
                self.allocation_time += started.elapsed();
            }
            #[cfg(test)]
            let started = std::time::Instant::now();
            let result = unsafe { self.transform.ProcessOutput(0, &mut outputs, &mut status) };
            #[cfg(test)]
            {
                self.output_time += started.elapsed();
            }
            let sample = unsafe { ManuallyDrop::take(&mut outputs[0].pSample) };
            drop(unsafe { ManuallyDrop::take(&mut outputs[0].pEvents) });
            match result {
                Ok(()) => return sample.map(Some).ok_or(INVALID),
                Err(error) if error.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(None),
                Err(error) if error.code() == MF_E_TRANSFORM_STREAM_CHANGE => {
                    drop(sample);
                    self.configure_output()?;
                }
                Err(error) => return Err(code(error)),
            }
        }
        Err(INVALID)
    }
}
impl Drop for PacketDecoder {
    // 정상 종료와 취소 종료 모두에서 디코더의 스트리밍 자원을 반환합니다.
    fn drop(&mut self) {
        unsafe {
            let _ = self
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        }
    }
}

// 압축 패킷을 COM 소유 버퍼에 복사하고 디코딩·표시 시각과 불연속 여부를 기록합니다.
fn input_sample(
    bytes: &[u8],
    pts: i64,
    dts: Option<i64>,
    duration: i64,
    keyframe: bool,
    discontinuity: bool,
) -> Result<IMFSample, i32> {
    unsafe {
        let buffer =
            MFCreateMemoryBuffer(u32::try_from(bytes.len()).map_err(|_| INVALID)?).map_err(code)?;
        let mut pointer = std::ptr::null_mut();
        buffer.Lock(&mut pointer, None, None).map_err(code)?;
        if pointer.is_null() {
            let _ = buffer.Unlock();
            return Err(INVALID);
        }
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), pointer, bytes.len());
        buffer.Unlock().map_err(code)?;
        buffer.SetCurrentLength(bytes.len() as u32).map_err(code)?;
        let sample = MFCreateSample().map_err(code)?;
        sample.AddBuffer(&buffer).map_err(code)?;
        sample.SetSampleTime(pts).map_err(code)?;
        sample.SetSampleDuration(duration).map_err(code)?;
        if let Some(dts) = dts {
            sample
                .SetUINT64(&MFSampleExtension_DecodeTimestamp, dts as u64)
                .map_err(code)?;
        }
        sample
            .SetUINT32(&MFSampleExtension_CleanPoint, u32::from(keyframe))
            .map_err(code)?;
        sample
            .SetUINT32(&MFSampleExtension_Discontinuity, u32::from(discontinuity))
            .map_err(code)?;
        Ok(sample)
    }
}

// 두 32비트 값을 미디어 속성의 64비트 쌍으로 묶습니다.
fn pair(a: u32, b: u32) -> u64 {
    ((a as u64) << 32) | b as u64
}
// Windows 실패 코드를 보존합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}
// 파일 파서의 오류를 C ABI 상태 또는 Windows 파일 오류로 변환합니다.
pub(super) fn container_code(error: ContainerError) -> i32 {
    match error {
        ContainerError::Cancelled => CANCELLED,
        ContainerError::Limit => ALLOCATION,
        ContainerError::Io(error) => error
            .raw_os_error()
            .map_or(INVALID, |code| 0x80070000u32 as i32 | (code & 0xffff)),
        ContainerError::Invalid(_)
        | ContainerError::Unsupported(_)
        | ContainerError::ExternalReference => INVALID,
    }
}

// 널 종료 경로를 정규화하고 컨테이너 미지원과 손상·외부 참조 오류를 구분합니다.
pub(super) fn open_source(
    path: &[u16],
    cancelled: &AtomicBool,
) -> Result<Option<PacketSource>, i32> {
    let path = PathBuf::from(std::ffi::OsString::from_wide(
        path.strip_suffix(&[0]).unwrap_or(path),
    ));
    match PacketSource::open(&path, cancelled) {
        Ok(source) => Ok(source),
        Err(ContainerError::Unsupported(_)) => Ok(None),
        Err(error) => Err(container_code(error)),
    }
}
