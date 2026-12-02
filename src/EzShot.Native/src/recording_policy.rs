use crate::{
    INVALID, boundary, decimal::Decimal, placement_group::aligned, timeline_selection::Range,
};

const MINIMUM_TICKS: i64 = 1_000_000;
const ENCODERS: [i32; 4] = [1, 3, 2, 0];

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Profile {
    pub bitrate: i32,
    pub key_frames: i32,
    pub encoder: i32,
    pub rate_control: i32,
    pub max_bitrate: i32,
    pub quality: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Candidates {
    pub count: i32,
    pub values: [i32; 4],
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct SaveRequest {
    kind: u32,
    width: i32,
    height: i32,
    scale: i32,
    fps: i32,
    source_fps: i32,
    bitrate: i32,
    palette: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct SaveQuality {
    width: i32,
    height: i32,
    fps: i32,
    bitrate: i32,
    audio_bitrate: i32,
    palette_quality: i32,
    palette: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct ByteRange {
    minimum: i64,
    maximum: i64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct TrimRange {
    start: i64,
    end: i64,
    total: i64,
}

// 포인터 검증 후에만 결과를 기록하여 실패 호출의 출력은 변경하지 않습니다.
fn write<T>(output: *mut T, action: impl FnOnce() -> Result<T, i32>) -> i32 {
    boundary(|| {
        if !aligned(output) {
            return Err(INVALID);
        }
        let value = action()?;
        unsafe {
            output.write(value);
        }
        Ok(())
    })
}

// 녹화 영역의 기존 양수 조건을 검사합니다.
fn source_size(width: i32, height: i32) -> Result<(), i32> {
    if width <= 0 || height <= 0 {
        Err(202)
    } else {
        Ok(())
    }
}

// 저장 배율을 검증하고 같은 실수 배율을 반환합니다.
fn scale(value: i32) -> Result<f64, i32> {
    match value {
        0 => Ok(1.),
        1 => Ok(0.75),
        2 => Ok(0.5),
        _ => Err(205),
    }
}

// 저장 프레임률을 원본 프레임률까지 제한합니다.
fn fps(requested: i32, source: i32) -> Result<i32, i32> {
    if requested <= 0 {
        return Err(207);
    }
    if source <= 0 {
        return Err(208);
    }
    Ok(requested.min(source))
}

// 저장 비트레이트의 유효성 및 기존 상하한을 적용합니다.
fn bitrate(value: i32) -> Result<i32, i32> {
    if value <= 0 {
        Err(209)
    } else {
        Ok(value.clamp(1_000_000, 50_000_000))
    }
}

// H.264 출력 크기를 최소 두 픽셀의 짝수로 맞춥니다.
fn even(value: i32) -> i32 {
    if value <= 2 { 2 } else { value - value % 2 }
}

// 성공한 후보 우선·제외 목록·고정 제조사 순서를 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_candidates(
    preferred: i32,
    excluded: Range<i32>,
    output: *mut Candidates,
) -> i32 {
    write(output, || {
        let excluded = unsafe { excluded.read()? };
        let mut result = Candidates::default();
        for candidate in ENCODERS {
            if excluded.contains(&candidate) {
                continue;
            }
            if candidate == preferred {
                result.values.copy_within(0..result.count as usize, 1);
                result.values[0] = candidate;
            } else {
                result.values[result.count as usize] = candidate;
            }
            result.count += 1;
        }
        Ok(result)
    })
}

// 프로필 품질·최대 비트레이트·키 프레임 간격과 사용 가능 후보를 함께 계산합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_profile(
    width: i32,
    height: i32,
    frame_rate: i32,
    profile: i32,
    encoder: i32,
    supported: u32,
    choose: u32,
    output: *mut Profile,
) -> i32 {
    write(output, || {
        let encoder = if choose != 0 {
            *ENCODERS
                .iter()
                .find(|&&value| supported & (1 << value) != 0)
                .ok_or(204)?
        } else {
            encoder
        };
        if !(0..=3).contains(&encoder) {
            return Err(201);
        }
        source_size(width, height)?;
        if frame_rate <= 0 {
            return Err(203);
        }
        let (factor, minimum, maximum, control, quality) = match profile {
            1 => (0.24, 8_000_000., 120_000_000., 1, 82),
            2 => (0.08, 3_000_000., 20_000_000., 1, 65),
            3 => (0.32, 12_000_000., 160_000_000., 2, 90),
            _ => (0.14, 4_000_000., 50_000_000., 1, 75),
        };
        let recommended =
            (f64::from(width) * f64::from(height) * f64::from(frame_rate) * factor).round();
        Ok(Profile {
            bitrate: recommended.clamp(minimum, maximum) as i32,
            key_frames: frame_rate.wrapping_mul(2),
            encoder,
            rate_control: control,
            max_bitrate: maximum as i32,
            quality,
        })
    })
}

// MP4·GIF 저장 품질을 기존 검증 순서와 반올림 규칙으로 생성합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_save_quality(
    input: SaveRequest,
    output: *mut SaveQuality,
) -> i32 {
    write(output, || {
        if input.kind > 1 {
            return Err(INVALID);
        }
        source_size(input.width, input.height)?;
        if input.kind == 1 && !(2..=256).contains(&input.palette) {
            return Err(206);
        }
        let factor = scale(input.scale)?;
        let width = (f64::from(input.width) * factor).round() as i32;
        let height = (f64::from(input.height) * factor).round() as i32;
        let fps = fps(input.fps, input.source_fps)?;
        Ok(SaveQuality {
            width: if input.kind == 0 {
                even(width)
            } else {
                width.max(1)
            },
            height: if input.kind == 0 {
                even(height)
            } else {
                height.max(1)
            },
            fps,
            bitrate: if input.kind == 0 {
                bitrate(input.bitrate)?
            } else {
                0
            },
            audio_bitrate: 160_000,
            palette_quality: 1,
            palette: input.palette,
        })
    })
}

// 개별 저장 설정 API도 전체 품질 생성과 동일한 정책을 사용합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_scalar(
    kind: u32,
    a: i32,
    b: i32,
    c: i32,
    output: *mut f64,
) -> i32 {
    write(output, || match kind {
        0 => fps(a, b).map(f64::from),
        1 => bitrate(a).map(f64::from),
        2 => scale(a),
        3 => {
            if a <= 0 {
                return Err(210);
            }
            if b <= 0 {
                return Err(211);
            }
            if c <= 0 {
                return Err(212);
            }
            Ok((f64::from(a) * f64::from(b) * f64::from(c) * 0.12)
                .round_ties_even()
                .clamp(1_000_000., 50_000_000.))
        }
        4 => {
            source_size(a, b)?;
            if c <= 0 {
                return Err(203);
            }
            let recommended = (f64::from(a) * f64::from(b) * f64::from(c) * 0.14).round() as i32;
            Ok(f64::from(recommended.clamp(4_000_000, 50_000_000)))
        }
        _ => Err(INVALID),
    })
}

// MP4 예상 크기의 소수 연산·버림·정수 포화를 유지합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_estimate_mp4(
    video: i32,
    audio: i32,
    include_audio: u32,
    duration: i64,
    output: *mut i64,
) -> i32 {
    write(output, || {
        if duration <= 0 {
            return Ok(0);
        }
        let rate = i64::from(video.max(0))
            + if include_audio != 0 {
                i64::from(audio.max(0))
            } else {
                0
            };
        let bytes = Decimal::integer(i128::from(rate))?
            .mul(Decimal::from_f64(duration as f64 / 10_000_000.)?)?
            .div(Decimal::integer(8)?)?
            .floor_i128();
        Ok(bytes.clamp(0, i128::from(i64::MAX)) as i64)
    })
}

// GIF 예상 범위에 해상도·시간·팔레트 수와 품질을 반영합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_estimate_gif(
    width: i32,
    height: i32,
    fps: i32,
    quality: i32,
    palette: i32,
    duration: i64,
    output: *mut ByteRange,
) -> i32 {
    write(output, || {
        if duration <= 0 || width <= 0 || height <= 0 || fps <= 0 || palette <= 0 {
            return Ok(ByteRange {
                minimum: 0,
                maximum: 0,
            });
        }
        let (min, max) = match quality {
            0 => (0.03, 0.08),
            2 => (0.14, 0.32),
            _ => (0.08, 0.18),
        };
        let palette_factor = (f64::from(palette.clamp(2, 256)) / 256.).sqrt();
        let frames =
            f64::from(width) * f64::from(height) * f64::from(fps) * (duration as f64 / 10_000_000.);
        let minimum = (frames * min * palette_factor) as i64;
        Ok(ByteRange {
            minimum,
            maximum: ((frames * max * palette_factor) as i64).max(minimum),
        })
    })
}

// 배속 자체에는 임의 상하한 없이 양의 유한수 조건만 적용합니다.
fn speed(value: f64) -> Result<(), i32> {
    if value.is_finite() && value > 0. {
        Ok(())
    } else {
        Err(213)
    }
}

// 표시 문자열을 바꾸지 않고 배속의 숫자 유효성만 검사합니다.
#[unsafe(no_mangle)]
pub extern "C" fn ezshot_recording_validate_speed(value: f64) -> i32 {
    boundary(|| speed(value))
}

// 배속 길이를 계산하고 최소 100ms·한 프레임·표현 가능 시간을 검사합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_output_duration(
    duration: i64,
    playback_speed: f64,
    fps: i32,
    output: *mut i64,
) -> i32 {
    write(output, || {
        speed(playback_speed)?;
        if duration <= 0 {
            return Err(214);
        }
        if fps <= 0 {
            return Err(215);
        }
        let ticks = duration as f64 / playback_speed;
        let minimum = (MINIMUM_TICKS as f64).max((10_000_000. / f64::from(fps)).ceil());
        if playback_speed == 1. && duration as f64 >= minimum {
            return Ok(duration);
        }
        if !ticks.is_finite() || ticks >= i64::MAX as f64 || ticks < minimum {
            return Err(216);
        }
        Ok(ticks.round_ties_even() as i64)
    })
}

// 잘라내기 구간의 경계와 최소 길이를 기존 검증 및 오버플로 규칙대로 보정합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_recording_trim(
    start: i64,
    end: i64,
    total: i64,
    output: *mut TrimRange,
) -> i32 {
    write(output, || {
        if total <= 0 {
            return Err(217);
        }
        if total < MINIMUM_TICKS {
            return Err(218);
        }
        let mut start = start.clamp(0, total);
        let mut end = end.clamp(0, total);
        if end - start < MINIMUM_TICKS {
            end = start.checked_add(MINIMUM_TICKS).ok_or(219)?;
            if end > total {
                end = total;
                start = total - MINIMUM_TICKS;
            }
        }
        Ok(TrimRange { start, end, total })
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    // 잘못된 출력 포인터를 거부하고 실패 입력에서는 기존 출력 값을 유지합니다.
    #[test]
    fn abi_output_validation_is_atomic() {
        assert_eq!(
            unsafe { ezshot_recording_output_duration(1_000_000, 1., 30, std::ptr::null_mut()) },
            INVALID
        );
        let mut output = 123;
        assert_eq!(
            unsafe { ezshot_recording_output_duration(1_000_000, f64::NAN, 30, &mut output) },
            213
        );
        assert_eq!(output, 123);
        let mut storage = [0u64; 3];
        let misaligned = unsafe { storage.as_mut_ptr().cast::<u8>().add(1).cast::<i64>() };
        assert_eq!(
            unsafe { ezshot_recording_output_duration(1_000_000, 1., 30, misaligned) },
            INVALID
        );
    }
}
