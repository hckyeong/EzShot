use crate::{ALLOCATION, INVALID};

#[derive(Clone, Copy, Default)]
#[repr(C)]
pub(super) struct Complex {
    pub re: f32,
    pub im: f32,
}

pub(super) struct Fft {
    reverse: Vec<usize>,
    roots: Vec<Complex>,
    vector: bool,
    radix4: bool,
}

impl Fft {
    // 파형 정렬에 필요한 2의 거듭제곱 변환 순서와 단계별 회전 계수를 준비합니다.
    pub(super) fn new(size: usize) -> Result<Self, i32> {
        if !size.is_power_of_two() || !(2..=65536).contains(&size) {
            return Err(INVALID);
        }
        let mut reverse = Vec::new();
        reverse.try_reserve_exact(size).map_err(|_| ALLOCATION)?;
        let bits = size.trailing_zeros();
        let radix4 = bits.is_multiple_of(2);
        for i in 0..size {
            let reversed = i.reverse_bits() >> (usize::BITS - bits);
            reverse.push(if radix4 {
                ((reversed & 0x5555) << 1) | ((reversed & 0xaaaa) >> 1)
            } else {
                reversed
            });
        }
        let mut roots = Vec::new();
        roots.try_reserve_exact(size - 1).map_err(|_| ALLOCATION)?;
        for level in 1..=bits {
            let length = 1usize << level;
            if radix4 {
                if !level.is_multiple_of(2) {
                    continue;
                }
                for factor in 1..=3 {
                    for j in 0..length / 4 {
                        let angle = -std::f64::consts::TAU * (j * factor) as f64 / length as f64;
                        roots.push(Complex {
                            re: angle.cos() as f32,
                            im: angle.sin() as f32,
                        });
                    }
                }
                continue;
            }
            for j in 0..length / 2 {
                let angle = -std::f64::consts::TAU * j as f64 / length as f64;
                roots.push(Complex {
                    re: angle.cos() as f32,
                    im: angle.sin() as f32,
                });
            }
        }
        Ok(Self {
            reverse,
            roots,
            vector: std::is_x86_feature_detected!("avx2"),
            radix4,
        })
    }

    // 호출자 배열에서 정방향 또는 정규화한 역방향 복소 FFT를 수행합니다.
    pub(super) fn transform(&self, values: &mut [Complex], inverse: bool) {
        debug_assert_eq!(values.len(), self.reverse.len());
        for (i, &reverse) in self.reverse.iter().enumerate() {
            if i < reverse {
                values.swap(i, reverse);
            }
        }
        if self.radix4 {
            self.transform_radix4(values, inverse);
            return;
        }
        let mut length = 2;
        while length <= values.len() {
            let half = length / 2;
            let roots = &self.roots[half - 1..length - 1];
            for chunk in values.chunks_exact_mut(length) {
                let (left, right) = chunk.split_at_mut(half);
                if self.vector && half >= 4 {
                    // 기능 확인과 4개 복소수 배수 길이를 만족하는 구간만 벡터화합니다.
                    unsafe {
                        butterflies(left, right, roots, inverse);
                    }
                    continue;
                }
                for ((a, b), w) in left.iter_mut().zip(right).zip(roots) {
                    let im = if inverse { -w.im } else { w.im };
                    let re = b.re * w.re - b.im * im;
                    let imaginary = b.re * im + b.im * w.re;
                    *b = Complex {
                        re: a.re - re,
                        im: a.im - imaginary,
                    };
                    a.re += re;
                    a.im += imaginary;
                }
            }
            length *= 2;
        }
        if inverse {
            let scale = 1.0 / values.len() as f32;
            for v in values {
                v.re *= scale;
                v.im *= scale;
            }
        }
    }

    // 네 묶음을 한 단계에서 결합해 두 단계 FFT보다 회전 곱과 배열 왕복을 줄입니다.
    fn transform_radix4(&self, values: &mut [Complex], inverse: bool) {
        let mut length = 4;
        let mut root = 0;
        while length <= values.len() {
            let quarter = length / 4;
            let weights = &self.roots[root..root + quarter * 3];
            for chunk in values.chunks_exact_mut(length) {
                if self.vector && quarter >= 4 {
                    unsafe {
                        butterflies4(chunk, weights, inverse);
                    }
                    continue;
                }
                for i in 0..quarter {
                    let a = chunk[i];
                    let b = product(chunk[i + quarter], weights[i], inverse);
                    let c = product(chunk[i + quarter * 2], weights[i + quarter], inverse);
                    let d = product(chunk[i + quarter * 3], weights[i + quarter * 2], inverse);
                    let u = Complex {
                        re: a.re + c.re,
                        im: a.im + c.im,
                    };
                    let v = Complex {
                        re: a.re - c.re,
                        im: a.im - c.im,
                    };
                    let w = Complex {
                        re: b.re + d.re,
                        im: b.im + d.im,
                    };
                    let z = Complex {
                        re: b.re - d.re,
                        im: b.im - d.im,
                    };
                    let sign = if inverse { -1.0 } else { 1.0 };
                    chunk[i] = Complex {
                        re: u.re + w.re,
                        im: u.im + w.im,
                    };
                    chunk[i + quarter * 2] = Complex {
                        re: u.re - w.re,
                        im: u.im - w.im,
                    };
                    chunk[i + quarter] = Complex {
                        re: v.re + sign * z.im,
                        im: v.im - sign * z.re,
                    };
                    chunk[i + quarter * 3] = Complex {
                        re: v.re - sign * z.im,
                        im: v.im + sign * z.re,
                    };
                }
            }
            root += quarter * 3;
            length *= 4;
        }
        if inverse {
            let scale = 1.0 / values.len() as f32;
            for x in values {
                x.re *= scale;
                x.im *= scale;
            }
        }
    }
}

// 역변환 방향을 포함해 한 복소수 회전 곱을 계산합니다.
fn product(value: Complex, weight: Complex, inverse: bool) -> Complex {
    let im = if inverse { -weight.im } else { weight.im };
    Complex {
        re: value.re * weight.re - value.im * im,
        im: value.re * im + value.im * weight.re,
    }
}

// 네 묶음 각각의 복소수 네 개를 병렬 처리하는 radix-4 결합입니다.
#[target_feature(enable = "avx2")]
unsafe fn butterflies4(values: &mut [Complex], roots: &[Complex], inverse: bool) {
    use std::arch::x86_64::*;
    let quarter = values.len() / 4;
    debug_assert!(quarter.is_multiple_of(4) && roots.len() == quarter * 3);
    unsafe {
        let sign = _mm256_set1_ps(if inverse { -0.0 } else { 0.0 });
        let rotation = _mm256_xor_ps(
            _mm256_setr_ps(0.0, -0.0, 0.0, -0.0, 0.0, -0.0, 0.0, -0.0),
            sign,
        );
        for i in (0..quarter).step_by(4) {
            let a = _mm256_loadu_ps(values.as_ptr().add(i).cast());
            let b = vector_product(
                _mm256_loadu_ps(values.as_ptr().add(i + quarter).cast()),
                _mm256_loadu_ps(roots.as_ptr().add(i).cast()),
                sign,
            );
            let c = vector_product(
                _mm256_loadu_ps(values.as_ptr().add(i + quarter * 2).cast()),
                _mm256_loadu_ps(roots.as_ptr().add(i + quarter).cast()),
                sign,
            );
            let d = vector_product(
                _mm256_loadu_ps(values.as_ptr().add(i + quarter * 3).cast()),
                _mm256_loadu_ps(roots.as_ptr().add(i + quarter * 2).cast()),
                sign,
            );
            let u = _mm256_add_ps(a, c);
            let v = _mm256_sub_ps(a, c);
            let w = _mm256_add_ps(b, d);
            let z = _mm256_xor_ps(_mm256_permute_ps::<0xb1>(_mm256_sub_ps(b, d)), rotation);
            _mm256_storeu_ps(values.as_mut_ptr().add(i).cast(), _mm256_add_ps(u, w));
            _mm256_storeu_ps(
                values.as_mut_ptr().add(i + quarter * 2).cast(),
                _mm256_sub_ps(u, w),
            );
            _mm256_storeu_ps(
                values.as_mut_ptr().add(i + quarter).cast(),
                _mm256_add_ps(v, z),
            );
            _mm256_storeu_ps(
                values.as_mut_ptr().add(i + quarter * 3).cast(),
                _mm256_sub_ps(v, z),
            );
        }
    }
}

// 네 복소수 회전에서 실수부와 허수부를 재배열해 별도 곱셈·합산을 수행합니다.
#[target_feature(enable = "avx2")]
unsafe fn vector_product(
    values: std::arch::x86_64::__m256,
    weights: std::arch::x86_64::__m256,
    sign: std::arch::x86_64::__m256,
) -> std::arch::x86_64::__m256 {
    use std::arch::x86_64::*;
    let real = _mm256_mul_ps(values, _mm256_moveldup_ps(weights));
    let imaginary = _mm256_mul_ps(
        _mm256_permute_ps::<0xb1>(values),
        _mm256_xor_ps(_mm256_movehdup_ps(weights), sign),
    );
    _mm256_addsub_ps(real, imaginary)
}

// 네 복소수의 회전·덧셈·뺄셈을 함께 계산하고 기존 스칼라 연산 순서를 유지합니다.
#[target_feature(enable = "avx2")]
unsafe fn butterflies(
    left: &mut [Complex],
    right: &mut [Complex],
    roots: &[Complex],
    inverse: bool,
) {
    use std::arch::x86_64::*;
    debug_assert!(
        left.len().is_multiple_of(4) && left.len() == right.len() && roots.len() == left.len()
    );
    unsafe {
        let sign = _mm256_set1_ps(if inverse { -0.0 } else { 0.0 });
        for i in (0..left.len()).step_by(4) {
            let a = _mm256_loadu_ps(left.as_ptr().add(i).cast());
            let b = _mm256_loadu_ps(right.as_ptr().add(i).cast());
            let w = _mm256_loadu_ps(roots.as_ptr().add(i).cast());
            let real = _mm256_mul_ps(b, _mm256_moveldup_ps(w));
            let imaginary = _mm256_mul_ps(
                _mm256_permute_ps::<0xb1>(b),
                _mm256_xor_ps(_mm256_movehdup_ps(w), sign),
            );
            let product = _mm256_addsub_ps(real, imaginary);
            _mm256_storeu_ps(right.as_mut_ptr().add(i).cast(), _mm256_sub_ps(a, product));
            _mm256_storeu_ps(left.as_mut_ptr().add(i).cast(), _mm256_add_ps(a, product));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    // 실제 CPU가 지원하면 벡터 경로를 일반 경로와 같은 난수·역변환 조건에서 비교합니다.
    #[test]
    fn scalar_vector_agree() {
        if !std::is_x86_feature_detected!("avx2") {
            return;
        }
        let vector = Fft::new(4096).unwrap();
        let mut scalar = Fft::new(4096).unwrap();
        scalar.vector = false;
        let values: Vec<_> = (0..4096)
            .map(|n| Complex {
                re: (n as f32 * 0.173).sin(),
                im: (n as f32 * 0.107).cos(),
            })
            .collect();
        for inverse in [false, true] {
            let mut a = values.clone();
            let mut b = values.clone();
            vector.transform(&mut a, inverse);
            scalar.transform(&mut b, inverse);
            for (x, y) in a.iter().zip(b) {
                assert_eq!(x.re, y.re);
                assert_eq!(x.im, y.im);
            }
        }
    }
    // 알려진 충격 응답·정현파 주파수와 역변환을 직접 비교합니다.
    #[test]
    fn known_spectrum() {
        for n in [32, 1024, 4096] {
            let fft = Fft::new(n).unwrap();
            let mut values = vec![Complex::default(); n];
            values[0].re = 1.0;
            fft.transform(&mut values, false);
            assert!(values.iter().all(|x| x.re == 1.0 && x.im == 0.0));
            for (i, v) in values.iter_mut().enumerate() {
                *v = Complex {
                    re: (std::f64::consts::TAU * 7.0 * i as f64 / n as f64).cos() as f32,
                    im: 0.0,
                };
            }
            let source = values.clone();
            fft.transform(&mut values, false);
            assert!((values[7].re - n as f32 / 2.0).abs() < 0.001);
            assert!((values[n - 7].re - n as f32 / 2.0).abs() < 0.001);
            fft.transform(&mut values, true);
            for (a, b) in source.iter().zip(values) {
                assert!((a.re - b.re).abs() < 0.000001 && b.im.abs() < 0.000001);
            }
        }
    }
}
