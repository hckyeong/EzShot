# PrintScreen 우선 처리 및 시작 메뉴 오버레이 계획서

> 에이전트 작업 지침: 이 계획은 `superpowers:subagent-driven-development` 또는 `superpowers:executing-plans` 흐름으로 구현하고, 각 단계 완료 여부를 체크박스로 갱신한다.

## 목표

Windows 화면 캡처가 PrintScreen 입력을 먼저 처리하는 상황에서도 EzShot이 먼저 반응하도록 한다. 또한 시작 메뉴나 검색 패널이 열린 상태에서 영역 캡처를 시작해도 EzShot 선택 오버레이가 전체 화면 최상단에 표시되고, 시작 메뉴가 캡처 배경에 포함되도록 한다.

## 원인

- 기존 `RegisterHotKey` 방식은 Windows가 PrintScreen을 화면 캡처 기능으로 예약한 환경에서 우선권을 확보하기 어렵다.
- PrintScreen 등록 실패를 사용자에게 안내하는 것만으로는 "내 프로그램이 먼저 반응"해야 한다는 요구를 만족하지 못한다.
- 영역 선택 시작 시 메인 창을 다시 숨기면 Windows 시작 메뉴 같은 shell flyout이 먼저 닫혀, 오버레이 배경 스냅샷에 시작 메뉴가 빠질 수 있다.
- 오버레이를 한 번만 topmost로 올리는 방식은 시작 메뉴나 다른 shell UI 앞에서 안정적으로 최상단을 확보하지 못할 수 있다.

## 설계

- 일반 단축키는 기존 `RegisterHotKey` 경로를 유지한다.
- PrintScreen 계열 단축키는 `WH_KEYBOARD_LL` 저수준 키보드 훅으로 분리해 처리한다.
- PrintScreen 입력이 등록된 EzShot 명령과 일치하면 UI 스레드로 기존 명령 경로에 전달하고, 키다운과 키업 모두 `return 1`로 Windows 화면 캡처 쪽 전달을 차단한다.
- 키 반복으로 같은 캡처 명령이 여러 번 실행되지 않도록 한 번의 PrintScreen press 상태를 추적한다.
- 키다운 시점의 modifier 조합으로 명령을 결정하고, key up 전에 modifier를 놓더라도 해당 key up은 계속 차단한다.
- 영역 선택은 오버레이 생성 전에 현재 데스크톱 이미지를 먼저 캡처하고, 오버레이에는 캡처된 PNG와 가상 화면 범위만 전달한다.
- 메인 창이 이미 숨겨져 있는 전역 단축키 경로에서는 `AppWindow.Hide()`를 다시 호출하지 않고 즉시 배경 스냅샷을 만든다.
- 오버레이 표시 직후 `Show`, `Activate`, `SetForegroundWindow`, `BringWindowToTop`, `SetWindowPos(HWND_TOPMOST)`를 한 번 더 수행해 shell UI 앞에서도 최상단을 보강한다.

## 변경 파일

- `src/EzShot.App/Services/PrintScreenHotkeyInterceptor.cs`
  - PrintScreen 전용 저수준 키보드 훅을 추가했다.
  - 등록된 PrintScreen gesture와 현재 modifier를 비교해 EzShot 명령을 dispatch한다.
  - 키 반복과 key up 누수를 막기 위해 `_activePrintScreenCommand` 상태를 추적한다.
- `src/EzShot.App/Services/HotkeyRegistrationManager.cs`
  - PrintScreen gesture는 `Win32HotkeyService.Register` 대신 `PrintScreenHotkeyInterceptor`로 등록한다.
  - 일반 단축키는 기존 등록 경로를 유지한다.
- `src/EzShot.App/MainWindow.xaml.cs`
  - 저수준 훅 명령과 `WM_HOTKEY` 명령이 모두 기존 `ExecuteHotkeyCommandAsync` 경로를 타도록 연결했다.
- `src/EzShot.App/Services/AreaSelectionService.cs`
  - 메인 창이 이미 숨겨진 전역 단축키 경로에서는 다시 숨기지 않고 먼저 스냅샷을 만든다.
- `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
  - 생성자에서 배경 스냅샷 PNG와 화면 범위를 주입받도록 변경했다.
  - 활성화 직후 foreground/topmost 보강을 추가했다.
- `tests/EzShot.Core.Tests/App/HotkeyIntegrationLayoutTests.cs`
  - PrintScreen 전용 훅, 등록 경로, key repeat/key up 상태 추적을 검증한다.
- `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`
  - 오버레이 topmost 보강과 숨김 상태의 메인 창에서 스냅샷을 먼저 찍는 구조를 검증한다.

## 작업 현황

- [x] PrintScreen 저수준 훅 RED 테스트 작성
- [x] PrintScreen 등록 경로 분리 테스트 작성
- [x] 오버레이 foreground/topmost 보강 테스트 작성
- [x] 메인 창이 이미 숨겨진 상태에서 다시 hide하지 않는 테스트 작성
- [x] `PrintScreenHotkeyInterceptor` 구현
- [x] `HotkeyRegistrationManager`와 `MainWindow` 연결
- [x] `AreaSelectionService` 스냅샷 순서 보정
- [x] `CaptureOverlayWindow` 스냅샷 주입 및 topmost 보강
- [x] 코드 리뷰에서 발견한 key repeat 및 key up modifier 누수 가능성 수정
- [x] 테스트, 런타임 검증, Release 빌드 수행
- [x] self-contained 설치 파일 재생성

## 검증 결과

- `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "HotkeyIntegrationLayoutTests|CaptureOverlayWindowVisualTests"` 통과
- `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj` 통과
- `dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj` 통과
- `dotnet build src\EzShot.App\EzShot.App.csproj -c Release` 통과
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-SelfContainedInstaller.ps1` 통과
- 실제 Windows 환경에서 임시로 영역 캡처 단축키를 PrintScreen으로 바꾼 뒤 검증했다.
  - EzShot 전체화면 오버레이 1개 감지
  - SnippingTool 새 프로세스 없음
  - 시작 메뉴/검색 패널이 오버레이 배경에 포함됨
  - 검증 후 사용자 설정과 기존 설치본 실행 상태 복원 완료

## 배포 산출물

- 설치 파일: `C:\Users\gksru\Dev\MyDev\EzShot\artifacts\installer\EzShotSetup.exe`
- 구성: .NET 8 런타임, Windows App Runtime, FFmpeg를 설치 폴더에 포함하는 self-contained 방식
- 최종 생성 시각: 2026-06-29 14:58:40
- 최종 크기: 약 112.1 MB

## 수동 확인 항목

1. 최신 설치 파일로 설치한다.
2. EzShot 설정에서 영역 캡처 단축키를 `PrintScreen`으로 지정한다.
3. 메인 창을 숨긴 상태에서 `PrintScreen`을 누른다.
4. Windows 화면 캡처가 먼저 열리지 않고 EzShot 영역 선택 오버레이가 뜨는지 확인한다.
5. 시작 메뉴나 검색 패널을 연 상태에서 `PrintScreen`을 누른다.
6. 시작 메뉴가 포함된 배경 위에 EzShot 영역 선택 오버레이가 표시되고 드래그 입력이 가능한지 확인한다.

## 제외 범위

- Windows 레지스트리나 OS 설정을 자동 변경하지 않는다.
- UAC 보안 화면, 잠금 화면, 관리자 권한 앱 위 화면까지 보장하지 않는다.
- 코드 서명이나 UIAccess 권한 부여는 이번 범위에 포함하지 않는다.
