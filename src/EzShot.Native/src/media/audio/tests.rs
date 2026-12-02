use super::*;
use std::sync::atomic::AtomicUsize;

// 결과를 받는 순간 취소해도 다음 요청이 마지막 확정 위치부터 다시 시작합니다.
#[test]
fn cancelled_delivery_resumes_committed_position() {
    let name = format!(
        "ezshot-audio-{}-{}.flac",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos()
    );
    let path = std::env::temp_dir().join(name);
    let mut data = b"fLaC\x80\0\0\x22".to_vec();
    data.extend_from_slice(&[
        1, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 244, 0, 48, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0,
    ]);
    data.extend_from_slice(&[255, 248, 116, 0, 0, 0, 255, 214, 0, 48, 222, 89]);
    std::fs::write(&path, data).unwrap();
    let mut text: Vec<u16> = path.to_str().unwrap().encode_utf16().collect();
    text.push(0);
    let reader = AudioReader::open(text, None, 0).unwrap();
    let calls = AtomicUsize::new(0);
    let mut output = vec![0.0; 64];
    assert_eq!(
        reader
            .read(
                None,
                &mut output,
                Some(cancel_on_delivery),
                &calls as *const _ as usize
            )
            .unwrap_err(),
        CANCELLED
    );
    assert!(calls.load(Ordering::Relaxed) >= 3);
    let next = reader.read(None, &mut output, None, 0).unwrap();
    assert_eq!(next.start_frame, 0);
    assert_eq!(next.frames, 64);
    assert_eq!(output, vec![0.375; 64]);
    drop(reader);
    std::fs::remove_file(path).unwrap();
}

// 사전 검사·대기 시작을 통과한 뒤 완료 확인 시점부터 취소를 반환합니다.
extern "C" fn cancel_on_delivery(context: usize) -> i32 {
    let calls = unsafe { &*(context as *const AtomicUsize) };
    i32::from(calls.fetch_add(1, Ordering::Relaxed) >= 2)
}
