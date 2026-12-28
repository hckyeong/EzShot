use super::{
    Cancellation, HostResult, check,
    model::{Tick, range, seconds},
    storage::{backup, io_status, read, wide, write},
};
use ezshot_native::{
    library_catalog as catalog, library_files as files, library_roots as roots,
    library_validation as validation, media,
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    path::{Path, PathBuf},
    ptr::{self, NonNull},
    sync::Arc,
};
use uuid::Uuid;
use windows::Win32::{
    Foundation::{FILETIME, SYSTEMTIME},
    Security::Cryptography::{BCRYPT_SHA256_ALG_HANDLE, BCryptHash},
    System::{SystemInformation::GetSystemTime, Time::FileTimeToSystemTime},
};

const INDEX_LIMIT: u64 = 64 * 1024 * 1024;
const JOURNAL_LIMIT: u64 = 65_536;
const STORAGE_LIMIT: u64 = 1024 * 1024;
const FILETIME_EPOCH: i64 = 504_911_232_000_000_000;

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub(super) struct Asset {
    pub id: Uuid,
    pub video_path: PathBuf,
    pub duration: Tick,
    pub width: i32,
    pub height: i32,
    pub frame_rate_numerator: i32,
    pub frame_rate_denominator: i32,
    pub name: String,
    pub created_at: String,
    pub ownership: i32,
    pub audio_kind: i32,
    #[serde(default)]
    pub audio_path: Option<PathBuf>,
    #[serde(default)]
    pub audio_offset: Tick,
    #[serde(default)]
    pub removed_from_library: bool,
    #[serde(default)]
    pub source_deleted: bool,
    #[serde(default)]
    pub imported_file_length: Option<i64>,
    #[serde(default)]
    pub imported_last_write_utc: Option<String>,
}

impl Asset {
    // 실제 원본과 등록된 별도 소리가 함께 남아 있는지 확인합니다.
    pub fn available(&self) -> bool {
        !self.source_deleted
            && self.video_path.is_file()
            && (self.audio_kind != 2 || self.audio_path.as_ref().is_some_and(|path| path.is_file()))
    }

    // Rust 보관소의 원본 정보·소유권·오디오 불변식을 적용합니다.
    fn validate(&self) -> HostResult<()> {
        let (video, audio) = self.path_values();
        let name: Vec<_> = self.name.encode_utf16().collect();
        let item = validation::Descriptor {
            id: self.id.to_bytes_le(),
            duration: self.duration.0,
            offset: self.audio_offset.0,
            width: self.width,
            height: self.height,
            numerator: self.frame_rate_numerator,
            denominator: self.frame_rate_denominator,
            ownership: self.ownership,
            audio_kind: self.audio_kind,
            flags: self.flags(),
        };
        check(
            unsafe {
                validation::ezshot_library_asset_validate(
                    &item,
                    range(&video),
                    range(&audio),
                    range(&name),
                )
            },
            "영상 원본 정보 검사",
        )
    }

    // 삭제 및 목록 제외는 카탈로그의 기존 독립 비트에 맞춥니다.
    fn flags(&self) -> u32 {
        u32::from(self.removed_from_library) | (u32::from(self.source_deleted) << 1)
    }

    // 네이티브 호출에 살아 있는 원본 경로 버퍼를 준비합니다.
    fn path_values(&self) -> (Vec<u16>, Vec<u16>) {
        (
            wide(&self.video_path),
            self.audio_path.as_deref().map(wide).unwrap_or_default(),
        )
    }

    // 기존 영상 목록의 공개 필드와 원본 존재 상태를 보냅니다.
    pub fn snapshot(&self) -> Value {
        json!({"id":self.id,"name":self.name,"duration":seconds(self.duration.0),"width":self.width,"height":self.height,
            "createdAt":self.created_at,"frameRateNumerator":self.frame_rate_numerator,"frameRateDenominator":self.frame_rate_denominator,
            "managed":self.ownership == 0,"hasAudio":self.audio_kind != 0,"available":self.available()})
    }
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Configuration {
    library_id: Uuid,
    current_recording_directory: PathBuf,
    managed_directories: Vec<PathBuf>,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Owner {
    library_id: Uuid,
    root_directory: PathBuf,
}

#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Journal {
    asset: Asset,
    video_length: i64,
    audio_length: Option<i64>,
    ready: bool,
}

struct Catalog(NonNull<catalog::Catalog>);
// 카탈로그 자체가 네이티브 잠금으로 공유되며 마지막 Arc에서 해제됩니다.
unsafe impl Send for Catalog {}
unsafe impl Sync for Catalog {}

impl Drop for Catalog {
    // 목록 색인과 등록된 사용권 상태를 최종 해제합니다.
    fn drop(&mut self) {
        unsafe { catalog::ezshot_library_catalog_destroy(self.0.as_ptr()) };
    }
}

struct Prepared(*mut catalog::Prepared);
impl Drop for Prepared {
    // 게시 성공과 실패 모두에서 빈 준비 핸들을 반환합니다.
    fn drop(&mut self) {
        unsafe { catalog::ezshot_library_catalog_prepared_destroy(self.0) };
    }
}

pub(super) struct Lease {
    catalog: Arc<Catalog>,
    id: Uuid,
    release: u32,
}
impl Drop for Lease {
    // 취소나 실패 후에도 원본 사용권 또는 삭제 예약을 해제합니다.
    fn drop(&mut self) {
        let _ = self.catalog.lease(self.release, self.id, 0);
    }
}

impl Catalog {
    // 동일한 원본에 대한 임대와 삭제 예약을 Rust 카탈로그에서 결정합니다.
    fn lease(&self, mode: u32, id: Uuid, flags: u32) -> HostResult<i32> {
        let mut result = 0;
        check(
            unsafe {
                catalog::ezshot_library_catalog_lease(
                    self.0.as_ptr(),
                    mode,
                    catalog::Identity {
                        bytes: id.to_bytes_le(),
                    },
                    flags,
                    &mut result,
                )
            },
            "영상 원본 사용권 처리",
        )?;
        Ok(result)
    }
}

struct Roots(NonNull<roots::Roots>);
// 루트 명령은 작업공간에서 직렬화되며 핸들을 독점 소유합니다.
unsafe impl Send for Roots {}
impl Drop for Roots {
    // 보관소의 등록 루트 검증 상태를 해제합니다.
    fn drop(&mut self) {
        unsafe { roots::ezshot_library_roots_destroy(self.0.as_ptr()) };
    }
}

struct Transaction(*mut files::Transaction);
impl Transaction {
    // 색인 저장 뒤에만 복사본 또는 원본 삭제 작업을 확정합니다.
    fn finish(self) -> HostResult<()> {
        let mut error = 0;
        io_status(
            unsafe { files::ezshot_library_transaction_finish(self.0, 1, &mut error) },
            error,
            "영상 보관소 파일 작업 확정",
        )
    }
}
impl Drop for Transaction {
    // 미확정 파일 작업은 네이티브 트랜잭션 수명이 복구합니다.
    fn drop(&mut self) {
        unsafe { files::ezshot_library_transaction_destroy(self.0) };
    }
}

pub(super) struct Library {
    root: PathBuf,
    configuration: Configuration,
    catalog: Arc<Catalog>,
    roots: Roots,
    pub assets: Vec<Asset>,
}

impl Library {
    // 기존 카탈로그, 관리 루트 및 중단된 작업의 저널을 복구합니다.
    pub fn open(root: PathBuf, cancel: &Cancellation) -> HostResult<Self> {
        let default_root = root.join("assets");
        let config_path = root.join("library-storage.json");
        no_reparse(&config_path)?;
        no_reparse(&backup(&config_path))?;
        let config = match read::<Configuration>(&config_path, STORAGE_LIMIT, cancel) {
            Ok(Some(value)) => value,
            Ok(None) => {
                read(&backup(&config_path), STORAGE_LIMIT, cancel)?.unwrap_or(Configuration {
                    library_id: Uuid::new_v4(),
                    current_recording_directory: default_root.clone(),
                    managed_directories: vec![default_root.clone()],
                })
            }
            Err(first) => read(&backup(&config_path), STORAGE_LIMIT, cancel)?.ok_or(first)?,
        };
        let mut handle = ptr::null_mut();
        let text = wide(&default_root);
        check(
            unsafe { roots::ezshot_library_roots_create(range(&text), &mut handle) },
            "영상 보관소 준비",
        )?;
        let roots = Roots(NonNull::new(handle).ok_or("영상 보관소를 준비할 수 없습니다.")?);
        let mut handle = ptr::null_mut();
        check(
            unsafe { catalog::ezshot_library_catalog_create(&mut handle) },
            "영상 목록 준비",
        )?;
        let catalog = Arc::new(Catalog(
            NonNull::new(handle).ok_or("영상 목록을 준비할 수 없습니다.")?,
        ));
        let mut library = Self {
            root,
            configuration: config,
            catalog,
            roots,
            assets: vec![],
        };
        let empty = Path::new("");
        library.root_command(
            0,
            empty,
            empty,
            library.configuration.library_id,
            false,
            cancel,
        )?;
        for path in &library.configuration.managed_directories {
            library.root_command(2, path, empty, Uuid::nil(), false, cancel)?;
            library.root_command(1, path, empty, Uuid::nil(), false, cancel)?;
        }
        let registry = library.root.join("managed-roots");
        let registrations = if library
            .root_command(13, &registry, empty, Uuid::nil(), false, cancel)?
            .1
        {
            no_reparse(&registry)?;
            library
                .root_command(16, &registry, empty, Uuid::nil(), false, cancel)?
                .0
        } else {
            Vec::new()
        };
        for record in registrations {
            no_reparse(&record)?;
            let entry: Owner =
                read(&record, JOURNAL_LIMIT, cancel)?.ok_or("영상 보관소 등록 기록이 없습니다.")?;
            library.root_command(
                18,
                &entry.root_directory,
                empty,
                entry.library_id,
                false,
                cancel,
            )?;
            library.root_command(1, &entry.root_directory, empty, Uuid::nil(), false, cancel)?;
        }
        library.root_command(
            10,
            library.directory(),
            library.directory(),
            Uuid::nil(),
            false,
            cancel,
        )?;
        library.configuration.managed_directories = library
            .root_command(8, empty, empty, Uuid::nil(), false, cancel)?
            .0;
        for path in &library.configuration.managed_directories {
            library.owner(path, false, cancel)?;
        }
        if !config_path.is_file() && !backup(&config_path).is_file() {
            write(&config_path, &library.configuration, false, cancel)?;
        }

        let index = library.index();
        no_reparse(&index)?;
        no_reparse(&backup(&index))?;
        let assets = match library.read_index(&index, cancel) {
            Ok(Some(assets)) => assets,
            primary => {
                cancel.check()?;
                if let Some(assets) = library.read_index(&backup(&index), cancel)? {
                    if primary.is_err() {
                        library.root_command(
                            14,
                            &backup(&index),
                            &index,
                            Uuid::nil(),
                            false,
                            cancel,
                        )?;
                    }
                    assets
                } else {
                    primary?.unwrap_or_default()
                }
            }
        };
        let prepared = library.prepare(&assets)?;
        check(
            unsafe {
                catalog::ezshot_library_catalog_publish(library.catalog.0.as_ptr(), prepared.0)
            },
            "영상 목록 게시",
        )?;
        library.assets = assets;
        library.recover(cancel)?;
        Ok(library)
    }

    // 현재 설정의 관리 영상 저장소 위치를 반환합니다.
    pub fn directory(&self) -> &Path {
        &self.configuration.current_recording_directory
    }

    // 기존 원본 JSON 인덱스 경로를 반환합니다.
    fn index(&self) -> PathBuf {
        self.root.join("library.json")
    }

    // 저장 목록의 소유 경로와 전체 카탈로그를 게시 전에 검증합니다.
    fn read_index(&self, path: &Path, cancel: &Cancellation) -> HostResult<Option<Vec<Asset>>> {
        let Some(assets) = read::<Vec<Asset>>(path, INDEX_LIMIT, cancel)? else {
            return Ok(None);
        };
        for asset in &assets {
            asset.validate()?;
            if asset.ownership == 0 {
                self.validate_managed(asset, cancel)?;
            }
        }
        self.prepare(&assets)?;
        Ok(Some(assets))
    }

    // 소유 표시가 필요한 루트만 기존 카탈로그 아이디와 원본 경로를 대조합니다.
    fn owner(&self, path: &Path, required: bool, cancel: &Cancellation) -> HostResult<()> {
        if !self
            .root_command(5, path, Path::new(""), Uuid::nil(), required, cancel)?
            .1
        {
            return Ok(());
        }
        let marker = path.join(".ezshot-owner.json");
        no_reparse(&marker)?;
        let owner: Owner =
            read(&marker, JOURNAL_LIMIT, cancel)?.ok_or("저장 폴더의 앱 소유 정보가 없습니다.")?;
        self.root_command(
            7,
            &owner.root_directory,
            path,
            owner.library_id,
            false,
            cancel,
        )?;
        Ok(())
    }

    // 기존 파일 소유 규칙으로 폴더 식별자와 원본 자식 경로를 검증합니다.
    fn validate_managed(&self, asset: &Asset, cancel: &Cancellation) -> HostResult<()> {
        self.root_command(
            6,
            &asset.video_path,
            asset.audio_path.as_deref().unwrap_or(Path::new("")),
            asset.id,
            false,
            cancel,
        )?;
        Ok(())
    }

    // 네이티브 저장 루트 명령의 결과를 독립 경로 목록으로 읽습니다.
    fn root_command(
        &self,
        mode: u32,
        first: &Path,
        second: &Path,
        id: Uuid,
        flag: bool,
        cancel: &Cancellation,
    ) -> HostResult<(Vec<PathBuf>, bool)> {
        let first = wide(first);
        let second = wide(second);
        let mut output = ptr::null_mut();
        let (mut length, mut value, mut error) = (0, 0, 0);
        let (cb, ctx) = cancel.native_parts();
        io_status(
            unsafe {
                roots::ezshot_library_roots_command(
                    self.roots.0.as_ptr(),
                    mode,
                    roots::Identity {
                        bytes: id.to_bytes_le(),
                    },
                    u32::from(flag),
                    range(&first),
                    range(&second),
                    cb,
                    ctx,
                    &mut output,
                    &mut length,
                    &mut value,
                    &mut error,
                )
            },
            error,
            "영상 저장 폴더 처리",
        )?;
        if output.is_null() {
            return Ok((vec![], value != 0));
        }
        let mut text = vec![0; length];
        let status =
            unsafe { roots::ezshot_library_roots_text_copy(output, text.as_mut_ptr(), length) };
        unsafe { roots::ezshot_library_roots_text_destroy(output) };
        check(status, "영상 저장 폴더 읽기")?;
        use std::os::windows::ffi::OsStringExt;
        let paths = text
            .split(|unit| *unit == 0)
            .filter(|part| !part.is_empty())
            .map(|part| PathBuf::from(std::ffi::OsString::from_wide(part)))
            .collect();
        Ok((paths, value != 0))
    }

    // 색인을 준비하며 모든 파일명과 각 슬라이스의 범위를 네이티브 엔진에 전달합니다.
    fn prepare(&self, assets: &[Asset]) -> HostResult<Prepared> {
        let mut text = Vec::new();
        let mut items = Vec::with_capacity(assets.len());
        for asset in assets {
            let (video, audio) = asset.path_values();
            let video_start =
                u32::try_from(text.len()).map_err(|_| "영상 경로 목록이 너무 큽니다.")?;
            text.extend(&video);
            let audio_start =
                u32::try_from(text.len()).map_err(|_| "영상 경로 목록이 너무 큽니다.")?;
            text.extend(&audio);
            items.push(catalog::Input {
                id: asset.id.to_bytes_le(),
                ownership: asset.ownership,
                flags: asset.flags(),
                audio_kind: asset.audio_kind,
                video_start,
                video_length: video.len() as u32,
                audio_start,
                audio_length: audio.len() as u32,
            });
        }
        let mut handle = ptr::null_mut();
        check(
            unsafe {
                catalog::ezshot_library_catalog_prepare(range(&items), range(&text), &mut handle)
            },
            "영상 색인 준비",
        )?;
        Ok(Prepared(handle))
    }

    // 목록과 준비된 네이티브 색인을 저장 성공 뒤에 한 번에 게시합니다.
    fn commit(&mut self, assets: Vec<Asset>, cancel: &Cancellation) -> HostResult<()> {
        let prepared = self.prepare(&assets)?;
        write(&self.index(), &assets, true, cancel)?;
        check(
            unsafe { catalog::ezshot_library_catalog_publish(self.catalog.0.as_ptr(), prepared.0) },
            "영상 목록 게시",
        )?;
        self.assets = assets;
        Ok(())
    }

    // Rust 카탈로그가 계산한 소유권별 변경 계획을 현재 모델 값에 연결합니다.
    fn plan(&self, mode: u32, id: Uuid) -> HostResult<(Vec<Asset>, i32)> {
        let mut plan = ptr::null_mut();
        let mut length = 0;
        let mut target = -1;
        check(
            unsafe {
                catalog::ezshot_library_catalog_plan(
                    self.catalog.0.as_ptr(),
                    mode,
                    catalog::Identity {
                        bytes: id.to_bytes_le(),
                    },
                    &mut plan,
                    &mut length,
                    &mut target,
                )
            },
            "영상 목록 변경 계획",
        )?;
        let mut choices = vec![
            catalog::Choice {
                id: [0; 16],
                index: 0,
                flags: 0
            };
            length
        ];
        let status = unsafe {
            catalog::ezshot_library_catalog_plan_copy(plan, choices.as_mut_ptr(), length)
        };
        unsafe { catalog::ezshot_library_catalog_plan_destroy(plan) };
        check(status, "영상 목록 변경 계획 읽기")?;
        let values = choices
            .into_iter()
            .map(|c| {
                let mut asset = self.assets[c.index as usize].clone();
                asset.removed_from_library = c.flags & 1 != 0;
                asset.source_deleted = c.flags & 2 != 0;
                asset
            })
            .collect();
        Ok((values, target))
    }

    // 공유 경로 여부와 중복 식별자 검증을 Rust 카탈로그에 위임합니다.
    fn query(&self, kind: u32, asset: &Asset) -> HostResult<bool> {
        let (video, audio) = asset.path_values();
        let mut result = 0;
        check(
            unsafe {
                catalog::ezshot_library_catalog_query(
                    self.catalog.0.as_ptr(),
                    kind,
                    catalog::Identity {
                        bytes: asset.id.to_bytes_le(),
                    },
                    range(&video),
                    range(&audio),
                    &mut result,
                )
            },
            "영상 원본 조회",
        )?;
        Ok(result != 0)
    }

    // 영상 처리 세션에서 실제 원본을 사용할 동안 카탈로그 임대를 유지합니다.
    pub fn acquire(&self, id: Uuid) -> HostResult<Lease> {
        self.catalog.lease(0, id, 0)?;
        Ok(Lease {
            catalog: self.catalog.clone(),
            id,
            release: 1,
        })
    }

    // 목록에서 사용자가 선택 가능한 등록 원본을 조회합니다.
    pub fn asset(&self, id: Uuid) -> HostResult<&Asset> {
        self.assets
            .iter()
            .find(|a| a.id == id && !a.removed_from_library)
            .ok_or_else(|| "선택한 영상 원본이 없습니다.".into())
    }

    // 모든 프로젝트와 이력에서 제거해야 하는 원본 식별자를 반환합니다.
    pub fn removed_ids(&self) -> HostResult<Vec<Uuid>> {
        Ok(self
            .plan(6, Uuid::nil())?
            .0
            .into_iter()
            .map(|asset| asset.id)
            .collect())
    }

    // 경로 중복 없이 실제 보관 크기를 계산한 결과를 반환합니다.
    pub fn bytes(&self) -> HostResult<i64> {
        let mut bytes = 0;
        check(
            unsafe {
                catalog::ezshot_library_catalog_storage_bytes(self.catalog.0.as_ptr(), &mut bytes)
            },
            "영상 저장소 용량 계산",
        )?;
        Ok(bytes)
    }

    // 외부 원본은 복사하지 않으며 변경되지 않은 등록 값만 재사용합니다.
    pub fn import_external(&mut self, input: &Path, cancel: &Cancellation) -> HostResult<Asset> {
        let path = std::path::absolute(input).map_err(|e| e.to_string())?;
        fingerprint(&path, 3, None)?;
        let original = fingerprint(&path, 0, None)?;
        let modified = datetime(original.modified)?;
        if let Some(asset) = self.assets.iter().find(|a| {
            !a.removed_from_library
                && a.available()
                && a.imported_file_length == Some(original.length)
                && a.imported_last_write_utc.as_deref() == Some(&modified)
                && a.video_path
                    .as_os_str()
                    .to_string_lossy()
                    .eq_ignore_ascii_case(&path.as_os_str().to_string_lossy())
        }) {
            return Ok(asset.clone());
        }
        let info = probe(&path, true, cancel)?;
        let file_length = original.length;
        fingerprint(&path, 1, Some(original))?;
        let mut asset = from_probe(path, info);
        asset.imported_file_length = Some(file_length);
        asset.imported_last_write_utc = Some(modified);
        asset.validate()?;
        self.query(0, &asset)?;
        let mut assets = self.assets.clone();
        assets.push(asset.clone());
        self.commit(assets, cancel)?;
        Ok(asset)
    }

    // 관리 녹화를 검증한 루트에 별도 복사하고 복구 가능한 저널과 색인을 확정합니다.
    pub fn import_recording(
        &mut self,
        mut asset: Asset,
        cancel: &Cancellation,
    ) -> HostResult<Uuid> {
        asset.validate()?;
        self.query(0, &asset)?;
        let managed_root = self.directory().to_path_buf();
        if managed_root == self.root.join("assets") {
            self.root_command(11, &managed_root, Path::new(""), Uuid::nil(), false, cancel)?;
        }
        self.owner(&managed_root, true, cancel)?;
        let directory = managed_root.join(asset.id.simple().to_string());
        let (source_video, source_audio) = asset.path_values();
        let video_length = length(&asset.video_path)?;
        let audio_length = asset.audio_path.as_deref().map(length).transpose()?;
        if video_length == 0 || audio_length == Some(0) {
            return Err("녹화 원본이 비어 있습니다.".into());
        }
        let extension = asset
            .video_path
            .extension()
            .ok_or("녹화 파일의 확장자가 없습니다.")?;
        let video = directory.join("video").with_extension(extension);
        let audio = asset
            .audio_path
            .as_ref()
            .map(|path| {
                path.extension()
                    .map(|ext| directory.join("audio").with_extension(ext))
                    .ok_or("녹화 오디오 확장자가 없습니다.")
            })
            .transpose()?;
        asset.video_path = video;
        asset.audio_path = audio;
        asset.ownership = 0;
        self.validate_managed(&asset, cancel)?;
        let mut journal = Journal {
            asset: asset.clone(),
            video_length,
            audio_length,
            ready: false,
        };
        let pending = serde_json::to_vec(&journal).map_err(|e| e.to_string())?;
        journal.ready = true;
        let ready = serde_json::to_vec(&journal).map_err(|e| e.to_string())?;
        let paths = OwnedPaths::new(&asset)?;
        let mut handle = ptr::null_mut();
        let mut error = 0;
        let (cb, ctx) = cancel.native_parts();
        io_status(
            unsafe {
                files::ezshot_library_import_begin(
                    paths.native(),
                    range(&source_video),
                    range(&source_audio),
                    video_length,
                    audio_length.unwrap_or(-1),
                    range(&pending),
                    range(&ready),
                    cb,
                    ctx,
                    &mut handle,
                    &mut error,
                )
            },
            error,
            "녹화 원본 가져오기",
        )?;
        let transaction = Transaction(handle);
        let mut assets = self.assets.clone();
        assets.push(asset.clone());
        self.commit(assets, cancel)?;
        transaction.finish()?;
        Ok(asset.id)
    }

    // 관리 원본은 확인 후 파일 트랜잭션을 사용하고 외부 원본은 등록만 해제합니다.
    pub fn remove(&mut self, asset: &Asset, cancel: &Cancellation) -> HostResult<bool> {
        if !asset.available() || asset.ownership == 1 {
            let (new, target) = self.plan(if asset.available() { 0 } else { 1 }, asset.id)?;
            if target < 0 {
                return Ok(false);
            }
            self.commit(new, cancel)?;
            return Ok(true);
        }
        if self.catalog.lease(2, asset.id, 1)? < 0 {
            return Ok(false);
        }
        let _lease = Lease {
            catalog: self.catalog.clone(),
            id: asset.id,
            release: 3,
        };
        if self.query(3, asset)? {
            return Err("다른 영상 항목이 같은 파일을 사용합니다.".into());
        }
        self.delete_managed(asset, 3, cancel)?;
        Ok(true)
    }

    // 앱 소유가 확인된 파일만 삭제 저널과 함께 이동합니다.
    fn delete_managed(
        &mut self,
        asset: &Asset,
        mode: u32,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        self.validate_managed(asset, cancel)?;
        let paths = OwnedPaths::new(asset)?;
        self.owner(
            asset
                .video_path
                .parent()
                .and_then(Path::parent)
                .ok_or("영상 저장 폴더가 없습니다.")?,
            true,
            cancel,
        )?;
        let journal = serde_json::to_vec(&Journal {
            asset: asset.clone(),
            video_length: 0,
            audio_length: None,
            ready: true,
        })
        .map_err(|e| e.to_string())?;
        let mut handle = ptr::null_mut();
        let mut error = 0;
        let (cb, ctx) = cancel.native_parts();
        io_status(
            unsafe {
                files::ezshot_library_delete_begin(
                    paths.native(),
                    range(&journal),
                    cb,
                    ctx,
                    &mut handle,
                    &mut error,
                )
            },
            error,
            "관리 녹화 파일 삭제",
        )?;
        let transaction = Transaction(handle);
        let (assets, _) = self.plan(mode, asset.id)?;
        self.commit(assets, cancel)?;
        transaction.finish()
    }

    // Windows 세션 변경에서 외부 파일을 두고 앱 관리 녹화의 기존 정리 순서를 따릅니다.
    pub fn clear_session(&mut self, cancel: &Cancellation) -> HostResult<()> {
        no_reparse(&self.index())?;
        no_reparse(&backup(&self.index()))?;
        self.catalog.lease(4, Uuid::nil(), 0)?;
        let _lease = Lease {
            catalog: self.catalog.clone(),
            id: Uuid::nil(),
            release: 5,
        };
        let (assets, _) = self.plan(4, Uuid::nil())?;
        for asset in &assets {
            self.validate_managed(asset, cancel)?;
            self.owner(
                asset
                    .video_path
                    .parent()
                    .and_then(Path::parent)
                    .ok_or("영상 저장 폴더가 없습니다.")?,
                true,
                cancel,
            )?;
        }
        self.commit(assets, cancel)?;
        for asset in self.assets.clone() {
            if self.query(6, &asset)? {
                return Err("관리 녹화 경로가 중복되어 정리할 수 없습니다.".into());
            }
            self.delete_managed(&asset, 2, cancel)?;
        }
        for directory in self.managed_folders(cancel)? {
            if directory.join(".delete.json").is_file() || directory.join(".import.json").is_file()
            {
                return Err("이전 녹화 파일 정리가 끝나지 않았습니다.".into());
            }
        }
        self.commit(vec![], cancel)?;
        self.commit(vec![], cancel)
    }

    // 루트 변경 뒤 과거 등록과 복구 기록은 유지하고 현재 녹화 위치만 바꿉니다.
    pub fn change_directory(&mut self, selected: &Path, cancel: &Cancellation) -> HostResult<()> {
        if !selected.is_absolute() {
            return Err("영상 저장 폴더는 절대 경로여야 합니다.".into());
        }
        if selected == self.directory() {
            return Ok(());
        }
        let empty = Path::new("");
        let target = self
            .root_command(4, selected, empty, Uuid::nil(), false, cancel)?
            .0
            .into_iter()
            .next()
            .ok_or("영상 저장 경로가 없습니다.")?;
        self.root_command(17, &target, empty, Uuid::nil(), false, cancel)?;
        self.root_command(11, &target, empty, Uuid::nil(), false, cancel)?;
        let marker = target.join(".ezshot-owner.json");
        let owner = Owner {
            library_id: self.configuration.library_id,
            root_directory: target.clone(),
        };
        no_reparse(&marker)?;
        if !marker.is_file() {
            write(&marker, &owner, false, cancel)?;
        }
        let existing: Owner =
            read(&marker, JOURNAL_LIMIT, cancel)?.ok_or("영상 저장소 소유 기록이 없습니다.")?;
        self.root_command(
            7,
            &existing.root_directory,
            &target,
            existing.library_id,
            false,
            cancel,
        )?;
        let mut digest = [0u8; 32];
        let key = target.to_string_lossy().to_uppercase();
        unsafe { BCryptHash(BCRYPT_SHA256_ALG_HANDLE, None, key.as_bytes(), &mut digest) }
            .ok()
            .map_err(|e| e.to_string())?;
        let key = digest
            .iter()
            .map(|byte| format!("{byte:02X}"))
            .collect::<String>();
        write(
            &self.root.join("managed-roots").join(format!("{key}.json")),
            &owner,
            false,
            cancel,
        )?;
        let paths = self
            .root_command(9, &target, empty, Uuid::nil(), false, cancel)?
            .0;
        let configuration = Configuration {
            library_id: owner.library_id,
            current_recording_directory: target.clone(),
            managed_directories: paths,
        };
        write(
            &self.root.join("library-storage.json"),
            &configuration,
            true,
            cancel,
        )?;
        self.root_command(1, &target, empty, Uuid::nil(), false, cancel)?;
        self.configuration = configuration;
        Ok(())
    }

    // 소유 경로 바로 아래의 GUID 폴더만 후속 트랜잭션 복구 대상으로 얻습니다.
    fn managed_folders(&self, cancel: &Cancellation) -> HostResult<Vec<PathBuf>> {
        let mut result = Vec::new();
        for root in &self.configuration.managed_directories {
            self.owner(root, false, cancel)?;
            if !root.is_dir() {
                continue;
            }
            let paths = self
                .root_command(15, root, Path::new(""), Uuid::nil(), false, cancel)?
                .0;
            for path in paths {
                if folder_id(&path).is_some() {
                    no_reparse(&path)?;
                    result.push(path);
                }
            }
        }
        Ok(result)
    }

    // 중단된 복사·삭제를 색인 상태와 검증된 저널에 따라 복구합니다.
    fn recover(&mut self, cancel: &Cancellation) -> HostResult<()> {
        for directory in self.managed_folders(cancel)? {
            cancel.check()?;
            for is_import in [false, true] {
                let journal_path = directory.join(if is_import {
                    ".import.json"
                } else {
                    ".delete.json"
                });
                no_reparse(&journal_path)?;
                let Some(journal) = read::<Journal>(&journal_path, JOURNAL_LIMIT, cancel)? else {
                    continue;
                };
                let asset = journal.asset;
                if asset.ownership != 0
                    || folder_id(&directory) != Some(asset.id)
                    || !asset
                        .video_path
                        .parent()
                        .is_some_and(|parent| parent == directory)
                {
                    return Err("영상 복구 파일의 소유 경로가 일치하지 않습니다.".into());
                }
                asset.validate()?;
                self.validate_managed(&asset, cancel)?;
                let paths = OwnedPaths::new(&asset)?;
                let mut error = 0;
                let mode = if !is_import {
                    if self.query(5, &asset)? { 0 } else { 1 }
                } else if self.query(2, &asset)? {
                    3
                } else if journal.ready {
                    let mut valid = 0;
                    io_status(
                        unsafe {
                            files::ezshot_library_expected(
                                paths.native(),
                                journal.video_length,
                                journal.audio_length.unwrap_or(-1),
                                &mut valid,
                                &mut error,
                            )
                        },
                        error,
                        "녹화 복사본 복구 검사",
                    )?;
                    if valid == 0 {
                        return Err("중단된 녹화 복사본이 손상되었습니다.".into());
                    }
                    let mut values = self.assets.clone();
                    values.push(asset);
                    self.commit(values, cancel)?;
                    3
                } else if self.query(4, &asset)? {
                    continue;
                } else {
                    2
                };
                io_status(
                    unsafe { files::ezshot_library_recover(paths.native(), mode, &mut error) },
                    error,
                    "영상 보관소 작업 복구",
                )?;
            }
        }
        Ok(())
    }
}

// 보관소의 연결점이나 심볼릭 링크를 기존 네이티브 경로 검사로 차단합니다.
fn no_reparse(path: &Path) -> HostResult<()> {
    let text = wide(path);
    let mut error = 0;
    io_status(
        unsafe { files::ezshot_library_no_reparse(range(&text), &mut error) },
        error,
        "영상 보관 경로 검사",
    )
}

// 관리 원본 폴더는 Windows GUID의 구분자 없는 형식만 허용합니다.
fn folder_id(path: &Path) -> Option<Uuid> {
    let name = path.file_name()?.to_str()?;
    if name.len() != 32 {
        return None;
    }
    Uuid::parse_str(name).ok()
}

struct OwnedPaths {
    directory: Vec<u16>,
    video: Vec<u16>,
    audio: Vec<u16>,
}
impl OwnedPaths {
    // 원본 폴더·영상·별도 오디오를 네이티브 호출에 맞게 소유합니다.
    fn new(asset: &Asset) -> HostResult<Self> {
        let (video, audio) = asset.path_values();
        let directory = asset
            .video_path
            .parent()
            .ok_or("영상 원본 폴더가 없습니다.")?;
        Ok(Self {
            directory: wide(directory),
            video,
            audio,
        })
    }
    // 보관소 트랜잭션에 현재 살아 있는 경로만 빌려줍니다.
    fn native(&self) -> files::Paths {
        files::Paths {
            directory: range(&self.directory),
            video: range(&self.video),
            audio: range(&self.audio),
        }
    }
}

// 원본 파일의 길이를 복구 저널의 부호 있는 범위로 연결합니다.
fn length(path: &Path) -> HostResult<i64> {
    let metadata = std::fs::metadata(path).map_err(|e| e.to_string())?;
    i64::try_from(metadata.len()).map_err(|_| "영상 파일이 허용 크기를 넘었습니다.".into())
}

// 분석 전후 변경 확인에 같은 네이티브 파일 지문을 사용합니다.
fn fingerprint(
    path: &Path,
    mode: u32,
    expected: Option<validation::Fingerprint>,
) -> HostResult<validation::Fingerprint> {
    let text = wide(path);
    let flags = if expected.is_some() { 3 } else { 0 };
    let expected = expected.unwrap_or(validation::Fingerprint {
        length: 0,
        modified: 0,
    });
    let mut out = validation::Fingerprint {
        length: 0,
        modified: 0,
    };
    check(
        unsafe {
            validation::ezshot_library_fingerprint(range(&text), mode, &expected, flags, &mut out)
        },
        "외부 영상 원본 검사",
    )?;
    Ok(out)
}

// 배속이나 회전 변환 없이 원본 영상의 네이티브 탐색값을 읽습니다.
pub(super) fn probe(
    path: &Path,
    metadata: bool,
    cancel: &Cancellation,
) -> HostResult<media::MediaInfo> {
    let text = wide(path);
    let mut info = media::MediaInfo::default();
    let (cb, ctx) = cancel.native_parts();
    let read = if metadata {
        media::ezshot_media_metadata
    } else {
        media::ezshot_media_probe
    };
    check(
        unsafe { read(text.as_ptr(), text.len(), cb, ctx, &mut info) },
        "영상 원본 분석",
    )?;
    Ok(info)
}

// 기존 목록이 저장하는 UTC 날짜의 고정 자릿수를 생성합니다.
fn system_date(value: SYSTEMTIME) -> String {
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}",
        value.wYear, value.wMonth, value.wDay, value.wHour, value.wMinute, value.wSecond
    )
}

// 파일 지문의 Windows 시간을 정밀도를 유지한 UTC 문자열로 바꿉니다.
fn datetime(ticks: i64) -> HostResult<String> {
    let value =
        u64::try_from(ticks - FILETIME_EPOCH).map_err(|_| "영상 파일 날짜가 올바르지 않습니다.")?;
    file_date(value)
}

// Windows 파일 시각을 100나노초까지 남긴 UTC 문자열로 바꿉니다.
pub(super) fn file_date(value: u64) -> HostResult<String> {
    let file = FILETIME {
        dwLowDateTime: value as u32,
        dwHighDateTime: (value >> 32) as u32,
    };
    let mut time = SYSTEMTIME::default();
    unsafe { FileTimeToSystemTime(&file, &mut time) }.map_err(|e| e.to_string())?;
    let fraction = format!("{:07}", value % 10_000_000);
    let fraction = fraction.trim_end_matches('0');
    let date = system_date(time);
    Ok(if fraction.is_empty() {
        format!("{date}Z")
    } else {
        format!("{date}.{fraction}Z")
    })
}

// 목록 등록 시 기존 UTC 로컬 파일 공유 형식으로 현재 생성 시각을 기록합니다.
pub(super) fn now() -> String {
    let value = unsafe { GetSystemTime() };
    let date = system_date(value);
    if value.wMilliseconds == 0 {
        return format!("{date}+00:00");
    }
    let fraction = format!("{:03}", value.wMilliseconds);
    format!("{date}.{}+00:00", fraction.trim_end_matches('0'))
}

// 압축 컨테이너 전체 길이와 오디오 존재를 외부 등록 모델에 연결합니다.
fn from_probe(path: PathBuf, info: media::MediaInfo) -> Asset {
    let name = path
        .file_stem()
        .unwrap_or_default()
        .to_string_lossy()
        .into_owned();
    Asset {
        id: Uuid::new_v4(),
        video_path: path,
        duration: Tick(info.duration),
        width: info.width as i32,
        height: info.height as i32,
        frame_rate_numerator: info.fps_numerator as i32,
        frame_rate_denominator: info.fps_denominator as i32,
        name,
        created_at: now(),
        ownership: 1,
        audio_kind: i32::from(info.has_audio != 0),
        audio_path: None,
        audio_offset: Tick(0),
        removed_from_library: false,
        source_deleted: false,
        imported_file_length: None,
        imported_last_write_utc: None,
    }
}

// 표시 배치에 원본 픽셀 비율 및 90·270도 회전을 한 번만 적용합니다.
pub(super) fn display_size(asset: &Asset, cancel: &Cancellation) -> HostResult<(i32, i32)> {
    let info = probe(&asset.video_path, false, cancel)?;
    let aspect = if info.aspect_numerator == 0 || info.aspect_denominator == 0 {
        1.0
    } else {
        f64::from(info.aspect_numerator) / f64::from(info.aspect_denominator)
    };
    let width = (f64::from(info.width) * aspect).round_ties_even().max(1.0) as i32;
    let height = info.height as i32;
    Ok(if matches!(info.rotation, 90 | 270) {
        (height, width)
    } else {
        (width, height)
    })
}
