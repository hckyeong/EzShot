use super::Settings;
use crate::{INVALID, media::audio::wave::Wave};
use std::sync::atomic::{AtomicBool, Ordering};
use windows::Win32::Media::MediaFoundation::*;
use windows::core::{GUID, PCWSTR};

struct Output {
    writer: Option<IMFSinkWriter>,
    sink: IMFMediaSink,
    stream: IMFByteStream,
}
impl Drop for Output {
    // 정상 완료·준비 실패·취소 모두에서 인코더를 먼저 해제한 뒤 파일을 닫습니다.
    fn drop(&mut self) {
        unsafe {
            self.writer.take();
            let _ = self.sink.Shutdown();
            let _ = self.stream.Close();
        }
    }
}

pub(super) struct Encoder {
    output: Output,
    settings: Settings,
    video_id: u32,
    audio_id: Option<u32>,
    audio: Option<Wave>,
    audio_buffer: Vec<f32>,
    audio_eof: bool,
    frame: u64,
    audio_frame: u64,
    failed: bool,
}

// 미디어 API 오류를 원래 HRESULT로 보존합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}

// 누적 프레임 위치에서 시간을 직접 계산해 소수 FPS 반올림 오차가 쌓이지 않게 합니다.
pub(crate) fn clock(frame: u64, numerator: u32, denominator: u32) -> Result<i64, i32> {
    i64::try_from(
        (u128::from(frame) * 10_000_000 * u128::from(denominator) + u128::from(numerator) / 2)
            / u128::from(numerator),
    )
    .map_err(|_| INVALID)
}

// 출력 영상과 NV12 입력의 공통 크기·FPS·색상 정보를 설정합니다.
pub(crate) fn video_type(settings: Settings, encoded: bool) -> Result<IMFMediaType, i32> {
    unsafe {
        let media = MFCreateMediaType().map_err(code)?;
        media
            .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)
            .map_err(code)?;
        media
            .SetGUID(
                &MF_MT_SUBTYPE,
                if encoded {
                    &MFVideoFormat_H264
                } else {
                    &MFVideoFormat_NV12
                },
            )
            .map_err(code)?;
        media
            .SetUINT64(
                &MF_MT_FRAME_SIZE,
                (u64::from(settings.width) << 32) | u64::from(settings.height),
            )
            .map_err(code)?;
        media
            .SetUINT64(
                &MF_MT_FRAME_RATE,
                (u64::from(settings.numerator) << 32) | u64::from(settings.denominator),
            )
            .map_err(code)?;
        media
            .SetUINT64(&MF_MT_PIXEL_ASPECT_RATIO, (1u64 << 32) | 1)
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32)
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT601.0 as u32)
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235.0 as u32)
            .map_err(code)?;
        if encoded {
            media
                .SetUINT32(&MF_MT_AVG_BITRATE, settings.bitrate)
                .map_err(code)?;
        } else {
            media
                .SetUINT32(&MF_MT_DEFAULT_STRIDE, settings.width)
                .map_err(code)?;
        }
        Ok(media)
    }
}

// 완성된 48kHz 스테레오 PCM과 호출자가 지정한 AAC 비트레이트를 설정합니다.
fn audio_type(encoded: bool, bitrate: u32) -> Result<IMFMediaType, i32> {
    unsafe {
        let media = MFCreateMediaType().map_err(code)?;
        media
            .SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)
            .map_err(code)?;
        media
            .SetGUID(
                &MF_MT_SUBTYPE,
                if encoded {
                    &MFAudioFormat_AAC
                } else {
                    &MFAudioFormat_PCM
                },
            )
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, 2)
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, 48000)
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, 16)
            .map_err(code)?;
        media
            .SetUINT32(
                &MF_MT_AUDIO_AVG_BYTES_PER_SECOND,
                if encoded {
                    if bitrate == 0 { 24000 } else { bitrate / 8 }
                } else {
                    192000
                },
            )
            .map_err(code)?;
        media
            .SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, if encoded { 1 } else { 4 })
            .map_err(code)?;
        if encoded {
            media.SetUINT32(&MF_MT_AAC_PAYLOAD_TYPE, 0).map_err(code)?;
        }
        Ok(media)
    }
}

struct Locked<'a>(&'a IMFMediaBuffer);
// 기록기는 스트림 식별자가 아닌 0 기반 색인을 받으므로 실제 미디어 종류로 색인을 찾습니다.
fn stream_index(sink: &IMFMediaSink, major: GUID) -> Result<u32, i32> {
    unsafe {
        for index in 0..sink.GetStreamSinkCount().map_err(code)? {
            if sink
                .GetStreamSinkByIndex(index)
                .map_err(code)?
                .GetMediaTypeHandler()
                .map_err(code)?
                .GetMajorType()
                .map_err(code)?
                == major
            {
                return Ok(index);
            }
        }
    }
    Err(INVALID)
}

impl Drop for Locked<'_> {
    // 픽셀 변환이 실패해도 운영체제 버퍼의 잠금을 반환합니다.
    fn drop(&mut self) {
        let _ = unsafe { self.0.Unlock() };
    }
}

// 운영체제 소유 버퍼에 한 번만 쓰고 유효한 시작·길이를 가진 표본을 만듭니다.
pub(crate) fn sample(
    length: usize,
    start: i64,
    end: i64,
    fill: impl FnOnce(&mut [u8]) -> Result<(), i32>,
) -> Result<IMFSample, i32> {
    unsafe {
        if end <= start {
            return Err(INVALID);
        }
        let buffer =
            MFCreateMemoryBuffer(u32::try_from(length).map_err(|_| INVALID)?).map_err(code)?;
        let mut pointer = std::ptr::null_mut();
        buffer.Lock(&mut pointer, None, None).map_err(code)?;
        let locked = Locked(&buffer);
        if pointer.is_null() {
            return Err(INVALID);
        }
        fill(std::slice::from_raw_parts_mut(pointer, length))?;
        drop(locked);
        buffer.SetCurrentLength(length as u32).map_err(code)?;
        let sample = MFCreateSample().map_err(code)?;
        sample.AddBuffer(&buffer).map_err(code)?;
        sample.SetSampleTime(start).map_err(code)?;
        sample.SetSampleDuration(end - start).map_err(code)?;
        Ok(sample)
    }
}

impl Encoder {
    // 새 MP4와 H.264/AAC 스트림을 준비하고 기존 프록시와 같은 소프트웨어 인코더를 사용합니다.
    pub(super) fn new(
        settings: Settings,
        path: &[u16],
        audio_path: Option<&[u16]>,
        cancel: &AtomicBool,
    ) -> Result<Self, i32> {
        unsafe {
            let audio = if let Some(path) = audio_path {
                let text = String::from_utf16(&path[..path.len() - 1]).map_err(|_| INVALID)?;
                let wave = Wave::open(std::path::Path::new(&text), cancel)
                    .map_err(crate::media::packet_decoder::container_code)?
                    .ok_or(INVALID)?;
                if wave.info.sample_rate != 48000 || wave.info.channels != 2 {
                    return Err(INVALID);
                }
                Some(wave)
            } else {
                None
            };
            let video = video_type(settings, true)?;
            let audio_format = if audio.is_some() {
                Some(audio_type(true, settings.audio_bitrate)?)
            } else {
                None
            };
            let stream = MFCreateFile(
                MF_ACCESSMODE_READWRITE,
                MF_OPENMODE_FAIL_IF_EXIST,
                MF_FILEFLAGS_NONE,
                PCWSTR(path.as_ptr()),
            )
            .map_err(code)?;
            let sink =
                MFCreateMPEG4MediaSink(&stream, &video, audio_format.as_ref()).map_err(code)?;
            let mut output = Output {
                writer: None,
                sink,
                stream,
            };
            let mut attributes = None;
            MFCreateAttributes(&mut attributes, 2).map_err(code)?;
            let attributes = attributes.ok_or(INVALID)?;
            attributes
                .SetUINT32(&MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 0)
                .map_err(code)?;
            // 입력 제한을 유지해 긴 출력에서 미처리 프레임이 메모리에 계속 쌓이지 않게 합니다.
            attributes
                .SetUINT32(&MF_SINK_WRITER_DISABLE_THROTTLING, 0)
                .map_err(code)?;
            let writer =
                MFCreateSinkWriterFromMediaSink(&output.sink, &attributes).map_err(code)?;
            output.writer = Some(writer);
            let writer = output.writer.as_ref().ok_or(INVALID)?;
            let video_id = stream_index(&output.sink, MFMediaType_Video)?;
            writer
                .SetInputMediaType(video_id, &video_type(settings, false)?, None)
                .map_err(code)?;
            let audio_id = if audio.is_some() {
                let id = stream_index(&output.sink, MFMediaType_Audio)?;
                writer
                    .SetInputMediaType(id, &audio_type(false, settings.audio_bitrate)?, None)
                    .map_err(code)?;
                Some(id)
            } else {
                None
            };
            writer.BeginWriting().map_err(code)?;
            Ok(Self {
                output,
                settings,
                video_id,
                audio_id,
                audio,
                audio_buffer: Vec::new(),
                audio_eof: false,
                frame: 0,
                audio_frame: 0,
                failed: false,
            })
        }
    }

    // 한 영상 프레임과 해당 시간까지의 소리를 기록하고 중간 실패는 완료를 금지합니다.
    pub(super) fn write(&mut self, pixels: &[u8], cancel: &AtomicBool) -> Result<(), i32> {
        if self.failed || self.frame >= self.settings.frames {
            return Err(INVALID);
        }
        let result = self.write_inner(pixels, cancel);
        if result.is_err() {
            self.failed = true;
        }
        result
    }

    // BGRA를 NV12로 변환해 인코더에 보내고 오디오를 작은 청크로 교차 기록합니다.
    fn write_inner(&mut self, pixels: &[u8], cancel: &AtomicBool) -> Result<(), i32> {
        unsafe {
            if cancel.load(Ordering::Relaxed) {
                return Err(crate::CANCELLED);
            }
            let start = clock(
                self.frame,
                self.settings.numerator,
                self.settings.denominator,
            )?;
            let end = clock(
                self.frame + 1,
                self.settings.numerator,
                self.settings.denominator,
            )?;
            let length = self.settings.width as usize * self.settings.height as usize * 3 / 2;
            let frame = sample(length, start, end, |buffer| {
                super::color::nv12(
                    pixels,
                    self.settings.width as usize,
                    self.settings.height as usize,
                    buffer,
                    cancel,
                )
            })?;
            self.output
                .writer
                .as_ref()
                .ok_or(INVALID)?
                .WriteSample(self.video_id, &frame)
                .map_err(code)?;
            let samples =
                (u128::from(self.frame + 1) * u128::from(self.settings.denominator) * 48000
                    + u128::from(self.settings.numerator) / 2)
                    / u128::from(self.settings.numerator);
            self.write_audio(u64::try_from(samples).map_err(|_| INVALID)?, cancel)?;
            self.frame += 1;
            Ok(())
        }
    }

    // 마지막 영상 시간보다 짧은 오디오는 무음으로 채우고 긴 오디오는 출력 경계에서 자릅니다.
    fn write_audio(&mut self, end: u64, cancel: &AtomicBool) -> Result<(), i32> {
        unsafe {
            let Some(id) = self.audio_id else {
                return Ok(());
            };
            while self.audio_frame < end {
                if cancel.load(Ordering::Relaxed) {
                    return Err(crate::CANCELLED);
                }
                let count = (end - self.audio_frame).min(4096) as usize;
                let read = if self.audio_eof {
                    0
                } else {
                    self.audio
                        .as_mut()
                        .ok_or(INVALID)?
                        .read(None, count, &mut self.audio_buffer, cancel)?
                        .frames as usize
                };
                if read == 0 {
                    self.audio_eof = true;
                }
                let frames = if self.audio_eof { count } else { read };
                let start = clock(self.audio_frame, 48000, 1)?;
                let end = clock(self.audio_frame + frames as u64, 48000, 1)?;
                let audio = sample(frames * 4, start, end, |bytes| {
                    if self.audio_eof {
                        bytes.fill(0);
                    } else {
                        for (value, bytes) in
                            self.audio_buffer.iter().zip(bytes.as_chunks_mut::<2>().0)
                        {
                            if !value.is_finite() {
                                return Err(INVALID);
                            }
                            let pcm =
                                (value * 32768.0).round_ties_even().clamp(-32768.0, 32767.0) as i16;
                            bytes.copy_from_slice(&pcm.to_le_bytes());
                        }
                    }
                    Ok(())
                })?;
                self.output
                    .writer
                    .as_ref()
                    .ok_or(INVALID)?
                    .WriteSample(id, &audio)
                    .map_err(code)?;
                self.audio_frame += frames as u64;
            }
            Ok(())
        }
    }

    // 약속한 모든 프레임을 받았을 때만 인코더를 배출하고 MP4 인덱스를 확정합니다.
    pub(super) fn finish(&mut self, cancel: &AtomicBool) -> Result<(), i32> {
        unsafe {
            if self.failed || self.frame != self.settings.frames {
                return Err(INVALID);
            }
            if cancel.load(Ordering::Relaxed) {
                return Err(crate::CANCELLED);
            }
            let writer = self.output.writer.as_ref().ok_or(INVALID)?;
            writer.NotifyEndOfSegment(self.video_id).map_err(code)?;
            if let Some(id) = self.audio_id {
                writer.NotifyEndOfSegment(id).map_err(code)?;
            }
            writer.Finalize().map_err(code)?;
            if cancel.load(Ordering::Relaxed) {
                return Err(crate::CANCELLED);
            }
            Ok(())
        }
    }
}
