use super::disk::{self, Disk};
use super::*;
use ezshot_native::{
    media::audio::{self, composition_ffi as mixer},
    waveform_tiles as tiles,
};
use std::ptr;

pub(super) struct Playback {
    pub project: Project,
    pub info: audio::AudioInfo,
    handle: *mut audio::AudioReader,
    _lease: disk::Lease,
}

// 디코더 요청은 해당 오디오 세션의 잠금 아래에서만 수행합니다.
unsafe impl Send for Playback {}
impl Drop for Playback {
    // 재생용 메모리와 디스크 파일 사용권을 닫습니다.
    fn drop(&mut self) {
        unsafe { audio::ezshot_audio_close(self.handle) };
    }
}

impl Playback {
    // 혼합 파일을 준비하고 동일한 네이티브 PCM 디코더를 재생에서 재사용합니다.
    pub fn new(disk: &Disk, input: &MediaInput, cancel: &Cancellation) -> HostResult<Option<Self>> {
        let Some(path) = ensure_mix(disk, input, cancel)? else {
            return Ok(None);
        };
        let lease = disk.acquire(&path)?;
        let path = storage::wide(&path);
        let mut info = audio::AudioInfo::default();
        let mut handle = ptr::null_mut();
        let (cb, ctx) = cancel.native_parts();
        check(
            unsafe {
                audio::ezshot_audio_open(path.as_ptr(), path.len(), cb, ctx, &mut handle, &mut info)
            },
            "영상 재생 오디오 열기",
        )?;
        Ok(Some(Self {
            project: input.project.clone(),
            info,
            handle,
            _lease: lease,
        }))
    }

    // 요청한 48kHz 구간의 실제 표본만 기존 PCM 헤더와 함께 전송합니다.
    pub fn read(&mut self, args: &Value, cancel: &Cancellation) -> HostResult<HostResponse> {
        let frames = integer(args, "frames", 24_000).clamp(1, 48_000) as usize;
        let at = number(args, "at", 0.0).max(0.0);
        let seek = (at * f64::from(self.info.sample_rate)).round_ties_even() as i64;
        let mut samples = vec![0.0; frames * self.info.channels as usize];
        let mut block = audio::BlockInfo::default();
        let (cb, ctx) = cancel.native_parts();
        check(
            unsafe {
                audio::ezshot_audio_read(
                    self.handle,
                    seek,
                    samples.as_mut_ptr(),
                    samples.len(),
                    cb,
                    ctx,
                    &mut block,
                )
            },
            "영상 재생 PCM 읽기",
        )?;
        let count = block.frames as usize * self.info.channels as usize;
        let mut output = Vec::with_capacity(24 + count * 4);
        for value in [self.info.sample_rate, self.info.channels, block.frames, 0] {
            output.extend(value.to_le_bytes());
        }
        output.extend(block.start_frame.to_le_bytes());
        for value in &samples[..count] {
            output.extend(value.to_le_bytes());
        }
        Ok(HostResponse::bytes(output))
    }
}

// 실제로 들리는 원본·음소거·배속·편집본 길이가 같으면 열린 PCM을 유지합니다.
pub(super) fn same_audio(first: &Project, next: &Project) -> bool {
    first.project_id == next.project_id
        && first.clips == next.clips
        && first
            .tracks
            .iter()
            .map(|t| (t.id, t.is_muted))
            .eq(next.tracks.iter().map(|t| (t.id, t.is_muted)))
        && first.settings.playback_speed == next.settings.playback_speed
        && first.effects.iter().map(|e| e.end).max() == next.effects.iter().map(|e| e.end).max()
}

// 원본, 별도 오디오 오프셋, 전체·개별 배속을 기존 Rust 혼합기에 전달합니다.
pub(super) fn ensure_mix(
    disk: &Disk,
    input: &MediaInput,
    cancel: &Cancellation,
) -> HostResult<Option<PathBuf>> {
    let project = &input.project;
    let normalized = project.normalize_clips(true)?;
    let audible: Vec<_> = normalized
        .iter()
        .filter(|clip| {
            input.assets[&clip.asset_id].audio_kind != 0
                && !project
                    .tracks
                    .iter()
                    .any(|t| t.id == clip.track_id && t.is_muted)
        })
        .collect();
    if audible.is_empty() {
        return Ok(None);
    }
    let _job = disk.serial()?;
    let mixed_key = disk::audio_key(input, &audible)?;
    let duration = project.duration()?;
    let job = disk.begin(2, &mixed_key, seconds(duration))?;
    if let Some(pending) = job.pending.as_ref() {
        let words: Vec<_> = audible
            .iter()
            .map(|clip| {
                let asset = &input.assets[&clip.asset_id];
                storage::wide(asset.audio_path.as_deref().unwrap_or(&asset.video_path))
            })
            .collect();
        let global = project.settings.playback_speed;
        let clips = audible
            .iter()
            .zip(&words)
            .map(|(clip, path)| {
                let asset = &input.assets[&clip.asset_id];
                Ok(mixer::AudioClip {
                    path: path.as_ptr(),
                    path_length: path.len(),
                    source_in: clip.source_in.0,
                    source_out: clip.source_out.0,
                    audio_offset: if asset.audio_kind == 2 {
                        asset.audio_offset.0
                    } else {
                        0
                    },
                    start: clip.at(0, global, 0)?.ticks,
                    end: clip.at(1, global, 0)?.ticks,
                    speed: clip.at(6, global, 0)?.speed,
                })
            })
            .collect::<HostResult<Vec<_>>>()?;
        let output = storage::wide(pending);
        let (cb, ctx) = cancel.native_parts();
        check(
            unsafe {
                mixer::ezshot_audio_composition_render(
                    clips.as_ptr(),
                    clips.len(),
                    duration,
                    output.as_ptr(),
                    output.len(),
                    cb,
                    ctx,
                )
            },
            "영상 혼합 오디오 렌더",
        )?;
        if disk::audio_key(input, &audible)? != mixed_key {
            return Err("혼합 오디오를 만드는 중 원본 파일이 바뀌었습니다.".into());
        }
        job.publish(true, cancel)?;
    }
    Ok(Some(job.target.clone()))
}

struct WaveRequest<'a> {
    asset: &'a Asset,
    cancel: &'a Cancellation,
}

// 타일 캐시가 작업 중 원본의 현재 파일 지문을 다시 검사할 수 있게 합니다.
extern "C" fn wave_key(context: usize, output: *mut u8) -> i32 {
    let request = unsafe { &*(context as *const WaveRequest<'_>) };
    if request.cancel.is_cancelled() {
        return ezshot_native::CANCELLED;
    }
    match disk::source_key(request.asset, false) {
        Ok(key) => {
            unsafe { ptr::copy_nonoverlapping(key.as_ptr(), output, key.len()) };
            ezshot_native::OK
        }
        Err(_) => 118,
    }
}

// 파형 디코더와 타일의 같은 요청 취소를 공유합니다.
extern "C" fn wave_cancel(context: usize) -> i32 {
    let request = unsafe { &*(context as *const WaveRequest<'_>) };
    i32::from(request.cancel.is_cancelled())
}

// 실제 오디오 구간을 기존 디스크 파형 타일·집계 엔진으로 읽습니다.
pub(super) fn waveform(
    root: &Path,
    workspace: &Workspace,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<HostResponse> {
    let id = id(args, "assetId")?;
    let (asset, _lease) = {
        let state = lock(&workspace.state)?;
        (state.library.asset(id)?.clone(), state.library.acquire(id)?)
    };
    let duration = seconds(asset.duration.0);
    let request = tiles::Request {
        duration,
        start: number(args, "start", 0.0),
        end: number(args, "end", duration),
        audio_offset: if asset.audio_kind == 2 {
            seconds(asset.audio_offset.0)
        } else {
            0.0
        },
        detailed: u32::from(flag(args, "detailed")),
        has_audio: u32::from(asset.audio_kind != 0),
    };
    let count = integer(args, "columns", 128).clamp(1, 2048) as usize;
    let mut bins = vec![tiles::Bin::default(); count];
    let path = if asset.audio_kind == 0 {
        vec![]
    } else {
        storage::wide(asset.audio_path.as_deref().unwrap_or(&asset.video_path))
    };
    let root = storage::wide(root);
    let request_state = WaveRequest {
        asset: &asset,
        cancel,
    };
    let context = std::ptr::from_ref(&request_state) as usize;
    let mut error = 0;
    storage::io_status(
        unsafe {
            tiles::ezshot_wave_tiles_slice(
                range(&root),
                range(&path),
                request,
                bins.as_mut_ptr(),
                bins.len(),
                Some(wave_key),
                None,
                Some(wave_cancel),
                context,
                &mut error,
            )
        },
        error,
        "영상 파형 계산",
    )?;
    let bins: Vec<_> = bins
        .into_iter()
        .map(|b| json!({"minimum":b.minimum,"maximum":b.maximum,"rms":b.rms}))
        .collect();
    Ok(HostResponse::json(json!({"bins":bins,"failed":false})))
}
