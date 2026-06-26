# Tests And Known Risks

## 현재 테스트 구조

테스트 프로젝트:

- `tests/EzShot.Core.Tests`
- `tests/EzShot.Infrastructure.Tests`

실행 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj "-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905"
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj "-p:TargetPlatformSdkPath=C:\Program Files (x86)\Windows Kits\10" "-p:WindowsSdkPath=C:\Program Files (x86)\Windows Kits\10" -p:TargetPlatformDisplayName=Windows "-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905"
dotnet build EzShot.sln "-p:TargetPlatformSdkPath=C:\Program Files (x86)\Windows Kits\10" "-p:WindowsSdkPath=C:\Program Files (x86)\Windows Kits\10" -p:TargetPlatformDisplayName=Windows "-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905"
powershell -NoProfile -File scripts\Verify-FfmpegLgpl.ps1
powershell -NoProfile -File scripts\Build-PortableFolder.ps1
git diff --check
```

최근 확인된 결과:

- Core 테스트: 321개 통과
- Infrastructure 테스트: 54개 통과
- 솔루션 빌드: 성공, 오류 0개
- `scripts\Verify-FfmpegLgpl.ps1`: 통과
- `scripts\Build-PortableFolder.ps1`: 통과, portable 산출물 814개 파일, 약 406 MiB
- `git diff --check`: 공백 오류 없음, 줄 끝 CRLF 변환 경고만 표시됨

참고:

- NuGet audit warning 계열은 네트워크/패키지 취약점 조회 상태에 영향을 받을 수 있어 위 명령은 `NU1900`부터 `NU1905`까지를 경고-as-error에서 제외한다.
- portable 산출물은 현재 실행 중인 EzShot 프로세스와 충돌할 수 있으므로, 깨끗한 Windows Sandbox에서의 실행 smoke test는 별도 수행해야 한다.
- 워킹트리가 이미 수정된 상태이므로, 인수인계 직전에는 같은 명령을 다시 실행해 최종 상태를 고정해야 한다.

## 테스트 범위

Core 테스트는 다음 영역을 많이 고정한다.

- `ScreenRect`, `SelectionSession`
- 단위영역 후보 validation
- display monitor/display name
- session history store
- hotkey gesture normalization
- app settings default
- recording quality factory
- FFmpeg command builder
- recording size estimator
- trim range
- image edit document
- adaptive window sizing

App 관련 테스트는 실제 UI 구동보다 파일/문자열 기반 layout/structure guard 성격이 많다.

주요 guard:

- 메인 창 compact navigation
- 앱 시작 시 hidden until tray open
- icon-only navigation
- single instance service 존재
- capture snapshot crop 방식
- main window restore policy
- recording overlay red pulsing region
- recording save dialog independent window
- recording save picker cancel policy
- trim timeline 존재
- save progress window 존재
- image editor integrated result window
- crop Enter/Escape 동작 구조
- text mode Escape policy
- editor popup Escape policy
- tool selector default tool activation
- rendered preview cache 구조
- topmost suspend for save picker
- capture/recording 중 editor hide

Infrastructure 테스트:

- JSON settings load/save/legacy field tolerance
- Win32 hotkey modifier/key mapping
- FFmpeg process runner progress/error handling
- FFmpeg progress parser
- temp recording store safe deletion
- recording preview service

## 현재 알려진 구조 리스크

### 1. `ImageEditorWindow.xaml.cs`가 너무 크다

현재 파일 크기가 매우 크고, 다음 책임이 한 클래스에 모여 있다.

- 창 생명주기
- 기록 리스트
- 이미지 로딩
- zoom/pan
- 도구 상태
- crop 상태
- inline text
- undo/redo
- 파일 picker
- topmost 제어
- 렌더 캐시

C++ 전환 시 그대로 옮기면 유지보수성이 크게 떨어진다. `ToolStateMachine`, `CropController`, `ImageViewport`, `HistoryPanel`, `Renderer`로 나누는 것을 권장한다.

### 2. AppServices 전역 singleton

`AppServices`는 현재 편리하지만 C++ 전환 시 초기화 순서와 테스트가 어려워질 수 있다.

권장:

- `AppContext` 또는 dependency container 형태로 명시적 소유권을 둔다.
- settings/history/clipboard/ffmpeg/session store를 명확히 주입한다.

### 3. WinUI + Win32 스타일 조작 혼합

현재 overlay와 저장창/편집창은 WinUI `Window` 위에 Win32 style, subclass, DWM attribute, region을 많이 적용한다.

리스크:

- Windows App SDK 업데이트에 따른 동작 변화
- DPI 변환 실수
- topmost/window activation edge case
- titlebar/frame 잔상

C++ 순수 Win32 전환 시 이 부분은 오히려 단순해질 가능성이 높다.

### 4. 화면 캡처가 `System.Drawing.CopyFromScreen` 기반

간단하지만 다음 한계가 있다.

- 고DPI/multi-monitor 좌표 검증이 중요
- 하드웨어 가속/보호 콘텐츠/일부 UWP 창 캡처 이슈 가능
- 성능 한계

C++ 초기 전환은 GDI `BitBlt`로 맞출 수 있지만, 장기적으로는 Desktop Duplication 또는 Windows Graphics Capture 검토가 필요하다.

### 5. FFmpeg `gdigrab` 의존

장점은 구현 단순성과 GIF/MP4 변환 일관성이다.

리스크:

- FFmpeg 설치 실패 또는 PATH 꼬임
- winget 미설치/정책 제한 환경
- 고해상도 녹화 성능
- `h264_mf` encoder 사용 가능 여부

### 6. installer bootstrap complexity

현재 설치 흐름은 다음을 모두 처리한다.

- Inno Setup
- bundled .NET runtime installer
- bundled Windows App Runtime installer
- winget FFmpeg install
- 별도 progress window
- 한글 인코딩 회피 코드
- uninstall 시 shared dependency 제거 옵션

C++ 전환 목적이 경량화라면 installer도 함께 단순화해야 한다.

### 7. 캡처 기록은 메모리 only

현재 요구사항에는 맞지만 앱이 죽으면 기록이 사라진다. C++ 전환 중 crash가 잦다면 사용자 손실 체감이 커질 수 있다.

선택지:

- 현재처럼 세션 메모리 only 유지
- `%TEMP%\EzShot\Captures`에 임시 PNG mirror를 두고 앱 정상 종료 시 삭제
- crash 복구는 나중 기능으로 미룸

### 8. portable 폴더 용량과 clean-machine 검증

portable 폴더는 런타임과 FFmpeg를 모두 포함하므로 현재 약 406 MiB 수준이다. 설치 실패 지점을 줄이는 대신 배포 용량이 커진다.

남은 확인:

- Windows Sandbox 또는 새 VM에서 `artifacts\publish\EzShot-win-x64-portable\EzShot.App.exe` 직접 실행
- FFmpeg가 없는 환경에서 MP4/GIF 저장
- VC++ runtime 또는 OS 구성 요소 누락 여부
- SmartScreen/백신 오탐 여부

## 네이티브 전환 수동 검증 체크리스트

### 설치/실행

- 깨끗한 Windows Sandbox에서 설치 완료
- runtime/FFmpeg 없는 환경에서 설치 흐름 확인
- 실행 중 설치 덮어쓰기 시 기존 프로세스 종료
- 제거 시 실행 중 앱 종료 후 제거
- 시작프로그램 등록/해제
- 중복 실행 시 기존 앱 앞으로 표시
- 작업표시줄/트레이 아이콘 정상 표시

### 캡처

- 직접 지정 캡처
- 영역 캡처에서 마지막 영역 초기 표시 후 재조정
- 전체 화면 캡처
- 모니터 1/2 선택 캡처
- 단위영역 캡처
- 캡처 직후 클립보드 복사
- 캡처 직후 통합 결과창 최신 항목 선택
- `Ctrl+C`, `Ctrl+S`, `Delete`, 다중 선택 삭제
- DPI 100/125/150/200%
- 다중 모니터와 음수 좌표

### 녹화

- 영역 녹화
- 단위영역 녹화
- 전체 화면 녹화
- 선택 모니터 녹화
- 녹화 중 빨간 사각형 유지/점멸
- ESC로 녹화 중지
- 녹화 결과에 EzShot 창과 overlay가 들어가지 않는지
- 저장창 preview 생성
- MP4 저장
- GIF 저장
- 저장 중 progress window
- 저장 성공 후 폴더 자동 열기
- 저장 위치 picker 취소 시 저장창 유지
- 저장창 ESC 무시

### 편집

- 펜/형광펜
- 사각형/원형/화살표
- 픽셀 지우개
- 획 지우개
- 자르기 Enter 적용 후 펜 모드 복귀
- 자르기 Escape 취소 후 두 번째 Escape 창 닫기
- 텍스트 모드 Escape 단계적 탈출
- 콤보박스 열림 상태에서 Escape는 popup만 닫기
- `Ctrl+C`/저장 시 편집 결과 반영
- undo/redo
- zoom/pan

## C++ 전환 완료 기준

최소 완료 기준:

- C# 앱과 같은 주요 사용자 흐름을 수행할 수 있다.
- .NET Desktop Runtime 없이 실행된다.
- 단축키, 트레이, 단일 실행이 동작한다.
- 캡처 좌표가 다중 모니터/DPI에서 틀어지지 않는다.
- 녹화 저장 MP4/GIF가 가능하다.
- 설치 파일이 깨끗한 Windows Sandbox에서 설치/실행된다.

권장 완료 기준:

- FFmpeg 설치 실패 시 명확한 UI 안내와 재시도 경로가 있다.
- crash 시 raw 녹화 임시 파일이 방치되지 않는다.
- 이미지 편집 도구 상태가 독립 state machine으로 테스트 가능하다.
- Win32/D2D 렌더링과 최종 PNG 저장 결과가 픽셀 단위로 크게 어긋나지 않는다.
