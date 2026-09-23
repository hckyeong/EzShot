# ShareX.ImageEditor 고정 원본

- 원본 저장소: https://github.com/ShareX/ShareX.ImageEditor
- 고정 커밋: `651b1d8de4bc1f874790870560314670cd038684`
- 확보 날짜: 2026-09-10
- 원본 ZIP: https://codeload.github.com/ShareX/ShareX.ImageEditor/zip/651b1d8de4bc1f874790870560314670cd038684
- 원본 ZIP SHA-256: `CA104FA839F6E0793A2771AE883B8DF068A796AFB2F079999B869D42ABBF23FF`
- 라이선스 원문: `LICENSE`; 개별 소스의 저작권·라이선스 머리말도 보존한다.

이 디렉터리의 원본 파일은 수정하지 않는다. `EZSHOT-UPSTREAM.md`, `EZSHOT-SOURCE-SHA256.json`, `EZSHOT-PORT-MAP.json`은 EzShot이 추가한 추적 문서이다. 원본 해시 목록은 압축을 풀어 보관한 558개 파일 전체를 검증하고, 이식 대응표는 변경본 4개의 원본·변경본 경로 및 SHA-256을 기록한다.

`src/EzShot.ImageEditing.ShareX/EzShot.ImageEditing.ShareX.csproj`는 원본 `Core`를 직접 링크하여 컴파일한다. 원본과 동일한 .NET 10 및 SkiaSharp 3.119.4를 사용한다. 주석 모델, 포인터 상태, 이력, 이미지 조작, 효과, 영속화 소스는 그대로 재사용한다. 효과 아이콘 문자열과 진단 서비스의 직접 의존 파일도 링크한다.

다음 파일만 원본 링크에서 제외하고 `src/EzShot.ImageEditing.ShareX/Upstream` 아래에 변경본을 둔다.

| 원본 경로 | 변경 내용과 근거 |
| --- | --- |
| `Core/Editor/EditorCore.cs` | `partial` 선언 및 호스트 입력 트랜잭션 중 중복 생성 이력 방지. 원본의 포인터 이동·크기 변경 종료는 이력을 남기지 않고 취소 API도 없으므로 `EditorCore.Host.cs`에 입력 전 스냅샷·취소·단일 이력 확정·선택 속성 변경과 핸들 조회를 추가했다. 원본 생성 분기에서 빠진 `EmojiAnnotation`도 호스트의 스티커 비트맵 준비와 함께 동일한 입력·이력 경로로 생성한다. |
| `Core/History/EditorHistory.cs`, `Core/History/EditorMemento.cs` | 원본은 이력에서 꺼낸 캔버스 스냅샷과 스냅샷 내부의 이미지 주석을 즉시 해제하지 않는다. `EditorCore.RestoreState`에서 주석·캔버스를 독립 복제하고 원래 스냅샷과 그 비관리 자원을 복원 직후 해제한다. 활성 주석 삭제·초기화·합성·세션 종료 시의 비트맵도 해제한다. 반복 실행 취소·다시 실행 및 네이티브 핸들 해제 검사로 검증한다. |
| `Core/ImageEffects/Adjustments/GammaImageEffect.cs` | SkiaSharp 3.119.4의 `CreateTable`에 알파 테이블 `null`을 전달하면 실제 실행 중 예외가 발생한다. 알파 0~255 항등 테이블로 교체하여 기존 투명도를 유지한다. 전체 효과 실행 검사로 확인한 호환 수정이다. |

변경본 및 호스트·렌더러는 EzShot의 대응 소스에 포함해야 한다. 원본 해시 목록은 이 변경본을 원본으로 오인하지 않도록 고정 원본만 추적한다.

Avalonia 도구막대 인터페이스인 `Core/Abstractions`와 별도의 ONNX·DXGI 모델 실행 서비스인 `Core/BackgroundRemoval`은 이 프로젝트의 컴파일 대상에서 제외한다. 순수 Skia 배경 제거 효과인 `Core/ImageEffects/Filters/RemoveBackgroundImageEffect.cs`는 포함한다. Avalonia 애플리케이션·창·메시지 루프를 시작하지 않는다.

원본 `EditorCore.Render`와 `GetSnapshot`은 주석을 합성하지 않는다. 완성 이미지의 미리보기·저장·복사는 EzShot의 별도 공통 합성기를 통과해야 한다. 원본 주석의 `Render` 구현도 원본 UI 합성과 동일한지 종류별로 검증해야 한다.

선택 판정 후속 변경(2026-09-10): 이식 EditorCore와 호스트 확장에서 화면 배율별 선택 허용 거리, 겹친 손잡이의 최근접 판정, 원본 포인터의 선택 판정과 이미지 경계 내 조작 좌표 분리를 추가했다. 고정 원본은 변경하지 않았으며 EZSHOT-PORT-MAP.json의 변경본 해시를 갱신했다.
