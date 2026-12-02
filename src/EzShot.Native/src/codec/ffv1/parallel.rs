use super::{Frame, Parameters, Range, Slice, check_cancel, decode_region};
use crate::container::{Error, Result};
use std::sync::{Mutex, atomic::AtomicBool};

struct Job<'a, 'b> {
    input: Range<'a>,
    slice: &'b mut Slice,
    result: Option<Result<Frame>>,
}

// 색차 끝의 반올림까지 포함한 독립 영역 픽셀 버퍼의 실제 크기를 합산합니다.
pub(super) fn storage_bytes(width: usize, height: usize, parameters: &Parameters) -> usize {
    let full = width * height * (1 + usize::from(parameters.alpha));
    let chroma = if parameters.chroma {
        let (sx, sy) = if parameters.rgb {
            (0, 0)
        } else {
            (parameters.shift_x, parameters.shift_y)
        };
        2 * width.div_ceil(1 << sx) * height.div_ceil(1 << sy)
    } else {
        0
    };
    (full + chroma) * 2
}

// 각 영역이 자기 픽셀·문맥만 소유하도록 묶고 공유 작업 풀의 모든 처리가 끝난 뒤 합칩니다.
pub(super) fn decode(
    pending: Vec<(Range<'_>, usize)>,
    slices: &mut [Slice],
    parameters: &Parameters,
    frame: &mut Frame,
    cancel: &AtomicBool,
) -> Result<()> {
    let mut available: Vec<_> = slices.iter_mut().map(Some).collect();
    let mut jobs = Vec::new();
    for (input, index) in pending {
        let slice = available
            .get_mut(index)
            .and_then(Option::take)
            .ok_or(Error::Invalid("FFV1 중복 문맥 작업"))?;
        jobs.push(Mutex::new(Job {
            input,
            slice,
            result: None,
        }));
    }
    let status = crate::work_pool::rows(jobs.len(), |index| {
        let mut job = jobs[index].lock().map_err(|_| crate::PANIC)?;
        let result = (|| {
            check_cancel(cancel)?;
            let Job { input, slice, .. } = &mut *job;
            let mut tile = Frame::new(slice.header.width, slice.header.height, parameters)?;
            decode_region(
                input,
                slice,
                parameters,
                &mut tile,
                (slice.header.x, slice.header.y),
                cancel,
            )?;
            Ok(tile)
        })();
        job.result = Some(result);
        Ok(())
    });
    status.map_err(|_| Error::Invalid("FFV1 병렬 작업 실패"))?;
    for job in jobs {
        let job = job
            .into_inner()
            .map_err(|_| Error::Invalid("FFV1 병렬 문맥 잠금"))?;
        let tile = job.result.ok_or(Error::Invalid("FFV1 병렬 영역 누락"))??;
        let header = &job.slice.header;
        for (index, (source, target)) in tile.planes.into_iter().zip(&mut frame.planes).enumerate()
        {
            let chroma = !parameters.rgb && parameters.chroma && (index == 1 || index == 2);
            let (sx, sy) = if chroma {
                (parameters.shift_x, parameters.shift_y)
            } else {
                (0, 0)
            };
            let x = header.x >> sx;
            let y = header.y >> sy;
            if x + source.width > target.width || y + source.height > target.height {
                return Err(Error::Invalid("FFV1 병렬 평면 경계"));
            }
            for row in 0..source.height {
                check_cancel(cancel)?;
                target.pixels
                    [(row + y) * target.width + x..(row + y) * target.width + x + source.width]
                    .copy_from_slice(&source.pixels[row * source.width..(row + 1) * source.width]);
            }
        }
    }
    Ok(())
}
