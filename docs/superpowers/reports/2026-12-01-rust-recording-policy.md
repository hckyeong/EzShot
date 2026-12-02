# 녹화 품질·저장 계산 Rust 이전

작성일: 2026-12-01. 전체 이전은 진행 중이며 이미지 편집 오픈소스는 유지한다.

## 변경 범위

녹화·저장 화면이 호출하는 계산 정책 7개를 Rust `recording_policy`와 `NativeRecordingPolicy`에 연결했다. 기존 C# 공개 메서드·열거형·DTO는 유지하고, 계산을 시험 프로젝트의 `Reference/RecordingPolicy`에 비교 기준으로 보존했다. 제품은 이 비교 기준을 호출하지 않는다.

- `RealtimeRecordingProfilePolicy`: 표준·게임·용량 절약·고화질 비트레이트, 최대값, 품질, 제어 방식, 키 프레임 간격.
- `RecordingEncoderSelectionPolicy`: NVIDIA → AMD → Intel → Media Foundation 순서, 성공 후보 우선, 제외 후보와 사용 가능 집합 처리.
- `RealtimeRecordingBitratePolicy`: 기존 권장 녹화 비트레이트.
- `RecordingSaveQualityFactory`: MP4 짝수 해상도, GIF 해상도·팔레트, 저장 배율, FPS 제한, 비트레이트 권장·제한.
- `RecordingSizeEstimator`: MP4 소수 연산과 GIF 팔레트·화질별 용량 범위.
- `RecordingPlaybackSpeedPolicy`: 유효한 배속 검사와 최소 100ms·출력 한 프레임·시간 범위 검사. 표시 문자열의 문화권 변환은 기존 C# 어댑터에 유지한다.
- `RecordingTrimRange`: 구간 제한·최소 길이·시간 오버플로 검사. 공개 값 형식과 분해 연산은 유지한다.

인코더 지원 여부를 새로 가정하거나 제조사 선택 정책을 바꾸지 않았다. 이 단계는 이미 Rust로 연결된 실제 녹화 실행부에 전달할 옵션 계산을 이전한 것이다. Windows 장치·설치된 앱·실제 녹화는 사용하지 않았다.

## 호환성 확인

녹화의 중간값 올림과 저장 권장의 짝수 쪽 반올림을 구분했다. MP4 예상 크기는 기존 `decimal` 순서와 정수 버림을 유지한다. 입력 오류가 여러 개일 때 먼저 발생하는 예외의 종류·인수 이름·메시지도 이전 기준과 비교한다.

- 기존 녹화 검사와 새 비교 검사 **214개 통과**, 실패·건너뜀 0개.
- 추가한 비교 검사 6개에는 프로필 2,500개, 저장 품질 3,000개, 예상 용량 5,000개 난수 입력과 후보의 전체 조합, 시간·정수 경계, 잘못된 인수 순서가 포함된다. 시간 오버플로 메시지까지 비교한 최종 재실행도 6개 모두 통과했다.
- 녹화·저장 서비스 연결 검사 **202개 통과**, 실패·건너뜀 0개.
- Rust 호출 경계 검사 1개 통과. 널·정렬되지 않은 출력 주소를 거부하고, 실패한 입력은 기존 출력 메모리를 변경하지 않는다.
- Rust Clippy 경고 0개. 앱 Release x64 빌드 경고·오류 0개.

검사 결과는 `artifacts/migration/recording-policy/rust-recording-policy.trx`, `rust-recording-policy-parity.trx`, `rust-recording-integration.trx`에 있다. 비교 시험 실행 시간은 사용자 작업의 성능 개선 수치로 해석하지 않는다.

## 유지 범위와 남은 작업

사용자 결정에 따라 ShareX·Skia·HarfBuzz 및 영상 효과에서 공유하는 그래픽 엔진을 유지한다. 이미지 편집 엔진·XAML·단축키·버튼 배치를 수정하지 않았다. ONNX·DirectML·배포 PDB 제외 규칙은 그대로다.

전체 이전 완료는 아니다. 영상 보관소 등록·삭제·복구 트랜잭션과 파일 관리, 남은 입력·작업 조립 정책, 미디어 호환성과 처리량 개선, 대표 기능·성능 전체 비교 및 최종 설치본 검증이 남아 있다. 이 단계에서 설치된 앱이나 기존 포터블·설치 파일을 교체하지 않았다.

## 기준 자료

[Rust 실수 반올림 문서](https://doc.rust-lang.org/stable/std/primitive.f64.html#method.round_ties_even)를 기준으로 중간값 처리 방식을 구분했다. 실수의 정수 변환은 실제 제품의 .NET 10 런타임과 비교하며, [Microsoft의 포화 변환 변경 설명](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/9.0/fp-to-integer)에 따라 이전 런타임의 범위 초과 결과를 제품 기준으로 혼용하지 않는다.
