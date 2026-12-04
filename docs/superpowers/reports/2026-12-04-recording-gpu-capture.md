# GPU 화면 녹화 경로 구현

작성일: 2026-12-04

## 변경과 적용 범위

기존 `GDI → CPU BGRA/NV12 변환 → MFT → H.264/MKV` 경로 앞에 `Desktop Duplication → D3D11 영역·커서 합성 → GPU NV12 변환 → 동일 어댑터의 하드웨어 MFT → H.264/MKV` 경로를 연결했다. GPU 경로는 압축 전 화면 전체를 CPU로 읽어 오지 않는다. 저장 코덱·파일 형식, 오디오 WAV, 품질/FPS와 인코더 제조사 선택·기억 정책은 유지한다.

- 제조사 전용 SDK나 재배포 런타임을 추가하지 않았다. 기존 고정 버전 Windows 바인딩에서 D3D11·DXGI·Windows 셰이더 컴파일러 API만 활성화했다.
- 장치·합성 텍스처·색상 변환기·표본 할당기는 녹화 세션 동안 재사용한다. NV12 표본은 3개로 시작해 최대 8개이며, MFT가 참조 중인 표본은 재사용하지 않는다. 출력 표본이 모두 사용 중이면 프레임 대기열을 늘리지 않는다.
- 단색·컬러·반전 커서를 GPU에서 합성한다. 작은 커서 데이터만 모양 변경 시 CPU에서 변환·전송한다. 커서를 숨기거나 움직이지 않는다.
- 지정 영역과 음수 모니터 좌표, 홀수 크기의 검은 패딩을 유지한다. 화면 변경이 없을 때는 마지막 GPU 화면을 사용한다.
- 실제 경과 시각에 따른 프레임 생략·오디오 시작 시각·중지 후 MKV 최종화를 기존 루프로 공유한다. Esc 입력 처리나 창 표시 코드는 변경하지 않았다.
- 일반 방향의 단일 모니터 안에 들어오는 영역이며, 모니터와 선택 인코더의 GPU가 같고 D3D11 입력을 지원할 때 우선 적용한다. 회전 모니터, 여러 모니터에 걸친 영역, 다른 어댑터 인코더, 미지원 드라이버는 기존 GDI 경로를 사용한다.
- GPU 초기 입력이 실패해도 출력 파일·압축 프레임이 아직 없다면 동일 인코더의 기존 메모리 입력으로 재시작한다. 이미 기록한 파일이나 저장 오류는 덮어쓰거나 조용히 재시작하지 않는다.
- 화면 복제 연결이 일시적으로 끊기면 기존 복제 객체를 먼저 해제한 뒤 다시 연결한다. 재연결과 초기 프레임 대기에는 상한을 두고 중지 요청을 계속 확인한다. 장치 제거·화면 구성 변경의 모든 실환경 조합을 검증한 것은 아니다.

## 구현 중 확인한 사항

일반 `MFTEnumEx` 반환 객체에는 이 PC에서도 어댑터 LUID가 없었다. 이를 장치 미지원으로 오판하거나 제조사 이름만으로 연결하지 않고, `MFTEnum2`에 실제 캡처 장치의 LUID를 전달해 같은 어댑터의 인코더를 조회하도록 했다.

커서 알파는 Microsoft Desktop Duplication 예제의 일반 알파 합성 규칙을 따랐다. 반투명 컬러 커서를 포함한 픽셀 비교로 확인했다. 조사용 로그는 제거했고, 비교 수치는 명시적으로 실행하는 검사에서만 출력한다.

## 검증

환경: NVIDIA GeForce RTX 4090, 드라이버 32.0.16.1692. AMD·Intel 실기기 결과는 아니다.

- GPU 색상 변환·자르기·홀수 패딩: CPU BT.601 기준과 최대 3 계조 이내.
- 반투명 컬러 커서의 GPU 합성과 단색·반전용 마스크 변환 확인.
- 표본 8개를 보유한 상태에서 추가 발급이 제한되고 반환 후 재사용되는지 확인.
- GPU 표본을 하드웨어 MFT에 직접 입력해 30프레임 MKV 저장 후 제품 디코더로 프레임 수·시각·해상도 확인.
- 현재 모니터에서 짧게 실제 GPU 화면 수집 확인. 창과 사용자 입력을 조작하지 않았고 화면 파일은 저장하지 않았다.
- 기존 인코더의 생략된 프레임 슬롯·종료 시각 유지 검사 통과.
- 전체 저장소의 엄격한 Clippy 검사는 기존 공개 FFI 안전성 문서 등 경고가 있어 통과로 기록하지 않는다. 새 GPU 모듈의 진단과 이번에 추가한 제어 흐름 경고는 별도로 확인했다. 무관한 파일은 수정하지 않았다.

## 짧은 처리 비용 비교

동일 합성 화면 90프레임, 60 FPS 시각, 같은 하드웨어 인코더·20 Mbps 설정으로 비교했다. GPU 입력 화면은 한 번 미리 업로드했다. 장치 초기화·실제 화면 수집·게임 부하는 제외하며 색상 변환·입력·압축·MKV 기록 및 최종화를 포함한다. CPU 시간은 검사 프로세스의 모든 스레드 사용 시간을 합산했다.

| 해상도 | 기존 경로 경과 | GPU 경로 경과 | 기존 CPU 시간 | GPU CPU 시간 |
| --- | ---: | ---: | ---: | ---: |
| 1920×1080 | 375.05 ms | 214.53 ms | 765.62 ms | 31.25 ms |
| 3840×2160 | 1002.12 ms | 577.85 ms | 1531.25 ms | 62.50 ms |

이 조건에서 처리 경과 시간은 약 42%, CPU 사용 시간은 약 96% 감소했다. 실제 게임 FPS·프레임 시간 개선율로 해석하지 않는다. 전용 GPU 메모리에는 제한된 텍스처 풀이 추가되며 드라이버 내부 메모리까지 포함한 총량을 측정한 결과는 아니다.

재현: 저장소의 고정 Rust 도구 체인에서 `cargo test --release --locked --offline --target x86_64-pc-windows-msvc media::record_encode -- --include-ignored --nocapture --test-threads=1`을 실행한다. 작업 디렉터리는 `src/EzShot.Native`이며 저장소 도구 체인 환경 변수를 사용한다.

## 공식 근거

- [Microsoft Desktop Duplication](https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api)
- [어댑터를 지정하는 MFTEnum2](https://learn.microsoft.com/en-us/windows/win32/api/mfapi/nf-mfapi-mftenum2)
- [D3D 장치 관리자 연결](https://learn.microsoft.com/en-us/windows/win32/medfound/mft-message-set-d3d-manager)
- [GPU 표본 할당기의 초기·최대 개수](https://learn.microsoft.com/en-us/windows/win32/api/mfidl/nf-mfidl-imfvideosampleallocatorex-initializesampleallocatorex)
- [Microsoft 커서 합성 예제](https://github.com/microsoft/Windows-classic-samples/blob/main/Samples/DXGIDesktopDuplication/cpp/OutputManager.cpp)

## 배포 용량과 산출물

같은 포터블 구성의 v0.2.5와 비교해 36,524,079바이트에서 36,545,583바이트로 21,504바이트 증가했다. 파일 수는 651개에서 651개로 바뀌었다. 설치 파일 압축 크기가 아닌 압축 전 포터블 폴더 합계다. 추가 GPU SDK·DLL·코덱 파일은 없다.

프론트엔드 형식 검사와 제품 최적화 빌드·포터블 구성 검사를 통과했다. Rust 호스트에는 기존 미사용 함수 경고 3개가 남아 있으며 이번 변경의 GPU 모듈에서 새 컴파일 경고는 없다.

테스트 실행 파일: `E:/DEV/EzShot/artifacts/dev/EzShot-gpu-recording/EzShot.App.exe`. 폴더 전체가 필요하다. 설치된 앱이나 공개 릴리스는 변경하지 않았다.
