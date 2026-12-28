use crate::{
    paths::{bounded_read, io_error, reject_links, store_json},
    protocol::{Cancellation, HostResult},
    shared::Shared,
};
use serde_json::{Value, json};
use std::{
    fs,
    io::ErrorKind,
    path::{Path, PathBuf},
};

// 알려진 부팅이 바뀌었을 때에만 기존 앱 작업과 관리 인덱스를 정리합니다.
pub fn initialize(shared: &Shared, clear_video: impl FnOnce() -> HostResult<()>) -> HostResult<()> {
    let identity = crate::win::boot_identity()?;
    let video = shared.workspace_root.join("Video");
    crate::win::ensure_directory(&video)?;
    let marker = video.join("windows-session.json");
    let previous = match bounded_read(&marker, 4096)? {
        Some(bytes) => {
            let state: Value = serde_json::from_slice(&bytes)
                .map_err(|_| "Windows 작업 세션 기록이 올바르지 않습니다.")?;
            if state["Version"].as_u64() != Some(1) {
                return Err("Windows 작업 세션 기록을 확인할 수 없습니다.".into());
            }
            Some(
                state["BootIdentity"]
                    .as_str()
                    .filter(|value| !value.trim().is_empty())
                    .ok_or("Windows 작업 세션 식별자가 없습니다.")?
                    .to_owned(),
            )
        }
        None if marker.exists() => {
            return Err("Windows 작업 세션 기록의 크기가 허용 범위를 초과했습니다.".into());
        }
        None => None,
    };
    if previous.as_deref() == Some(identity.as_str()) {
        return Ok(());
    }
    if previous.is_some() {
        let files = workspace_files(&video, &shared.workspace_root.join("Recordings"))?;
        for path in &files {
            reject_links(path)?;
        }
        clear_video()?;
        for path in files {
            reject_links(&path)?;
            match fs::remove_file(path) {
                Ok(()) => {}
                Err(error) if error.kind() == ErrorKind::NotFound => {}
                Err(error) => return Err(io_error(error)),
            }
        }
    }
    store_json(
        &marker,
        &json!({ "Version": 1, "BootIdentity": identity }),
        1,
        &Cancellation::new(),
    )
}

// 기존 관리 작업의 고정 이름과 작성된 파일 형식 안에서만 정리 후보를 열거합니다.
fn workspace_files(video: &Path, recordings: &Path) -> HostResult<Vec<PathBuf>> {
    let mut result = Vec::new();
    files(video, &mut result, |name| {
        name.starts_with("current-project.") && project_file(name)
    })?;
    files(&video.join("Projects"), &mut result, project_file)?;
    let cache = video.join("Cache");
    files(&cache, &mut result, cache_file)?;
    files(recordings, &mut result, |name| {
        name.split_once('.').is_some_and(|(id, suffix)| {
            hex(id, 32) && matches!(suffix, "raw" | "capture.mkv" | "preview.mp4" | "system.wav")
        })
    })?;
    files(&video.join("MediaLibrary"), &mut result, |name| {
        name.strip_prefix("library.")
            .and_then(|value| value.strip_suffix(".tmp"))
            .is_some_and(|id| hex(id, 32))
    })?;
    if cache.exists() {
        for entry in fs::read_dir(&cache).map_err(io_error)? {
            let entry = entry.map_err(io_error)?;
            let name = entry.file_name().to_string_lossy().to_ascii_lowercase();
            if name
                .strip_prefix(".ezshot-export-")
                .is_some_and(|id| hex(id, 32))
            {
                files(&entry.path(), &mut result, |name| {
                    name == "result.wav"
                        || name
                            .strip_prefix("mix-")
                            .and_then(|value| value.strip_suffix(".w64"))
                            .is_some_and(|id| {
                                !id.is_empty() && id.bytes().all(|c| c.is_ascii_digit())
                            })
                })?;
            }
        }
    }
    Ok(result)
}

// 각 위치의 바로 아래 파일만 확인하고 링크인 후보는 삭제 전 경계 검사에 전달합니다.
fn files(root: &Path, result: &mut Vec<PathBuf>, accepts: impl Fn(&str) -> bool) -> HostResult<()> {
    reject_links(root)?;
    let entries = match fs::read_dir(root) {
        Ok(entries) => entries,
        Err(error) if error.kind() == ErrorKind::NotFound => return Ok(()),
        Err(error) => return Err(io_error(error)),
    };
    for entry in entries {
        let entry = entry.map_err(io_error)?;
        let name = entry.file_name().to_string_lossy().to_ascii_lowercase();
        if accepts(&name) && !entry.file_type().map_err(io_error)?.is_dir() {
            result.push(entry.path());
        }
    }
    Ok(())
}

// 현재 프로젝트나 GUID 프로젝트의 정상·백업·미완성 인덱스 이름을 판단합니다.
fn project_file(name: &str) -> bool {
    name.split_once(".json").is_some_and(|(base, suffix)| {
        (base == "current-project" || identifier(base))
            && (matches!(suffix, "" | ".bak")
                || suffix
                    .strip_prefix('.')
                    .and_then(|value| value.strip_suffix(".tmp"))
                    .is_some_and(|id| hex(id, 32)))
    })
}

// 이전 버전의 32자리 이름과 지금 저장하는 하이픈 포함 36자리 이름을 모두 편집본 식별자로 봅니다.
fn identifier(text: &str) -> bool {
    hex(text, 32) || (text.len() == 36 && uuid::Uuid::try_parse(text).is_ok())
}

// 해시 키 렌더 캐시와 같은 형식의 내부 임시 파일만 허용합니다.
fn cache_file(name: &str) -> bool {
    name.split_once('.').is_some_and(|(key, suffix)| {
        hex(key, 64)
            && (matches!(suffix, "mp4" | "wav" | "thumbnail.png" | "waveform.json")
                || suffix.split_once('.').is_some_and(|(id, extension)| {
                    hex(id, 32) && matches!(extension, "mp4" | "wav" | "png" | "json")
                }))
    })
}

// 관리 식별자는 정해진 길이의 ASCII 16진수로만 인식합니다.
fn hex(text: &str, width: usize) -> bool {
    text.len() == width && text.bytes().all(|b| b.is_ascii_hexdigit())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    // 보관 편집본의 두 가지 이름과 딸린 파일만 새 Windows 세션의 정리 대상인지 확인합니다.
    fn recognizes_archived_project_names() {
        let plain = "0f8fad5bd9cb469fa16570867728950e";
        let dashed = "0f8fad5b-d9cb-469f-a165-70867728950e";
        for id in [plain, dashed] {
            for suffix in ["", ".bak", &format!(".{plain}.tmp")] {
                assert!(project_file(&format!("{id}.json{suffix}")), "{id}{suffix}");
            }
            assert!(!project_file(&format!("{id}.json.old")));
            assert!(!project_file(&format!("{id}.txt")));
        }
        assert!(project_file("current-project.json"));
        for name in [
            "내 편집.json",
            "backup-0f8fad5b.json",
            "{0f8fad5b-d9cb-469f-a165-70867728950e}.json",
        ] {
            assert!(!project_file(name), "{name}");
        }
    }
}
