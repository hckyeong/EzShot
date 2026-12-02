use super::entropy::{Bits, Range, Rice};
use super::parameters::Quantization;
use crate::container::{Error, Result};

const RUN_BITS: [u32; 41] = [
    0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 9, 10, 11, 12, 13,
    14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24,
];

pub(super) enum Entropy<'a, 'b> {
    Range(&'b mut Range<'a>),
    Rice(Bits<'a>),
}
pub(super) enum Contexts {
    Range(Vec<[u8; 32]>),
    Rice(Vec<Rice>),
}
impl Contexts {
    // 선택한 부호의 상태만 할당하고 키프레임마다 초기 문맥을 복원합니다.
    pub fn new(quantization: &Quantization, rice: bool) -> Result<Self> {
        let count = quantization.count;
        if rice {
            let mut states = Vec::new();
            states.try_reserve_exact(count).map_err(|_| Error::Limit)?;
            states.resize(count, Rice::default());
            Ok(Self::Rice(states))
        } else {
            let mut states = Vec::new();
            states.try_reserve_exact(count).map_err(|_| Error::Limit)?;
            states.extend_from_slice(&quantization.initial);
            Ok(Self::Range(states))
        }
    }
    // 분할 영역의 양자화 표 변경 시 기존 문맥 용량을 판단합니다.
    pub fn count(&self) -> usize {
        match self {
            Self::Range(states) => states.len(),
            Self::Rice(states) => states.len(),
        }
    }
    // 음수 문맥의 부호 반전 전 잔차를 해당 문맥의 엔트로피 상태에서 복원합니다.
    fn sample(&mut self, context: usize, entropy: &mut Entropy<'_, '_>, bits: u32) -> Result<i32> {
        match (self, entropy) {
            (Self::Range(states), Entropy::Range(input)) => input.symbol(
                states
                    .get_mut(context)
                    .ok_or(Error::Invalid("FFV1 범위 문맥"))?,
                true,
            ),
            (Self::Rice(states), Entropy::Rice(input)) => states
                .get_mut(context)
                .ok_or(Error::Invalid("FFV1 골롬 문맥"))?
                .sample(input, bits),
            _ => Err(Error::Invalid("FFV1 부호 상태 불일치")),
        }
    }
}

pub(super) struct Rows {
    previous: Vec<i32>,
    current: Vec<i32>,
    width: usize,
}
impl Rows {
    // 두 행과 고정 경계만 보관하여 예측에 전체 중간 평면을 추가로 만들지 않습니다.
    pub fn new(width: usize) -> Result<Self> {
        let mut previous = Vec::new();
        let mut current = Vec::new();
        previous
            .try_reserve_exact(width + 6)
            .map_err(|_| Error::Limit)?;
        current
            .try_reserve_exact(width + 6)
            .map_err(|_| Error::Limit)?;
        previous.resize(width + 6, 0);
        current.resize(width + 6, 0);
        Ok(Self {
            previous,
            current,
            width,
        })
    }
    // 왼쪽·위·대각 표본의 중앙 예측을 계산하며 16비트 YUV 범위 부호 예외를 보존합니다.
    fn prediction(&self, x: usize, signed: bool) -> i32 {
        let convert = |value: i32| if signed { value as i16 as i32 } else { value };
        let left = convert(self.current[x + 2]);
        let top = convert(self.previous[x + 3]);
        let corner = convert(self.previous[x + 2]);
        (left + top - corner).clamp(left.min(top), left.max(top))
    }
    // 다섯 이웃 차이를 8비트 양자화 표에 투영해 문맥과 잔차 부호를 선택합니다.
    fn context(&self, x: usize, quantization: &Quantization) -> i32 {
        let left = self.current[x + 2];
        let top = self.previous[x + 3];
        let corner = self.previous[x + 2];
        let differences = [
            left - corner,
            corner - top,
            top - self.previous[x + 4],
            self.current[x + 1] - left,
            self.current[x + 3] - top,
        ];
        differences
            .iter()
            .zip(&quantization.tables)
            .map(|(difference, table)| table[(difference & 255) as usize])
            .sum()
    }
    // 한 행의 반복 길이·잔차·예측을 복원하고 다음 행을 위한 두 행 상태를 유지합니다.
    pub fn decode(
        &mut self,
        entropy: &mut Entropy<'_, '_>,
        contexts: &mut Contexts,
        quantization: &Quantization,
        bits: u32,
        signed: bool,
        run_index: &mut usize,
    ) -> Result<&[i32]> {
        std::mem::swap(&mut self.previous, &mut self.current);
        self.current[2] = self.previous[3];
        self.previous[self.width + 3] = self.previous[self.width + 2];
        let mut run_mode = 0;
        let mut run_remaining = 0i32;
        for x in 0..self.width {
            let context = self.context(x, quantization);
            let mut difference;
            if let Entropy::Rice(input) = entropy {
                if context == 0 && run_mode == 0 {
                    run_mode = 1;
                }
                if run_mode != 0 {
                    if run_mode == 1 && run_remaining == 0 {
                        let count = *RUN_BITS
                            .get(*run_index)
                            .ok_or(Error::Invalid("FFV1 반복 지수"))?;
                        if input.read(1)? != 0 {
                            run_remaining = 1 << count;
                            if x + run_remaining as usize <= self.width {
                                *run_index += 1;
                            }
                        } else {
                            run_remaining = input.read(count)? as i32;
                            *run_index = run_index.saturating_sub(1);
                            run_mode = 2;
                        }
                    }
                    run_remaining -= 1;
                    if run_remaining < 0 {
                        run_mode = 0;
                        run_remaining = 0;
                        difference =
                            contexts.sample(context.unsigned_abs() as usize, entropy, bits)?;
                        if difference >= 0 {
                            difference += 1;
                        }
                    } else {
                        difference = 0;
                    }
                } else {
                    difference = contexts.sample(context.unsigned_abs() as usize, entropy, bits)?;
                }
            } else {
                difference = contexts.sample(context.unsigned_abs() as usize, entropy, bits)?;
            }
            let difference = if context < 0 {
                -(difference as i64)
            } else {
                difference as i64
            };
            self.current[x + 3] =
                ((self.prediction(x, signed) as i64 + difference) & ((1i64 << bits) - 1)) as i32;
        }
        Ok(&self.current[3..self.width + 3])
    }
}
