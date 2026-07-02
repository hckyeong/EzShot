# PrintScreen 충돌 안내 및 시작 메뉴 캡처 초기 계획서

> 이 문서는 초기 접근 방식을 정리한 계획서입니다. 최종 구현은 `2026-06-29-printscreen-hook-start-menu-overlay.md`에서 PrintScreen 저수준 훅 방식으로 보완되었습니다.

## 초기 목표

- PrintScreen 단축키가 Windows 화면 캡처와 충돌할 때 사용자가 원인을 이해할 수 있게 안내한다.
- 영역 캡처 시작 시 시작 메뉴가 오버레이 배경에서 사라지는 문제를 줄인다.
- 설치 파일 배포 전 테스트와 빌드 절차를 문서화한다.

## 초기 원인 분석

- `RegisterHotKey`는 OS나 다른 앱이 이미 점유한 단축키 조합을 등록하지 못할 수 있다.
- Windows의 PrintScreen 화면 캡처 옵션이 켜져 있으면 사용자는 EzShot이 우선 실행되지 않는 것처럼 느낄 수 있다.
- 기존 영역 선택 흐름은 오버레이 창을 만들면서 배경을 캡처해, 시작 메뉴 같은 shell flyout이 먼저 닫힌 뒤의 화면이 저장될 수 있다.

## 초기 설계

- 단축키 등록 실패를 구조화된 모델로 반환한다.
- 설정 화면에 PrintScreen 충돌 안내와 Windows 설정 이동 버튼을 제공한다.
- 영역 선택 서비스가 오버레이 생성 전에 데스크톱 스냅샷을 먼저 만든다.
- 오버레이는 직접 화면을 캡처하지 않고 주입된 스냅샷을 배경으로 사용한다.

## 변경 대상

- `src/EzShot.App/Services/AreaSelectionService.cs`
- `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
- `src/EzShot.App/Services/HotkeyRegistrationManager.cs`
- `src/EzShot.App/Services/HotkeyRegistrationFailure.cs`
- `src/EzShot.App/Services/WindowsPrintScreenShortcutService.cs`
- `src/EzShot.App/Views/SettingsPage.xaml`
- `src/EzShot.App/Views/SettingsPage.xaml.cs`
- `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`
- `tests/EzShot.Core.Tests/App/HotkeyIntegrationLayoutTests.cs`
- `tests/EzShot.Core.Tests/App/SettingsPageLayoutTests.cs`

## 작업 현황

- [x] 오버레이 생성 전 스냅샷 구조 테스트 작성
- [x] 단축키 등록 실패 반환 구조 테스트 작성
- [x] PrintScreen 충돌 안내 UI 테스트 작성
- [x] `HotkeyRegistrationFailure` 모델 추가
- [x] `WindowsPrintScreenShortcutService` 추가
- [x] 설정 화면에 Windows PrintScreen 설정 열기 버튼 추가
- [x] 오버레이 배경 스냅샷 주입 구조 적용
- [x] 최종 계획서에서 저수준 훅 방식으로 우선 처리 보완

## 검증

- `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindowVisualTests|HotkeyIntegrationLayoutTests|SettingsPageLayoutTests"` 통과
- `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj` 통과
- `dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj` 통과
- `dotnet build src\EzShot.App\EzShot.App.csproj -c Release` 통과

## 최종 보완 사항

초기 계획은 사용자가 Windows PrintScreen 설정을 끄도록 안내하는 방식이었습니다. 이후 요구가 "EzShot이 먼저 반응"하는 방향으로 명확해져, 최종 계획에서 `WH_KEYBOARD_LL` 저수준 훅을 추가했습니다. 따라서 배포 기준 동작은 안내만 하는 방식이 아니라 PrintScreen 입력 자체를 EzShot이 먼저 처리하고 Windows 화면 캡처로 전달하지 않는 방식입니다.
