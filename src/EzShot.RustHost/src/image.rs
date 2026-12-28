mod document;
mod effects;
mod input;
mod platform;
mod scene;
pub(crate) mod skia;
mod transfer;

use crate::{
    protocol::{Cancellation, HostResponse, HostResult},
    shared::{CaptureRecord, Shared},
};
use document::Document;
use input::{catalog, point, string};
use serde_json::{Map, Value, json};
use skia::{Bitmap, Graphics, MAX_IMAGE_BYTES};
use std::{
    collections::HashSet,
    path::Path,
    sync::{Arc, Mutex, MutexGuard},
};
use uuid::Uuid;

#[derive(Default)]
struct Session {
    generation: u64,
    document: Option<Document>,
}

pub struct ImageBackend {
    shared: Arc<Shared>,
    graphics: Mutex<Option<Arc<Graphics>>>,
    state: Mutex<Session>,
    work: Mutex<Option<Cancellation>>,
    sending: Mutex<()>,
}

impl ImageBackend {
    // 이미지 창의 독립 편집 세대와 공유 사용자 설정을 연결합니다.
    pub fn new(shared: Arc<Shared>) -> Self {
        Self {
            shared,
            graphics: Mutex::new(None),
            state: Mutex::new(Session::default()),
            work: Mutex::new(None),
            sending: Mutex::new(()),
        }
    }

    // 앱 루트에 배포된 실제 렌더러를 처음 편집할 때만 한 번 엽니다.
    fn graphics(&self) -> HostResult<Arc<Graphics>> {
        let mut state = lock(&self.graphics)?;
        if let Some(graphics) = state.as_ref() {
            return Ok(graphics.clone());
        }
        let graphics = Graphics::load(&self.shared.app_dir)?;
        *state = Some(graphics.clone());
        Ok(graphics)
    }

    // 닫기·세대 검증·실제 이미지 요청을 기존 JSON과 바이너리 계약으로 처리합니다.
    pub fn handle(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        cancel.check()?;
        match method {
            "image.catalog" => return Ok(HostResponse::json(catalog().clone())),
            "image.fonts" => return Ok(HostResponse::json(json!(self.graphics()?.families()?))),
            "image.preferences.get" => return Ok(HostResponse::json(self.preferences()?)),
            "image.preferences.save" => {
                return Ok(HostResponse::json(self.remember_preferences(args, cancel)?));
            }
            "image.effect.cancel" => {
                self.cancel_work()?;
                return Ok(HostResponse::empty());
            }
            "image.close" => {
                self.close()?;
                return Ok(HostResponse::empty());
            }
            "image.history.prepareDrop"
            | "image.history.drag"
            | "image.history.transfer"
            | "image.history.save"
            | "image.history.copy" => {
                return self.transfer(method, args, cancel);
            }
            "image.history" => return Ok(HostResponse::json(self.history()?)),
            "image.history.dimensions" => {
                let item = self.find(string(args, "id", 80)?)?;
                let (width, height) = self.graphics()?.dimensions(transfer::display(&item), cancel)?;
                return Ok(HostResponse::json(json!({"width": width, "height": height})));
            }
            "image.history.thumbnail" => {
                return Ok(HostResponse::bytes(self.thumbnail(args, cancel)?));
            }
            _ => {}
        }
        let mut session = lock(&self.state)?;
        cancel.check()?;
        if method == "image.open" {
            self.open(&mut session, args, cancel)?;
            return Ok(HostResponse::json(self.state(&session)));
        }
        if method == "image.status" {
            return Ok(HostResponse::json(self.state(&session)));
        }
        generation(&session, args)?;
        if method == "image.history.delete" {
            self.delete_history(&mut session, args, cancel)?;
            return Ok(HostResponse::json(self.state(&session)));
        }
        if method == "image.paste" {
            let graphics = self.graphics()?;
            let pictures = platform::paste(&graphics, cancel)?;
            if pictures.is_empty() {
                return Err("클립보드에 붙여넣을 이미지가 없습니다.".into());
            }
            if session.document.is_none() {
                let first = &pictures[0];
                self.blank(&mut session, first.width, first.height, cancel)?;
            }
            let position = optional_position(args)?;
            session
                .document
                .as_mut()
                .unwrap()
                .insert(pictures, position, cancel)?;
            return Ok(HostResponse::json(self.state(&session)));
        }
        if method == "image.frame" && session.document.is_none() {
            return Ok(HostResponse::bytes(Document::empty_frame(cancel)?));
        }
        let document = session
            .document
            .as_mut()
            .ok_or("이미지나 빈 캔버스를 여세요.")?;
        match method {
            "image.frame" => {
                return Ok(HostResponse::bytes(
                    document.frame(flag(args, "force"), cancel)?,
                ));
            }
            "image.tool" => document.select_tool(string(args, "tool", 48)?, cancel)?,
            "image.option" => document.option(string(args, "key", 128)?, &args["value"])?,
            "image.option.interaction" if flag(args, "cancel") => document.cancel_options(),
            "image.option.interaction" => document.option_interaction(flag(args, "begin")),
            "image.zoom" => document.zoom(
                args["zoom"]
                    .as_f64()
                    .ok_or("이미지 배율이 올바르지 않습니다.")?,
            )?,
            "image.original" => document.show_original(flag(args, "show"), cancel)?,
            "image.pointer" => {
                self.with_work(cancel, || document.pointer(&args["events"], cancel))?
            }
            "image.command" => document.command(string(args, "action", 48)?, cancel)?,
            "image.text" => document.accept_text(args)?,
            "image.nudge" => document.nudge(point(args)?, flag(args, "repeat"), cancel)?,
            "image.expand" => document.expand(margins(args)?, cancel)?,
            "image.drop.preview" => {
                return Ok(HostResponse::json(document.drop_preview(args)?));
            }
            "image.sample" => {
                return Ok(HostResponse::json(json!(
                    document.sample(point(args)?, cancel)?
                )));
            }
            "image.copy" => {
                let all = flag(args, "all");
                let pixels = document.copy(all, cancel)?;
                let png = self.graphics()?.encode(&pixels, "png")?;
                platform::copy_bitmap(&pixels, &png, cancel)?;
                if all {
                    self.commit_history(document, cancel)?;
                }
            }
            "image.save" => {
                let path = Path::new(string(args, "path", 32767)?);
                let format = path
                    .extension()
                    .and_then(|text| text.to_str())
                    .ok_or("이미지 저장 형식을 선택하세요.")?
                    .to_ascii_lowercase();
                let value = document.output(cancel)?;
                let bytes = self.graphics()?.encode(&value, &format)?;
                transfer::save(path, &bytes, true, cancel)?;
                self.commit_history(document, cancel)?;
                if flag(args, "reveal") && let Some(folder) = path.parent() {
                    crate::win::shell_open(folder)
                        .map_err(|error| format!("저장은 완료됐지만 저장 폴더를 열 수 없습니다. {error}"))?;
                }
            }
            "image.insert" => {
                let images = self.insert_inputs(args, cancel)?;
                document.insert(images, optional_position(args)?, cancel)?;
            }
            "image.effect.preview" | "image.effect.apply" => {
                let id = args["id"].as_str().unwrap_or("");
                if id.len() > 128 {
                    return Err("이미지 효과 식별자가 올바르지 않습니다.".into());
                }
                let apply = method == "image.effect.apply";
                let bitmap = self.with_work(cancel, || {
                    document.effect(id, &args["values"], apply, cancel)
                })?;
                if !apply {
                    return Ok(HostResponse::bytes(document.effect_frame(&bitmap, cancel)?));
                }
            }
            _ => return Err("지원하지 않는 이미지 편집 요청입니다.".into()),
        }
        Ok(HostResponse::json(self.state(&session)))
    }

    // 진행 중인 작업에는 세션 잠금과 별개의 토큰으로 취소를 보냅니다.
    fn cancel_work(&self) -> HostResult<()> {
        if let Some(token) = lock(&self.work)?.as_ref() {
            token.cancel();
        }
        Ok(())
    }

    // 효과와 페인트 통의 현재 요청 토큰을 공개하고 완료 뒤 해제합니다.
    fn with_work<T>(
        &self,
        token: &Cancellation,
        run: impl FnOnce() -> HostResult<T>,
    ) -> HostResult<T> {
        *lock(&self.work)? = Some(token.clone());
        struct Work<'a>(&'a Mutex<Option<Cancellation>>);
        impl Drop for Work<'_> {
            // 연산 실패나 복구 가능한 패닉 이후에도 취소 대상을 남기지 않습니다.
            fn drop(&mut self) {
                if let Ok(mut target) = self.0.lock() {
                    *target = None;
                }
            }
        }
        let _work = Work(&self.work);
        run()
    }

    // 마지막 편집 결과를 기록에 확정한 뒤 해당 창 엔진의 독립 소유권을 해제합니다.
    pub fn close(&self) -> HostResult<()> {
        self.cancel_work()?;
        let mut session = lock(&self.state)?;
        if let Some(document) = &mut session.document {
            self.commit_history(document, &Cancellation::new())?;
        }
        if session.document.take().is_some() {
            session.generation += 1;
        }
        Ok(())
    }

    // 현재 창의 편집 문서 상태 또는 선택된 원본이 없는 시작 상태를 제공합니다.
    fn state(&self, session: &Session) -> Value {
        session.document.as_ref().map_or_else(
            || json!({"generation":session.generation,"width":0,"height":0,"toolId":"Select"}),
            |document| document.state(session.generation),
        )
    }

    // 외부 열기·기록 열기·빈 캔버스에서 기존 문서를 바꾸기 전에 새 문서를 준비합니다.
    fn open(&self, session: &mut Session, args: &Value, cancel: &Cancellation) -> HostResult<()> {
        if flag(args, "blank") {
            return self.blank(session, 2000, 1500, cancel);
        }
        if flag(args, "history") {
            let latest = lock(&self.shared.history)?
                .first()
                .map(|item| item.id.clone());
            if let Some(id) = latest {
                return self.open_capture(session, &id, cancel);
            }
            return self.blank(session, 2000, 1500, cancel);
        }
        if let Some(id) = args["id"].as_str() {
            return self.open_capture(session, id, cancel);
        }
        if let Some(path) = args["path"].as_str().filter(|value| !value.is_empty()) {
            let path = Path::new(path);
            let graphics = self.graphics()?;
            let source = graphics.read(path, cancel)?;
            let name = path
                .file_name()
                .and_then(|file| file.to_str())
                .unwrap_or("외부 이미지")
                .to_owned();
            return self.new_record(session, source, Some(name), false, cancel);
        }
        if session.document.is_none() {
            let latest = lock(&self.shared.history)?
                .first()
                .map(|item| item.id.clone());
            if let Some(id) = latest {
                self.open_capture(session, &id, cancel)?;
            }
        }
        Ok(())
    }

    // 마지막 편집본이 있는 캡처는 원본 보기를 별개 픽셀로 유지합니다.
    fn open_capture(
        &self,
        session: &mut Session,
        id: &str,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        if Uuid::parse_str(id).is_err() {
            return Err("캡처 식별자가 올바르지 않습니다.".into());
        }
        if session.document.as_ref().is_some_and(|doc| doc.id == id) {
            return Ok(());
        }
        let item = self.find(id)?;
        let document = self.capture_document(&item, cancel)?;
        self.replace(session, document, cancel)
    }

    // 원본과 편집본을 모두 복원한 뒤에만 현재 문서를 교체할 수 있도록 준비합니다.
    fn capture_document(&self, item: &CaptureRecord, cancel: &Cancellation) -> HostResult<Document> {
        let graphics = self.graphics()?;
        let original = graphics.decode(&item.png, false, cancel)?;
        let edited = item
            .edited_png
            .as_deref()
            .map(|bytes| graphics.decode(bytes, false, cancel))
            .transpose()?;
        Ok(Document::new(
            graphics,
            original,
            edited,
            item.id.clone(),
            None,
            item.original_is_empty_canvas,
            self.preferences()?,
        ))
    }

    // PNG 기록을 보존하면서 첫 이미지에만 자동 조정할 투명 캔버스를 만듭니다.
    fn blank(
        &self,
        session: &mut Session,
        width: u32,
        height: u32,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        self.new_record(session, Bitmap::blank(width, height)?, None, true, cancel)
    }

    // 기록 PNG를 실제로 만들고 원본/편집 문서에서 다시 디코딩하지 않도록 공유합니다.
    fn new_record(
        &self,
        session: &mut Session,
        bitmap: Bitmap,
        name: Option<String>,
        empty: bool,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        let graphics = self.graphics()?;
        let png = graphics.encode(&bitmap, "png")?;
        let id = Uuid::new_v4().to_string();
        let entry = CaptureRecord {
            id: id.clone(),
            capture_mode: name.clone().unwrap_or_else(|| "빈 캔버스".into()),
            captured_at: crate::win::utc_now(),
            clipboard_copied: false,
            png: png.into(),
            edited_png: None,
            original_is_empty_canvas: empty,
        };
        let document = Document::new(graphics, bitmap, None, id, name, empty, self.preferences()?);
        self.replace(session, document, cancel)?;
        lock(&self.shared.history)?.insert(0, entry);
        Ok(())
    }

    // 원래 문서를 확정할 수 없으면 새 편집 세대를 게시하지 않습니다.
    fn replace(
        &self,
        session: &mut Session,
        document: Document,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        if let Some(previous) = &mut session.document {
            self.commit_history(previous, cancel)?;
        }
        cancel.check()?;
        session.document = Some(document);
        session.generation += 1;
        Ok(())
    }

    // 수정이 실제로 있는 기록에만 불변 PNG를 작성해 목록의 공유 원본을 보존합니다.
    fn commit_history(&self, document: &mut Document, cancel: &Cancellation) -> HostResult<()> {
        document.finish_interaction(cancel)?;
        if document.content_version == document.stored_version {
            return Ok(());
        }
        let edited = if document.has_changes() {
            Some(Arc::from(
                self.graphics()?.encode(&document.bitmap(cancel)?, "png")?,
            ))
        } else {
            None
        };
        cancel.check()?;
        if let Some(item) = lock(&self.shared.history)?
            .iter_mut()
            .find(|item| item.id == document.id)
        {
            item.edited_png = edited;
        }
        document.stored_version = document.content_version;
        Ok(())
    }

    // 앞쪽 최신의 원래 기록 순서로 화면에서 필요한 이름과 지역 시각만 보냅니다.
    fn history(&self) -> HostResult<Value> {
        Ok(Value::Array(lock(&self.shared.history)?.iter().map(|item|json!({
            "id":item.id,"title":item.capture_mode,"date":transfer::date(item),
            "edited":item.edited_png.is_some(),"originalIsEmptyCanvas":item.original_is_empty_canvas
        })).collect()))
    }

    // 원본이나 편집본의 큰 저장 바이트는 새로 복사하지 않고 독립 기록을 찾습니다.
    fn find(&self, id: &str) -> HostResult<CaptureRecord> {
        lock(&self.shared.history)?
            .iter()
            .find(|item| item.id == id)
            .map(clone_capture)
            .ok_or("캡처 기록을 찾을 수 없습니다.".into())
    }

    // 썸네일을 정해진 실제 픽셀 크기로 변환하고 PNG 본문만 보냅니다.
    fn thumbnail(&self, args: &Value, cancel: &Cancellation) -> HostResult<Vec<u8>> {
        let item = self.find(string(args, "id", 80)?)?;
        let graphics = self.graphics()?;
        let bitmap = graphics.decode(transfer::display(&item), false, cancel)?;
        let scale = (144. / bitmap.width as f32)
            .min(96. / bitmap.height as f32)
            .min(1.);
        let bitmap = if scale < 1. {
            scene::resize(
                &graphics,
                &bitmap,
                (bitmap.width as f32 * scale).round().max(1.) as u32,
                (bitmap.height as f32 * scale).round().max(1.) as u32,
            )?
        } else {
            bitmap
        };
        graphics.encode(&bitmap, "png")
    }

    // 대체 문서 준비에 성공하면 선택 기록과 삭제 대상 문서의 픽셀·편집 이력을 함께 해제합니다.
    fn delete_history(
        &self,
        session: &mut Session,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<()> {
        let all = flag(args, "all");
        let ids = if all {
            HashSet::new()
        } else {
            capture_ids(args)?
        };
        let selected = |id: &str| all || ids.contains(id);
        let mut history = lock(&self.shared.history)?;
        cancel.check()?;
        if session.document.as_ref().is_some_and(|doc| selected(&doc.id)) {
            let next = history.iter().find(|item| !selected(&item.id))
                .map(|item| self.capture_document(item, cancel))
                .transpose()?;
            cancel.check()?;
            session.document = next;
            session.generation += 1;
        }
        history.retain(|item| !selected(&item.id));
        Ok(())
    }

    // 내부 합성은 메모리 기록의 치수만 준비하고 외부 전송일 때만 파일을 만듭니다.
    fn transfer(
        &self,
        method: &str,
        args: &Value,
        cancel: &Cancellation,
    ) -> HostResult<HostResponse> {
        let all = flag(args, "all");
        let ids = if all {
            HashSet::new()
        } else {
            capture_ids(args)?
        };
        let snapshots = {
            let mut session = lock(&self.state)?;
            generation(&session, args)?;
            if let Some(document) = &mut session.document {
                self.commit_history(document, cancel)?;
            }
            lock(&self.shared.history)?
                .iter()
                .filter(|item| all || ids.contains(item.id.as_str()))
                .map(clone_capture)
                .collect::<Vec<_>>()
        };
        if method == "image.history.prepareDrop" {
            if snapshots.len() != ids.len() || snapshots.is_empty() {
                return Err("배치할 캡처 기록을 찾을 수 없습니다.".into());
            }
            let graphics = self.graphics()?;
            let mut items = Vec::with_capacity(snapshots.len());
            for item in &snapshots {
                let (width, height) = graphics.dimensions(transfer::display(item), cancel)?;
                items.push(json!({"id": item.id, "width": width, "height": height}));
            }
            return Ok(HostResponse::json(json!(items)));
        }
        if method == "image.history.save" {
            let folder = Path::new(string(args, "folder", 32767)?);
            if !folder.is_absolute() || !folder.is_dir() {
                return Err("캡처 저장 폴더를 찾을 수 없습니다.".into());
            }
            // 오래된 캡처부터 날짜·시간 이름을 쓰고 같은 분의 사진과 기존 파일은 번호로 구분합니다.
            for item in snapshots.iter().rev() {
                cancel.check()?;
                let name = transfer::save_name(item);
                let mut file = folder.join(format!("{name}.png"));
                let mut copy = 2u32;
                while file.exists() {
                    file = folder.join(format!("{name}_{copy}.png"));
                    copy += 1;
                }
                transfer::save(&file, transfer::display(item), false, cancel)?;
            }
            return Ok(HostResponse::json(json!({"count":snapshots.len()})));
        }
        let paths = {
            let _send = lock(&self.sending)?;
            transfer::prepare(&self.shared, &snapshots, cancel)?
        };
        if method == "image.history.drag" {
            let delivered = platform::drag::run(&paths, cancel)?;
            return Ok(HostResponse::json(json!({"transferred":delivered})));
        }
        if method == "image.history.copy" {
            platform::copy_files(&paths, cancel)?;
        }
        Ok(HostResponse::json(json!(paths)))
    }

    // 사용자 파일 또는 캡처 기록을 출처별 입력 상한 안에서 실제 디코딩합니다.
    fn insert_inputs(&self, args: &Value, cancel: &Cancellation) -> HostResult<Vec<Bitmap>> {
        let graphics = self.graphics()?;
        let mut total = 0;
        let mut resident = 0;
        let mut output = Vec::new();
        if let Some(paths) = args["paths"].as_array() {
            if paths.len() > 1024 {
                return Err("한 번에 최대 1024개 이미지를 삽입할 수 있습니다.".into());
            }
            for path in paths {
                cancel.check()?;
                let path = Path::new(
                    path.as_str()
                        .filter(|path| path.len() <= 32767)
                        .ok_or("이미지 경로가 올바르지 않습니다.")?,
                );
                if !path.is_absolute() {
                    return Err("이미지의 절대 경로를 선택하세요.".into());
                }
                let bytes = platform::bounded_file(path, MAX_IMAGE_BYTES - total)?;
                total += bytes.len();
                let picture = graphics.decode(&bytes, true, cancel)?;
                resident += picture.bytes.len();
                if resident > MAX_IMAGE_BYTES {
                    return Err("삽입할 이미지의 전체 픽셀이 너무 큽니다.".into());
                }
                output.push(picture);
            }
        } else {
            let ids = capture_ids(args)?;
            let snapshots = lock(&self.shared.history)?
                .iter()
                .filter(|item| ids.contains(item.id.as_str()))
                .map(clone_capture)
                .collect::<Vec<_>>();
            for item in snapshots {
                cancel.check()?;
                let picture = graphics.decode(transfer::display(&item), true, cancel)?;
                resident += picture.bytes.len();
                if resident > MAX_IMAGE_BYTES {
                    return Err("삽입할 이미지의 전체 픽셀이 너무 큽니다.".into());
                }
                output.push(picture);
            }
        }
        Ok(output)
    }

    // 사용자별 숫자·선택·색과 지우개 배경 체크를 웹뷰의 도구 기본값으로 복원합니다.
    fn preferences(&self) -> HostResult<Value> {
        let source = self.shared.read_preferences()?;
        let mut output = Map::new();
        for key in ["imageNumbers", "imageChoices", "imageColors", "imageChecks"] {
            if let Some(values) = source[key].as_object() {
                output.extend(values.clone());
            }
        }
        Ok(Value::Object(output))
    }

    // 지우개 배경 체크를 포함한 허용된 이미지 기본값을 공용 JSON에 원자 저장합니다.
    fn remember_preferences(&self, args: &Value, cancel: &Cancellation) -> HostResult<Value> {
        let values = args["values"]
            .as_object()
            .filter(|values| values.len() <= 64)
            .ok_or("이미지 기본 설정이 올바르지 않습니다.")?;
        cancel.check()?;
        self.shared.update_preferences(|previous| {
            for (key, value) in values {
                let kind = if value.is_number() {
                    "imageNumbers"
                } else if value.is_string()
                    && matches!(
                        key.as_str(),
                        "color" | "Background.color" | "Background.color2" | "BucketFill.color"
                    )
                {
                    "imageColors"
                } else if key == "Eraser.background" && value.is_boolean() {
                    "imageChecks"
                } else if value.is_string() {
                    "imageChoices"
                } else {
                    continue;
                };
                if !previous[kind].is_object() {
                    previous[kind] = json!({});
                }
                previous[kind][key] = value.clone();
            }
            Ok(())
        })?;
        self.preferences()
    }
}

// 공용 화면 캡처의 PNG 등록 포맷을 실제 시스템 클립보드에 제공합니다.
pub(crate) fn copy_png(png: &[u8], cancel: &Cancellation) -> HostResult<()> {
    platform::copy_png(png, cancel)
}

// 캡처와 이미지 편집기가 표준 PNG·DIBv5 형식을 같은 Windows 경로로 전송합니다.
pub(crate) fn copy_png_with_dib(
    app_dir: &Path,
    png: &[u8],
    cancel: &Cancellation,
) -> HostResult<()> {
    let graphics = Graphics::load(app_dir)?;
    let bitmap = graphics.decode(png, true, cancel)?;
    platform::copy_bitmap(&bitmap, png, cancel)
}

// 요청 처리 중 세대가 바뀌면 이전 Windows 창을 변경하지 않습니다.
fn generation(session: &Session, args: &Value) -> HostResult<()> {
    if let Some(value) = args.get("generation")
        && value.as_u64() != Some(session.generation)
    {
        return Err("작업이 취소되었습니다.".into());
    }
    Ok(())
}

// 선택적 불리언이 켜져 있는지 확인합니다.
fn flag(args: &Value, key: &str) -> bool {
    args[key].as_bool().unwrap_or(false)
}

// 파일 드롭 또는 클립보드 붙여넣기의 선택적 원본 좌표를 읽습니다.
fn optional_position(args: &Value) -> HostResult<Option<skia::Point>> {
    args.get("x").map(|_| point(args)).transpose()
}

// 네 방향 수동 캔버스 여백의 정수 범위를 확인합니다.
fn margins(args: &Value) -> HostResult<[u32; 4]> {
    let mut sides = [0; 4];
    for (index, key) in ["left", "top", "right", "bottom"].iter().enumerate() {
        sides[index] = args[*key]
            .as_u64()
            .filter(|value| *value <= 32768)
            .ok_or("캔버스 확장 크기가 올바르지 않습니다.")? as u32;
    }
    Ok(sides)
}

// 캡처의 실제 유효 UUID 목록만 전달하거나 삭제합니다.
fn capture_ids(args: &Value) -> HostResult<HashSet<&str>> {
    let list = args["ids"]
        .as_array()
        .filter(|array| array.len() <= 8192)
        .ok_or("캡처 선택 목록이 올바르지 않습니다.")?;
    list.iter()
        .map(|value| {
            value
                .as_str()
                .filter(|text| Uuid::parse_str(text).is_ok())
                .ok_or("캡처 식별자가 올바르지 않습니다.".into())
        })
        .collect()
}

// 원본·편집본의 불변 바이트를 그대로 공유해서 새 기록 스냅샷을 만듭니다.
fn clone_capture(item: &CaptureRecord) -> CaptureRecord {
    CaptureRecord {
        id: item.id.clone(),
        capture_mode: item.capture_mode.clone(),
        captured_at: item.captured_at.clone(),
        clipboard_copied: item.clipboard_copied,
        png: item.png.clone(),
        edited_png: item.edited_png.clone(),
        original_is_empty_canvas: item.original_is_empty_canvas,
    }
}

// 손상된 편집 상태를 무리하게 재사용하지 않고 요청 오류로 돌려줍니다.
fn lock<T>(mutex: &Mutex<T>) -> HostResult<MutexGuard<'_, T>> {
    mutex
        .lock()
        .map_err(|_| "이미지 편집 상태가 손상되었습니다.".into())
}
