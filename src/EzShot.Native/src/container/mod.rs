pub mod avc;
mod binary;
pub mod matroska;
pub mod mp3;
pub mod mp4;
pub mod opus;

use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};

#[derive(Debug)]
pub enum Error {
    Io(std::io::Error),
    Invalid(&'static str),
    Unsupported(&'static str),
    Limit,
    Cancelled,
    ExternalReference,
}
pub type Result<T> = std::result::Result<T, Error>;
impl From<std::io::Error> for Error {
    // 원본 파일의 입출력 오류 정보를 손실 없이 보존합니다.
    fn from(value: std::io::Error) -> Self {
        Self::Io(value)
    }
}
impl fmt::Display for Error {
    // 잘못된 파일과 미지원 형식·자원 상한·취소를 구분해 표시합니다.
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Io(error) => write!(f, "파일 읽기 실패: {error}"),
            Self::Invalid(reason) => write!(f, "잘못된 미디어 구조: {reason}"),
            Self::Unsupported(reason) => write!(f, "아직 지원하지 않는 미디어 구조: {reason}"),
            Self::Limit => f.write_str("미디어 메타데이터 또는 패킷의 자원 상한을 초과했습니다."),
            Self::ExternalReference => {
                f.write_str("미디어 내부의 외부 파일·주소 참조는 허용하지 않습니다.")
            }
            Self::Cancelled => f.write_str("미디어 읽기를 취소했습니다."),
        }
    }
}
impl std::error::Error for Error {}

// 파일·표 경계에서 취소 상태를 확인합니다.
fn check_cancel(cancel: &AtomicBool) -> Result<()> {
    if cancel.load(Ordering::Relaxed) {
        Err(Error::Cancelled)
    } else {
        Ok(())
    }
}
