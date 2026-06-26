# EzShot 인수인계

## 현재 상태

- 업데이트일: 2026-06-23
- 현재 브랜치: `EzShot_SimpleVideoEditor`
- 기준 커밋: `17198cb docs: add lightweight installer implementation plan`
- 현재 작업 트리: 미커밋 변경과 신규 파일이 많이 있는 상태입니다.
- 이번 작업 범위: 캡처 결과창 통합, 이미지 편집, 단일 실행 활성화, 녹화 저장 UX 개선, GIF 저장 최적화, 경량 배포/설치 패키징 준비

## 주요 변경 사항

1. 메인 창과 실행 정책
   - 앱 기본 실행 시 메인 창은 숨김 상태로 시작합니다.
   - 트레이에서 직접 열거나, 두 번째 실행 인스턴스가 기존 인스턴스에 활성화 요청을 보낼 때만 메인 창을 표시합니다.
   - `SingleInstanceService`가 Mutex와 Named Pipe로 단일 실행과 기존 창 표시 요청을 처리합니다.
   - `MainWindowVisibilityState`는 필요한 경우에만 메인 창 위치와 표시 상태를 복원합니다.

2. 통합 캡처 결과창
   - 기존 별도 캡처 기록창 UI는 사용자에게 직접 뜨지 않습니다.
   - `CaptureHistoryDialog.xaml`은 삭제되었고, `CaptureHistoryDialog.xaml.cs`는 호환용 정적 위임 클래스로 남아 `ImageEditorWindow`를 엽니다.
   - `ImageEditorWindow`가 캡처 결과창과 이미지 편집창을 통합합니다.
   - 통합 결과창은 상단 편집 도구 모음, 중앙 편집 캔버스, 우측 최근 캡처 목록으로 구성됩니다.
   - 캡처 후 `CaptureHistoryDialog.OpenOrActivateAsync()` 호출 경로는 `ImageEditorWindow.OpenOrActivateLatestAsync()`로 위임됩니다.

3. 이미지 편집
   - 편집 모델은 `EzShot.Core.ImageEditing`에 분리되어 있습니다.
   - 지원 도구는 펜, 형광펜, 사각형, 화살표, 픽셀 지우개, 획 지우개, 자르기, 텍스트입니다.
   - 실행 취소, 다시 실행, 초기화, 새 기록으로 적용, 클립보드 복사, 파일 저장을 지원합니다.
   - 우측 최근 캡처 목록에서 항목을 선택하면 중앙 편집 캔버스가 해당 이미지로 전환됩니다.
   - 편집 중인 내용이 있으면 다른 기록으로 전환하기 전에 새 기록으로 적용, 버리기, 취소를 선택하게 합니다.
   - `ImageEditRenderService`가 원본 PNG와 편집 작업을 합성해 원본 해상도 기준 PNG를 생성합니다.

4. 캡처와 영역 선택
   - 캡처/녹화 시작 전 메인 창과 결과창을 숨겨 캡처 결과에 앱 창이 포함되지 않도록 합니다.
   - 영역 선택은 스냅샷 기반 결과를 사용하며, 선택 결과는 `CaptureSelectionResult`로 선택 영역, 스냅샷 범위, 스냅샷 PNG를 함께 전달합니다.
   - 캡처 후에는 통합 결과창이 열리고 최신 캡처가 선택됩니다.

5. 녹화 저장 창
   - 녹화 저장 창은 독립 `Window`이며 기본 크기는 `1200x620`입니다.
   - 녹화 저장 창은 최상단에 표시됩니다.
   - 저장창에서 `저장 위치 선택`을 눌러도 저장창을 바로 닫지 않고, Windows 저장 대화상자가 닫힌 뒤 저장창을 닫습니다.
   - Windows 저장 대화상자는 숨겨진 메인 창이 아니라 열린 녹화 저장창의 `AppWindow.Id`를 owner로 사용합니다.
   - 녹화 저장창과 캡처 결과창은 파일 picker를 열 때 topmost 영향을 줄이도록 별도 처리합니다.

6. GIF 저장 최적화
   - GIF 저장은 `palettegen=max_colors=...:reserve_transparent=0`를 사용합니다.
   - FFmpeg GIF 인자에 `-gifflags +offsetting+transdiff`가 포함됩니다.
   - GIF 팔레트 색 수는 UI에서 256색, 128색, 64색 중 선택할 수 있습니다.
   - 예상 용량 계산은 팔레트 색 수를 반영합니다.

7. 녹화 오버레이
   - 녹화 테두리 펄스는 16ms 프레임 타이머와 ease-in/ease-out 보간을 사용합니다.
   - 기존 딱딱한 550ms 색상 토글 방식은 제거되었습니다.

8. 배포와 설치 패키징
   - `win-x64-lightweight.pubxml`은 framework-dependent, WinAppSDK 비자체포함, trim/R2R 비활성화 경량 publish 프로필입니다.
   - publish 후 WinUI `.pri`, `.xbf`, `Assets`, `Views`, `Overlays` 리소스를 publish 폴더로 복사합니다.
   - `win-x64-portable.pubxml`은 폴더째 배포용 self-contained publish 프로필이며 출력 폴더는 `artifacts/publish/EzShot-win-x64-portable`입니다.
   - `scripts/Build-PortableFolder.ps1`는 portable publish 후 `third_party/ffmpeg/bin/ffmpeg.exe`를 `tools/ffmpeg/ffmpeg.exe`로, `third_party/ffmpeg/licenses`를 `licenses/ffmpeg`로 복사합니다.
   - portable 폴더는 .NET 런타임, Windows App SDK 앱 로컬 파일, FFmpeg를 포함하므로 폴더째 압축해 배포할 수 있습니다.
   - `AppServices`는 번들 `tools/ffmpeg/ffmpeg.exe`를 PATH와 일반 설치 경로보다 먼저 탐색합니다.
   - 설치 스크립트는 .NET Desktop Runtime, Windows App Runtime, FFmpeg, 라이선스 파일 포함을 검증하는 구조입니다.
   - `Verify-FfmpegLgpl.ps1`는 GPL/nonfree 빌드 차단, `h264_mf`, `palettegen`, `paletteuse`, 정확한 FFmpeg 소스 URL/해시를 검증합니다.

## 검증 결과

현재 코드 기준으로 아래 명령을 실행했습니다.

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
git diff --check
```

결과:

- Core 테스트: 258개 통과
- Infrastructure 테스트: 54개 통과
- 솔루션 빌드: 경고 0개, 오류 0개
- `git diff --check`: 공백 오류 없음, 줄 끝 CRLF 변환 경고만 표시됨

## 수동 확인 체크리스트

1. 앱을 실행했을 때 메인 창이 자동으로 뜨지 않고 트레이에 남는지 확인합니다.
2. 이미 앱이 실행 중일 때 다시 실행하면 새 인스턴스가 종료되고 기존 메인 창이 표시되는지 확인합니다.
3. 캡처 후 통합 결과창이 열리고 최신 캡처가 우측 목록에서 선택되는지 확인합니다.
4. 우측 최근 캡처 목록에서 항목을 선택하면 중앙 캔버스가 해당 이미지로 전환되는지 확인합니다.
5. 펜, 형광펜, 사각형, 화살표, 지우개, 자르기, 텍스트 도구가 동작하는지 확인합니다.
6. 편집 후 새 기록으로 적용, 복사, 파일 저장, 모두 저장, 모두 삭제가 동작하는지 확인합니다.
7. 파일 저장 picker를 취소해도 통합 결과창이 닫히지 않는지 확인합니다.
8. 캡처/녹화 수행 중 통합 결과창과 메인 창이 캡처 결과에 포함되지 않는지 확인합니다.
9. 녹화 중지 후 저장창이 최상단에 뜨고, `저장 위치 선택`의 Windows 저장 대화상자가 숨겨지지 않는지 확인합니다.
10. GIF 저장에서 팔레트 색 수 옵션과 예상 용량 변화가 동작하는지 확인합니다.

## 커밋 제외 항목

다음 항목은 Visual Studio 생성 산출물로 보여 기능 커밋에 포함하지 않습니다.

- `Backup/`
- `UpgradeLog.htm`

## 참고 파일

- `src/EzShot.App/App.xaml.cs`
- `src/EzShot.App/Services/SingleInstanceService.cs`
- `src/EzShot.App/Services/MainWindowVisibilityState.cs`
- `src/EzShot.App/Services/CaptureSelectionResult.cs`
- `src/EzShot.App/Services/ImageEditRenderService.cs`
- `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- `src/EzShot.App/Views/ImageEditorWindow.xaml`
- `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- `src/EzShot.App/Views/RecordingPage.xaml.cs`
- `src/EzShot.Core/ImageEditing/`
- `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
- `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
- `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`
- `tests/EzShot.Core.Tests/ImageEditing/`
