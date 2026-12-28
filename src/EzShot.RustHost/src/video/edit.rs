use super::*;
use ezshot_native::{
    geometry as geom, placement_geometry as spatial, placement_group as group,
    placement_snap as snap, timeline_canvas as canvas, timeline_commands as commands,
    timeline_edit as native, timeline_layers as layers, timeline_selection as selection,
};
use std::ptr;

const EFFECT_NAMES: [&str; 7] = [
    "사각형",
    "원",
    "직선",
    "화살표",
    "텍스트",
    "모자이크",
    "흐림",
];
const EFFECT_KEYS: [&str; 7] = [
    "Rectangle",
    "Ellipse",
    "Line",
    "Arrow",
    "Text",
    "Mosaic",
    "Blur",
];

pub(super) struct Snap {
    handle: *mut snap::Session,
    item: Uuid,
    selected: Vec<Uuid>,
    at: i64,
}
// 스냅 핸들은 편집 잠금 아래에서만 접근합니다.
unsafe impl Send for Snap {}
impl Drop for Snap {
    // 조작의 네이티브 스냅 후보를 해제합니다.
    fn drop(&mut self) {
        unsafe { snap::ezshot_placement_snap_destroy(self.handle) };
    }
}

// 입력 시 고정한 선택과 HTML 편집 명령을 네이티브 시간·레이어·스냅·이력 엔진에 연결합니다.
pub(super) fn apply(
    workspace: &Workspace,
    state: &mut State,
    args: &Value,
    cancel: &Cancellation,
) -> HostResult<()> {
    let operation = string(args, "operation")?;
    let at = time_arg(args, "at", state.project.playhead.0)?;
    let target = optional_id(args, "id")?;
    match operation {
        "select" | "clearSelection" | "selectPlacements" | "selectAll" | "selectItems" => {
            select(state, operation, target, at, args)?;
            return state.remember();
        }
        "seek" => {
            let at = at.clamp(0, state.display().duration()?);
            if state.source_mode {
                state.source_time = at;
            } else {
                state.project.playhead = Tick(at);
                state.history.view(&state.project)?;
                state.dirty = true;
            }
            return Ok(());
        }
        "view" | "timelineZoom" => {
            let mut project = state.project.clone();
            if operation == "view" {
                project.composition_view = View {
                    zoom: number(args, "zoom", 1.0),
                    offset_x: number(args, "offsetX", 0.0),
                    offset_y: number(args, "offsetY", 0.0),
                };
            } else {
                project.pixels_per_second =
                    number(args, "pixelsPerSecond", project.pixels_per_second);
            }
            history::validate(&project)?;
            state.history.view(&project)?;
            state.project = project;
            state.dirty = true;
            return workspace.flush(state, cancel);
        }
        "undo" | "redo" => {
            state.remember()?;
            if let Some(project) = state.history.step(operation == "redo")? {
                state.project = project;
                state.selection = state
                    .selections
                    .get(&state.history.info.id)
                    .cloned()
                    .unwrap_or_default();
                state.source_mode = false;
                return workspace.changed(state, cancel);
            }
            return workspace.flush(state, cancel);
        }
        "copy" | "cut" => {
            let model = filter(&state.project, &state.selection, false)?;
            state.clipboard = model.has_content().then_some(model);
            if operation == "copy" || state.clipboard.is_none() {
                return Ok(());
            }
        }
        _ => {}
    }
    state.remember()?;
    let mut project = state.project.clone();
    let mut selected = None;
    match operation {
        "cut" | "delete" => project = filter(&project, &state.selection, true)?,
        "rippleDelete" => project = ripple::delete(&project, &state.selection)?,
        "rippleTrim" => {
            project = ripple::trim(&project, &state.selection, string(args, "side")?, at)?
        }
        "splitAll" => ripple::split_all(&mut project, at)?,
        "shift" => ripple::shift(&mut project, &state.selection, integer(args, "frames", 0))?,
        "paste" => {
            if let Some(model) = state.clipboard.as_ref() {
                paste(&mut project, model, at)?;
            }
        }
        "split" => split(
            &mut project,
            &state.selection,
            target,
            at,
            flag(args, "effect"),
            flag(args, "preserveTime"),
        )?,
        "speed" | "duration" => {
            let targets = if args.get("ids").is_some() {
                ids(args, "ids")?
            } else {
                state.selection.clip_ids.clone()
            };
            if targets.iter().any(|id| !project.clips.iter().any(|clip| clip.id == *id)) {
                return Err("입력을 시작한 영상 조각이 더 이상 없습니다.".into());
            }
            speeds(
                &mut project,
                &targets,
                number(args, "value", 0.0),
                u32::from(operation == "duration"),
            )?;
        }
        "move" if flag(args, "group") && state.selection.primary.is_some() => move_group(
            &mut project,
            &state.selection,
            time_arg(args, "delta", 0)?,
            integer(args, "trackOffset", 0),
        )?,
        "move" => {
            if let Some(id) = target {
                move_one(&mut project, id, at, args)?;
            }
        }
        "trim" => {
            if let Some(id) = target {
                trim(&mut project, &state.library, id, args)?;
            }
        }
        "mute" => {
            project
                .tracks
                .iter_mut()
                .find(|t| Some(t.id) == target)
                .ok_or("영상 트랙이 없습니다.")?
                .is_muted = flag(args, "value")
        }
        "visibility" => {
            if let Some(track) = project.tracks.iter_mut().find(|t| Some(t.id) == target) {
                track.is_visible = flag(args, "value");
            } else {
                project
                    .effect_tracks
                    .iter_mut()
                    .find(|t| Some(t.id) == target)
                    .ok_or("트랙이 없습니다.")?
                    .is_visible = flag(args, "value")
            }
        }
        "reorder" => reorder(&mut project, id(args, "id")?, integer(args, "index", 0))?,
        "resize" => resize_canvas(
            &mut project,
            integer(args, "width", 0),
            integer(args, "height", 0),
        )?,
        "outputSettings" => {
            project.settings.frame_rate_numerator =
                integer(args, "fps", project.settings.frame_rate_numerator);
            project.settings.frame_rate_denominator = integer(args, "denominator", 1);
            project.settings.playback_speed =
                number(args, "speed", project.settings.playback_speed);
        }
        "background" => project.background_color = string(args, "color")?.to_owned(),
        "place" => {
            let (changes, _) = placement_draft(state, args)?;
            replace_placements(&mut project, changes);
            state.snap = None;
        }
        "aspect" => {
            let chosen = selected_placements(state);
            for item in project
                .placements
                .iter_mut()
                .filter(|p| chosen.iter().any(|c| c.id == p.id))
            {
                item.preserve_aspect = flag(args, "value");
            }
        }
        "resetPlacement" => {
            for mut placement in selected_placements(state) {
                let clip = project
                    .clips
                    .iter()
                    .find(|c| c.placement_id == placement.id)
                    .ok_or("화면 배치에 연결된 영상이 없습니다.")?;
                let _lease = state.library.acquire(clip.asset_id)?;
                let (width, height) = display_size(state.library.asset(clip.asset_id)?, cancel)?;
                placement.rect.width = f64::from(width);
                placement.rect.height = f64::from(height);
                placement.crop = None;
                placement.stretch = false;
                replace_placements(&mut project, vec![placement]);
            }
        }
        "addEffect" => {
            let mut effect = effect_draft(&project, args, Uuid::new_v4(), Uuid::new_v4())?;
            if effect.kind == 4 {
                if effect.style.text.trim().is_empty() {
                    return Ok(());
                }
                workspace.media.fit_text(&mut effect)?;
            }
            let mut selection = Selection::default();
            selection.replace(vec![], vec![effect.id]);
            selected = Some(selection);
            project.effect_tracks.push(EffectTrack {
                id: effect.track_id,
                name: EFFECT_NAMES[effect.kind as usize].into(),
                is_visible: true,
            });
            project.layer_order.push(effect.track_id);
            project.effects.push(effect);
        }
        "effectStyle" | "effectPlace" => {
            let effect = project
                .effects
                .iter_mut()
                .find(|e| Some(e.id) == target)
                .ok_or("선택한 효과가 없습니다.")?;
            if operation == "effectPlace" {
                effect.rect = transformed(effect.rect, false, args)?;
            } else {
                let style = read_style(args, &effect.style)?;
                let refit = effect.kind == 4
                    && (style.text != effect.style.text
                        || style.font_size != effect.style.font_size
                        || style.font_family != effect.style.font_family);
                if refit && style.text.trim().is_empty() {
                    return Ok(());
                }
                effect.style = style;
                if refit {
                    workspace.media.fit_text(effect)?;
                }
            }
        }
        _ => return Err("지원하지 않는 영상 편집 명령입니다.".into()),
    }
    let nudge = matches!(operation, "place" | "effectPlace" | "shift").then(|| Nudge {
        operation: operation.to_owned(),
        target,
        clips: state.selection.clip_ids.clone(),
        effects: state.selection.effect_ids.clone(),
    });
    let held = flag(args, "repeat")
        && nudge.is_some()
        && state
            .nudge
            .as_ref()
            .is_some_and(|(id, last)| *id == state.history.info.id && Some(last) == nudge.as_ref());
    if held {
        workspace.replace(state, project, cancel)?;
    } else {
        workspace.commit(state, project, selected, cancel)?;
    }
    state.nudge = nudge.map(|value| (state.history.info.id, value));
    Ok(())
}

// 키를 누르고 있는 동안 이어지는 위치 이동인지 판단할 기준입니다.
#[derive(PartialEq)]
pub(super) struct Nudge {
    operation: String,
    target: Option<Uuid>,
    clips: Vec<Uuid>,
    effects: Vec<Uuid>,
}

// 선택이 없을 때 편집할 영상으로 화면에 보이는 클립을 먼저 고릅니다.
pub(super) fn uppermost(project: &Project, active: &[usize]) -> Option<usize> {
    active
        .iter()
        .copied()
        .min_by_key(|&index| !project.track_visible(project.clips[index].track_id))
}

// 키보드와 타임라인의 영상·효과 선택에 기존 레이어 순서를 적용합니다.
fn select(
    state: &mut State,
    operation: &str,
    target: Option<Uuid>,
    at: i64,
    args: &Value,
) -> HostResult<()> {
    let project = &state.project;
    let selected = &mut state.selection;
    match operation {
        "clearSelection" => *selected = Selection::default(),
        "selectItems" => {
            let clips = ids(args, "clipIds")?;
            let effects = ids(args, "effectIds")?;
            if clips.iter().any(|id| !project.clips.iter().any(|item| item.id == *id))
                || effects.iter().any(|id| !project.effects.iter().any(|item| item.id == *id))
            {
                return Err("선택할 타임라인 항목이 없습니다.".into());
            }
            selected.replace(clips, effects);
        }
        "selectAll" => selected.replace(
            project.clips.iter().map(|c| c.id).collect(),
            project.effects.iter().map(|e| e.id).collect(),
        ),
        "selectPlacements" => {
            let candidates: Vec<_> = project
                .active(at, false)?
                .into_iter()
                .filter(|&i| project.track_visible(project.clips[i].track_id))
                .map(|i| project.clips[i].id)
                .collect();
            let desired = if args.get("ids").is_some() {
                ids(args, "ids")?
                    .into_iter()
                    .filter(|id| candidates.contains(id))
                    .collect()
            } else {
                candidates
            };
            if flag(args, "additive") {
                for id in desired {
                    if !selected.clip_ids.contains(&id) {
                        selected.clip_ids.push(id);
                    }
                }
                selected.primary = selected
                    .clip_ids
                    .last()
                    .map(|&id| SelectionItem {
                        id,
                        is_effect: false,
                    })
                    .or(selected.primary);
            } else {
                selected.replace(desired, vec![]);
            }
        }
        _ => {
            let item = SelectionItem {
                id: target.ok_or("선택할 타임라인 항목이 없습니다.")?,
                is_effect: flag(args, "effect"),
            };
            let mut ordered = Vec::new();
            for track in project.layer_order.iter().rev() {
                let mut clips: Vec<_> = project
                    .clips
                    .iter()
                    .filter(|c| c.track_id == *track)
                    .collect();
                clips.sort_by_key(|c| c.start);
                ordered.extend(clips.into_iter().map(|c| SelectionItem {
                    id: c.id,
                    is_effect: false,
                }));
                let mut effects: Vec<_> = project
                    .effects
                    .iter()
                    .filter(|e| e.track_id == *track)
                    .collect();
                effects.sort_by_key(|e| e.start);
                ordered.extend(effects.into_iter().map(|e| SelectionItem {
                    id: e.id,
                    is_effect: true,
                }));
            }
            let index = ordered
                .iter()
                .position(|candidate| *candidate == item)
                .ok_or("선택할 타임라인 항목이 없습니다.")?;
            let toggle = flag(args, "toggle");
            let anchor = if flag(args, "extend") {
                selected
                    .anchor
                    .and_then(|a| ordered.iter().position(|other| *other == a))
            } else {
                None
            };
            if !toggle {
                selected.clip_ids.clear();
                selected.effect_ids.clear();
            }
            if let Some(anchor) = anchor {
                for &next in &ordered[index.min(anchor)..=index.max(anchor)] {
                    select_item(selected, next, false);
                }
            } else {
                select_item(selected, item, toggle);
                selected.anchor = Some(item);
            }
            selected.primary = if selected.contains(item) {
                Some(item)
            } else {
                ordered
                    .into_iter()
                    .rev()
                    .find(|other| selected.contains(*other))
            };
        }
    }
    Ok(())
}

// 단일 조각을 선택에 추가하거나 수정키로 해당 조각을 해제합니다.
fn select_item(selected: &mut Selection, item: SelectionItem, toggle: bool) {
    let items = if item.is_effect {
        &mut selected.effect_ids
    } else {
        &mut selected.clip_ids
    };
    if let Some(index) = items.iter().position(|&id| id == item.id) {
        if toggle {
            items.remove(index);
        }
    } else {
        items.push(item.id);
    }
}

// 기존 편집 엔진에서 출력 시간을 영상의 절대 시작 값으로 바꿉니다.
pub(super) fn position(project: &Project, at: i64, quantize: bool) -> HostResult<i64> {
    let clips: Vec<_> = project.clips.iter().map(Clip::time).collect();
    let mut result = 0;
    check(
        unsafe {
            native::ezshot_timeline_position(
                clips.as_ptr(),
                clips.len(),
                project.settings.native(),
                at,
                u32::from(quantize),
                &mut result,
            )
        },
        "영상 시간 위치 계산",
    )?;
    Ok(result)
}

// 레이어 경계나 기존 트랙의 빈 위치에 새 원본과 독립 배치를 추가합니다.
pub(super) fn insert(
    project: &mut Project,
    asset: &Asset,
    size: (i32, i32),
    at: i64,
    track: Option<Uuid>,
    layer: Option<i32>,
    x: Option<f64>,
    y: Option<f64>,
) -> HostResult<()> {
    let bounds = project.canvas()?;
    let center = !project.placements.is_empty() || track.is_some();
    let width = f64::from(size.0);
    let height = f64::from(size.1);
    let rect = Rect {
        x: x.unwrap_or(if center {
            bounds.x + (bounds.width - width) / 2.0
        } else {
            0.0
        }),
        y: y.unwrap_or(if center {
            bounds.y + (bounds.height - height) / 2.0
        } else {
            0.0
        }),
        width,
        height,
    };
    let placement_id = Uuid::new_v4();
    let (track_id, start) = if let Some(track_id) = track {
        if !project.tracks.iter().any(|item| item.id == track_id) {
            return Err("삽입할 영상 트랙이 없습니다.".into());
        }
        let items: Vec<_> = project.clips.iter().map(Clip::item).collect();
        let mut start = 0;
        check(
            unsafe {
                commands::ezshot_timeline_insert_start(
                    range(&items),
                    &track_id.to_bytes_le(),
                    asset.duration.0,
                    at,
                    project.settings.playback_speed,
                    0,
                    &mut start,
                )
            },
            "영상 트랙 빈 구간 찾기",
        )?;
        (track_id, start)
    } else {
        let start = position(project, at, true)?;
        let track = Uuid::new_v4();
        let index = layer.map_or(project.layer_order.len(), |index| index as usize);
        if index > project.layer_order.len() {
            return Err("영상 레이어 위치가 올바르지 않습니다.".into());
        }
        project.layer_order.insert(index, track);
        project.tracks.push(Track {
            id: track,
            name: asset.name.clone(),
            is_muted: false,
            is_visible: true,
        });
        sort_tracks(project);
        (track, start)
    };
    project.placements.push(Placement {
        id: placement_id,
        rect,
        preserve_aspect: true,
        stretch: true,
        crop: None,
    });
    project.clips.push(Clip {
        id: Uuid::new_v4(),
        asset_id: asset.id,
        source_in: Tick(0),
        source_out: asset.duration,
        gap_before: Tick(0),
        track_id,
        placement_id,
        start: Tick(start),
        playback_speed: 1.0,
    });
    Ok(())
}

// 공통 레이어를 기준으로 영상과 효과 행의 유형별 순서를 동기화합니다.
fn sort_tracks(project: &mut Project) {
    let indices: HashMap<_, _> = project
        .layer_order
        .iter()
        .enumerate()
        .map(|(i, id)| (*id, i))
        .collect();
    project
        .tracks
        .sort_by_key(|t| indices.get(&t.id).copied().unwrap_or(usize::MAX));
    project
        .effect_tracks
        .sort_by_key(|t| indices.get(&t.id).copied().unwrap_or(usize::MAX));
}

// 영상·효과의 참조 ID를 Rust 선택 명령의 공통 항목으로 연결합니다.
fn items(project: &Project) -> HostResult<(Vec<selection::Item>, Vec<selection::Item>)> {
    let video = project
        .clips
        .iter()
        .map(|c| {
            Ok(selection::Item {
                id: c.id.to_bytes_le(),
                track: c.track_id.to_bytes_le(),
                placement: c.placement_id.to_bytes_le(),
                start: c.start.0,
                end: c.at(1, 1.0, 0)?.ticks,
            })
        })
        .collect::<HostResult<_>>()?;
    let effects = project
        .effects
        .iter()
        .map(|e| selection::Item {
            id: e.id.to_bytes_le(),
            track: e.track_id.to_bytes_le(),
            placement: [0; 16],
            start: e.start.0,
            end: e.end.0,
        })
        .collect();
    Ok((video, effects))
}

// 기존 네이티브 타임라인의 GUID 바이트 순서 배열을 구성합니다.
fn guids(values: impl IntoIterator<Item = Uuid>) -> Vec<[u8; 16]> {
    values.into_iter().map(|id| id.to_bytes_le()).collect()
}

// 네이티브 필터 비트에 해당하는 기존 항목만 순서대로 남깁니다.
fn keep<T>(values: &mut Vec<T>, bits: &mut impl Iterator<Item = u8>) {
    values.retain(|_| bits.next() == Some(1));
}

// 복사·삭제에서 연결된 요소를 기존 네이티브 필터 결과로 고릅니다.
pub(super) fn filter(project: &Project, selected: &Selection, remove: bool) -> HostResult<Project> {
    let (clips, effects) = items(project)?;
    let tracks = guids(project.tracks.iter().map(|t| t.id));
    let effect_tracks = guids(project.effect_tracks.iter().map(|t| t.id));
    let placements = guids(project.placements.iter().map(|p| p.id));
    let layers = guids(project.layer_order.iter().copied());
    let clip_ids = guids(selected.clip_ids.iter().copied());
    let effect_ids = guids(selected.effect_ids.iter().copied());
    let input = selection::FilterInput {
        clips: range(&clips),
        effects: range(&effects),
        tracks: range(&tracks),
        effect_tracks: range(&effect_tracks),
        placements: range(&placements),
        layers: range(&layers),
        selected_clips: range(&clip_ids),
        selected_effects: range(&effect_ids),
        remove: u32::from(remove),
        reserved: 0,
    };
    let mut result = vec![
        0;
        clips.len()
            + effects.len()
            + tracks.len()
            + effect_tracks.len()
            + placements.len()
            + layers.len()
    ];
    check(
        unsafe {
            selection::ezshot_timeline_selection_filter(&input, result.as_mut_ptr(), result.len())
        },
        "영상 선택 조각 정리",
    )?;
    let mut next = project.clone();
    let mut flags = result.into_iter();
    keep(&mut next.clips, &mut flags);
    keep(&mut next.effects, &mut flags);
    keep(&mut next.tracks, &mut flags);
    keep(&mut next.effect_tracks, &mut flags);
    keep(&mut next.placements, &mut flags);
    keep(&mut next.layer_order, &mut flags);
    if remove && next.clips.is_empty() && !project.clips.is_empty() {
        next.retained_canvas_bounds = Some(project.canvas()?);
    }
    Ok(next)
}

// 붙여넣기 시간과 원본 배속을 Rust에서 계산하고 모델 식별자만 새로 생성합니다.
fn paste(project: &mut Project, source: &Project, at: i64) -> HostResult<()> {
    let (_, effects) = items(source)?;
    let clips: Vec<_> = source.clips.iter().map(Clip::time).collect();
    let current: Vec<_> = project.clips.iter().map(Clip::time).collect();
    let input = selection::PasteInput {
        clips: range(&clips),
        effects: range(&effects),
        current: range(&current),
        settings: project.settings.native(),
        source_speed: source.settings.playback_speed,
        time: at,
    };
    let mut clip_out = clips.clone();
    let mut effect_out = vec![movement(); effects.len()];
    check(
        unsafe {
            selection::ezshot_timeline_selection_paste(
                &input,
                clip_out.as_mut_ptr(),
                effect_out.as_mut_ptr(),
            )
        },
        "선택한 영상 조각 붙여넣기",
    )?;
    let tracks: HashMap<_, _> = source
        .layer_order
        .iter()
        .map(|&id| (id, Uuid::new_v4()))
        .collect();
    let placements: HashMap<_, _> = source
        .placements
        .iter()
        .map(|p| (p.id, Uuid::new_v4()))
        .collect();
    for (mut clip, time) in source.clips.iter().cloned().zip(clip_out) {
        clip.id = Uuid::new_v4();
        clip.track_id = tracks[&clip.track_id];
        clip.placement_id = placements[&clip.placement_id];
        clip.set_time(time);
        project.clips.push(clip);
    }
    for (mut effect, time) in source.effects.iter().cloned().zip(effect_out) {
        effect.id = Uuid::new_v4();
        effect.track_id = tracks[&effect.track_id];
        effect.start = Tick(time.start);
        effect.end = Tick(time.end);
        project.effects.push(effect);
    }
    project
        .tracks
        .extend(source.tracks.iter().cloned().map(|mut t| {
            t.id = tracks[&t.id];
            t
        }));
    project
        .effect_tracks
        .extend(source.effect_tracks.iter().cloned().map(|mut t| {
            t.id = tracks[&t.id];
            t
        }));
    project
        .placements
        .extend(source.placements.iter().cloned().map(|mut p| {
            p.id = placements[&p.id];
            p
        }));
    project
        .layer_order
        .extend(source.layer_order.iter().map(|id| tracks[id]));
    Ok(())
}

// 기존 편집 엔진이 계산한 배속과 트랙 내 후속 위치를 적용합니다.
fn speeds(project: &mut Project, values: &[Uuid], value: f64, kind: u32) -> HostResult<()> {
    if !value.is_finite() || value <= 0.0 {
        return Err("영상 배속 또는 길이는 양수여야 합니다.".into());
    }
    let selected = guids(values.iter().copied());
    let input: Vec<_> = project.clips.iter().map(Clip::item).collect();
    let mut output: Vec<_> = project.clips.iter().map(Clip::time).collect();
    check(
        unsafe {
            native::ezshot_timeline_speeds(
                input.as_ptr(),
                input.len(),
                selected.as_ptr(),
                selected.len(),
                project.settings.native(),
                value,
                kind,
                output.as_mut_ptr(),
            )
        },
        "영상 배속·길이 변경",
    )?;
    for (clip, time) in project.clips.iter_mut().zip(output) {
        clip.set_time(time);
    }
    Ok(())
}

// 영상과 효과의 기존 컷 판정을 사용하고 두 번째 조각에만 새 식별자를 부여합니다.
pub(super) fn split(
    project: &mut Project,
    selected: &Selection,
    requested: Option<Uuid>,
    at: i64,
    effect: bool,
    preserve: bool,
) -> HostResult<()> {
    let empty = selected.clip_ids.is_empty() && selected.effect_ids.is_empty();
    let (clips, effects) = match requested {
        Some(id) if effect => (vec![], vec![id]),
        Some(id) => (vec![id], vec![]),
        None if empty => (
            uppermost(project, &project.active(at, false)?)
                .map(|i| project.clips[i].id)
                .into_iter()
                .collect(),
            vec![],
        ),
        None => (selected.clip_ids.clone(), selected.effect_ids.clone()),
    };
    let single = requested.is_some() || empty;
    if !clips.is_empty() {
        let target = position(project, at, single && !preserve)?;
        let ids = guids(clips);
        let items: Vec<_> = project.clips.iter().map(Clip::item).collect();
        let mut output: Vec<_> = project
            .clips
            .iter()
            .map(|c| native::Split {
                left: c.time(),
                right: c.time(),
                split: 0,
                reserved: 0,
            })
            .collect();
        check(
            unsafe {
                native::ezshot_timeline_split(
                    items.as_ptr(),
                    items.len(),
                    ids.as_ptr(),
                    ids.len(),
                    project.settings.native(),
                    target,
                    u32::from(single),
                    output.as_mut_ptr(),
                )
            },
            "영상 클립 나누기",
        )?;
        let mut next = Vec::new();
        for (mut clip, value) in project.clips.drain(..).zip(output) {
            clip.set_time(value.left);
            next.push(clip.clone());
            if value.split != 0 {
                clip.id = Uuid::new_v4();
                clip.set_time(value.right);
                next.push(clip);
            }
        }
        project.clips = next;
    }
    if !effects.is_empty() {
        let target = if requested.is_some() {
            effect_position(project.settings, at, preserve, None)?.0
        } else {
            at
        };
        let (_, items) = items(project)?;
        let ids = guids(effects);
        let mut output = vec![0; items.len()];
        check(
            unsafe {
                selection::ezshot_timeline_effect_split(
                    range(&items),
                    range(&ids),
                    project.settings.native(),
                    target,
                    output.as_mut_ptr(),
                )
            },
            "영상 효과 나누기",
        )?;
        let mut new = Vec::new();
        for (effect, yes) in project.effects.iter_mut().zip(output) {
            if yes == 0 {
                continue;
            }
            let mut right = effect.clone();
            right.id = Uuid::new_v4();
            right.start = Tick(target);
            effect.end = Tick(target);
            new.push(right);
        }
        project.effects.extend(new);
    }
    Ok(())
}

// 원본 및 효과의 양끝은 기존 Rust 트림 경계로 계산합니다.
fn trim(project: &mut Project, library: &Library, id: Uuid, args: &Value) -> HostResult<()> {
    let start = time_arg(args, "start", 0)?;
    let end = time_arg(args, "end", 0)?;
    if flag(args, "effect") {
        if let Some(effect) = project.effects.iter_mut().find(|e| e.id == id) {
            let preserve = flag(args, "preserveTime");
            effect.start = Tick(effect_position(project.settings, start, preserve, None)?.0);
            effect.end = Tick(effect_position(project.settings, end, preserve, None)?.0);
        }
    } else {
        let clip = project
            .clips
            .iter_mut()
            .find(|c| c.id == id)
            .ok_or("자르기 대상 영상이 없습니다.")?;
        let mut result = clip.time();
        let duration = library.asset(clip.asset_id)?.duration.0;
        check(
            unsafe {
                native::ezshot_timeline_trim(
                    clip.time(),
                    project.settings.native(),
                    start,
                    end,
                    duration,
                    &mut result,
                )
            },
            "영상 트림",
        )?;
        clip.set_time(result);
    }
    Ok(())
}

// 효과의 독립 시간축 위치 계산을 기존 네이티브 명령에 위임합니다.
fn effect_position(
    settings: Settings,
    time: i64,
    preserve: bool,
    moving: Option<(i64, i64)>,
) -> HostResult<(i64, i64)> {
    let mut start = 0;
    let mut end = 0;
    let (from, to) = moving.unwrap_or((0, 0));
    check(
        unsafe {
            commands::ezshot_timeline_effect_position(
                time,
                settings.native(),
                u32::from(preserve),
                from,
                to,
                u32::from(moving.is_some()),
                &mut start,
                &mut end,
            )
        },
        "영상 효과 시간 계산",
    )?;
    Ok((start, end))
}

// 네이티브 복수 이동의 고정 길이 출력 항목을 초기화합니다.
fn movement() -> selection::Movement {
    selection::Movement {
        track: [0; 16],
        start: 0,
        end: 0,
        duplicate: 0,
        reserved: 0,
    }
}

// 여러 영상과 효과의 시간 및 트랙 이동을 Rust 계산 결과에 따라 적용합니다.
pub(super) fn move_group(
    project: &mut Project,
    chosen: &Selection,
    delta: i64,
    offset: i32,
) -> HostResult<()> {
    let (clips, effects) = items(project)?;
    let tracks = guids(project.tracks.iter().map(|t| t.id));
    let effect_tracks = guids(project.effect_tracks.iter().map(|t| t.id));
    let selected_clips = guids(chosen.clip_ids.iter().copied());
    let selected_effects = guids(chosen.effect_ids.iter().copied());
    let input = selection::Input {
        clips: range(&clips),
        effects: range(&effects),
        tracks: range(&tracks),
        effect_tracks: range(&effect_tracks),
        selected_clips: range(&selected_clips),
        selected_effects: range(&selected_effects),
        speed: project.settings.playback_speed,
        delta,
        offset,
        reserved: 0,
    };
    let mut clip_out = vec![movement(); clips.len()];
    let mut effect_out = vec![movement(); effects.len()];
    let mut track_out = vec![0; tracks.len()];
    let mut effect_track_out = vec![0; effect_tracks.len()];
    let mut changed = 0;
    check(
        unsafe {
            selection::ezshot_timeline_selection_move(
                &input,
                clip_out.as_mut_ptr(),
                effect_out.as_mut_ptr(),
                track_out.as_mut_ptr(),
                effect_track_out.as_mut_ptr(),
                &mut changed,
            )
        },
        "선택 영상·효과 이동",
    )?;
    if changed == 0 {
        return Ok(());
    }
    for (clip, value) in project.clips.iter_mut().zip(clip_out) {
        clip.start = Tick(value.start);
        clip.track_id = Uuid::from_bytes_le(value.track);
        if value.duplicate != 0 {
            let mut placement = project
                .placements
                .iter()
                .find(|p| p.id == clip.placement_id)
                .ok_or("공유 배치가 없습니다.")?
                .clone();
            placement.id = Uuid::new_v4();
            clip.placement_id = placement.id;
            project.placements.push(placement);
        }
    }
    for (effect, value) in project.effects.iter_mut().zip(effect_out) {
        effect.start = Tick(value.start);
        effect.end = Tick(value.end);
        effect.track_id = Uuid::from_bytes_le(value.track);
    }
    keep(&mut project.tracks, &mut track_out.into_iter());
    keep(
        &mut project.effect_tracks,
        &mut effect_track_out.into_iter(),
    );
    prune_layers(project);
    Ok(())
}

// 단일 영상·효과를 옮기며 드래그에서 확정한 시간은 대상 행에 관계없이 보존합니다.
fn move_one(project: &mut Project, id: Uuid, at: i64, args: &Value) -> HostResult<()> {
    let explicit = optional_id(args, "trackId")?;
    let index = args["layerIndex"].as_i64().map(|n| n as usize);
    let preserve = flag(args, "preserveTime");
    if flag(args, "effect") {
        let Some(i) = project.effects.iter().position(|e| e.id == id) else {
            return Ok(());
        };
        let original = project.effects[i].clone();
        let track = if let Some(index) = index {
            let solo = project
                .effects
                .iter()
                .filter(|e| e.track_id == original.track_id)
                .count()
                == 1;
            let mut track = project
                .effect_tracks
                .iter()
                .find(|t| t.id == original.track_id)
                .ok_or("이동할 효과 트랙이 없습니다.")?
                .clone();
            if !solo {
                track.id = Uuid::new_v4();
                project.effect_tracks.push(track.clone());
            }
            insert_layer(project, track.id, solo, index)?;
            track.id
        } else {
            explicit.unwrap_or(original.track_id)
        };
        if !project.effect_tracks.iter().any(|t| t.id == track) {
            return Err("대상 효과 트랙이 없습니다.".into());
        }
        let moved = effect_position(
            project.settings,
            at,
            preserve,
            Some((original.start.0, original.end.0)),
        )?;
        let effect = &mut project.effects[i];
        effect.track_id = track;
        effect.start = Tick(moved.0);
        effect.end = Tick(moved.1);
        project
            .effect_tracks
            .retain(|t| project.effects.iter().any(|e| e.track_id == t.id));
    } else {
        let Some(i) = project.clips.iter().position(|c| c.id == id) else {
            return Ok(());
        };
        let original = project.clips[i].clone();
        let start = position(project, at, !preserve)?;
        let track = if let Some(index) = index {
            let solo = project
                .clips
                .iter()
                .filter(|c| c.track_id == original.track_id)
                .count()
                == 1;
            let mut track = project
                .tracks
                .iter()
                .find(|t| t.id == original.track_id)
                .ok_or("이동할 영상 트랙이 없습니다.")?
                .clone();
            if !solo {
                track.id = Uuid::new_v4();
                project.tracks.push(track.clone());
            }
            insert_layer(project, track.id, solo, index)?;
            track.id
        } else {
            explicit.unwrap_or(original.track_id)
        };
        if !project.tracks.iter().any(|t| t.id == track) {
            return Err("대상 영상 트랙이 없습니다.".into());
        }
        let clip = &mut project.clips[i];
        clip.start = Tick(start);
        clip.track_id = track;
        if track != original.track_id
            && project
                .clips
                .iter()
                .any(|c| c.id != id && c.placement_id == original.placement_id)
        {
            let mut placement = project
                .placements
                .iter()
                .find(|p| p.id == original.placement_id)
                .ok_or("공유 배치가 없습니다.")?
                .clone();
            placement.id = Uuid::new_v4();
            project.clips[i].placement_id = placement.id;
            project.placements.push(placement);
        }
        project
            .tracks
            .retain(|t| project.clips.iter().any(|c| c.track_id == t.id));
    }
    prune_layers(project);
    sort_tracks(project);
    Ok(())
}

// 새 레이어를 삽입하거나 유일한 클립이 있던 행의 위치를 변경합니다.
fn insert_layer(project: &mut Project, id: Uuid, existing: bool, index: usize) -> HostResult<()> {
    if existing {
        project.layer_order.retain(|layer| *layer != id);
    }
    if index > project.layer_order.len() {
        return Err("레이어 위치가 범위를 벗어났습니다.".into());
    }
    project.layer_order.insert(index, id);
    Ok(())
}

// 연결을 잃은 영상 및 효과 행 식별자를 레이어에서 정리합니다.
fn prune_layers(project: &mut Project) {
    project.layer_order.retain(|id| {
        project.tracks.iter().any(|t| t.id == *id)
            || project.effect_tracks.iter().any(|t| t.id == *id)
    });
}

// 공통 레이어 재배치는 기존 네이티브 검증과 순서 계산을 사용합니다.
fn reorder(project: &mut Project, track: Uuid, index: i32) -> HostResult<()> {
    let input = guids(project.layer_order.iter().copied());
    let mut result = input.clone();
    check(
        unsafe {
            layers::ezshot_timeline_layer_reorder(
                range(&input),
                &track.to_bytes_le(),
                index,
                result.as_mut_ptr(),
            )
        },
        "영상 레이어 재배치",
    )?;
    project.layer_order = result.into_iter().map(Uuid::from_bytes_le).collect();
    sort_tracks(project);
    Ok(())
}

// 배치 하나를 그룹 및 해상도 조작의 기존 네이티브 항목으로 변환합니다.
fn group_item(item: &Placement) -> group::Item {
    group::Item {
        id: item.id.to_bytes_le(),
        rect: item.rect.native(),
    }
}

// 해상도 변경에서 모든 영상·효과 치수와 스타일을 기존 Rust 엔진으로 변환합니다.
fn resize_canvas(project: &mut Project, width: i32, height: i32) -> HostResult<()> {
    if width < 2 || height < 2 || width % 2 != 0 || height % 2 != 0 {
        return Err("캔버스 해상도는 양의 짝수 픽셀이어야 합니다.".into());
    }
    if !project.has_content() {
        return Ok(());
    }
    let bounds = project.canvas()?;
    if bounds.width == f64::from(width) && bounds.height == f64::from(height) {
        return Ok(());
    }
    let items: Vec<_> = project.placements.iter().map(group_item).collect();
    let effects: Vec<_> = project
        .effects
        .iter()
        .map(|e| canvas::Effect {
            rect: e.rect.native(),
            font: e.style.font_size,
            stroke: e.style.stroke_width,
            strength: e.style.strength,
        })
        .collect();
    let referenced = guids(
        project
            .clips
            .iter()
            .map(|c| c.placement_id)
            .collect::<HashSet<_>>(),
    );
    let input = canvas::Input {
        placements: range(&items),
        effects: range(&effects),
        referenced: range(&referenced),
        bounds: bounds.native(),
        width,
        height,
    };
    let mut resized: Vec<_> = items.iter().map(|i| i.rect).collect();
    let mut styles = effects.clone();
    check(
        unsafe {
            canvas::ezshot_timeline_canvas_resize(&input, resized.as_mut_ptr(), styles.as_mut_ptr())
        },
        "영상 캔버스 해상도 변경",
    )?;
    for (placement, rect) in project.placements.iter_mut().zip(resized) {
        placement.rect = Rect::from_native(rect);
    }
    for (effect, value) in project.effects.iter_mut().zip(styles) {
        effect.rect = Rect::from_native(value.rect);
        effect.style.font_size = value.font;
        effect.style.stroke_width = value.stroke;
        effect.style.strength = value.strength;
    }
    project.settings.width = width;
    project.settings.height = height;
    project.retained_canvas_bounds = Some(Rect {
        x: 0.0,
        y: 0.0,
        width: f64::from(width),
        height: f64::from(height),
    });
    Ok(())
}

// 선택된 영상이 참조하는 실제 배치를 중복 없이 반환합니다.
fn selected_placements(state: &State) -> Vec<Placement> {
    let ids: HashSet<_> = state
        .project
        .clips
        .iter()
        .filter(|c| state.selection.clip_ids.contains(&c.id))
        .map(|c| c.placement_id)
        .collect();
    state
        .project
        .placements
        .iter()
        .filter(|p| ids.contains(&p.id))
        .cloned()
        .collect()
}

// 같은 배치 식별자의 화면 변경만 적용합니다.
pub(super) fn replace_placements(project: &mut Project, placements: Vec<Placement>) {
    for item in placements {
        if let Some(place) = project.placements.iter_mut().find(|p| p.id == item.id) {
            *place = item;
        }
    }
}

// 기존 도형 변형으로 이동이나 손잡이 크기 조절을 계산합니다.
fn transformed(original: Rect, preserve: bool, args: &Value) -> HostResult<Rect> {
    let mut rect = original.native();
    let handle = integer(args, "handle", -1);
    let (dx, dy) = (number(args, "dx", 0.0), number(args, "dy", 0.0));
    let shift = u32::from(flag(args, "shift"));
    let code = if handle < 0 {
        unsafe { geom::ezshot_placement_move(rect, dx, dy, shift, &mut rect) }
    } else {
        unsafe {
            geom::ezshot_resize(
                rect,
                handle,
                dx,
                dy,
                u32::from(preserve),
                shift,
                u32::from(flag(args, "centered")),
                &mut rect,
            )
        }
    };
    check(code, "영상 배치 변형")?;
    Ok(Rect::from_native(rect))
}

// 이동·크기·자르기의 배치와 안내선을 초안과 확정이 함께 사용합니다.
pub(super) fn placement_draft(
    state: &mut State,
    args: &Value,
) -> HostResult<(Vec<Placement>, Value)> {
    let mut chosen = selected_placements(state);
    let had_selection = !chosen.is_empty();
    chosen.retain(|p| {
        state
            .project
            .clips
            .iter()
            .any(|c| c.placement_id == p.id && state.project.track_visible(c.track_id))
    });
    if had_selection && chosen.is_empty() {
        return Err("꺼진 영상은 화면에서 옮길 수 없습니다. 먼저 켜 주세요.".into());
    }
    let Some(first) = chosen.first().cloned() else {
        return Err("선택한 영상 배치가 없습니다.".into());
    };
    let handle = integer(args, "handle", -1);
    let resize = handle >= 0;
    let preserve = chosen.iter().all(|p| p.preserve_aspect);
    let group_items: Vec<_> = chosen.iter().map(group_item).collect();
    let mut original = first.rect.native();
    if chosen.len() > 1 {
        check(
            unsafe {
                group::ezshot_group_bounds(group_items.as_ptr(), group_items.len(), &mut original)
            },
            "선택 영상 그룹 경계",
        )?;
    }
    let mut vertical = Value::Null;
    let mut horizontal = Value::Null;
    if flag(args, "crop") {
        if !resize || chosen.len() != 1 {
            return Err("자르기는 단일 영상 손잡이에서 시작합니다.".into());
        }
        if number(args, "dx", 0.0) != 0.0 || number(args, "dy", 0.0) != 0.0 {
            let mut crop_args = args.clone();
            crop_args["shift"] = Value::Bool(false);
            let desired = transformed(first.rect, false, &crop_args)?.native();
            let mut crop = Crop::native(None);
            let mut rect = original;
            check(
                unsafe {
                    spatial::ezshot_crop_bounds(
                        original,
                        Crop::native(first.crop),
                        desired,
                        &mut rect,
                        &mut crop,
                    )
                },
                "영상 원본 자르기",
            )?;
            chosen[0].rect = Rect::from_native(rect);
            chosen[0].stretch = true;
            let result = Crop {
                left: crop.left,
                top: crop.top,
                right: crop.right,
                bottom: crop.bottom,
            };
            chosen[0].crop = (result
                != Crop {
                    left: 0.0,
                    top: 0.0,
                    right: 1.0,
                    bottom: 1.0,
                })
            .then_some(result);
        }
    } else {
        let mut proposed = transformed(Rect::from_native(original), preserve, args)?.native();
        if flag(args, "snap") {
            let selected: Vec<_> = chosen.iter().map(|p| p.id).collect();
            let at = state.project.playhead.0;
            if state.snap.as_ref().is_none_or(|value| {
                value.item != first.id || value.selected != selected || value.at != at
            }) {
                let items: Vec<_> = state.project.placements.iter().map(group_item).collect();
                let active = guids(
                    state
                        .project
                        .active(at, false)?
                        .into_iter()
                        .filter(|&i| state.project.track_visible(state.project.clips[i].track_id))
                        .map(|i| state.project.clips[i].placement_id),
                );
                let excluded = guids(selected.iter().copied());
                let input = snap::Input {
                    selected: first.id.to_bytes_le(),
                    placements: items.as_ptr(),
                    count: items.len(),
                    active: active.as_ptr(),
                    active_count: active.len(),
                    excluded: excluded.as_ptr(),
                    excluded_count: excluded.len(),
                    canvas: state.project.canvas()?.native(),
                };
                let mut result = ptr::null_mut();
                check(
                    unsafe { snap::ezshot_placement_snap_create(&input, &mut result) },
                    "영상 스냅 준비",
                )?;
                state.snap = Some(Snap {
                    handle: result,
                    item: first.id,
                    selected,
                    at,
                });
            }
            let (rect, vert, horiz) = snap_rect(
                state.snap.as_ref().expect("열린 스냅 세션"),
                original,
                proposed,
                handle,
                preserve,
                args,
            )?;
            proposed = rect;
            vertical = vert;
            horizontal = horiz;
        }
        if chosen.len() == 1 {
            chosen[0].rect = Rect::from_native(proposed);
        } else {
            if resize {
                check(
                    unsafe {
                        group::ezshot_group_constrain(
                            group_items.as_ptr(),
                            group_items.len(),
                            original,
                            proposed,
                            handle,
                            u32::from(preserve),
                            u32::from(flag(args, "shift")),
                            u32::from(flag(args, "centered")),
                            &mut proposed,
                        )
                    },
                    "영상 그룹 크기 제한",
                )?;
            }
            let mut result: Vec<_> = group_items
                .iter()
                .enumerate()
                .map(|(index, item)| group::Transformed {
                    index,
                    rect: item.rect,
                })
                .collect();
            let mut written = 0;
            check(
                unsafe {
                    group::ezshot_group_apply(
                        group_items.as_ptr(),
                        group_items.len(),
                        original,
                        proposed,
                        u32::from(resize),
                        result.as_mut_ptr(),
                        result.len(),
                        &mut written,
                    )
                },
                "영상 그룹 배치 변경",
            )?;
            for item in result.into_iter().take(written) {
                chosen[item.index].rect = Rect::from_native(item.rect);
            }
        }
    }
    let data = json!({"placements":web(&chosen)?,"vertical":vertical,"horizontal":horizontal});
    Ok((chosen, data))
}

// 기존 네이티브 세션의 드래그 단계 이동 좌표와 안내선을 읽습니다.
fn snap_rect(
    session: &Snap,
    original: geom::Rect,
    proposed: geom::Rect,
    handle: i32,
    preserve: bool,
    args: &Value,
) -> HostResult<(geom::Rect, Value, Value)> {
    let flags = u32::from(flag(args, "bypass"))
        | (u32::from(preserve) << 1)
        | (u32::from(flag(args, "shift")) << 2)
        | (u32::from(flag(args, "centered")) << 3);
    let request = snap::Request {
        mode: u32::from(handle >= 0),
        reserved: 0,
        original_id: session.item.to_bytes_le(),
        placement_id: session.item.to_bytes_le(),
        original,
        placement: proposed,
        zoom: number(args, "zoom", 1.0),
        handle,
        flags,
    };
    let mut result = snap::ResultData {
        rect: proposed,
        vertical: snap::Guide::default(),
        horizontal: snap::Guide::default(),
        flags: 0,
        reserved: 0,
    };
    check(
        unsafe { snap::ezshot_placement_snap_update(session.handle, &request, &mut result) },
        "영상 스냅 처리",
    )?;
    Ok((
        result.rect,
        guide(result.vertical, result.flags & 1 != 0),
        guide(result.horizontal, result.flags & 2 != 0),
    ))
}

// 스냅 선이 존재하는 축만 화면에 안내 좌표를 반환합니다.
fn guide(value: snap::Guide, present: bool) -> Value {
    if !present {
        Value::Null
    } else {
        json!({"position":value.position,"start":value.start,"end":value.end})
    }
}

// 도형 초안과 확정에서 공통의 효과 좌표와 독립 시간 경계를 사용합니다.
pub(super) fn effect_draft(
    project: &Project,
    args: &Value,
    id: Uuid,
    track_id: Uuid,
) -> HostResult<Effect> {
    let name = args["shape"]
        .as_str()
        .or_else(|| args["kind"].as_str())
        .ok_or("효과 종류가 없습니다.")?;
    let kind = EFFECT_KEYS
        .iter()
        .position(|key| key.eq_ignore_ascii_case(name))
        .ok_or("효과 종류가 올바르지 않습니다.")?;
    let start = time_arg(args, "start", project.playhead.0)?;
    let duration = project.duration()?;
    let end = time_arg(
        args,
        "end",
        if duration > start {
            duration
        } else {
            start.saturating_add(3 * SECOND)
        },
    )?;
    Ok(Effect {
        id,
        track_id,
        kind: kind as i32,
        start: Tick(start),
        end: Tick(end),
        style: read_style(args, &Style::default())?,
        is_visible: true,
        rect: Rect {
            x: number(args, "x", 0.0),
            y: number(args, "y", 0.0),
            width: number(args, "width", 0.0),
            height: number(args, "height", 0.0),
        },
        flip_x: flag(args, "flipX"),
        flip_y: flag(args, "flipY"),
    })
}

// 초안 종류가 가리키는 변형 또는 스타일만 갱신합니다.
pub(super) fn transformed_effect(effect: &Effect, args: &Value) -> HostResult<Effect> {
    let mut value = effect.clone();
    if args["kind"].as_str() == Some("style") {
        value.style = read_style(args, &value.style)?;
    } else {
        value.rect = transformed(value.rect, false, args)?;
    }
    Ok(value)
}

// 전달된 효과 옵션만 기존 스타일 위에 반영합니다.
fn read_style(args: &Value, basis: &Style) -> HostResult<Style> {
    let mut style = web(basis)?;
    if let Some(updates) = args["style"].as_object() {
        for (key, value) in updates {
            if style.get(key).is_some() && !value.is_null() {
                style[key] = value.clone();
            }
        }
    }
    from_web(style)
}
