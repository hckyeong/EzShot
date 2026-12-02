use super::wave::{Wave, validate_format};
use crate::{Cancel, INVALID, check_cancel};
use std::path::Path;
use std::time::{Duration, SystemTime, UNIX_EPOCH};
use windows::Win32::Media::Audio::*;
use windows::Win32::System::Com::*;

struct Apartment;
impl Apartment {
    // 기존 녹음기와 같은 STA 작업 스레드에서 COM을 초기화합니다.
    fn start() -> Result<Self, i32> {
        unsafe {
            CoInitializeEx(None, COINIT_APARTMENTTHREADED)
                .ok()
                .map_err(code)?;
        }
        Ok(Self)
    }
}
impl Drop for Apartment {
    // 모든 오디오 인터페이스가 먼저 해제된 뒤 스레드의 COM 참조를 반환합니다.
    fn drop(&mut self) {
        unsafe {
            CoUninitialize();
        }
    }
}
struct Format(*mut WAVEFORMATEX);
impl Drop for Format {
    // GetMixFormat이 할당한 운영체제 메모리를 같은 녹음 수명에서 반환합니다.
    fn drop(&mut self) {
        unsafe {
            CoTaskMemFree(Some(self.0.cast()));
        }
    }
}
struct Stream {
    client: IAudioClient,
    running: bool,
}
impl Stream {
    // 장치 정지를 한 번만 요청하며 실패도 호출자에게 전달합니다.
    fn stop(&mut self) -> Result<(), i32> {
        if self.running {
            self.running = false;
            unsafe {
                self.client.Stop().map_err(code)?;
            }
        }
        Ok(())
    }
}
impl Drop for Stream {
    // 준비 콜백 오류와 예외 종료에서도 시작한 장치를 중지합니다.
    fn drop(&mut self) {
        let _ = self.stop();
    }
}

// Windows 오디오 오류의 원래 HRESULT를 보존합니다.
fn code(error: windows::core::Error) -> i32 {
    error.code().0
}

struct Packet<'a> {
    capture: &'a IAudioCaptureClient,
    frames: u32,
}
impl Packet<'_> {
    // 정상 쓰기와 오류 모두에서 빌린 패킷을 한 번만 반환합니다.
    fn release(&mut self) -> Result<(), i32> {
        let frames = std::mem::take(&mut self.frames);
        if frames != 0 {
            unsafe {
                self.capture.ReleaseBuffer(frames).map_err(code)?;
            }
        }
        Ok(())
    }
}
impl Drop for Packet<'_> {
    // 예상하지 못한 패닉도 장치 버퍼를 빌린 채로 남기지 않습니다.
    fn drop(&mut self) {
        let _ = self.release();
    }
}

// 시작 직후의 UTC를 100ns 단위 Unix 시각으로 전달해 기존 영상·오디오 오프셋을 보존합니다.
fn utc_ticks() -> Result<i64, i32> {
    i64::try_from(
        SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_err(|_| INVALID)?
            .as_nanos()
            / 100,
    )
    .map_err(|_| INVALID)
}

// 기본 출력 장치의 공유 루프백 패킷을 원래 혼합 형식 그대로 WAV에 기록합니다.
pub(super) fn record(
    path: &Path,
    started: extern "C" fn(i64, usize) -> i32,
    stop: Cancel,
    context: usize,
) -> Result<u64, i32> {
    let _apartment = Apartment::start()?;
    let enumerator: IMMDeviceEnumerator =
        unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL).map_err(code)? };
    let endpoint = unsafe {
        enumerator
            .GetDefaultAudioEndpoint(eRender, eConsole)
            .map_err(code)?
    };
    let mut stream = Stream {
        client: unsafe { endpoint.Activate(CLSCTX_ALL, None).map_err(code)? },
        running: false,
    };
    let format = Format(unsafe { stream.client.GetMixFormat().map_err(code)? });
    if format.0.is_null() {
        return Err(INVALID);
    }
    let length = 18 + unsafe { (*format.0).cbSize } as usize;
    let bytes = unsafe { std::slice::from_raw_parts(format.0.cast::<u8>(), length) };
    let align = validate_format(bytes)? as usize;
    check_cancel(stop, context)?;
    let mut writer = Wave::create(path, bytes)?;
    unsafe {
        stream
            .client
            .Initialize(
                AUDCLNT_SHAREMODE_SHARED,
                AUDCLNT_STREAMFLAGS_LOOPBACK,
                10_000_000,
                0,
                format.0,
                None,
            )
            .map_err(code)?;
    }
    let capture: IAudioCaptureClient = unsafe { stream.client.GetService().map_err(code)? };
    check_cancel(stop, context)?;
    unsafe {
        stream.client.Start().map_err(code)?;
    }
    stream.running = true;
    let result = (|| {
        let status = started(utc_ticks()?, context);
        if status != 0 {
            return Err(status);
        }
        while !stop.is_some_and(|callback| callback(context) != 0) {
            if unsafe { capture.GetNextPacketSize().map_err(code)? } == 0 {
                std::thread::sleep(Duration::from_millis(10));
            } else {
                packet(&capture, &mut writer, align)?;
            }
        }
        Ok(())
    })();
    let stopped = stream.stop();
    let finalized = writer.finish();
    result?;
    stopped?;
    finalized
}

// 한 패킷의 쓰기 성공 여부와 관계없이 같은 스레드에서 장치 버퍼를 반환합니다.
fn packet(capture: &IAudioCaptureClient, writer: &mut Wave, align: usize) -> Result<(), i32> {
    let mut data = std::ptr::null_mut();
    let mut frames = 0;
    let mut flags = 0;
    unsafe {
        capture
            .GetBuffer(&mut data, &mut frames, &mut flags, None, None)
            .map_err(code)?;
    }
    // 비어 있는 성공 응답은 버퍼를 빌리지 않으므로 반환 호출도 생략합니다.
    if frames == 0 {
        return Ok(());
    }
    let mut packet = Packet { capture, frames };
    let result = (|| {
        let length = (frames as usize)
            .checked_mul(align)
            .filter(|&x| x <= 64 * 1024 * 1024)
            .ok_or(INVALID)?;
        if flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0 {
            writer.silence(length)
        } else if data.is_null() {
            Err(INVALID)
        } else {
            writer.write(unsafe { std::slice::from_raw_parts(data, length) })
        }
    })();
    let released = packet.release();
    result.and(released)
}
