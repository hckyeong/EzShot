// ShareX의 넓은 연속 행 비교 원리를 BGRA 행 지문과 원본 재검증으로 적용합니다.
// 참고: ShareX.ScreenCaptureLib/ScrollingCaptureManager.cs의 CombineImages.
use super::*;

pub(super) enum Evidence {
    Moved(usize),
    Ambiguous,
    Unavailable,
}
use std::{collections::hash_map::DefaultHasher, hash::Hasher};

struct Signature {
    hash: u64,
    informative: bool,
}

#[derive(Clone, Copy, Default)]
struct Run {
    length: usize,
    changed: usize,
    start: usize,
    left: usize,
    right: usize,
}

// 독립 가로 구간의 연속 행에서 같은 이동을 지지하는 실제 내용의 면적을 모읍니다.
pub(super) fn displacement(
    previous: &Frame,
    current: &Frame,
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<Evidence> {
    let width = current.width;
    let height = current.height;
    let side = (width / 20).max(50).min(width / 3);
    let mut ranges = vec![
        (side, width - side),
        (width / 4, width - side),
        (side, width * 3 / 4),
    ];
    // 본문과 별도로 움직이거나 갱신되는 위젯이 넓은 행 전체를 무효화하지 않게 합니다.
    ranges.extend((0..7).map(|column| (column * width / 8, (column + 2) * width / 8)));
    ranges.sort_unstable();
    ranges.dedup();
    let mut weights = vec![0usize; height];
    let mut evidence = vec![Run::default(); height];
    let mut ambiguous = false;
    for (left, right) in ranges {
        let before = signatures(previous, left, right, cancel, deadline)?;
        let after = signatures(current, left, right, cancel, deadline)?;
        let mut scores = vec![Run::default(); height];
        for shift in 1..height.saturating_sub(HEIGHT * 2) {
            if shift.is_multiple_of(32) {
                check(cancel, deadline)?;
            }
            let mut length = 0;
            let mut changed = 0;
            for y in 0..height - shift {
                if before[y + shift].hash != after[y].hash {
                    length = 0;
                    changed = 0;
                    continue;
                }
                length += 1;
                changed += usize::from(after[y].informative && before[y].hash != after[y].hash);
                if changed >= HEIGHT * 2
                    && length >= HEIGHT * 4
                    && (changed, length) > (scores[shift].changed, scores[shift].length)
                {
                    scores[shift] = Run {
                        length,
                        changed,
                        start: y + 1 - length,
                        left,
                        right,
                    };
                }
            }
        }
        let Some((shift, best)) = scores
            .iter()
            .enumerate()
            .max_by_key(|(_, run)| (run.changed, run.length))
        else {
            continue;
        };
        if best.changed == 0 {
            continue;
        }
        let runner = scores
            .iter()
            .enumerate()
            .filter(|(value, _)| *value != shift)
            .map(|(_, run)| run.changed)
            .max()
            .unwrap_or(0);
        // 빈 여백의 긴 일치나 주기 무늬의 여러 후보는 이동의 근거로 사용하지 않습니다.
        if runner * 4 >= best.changed * 3 {
            ambiguous = true;
            continue;
        }
        weights[shift] += best.changed * (right - left);
        if best.changed > evidence[shift].changed {
            evidence[shift] = *best;
        }
    }
    let Some((shift, &weight)) = weights.iter().enumerate().max_by_key(|(_, value)| **value) else {
        return Ok(Evidence::Unavailable);
    };
    if weight == 0 {
        return Ok(if ambiguous {
            Evidence::Ambiguous
        } else {
            Evidence::Unavailable
        });
    }
    let runner = weights
        .iter()
        .enumerate()
        .filter(|(value, _)| *value != shift)
        .map(|(_, value)| *value)
        .max()
        .unwrap_or(0);
    if runner * 4 >= weight * 3 {
        return Ok(Evidence::Ambiguous);
    }
    let best = evidence[shift];
    for y in best.start..best.start + best.length {
        if y.is_multiple_of(64) {
            check(cancel, deadline)?;
        }
        if row(previous, y + shift, best.left, best.right) != row(current, y, best.left, best.right) {
            return Ok(Evidence::Unavailable);
        }
    }
    Ok(Evidence::Moved(shift))
}

// 각 행은 한 번만 해싱하고 균일 배경을 구분해 빈 여백이 이동 근거가 되지 않게 합니다.
fn signatures(
    frame: &Frame,
    left: usize,
    right: usize,
    cancel: &Cancellation,
    deadline: Instant,
) -> HostResult<Vec<Signature>> {
    let mut result = Vec::with_capacity(frame.height);
    for y in 0..frame.height {
        if y.is_multiple_of(64) {
            check(cancel, deadline)?;
        }
        let pixels = row(frame, y, left, right);
        let mut hasher = DefaultHasher::new();
        hasher.write(pixels);
        let first = &pixels[..3];
        let informative = pixels.chunks_exact(4).any(|pixel| &pixel[..3] != first);
        result.push(Signature {
            hash: hasher.finish(),
            informative,
        });
    }
    Ok(result)
}

// 크기가 확인된 프레임에서 선택한 가로 구간의 한 행을 빌립니다.
fn row(frame: &Frame, y: usize, left: usize, right: usize) -> &[u8] {
    let start = y * frame.width * 4;
    &frame.bgra[start + left * 4..start + right * 4]
}
