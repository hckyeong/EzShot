use super::*;
use super::{
    disk::Disk,
    media::Engine,
    preview::Plan,
    render::{Profile, Scene},
};
use ezshot_native::{
    gif,
    media::{self as native, bitmap, encode},
};
use std::{fs, ptr};

struct Job {
    directory: PathBuf,
    pending: PathBuf,
}
impl Job {
    // 결과는 대상 디스크의 새 전용 폴더에만 기록합니다.
    fn new(target: &Path, gif: bool) -> HostResult<Self> {
        let parent = target.parent().ok_or("영상 출력 폴더가 없습니다.")?;
        fs::create_dir_all(parent)
            .map_err(|e| format!("영상 출력 폴더를 만들 수 없습니다. {e}"))?;
        let directory = parent.join(format!(".ezshot-export-{}", Uuid::new_v4().simple()));
        fs::create_dir(&directory).map_err(|e| format!("영상 출력 준비에 실패했습니다. {e}"))?;
        let pending = directory.join(if gif { "result.gif" } else { "result.mp4" });
        Ok(Self { directory, pending })
    }

    // 같은 볼륨에서 검증된 결과만 대상에 원자 교체합니다.
    fn publish(&self, path: &Path, cancel: &Cancellation) -> HostResult<()> {
        cancel.check()?;
        fs::rename(&self.pending, path)
            .map_err(|e| format!("완성 영상 파일을 확정할 수 없습니다. {e}"))
    }
}
impl Drop for Job {
    // 작업이 생성한 파일 하나와 빈 전용 폴더만 정리합니다.
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.pending);
        let _ = fs::remove_dir(&self.directory);
    }
}

struct Mp4(*mut encode::Writer);
impl Drop for Mp4 {
    // 완성·취소 시 인코더 작업 스레드 및 입력 사용권을 반환합니다.
    fn drop(&mut self) {
        unsafe { encode::ffi::ezshot_mp4_close(self.0) };
    }
}

struct Gif(*mut gif::Writer);
impl Drop for Gif {
    // GIF 팔레트·파일의 네이티브 소유 상태를 반환합니다.
    fn drop(&mut self) {
        unsafe { gif::ffi::ezshot_gif_close(self.0) };
    }
}

struct Reader(*mut native::MediaReader);
impl Drop for Reader {
    // 완료 영상 검증에 사용한 원본 디코더를 반환합니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_media_close(self.0) };
    }
}

// 편집본, 현재 미리보기 프록시 또는 애니메이션 GIF로 실제 프레임을 기록합니다.
pub(super) fn export(
    engine: &Engine,
    disk: &Disk,
    input: &MediaInput,
    args: &Value,
    progress: &impl Fn(f64),
    cancel: &Cancellation,
) -> HostResult<HostResponse> {
    let project = &input.project;
    history::validate(project)?;
    if !project.has_content() {
        return Err("내보낼 영상 또는 효과가 없습니다.".into());
    }
    let path = std::path::absolute(string(args, "path")?).map_err(|e| e.to_string())?;
    let extension = path.extension().and_then(|e| e.to_str()).unwrap_or("");
    let is_gif = extension.eq_ignore_ascii_case("gif");
    if !is_gif && !extension.eq_ignore_ascii_case("mp4") {
        return Err("영상 출력 확장자는 MP4 또는 GIF여야 합니다.".into());
    }
    let proxy = flag(args, "proxy");
    if proxy && is_gif {
        return Err("프록시를 MP4로 저장해 주세요.".into());
    }
    for clip in &project.clips {
        let asset = &input.assets[&clip.asset_id];
        if !asset.available() || clip.source_out > asset.duration {
            return Err("내보낼 원본 또는 원본 재생 범위를 다시 확인해 주세요.".into());
        }
        if same_path(&path, &asset.video_path)
            || asset
                .audio_path
                .as_ref()
                .is_some_and(|audio| same_path(&path, audio))
        {
            return Err("영상 또는 오디오 원본 위에 내보낼 수 없습니다.".into());
        }
    }
    let scale = number(args, "scale", 1.0);
    let bitrate = integer(args, "bitrate", 8_000_000);
    let palette = integer(args, "paletteSize", 256);
    if !scale.is_finite()
        || scale <= 0.0
        || scale > 4.0
        || bitrate <= 0
        || !(4..=256).contains(&palette)
    {
        return Err("영상 내보내기 설정이 올바르지 않습니다.".into());
    }
    let mut bounds = project.canvas()?;
    let width = even(bounds.width * scale)?;
    let height = even(bounds.height * scale)?;
    let fps = integer(args, "fps", project.settings.frame_rate_numerator);
    let denominator = if args["fps"].is_number() {
        integer(args, "denominator", 1)
    } else {
        project.settings.frame_rate_denominator
    };
    let mut profile = Profile {
        width,
        height,
        numerator: fps,
        denominator,
        divisor: 1,
    };
    validate_dimensions(profile, is_gif)?;
    let plan = if proxy {
        profile = Profile::preview(project, input.divisor, input.fps)?;
        validate_dimensions(profile, false)?;
        Some(Plan::new(input, profile)?)
    } else {
        bounds.width = f64::from(width) / scale;
        bounds.height = f64::from(height) / scale;
        None
    };
    let scene = Scene::create(input, profile, bounds, &|| engine.graphics(), cancel)?;
    let frames = plan.as_ref().map_or(scene.total, |plan| plan.total);
    if frames <= 0 {
        return Err("출력할 영상 프레임이 없습니다.".into());
    }
    let job = Job::new(&path, is_gif)?;
    let mut pixels = engine.allocate(profile.bytes())?;
    if is_gif {
        encode_gif(
            &scene,
            &job.pending,
            frames,
            palette as u32,
            &mut pixels.bytes,
            progress,
            cancel,
        )?;
    } else {
        let audio = super::sound::ensure_mix(disk, input, cancel)?;
        let _lease = audio
            .as_deref()
            .map(|audio| disk.acquire(audio))
            .transpose()?;
        encode_mp4(
            engine,
            &scene,
            plan.as_ref(),
            &job.pending,
            audio.as_deref(),
            frames,
            bitrate as u32,
            &mut pixels.bytes,
            progress,
            cancel,
        )?;
    }
    job.publish(&path, cancel)?;
    progress(100.0);
    Ok(HostResponse::json(json!({"path":path})))
}

// 출력 경로와 현재 프로젝트의 원본을 Windows 경로 비교로 식별합니다.
fn same_path(first: &Path, next: &Path) -> bool {
    let a = fs::canonicalize(first).unwrap_or_else(|_| first.to_path_buf());
    let b = fs::canonicalize(next).unwrap_or_else(|_| next.to_path_buf());
    a.to_string_lossy()
        .eq_ignore_ascii_case(&b.to_string_lossy())
}

// 기존 내보내기의 절삭 후 짝수 출력 해상도를 반환합니다.
fn even(value: f64) -> HostResult<u32> {
    if !value.is_finite() || !(0.0..=8192.0).contains(&value) {
        return Err("영상 해상도가 출력 한도를 초과했습니다.".into());
    }
    Ok(((value / 2.0).floor() * 2.0).max(2.0) as u32)
}

// GIF 또는 Media Foundation H.264의 기존 출력 영역과 프레임률 한계를 적용합니다.
fn validate_dimensions(profile: Profile, gif: bool) -> HostResult<()> {
    let Profile {
        width,
        height,
        numerator,
        denominator,
        ..
    } = profile;
    let rate = f64::from(numerator) / f64::from(denominator);
    if !matches!(width, 2..=8192)
        || !matches!(height, 2..=8192)
        || denominator <= 0
        || !(1.0..=240.0).contains(&rate)
        || (!gif
            && (width < 34
                || height < 34
                || u64::from(width.div_ceil(16)) * u64::from(height.div_ceil(16)) > 139264))
    {
        return Err("영상 출력 크기 또는 프레임률이 인코더 한도를 벗어났습니다.".into());
    }
    Ok(())
}

// 편집·프록시 MP4를 기존 네이티브 기록기로 기록하고 다시 디코딩해 확인합니다.
fn encode_mp4(
    engine: &Engine,
    scene: &Scene,
    plan: Option<&Plan>,
    path: &Path,
    audio: Option<&Path>,
    frames: i64,
    bitrate: u32,
    pixels: &mut [u8],
    progress: &impl Fn(f64),
    cancel: &Cancellation,
) -> HostResult<()> {
    let profile = scene.profile;
    let text = storage::wide(path);
    let has_audio = audio.is_some();
    let sound = audio.map(storage::wide).unwrap_or_default();
    let settings = encode::Settings {
        width: profile.width,
        height: profile.height,
        numerator: profile.numerator as u32,
        denominator: profile.denominator as u32,
        bitrate,
        audio_bitrate: if has_audio { 192000 } else { 0 },
        frames: frames as u64,
    };
    let (cb, ctx) = cancel.native_parts();
    let mut handle = ptr::null_mut();
    check(
        unsafe {
            encode::ffi::ezshot_mp4_open(
                settings,
                text.as_ptr(),
                text.len(),
                sound.as_ptr(),
                sound.len(),
                cb,
                ctx,
                &mut handle,
            )
        },
        "MP4 인코더 열기",
    )?;
    let writer = Mp4(handle);
    for frame in 0..frames {
        cancel.check()?;
        let cached = if let Some(plan) = plan {
            engine.proxy_frame(plan, frame)?
        } else {
            None
        };
        let data = if let Some(value) = cached.as_ref() {
            value.bytes.as_slice()
        } else {
            scene.render(frame, pixels, cancel)?;
            &*pixels
        };
        check(
            unsafe { encode::ffi::ezshot_mp4_write(writer.0, data.as_ptr(), data.len(), cb, ctx) },
            "MP4 프레임 기록",
        )?;
        progress((frame + 1) as f64 * 98.0 / frames as f64);
    }
    check(
        unsafe { encode::ffi::ezshot_mp4_finish(writer.0, cb, ctx) },
        "MP4 인코더 완료",
    )?;
    drop(writer);
    validate_mp4(&text, profile, has_audio, pixels, cancel)
}

// 완료 MP4의 실제 크기·오디오·첫 프레임을 독립 네이티브 읽기로 확인합니다.
fn validate_mp4(
    path: &[u16],
    profile: Profile,
    has_audio: bool,
    pixels: &mut [u8],
    cancel: &Cancellation,
) -> HostResult<()> {
    let (cb, ctx) = cancel.native_parts();
    let mut handle = ptr::null_mut();
    let mut info = native::MediaInfo::default();
    check(
        unsafe {
            native::ezshot_media_open(path.as_ptr(), path.len(), cb, ctx, &mut handle, &mut info)
        },
        "완성 MP4 열기",
    )?;
    let reader = Reader(handle);
    if info.width != profile.width
        || info.height != profile.height
        || (info.has_audio != 0) != has_audio
    {
        return Err("완성 MP4의 영상·오디오 구성이 일치하지 않습니다.".into());
    }
    let mut frame = native::FrameInfo::default();
    check(
        unsafe {
            native::ezshot_media_read(
                reader.0,
                -1,
                pixels.as_mut_ptr(),
                pixels.len(),
                cb,
                ctx,
                &mut frame,
            )
        },
        "완성 MP4 첫 프레임 검사",
    )
}

// 동일한 합성기를 팔레트 분석과 실제 GIF 기록에서 재사용합니다.
fn encode_gif(
    scene: &Scene,
    path: &Path,
    frames: i64,
    palette: u32,
    pixels: &mut [u8],
    progress: &impl Fn(f64),
    cancel: &Cancellation,
) -> HostResult<()> {
    let profile = scene.profile;
    let text = storage::wide(path);
    let settings = gif::Settings {
        width: profile.width,
        height: profile.height,
        numerator: profile.numerator as u32,
        denominator: profile.denominator as u32,
        colors: palette,
        reserve_transparent: 1,
        frames: frames as u64,
    };
    let mut handle = ptr::null_mut();
    let (cb, ctx) = cancel.native_parts();
    check(
        unsafe { gif::ffi::ezshot_gif_create(settings, &mut handle) },
        "GIF 인코더 준비",
    )?;
    let writer = Gif(handle);
    for pass in 0..2 {
        if pass == 1 {
            check(
                unsafe { gif::ffi::ezshot_gif_begin(writer.0, text.as_ptr(), text.len(), cb, ctx) },
                "GIF 기록 준비",
            )?;
        }
        for frame in 0..frames {
            scene.render(frame, pixels, cancel)?;
            check(
                unsafe {
                    gif::ffi::ezshot_gif_frame(
                        writer.0,
                        pixels.as_ptr(),
                        pixels.len(),
                        u32::from(pass == 0),
                        cb,
                        ctx,
                    )
                },
                "GIF 프레임 처리",
            )?;
            progress(f64::from(pass) * 49.0 + (frame + 1) as f64 * 49.0 / frames as f64);
        }
    }
    check(
        unsafe { gif::ffi::ezshot_gif_finish(writer.0, cb, ctx) },
        "GIF 인코더 완료",
    )?;
    drop(writer);
    let frames = u32::try_from(frames).map_err(|_| "GIF 출력 길이가 너무 깁니다.")?;
    check(
        unsafe {
            bitmap::ezshot_gif_read(
                text.as_ptr(),
                text.len(),
                profile.width,
                profile.height,
                frames,
                pixels.as_mut_ptr(),
                pixels.len(),
                cb,
                ctx,
            )
        },
        "완성 GIF 검사",
    )
}
