use crate::host::Result;
use minisign_verify::{PublicKey, Signature};
use reqwest::{
    Url,
    blocking::{Client, Response},
    redirect::Policy,
};
use semver::Version;
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::{
    io::{Read, Write},
    time::Duration,
};

pub const REPOSITORY: &str = "hckyeong/EzShot";
const REPOSITORY_ID: u64 = 1401309548;
const API: &str = "https://api.github.com/repos/hckyeong/EzShot";
const MAX_INSTALLER: u64 = 512 * 1024 * 1024;
const PUBLIC_KEY: &str = include_str!("../../../../../installer/update-public-key.pub");

#[derive(Clone, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Manifest {
    pub schema: u32,
    pub product: String,
    pub repository: String,
    pub repository_id: u64,
    pub platform: String,
    pub version: String,
    pub asset: String,
    pub sha256: String,
    pub size: u64,
    pub commit: String,
}

#[derive(Clone)]
pub struct Candidate {
    pub manifest: Manifest,
    pub asset_id: u64,
    pub release_id: u64,
}
#[derive(Deserialize)]
struct Repository {
    id: u64,
    full_name: String,
    private: bool,
}
#[derive(Deserialize)]
struct Release {
    id: u64,
    tag_name: String,
    draft: bool,
    prerelease: bool,
    assets: Vec<Asset>,
}
#[derive(Deserialize)]
struct Asset {
    id: u64,
    name: String,
    size: u64,
}

// 인증서 검사를 유지하고 자동 리다이렉트 없이 HTTPS만 사용하는 전용 클라이언트를 만듭니다.
fn client() -> Result<Client> {
    Client::builder()
        .https_only(true)
        .redirect(Policy::none())
        .connect_timeout(Duration::from_secs(10))
        .timeout(Duration::from_secs(180))
        .user_agent(concat!("EzShot/", env!("CARGO_PKG_VERSION")))
        .build()
        .map_err(|_| "업데이트 보안 연결을 준비할 수 없습니다.".into())
}

// 응답을 제한된 크기로 읽어 서버의 과도한 메모리 사용 유도를 방지합니다.
fn limited(response: Response, maximum: u64) -> Result<Vec<u8>> {
    if response.content_length().is_some_and(|size| size > maximum) {
        return Err("업데이트 응답 크기가 허용 범위를 넘었습니다.".into());
    }
    let mut output = Vec::new();
    response
        .take(maximum + 1)
        .read_to_end(&mut output)
        .map_err(|_| "업데이트 응답을 끝까지 받지 못했습니다.")?;
    if output.len() as u64 > maximum {
        return Err("업데이트 응답 크기가 허용 범위를 넘었습니다.".into());
    }
    Ok(output)
}

// 고정 저장소 API만 조회하고 이동된 저장소나 로그인 페이지 응답을 따르지 않습니다.
fn json_request(client: &Client, suffix: &str) -> Result<Response> {
    client
        .get(format!("{API}{suffix}"))
        .header("Accept", "application/vnd.github+json")
        .send()
        .map_err(|_| "GitHub 업데이트 서버에 연결할 수 없습니다.".into())
}

// GitHub의 정식 릴리스 저장소로만 HTTPS 이동을 허용합니다.
fn allowed_asset_url(url: &Url) -> bool {
    url.scheme() == "https"
        && url.username().is_empty()
        && url.password().is_none()
        && url.port_or_known_default() == Some(443)
        && url.fragment().is_none()
        && matches!(
            url.host_str(),
            Some("release-assets.githubusercontent.com" | "objects.githubusercontent.com")
        )
}

// 저장소가 반환한 숫자 자산 ID로 다운로드하고 외부 주소·프로토콜 전환은 거절합니다.
fn asset_response(client: &Client, id: u64) -> Result<Response> {
    if id == 0 {
        return Err("업데이트 자산 식별자가 올바르지 않습니다.".into());
    }
    let mut url = Url::parse(&format!("{API}/releases/assets/{id}"))
        .map_err(|_| "업데이트 주소가 올바르지 않습니다.")?;
    for _ in 0..4 {
        let response = client
            .get(url.clone())
            .header("Accept", "application/octet-stream")
            .send()
            .map_err(|_| "업데이트 파일 연결에 실패했습니다.")?;
        if response.status().is_redirection() {
            let location = response
                .headers()
                .get(reqwest::header::LOCATION)
                .and_then(|value| value.to_str().ok())
                .ok_or("업데이트 이동 주소가 없습니다.")?;
            let next = url
                .join(location)
                .map_err(|_| "업데이트 이동 주소가 올바르지 않습니다.")?;
            if !allowed_asset_url(&next) {
                return Err("허용되지 않은 서버로 업데이트 다운로드가 이동했습니다.".into());
            }
            url = next;
            continue;
        }
        if !response.status().is_success() {
            return Err(format!(
                "업데이트 파일을 받을 수 없습니다. HTTP {}",
                response.status().as_u16()
            ));
        }
        return Ok(response);
    }
    Err("업데이트 다운로드의 이동 횟수가 너무 많습니다.".into())
}

// 이름이 정확히 일치하는 자산 하나만 인정하며 중복 이름도 거절합니다.
fn asset<'a>(release: &'a Release, name: &str) -> Result<&'a Asset> {
    let mut found = release.assets.iter().filter(|asset| asset.name == name);
    let value = found
        .next()
        .ok_or("정식 업데이트 파일이 릴리스에 없습니다.")?;
    if found.next().is_some() {
        return Err("릴리스에 중복된 업데이트 파일이 있습니다.".into());
    }
    Ok(value)
}

// JSON을 신뢰하기 전에 내장 공개키로 원문 서명을 검증합니다.
fn signed_manifest(bytes: &[u8], signature: &[u8], public_key: &str) -> Result<Manifest> {
    let key = public_key
        .lines()
        .find(|line| !line.is_empty() && !line.starts_with("untrusted comment:"))
        .ok_or("업데이트 공개키가 없습니다.")?;
    let key =
        PublicKey::from_base64(key.trim()).map_err(|_| "업데이트 공개키가 올바르지 않습니다.")?;
    let signature =
        std::str::from_utf8(signature).map_err(|_| "업데이트 서명이 올바르지 않습니다.")?;
    let signature =
        Signature::decode(signature).map_err(|_| "업데이트 서명이 올바르지 않습니다.")?;
    key.verify(bytes, &signature, false)
        .map_err(|_| "업데이트 전자서명이 일치하지 않아 설치를 차단했습니다.")?;
    serde_json::from_slice(bytes)
        .map_err(|_| "서명된 업데이트 정보 형식이 올바르지 않습니다.".into())
}

// 제품·저장소 ID·대상 플랫폼·버전·크기를 서명된 값과 함께 검증합니다.
fn validate(manifest: &Manifest, tag: &str, current: &str) -> Result<bool> {
    if manifest.schema != 1
        || manifest.product != "EzShot"
        || manifest.repository != REPOSITORY
        || manifest.repository_id != REPOSITORY_ID
        || manifest.platform != "windows-x86_64"
        || manifest.asset != "EzShotSetup.exe"
        || manifest.size == 0
        || manifest.size > MAX_INSTALLER
        || manifest.sha256.len() != 64
        || !manifest
            .sha256
            .bytes()
            .all(|value| value.is_ascii_hexdigit())
        || manifest.commit.len() != 40
        || !manifest
            .commit
            .bytes()
            .all(|value| value.is_ascii_hexdigit())
    {
        return Err("서명된 업데이트의 제품·저장소·파일 정보가 일치하지 않습니다.".into());
    }
    let version =
        Version::parse(&manifest.version).map_err(|_| "업데이트 버전이 올바르지 않습니다.")?;
    let current = Version::parse(current).map_err(|_| "현재 앱의 버전이 올바르지 않습니다.")?;
    if !version.pre.is_empty() || !version.build.is_empty() || tag != format!("v{version}") {
        return Err("정식 릴리스 버전과 업데이트 정보가 일치하지 않습니다.".into());
    }
    Ok(version > current)
}

// 고정 저장소의 정식 최신 릴리스만 확인하고 이미 검증한 동일 릴리스는 재사용합니다.
pub fn check(current: &str, cached: Option<&Candidate>) -> Result<Option<Candidate>> {
    let client = client()?;
    let repository = json_request(&client, "")?;
    if !repository.status().is_success() {
        return Err("지정한 공개 EzShot 저장소를 확인할 수 없습니다.".into());
    }
    let repository: Repository = serde_json::from_slice(&limited(repository, 128 * 1024)?)
        .map_err(|_| "저장소 응답이 올바르지 않습니다.")?;
    if repository.id != REPOSITORY_ID || repository.full_name != REPOSITORY || repository.private {
        return Err("업데이트 저장소의 신원이 일치하지 않습니다.".into());
    }
    let release = json_request(&client, "/releases/latest")?;
    if release.status() == reqwest::StatusCode::NOT_FOUND {
        return Ok(None);
    }
    if !release.status().is_success() {
        return Err(format!(
            "최신 릴리스를 확인할 수 없습니다. HTTP {}",
            release.status().as_u16()
        ));
    }
    let release: Release = serde_json::from_slice(&limited(release, 2 * 1024 * 1024)?)
        .map_err(|_| "릴리스 응답이 올바르지 않습니다.")?;
    if release.draft || release.prerelease {
        return Err("정식으로 게시된 릴리스가 아닙니다.".into());
    }
    if let Some(cached) = cached.filter(|cached| {
        cached.release_id == release.id
            && release.tag_name == format!("v{}", cached.manifest.version)
    }) {
        return Ok(Some(cached.clone()));
    }
    let metadata = asset(&release, "ezshot-update.json")?;
    let signature = asset(&release, "ezshot-update.json.minisig")?;
    let metadata = limited(asset_response(&client, metadata.id)?, 16 * 1024)?;
    let signature = limited(asset_response(&client, signature.id)?, 4096)?;
    let manifest = signed_manifest(&metadata, &signature, PUBLIC_KEY)?;
    if !validate(&manifest, &release.tag_name, current)? {
        return Ok(None);
    }
    let installer = asset(&release, &manifest.asset)?;
    if installer.size != manifest.size {
        return Err("릴리스 파일 크기와 서명된 정보가 일치하지 않습니다.".into());
    }
    Ok(Some(Candidate {
        manifest,
        asset_id: installer.id,
        release_id: release.id,
    }))
}

// SHA-256 결과를 매니페스트와 비교할 고정 소문자 16진수로 변환합니다.
fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|value| format!("{value:02x}")).collect()
}

// 검증된 메타데이터의 정확한 크기와 해시가 일치하는 파일만 디스크에 완성합니다.
pub fn download(
    candidate: &Candidate,
    file: &mut std::fs::File,
    mut progress: impl FnMut(u64, u64),
) -> Result<()> {
    let mut response = asset_response(&client()?, candidate.asset_id)?;
    let expected = candidate.manifest.size;
    if response
        .content_length()
        .is_some_and(|size| size != expected)
    {
        return Err("설치파일의 응답 크기가 일치하지 않습니다.".into());
    }
    let mut hash = Sha256::new();
    let mut buffer = [0u8; 65536];
    let mut total = 0;
    let mut reported = 0;
    loop {
        let count = response
            .read(&mut buffer)
            .map_err(|_| "설치파일 다운로드가 중단되었습니다.")?;
        if count == 0 {
            break;
        }
        total += count as u64;
        if total > expected {
            return Err("설치파일 크기가 서명된 범위를 넘었습니다.".into());
        }
        file.write_all(&buffer[..count])
            .map_err(|_| "업데이트 임시 파일을 저장하지 못했습니다.")?;
        hash.update(&buffer[..count]);
        if total - reported >= 256 * 1024 || total == expected {
            progress(total, expected);
            reported = total;
        }
    }
    if total != expected || hex(&hash.finalize()) != candidate.manifest.sha256.to_ascii_lowercase()
    {
        return Err("설치파일이 변조되었거나 손상되어 설치를 차단했습니다.".into());
    }
    file.sync_all()
        .map_err(|_| "업데이트 파일을 확정하지 못했습니다.".into())
}

// 실행 직전 읽기 전용 잠금을 잡은 파일을 다시 검사해 저장 후 교체도 차단합니다.
pub fn verify_file(file: &mut std::fs::File, manifest: &Manifest) -> Result<()> {
    let mut hash = Sha256::new();
    let mut total = 0;
    let mut buffer = [0u8; 65536];
    loop {
        let count = file
            .read(&mut buffer)
            .map_err(|_| "설치 직전 파일을 검사하지 못했습니다.")?;
        if count == 0 {
            break;
        }
        total += count as u64;
        if total > manifest.size {
            return Err("설치 직전 파일 크기가 변경되었습니다.".into());
        }
        hash.update(&buffer[..count]);
    }
    if total != manifest.size || hex(&hash.finalize()) != manifest.sha256.to_ascii_lowercase() {
        return Err("설치 직전 파일 검증에 실패했습니다.".into());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    // HTTPS라도 다른 호스트·인증 정보·포트·도메인 위장은 다운로드 대상으로 인정하지 않습니다.
    #[test]
    fn only_github_asset_hosts_are_allowed() {
        assert!(allowed_asset_url(
            &Url::parse("https://release-assets.githubusercontent.com/a?token=x").unwrap()
        ));
        for url in [
            "http://release-assets.githubusercontent.com/a",
            "https://evil.test/a",
            "https://release-assets.githubusercontent.com.evil.test/a",
            "https://user@objects.githubusercontent.com/a",
            "https://objects.githubusercontent.com:444/a",
        ] {
            assert!(!allowed_asset_url(&Url::parse(url).unwrap()), "{url}");
        }
    }
    // 정상 서명과 본문·키 변조를 구분하여 검증 실패를 확인합니다.
    #[test]
    fn signed_metadata_rejects_modified_bytes_and_other_key() {
        let bytes = include_bytes!("fixtures/manifest.json");
        let signature = include_bytes!("fixtures/manifest.json.minisig");
        let key = include_str!("fixtures/test-only.pub");
        assert!(signed_manifest(bytes, signature, key).is_ok());
        let mut changed = bytes.to_vec();
        changed.push(b' ');
        assert!(signed_manifest(&changed, signature, key).is_err());
        assert!(signed_manifest(bytes, signature, PUBLIC_KEY).is_err());
        assert!(signed_manifest(bytes, b"invalid", key).is_err());
    }

    // 저장소·태그·실행파일과 버전을 검증하여 다른 제품과 구버전 설치를 막습니다.
    #[test]
    fn identity_and_version_are_bound_to_signed_metadata() {
        let mut manifest: Manifest =
            serde_json::from_slice(include_bytes!("fixtures/manifest.json")).unwrap();
        assert!(validate(&manifest, "v1.2.3", "1.2.2").unwrap());
        assert!(!validate(&manifest, "v1.2.3", "1.2.3").unwrap());
        assert!(!validate(&manifest, "v1.2.3", "1.2.4").unwrap());
        assert!(validate(&manifest, "v1.2.4", "1.2.2").is_err());
        manifest.repository_id += 1;
        assert!(validate(&manifest, "v1.2.3", "1.2.2").is_err());
        manifest.repository_id -= 1;
        manifest.asset = "other.exe".into();
        assert!(validate(&manifest, "v1.2.3", "1.2.2").is_err());
    }

    // 다운로드한 파일이 실제로 서명된 크기와 해시를 만족하는지 검사합니다.
    #[test]
    fn installation_bytes_must_match_signed_hash_and_size() {
        use std::io::{Seek, SeekFrom};
        let manifest: Manifest =
            serde_json::from_slice(include_bytes!("fixtures/manifest.json")).unwrap();
        let mut file = tempfile::tempfile().unwrap();
        file.write_all(b"EzShot update verification test only")
            .unwrap();
        file.rewind().unwrap();
        assert!(verify_file(&mut file, &manifest).is_ok());
        file.seek(SeekFrom::Start(0)).unwrap();
        file.write_all(b"X").unwrap();
        file.rewind().unwrap();
        assert!(verify_file(&mut file, &manifest).is_err());
        file.set_len(1).unwrap();
        file.rewind().unwrap();
        assert!(verify_file(&mut file, &manifest).is_err());
    }
}
