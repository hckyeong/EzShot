use super::{composition, encode, path_copy, valid};
use crate::{ALLOCATION, Cancel, INVALID, boundary, check_cancel};
use std::path::PathBuf;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Settings {
    width: u32,
    height: u32,
    numerator: u32,
    denominator: u32,
    bitrate: u32,
    audio_bitrate: u32,
    format: u32,
    colors: u32,
    start: i64,
    end: i64,
    speed: f64,
}
#[repr(C)]
#[derive(Default)]
pub struct Outcome {
    frames: u64,
    duration: i64,
    width: u32,
    height: u32,
}
type Progress = Option<extern "C" fn(i64, u64, u64, usize) -> i32>;

impl Settings {
    // 출력 격자·배속·선택 구간을 확인하고 정수 프레임 수와 실제 출력 길이를 계산합니다.
    fn outcome(self) -> Result<Outcome, i32> {
        if !(1..=8192).contains(&self.width)
            || !(1..=8192).contains(&self.height)
            || self.numerator == 0
            || self.denominator == 0
            || self.format > 1
            || self.numerator as u64 > self.denominator as u64 * 240
            || self.numerator < self.denominator
            || self.start < 0
            || self.end <= self.start
            || !self.speed.is_finite()
            || self.speed <= 0.0
            || (self.format == 0 && self.bitrate == 0)
            || (self.format == 1 && !(2..=256).contains(&self.colors))
        {
            return Err(INVALID);
        }
        let frames = (((self.end - self.start) as f64 / 10_000_000.0 / self.speed)
            * self.numerator as f64
            / self.denominator as f64)
            .round();
        if !frames.is_finite() || frames < 1.0 || frames >= i64::MAX as f64 {
            return Err(INVALID);
        }
        let frames = frames as u64;
        Ok(Outcome {
            frames,
            duration: encode::sink::clock(frames, self.numerator, self.denominator)?,
            width: if self.format == 0 {
                self.width.div_ceil(2) * 2
            } else {
                self.width
            },
            height: if self.format == 0 {
                self.height.div_ceil(2) * 2
            } else {
                self.height
            },
        })
    }
}

// 출력 경로는 절대 UTF-16 경로만 복사하며 기존 파일 덮어쓰기는 기록기에서 거부합니다.
unsafe fn output_path(pointer: *const u16, length: usize) -> Result<PathBuf, i32> {
    if !valid(pointer)
        || !(1..=32767).contains(&length)
        || (pointer as usize).checked_add(length * 2).is_none()
    {
        return Err(INVALID);
    }
    let words = unsafe { std::slice::from_raw_parts(pointer, length) };
    if words.contains(&0) {
        return Err(INVALID);
    }
    let path = PathBuf::from(String::from_utf16(words).map_err(|_| INVALID)?);
    if !path.is_absolute() {
        return Err(INVALID);
    }
    Ok(path)
}

// 합성기와 출력 버퍼를 재사용하며 디코딩부터 MP4·GIF 저장까지 프레임 순회를 Rust가 소유합니다.
fn render(
    settings: Settings,
    input: Vec<u16>,
    output: PathBuf,
    audio: Option<Vec<u16>>,
    progress: Progress,
    cancel: Cancel,
    context: usize,
) -> Result<Outcome, i32> {
    let outcome = settings.outcome()?;
    if output.exists() {
        return Err(0x80070050u32 as i32);
    }
    let scene = composition::Composition::single(
        composition::Settings {
            width: outcome.width,
            height: outcome.height,
            stride: outcome.width * 4,
            fps_numerator: settings.numerator,
            fps_denominator: settings.denominator,
            background_argb: 0xff000000,
            bounds_x: 0.0,
            bounds_y: 0.0,
            bounds_width: outcome.width as f64,
            bounds_height: outcome.height as f64,
        },
        input,
        composition::VideoLayer {
            source: 0,
            stretch: 1,
            start_frame: 0,
            end_frame: outcome.frames as i64,
            origin_ticks: settings.start as f64,
            speed: settings.speed,
            x: 0.0,
            y: 0.0,
            width: settings.width as f64,
            height: settings.height as f64,
            left: 0.0,
            top: 0.0,
            right: 1.0,
            bottom: 1.0,
        },
    )?;
    let length = outcome.width as usize * outcome.height as usize * 4;
    let mut pixels = Vec::new();
    pixels.try_reserve_exact(length).map_err(|_| ALLOCATION)?;
    pixels.resize(length, 0);
    if settings.format == 0 {
        use std::os::windows::ffi::OsStrExt;
        let output_wide = output.as_os_str().encode_wide().chain(Some(0)).collect();
        let writer = encode::Writer::open(
            encode::Settings {
                width: outcome.width,
                height: outcome.height,
                numerator: settings.numerator,
                denominator: settings.denominator,
                bitrate: settings.bitrate,
                audio_bitrate: settings.audio_bitrate,
                frames: outcome.frames,
            },
            output_wide,
            audio,
            cancel,
            context,
        )?;
        for frame in 0..outcome.frames {
            scene.render_frame(frame as i64, &mut pixels, cancel, context)?;
            writer.request(
                Some((pixels.as_ptr() as usize, pixels.len())),
                cancel,
                context,
            )?;
            report(
                progress,
                outcome.duration,
                frame + 1,
                outcome.frames,
                context,
            )?;
        }
        writer.request(None, cancel, context)?;
    } else {
        let writer = crate::gif::Writer::new(crate::gif::Settings {
            width: outcome.width,
            height: outcome.height,
            numerator: settings.numerator,
            denominator: settings.denominator,
            colors: settings.colors,
            reserve_transparent: 0,
            frames: outcome.frames,
        })?;
        for pass in 0..2 {
            if pass == 1 {
                writer.begin(output.to_str().ok_or(INVALID)?, cancel, context)?;
            }
            for frame in 0..outcome.frames {
                scene.render_frame(frame as i64, &mut pixels, cancel, context)?;
                if pass == 0 {
                    writer.analyze(&pixels, cancel, context)?;
                } else {
                    writer.write(&pixels, cancel, context)?;
                }
                report(
                    progress,
                    outcome.duration,
                    pass * outcome.frames + frame + 1,
                    outcome.frames * 2,
                    context,
                )?;
            }
        }
        writer.finish(cancel, context)?;
    }
    check_cancel(cancel, context)?;
    Ok(outcome)
}

// 진행률 콜백의 실패도 호출자에게 되돌리고 네이티브 자원을 먼저 정리합니다.
fn report(
    progress: Progress,
    duration: i64,
    completed: u64,
    total: u64,
    context: usize,
) -> Result<(), i32> {
    if let Some(callback) = progress {
        let code = callback(duration, completed, total, context);
        if code != 0 {
            return Err(code);
        }
    }
    Ok(())
}

// 파일을 열기 전에 오디오와 영상에서 공유할 출력 크기·정수 프레임 길이를 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_transcode_plan(
    settings: Settings,
    outcome: *mut Outcome,
) -> i32 {
    boundary(|| {
        if !valid(outcome) {
            return Err(INVALID);
        }
        unsafe {
            *outcome = settings.outcome()?;
        }
        Ok(())
    })
}

// 호출자는 하나의 작업과 취소 토큰만 전달하며 작업 반환 시 모든 원본·출력 핸들이 닫혀 있습니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_media_transcode(
    settings: Settings,
    input: *const u16,
    input_length: usize,
    output: *const u16,
    output_length: usize,
    audio: *const u16,
    audio_length: usize,
    progress: Progress,
    cancel: Cancel,
    context: usize,
    outcome: *mut Outcome,
) -> i32 {
    boundary(|| {
        check_cancel(cancel, context)?;
        settings.outcome()?;
        if !valid(outcome)
            || input_length > 32767
            || (input as usize).checked_add(input_length * 2).is_none()
            || audio_length > 32767
            || (audio as usize).checked_add(audio_length * 2).is_none()
        {
            return Err(INVALID);
        }
        let input = unsafe { path_copy(input, input_length)? };
        let output = unsafe { output_path(output, output_length)? };
        let audio = if audio_length == 0 {
            None
        } else {
            Some(unsafe { path_copy(audio, audio_length)? })
        };
        let result = render(settings, input, output, audio, progress, cancel, context)?;
        unsafe {
            *outcome = result;
        }
        Ok(())
    })
}
