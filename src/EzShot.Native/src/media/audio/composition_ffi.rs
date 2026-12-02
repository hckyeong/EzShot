use super::super::{path_copy, valid, wait};
use super::composition::{ClipSpec, render, samples};
use crate::{ALLOCATION, Cancel, INVALID, PANIC, boundary, check_cancel};
use std::sync::{Arc, atomic::AtomicBool, mpsc};

#[repr(C)]
pub struct AudioClip {
    pub path: *const u16,
    pub path_length: usize,
    pub source_in: i64,
    pub source_out: i64,
    pub audio_offset: i64,
    pub start: i64,
    pub end: i64,
    pub speed: f64,
}

// 호출자 계획을 복사하고 전용 스레드에서 원본 읽기부터 최종 WAV 기록까지 수행합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_audio_composition_render(
    clips: *const AudioClip,
    count: usize,
    duration: i64,
    output: *const u16,
    output_length: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    unsafe {
        ezshot_audio_composition_render_options(
            clips,
            count,
            duration,
            output,
            output_length,
            1,
            cancel,
            context,
        )
    }
}

// 기존 타임라인 음량 제한과 단일 영상의 원래 음량 보존을 명시적으로 구분합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_audio_composition_render_options(
    clips: *const AudioClip,
    count: usize,
    duration: i64,
    output: *const u16,
    output_length: usize,
    limiter: u32,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        if limiter > 1
            || !valid(clips)
            || !(1..=100000).contains(&count)
            || (clips as usize)
                .checked_add(count * std::mem::size_of::<AudioClip>())
                .is_none()
            || !valid(output)
            || !(1..=32767).contains(&output_length)
            || (output as usize).checked_add(output_length * 2).is_none()
        {
            return Err(INVALID);
        }
        let total = samples(duration, 48000)?;
        if total == 0 {
            return Err(INVALID);
        }
        let words = unsafe { std::slice::from_raw_parts(output, output_length) };
        if words.contains(&0) {
            return Err(INVALID);
        }
        let output = std::path::PathBuf::from(String::from_utf16(words).map_err(|_| INVALID)?);
        if !output.is_absolute() {
            return Err(INVALID);
        }
        let input = unsafe { std::slice::from_raw_parts(clips, count) };
        let mut specs = Vec::new();
        specs.try_reserve_exact(count).map_err(|_| ALLOCATION)?;
        for clip in input {
            check_cancel(cancel, context)?;
            if clip.source_in < 0
                || clip.source_out <= clip.source_in
                || clip.start < 0
                || clip.end <= clip.start
                || clip.end > duration
                || !clip.speed.is_finite()
                || clip.speed <= 0.0
                || clip.path_length > 32767
                || (clip.path as usize)
                    .checked_add(clip.path_length * 2)
                    .is_none()
            {
                return Err(INVALID);
            }
            specs.push(ClipSpec {
                path: unsafe { path_copy(clip.path, clip.path_length)? },
                source_start: clip
                    .source_in
                    .checked_sub(clip.audio_offset)
                    .ok_or(INVALID)?,
                source_duration: clip.source_out - clip.source_in,
                start: samples(clip.start, 48000)?,
                end: samples(clip.end, 48000)?,
                speed: clip.speed,
            });
        }
        let cancelled = Arc::new(AtomicBool::new(false));
        let worker_cancel = cancelled.clone();
        let (reply, response) = mpsc::sync_channel(1);
        let thread = std::thread::Builder::new()
            .name("EzShot 오디오 합성".into())
            .spawn(move || {
                let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                    render(specs, total, output, limiter != 0, &worker_cancel)
                }))
                .unwrap_or(Err(PANIC));
                let _ = reply.send(result);
            })
            .map_err(|_| ALLOCATION)?;
        let result = wait(response, &cancelled, cancel, context);
        thread.join().map_err(|_| PANIC)?;
        result
    })
}
