use super::{AudioInfo, BlockInfo, check, resize, transform::AudioTransform};
use crate::{ALLOCATION, INVALID, media::async_reader::ReaderEvents};
use std::sync::{Arc, atomic::AtomicBool};
use windows::{
    Win32::{
        Media::MediaFoundation::*,
        System::Com::StructuredStorage::{PROPVARIANT, PropVariantToInt64},
    },
    core::GUID,
};

const AUDIO: u32 = MF_SOURCE_READER_FIRST_AUDIO_STREAM.0 as u32;
const ENCODE_EXPONENT_VLC: u16 = 0x0001;

pub(super) struct Overlap {
    frames: u32,
    block_bytes: u32,
}

impl Overlap {
    // WMA v2 부가정보에서 비트 저장소·가변 블록이 없는 독립 압축 블록만 선택합니다.
    pub(super) fn from_media_type(native: &IMFMediaType) -> Result<Option<Self>, i32> {
        unsafe {
            if native.GetGUID(&MF_MT_SUBTYPE).map_err(code)? != MFAudioFormat_WMAudioV8 {
                return Ok(None);
            }
            let mut extra = [0u8; 10];
            let mut size = 0;
            if native
                .GetBlob(&MF_MT_USER_DATA, &mut extra, Some(&mut size))
                .is_err()
                || size as usize != extra.len()
            {
                return Ok(None);
            }
            let options = u16::from_le_bytes([extra[4], extra[5]]);
            let channels = native.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS).map_err(code)?;
            let rate = native
                .GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)
                .map_err(code)?;
            if options & !ENCODE_EXPONENT_VLC != 0 || !(1..=2).contains(&channels) || rate == 0 {
                return Ok(None);
            }
            let frames = match rate {
                0..=16000 => 512,
                16001..=22050 => 1024,
                _ => 2048,
            };
            let block_bytes = native
                .GetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT)
                .map_err(code)?;
            let samples_per_block = u32::from_le_bytes(extra[..4].try_into().map_err(|_| INVALID)?);
            let superblock_bytes = u32::from_le_bytes(extra[6..].try_into().map_err(|_| INVALID)?);
            if !(1..=u32::from(u16::MAX)).contains(&block_bytes)
                || (samples_per_block != 0 && samples_per_block != frames)
                || (superblock_bytes != 0 && superblock_bytes != block_bytes)
            {
                return Ok(None);
            }
            Ok(Some(Self {
                frames,
                block_bytes,
            }))
        }
    }
}

pub(super) struct Wma {
    reader: IMFSourceReader,
    events: Arc<ReaderEvents>,
    decoder: AudioTransform,
    pub info: AudioInfo,
    overlap: Overlap,
    input_frames: u64,
    next_packet_time: i64,
    position: u64,
    decoded: u64,
    cached_start: u64,
    pcm: Vec<f32>,
    eof: bool,
    draining: bool,
    active: bool,
}

impl Wma {
    // 고정 블록 WMA v2의 형식과 실제 출력 개수를 원본 표본 좌표에서 관리합니다.
    pub(super) fn new(
        reader: IMFSourceReader,
        events: Arc<ReaderEvents>,
        native: IMFMediaType,
        overlap: Overlap,
    ) -> Result<Self, i32> {
        let info = unsafe {
            let duration = reader
                .GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE.0 as u32, &MF_PD_DURATION)
                .map_err(code)?;
            AudioInfo {
                sample_rate: native
                    .GetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND)
                    .map_err(code)?,
                channels: native.GetUINT32(&MF_MT_AUDIO_NUM_CHANNELS).map_err(code)?,
                channel_mask: native.GetUINT32(&MF_MT_AUDIO_CHANNEL_MASK).unwrap_or(0),
                reserved: 0,
                duration: PropVariantToInt64(&duration).map_err(code)?,
                total_frames: -1,
            }
        };
        let decoder = AudioTransform::wma(&native)?;
        Ok(Self {
            reader,
            events,
            decoder,
            info,
            overlap,
            input_frames: 0,
            next_packet_time: 0,
            position: 0,
            decoded: 0,
            cached_start: 0,
            pcm: Vec::new(),
            eof: false,
            draining: false,
            active: true,
        })
    }

    // 패킷 읽기나 디코딩이 취소되면 다음 요청이 일관된 초기 상태를 복원하게 합니다.
    pub(super) fn read(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        let result = self.read_inner(seek, maximum, output, cancel);
        if result.is_err() {
            self.active = false;
            self.pcm.clear();
        }
        result
    }

    // ASF 밀리초 시각 대신 실제 해독 표본 수로 연속 위치와 요청 범위를 계산합니다.
    fn read_inner(
        &mut self,
        seek: Option<i64>,
        maximum: usize,
        output: &mut Vec<f32>,
        cancel: &AtomicBool,
    ) -> Result<BlockInfo, i32> {
        check(cancel)?;
        if seek.is_some_and(|frame| frame < 0) {
            return Err(INVALID);
        }
        let target = seek.map_or(self.position, |frame| frame as u64);
        let skip = u64::from(self.overlap.frames);
        let raw = target.checked_add(skip).ok_or(INVALID)?;
        if !self.active || raw < self.cached_start {
            self.restart()?;
        }
        let channels = self.info.channels as usize;
        resize(output, maximum.checked_mul(channels).ok_or(INVALID)?)?;
        let mut copied = 0;
        while copied < maximum
            && self.obtain(raw.checked_add(copied as u64).ok_or(INVALID)?, cancel)?
        {
            let offset = (raw + copied as u64 - self.cached_start) as usize;
            let count = (maximum - copied).min(self.pcm.len() / channels - offset);
            output[copied * channels..(copied + count) * channels]
                .copy_from_slice(&self.pcm[offset * channels..(offset + count) * channels]);
            copied += count;
        }
        output.truncate(copied * channels);
        let start = if copied == 0 {
            target.min(self.decoded.saturating_sub(skip))
        } else {
            target
        };
        self.position = start + copied as u64;
        Ok(BlockInfo {
            start_frame: i64::try_from(start).map_err(|_| INVALID)?,
            frames: copied as u32,
            reserved: 0,
        })
    }

    // 뒤로 탐색하거나 취소에서 복구할 때 새 해독기로 겹침과 잡음 생성 상태를 초기화합니다.
    fn restart(&mut self) -> Result<(), i32> {
        unsafe {
            self.reader
                .SetCurrentPosition(&GUID::zeroed(), &PROPVARIANT::from(0i64))
        }
        .map_err(code)?;
        let native = unsafe { self.reader.GetCurrentMediaType(AUDIO) }.map_err(code)?;
        self.decoder = AudioTransform::wma(&native)?;
        self.pcm.clear();
        self.input_frames = 0;
        self.next_packet_time = 0;
        self.decoded = 0;
        self.cached_start = 0;
        self.eof = false;
        self.draining = false;
        self.active = true;
        Ok(())
    }

    // 완전한 고정 블록 개수를 세고 마지막 압축 블록의 다음 입력 시각을 계산합니다.
    fn push_sample(
        &mut self,
        sample: &IMFSample,
        timestamp: i64,
        cancel: &AtomicBool,
    ) -> Result<(), i32> {
        let bytes = unsafe { sample.GetTotalLength() }.map_err(code)?;
        if bytes == 0 || !bytes.is_multiple_of(self.overlap.block_bytes) {
            return Err(INVALID);
        }
        let frames = u64::from(bytes / self.overlap.block_bytes) * u64::from(self.overlap.frames);
        self.input_frames = self.input_frames.checked_add(frames).ok_or(INVALID)?;
        let duration =
            i64::try_from(i128::from(frames) * 10_000_000 / i128::from(self.info.sample_rate))
                .map_err(|_| INVALID)?;
        self.next_packet_time = timestamp.checked_add(duration).ok_or(INVALID)?;
        self.decoder.push_sample(sample, cancel)
    }

    // 부호화 채널이 없는 고정 블록을 한 번 디코딩해 마지막 프레임의 겹침 표본을 얻습니다.
    fn drain(&mut self, cancel: &AtomicBool) -> Result<(), i32> {
        if self.decoded
            > self
                .input_frames
                .saturating_sub(u64::from(self.overlap.frames))
        {
            return Err(INVALID);
        }
        if self.input_frames != 0 {
            let mut block = Vec::new();
            let bytes = self.overlap.block_bytes as usize;
            block.try_reserve_exact(bytes).map_err(|_| ALLOCATION)?;
            block.resize(bytes, 0);
            self.decoder.push(
                &block,
                self.next_packet_time,
                self.overlap.frames,
                false,
                cancel,
            )?;
        }
        self.decoder.drain()?;
        self.draining = true;
        Ok(())
    }

    // 한 출력 청크를 유지하며 목표 표본까지 읽고 끝에서 압축 블록과 출력 길이를 대조합니다.
    fn obtain(&mut self, target: u64, cancel: &AtomicBool) -> Result<bool, i32> {
        let channels = self.info.channels as usize;
        loop {
            check(cancel)?;
            if target >= self.cached_start
                && target < self.cached_start + (self.pcm.len() / channels) as u64
            {
                return Ok(true);
            }
            if self.decoder.pop(&mut self.pcm, cancel)?.is_some() {
                self.cached_start = self.decoded;
                self.decoded = self
                    .decoded
                    .checked_add((self.pcm.len() / channels) as u64)
                    .filter(|&frames| frames <= self.input_frames)
                    .ok_or(INVALID)?;
                continue;
            }
            if self.draining {
                return if self.decoded == self.input_frames {
                    Ok(false)
                } else {
                    Err(INVALID)
                };
            }
            if self.eof {
                self.drain(cancel)?;
                continue;
            }
            let completion = self.events.next(&self.reader, AUDIO, cancel)?;
            if completion.flags
                & (MF_SOURCE_READERF_ERROR.0 | MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED.0) as u32
                != 0
            {
                return Err(INVALID);
            }
            self.eof = completion.flags & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0;
            if let Some(sample) = completion.sample {
                self.push_sample(&sample.0, completion.timestamp, cancel)?;
            }
        }
    }
}

// Windows 해독기의 원래 오류 코드를 호출자에게 전달합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}
