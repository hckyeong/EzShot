use super::aac::Config;
use super::check;
use crate::INVALID;
use std::mem::ManuallyDrop;
use std::sync::atomic::AtomicBool;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance};

pub(super) struct AudioTransform {
    transform: IMFTransform,
    rate: u32,
    channels: u32,
    mask: u32,
}

impl AudioTransform {
    // WMA 원본의 압축 형식을 그대로 사용하고 디코딩·마지막 배출을 직접 제어합니다.
    pub(super) fn wma(input: &IMFMediaType) -> Result<Self, i32> {
        unsafe {
            let transform: IMFTransform =
                CoCreateInstance(&CWMADecMediaObject, None, CLSCTX_INPROC_SERVER).map_err(code)?;
            let rate = input
                .GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)
                .map_err(code)?;
            let channels = input.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS).map_err(code)?;
            if !(1000..=192000).contains(&rate) || !(1..=8).contains(&channels) {
                return Err(INVALID);
            }
            transform.SetInputType(0, input, 0).map_err(code)?;
            let result = Self {
                transform,
                rate,
                channels,
                mask: input.GetUINT32(&MF_MT_AUDIO_CHANNEL_MASK).unwrap_or(0),
            };
            result.configure()?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)
                .map_err(code)?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
            Ok(result)
        }
    }

    // 운영체제가 분리한 완전한 압축 패킷의 버퍼를 재복사하지 않고 전달합니다.
    pub(super) fn push_sample(&self, sample: &IMFSample, cancel: &AtomicBool) -> Result<(), i32> {
        check(cancel)?;
        unsafe { self.transform.ProcessInput(0, sample, 0) }.map_err(code)
    }

    // Opus 패킷을 원래 표본 그대로 해독하고 컨테이너 패딩·음량은 호출자가 적용합니다.
    pub(super) fn opus(channels: u32) -> Result<Self, i32> {
        if !(1..=2).contains(&channels) {
            return Err(INVALID);
        }
        unsafe {
            let transform: IMFTransform =
                CoCreateInstance(&CMSOpusDecMFT, None, CLSCTX_INPROC_SERVER).map_err(code)?;
            let input = MFCreateMediaType().map_err(code)?;
            input
                .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)
                .map_err(code)?;
            input
                .SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_Opus)
                .map_err(code)?;
            input
                .SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, 48000)
                .map_err(code)?;
            input
                .SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, channels)
                .map_err(code)?;
            transform.SetInputType(0, &input, 0).map_err(code)?;
            let result = Self {
                transform,
                rate: 48000,
                channels,
                mask: if channels == 1 { 4 } else { 3 },
            };
            result.configure()?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)
                .map_err(code)?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
            Ok(result)
        }
    }
    // 검증된 MP3 패킷을 원본 채널·표본률의 실수 출력으로 직접 해독합니다.
    pub(super) fn mp3(rate: u32, channels: u32) -> Result<Self, i32> {
        unsafe {
            let transform: IMFTransform =
                CoCreateInstance(&CMP3DecMediaObject, None, CLSCTX_INPROC_SERVER).map_err(code)?;
            let input = MFCreateMediaType().map_err(code)?;
            input
                .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)
                .map_err(code)?;
            input
                .SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_MP3)
                .map_err(code)?;
            input
                .SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, rate)
                .map_err(code)?;
            input
                .SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, channels)
                .map_err(code)?;
            transform.SetInputType(0, &input, 0).map_err(code)?;
            let result = Self {
                transform,
                rate,
                channels,
                mask: if channels == 1 { 4 } else { 3 },
            };
            result.configure()?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)
                .map_err(code)?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
            Ok(result)
        }
    }
    // 최종 표본률을 명시하는 원시 AAC 형식에 검증된 초기화 비트열을 그대로 전달합니다.
    pub(super) fn aac(configuration: &[u8], config: Config) -> Result<Self, i32> {
        let Config {
            rate,
            channels,
            mask,
            ..
        } = config;
        if configuration.is_empty()
            || configuration.len() > 1024 * 1024
            || !(1..=8).contains(&channels)
            || !(1000..=192000).contains(&rate)
        {
            return Err(INVALID);
        }
        unsafe {
            let transform: IMFTransform =
                CoCreateInstance(&CMSAACDecMFT, None, CLSCTX_INPROC_SERVER).map_err(code)?;
            let input = MFCreateMediaType().map_err(code)?;
            input
                .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)
                .map_err(code)?;
            input
                .SetGUID(&MF_MT_SUBTYPE, &MEDIASUBTYPE_RAW_AAC1)
                .map_err(code)?;
            input
                .SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, rate)
                .map_err(code)?;
            input
                .SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, channels)
                .map_err(code)?;
            input
                .SetBlob(&MF_MT_USER_DATA, configuration)
                .map_err(code)?;
            transform.SetInputType(0, &input, 0).map_err(code)?;
            let result = Self {
                transform,
                rate,
                channels,
                mask,
            };
            result.configure()?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)
                .map_err(code)?;
            result
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)?;
            Ok(result)
        }
    }

    // 같은 채널·표본률의 32비트 실수 출력을 골라 임의 다운믹스·리샘플링을 피합니다.
    fn configure(&self) -> Result<(), i32> {
        unsafe {
            for index in 0..64 {
                let media = self
                    .transform
                    .GetOutputAvailableType(0, index)
                    .map_err(code)?;
                if media.GetGUID(&MF_MT_SUBTYPE).map_err(code)? == MFAudioFormat_Float
                    && media
                        .GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)
                        .map_err(code)?
                        == self.rate
                    && media.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS).map_err(code)? == self.channels
                    && media
                        .GetUINT32(&MF_MT_AUDIO_CHANNEL_MASK)
                        .unwrap_or(self.mask)
                        == self.mask
                {
                    if media
                        .GetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE)
                        .map_err(code)?
                        != 32
                        || media
                            .GetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT)
                            .map_err(code)?
                            != self.channels * 4
                    {
                        return Err(INVALID);
                    }
                    return self.transform.SetOutputType(0, &media, 0).map_err(code);
                }
            }
        }
        Err(INVALID)
    }

    // 완전한 압축 프레임 하나와 정확한 표본 시각을 변환기에 전달합니다.
    pub(super) fn push(
        &self,
        bytes: &[u8],
        timestamp: i64,
        frames: u32,
        first: bool,
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        check(cancel)?;
        if bytes.is_empty() || bytes.len() > 16 * 1024 * 1024 || frames == 0 {
            return Err(INVALID);
        }
        unsafe {
            let buffer = MFCreateMemoryBuffer(bytes.len() as u32).map_err(code)?;
            let mut pointer = std::ptr::null_mut();
            buffer.Lock(&mut pointer, None, None).map_err(code)?;
            let locked = Locked(&buffer);
            if pointer.is_null() {
                return Err(INVALID);
            }
            std::ptr::copy_nonoverlapping(bytes.as_ptr(), pointer, bytes.len());
            drop(locked);
            buffer.SetCurrentLength(bytes.len() as u32).map_err(code)?;
            let sample = MFCreateSample().map_err(code)?;
            sample.AddBuffer(&buffer).map_err(code)?;
            sample.SetSampleTime(timestamp).map_err(code)?;
            sample
                .SetSampleDuration(i64::from(frames) * 10_000_000 / i64::from(self.rate))
                .map_err(code)?;
            sample
                .SetUINT32(&MFSampleExtension_Discontinuity, u32::from(first))
                .map_err(code)?;
            self.transform.ProcessInput(0, &sample, 0).map_err(code)
        }
    }

    // 입력 종료를 알리고 변환기 내부에 남은 마지막 출력을 요청합니다.
    pub(super) fn drain(&self) -> Result<(), i32> {
        unsafe {
            self.transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0)
                .map_err(code)?;
            self.transform
                .ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0)
                .map_err(code)
        }
    }

    // 탐색·취소 복구 때 이전 겹침 상태와 대기 출력을 비우고 새 입력 구간을 시작합니다.
    pub(super) fn reset(&self) -> Result<(), i32> {
        unsafe {
            self.transform
                .ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0)
                .map_err(code)?;
            self.transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)
                .map_err(code)
        }
    }

    // 변환기가 표본을 반환할 때에만 호출자 버퍼를 갱신합니다.
    pub(super) fn pop(
        &self,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<Option<i64>, i32> {
        match self.output_sample(cancel)? {
            Some(sample) => self.copy(&sample, output, cancel).map(Some),
            None => Ok(None),
        }
    }

    // 탐색 준비용 출력은 잠금·표본 복사 없이 길이·시각만 검증하고 해제합니다.
    pub(super) fn discard(&self, cancel: &AtomicBool) -> Result<Option<(i64, usize)>, i32> {
        let Some(sample) = self.output_sample(cancel)? else {
            return Ok(None);
        };
        let bytes = unsafe { sample.GetTotalLength() }.map_err(code)?;
        if bytes > 4 * 1024 * 1024 || !bytes.is_multiple_of(self.channels * 4) {
            return Err(INVALID);
        }
        let time = unsafe { sample.GetSampleTime() }.map_err(code)?;
        Ok(Some((time, (bytes / (self.channels * 4)) as usize)))
    }

    // 형식 변경·출력 소유권·추가 입력 요구를 한 경로에서 처리합니다.
    fn output_sample(&self, cancel: &AtomicBool) -> Result<Option<IMFSample>, i32> {
        for _ in 0..32 {
            check(cancel)?;
            let sample = unsafe {
                let info = self.transform.GetOutputStreamInfo(0).map_err(code)?;
                if info.dwFlags & MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 as u32 != 0 {
                    None
                } else {
                    if info.cbSize == 0
                        || info.cbSize > 4 * 1024 * 1024
                        || (info.cbAlignment != 0 && !info.cbAlignment.is_power_of_two())
                    {
                        return Err(INVALID);
                    }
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
            let mut buffers = [MFT_OUTPUT_DATA_BUFFER {
                dwStreamID: 0,
                pSample: ManuallyDrop::new(sample),
                dwStatus: 0,
                pEvents: ManuallyDrop::new(None),
            }];
            let mut status = 0;
            let result = unsafe { self.transform.ProcessOutput(0, &mut buffers, &mut status) };
            let sample = unsafe { ManuallyDrop::take(&mut buffers[0].pSample) };
            drop(unsafe { ManuallyDrop::take(&mut buffers[0].pEvents) });
            match result {
                Ok(()) => return sample.ok_or(INVALID).map(Some),
                Err(error) if error.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => {
                    return Ok(None);
                }
                Err(error) if error.code() == MF_E_TRANSFORM_STREAM_CHANGE => self.configure()?,
                Err(error) => return Err(code(error)),
            }
        }
        Err(INVALID)
    }

    // 표본 버퍼 길이를 검증하고 잠금 상태를 짧게 유지하면서 출력을 복사합니다.
    fn copy(
        &self,
        sample: &IMFSample,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<i64, i32> {
        unsafe {
            let buffer = sample.ConvertToContiguousBuffer().map_err(code)?;
            let mut pointer = std::ptr::null_mut();
            let mut length = 0;
            buffer
                .Lock(&mut pointer, None, Some(&mut length))
                .map_err(code)?;
            let _locked = Locked(&buffer);
            if pointer.is_null()
                || length > 4 * 1024 * 1024
                || !length.is_multiple_of(self.channels * 4)
            {
                return Err(INVALID);
            }
            super::resize(output, length as usize / 4)?;
            let bytes = std::slice::from_raw_parts(pointer, length as usize);
            for (index, (value, target)) in bytes.as_chunks::<4>().0.iter().zip(output).enumerate()
            {
                if index.is_multiple_of(4096) {
                    check(cancel)?;
                }
                *target = f32::from_le_bytes(*value);
            }
            sample.GetSampleTime().map_err(code)
        }
    }
}

impl Drop for AudioTransform {
    // 성공·실패·취소 경로 모두에서 변환기의 스트리밍 자원을 반환합니다.
    fn drop(&mut self) {
        unsafe {
            let _ = self
                .transform
                .ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        }
    }
}
struct Locked<'a>(&'a IMFMediaBuffer);
impl Drop for Locked<'_> {
    // 오류가 발생해도 운영체제 미디어 버퍼 잠금을 반드시 해제합니다.
    fn drop(&mut self) {
        unsafe {
            let _ = self.0.Unlock();
        }
    }
}
// 운영체제 변환기의 원래 실패 코드를 유지합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}

#[cfg(test)]
mod tests {
    use super::*;
    // 독립 AAC 원본의 모든 패킷이 유한 표본과 단조로운 출력 시각으로 반환되는지 검사합니다.
    #[test]
    #[ignore = "EZSHOT_AAC_FILE의 독립 오디오 표본이 필요합니다."]
    fn direct_aac_packets() {
        let path = std::env::var_os("EZSHOT_AAC_FILE").expect("AAC 원본 경로");
        let cancel = AtomicBool::new(false);
        let _runtime = crate::media::decoder::Runtime::start().unwrap();
        let mut source = crate::container::matroska::MatroskaReader::open_audio(
            std::path::Path::new(&path),
            &cancel,
        )
        .unwrap();
        let track = source.track();
        let config = Config::parse(&track.configuration).unwrap();
        let rate = config.rate;
        let channels = config.channels;
        let decoder = AudioTransform::aac(&track.configuration, config).unwrap();
        let mut packet = Vec::new();
        let mut pcm = Vec::new();
        let mut index = 0;
        let mut count = 0;
        let mut last_time = None;
        while let Some(_packet) = source.read_packet(&mut packet, &cancel).unwrap() {
            decoder
                .push(
                    &packet,
                    i64::from(index) * 1024 * 10_000_000 / i64::from(rate),
                    1024,
                    index == 0,
                    &cancel,
                )
                .unwrap();
            index += 1;
            while let Some(time) = decoder.pop(&mut pcm, &cancel).unwrap() {
                assert!(last_time.is_none_or(|previous| time > previous));
                last_time = Some(time);
                assert_eq!(pcm.len(), 1024 * channels as usize);
                assert!(pcm.iter().all(|value| value.is_finite()));
                count += pcm.len() / channels as usize;
            }
        }
        decoder.drain().unwrap();
        while let Some(time) = decoder.pop(&mut pcm, &cancel).unwrap() {
            assert!(last_time.is_none_or(|previous| time > previous));
            last_time = Some(time);
            assert_eq!(pcm.len(), 1024 * channels as usize);
            assert!(pcm.iter().all(|value| value.is_finite()));
            count += pcm.len() / channels as usize;
        }
        assert!(index > 0);
        assert_eq!(count, index as usize * 1024);
    }
}
