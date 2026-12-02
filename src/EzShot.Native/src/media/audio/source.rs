use super::{AudioInfo, BlockInfo, check, resize};
use crate::INVALID;
use crate::media::async_reader::ReaderEvents;
use std::sync::{Arc, atomic::AtomicBool};
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::StructuredStorage::{PROPVARIANT, PropVariantToInt64};
use windows::core::{GUID, PCWSTR};

const AUDIO: u32 = MF_SOURCE_READER_FIRST_AUDIO_STREAM.0 as u32;
const MAX_PCM_BYTES: u32 = 4 * 1024 * 1024;

struct Pending {
    buffer: IMFMediaBuffer,
    start: i64,
    frames: usize,
    consumed: usize,
}
pub(super) struct Source {
    reader: IMFSourceReader,
    events: Arc<ReaderEvents>,
    pub info: AudioInfo,
    pending: Option<Pending>,
    resume: i64,
    reset: bool,
    eof: bool,
}
impl Source {
    // 독립 고정 블록 WMA는 겹침을 직접 배출하고 다른 형식은 운영체제의 디코딩 출력을 요청합니다.
    pub(super) fn open(path: &[u16]) -> Result<super::Decoder, i32> {
        unsafe {
            let mut attributes = None;
            MFCreateAttributes(&mut attributes, 1).map_err(code)?;
            let attributes = attributes.ok_or(INVALID)?;
            let events = Arc::new(ReaderEvents::default());
            attributes
                .SetUnknown(&MF_SOURCE_READER_ASYNC_CALLBACK, &events.callback())
                .map_err(code)?;
            let reader =
                MFCreateSourceReaderFromURL(PCWSTR(path.as_ptr()), &attributes).map_err(code)?;
            reader
                .SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS.0 as u32, false)
                .map_err(code)?;
            reader.SetStreamSelection(AUDIO, true).map_err(code)?;
            let native = reader.GetNativeMediaType(AUDIO, 0).map_err(code)?;
            if let Some(overlap) = super::wma::Overlap::from_media_type(&native)? {
                reader
                    .SetCurrentMediaType(AUDIO, None, &native)
                    .map_err(code)?;
                return super::wma::Wma::new(reader, events, native, overlap)
                    .map(|wma| super::Decoder::Wma(Box::new(wma)));
            }
            let output = MFCreateMediaType().map_err(code)?;
            output
                .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)
                .map_err(code)?;
            output
                .SetGUID(&MF_MT_SUBTYPE, &MFAudioFormat_Float)
                .map_err(code)?;
            reader
                .SetCurrentMediaType(AUDIO, None, &output)
                .map_err(code)?;
            let actual = reader.GetCurrentMediaType(AUDIO).map_err(code)?;
            let duration = reader
                .GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE.0 as u32, &MF_PD_DURATION)
                .map_err(code)?;
            let info = AudioInfo {
                sample_rate: actual
                    .GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)
                    .map_err(code)?,
                channels: actual.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS).map_err(code)?,
                channel_mask: actual.GetUINT32(&MF_MT_AUDIO_CHANNEL_MASK).unwrap_or(0),
                reserved: 0,
                duration: PropVariantToInt64(&duration).map_err(code)?,
                total_frames: -1,
            };
            validate(&actual, &info)?;
            Ok(super::Decoder::Source(Self {
                reader,
                events,
                info,
                pending: None,
                resume: 0,
                reset: false,
                eof: false,
            }))
        }
    }

    // 탐색 뒤 선행 표본을 버리고 요청 위치부터 채널 프레임 단위로 반환합니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        let result = self.read_inner(seek, maximum, output, cancel);
        if result.is_err() {
            self.reset = true;
            self.pending = None;
        }
        result
    }

    // 남은 디코딩 청크를 재사용하고 취소 뒤에는 마지막 확정 위치부터 다시 탐색합니다.
    fn read_inner(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        check(cancel)?;
        let target = seek.or_else(|| self.reset.then_some(self.resume));
        if let Some(frame) = target {
            if frame < 0 {
                return Err(INVALID);
            }
            self.pending = None;
            let ticks =
                i64::try_from(i128::from(frame) * 10_000_000 / i128::from(self.info.sample_rate))
                    .map_err(|_| INVALID)?;
            unsafe {
                self.reader
                    .SetCurrentPosition(&GUID::zeroed(), &PROPVARIANT::from(ticks))
                    .map_err(code)?;
            }
            self.eof = false;
            self.reset = false;
            self.resume = frame;
        }
        loop {
            check(cancel)?;
            if let Some(pending) = &mut self.pending {
                let frames = maximum.min(pending.frames - pending.consumed);
                let start = pending.start + pending.consumed as i64;
                let channels = self.info.channels as usize;
                resize(output, frames * channels)?;
                let mut pointer = std::ptr::null_mut();
                let mut bytes = 0;
                unsafe {
                    pending
                        .buffer
                        .Lock(&mut pointer, None, Some(&mut bytes))
                        .map_err(code)?;
                }
                let locked = Locked(&pending.buffer);
                let offset = pending.consumed * channels * 4;
                let length = output.len() * 4;
                if pointer.is_null() || bytes > MAX_PCM_BYTES || offset + length > bytes as usize {
                    return Err(INVALID);
                }
                let input = unsafe { std::slice::from_raw_parts(pointer.add(offset), length) };
                for (index, (value, destination)) in input
                    .as_chunks::<4>()
                    .0
                    .iter()
                    .zip(output.iter_mut())
                    .enumerate()
                {
                    if index.is_multiple_of(4096) {
                        check(cancel)?;
                    }
                    *destination = f32::from_le_bytes(*value);
                }
                drop(locked);
                pending.consumed += frames;
                if pending.consumed == pending.frames {
                    self.pending = None;
                }
                self.resume = start + frames as i64;
                return Ok(BlockInfo {
                    start_frame: start,
                    frames: frames as u32,
                    reserved: 0,
                });
            }
            if self.eof {
                output.clear();
                return Ok(BlockInfo {
                    start_frame: self.resume,
                    frames: 0,
                    reserved: 0,
                });
            }
            let completion = self.events.next(&self.reader, AUDIO, cancel)?;
            if completion.flags & MF_SOURCE_READERF_ERROR.0 as u32 != 0 {
                return Err(INVALID);
            }
            if completion.flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED.0 as u32 != 0 {
                let changed = unsafe { self.reader.GetCurrentMediaType(AUDIO) }.map_err(code)?;
                validate(&changed, &self.info)?;
            }
            self.eof = completion.flags & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0;
            if let Some(sample) = completion.sample {
                let buffer = unsafe { sample.0.ConvertToContiguousBuffer() }.map_err(code)?;
                let length = unsafe { buffer.GetCurrentLength() }.map_err(code)?;
                let frame_bytes = self.info.channels * 4;
                if length > MAX_PCM_BYTES || !length.is_multiple_of(frame_bytes) {
                    return Err(INVALID);
                }
                let frames = (length / frame_bytes) as usize;
                let position = i128::from(completion.timestamp) * i128::from(self.info.sample_rate);
                let start = i64::try_from(
                    (position + if position < 0 { -5_000_000 } else { 5_000_000 }) / 10_000_000,
                )
                .map_err(|_| INVALID)?;
                let end = start.checked_add(frames as i64).ok_or(INVALID)?;
                let first = target.unwrap_or(0).max(0);
                if end <= first {
                    continue;
                }
                let consumed = (first - start).max(0) as usize;
                if frames > consumed {
                    self.pending = Some(Pending {
                        buffer,
                        start,
                        frames,
                        consumed,
                    });
                }
            }
        }
    }
}

// 압축 해제 과정에서 채널·표본률이 바뀌면 잘못된 시간축으로 계속 읽지 않습니다.
fn validate(format: &IMFMediaType, info: &AudioInfo) -> Result<(), i32> {
    unsafe {
        if !(1..=64).contains(&info.channels)
            || !(1000..=768000).contains(&info.sample_rate)
            || info.duration < 0
            || format.GetGUID(&MF_MT_SUBTYPE).map_err(code)? != MFAudioFormat_Float
            || format
                .GetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE)
                .map_err(code)?
                != 32
            || format
                .GetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT)
                .map_err(code)?
                != info.channels * 4
            || format.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS).map_err(code)? != info.channels
            || format
                .GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)
                .map_err(code)?
                != info.sample_rate
        {
            return Err(INVALID);
        }
    }
    Ok(())
}

struct Locked<'a>(&'a IMFMediaBuffer);
impl Drop for Locked<'_> {
    // 실패·취소 중에도 디코더 버퍼의 잠금을 반드시 돌려줍니다.
    fn drop(&mut self) {
        unsafe {
            let _ = self.0.Unlock();
        }
    }
}
// 운영체제 디코더의 HRESULT를 변경하지 않고 호출자에게 전달합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}
