use super::*;
use ezshot_native::preview_disk_cache::{self as native, key};
use std::{os::windows::ffi::OsStringExt, ptr};

pub(super) struct Disk(*mut native::Cache, Mutex<()>);
// 네이티브 디스크 캐시가 원자 작업 및 사용권을 내부 잠금으로 동기화합니다.
unsafe impl Send for Disk {}
unsafe impl Sync for Disk {}

impl Drop for Disk {
    // 마지막 디스크 캐시 소유권을 반환합니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_preview_cache_destroy(self.0) };
    }
}

impl Disk {
    // 기존 사용자 캐시 경로의 미리보기·오디오 정책을 연결합니다.
    pub fn new(root: &Path) -> HostResult<Self> {
        let words = storage::wide(root);
        let mut result = ptr::null_mut();
        check(
            unsafe { native::ezshot_preview_cache_create(range(&words), &mut result) },
            "영상 디스크 캐시 준비",
        )?;
        Ok(Self(result, Mutex::new(())))
    }
    // 썸네일과 오디오가 같은 디스크 색인을 동시에 거듭 생성하지 않게 합니다.
    pub fn serial(&self) -> HostResult<MutexGuard<'_, ()>> {
        lock(&self.1)
    }

    // 캐시 적중 또는 아직 공개할 수 없는 임시 기록 경로를 받습니다.
    pub fn begin(&self, kind: u32, key: &[u8; 64], duration: f64) -> HostResult<Job> {
        let words: Vec<_> = key.iter().copied().map(u16::from).collect();
        let mut handle = ptr::null_mut();
        let mut paths = native::JobPaths {
            target: 0,
            pending: 0,
        };
        let mut error = 0;
        storage::io_status(
            unsafe {
                native::ezshot_preview_cache_begin(
                    self.0,
                    kind,
                    range(&words),
                    duration,
                    &mut handle,
                    &mut paths,
                    &mut error,
                )
            },
            error,
            "영상 디스크 캐시 작업 준비",
        )?;
        let mut job = Job {
            handle,
            target: PathBuf::new(),
            pending: None,
        };
        let mut target = vec![0; paths.target];
        let mut pending = vec![0; paths.pending];
        check(
            unsafe {
                native::ezshot_preview_cache_job_paths(
                    job.handle,
                    target.as_mut_ptr(),
                    target.len(),
                    pending.as_mut_ptr(),
                    pending.len(),
                )
            },
            "영상 디스크 캐시 경로 읽기",
        )?;
        job.target = PathBuf::from(std::ffi::OsString::from_wide(&target));
        if !pending.is_empty() {
            job.pending = Some(PathBuf::from(std::ffi::OsString::from_wide(&pending)));
        }
        Ok(job)
    }
    // 열린 클립 오디오를 캐시 정리에서 보호합니다.
    pub fn acquire(&self, path: &Path) -> HostResult<Lease> {
        let path = storage::wide(path);
        let mut lease = ptr::null_mut();
        check(
            unsafe { native::ezshot_preview_cache_acquire(self.0, range(&path), &mut lease) },
            "영상 캐시 파일 사용권",
        )?;
        Ok(Lease(lease))
    }
}

pub(super) struct Job {
    handle: *mut native::Job,
    pub target: PathBuf,
    pub pending: Option<PathBuf>,
}
impl Job {
    // 이전 호스트와 같은 검증을 거친 오디오·썸네일만 기존 타깃에 게시합니다.
    pub fn publish(&self, audio: bool, cancel: &Cancellation) -> HostResult<()> {
        let mut error = 0;
        if audio {
            storage::io_status(
                unsafe { native::ezshot_preview_cache_job_command(self.handle, 0, &mut error) },
                error,
                "혼합 오디오 검사",
            )?;
        }
        cancel.check()?;
        storage::io_status(
            unsafe { native::ezshot_preview_cache_job_command(self.handle, 1, &mut error) },
            error,
            "영상 캐시 파일 확정",
        )
    }
}
impl Drop for Job {
    // 기록 실패나 취소에서 임시 경로와 인덱스를 돌려줍니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_preview_cache_job_destroy(self.handle) };
    }
}

pub(super) struct Lease(*mut native::Lease);
// 캐시 파일 사용권은 내부 잠금을 사용해 종료 스레드에서 반환할 수 있습니다.
unsafe impl Send for Lease {}
impl Drop for Lease {
    // 파일을 읽는 최종 사용권을 반환합니다.
    fn drop(&mut self) {
        unsafe { native::ezshot_preview_cache_lease_destroy(self.0) };
    }
}

// 기존 원본 버전의 썸네일 또는 상세 파형 지문을 얻습니다.
pub(super) fn source_key(asset: &Asset, disk: bool) -> HostResult<[u8; 64]> {
    let mut text = Vec::new();
    let item = key::Clip {
        asset: asset_key(&mut text, asset)?,
        start: 0,
        source_in: 0,
        source_out: 0,
        speed: key::Text {
            start: 0,
            length: 0,
        },
    };
    make(u32::from(disk), &[item], &text, 0, "")
}

// 실제 영상과 별도 오디오 지문을 원래 혼합 시간·배속과 함께 해시합니다.
pub(super) fn audio_key(input: &MediaInput, clips: &[&Clip]) -> HostResult<[u8; 64]> {
    let mut text = Vec::new();
    let mut items = Vec::with_capacity(clips.len());
    for clip in clips {
        let asset = asset_key(&mut text, &input.assets[&clip.asset_id])?;
        let speed = append(
            &mut text,
            &clip
                .playback_speed
                .to_string()
                .encode_utf16()
                .collect::<Vec<_>>(),
        )?;
        items.push(key::Clip {
            asset,
            start: clip.start.0,
            source_in: clip.source_in.0,
            source_out: clip.source_out.0,
            speed,
        });
    }
    make(
        2,
        &items,
        &text,
        input.project.duration()?,
        &input.project.settings.playback_speed.to_string(),
    )
}

// 원본의 파일·오디오·표시 메타데이터를 네이티브 키에 제공합니다.
fn asset_key(text: &mut Vec<u16>, asset: &Asset) -> HostResult<key::Asset> {
    let video = append(text, &storage::wide(&asset.video_path))?;
    let audio = if let Some(path) = &asset.audio_path {
        append(text, &storage::wide(path))?
    } else {
        key::Text {
            start: 0,
            length: 0,
        }
    };
    Ok(key::Asset {
        duration: asset.duration.0,
        offset: asset.audio_offset.0,
        width: asset.width,
        height: asset.height,
        numerator: asset.frame_rate_numerator,
        denominator: asset.frame_rate_denominator,
        audio_kind: asset.audio_kind,
        video,
        audio,
    })
}

// 널 종결 문자를 만들지 않고 네이티브 UTF-16 범위를 이어 붙입니다.
fn append(buffer: &mut Vec<u16>, words: &[u16]) -> HostResult<key::Text> {
    let start = u32::try_from(buffer.len()).map_err(|_| "영상 경로 지문이 너무 큽니다.")?;
    let length = u32::try_from(words.len()).map_err(|_| "영상 경로 지문이 너무 큽니다.")?;
    buffer.extend_from_slice(words);
    Ok(key::Text { start, length })
}

// 기존 Rust 지문 엔진이 계산한 소문자 SHA-256을 그대로 반환합니다.
fn make(
    mode: u32,
    clips: &[key::Clip],
    words: &[u16],
    duration: i64,
    speed: &str,
) -> HostResult<[u8; 64]> {
    let speed: Vec<_> = speed.encode_utf16().collect();
    let sign = [u16::from(b'-')];
    let mut result = [0; 64];
    let mut error = 0;
    check(
        unsafe {
            key::ezshot_preview_cache_key(
                mode,
                range(clips),
                range(words),
                duration,
                range(&speed),
                range(&sign),
                &mut result,
                &mut error,
            )
        },
        "영상 캐시 원본 지문 계산",
    )?;
    Ok(result)
}
