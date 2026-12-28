use super::{edit, *};
use ezshot_native::{preview_time, timeline_edit as native, timeline_time as time};

const BLOCKED: &str = "다른 트랙의 영상이 지울 구간에 걸쳐 있어 뒤를 당길 수 없습니다. 함께 지울 영상도 선택해 주세요.";
// 배속이 다른 영상을 같은 자리에서 자르면 반올림 때문에 끝이 몇 틱 어긋날 수 있습니다.
const ROUNDING: i64 = 8;

type Span = (i64, i64);

// 겹치거나 맞닿은 구간을 합쳐 시작 순서로 돌려줍니다.
fn merge(mut spans: Vec<Span>) -> Vec<Span> {
    spans.retain(|span| span.1 > span.0);
    spans.sort_unstable();
    let mut result: Vec<Span> = Vec::with_capacity(spans.len());
    for (start, end) in spans {
        match result.last_mut() {
            Some(last) if start <= last.1 => last.1 = last.1.max(end),
            _ => result.push((start, end)),
        }
    }
    result
}

// 지정 시각보다 앞에서 없앤 길이만큼 당긴 시각을 구합니다.
fn pulled(spans: &[Span], at: i64) -> i64 {
    at - spans
        .iter()
        .map(|&(start, end)| end.min(at).max(start) - start)
        .sum::<i64>()
}

// 전체 배속을 적용하기 전 클립의 시작과 끝을 구합니다.
fn raw(clip: &Clip) -> HostResult<Span> {
    Ok((clip.start.0, clip.at(1, 1.0, 0)?.ticks))
}

// 전체 배속을 적용하기 전 시각을 효과와 재생 위치가 쓰는 화면 시각으로 바꿉니다.
fn shown(project: &Project, at: i64) -> HostResult<i64> {
    let point = time::Clip {
        start: at,
        source_in: 0,
        source_out: 1,
        speed: 1.0,
    };
    let mut value = time::Value::default();
    check(
        unsafe {
            time::ezshot_timeline_time(0, point, project.settings.playback_speed, 0, &mut value)
        },
        "영상 시간 계산",
    )?;
    Ok(value.ticks)
}

// 구간이 출력 한 프레임 이상인지 편집 검증과 같은 기준으로 확인합니다.
fn has_frame(settings: Settings, length: i64, speed: f64) -> HostResult<bool> {
    let mut result = 0;
    check(
        unsafe { native::ezshot_timeline_has_frame(length, settings.native(), speed, &mut result) },
        "영상 프레임 확인",
    )?;
    Ok(result != 0)
}

// 출력 프레임 번호와 시각을 엔진의 반올림 규칙으로 바꿉니다.
fn frame_time(settings: Settings, kind: u32, value: i64) -> HostResult<i64> {
    let mut result = 0;
    check(
        unsafe {
            preview_time::ezshot_preview_time(
                kind,
                value,
                settings.frame_rate_numerator,
                settings.frame_rate_denominator,
                &mut result,
            )
        },
        "영상 프레임 계산",
    )?;
    Ok(result)
}

// 없앤 구간만큼 모든 트랙의 영상과 효과를 당기고 화면 시각으로 바꾼 구간을 돌려줍니다.
fn close(project: &mut Project, spans: Vec<Span>) -> HostResult<Vec<Span>> {
    let spans = merge(spans);
    if spans.is_empty() {
        return Ok(spans);
    }
    for clip in &project.clips {
        let (start, end) = raw(clip)?;
        if spans
            .iter()
            .any(|span| start + ROUNDING < span.1 && end > span.0 + ROUNDING)
        {
            return Err(BLOCKED.into());
        }
    }
    for clip in &mut project.clips {
        clip.start = Tick(pulled(&spans, clip.start.0));
    }
    settle(project)?;
    let visible = spans
        .iter()
        .map(|&(start, end)| Ok((shown(project, start)?, shown(project, end)?)))
        .collect::<HostResult<Vec<Span>>>()?;
    let mut gone = Selection::default();
    let settings = project.settings;
    for effect in &mut project.effects {
        effect.start = Tick(pulled(&visible, effect.start.0));
        effect.end = Tick(pulled(&visible, effect.end.0));
        if !has_frame(settings, effect.end.0 - effect.start.0, 1.0)? {
            gone.effect_ids.push(effect.id);
        }
    }
    if !gone.effect_ids.is_empty() {
        *project = edit::filter(project, &gone, true)?;
    }
    Ok(visible)
}

// 당긴 뒤 같은 트랙에 남은 몇 틱의 겹침만 뒤 클립을 밀어 없앱니다.
fn settle(project: &mut Project) -> HostResult<()> {
    let mut order: Vec<usize> = (0..project.clips.len()).collect();
    order.sort_by_key(|&index| {
        let clip = &project.clips[index];
        (clip.track_id, clip.start)
    });
    let mut last: Option<(Uuid, i64)> = None;
    for index in order {
        let clip = &mut project.clips[index];
        if let Some((track, end)) = last {
            if track == clip.track_id && clip.start.0 < end && end - clip.start.0 <= ROUNDING {
                clip.start = Tick(end);
            }
        }
        last = Some((clip.track_id, raw(clip)?.1));
    }
    Ok(())
}

// 선택한 영상과 효과를 지우고 영상이 있던 시간만큼 뒤를 당깁니다.
pub(super) fn delete(project: &Project, selection: &Selection) -> HostResult<Project> {
    let spans = project
        .clips
        .iter()
        .filter(|clip| selection.clip_ids.contains(&clip.id))
        .map(raw)
        .collect::<HostResult<_>>()?;
    let mut next = edit::filter(project, selection, true)?;
    close(&mut next, spans)?;
    Ok(next)
}

// 지정 시각 앞이나 뒤를 잘라 내고 뒤를 당깁니다. 재생 위치는 보던 장면을 따라갑니다.
pub(super) fn trim(
    project: &Project,
    selection: &Selection,
    side: &str,
    at: i64,
) -> HostResult<Project> {
    let front = match side {
        "start" => true,
        "end" => false,
        _ => return Err("잘라 낼 방향이 올바르지 않습니다.".into()),
    };
    let cut = edit::position(project, at, true)?;
    let mut targets = project.active(at, false)?;
    if targets
        .iter()
        .any(|&index| selection.clip_ids.contains(&project.clips[index].id))
    {
        targets.retain(|&index| selection.clip_ids.contains(&project.clips[index].id));
    } else {
        targets = edit::uppermost(project, &targets).into_iter().collect();
    }
    let mut next = project.clone();
    let mut spans = Vec::new();
    for index in targets {
        let clip = &mut next.clips[index];
        let (start, end) = raw(clip)?;
        if cut <= start || cut >= end {
            continue;
        }
        let source = clip.at(4, 1.0, cut)?.ticks;
        let speed = clip.at(6, project.settings.playback_speed, 0)?.speed;
        if !has_frame(project.settings, source - clip.source_in.0, speed)?
            || !has_frame(project.settings, clip.source_out.0 - source, speed)?
        {
            continue;
        }
        if front {
            clip.source_in = Tick(source);
            clip.start = Tick(end - clip.at(2, 1.0, 0)?.ticks);
            spans.push((start, clip.start.0));
        } else {
            clip.source_out = Tick(source);
            spans.push((raw(clip)?.1, end));
        }
    }
    if spans.is_empty() {
        return Err("재생 위치에 잘라 낼 영상이 없습니다.".into());
    }
    let visible = close(&mut next, spans)?;
    next.playhead = Tick(pulled(&visible, at));
    Ok(next)
}

// 꺼진 트랙과 숨긴 효과까지 지정 시각에 걸친 모든 항목을 한 번에 나눕니다.
pub(super) fn split_all(project: &mut Project, at: i64) -> HostResult<()> {
    let at = shown(project, edit::position(project, at, true)?)?;
    let everything = Selection {
        clip_ids: project.clips.iter().map(|clip| clip.id).collect(),
        effect_ids: project.effects.iter().map(|effect| effect.id).collect(),
        ..Selection::default()
    };
    edit::split(project, &everything, None, at, false, false)
}

// 선택한 항목 전체를 출력 프레임 단위로 옮깁니다. 가장 이른 항목은 0초에서 멈춥니다.
pub(super) fn shift(project: &mut Project, selection: &Selection, frames: i32) -> HostResult<()> {
    let speed = project.settings.playback_speed;
    let mut starts = Vec::new();
    for clip in &project.clips {
        if selection.clip_ids.contains(&clip.id) {
            starts.push(clip.at(0, speed, 0)?.ticks);
        }
    }
    starts.extend(
        project
            .effects
            .iter()
            .filter(|effect| selection.effect_ids.contains(&effect.id))
            .map(|effect| effect.start.0),
    );
    let Some(first) = starts.into_iter().min() else {
        return Ok(());
    };
    let frame = frame_time(project.settings, 0, first)?
        .saturating_add(i64::from(frames))
        .max(0);
    let target = frame_time(project.settings, 3, frame_time(project.settings, 1, frame)?)?;
    edit::move_group(project, selection, target - first, 0)?;
    if overlapped(project)? {
        return Err("같은 트랙의 다른 항목에 막혀 더 옮길 수 없습니다.".into());
    }
    Ok(())
}

// 같은 트랙에서 시간이 겹친 영상이나 효과가 있는지 확인합니다.
fn overlapped(project: &Project) -> HostResult<bool> {
    let mut rows = project
        .effects
        .iter()
        .map(|effect| (effect.track_id, effect.start.0, effect.end.0))
        .collect::<Vec<_>>();
    for clip in &project.clips {
        let (start, end) = raw(clip)?;
        rows.push((clip.track_id, start, end));
    }
    rows.sort_unstable();
    Ok(rows
        .windows(2)
        .any(|pair| pair[0].0 == pair[1].0 && pair[1].1 < pair[0].2))
}

#[cfg(test)]
mod tests {
    use super::*;

    // 트랙마다 길이가 정해진 영상을 이어 붙인 편집본을 만듭니다.
    fn project(rows: &[&[(i64, i64)]]) -> Project {
        let mut project = Project::new(Settings::default());
        for row in rows {
            let track = Uuid::new_v4();
            project.tracks.push(Track {
                id: track,
                name: "영상".into(),
                is_muted: false,
                is_visible: true,
            });
            project.layer_order.push(track);
            for &(start, end) in *row {
                let placement = Uuid::new_v4();
                project.placements.push(Placement {
                    id: placement,
                    rect: Rect {
                        x: 0.0,
                        y: 0.0,
                        width: 1920.0,
                        height: 1080.0,
                    },
                    preserve_aspect: true,
                    stretch: true,
                    crop: None,
                });
                project.clips.push(Clip {
                    id: Uuid::new_v4(),
                    asset_id: Uuid::new_v4(),
                    source_in: Tick(0),
                    source_out: Tick((end - start) * SECOND),
                    gap_before: Tick(0),
                    track_id: track,
                    placement_id: placement,
                    start: Tick(start * SECOND),
                    playback_speed: 1.0,
                });
            }
        }
        project
    }

    // 편집본의 모든 영상 구간을 초 단위로 모읍니다.
    fn spans(project: &Project) -> Vec<Span> {
        project
            .clips
            .iter()
            .map(|clip| {
                let (start, end) = raw(clip).unwrap();
                (start / SECOND, end / SECOND)
            })
            .collect()
    }

    // 지정한 순번의 영상을 선택합니다.
    fn pick(project: &Project, indices: &[usize]) -> Selection {
        Selection {
            clip_ids: indices
                .iter()
                .map(|&index| project.clips[index].id)
                .collect(),
            ..Selection::default()
        }
    }

    #[test]
    // 겹친 구간을 합치고 구간 안팎의 시각을 없앤 길이만큼만 당기는지 확인합니다.
    fn pulls_by_removed_length() {
        let spans = merge(vec![(8, 10), (2, 4), (3, 5), (5, 6), (7, 7)]);
        assert_eq!(spans, [(2, 6), (8, 10)]);
        for (at, expected) in [(0, 0), (2, 2), (4, 2), (6, 2), (7, 3), (9, 4), (12, 6)] {
            assert_eq!(pulled(&spans, at), expected, "{at}");
        }
    }

    #[test]
    // 지운 길이만큼 모든 트랙이 당겨지고 걸친 영상이 있으면 거부하는지 확인합니다.
    fn deletes_and_closes_every_track() {
        let source = project(&[&[(0, 2), (2, 5), (5, 9)], &[(6, 8)]]);
        let next = delete(&source, &pick(&source, &[1])).unwrap();
        assert_eq!(spans(&next), [(0, 2), (2, 6), (3, 5)]);
        let blocked = project(&[&[(0, 2), (2, 5)], &[(4, 8)]]);
        assert_eq!(
            delete(&blocked, &pick(&blocked, &[1])).unwrap_err(),
            BLOCKED
        );
        let both = delete(&blocked, &pick(&blocked, &[1, 2])).unwrap();
        assert_eq!(spans(&both), [(0, 2)]);
    }

    #[test]
    // 앞을 자르면 보던 장면을 따라가고 뒤를 자르면 재생 위치가 그대로인지 확인합니다.
    fn trims_around_the_playhead() {
        let source = project(&[&[(1, 5), (5, 9)]]);
        let front = trim(&source, &Selection::default(), "start", 3 * SECOND).unwrap();
        assert_eq!(spans(&front), [(1, 3), (3, 7)]);
        assert_eq!(front.clips[0].source_in, Tick(2 * SECOND));
        assert_eq!(front.playhead, Tick(SECOND));
        let back = trim(&source, &Selection::default(), "end", 3 * SECOND).unwrap();
        assert_eq!(spans(&back), [(1, 3), (3, 7)]);
        assert_eq!(back.clips[0].source_out, Tick(2 * SECOND));
        assert_eq!(back.playhead, Tick(3 * SECOND));
        for at in [0, SECOND, 9 * SECOND] {
            assert!(trim(&source, &Selection::default(), "start", at).is_err());
        }
    }

    #[test]
    // 배속이 달라 반올림이 어긋나는 영상도 함께 자르면 겹침 없이 이어지는지 확인합니다.
    fn trims_clips_with_different_speeds() {
        let mut source = project(&[&[(0, 7), (7, 9)], &[(0, 7), (7, 9)]]);
        for (index, speed) in [(0, 1.3), (2, 0.7)] {
            source.clips[index].playback_speed = speed;
            let end = raw(&source.clips[index]).unwrap().1;
            source.clips[index + 1].start = Tick(end);
        }
        let selected = pick(&source, &[0, 1, 2, 3]);
        for frame in 1..120 {
            let at = frame_time(
                source.settings,
                3,
                frame_time(source.settings, 1, frame).unwrap(),
            );
            let next = trim(&source, &selected, "start", at.unwrap()).unwrap();
            assert!(!overlapped(&next).unwrap(), "{frame}");
            history::validate(&next).unwrap();
        }
    }

    #[test]
    // 프레임 이동은 격자에 맞고 0초와 이웃 영상 앞에서 멈추는지 확인합니다.
    fn shifts_by_output_frames() {
        let mut source = project(&[&[(0, 2), (3, 5)]]);
        let selected = pick(&source, &[1]);
        shift(&mut source, &selected, -5).unwrap();
        assert_eq!(source.clips[1].start, Tick(3 * SECOND - 1_666_667));
        shift(&mut source, &selected, 5).unwrap();
        assert_eq!(source.clips[1].start, Tick(3 * SECOND));
        assert!(shift(&mut source.clone(), &selected, -31).is_err());
        let first = pick(&source, &[0]);
        let before = source.clone();
        shift(&mut source, &first, -1).unwrap();
        assert_eq!(source, before);
    }
}
