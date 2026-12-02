use super::{overlap, valid};
use crate::{Cancel, INVALID, boundary, check_cancel};

// 정규화·개별 클리핑 없이 순서대로 합산해 최종 제한기 이전의 중첩 소리를 보존합니다.
pub(crate) fn add(
    input: &[f32],
    output: &mut [f32],
    cancel: Cancel,
    context: usize,
) -> Result<(), i32> {
    if input.len() != output.len() {
        return Err(INVALID);
    }
    for (source, target) in input.chunks(4096).zip(output.chunks_mut(4096)) {
        check_cancel(cancel, context)?;
        if source
            .iter()
            .zip(target.iter())
            .any(|(a, b)| !a.is_finite() || !b.is_finite() || !(*a + *b).is_finite())
        {
            return Err(INVALID);
        }
        for (a, b) in source.iter().zip(target) {
            *b += *a;
        }
    }
    Ok(())
}

// 서로 겹치지 않는 원본·누산 배열을 빌리며 실패한 누산 배열은 호출자가 폐기합니다.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ezshot_audio_mix_add(
    input: *const f32,
    output: *mut f32,
    count: usize,
    cancel: Cancel,
    context: usize,
) -> i32 {
    boundary(|| {
        if !valid(input, count)
            || !valid(output, count)
            || overlap(input as usize, count * 4, output as usize, count * 4)
        {
            return Err(INVALID);
        }
        check_cancel(cancel, context)?;
        if count == 0 {
            return Ok(());
        }
        let source = unsafe { std::slice::from_raw_parts(input, count) };
        let target = unsafe { std::slice::from_raw_parts_mut(output, count) };
        add(source, target, cancel, context)
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    // 한도를 넘는 중간 합과 위상 상쇄를 보존하고 비정상 입력은 차단합니다.
    #[test]
    fn sums_without_clipping_or_normalizing() {
        let mut mix = [0.0; 4];
        add(&[0.8, -0.8, 0.5, 0.0], &mut mix, None, 0).unwrap();
        add(&[0.8, 0.8, -0.5, 0.2], &mut mix, None, 0).unwrap();
        assert_eq!(mix, [1.6, 0.0, 0.0, 0.2]);
        assert_eq!(add(&[f32::NAN], &mut [0.0], None, 0), Err(INVALID));
        assert_eq!(add(&[f32::MAX], &mut [f32::MAX], None, 0), Err(INVALID));
    }
}
