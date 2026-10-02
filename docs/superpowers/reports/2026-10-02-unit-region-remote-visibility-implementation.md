# 단위영역 원격 표시 수정 구현·검증

작성일: 2026-10-02  
상태: 1차 구현·개발 게시 완료, 실제 원격 표시·첫 촬영 픽셀 확인 필요

## 적용한 변경

[수정 계획](../plans/2026-10-02-capture-outline-remote-visibility-fix.md)에 따라 파란 단위영역 선택 창에서 `WDA_EXCLUDEFROMCAPTURE` 설정을 제거했다. 선택 중에는 원격 화면 전송에서도 제외되지 않는 기본 창 속성을 사용한다. 실제 Parsec 화면에서 보이는지 여부는 별도 확인 사항이다.

선택을 확정하면 다음 순서로 진행한다.

1. 선택 창을 닫고 기존 `Closed` 처리에서 입력 훅을 정리한다.
2. 선택 전에 보관한 HWND가 파괴되었거나 숨겨졌는지 확인한다.
3. 기존 `DwmFlush → 150밀리초 대기 → DwmFlush` 합성 반영 처리를 재사용한다.
4. 성공한 선택 결과를 호출자에게 반환한다. 이후 이미지·녹화·스크롤 촬영이 시작된다.

상세 선택의 일반·진단 오버로드와 스크롤 전용 선택에 같은 처리를 연결했다. 취소의 `null` 반환, 기존 진단 오류 전달, 공개 API는 유지했다. 래퍼 `SelectAsync()`에서 대기를 중복하지 않는다. 창이 계속 보이거나 합성 반영이 실패하면 성공 결과를 반환하지 않는다.

파란색, 선 두께 2 DIP, 영역 안쪽 배치, 중앙이 비어 있는 창 영역, 입력 통과, 같은 후보의 표시 재사용과 원본 촬영 좌표는 유지했다. 빨간 녹화 창과 FFmpeg 입력부는 이번 1차 구현에서 변경하지 않았다.

## 수정 범위

| 파일 | 내용 |
| --- | --- |
| `src/EzShot.App/Overlays/UnitRegionSelectionWindow.xaml.cs` | 캡처 제외 호출·상수·전용 함수·네이티브 선언 제거 |
| `src/EzShot.App/Services/UnitRegionSelectionService.cs` | 세 선택 경로에 성공 후 종료·합성 대기 연결 |
| `src/EzShot.App/Services/AreaSelectionService.cs` | HWND의 파괴·숨김 확인과 기존 합성 대기를 조합한 내부 진입점 추가 |
| `tests/EzShot.Core.Tests/App/UnitRegionSelectionWindowVisualTests.cs` | 기본 표시 속성 정책으로 회귀 검사 변경 |
| `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs` | 서비스 호출 순서와 기존 영역 선택 회귀 검사 |

사용자가 요청한 서브에이전트 3명이 표시 처리, 종료 대기, 빨간 녹화선 가능성 조사를 분담했다. 부모가 통합·검사기 작성·빌드를 수행했으며, 표시 담당이 종료 대기 변경도 읽기 전용으로 교차 검토했다.

## 검증 결과와 한계

관련 Core 회귀 검사 **94개 통과**, 실패·건너뜀 없음. 범위는 `UnitRegionSelectionWindowVisualTests`, `CaptureOverlayWindowVisualTests`, `RecordingOverlayWindowVisualTests`다. 서비스의 실제 사용자 선택은 전역 입력을 필요로 하므로 호출 순서는 소스 구조 검사로 확인했다.

게시한 실제 제품 DLL을 사용하는 별도 검사 프로세스에서 **17개 결과 항목을 확인했다**. 앱의 실제 시작 루틴을 실행하지 않고, 자체 창만 화면 밖에 비활성 상태로 만들었다. 기존 앱 창과 사용자 입력은 조작하지 않았다.

| 확인 항목 | 결과 |
| --- | --- |
| 파란 창 기본 표시 속성 | 실제 `GetWindowDisplayAffinity = 0` |
| 같은 검사 창의 속성 비교 | `0 → 0x11 → 0` 변경 시 경계·창 영역 유지. 원격 표시 비교는 아님 |
| XAML 픽셀 | 두 크기에서 네 변의 파란 픽셀·중앙 투명도 0 확인 |
| 창 경계 | 640×480·400×300의 실제 HWND 영역 유지 |
| XAML 렌더 결과 크기 | 640×479·400×299. 캡처 파일 크기가 아닌 XAML 렌더 출력 크기 |
| 후보 갱신 | 같은 후보 재사용, 후보 변경·없음 처리 확인 |
| 좌표 계산 | 전체 화면·음수 좌표·부분 영역·8×8 입력에 원본 좌표 유지 |
| 실제 종료 경로 | `RequestClose`와 `Closed`로 선택 결과·취소 `null` 확인 |
| 합성 대기 | 창이 보일 때 미완료, 닫힌 뒤 합성 대기 후 완료, 이미 파괴된 HWND와 숨김 HWND 처리 확인 |
| 종료 실패 | 표시 중인 창에서 제한 횟수 뒤 `TimeoutException`, 후속 단계 미진입 |
| 녹화 창 | 기존 `0x11` 속성과 안쪽 6픽셀 영역 유지 |

검사에서 기록한 후속 단계는 제어 흐름 확인용이며 실제 촬영을 수행한 것이 아니다. 훅은 설치하지 않았으므로 실제 클릭 차단·Esc·훅 반복 해제는 이번 실행에서 검수하지 않았다. DPI는 검사 창의 96 DPI에서만 확인했다.

기존 시간 초과 정책은 `2000 / 16 = 125`회 비동기 확인이다. 실제 벽시계 시간은 타이머 스케줄링에 따라 2초를 넘을 수 있다. 이번에는 기존 정책을 그대로 재사용했다. `DwmFlush` 성공과 150밀리초 대기만으로 첫 화면에서 잔상이 없음을 증명하지 않는다. 이 API는 호출 앱의 대기 중 DirectX 변경을 대상으로 한다. [Microsoft 문서](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/nf-dwmapi-dwmflush)

최종 실행의 측정값은 선택 창 종료 뒤 대기 213밀리초, 이미 파괴된 핸들 대기 182밀리초, 계속 보이는 창의 시간 초과 3,578밀리초였다. 성공·실패 동작을 확인한 단일 실행의 값이며 성능 보장값은 아니다.

다음은 **미검수**다.

- 실제 모니터와 Parsec·원격 화면에서 파란 테두리가 표시되고 포인터의 후보 변경을 따라가는지
- 실제 선택 후 첫 PNG, 단위영역 영상의 최초 프레임, 스크롤 최초 프레임·최종 PNG에 파란선이 없는지
- 125·150·200퍼센트 및 서로 다른 배율의 모니터 간 이동
- 실제 사용자 입력과 함께 수행되는 전체 선택 서비스 흐름 및 합성 API 실패 주입

화면 밖 검증만으로 원격 표시 문제의 최종 해결을 선언하지 않는다. 새 개발 앱으로 위 조건을 확인한 뒤 완료 판정을 갱신한다.

검증 근거는 `artifacts/validation/unit-region-remote-20261002/`에 있다.

- `test-results/outline-regression.trx`: 관련 회귀 검사
- `background-results.json`: 실제 창·픽셀·대기 경로 결과와 측정 시간
- `blue-default.png`, `blue-resized.png`: 원격 캡처가 아닌 XAML 렌더 픽셀
- `Program.cs`, `Probe.csproj`: 별도 검사기, 제품에 진단 옵션을 추가하지 않음
- `publish.log`, `probe-build.log`: Release 게시·검사기 빌드 결과

## 빨간 녹화 테두리의 조사 결과

현재 빨간선의 캡처 제외 속성을 해제하면 원격 화면에 전달될 수 있지만, 녹화 중 계속 표시하므로 EzShot의 모니터 녹화에도 들어갈 수 있다. 파란 선택 창처럼 촬영 전에 닫는 방식을 적용할 수 없다.

공식 API 조사에서는 전체 모니터 원본을 보존하면서 안내 창 하나만 EzShot 캡처에서 제외하는 현대적인 지원 경로를 확정하지 못했다. 이 결과가 모든 방식의 불가능을 의미하지는 않는다.

| 후보 | 확인 결과 |
| --- | --- |
| Windows Graphics Capture의 대상 창 캡처 | `CreateForWindow`로 특정 창 캡처 가능. 여러 창을 포함하는 전체 모니터의 대체는 아님. [공식 API](https://learn.microsoft.com/en-us/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow) |
| Windows Graphics Capture의 세션 설정 | 공개 속성에서 임의 HWND 제외 목록을 확인하지 못함. `IncludeSecondaryWindows`는 개별 창 제외 목록이 아님. [세션 API](https://learn.microsoft.com/en-us/uwp/api/windows.graphics.capture.graphicscapturesession?view=winrt-26100) |
| DXGI 화면 복제 | 출력 복제 API에 개별 안내 HWND 제외 인수 없음. [공식 API](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutput1-duplicateoutput) |
| `CAPTUREBLT` 제거 | 다른 앱의 레이어 창까지 누락될 수 있어 이 상태로 제품에 채택하지 않음. [BitBlt 문서](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/nf-wingdi-bitblt) |
| Magnification 제외 목록 | 확대경 컨트롤 단위 제외 목록은 존재. 일반 녹화 프레임 공급 API는 아님. [제외 목록 API](https://learn.microsoft.com/en-us/windows/win32/api/magnification/nf-magnification-magsetwindowfilterlist) |
| Magnification 이미지 콜백 | Windows 7 이후 사용 중단 권고이며 DWM 비활성 조건이 있어 새 녹화 엔진 기반으로 채택하지 않음. [콜백 API](https://learn.microsoft.com/en-us/windows/win32/api/magnification/nf-magnification-magsetimagescalingcallback) |

대상 창 캡처를 별도 지원하는 방향은 후속 후보로 남겼다. 빨간선의 원격 표시·녹화 제외·전체 원본 보존 세 조건을 통과한 구현은 아직 없다. 현재 빨간선 문제는 해결 완료 상태가 아니다.

## 개발 빌드

- 실행 파일: `E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-unit-region-remote\EzShot.App.exe`
- 빌드: Release, win-x64, 자체 포함 게시. FFmpeg 실행 파일과 라이선스 포함.
- 게시·검사·빌드 출력의 `EzShot.App.dll` SHA-256: `E25258C24C8347152DAFBF33519D04C5DE28DAF314C27224321C8EA3BEEF24E4`
- 게시 폴더와 최종 검사 폴더의 제품 구성 파일 835개를 SHA-256으로 비교했으며 불일치가 없었다.
- 실행 중이던 `EzShot-unit-region-border` 앱은 종료·교체하지 않았다. 새 빌드는 아직 사용자 앱으로 실행하지 않았다.
- 이번 요청에서 설치 파일은 생성하지 않았다. `artifacts/installer/EzShotSetup.exe`는 2026-10-01 빌드이며 이번 변경을 포함하지 않는다.

후속 확인: 사용자가 단위영역 표시 정상 작동을 확인했다. 이어진 설치 파일 생성 요청에 따라 동일 개발 빌드의 2026-10-02 설치 EXE와 대응 소스 ZIP을 생성했다. 위의 설치 미갱신 설명은 최초 개발 게시 시점의 기록이며, 최신 식별 정보는 [설치 빌드 보고서](2026-09-28-installer-current-build.md)의 2026-10-02 항목을 따른다. 첫 실제 캡처 파일의 픽셀·혼합 배율 검증과 빨간 녹화선의 원격 표시 문제는 별도 확인 대상으로 남는다.
