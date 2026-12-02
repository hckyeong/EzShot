use crate::{
    platform::Frame,
    protocol::{Cancellation, HostResult},
};
use std::time::{Duration, Instant};

mod rows;

const BANDS: usize = 8;
const COLUMNS: usize = 12;
const WIDTH: usize = 16;
const HEIGHT: usize = 12;

#[derive(Clone, Copy)]
pub struct Anchor {
    x: usize,
    y: usize,
    tracked: bool,
}

pub enum Difference {
    Moved { shift: usize, anchors: Vec<Anchor> },
    Stationary,
    Uncertain,
}

// 가로 구간별 연속 행의 합의로 본문 이동을 구하고 원본 블록과 이전 본문의 정지를 검증합니다.
pub fn compare(
    previous: &Frame,
    current: &Frame,
    body: &[Anchor],
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<Difference> {
    check(cancel, deadline)?;
    if current.width != previous.width
        || current.height != previous.height
        || current.width < WIDTH
        || current.height < HEIGHT * 2
        || current
            .width
            .checked_mul(current.height)
            .and_then(|pixels| pixels.checked_mul(4))
            != Some(current.bgra.len())
        || previous.bgra.len() != current.bgra.len()
    {
        return Ok(Difference::Uncertain);
    }
    if previous.bgra == current.bgra {
        return Ok(Difference::Stationary);
    }
    let preferred = match rows::displacement(previous, current, cancel, deadline)? {
        rows::Evidence::Moved(shift) => Some(shift),
        rows::Evidence::Ambiguous => return Ok(Difference::Uncertain),
        rows::Evidence::Unavailable => None,
    };
    let mut matches = Vec::with_capacity(BANDS * COLUMNS);
    let mut tracked = 0;
    let mut tracked_zero = 0;
    let mut tracked_positive = 0;
    let mut zero = 0;
    let mut positive = 0;
    let mut zero_bands = 0u32;
    for anchor in select_anchors(previous, body, previous.height, cancel, deadline)? {
        check(cancel, deadline)?;
        tracked += usize::from(anchor.tracked);
        let Some(shift) =
            find_displacement(previous, current, anchor, preferred, cancel, deadline)?
        else {
            continue;
        };
        let band = (BANDS - 1).min((anchor.y - shift) * BANDS / (previous.height - shift));
        matches.push((anchor, shift, band));
        if shift == 0 {
            zero += 1;
            if anchor.tracked || body.is_empty() {
                zero_bands |= 1 << band;
            }
            tracked_zero += usize::from(anchor.tracked);
        } else {
            positive += 1;
            tracked_positive += usize::from(anchor.tracked);
        }
    }
    let mut qualifying = matches
        .iter()
        .filter_map(|&(_, shift, _)| (shift > 0).then_some(shift))
        .collect::<Vec<_>>();
    qualifying.sort_unstable();
    qualifying.dedup();
    let mut best = None;
    for shift in qualifying {
        let mut count = 0;
        let mut bands = 0u32;
        for &(_, value, band) in &matches {
            if value == shift {
                count += 1;
                bands |= 1 << band;
            }
        }
        if count < 4 || bands.count_ones() < 2 {
            continue;
        }
        if best.is_some() {
            return Ok(Difference::Uncertain);
        }
        best = Some((shift, count));
    }
    if let Some((shift, count)) = best {
        if count * 4 >= (positive + tracked_zero) * 3 {
            let anchors = matches
                .iter()
                .filter(|(_, value, _)| *value == shift)
                .map(|(anchor, _, _)| Anchor {
                    y: anchor.y - shift,
                    tracked: true,
                    ..*anchor
                })
                .collect();
            return Ok(Difference::Moved { shift, anchors });
        }
    } else {
        let stationary = if body.is_empty() { zero } else { tracked_zero };
        if tracked_positive == 0
            && positive == 0
            && stationary >= 4
            && zero_bands.count_ones() >= 2
            && (body.is_empty() || tracked_zero * 4 >= tracked * 3)
        {
            return Ok(Difference::Stationary);
        }
    }
    Ok(Difference::Uncertain)
}

// 이동을 지지한 본문 구간과 이동분으로 고정 UI를 제외한 높이를 보수적으로 추정합니다.
pub fn moving_height(anchors: &[Anchor], shift: usize) -> Option<usize> {
    let top = anchors.iter().map(|anchor| anchor.y).min()?;
    let bottom = anchors.iter().map(|anchor| anchor.y).max()?;
    bottom
        .checked_sub(top)?
        .checked_add(HEIGHT)?
        .checked_add(shift)
}

// 본문 이동을 지지한 겹침 블록이 누적된 이미지의 같은 좌표에서도 맞는지 확인합니다.
pub fn verify(
    accumulated: &Frame,
    previous: &Frame,
    current: &Frame,
    shift: usize,
    footer: usize,
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<bool> {
    let overlap = current.height.saturating_sub(footer + shift);
    if overlap < HEIGHT * 2 {
        return Ok(false);
    }
    let offset = accumulated.height - current.height;
    let mut eligible = 0;
    let mut supporting = 0;
    let mut bands = 0u32;
    for anchor in select_anchors(current, &[], overlap, cancel, deadline)? {
        check(cancel, deadline)?;
        let Some(moved) = patch(
            previous,
            current,
            anchor.x,
            anchor.y + shift,
            anchor.y,
            false,
        ) else {
            continue;
        };
        if patch(previous, current, anchor.x, anchor.y, anchor.y, false)
            .is_some_and(|value| value <= moved)
        {
            continue;
        }
        eligible += 1;
        if patch(
            accumulated,
            current,
            anchor.x,
            offset + anchor.y + shift,
            anchor.y,
            false,
        )
        .is_some()
        {
            supporting += 1;
            bands |= 1 << (BANDS - 1).min(anchor.y * BANDS / overlap);
        }
    }
    Ok(supporting >= 4 && bands.count_ones() >= 2 && supporting * 4 >= eligible * 3)
}

// 이전 본문 좌표를 우선 넣고 나머지 8×12 격자에서 세로 경계가 뚜렷한 원본 구간을 고릅니다.
fn select_anchors(
    frame: &Frame,
    tracked: &[Anchor],
    height: usize,
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<Vec<Anchor>> {
    let mut slots = [None; BANDS * COLUMNS];
    let columns = COLUMNS.min(frame.width / WIDTH);
    let bands = BANDS.min(height / HEIGHT);
    if columns == 0 || bands == 0 {
        return Ok(Vec::new());
    }
    for anchor in tracked {
        if anchor.y + HEIGHT > height {
            continue;
        }
        let band = (bands - 1).min(anchor.y * bands / height);
        let column = (columns - 1).min(anchor.x * columns / frame.width);
        slots[band * COLUMNS + column].get_or_insert(*anchor);
    }
    for band in 0..bands {
        for column in 0..columns {
            check(cancel, deadline)?;
            let slot = &mut slots[band * COLUMNS + column];
            if slot.is_some() {
                continue;
            }
            let left = column * frame.width / columns;
            let right = (column + 1) * frame.width / columns - WIDTH + 1;
            let top = band * height / bands;
            let bottom = (band + 1) * height / bands - HEIGHT + 1;
            let mut best = 7;
            for y in (top..bottom).step_by(2) {
                check(cancel, deadline)?;
                for x in (left..right).step_by(4) {
                    let score = vertical_information(frame, x, y);
                    if score > best {
                        *slot = Some(Anchor {
                            x,
                            y,
                            tracked: false,
                        });
                        best = score;
                    }
                }
            }
        }
    }
    Ok(slots.into_iter().flatten().collect())
}

// 빈 배경을 제외하도록 원본 블록의 세로 RGB 경계만 누적합니다.
fn vertical_information(frame: &Frame, x: usize, y: usize) -> usize {
    let stride = frame.width * 4;
    let mut information = 0;
    for dx in (0..WIDTH).step_by(4) {
        for row in (0..HEIGHT - 1).step_by(5) {
            let index = (y + row) * stride + (x + dx) * 4;
            for channel in 0..3 {
                information += frame.bgra[index + channel]
                    .abs_diff(frame.bgra[index + stride + channel])
                    as usize;
            }
        }
    }
    information
}

// 연속 행에서 확인한 후보를 블록으로 검증하며 후보가 없으면 블록 자체의 유일한 이동을 찾습니다.
fn find_displacement(
    previous: &Frame,
    current: &Frame,
    anchor: Anchor,
    preferred: Option<usize>,
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<Option<usize>> {
    if let Some(shift) = preferred {
        for value in [shift, 0] {
            if value <= anchor.y
                && patch(
                    previous,
                    current,
                    anchor.x,
                    anchor.y,
                    anchor.y - value,
                    true,
                )
                .is_some()
                && patch(
                    previous,
                    current,
                    anchor.x,
                    anchor.y,
                    anchor.y - value,
                    false,
                )
                .is_some()
            {
                return Ok(Some(value));
            }
        }
        return Ok(None);
    }
    let mut best = f64::INFINITY;
    let mut runner = f64::INFINITY;
    let mut displacement = None;
    for shift in 0..=anchor.y.min(current.height - HEIGHT * 2) {
        if shift.is_multiple_of(32) {
            check(cancel, deadline)?;
        }
        if patch(
            previous,
            current,
            anchor.x,
            anchor.y,
            anchor.y - shift,
            true,
        )
        .is_none()
        {
            continue;
        }
        let Some(error) = patch(
            previous,
            current,
            anchor.x,
            anchor.y,
            anchor.y - shift,
            false,
        ) else {
            continue;
        };
        if error < best {
            runner = best;
            best = error;
            displacement = Some(shift);
        } else {
            runner = runner.min(error);
        }
        if best == 0. && runner == 0. {
            return Ok(None);
        }
    }
    if (best > 0. && runner.is_finite()) || runner - best < 0.1 {
        return Ok(None);
    }
    Ok(displacement)
}

// 기존 블록의 평균 RGB 오차와 큰 오차 비율을 함께 적용합니다.
fn patch(
    previous: &Frame,
    current: &Frame,
    x: usize,
    previous_y: usize,
    current_y: usize,
    sample: bool,
) -> Option<f64> {
    let mut sum = 0;
    let mut large = 0;
    let count = if sample { 12 } else { WIDTH * HEIGHT };
    let step = if sample { 5 } else { 1 };
    let stride = previous.width * 4;
    for row in 0..HEIGHT {
        if sample && !matches!(row, 0 | 5 | 11) {
            continue;
        }
        let a = (previous_y + row) * stride + x * 4;
        let b = (current_y + row) * stride + x * 4;
        for dx in (0..WIDTH).step_by(step) {
            let a = a + dx * 4;
            let b = b + dx * 4;
            let blue = previous.bgra[a].abs_diff(current.bgra[b]);
            let green = previous.bgra[a + 1].abs_diff(current.bgra[b + 1]);
            let red = previous.bgra[a + 2].abs_diff(current.bgra[b + 2]);
            sum += blue as usize + green as usize + red as usize;
            large += usize::from(blue.max(green).max(red) > 6);
            if sum > count * 3 * 2 || large * 50 > count {
                return None;
            }
        }
    }
    Some(sum as f64 / (count * 3) as f64)
}

// 한 비교와 누적 이음 검증에는 기존 1초 예산을 적용합니다.
pub fn deadline() -> Instant {
    Instant::now() + Duration::from_secs(1)
}

// CPU 루프에서 요청 취소와 해당 비교의 시간 제한을 분리해 확인합니다.
fn check(cancel: &Cancellation, deadline: Instant) -> HostResult<()> {
    cancel.check()?;
    if Instant::now() > deadline {
        return Err("SC-PROCESSING-TIMEOUT · 행 매칭 시간 제한에 도달했습니다.".into());
    }
    Ok(())
}
