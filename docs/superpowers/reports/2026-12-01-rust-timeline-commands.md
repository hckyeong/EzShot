# Rust 시간 계산·활성 조회·컷과 배속 명령 연결

작성일: 2026-12-01. 전체 백엔드 이전은 진행 중이다.

## 변경 범위

- 원본·출력 시각, 개별·전체 배속, 전체 길이와 원본 위상을 `NativeTimelineTime`으로 옮겼다. 두 단계 반올림, 중간 합의 범위, 최소 배속과 예외 종류를 유지한다.
- 렌더용 연속 컷 정규화를 `NativeTimelineNormalizer`로 옮겼다. 트랙 순서, 겹친 트랙의 원래 순서, 배치의 실제 픽셀 속성, 원본 위상과 병합 후 끝 시각을 검사한다. 편집 프로젝트의 컷을 합치는 명령은 아니다.
- 현재 시각의 활성 영상·효과 조회를 `NativeTimelineQuery`의 한 번 계산으로 처리한다. 트랙별 색인을 만들고 레이어 순서, 효과 표시 여부, 프레임 경계, 기존의 첫 일치 및 지연 오류 규칙을 유지한다. 결과는 원본 객체 인덱스이므로 기존 선택과 화면 객체 참조를 보존한다.
- 단일·복수 배속, 복수 목표 길이, 같은 트랙의 후속 이동을 `NativeTimelineEdit`로 옮겼다. 최초 트랙 등장 순서와 시작·GUID 정렬 순서로 길이 차이를 누적하여 공백을 유지한다.
- 단일·복수 영상 컷, 트림, 접점 보존·편집 위치 정렬, 최소 한 프레임 판정도 Rust에서 계산한다. 분할로 생기는 한 틱 길이 차이는 기존과 같은 후속 조각에 적용한다.

명령 결과는 원본 배열을 수정하지 않고 별도 배열에서 완성한다. C#은 기존 공개 모델에 결과를 연결하고 새 오른쪽 조각의 식별자를 발급한 뒤 기존 검증·커밋·실행 취소 경로에 전달한다. 실패한 명령으로 편집 상태나 이력이 바뀌지 않는다. 조회·정규화의 임시 네이티브 결과는 SafeHandle로 즉시 해제한다. 픽셀이나 원본 파일은 이 경계에서 복사하지 않는다.

## 수치 호환성

배속 실수에서 .NET decimal로 변환하는 규칙과 96비트 소수 연산은 Rust에서 Windows OleAut32 API를 사용한다. 직접 구현했다고 주장하지 않으며, 사용자가 허용한 Windows API 범위에 해당한다. 별도 소수 연산 라이브러리나 런타임을 배포하지 않는다. 프레임률의 정수 비율 시간 변환은 앞서 구현한 Rust 계산을 재사용한다.

사전 비교 15,000조건에서 소수 값과 숫자·자릿수·부호 비트 차이는 0개였다. 원본은 `artifacts/migration/timeline-time-probe/summary.json`이다. 실제 시간 API 검사는 값뿐 아니라 오류 종류와 내부 원인 예외도 비교한다. 목표 길이의 초 단위 환산은 현재 .NET TimeSpan의 나눗셈 순서를 유지한다.

기존 계산과 편집 명령은 검사 프로젝트의 `ReferenceTimelineLayout`, `ReferencePreviewCanonicalizer`, `ReferenceTimelineEditor`에 보존했다. 제품에서 이전 C# 알고리듬으로 되돌아가는 경로는 추가하지 않았다.

## 검증 결과

| 범위 | 결과 | 원시 결과 |
| --- | --- | --- |
| 시간·배속·원본 위상 및 직접 영향 | 64개 통과 | `artifacts/migration/timeline-time/rust-timeline-time.trx` |
| 정규화·렌더 계획·캐시·요청 조정 영향 | 64개 통과 | `artifacts/migration/timeline-time/rust-timeline-normalizer.trx` |
| 활성 조회·배속·위치의 중간 연결 | 58개 통과 | `artifacts/migration/timeline-time/rust-timeline-edit.trx` |
| 컷·트림까지 연결한 최종 직접 영향 검사 | 116개 통과 | `artifacts/migration/timeline-time/rust-timeline-commands.trx` |

검사 집합은 서로 겹치므로 전체 고유 검사 수로 합산하지 않는다. 최종 집합은 실패·건너뜀 0개, 약 43초다. 다음 내용을 포함한다.

- 여러 레이어와 중복 순서, 숨김 효과, 분수 FPS, 시작·끝의 한 틱 차이 및 비정상 항목의 단락 평가 비교.
- 비연속·역순 선택, 목표 길이, 단일 배속, 과도한 배속과 실패 후 이력 보존 비교.
- 9개 FPS·전체 배속 조합에서 각각 1,000회 분할·이동·트림, 누적 원본 길이, 전체 실행 취소·다시 실행 확인.
- 기존 편집기와 독립 비교한 복수 컷·트림 및 직접 영향을 받는 미리보기 렌더 계획·정렬 스냅 검사.

Rust 형식 검사·Clippy, 수정 파일 UTF-8 및 차이 형식 검사를 통과했다. 최종 앱 Release x64 빌드는 경고 0개·오류 0개, 15.44초다. 실제 사용자 창이나 설치된 앱은 변경하지 않았으며 새 설치파일은 생성하지 않았다. 전체 성능 비교는 이번에 반복하지 않았고, 호출 횟수 감소를 앱 전체 속도 향상률로 표현하지 않는다.

## 남은 작업

타임라인 프로젝트 검증·편집 상태 소유권·실행 취소·레이어 및 선택 명령의 나머지 부분, 효과 편집과 이미지 편집 전체, 저장·설정, 미디어 호환성 보완이 남아 있다. 효과 분할의 목록 변환과 단일 목표 길이의 배속 역산도 현재 C#에 남는다. 기존 처리 의존성의 최종 제거, 경량 배포·설치파일과 대표 기능·성능·용량 비교 역시 미완료다. 이번 변경은 이 전체 범위를 축소하지 않는다.

## 근거

- [Windows 소수 변환](https://learn.microsoft.com/en-us/windows/win32/api/oleauto/nf-oleauto-vardecfromr8), [소수 반올림](https://learn.microsoft.com/en-us/windows/win32/api/oleauto/nf-oleauto-vardecround).
- [GUID 구성 요소 비교 순서](https://learn.microsoft.com/en-us/dotnet/api/system.guid.compareto?view=net-10.0).
- [.NET TimeSpan 구현](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/TimeSpan.cs).
