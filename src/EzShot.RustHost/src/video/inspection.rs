use super::*;
use super::{
    disk::{self, Disk},
    media::{self, Engine},
    preview::Pixels,
    render::{Profile, Scene},
};
use ezshot_native::media::{bitmap, composition};
use std::ptr;

const TILE: i64 = 256;

#[derive(Default)]
pub(super) struct Inspection {
    draft: Option<Draft>,
    trim: Option<Trim>,
}
struct Draft {
    identity: (Uuid, u64),
    key: (Uuid, Uuid),
    previous: HashMap<(i64, i64), Pixels>,
    scene: Option<Scene>,
    snapshot: Option<Snapshot>,
}
impl Inspection {
    // 조작 타일을 해제하면서 열린 원본 디코더만 일반 미리보기로 돌려줍니다.
    pub(super) fn return_readers(&self, target: &Scene) -> HostResult<()> {
        if let Some(scene) = self.draft.as_ref().and_then(|draft| draft.scene.as_ref()) {
            target.reuse_readers(scene)?;
        }
        Ok(())
    }
}

struct Trim {
    asset: Uuid,
    divisor: i32,
    scene: Scene,
    _lease: Lease,
}

// 실제 원본의 확대·배치 초안만 만들어 변경된 타일의 원시 BGRA를 전송합니다.
pub(super) fn draft(
    engine: &Engine,
    workspace: &Workspace,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<HostResponse> {
    if !engine.inspection_active() {
        return Err("영상 조작이 끝났습니다.".into());
    }
    let mut input = workspace.capture(false, &Value::Null, cancel)?;
    let basis = input.project.canvas()?;
    let (identity, diff) = {
        let mut state = lock(&workspace.state)?;
        if state.source_mode || state.project != input.project {
            return Err("영상 조작 대상이 변경되었습니다.".into());
        }
        let identity = (input.project.project_id, state.revision);
        let key = lock_key(engine, identity)?;
        let mut diff = json!({"placements":[],"vertical":null,"horizontal":null,"effect":null});
        match string(args, "kind")? {
            "place" => {
                let (placements, data) = edit::placement_draft(&mut state, args)?;
                diff = data;
                edit::replace_placements(&mut input.project, placements);
            }
            "effect" | "style" | "shape" => {
                let mut effect = if args["kind"].as_str() == Some("shape") {
                    edit::effect_draft(&input.project, args, key.0, key.1)?
                } else {
                    let key = id(args, "id")?;
                    let old = input
                        .project
                        .effects
                        .iter()
                        .find(|e| e.id == key)
                        .ok_or("조작할 영상 효과가 없습니다.")?;
                    edit::transformed_effect(old, args)?
                };
                if effect.kind == 4
                    && args["kind"].as_str() == Some("style")
                    && !effect.style.text.trim().is_empty()
                {
                    engine.fit_text(&mut effect)?;
                }
                let mut value = web(&effect)?;
                value["start"] = json!(seconds(effect.start.0));
                value["end"] = json!(seconds(effect.end.0));
                diff["effect"] = value;
                if let Some(existing) = input.project.effects.iter_mut().find(|e| e.id == effect.id)
                {
                    *existing = effect;
                } else {
                    input.project.effect_tracks.push(EffectTrack {
                        id: effect.track_id,
                        name: "효과".into(),
                        is_visible: true,
                    });
                    input.project.layer_order.push(effect.track_id);
                    input.project.effects.push(effect);
                }
            }
            _ => return Err("지원하지 않는 영상 조작 초안입니다.".into()),
        }
        (identity, diff)
    };
    cancel.check()?;
    let display_scale = args.get("renderScale").and_then(Value::as_f64);
    if display_scale.is_some_and(|value| !value.is_finite() || value <= 0.0) {
        return Err("영상 조작의 표시 배율이 올바르지 않습니다.".into());
    }
    let output = render_draft(engine, &input, basis, identity, &diff, display_scale, cancel)?;
    if !engine.inspection_active() {
        return Err("영상 조작이 끝났습니다.".into());
    }
    Ok(output)
}

// 같은 제스처에서 효과와 타일 식별자를 한 번 생성하고 계속 재사용합니다.
fn lock_key(engine: &Engine, identity: (Uuid, u64)) -> HostResult<(Uuid, Uuid)> {
    let mut session = engine.inspection()?;
    let draft = session.draft.get_or_insert_with(|| Draft {
        identity,
        key: (Uuid::new_v4(), Uuid::new_v4()),
        previous: HashMap::new(),
        scene: None,
        snapshot: None,
    });
    if draft.identity != identity {
        *draft = Draft {
            identity,
            key: (Uuid::new_v4(), Uuid::new_v4()),
            previous: HashMap::new(),
            scene: None,
            snapshot: None,
        };
    }
    Ok(draft.key)
}

#[derive(Clone, Copy, PartialEq, Eq)]
struct PixelsRect {
    left: i64,
    top: i64,
    right: i64,
    bottom: i64,
}

impl PixelsRect {
    // 기존 영상 UI와 같이 세계 좌표를 반열린 정수 픽셀 경계로 바꿉니다.
    fn project(rect: Rect, grid: composition::InteractionGrid) -> HostResult<Self> {
        let l = (rect.x * grid.sx).floor();
        let t = (rect.y * grid.sy).floor();
        let r = ((rect.x + rect.width) * grid.sx).ceil();
        let b = ((rect.y + rect.height) * grid.sy).ceil();
        let low = f64::from(i32::MIN) + TILE as f64;
        let high = f64::from(i32::MAX) - TILE as f64;
        if [l, t, r, b]
            .iter()
            .any(|v| !v.is_finite() || *v < low || *v > high)
            || r - l > f64::from(i32::MAX)
            || b - t > f64::from(i32::MAX)
        {
            return Err("영상 조작 픽셀 경계가 너무 큽니다.".into());
        }
        Ok(Self {
            left: l as i64,
            top: t as i64,
            right: r as i64,
            bottom: b as i64,
        })
    }

    // 겹치는 반열린 영역만 반환하며 빈 곳은 그리지 않습니다.
    fn intersect(self, other: Self) -> Option<Self> {
        let next = Self {
            left: self.left.max(other.left),
            top: self.top.max(other.top),
            right: self.right.min(other.right),
            bottom: self.bottom.min(other.bottom),
        };
        (next.left < next.right && next.top < next.bottom).then_some(next)
    }

    // 캔버스 크기 변화에서 기존 내부를 제외하고 드러나거나 사라진 가장자리만 분리합니다.
    fn edges(self, other: Self, dirty: &mut Vec<Self>) {
        let Some(common) = self.intersect(other) else {
            dirty.push(self);
            return;
        };
        for edge in [
            Self {
                bottom: common.top,
                ..self
            },
            Self {
                top: common.bottom,
                ..self
            },
            Self {
                top: common.top,
                bottom: common.bottom,
                right: common.left,
                ..self
            },
            Self {
                top: common.top,
                bottom: common.bottom,
                left: common.right,
                ..self
            },
        ] {
            if edge.left < edge.right && edge.top < edge.bottom {
                dirty.push(edge);
            }
        }
    }

    // 변경 픽셀을 원래 모자이크 마스크 원점의 완전한 블록으로 확장합니다.
    fn blocks(self, patch: Self, bw: i64, bh: i64) -> Self {
        let align_end = |edge: i64, origin: i64, block: i64| {
            origin + ((edge - origin + block - 1) / block) * block
        };
        Self {
            left: self.left + (patch.left - self.left) / bw * bw,
            top: self.top + (patch.top - self.top) / bh * bh,
            right: align_end(patch.right, self.left, bw).min(self.right),
            bottom: align_end(patch.bottom, self.top, bh).min(self.bottom),
        }
    }

    // 세계 범위를 현재 장면의 네이티브 래스터 원점에 상대화합니다.
    fn native(self, grid: composition::InteractionGrid) -> composition::PixelRegion {
        composition::PixelRegion {
            left: (self.left - grid.x) as u32,
            top: (self.top - grid.y) as u32,
            right: (self.right - grid.x) as u32,
            bottom: (self.bottom - grid.y) as u32,
        }
    }
}

#[derive(PartialEq)]
enum LayerContent {
    Video(Placement),
    Effect(Effect),
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Dependency {
    None,
    Mosaic(i64, i64),
    Blur(PixelsRect),
}

#[derive(PartialEq)]
struct LayerVisual {
    id: Uuid,
    bounds: PixelsRect,
    content: LayerContent,
    dependency: Dependency,
}

struct Snapshot {
    canvas: PixelsRect,
    frame: i64,
    background: String,
    scale: [f64; 2],
    layers: Vec<LayerVisual>,
}

impl Snapshot {
    // 현재 시각과 계층 순서에 실제로 살아 있는 영상 및 효과의 영향 경계를 저장합니다.
    fn collect(
        project: &Project,
        profile: Profile,
        frame: i64,
        canvas: PixelsRect,
        grid: composition::InteractionGrid,
        cancel: &Cancellation,
    ) -> HostResult<Self> {
        let mut layers = Vec::new();
        let normalized = project.normalize_clips(false)?;
        let speed = project.settings.playback_speed;
        for id in &project.layer_order {
            cancel.check()?;
            if let Some(track) = project.effect_tracks.iter().find(|track| track.id == *id) {
                if !track.is_visible {
                    continue;
                }
                for effect in project
                    .effects
                    .iter()
                    .filter(|e| e.track_id == *id && e.is_visible && e.style.opacity > 0.)
                {
                    let start = profile.time(2, effect.start.0)?;
                    let end = profile.time(2, effect.end.0)?;
                    if frame < start || frame >= end {
                        continue;
                    }
                    let margin = if matches!(effect.kind, 5 | 6) {
                        0.
                    } else {
                        effect.style.stroke_width * 5. + 2.
                    };
                    let r = effect.rect;
                    let size = Rect {
                        x: r.x - margin,
                        y: r.y - margin,
                        width: r.width + margin * 2.,
                        height: r.height + margin * 2.,
                    };
                    let Some(bounds) = PixelsRect::project(size, grid)?.intersect(canvas) else {
                        continue;
                    };
                    let px = (effect.style.strength * grid.sx).clamp(0.01, 1024.);
                    let py = (effect.style.strength * grid.sy).clamp(0.01, 1024.);
                    let dependency = match effect.kind {
                        5 => Dependency::Mosaic(
                            px.round_ties_even().max(1.) as i64,
                            py.round_ties_even().max(1.) as i64,
                        ),
                        6 => {
                            let (x, y) = ((px * 3.).ceil() as i64, (py * 3.).ceil() as i64);
                            Dependency::Blur(PixelsRect {
                                left: (bounds.left - x).max(canvas.left),
                                top: (bounds.top - y).max(canvas.top),
                                right: (bounds.right + x).min(canvas.right),
                                bottom: (bounds.bottom + y).min(canvas.bottom),
                            })
                        }
                        _ => Dependency::None,
                    };
                    layers.push(LayerVisual {
                        id: effect.id,
                        bounds,
                        content: LayerContent::Effect(effect.clone()),
                        dependency,
                    });
                }
                continue;
            }
            if !project.track_visible(*id) {
                continue;
            }
            for clip in normalized.iter().filter(|clip| clip.track_id == *id) {
                let start = profile.time(0, clip.at(0, speed, 0)?.ticks)?;
                let end = profile.time(0, clip.at(1, speed, 0)?.ticks)?;
                if frame < start || frame >= end {
                    continue;
                }
                let placement = project
                    .placements
                    .iter()
                    .find(|placement| placement.id == clip.placement_id)
                    .ok_or("합성할 영상 배치가 없습니다.")?;
                let mut bounds = PixelsRect::project(placement.rect, grid)?;
                // 원본 최근접 위치 반올림과 홀수 레터박스까지 보수적으로 포함합니다.
                bounds.left -= 1;
                bounds.top -= 1;
                bounds.right += 1;
                bounds.bottom += 1;
                layers.push(LayerVisual {
                    id: clip.id,
                    bounds,
                    content: LayerContent::Video(placement.clone()),
                    dependency: Dependency::None,
                });
            }
        }
        Ok(Self {
            canvas,
            frame,
            background: project.background_color.clone(),
            scale: [grid.sx, grid.sy],
            layers,
        })
    }

    // 이전·현재 경계와 하위 변경이 읽는 효과 영역만 순서대로 무효화합니다.
    fn dirty(&self, previous: Option<&Self>) -> Vec<PixelsRect> {
        let Some(old) = previous.filter(|old| {
            self.frame == old.frame
                && self.scale == old.scale
                && self.background == old.background
                && self
                    .layers
                    .iter()
                    .map(|layer| layer.id)
                    .eq(old.layers.iter().map(|layer| layer.id))
        }) else {
            return vec![self.canvas];
        };
        let mut dirty = Vec::new();
        old.canvas.edges(self.canvas, &mut dirty);
        self.canvas.edges(old.canvas, &mut dirty);
        for (layer, prior) in self.layers.iter().zip(&old.layers) {
            if layer != prior {
                dirty.push(prior.bounds);
                dirty.push(layer.bounds);
                continue;
            }
            match layer.dependency {
                Dependency::None => {}
                Dependency::Blur(input) => {
                    if dirty.iter().any(|region| region.intersect(input).is_some()) {
                        dirty.push(layer.bounds);
                    }
                }
                Dependency::Mosaic(w, h) => {
                    let patches: Vec<_> = dirty
                        .iter()
                        .filter_map(|region| region.intersect(layer.bounds))
                        .map(|patch| layer.bounds.blocks(patch, w, h))
                        .collect();
                    dirty.extend(patches);
                }
            }
        }
        dirty
    }
}

// 가로로 붙은 변경 타일을 모으고 같은 행 구간이 이어지면 한 영역으로 확장합니다.
fn regions(
    left: i64,
    top: i64,
    right: i64,
    bottom: i64,
    mut redraw: impl FnMut(i64, i64) -> bool,
) -> Vec<PixelsRect> {
    let mut result: Vec<PixelsRect> = Vec::new();
    let mut previous = HashMap::new();
    for y in top..bottom {
        let mut current = HashMap::new();
        let mut start = None;
        for x in left..=right {
            let dirty = x < right && redraw(x, y);
            if dirty {
                start.get_or_insert(x);
            } else if let Some(l) = start.take() {
                let key = (l, x);
                let index = if let Some(index) = previous.remove(&key) {
                    let region: &mut PixelsRect = &mut result[index];
                    region.bottom = (y + 1) * TILE;
                    index
                } else {
                    let index = result.len();
                    result.push(PixelsRect {
                        left: l * TILE,
                        top: y * TILE,
                        right: x * TILE,
                        bottom: (y + 1) * TILE,
                    });
                    index
                };
                current.insert(key, index);
            }
        }
        previous = current;
    }
    result
}

// 화면 표시 해상도를 넘는 조작 픽셀은 줄이고 고정 격자의 변경 타일만 전송합니다.
fn render_draft(
    engine: &Engine,
    input: &MediaInput,
    basis: Rect,
    identity: (Uuid, u64),
    diff: &Value,
    display_scale: Option<f64>,
    cancel: &Cancellation,
) -> HostResult<HostResponse> {
    let project = &input.project;
    let bounds = project.canvas()?;
    let preview = if basis.width > 0. && basis.height > 0. {
        basis
    } else {
        bounds
    };
    let mut nominal = Profile::preview(project, input.divisor, input.fps)?;
    let scale = |length: f64| {
        (length / f64::from(input.divisor) / 2.)
            .floor()
            .mul_add(2., 0.)
            .max(2.)
            / length
    };
    let mut grid = composition::InteractionGrid {
        x: 0,
        y: 0,
        sx: scale(preview.width).min(display_scale.unwrap_or(f64::INFINITY)),
        sy: scale(preview.height).min(display_scale.unwrap_or(f64::INFINITY)),
    };
    let canvas = PixelsRect::project(bounds, grid)?;
    let left = canvas.left.div_euclid(TILE);
    let top = canvas.top.div_euclid(TILE);
    let right = (canvas.right - 1).div_euclid(TILE) + 1;
    let bottom = (canvas.bottom - 1).div_euclid(TILE) + 1;
    nominal.width =
        u32::try_from((right - left) * TILE).map_err(|_| "영상 조작 타일 너비가 너무 큽니다.")?;
    nominal.height =
        u32::try_from((bottom - top) * TILE).map_err(|_| "영상 조작 타일 높이가 너무 큽니다.")?;
    if nominal.width == 0 || nominal.height == 0 || nominal.bytes() > crate::protocol::BINARY_MAX {
        return Err("영상 조작 타일이 전송 한도를 초과했습니다.".into());
    }
    grid.x = left * TILE;
    grid.y = top * TILE;
    let world = Rect {
        x: grid.x as f64 / grid.sx,
        y: grid.y as f64 / grid.sy,
        width: f64::from(nominal.width) / grid.sx,
        height: f64::from(nominal.height) / grid.sy,
    };
    let frame = nominal.frame_at(project)?;
    let current = Snapshot::collect(project, nominal, frame, canvas, grid, cancel)?;
    let mut session = engine.inspection()?;
    let state = session
        .draft
        .as_mut()
        .filter(|state| state.identity == identity)
        .ok_or("영상 조작이 끝났습니다.")?;
    let dirty = current.dirty(state.snapshot.as_ref());
    let areas = regions(left, top, right, bottom, |x, y| {
        let tile = PixelsRect {
            left: x * TILE,
            top: y * TILE,
            right: (x + 1) * TILE,
            bottom: (y + 1) * TILE,
        };
        !state.previous.contains_key(&(x, y)) || dirty.iter().any(|r| r.intersect(tile).is_some())
    });
    let removed: Vec<_> = state
        .previous
        .keys()
        .filter(|(x, y)| *x < left || *x >= right || *y < top || *y >= bottom)
        .copied()
        .collect();
    let mut tiles = Vec::new();
    let mut replacements = Vec::new();
    if !areas.is_empty() {
        let candidate =
            Scene::create_interaction(input, nominal, world, grid, &|| engine.graphics(), cancel)?;
        if let Some(previous) = state.scene.as_ref() {
            candidate.reuse_readers(previous)?;
        } else {
            engine.reuse_preview_readers(&candidate)?;
        }
        let scene = state.scene.insert(candidate);
        for area in areas {
            cancel.check()?;
            let w = (area.right - area.left) as u32;
            let h = (area.bottom - area.top) as u32;
            let mut pixels = engine.allocate(w as usize * h as usize * 4)?;
            scene.render_interaction(
                frame,
                grid,
                canvas.native(grid),
                area.native(grid),
                &mut pixels.bytes,
                cancel,
            )?;
            let layout = ezshot_native::raster::Layout {
                width: w,
                height: h,
                stride: w * 4,
                alpha: 0,
            };
            let (cb, context) = cancel.native_parts();
            premultiply(&mut pixels.bytes, layout, cb, context)?;
            for y in area.top.div_euclid(TILE)..area.bottom.div_euclid(TILE) {
                for x in area.left.div_euclid(TILE)..area.right.div_euclid(TILE) {
                    cancel.check()?;
                    let stride = w as usize * 4;
                    let row = (y * TILE - area.top) as usize;
                    let col = (x * TILE - area.left) as usize * 4;
                    let rows = (row..row + TILE as usize).map(|line| {
                        let start = line * stride + col;
                        &pixels.bytes[start..start + TILE as usize * 4]
                    });
                    let key = (x, y);
                    if state
                        .previous
                        .get(&key)
                        .is_some_and(|old| rows.clone().zip(old.bytes.chunks_exact(TILE as usize * 4)).all(|(new, old)| new == old))
                    {
                        continue;
                    }
                    let mut tile = engine.allocate(TILE as usize * TILE as usize * 4)?;
                    for (output, source) in tile.bytes.chunks_exact_mut(TILE as usize * 4).zip(rows)
                    {
                        output.copy_from_slice(source);
                    }
                    tiles.push(json!({"x":x,"y":y,"width":TILE,"height":TILE}));
                    replacements.push((key, tile));
                }
            }
        }
    }
    let removed_values: Vec<_> = removed.iter().map(|(x, y)| json!({"x":x,"y":y})).collect();
    let metadata=serde_json::to_vec(&json!({"canvasBounds":web(&bounds)?,"scaleX":grid.sx,"scaleY":grid.sy,"removed":removed_values,"tiles":tiles,"draft":diff})).map_err(|e|e.to_string())?;
    let length = 4 + metadata.len() + replacements.len() * TILE as usize * TILE as usize * 4;
    if length > crate::protocol::BINARY_MAX {
        return Err("영상 조작 타일이 전송 한도를 초과했습니다.".into());
    }
    cancel.check()?;
    let mut result = Vec::new();
    result
        .try_reserve_exact(length)
        .map_err(|_| "영상 조작 타일 메모리가 부족합니다.")?;
    result.extend((metadata.len() as u32).to_le_bytes());
    result.extend(metadata);
    for key in removed {
        state.previous.remove(&key);
    }
    for (key, tile) in replacements {
        result.extend(&tile.bytes);
        state.previous.insert(key, tile);
    }
    state.snapshot = Some(current);
    Ok(HostResponse::bytes(result))
}

// 원시 조작 타일의 알파를 기존 화면에 맞춘 미리 곱한 BGRA로 변환합니다.
fn premultiply(
    pixels: &mut [u8],
    layout: ezshot_native::raster::Layout,
    cancel: ezshot_native::Cancel,
    context: usize,
) -> HostResult<()> {
    let stride = layout.stride as usize;
    for row in pixels.chunks_exact_mut(stride) {
        if cancel.is_some_and(|is_cancelled| is_cancelled(context) != 0) {
            return Err("작업이 취소되었습니다.".into());
        }
        for pixel in row.chunks_exact_mut(4) {
            let alpha = u16::from(pixel[3]);
            for value in pixel.iter_mut().take(3) {
                *value = ((u16::from(*value) * alpha + 127) / 255) as u8;
            }
        }
    }
    Ok(())
}

// 트림 보조 미리보기에 원본 프레임을 한 해독 세션에서 읽습니다.
pub(super) fn trim(
    engine: &Engine,
    workspace: &Workspace,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<HostResponse> {
    if !engine.inspection_active() {
        return Err("영상 조작이 끝났습니다.".into());
    }
    let clip = id(args, "id")?;
    let (asset, lease, divisor) = {
        let state = lock(&workspace.state)?;
        let asset = state
            .project
            .clips
            .iter()
            .find(|c| c.id == clip)
            .ok_or("트림 영상이 없습니다.")?
            .asset_id;
        (
            state.library.asset(asset)?.clone(),
            state.library.acquire(asset)?,
            state.divisor,
        )
    };
    let mut state = engine.inspection()?;
    if state
        .trim
        .as_ref()
        .is_none_or(|trim| trim.asset != asset.id || trim.divisor != divisor)
    {
        let project = source_project(&asset, cancel)?;
        let profile = Profile::preview(&project, divisor, 0)?;
        let bounds = project.canvas()?;
        let input = MediaInput {
            project,
            assets: HashMap::from([(asset.id, asset.clone())]),
            _leases: vec![],
            at: 0,
            divisor,
            fps: 0,
            ram: 0,
        };
        let scene = Scene::create(&input, profile, bounds, &|| engine.graphics(), cancel)?;
        state.trim = Some(Trim {
            asset: asset.id,
            divisor,
            scene,
            _lease: lease,
        });
    }
    let trim = state.trim.as_ref().expect("준비된 트림 장면");
    let profile = trim.scene.profile;
    let point = time_arg(args, "sourceTime", 0)?.clamp(0, asset.duration.0.saturating_sub(1));
    let ratio = i128::from(point) * i128::from(profile.numerator);
    let unit = i128::from(SECOND) * i128::from(profile.denominator);
    let frame = if flag(args, "end") {
        (ratio + unit - 1) / unit - 1
    } else {
        ratio / unit
    };
    let frame = (frame as i64).clamp(0, (trim.scene.total - 1).max(0));
    let mut output = engine.allocate(profile.bytes())?;
    trim.scene.render(frame, &mut output.bytes, cancel)?;
    let time = profile.time(1, frame)?;
    media::pack_frame(profile, time, &output.bytes)
}

struct Thumbnail(*mut composition::Composition);
impl Drop for Thumbnail {
    // 대표 프레임 추출의 짧은 원본 디코더 수명을 반환합니다.
    fn drop(&mut self) {
        unsafe { composition::ezshot_composition_close(self.0) };
    }
}

// 160×90 원본 썸네일을 기존 디스크 캐시에서 읽고 원본 사용권을 유지합니다.
pub(super) fn thumbnail(
    disk: &Disk,
    workspace: &Workspace,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<HostResponse> {
    let id = id(args, "assetId")?;
    let (asset, _lease) = {
        let state = lock(&workspace.state)?;
        (state.library.asset(id)?.clone(), state.library.acquire(id)?)
    };
    let _job = disk.serial()?;
    let key = disk::source_key(&asset, false)?;
    let job = disk.begin(1, &key, 0.0)?;
    if let Some(path) = job.pending.as_ref() {
        thumbnail_file(&asset, path, cancel)?;
        if disk::source_key(&asset, false)? != key {
            return Err("썸네일을 만드는 중 원본 영상이 변경되었습니다.".into());
        }
        job.publish(false, cancel)?;
    }

    cancel.check()?;
    let result =
        std::fs::read(&job.target).map_err(|e| format!("영상 썸네일을 읽을 수 없습니다. {e}"))?;
    Ok(HostResponse::bytes(result))
}

// 원본의 회전과 레터박스 정렬을 반영한 첫 프레임을 네이티브 PNG로 기록합니다.
fn thumbnail_file(asset: &Asset, path: &Path, cancel: &Cancellation) -> HostResult<()> {
    let info = library::probe(&asset.video_path, false, cancel)?;
    let (w, h) = if matches!(info.rotation, 90 | 270) {
        (info.height, info.width)
    } else {
        (info.width, info.height)
    };
    if w == 0 || h == 0 {
        return Err("썸네일 원본 크기가 유효하지 않습니다.".into());
    }
    let width = (90.0 * f64::from(w) / f64::from(h))
        .round()
        .clamp(1.0, 160.0);
    let height = (160.0 * f64::from(h) / f64::from(w))
        .round()
        .clamp(1.0, 90.0);
    let x = f64::from((((160 - width as i32) / 2) & !1).max(0));
    let y = f64::from((((90 - height as i32) / 2) & !1).max(0));
    let words = storage::wide(&asset.video_path);
    let source = composition::SourcePath {
        path: words.as_ptr(),
        length: words.len(),
    };
    let settings = composition::Settings {
        width: 160,
        height: 90,
        stride: 640,
        fps_numerator: info.fps_numerator,
        fps_denominator: info.fps_denominator,
        background_argb: 0xff000000,
        bounds_x: 0.0,
        bounds_y: 0.0,
        bounds_width: 160.0,
        bounds_height: 90.0,
    };
    let layer = composition::VideoLayer {
        source: 0,
        stretch: 1,
        start_frame: 0,
        end_frame: 1,
        origin_ticks: 0.0,
        speed: 1.0,
        x,
        y,
        width,
        height,
        left: 0.0,
        top: 0.0,
        right: 1.0,
        bottom: 1.0,
    };
    let mut handle = ptr::null_mut();
    let (cb, context) = cancel.native_parts();
    check(
        unsafe {
            composition::ezshot_composition_create(settings, &source, 1, &layer, 1, &mut handle)
        },
        "영상 썸네일 장면 준비",
    )?;
    let scene = Thumbnail(handle);
    let mut pixels = vec![0; 160 * 90 * 4];
    check(
        unsafe {
            composition::ezshot_composition_render(
                scene.0,
                0,
                pixels.as_mut_ptr(),
                pixels.len(),
                cb,
                context,
            )
        },
        "영상 썸네일 렌더",
    )?;
    let words = storage::wide(path);
    check(
        unsafe {
            bitmap::write::ezshot_png_write(
                words.as_ptr(),
                words.len(),
                160,
                90,
                pixels.as_ptr(),
                pixels.len(),
                cb,
                context,
            )
        },
        "영상 썸네일 PNG 저장",
    )?;
    check(
        unsafe {
            bitmap::ezshot_png_read(
                words.as_ptr(),
                words.len(),
                160,
                90,
                pixels.as_mut_ptr(),
                pixels.len(),
                cb,
                context,
            )
        },
        "영상 썸네일 PNG 확인",
    )
}
