# 이미지 편집기 드래그·변형 충돌 수정 결과

작성일: 2026-09-10  
상태: 제품 수정·회귀 검사·숨김 WinUI 검사·앱 게시·임시 진단 정리 완료  
계획: [충돌 수정 계획](../plans/2026-09-10-editor-drag-transform-crash-fix.md)  
원인: [수정 전 충돌 분석](2026-09-10-editor-drag-transform-crash-analysis.md)

## 1. 수정 내용

확인된 두 원인을 EzShot의 합성·연결 계층에서 수정했다. ShareX 고정 원본과 패키지 버전은 변경하지 않았다.

| 기능 | 수정 후 동작 |
| --- | --- |
| 영역 강조·흐림·모자이크·확대 | 원본 효과가 비트맵을 만들 수 있는 1픽셀 이상의 영역에서 계산한다. 작은 드래그 중에도 원본과 다른 주석은 계속 표시하며, 유효한 크기로 확장하면 효과가 나타난다. |
| 미세 효과 입력 완료 | 새 효과를 너무 작게 만든 채 놓으면 기존 취소 경로로 복원한다. 보이지 않는 주석이나 불필요한 실행 취소 항목을 남기지 않는다. 기존 주석 이동·크기 조절과 다른 도구의 완료 기준은 유지한다. |
| 자르기·중간 구간 제거 | 임시 선택 주석은 이미지 합성에서 제외하고 화면 오버레이로 표시한다. 드래그 중과 놓은 뒤에 동일한 선택 영역을 보여 주며, 안내 표시가 PNG에 들어가지 않는다. |
| 구간 제거 방향 변경 | 드래그 중과 놓은 뒤 모두 원래 선택한 두 지점에서 새 방향의 띠를 다시 계산한다. 표시 영역과 실제 제거 방향을 일치시킨다. |

`EffectRegionValidation.HasRenderablePixels`를 렌더링과 새 효과 완료 처리에서 공유한다. 유효 영역인데도 효과 비트맵이 생성되지 않거나 알 수 없는 주석 형식인 경우의 실패는 유지했다. 전역 예외 무시·빈 이미지 대체·도구 비활성화는 추가하지 않았다.

세션에 표시용 `PreviewSelectionRegion`을 추가했다. 기존 `PendingRegion`·`SelectionRegion` 의미와 적용·취소·단일 Undo 계약은 유지한다. 기존 선택 캔버스가 표시용 영역을 읽고 현재 배율로 배치한다.

## 2. 교차 검토에서 추가로 확인한 경계

구간을 선택하고 놓은 뒤 가로·세로 방향을 바꾸면, 이전 방향으로 확장된 띠를 새 방향으로 제거하려는 기존 결함을 확인했다. 양방향 재현 검사 두 건에서 수정 전 `Execute("CutOut")`가 `false`를 반환했다. 이 재현을 앱의 미처리 종료라고 분류하지 않는다.

새 상태 필드 없이 기존 `_pressed`·`_last` 좌표에서 영역을 재계산하도록 수정했다. 방향 변경 자체는 이미지와 이력을 변경하지 않는다. 드래그 중 방향 변경, 취소 후 방향 변경, 적용 픽셀과 Undo/Redo까지 네 검사를 추가했다.

## 3. 작업 분담과 파일 범위

사용자 요청에 따라 `gpt-6-astra`·`medium` 서브에이전트 세 명을 사용했다. 주 에이전트가 계획서를 읽고 구체적인 범위·계약을 전달했으며 서브에이전트는 재위임하지 않았다.

| 담당 | 결과 |
| --- | --- |
| 합성기 | 공통 픽셀 유효성, 임시 선택 주석 제외, 렌더링 회귀 검사 154개, 세션 교차 검토 |
| 세션·표시 | 미세 입력 취소, 선택 영역 표시 연결, 방향 변경 처리, 세션 회귀 검사 52개 |
| 숨김 WinUI 검사 | 별도 검사 프로젝트·실행 스크립트, 실제 앱 DLL·XAML을 사용한 동작 검증 |
| 주 에이전트 | 변경 통합·검토, 실패 재현, 검사·앱 게시, 수정 전후 픽셀 비교, 문서·진단 정리 |

제품 변경은 다음 파일에 한정했다.

- `src/EzShot.ImageEditing.ShareX/EffectRegionValidation.cs`
- `src/EzShot.ImageEditing.ShareX/Rendering/ShareXSceneRenderer.cs`
- `src/EzShot.ImageEditing.ShareX/ShareXEditorSession.cs`
- `src/EzShot.App/Views/ImageEditorWindow.Session.cs`

관련 회귀 검사는 `tests/EzShot.ImageEditing.ShareX.Tests/Rendering/ShareXSceneRendererTransientAnnotationTests.cs`, `tests/EzShot.ImageEditing.ShareX.Tests/InteractionLifecycleTests.cs`, `tests/EzShot.App.EditorSmokeTests/`와 `scripts/Test-ImageEditorBackground.ps1`에 있다. 기존 다른 기능의 미커밋 변경을 보존했다.

## 4. 검증 결과

| 검사 | 결과 |
| --- | --- |
| ShareX 엔진 전체 | 532개 통과, 실패·건너뜀 0. 기존 326개에 새 경계·표시·이력 검사 206개 추가 |
| Core의 이미지 편집기 관련 검사 | 43개 통과 |
| 수정 전후 정상 픽셀 비교 | 주석 17종과 강조 후 변형 9종, 총 26개 표본의 크기·픽셀 해시 모두 일치 |
| 기존 앱 파일 보호 | 기본 .NET 8 앱·UI 전용 앱·이전 ShareX 앱의 DLL·PRI·편집창 XBF 9개 해시 일치 |
| 고정 원본 보존 | 원본 558개, 등록한 이식 파일 4개의 해시 불일치 0 |
| 최종 앱 게시 | Release x64 자체 포함 게시 성공 |
| 숨김 WinUI | 30개 도구를 포함한 63개 시나리오·731개 단계 통과, 실패 0, 프로세스 종료 코드 0 |
| 숨김 검사 제품 동일성 | 복사한 DLL·PRI·XBF 565개 해시 일치 |

엔진 검사에는 소수·정수 경계, 한 축만 작은 영역, 역방향 드래그, 정상 효과 픽셀 비교, 선택 안내의 PNG 제외, 취소, 적용 위치, 편집 가능한 주석의 Undo/Redo 복원이 포함된다. 입력을 끝낸 뒤에만 검사하지 않고 각 포인터 단계 사이에 렌더링한다.

### 숨김 WinUI 검사의 방식과 한계

실제 제품의 `App` 초기화와 `ImageEditorWindow`를 사용하며, 트레이·설정 저장과 기존 앱 활성화는 수행하지 않는다. 독립 메모리 기록과 합성 PNG를 사용하고 창을 활성화·표시하지 않는다. 적용 버튼은 실제 버튼 처리 경로를 호출하며 UI 큐의 완료 신호, PNG 픽셀, 이력과 구조화된 결과를 함께 판정한다.

최종 실행 `editor-crashfix-winui-03`은 기본 도구 30개, 미세 효과의 완료·취소·정상 크기 확장 12개, 자르기·구간 제거의 방향·배율별 선택 16개, 강조 후 연속 변형 1개, 드래그 중·놓은 뒤 기록 교체 4개를 완료했다. 731개 단계에는 입력·명령뿐 아니라 출력 픽셀·이력·배율·좌표 변환 단언이 포함된다. 검사 프로세스는 정상 종료했다.

초기 검사에서는 숨김 창의 늦은 레이아웃 처리로 자동 맞춤 배율이 1.5333배가 됐는데 검사 코드가 초기 요청 1배를 계속 기대하여 실패했다. 실제 안내 좌표는 자동 맞춤 배율과 일치했다. 제품 코드 변경 없이 현재 실효 배율을 먼저 확인하고, 같은 UI 큐에서 1·1.25·1.5·2배를 명시적으로 설정한 뒤 새 오버레이와 좌표 변환을 검사하도록 정정했다. 이 두 검사를 결과에 별도로 기록한다.

실제 마우스·키보드 입력, 한글 IME, 파일 선택기, 모니터 간 이동과 실제 화면 표시를 검수한 것은 아니다. 기록 전환은 실제 창의 `SetSourceItem` 로드·폐기 경로를 검사하며 사용자 클릭·확인 대화상자 검사는 아니다. 230개 효과의 모든 WinUI 설정 조합은 포함하지 않는다.

검사 호스트는 [Microsoft의 WinUI 검사 안내](https://github.com/microsoft/testfx/blob/main/docs/winui-testing.md)에 따라 UI 디스패처와 직접 실행 파일을 사용한다. 미처리 예외를 `Handled=true`로 숨기지 않으며, 실패·제한 시간 초과·결과 누락을 성공으로 처리하지 않는다.

## 5. 실행 파일과 자료

새 실행 파일은 `artifacts/dev/EzShot-sharex-crashfix/EzShot.App.exe`다. 기존 폴더와 구분하여 게시했다. 직접 확인할 때는 트레이에서 기존 EzShot을 종료한 뒤 실행한다. 단일 인스턴스 동작 때문에 기존 앱이 남아 있으면 새 실행도 기존 앱으로 연결될 수 있다.

```powershell
Start-Process -FilePath "E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-sharex-crashfix\EzShot.App.exe"
```

검사와 비교 결과는 `output/editor-crash-fix-20260910/`에 보관한다. 핵심 파일은 `engine-final.trx`, `editor-ui.trx`, `cutout-direction-before.trx`, `pixels-before.json`, `pixels-after.json`, `protected-apps-after.json`, `upstream-verification.json`, `app-publish-final.log`다.

최종 숨김 검사의 `results.json`, `execution.json`, `product-hashes.json`은 `artifacts/validation/editor-crashfix-winui-03/`에 있다. 재실행 시 `scripts/Test-ImageEditorBackground.ps1`에 이 게시 폴더와 새 검사 출력 폴더를 지정한다. 초기 01·02 실행의 검사 배율 준비 실패는 최종 성공 결과와 구분해 보존한다.

최초 예외 추적용 임시 소스 `output/editor-crash-20260910/harness/`, 임시 실행 폴더 `artifacts/diagnostics/editor-crash/`, 임시 진단 파일 42개를 제거했다. 당시 구조화된 두 검사 결과와 제품 해시, 영구 회귀 검사 소스는 보존했다. 정리 내역은 `diagnostic-cleanup.json`에 있다. 제품에는 임시 디버그 코드나 예외 무시 처리를 남기지 않았다.

설치 파일·대응 소스 ZIP은 생성하지 않았고 커밋·푸시도 수행하지 않았다. 사용자 앱을 임의로 종료하거나 사용자 포커스를 가져오지 않았다.
