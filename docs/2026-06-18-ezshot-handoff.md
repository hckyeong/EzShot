# EzShot 인수인계

## 현재 상태

- 작성일: 2026-06-18
- 브랜치: `codex-capture-overlay-snapshot-removal`
- 직전 커밋: `d67c06c feat: improve capture history preview`
- 이번 커밋 범위: 캡처/녹화 주요 UI 정리, 독립 창 전환, 기록/저장 창 동작, 단축키 안정화, 창 드래그 안정화, 기본 창 크기 조정

## 주요 변경 사항

1. 메인 창
   - 좌측 내비게이션은 아이콘 전용 접힌 상태를 기본으로 유지합니다.
   - 기본 창 크기를 `540x435`로 조정해 캡처 화면에서 가로 스크롤이 뜨지 않도록 했습니다.

2. 캡처 기록 창
   - 메인 창에 종속된 다이얼로그가 아니라 독립 `Window`로 동작합니다.
   - 네이티브 타이틀 바는 숨겨져 있고 `Esc`로 닫을 수 있습니다.
   - 캡처 또는 녹화 수행 중에는 기록 창을 자동으로 숨겼다가 복원합니다.
   - 최근 캡처를 기본 선택하고, 미리보기는 마우스 휠 확대/축소와 드래그 이동을 지원합니다.

3. 녹화 저장 창
   - 독립 `Window`로 동작하며, 메인 창 크기에 잘리지 않습니다.
   - 네이티브 타이틀 바는 숨겨져 있고 `Esc`로 닫을 수 있습니다.
   - 미리보기는 고정 크기 뷰포트 안에서 `Stretch=Uniform`으로 재생해 비율이 맞지 않으면 검은 여백을 사용합니다.
   - 저장 품질은 저장 직전에 해상도 배율, FPS, 비트레이트를 수동으로 고르는 구조입니다.

4. 창 드래그
   - 기존 수동 포인터 추적 방식은 제거했습니다.
   - `WindowDragMoveController`가 Windows App SDK의 `InputNonClientPointerSource`를 사용해 빈 배경을 캡션 영역으로 등록합니다.
   - 버튼, 콤보박스, 슬라이더, 스크롤, 미리보기 영역은 `Passthrough` 영역으로 등록해 조작 가능하게 유지합니다.

5. 단축키 안정화
   - 전역 단축키 실행 중 예외가 UI 스레드 밖으로 전파되어 앱이 종료되지 않도록 막았습니다.
   - 기록 창이 열려 있어도 단축키가 메인 윈도우 명령 라우팅을 통해 동작하도록 유지합니다.

## 검증 결과

아래 명령으로 확인했습니다.

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
git diff --check
```

결과:

- Core 테스트: 146개 통과
- Infrastructure 테스트: 44개 통과
- 솔루션 빌드: 경고 0개, 오류 0개
- `git diff --check`: 공백 오류 없음, 줄 끝 CRLF 변환 경고만 표시됨

## 수동 확인 체크리스트

1. 앱 실행 후 캡처 화면에서 하단 가로 스크롤이 보이지 않는지 확인합니다.
2. 캡처 후 기록 창이 독립 창으로 열리고 `Esc`로 닫히는지 확인합니다.
3. 기록 창 미리보기에서 휠 확대/축소와 드래그 이동이 미리보기 영역 밖으로 침범하지 않는지 확인합니다.
4. 녹화 저장 창에서 빈 배경을 드래그해 창이 이동하는지 확인합니다.
5. 녹화 저장 창에서 미리보기 재생바가 잘리지 않고, `Esc`로 닫히는지 확인합니다.
6. 설정한 전역 단축키로 같은 캡처를 반복 실행해도 앱이 종료되지 않는지 확인합니다.
7. 영역 녹화 중 `Esc`로 녹화가 중지되고 저장 창이 뜨는지 확인합니다.

## 커밋 제외 항목

다음 항목은 Visual Studio 생성 산출물로 보여 이번 커밋에 포함하지 않습니다.

- `Backup/`
- `UpgradeLog.htm`

## 참고 파일

- `src/EzShot.App/Services/WindowDragMoveController.cs`
- `src/EzShot.App/Views/CaptureHistoryDialog.xaml`
- `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- `src/EzShot.App/MainWindow.xaml.cs`
- `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
- `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- `tests/EzShot.Core.Tests/App/MainWindowLayoutTests.cs`
