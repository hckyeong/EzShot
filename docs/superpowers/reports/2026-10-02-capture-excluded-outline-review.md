# 녹화 안내 테두리의 캡처 제외와 원격 화면 표시 검토

작성일: 2026-10-02

화면에서 녹화 영역을 확인하면서 결과 영상에는 안내 테두리를 남기지 않는 요구를 검토했다. 사용자는 현재 화면을 Parsec 또는 원격 데스크톱으로 보고 있다고 답했다. 이 조건에서는 EzShot 녹화와 원격 화면 전송을 함께 고려해야 한다.

Windows의 `WDA_EXCLUDEFROMCAPTURE`는 실제 모니터에 창을 표시하면서 지원하는 캡처 경로에서 제외하는 기능이다. 적용 대상은 창이며, 제외할 녹화 프로그램을 지정하는 매개변수는 없다. 따라서 안내 창이 원격 화면 전송에서도 빠지는 설명이 현재 현상과 가장 잘 맞는다. 다만 호스트 모니터와 녹화 파일을 함께 비교하지 않았으므로 사용자 환경에서 원인을 확정한 재현 결과는 아니다. [Microsoft 공식 문서](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity)

## EzShot의 현재 구현과 검증 범위

`src/EzShot.App/Overlays/RecordingOverlayWindow.xaml.cs`는 별도 창에 빨간 안내 테두리를 그린다. 창 경계는 녹화 영역과 같고, 중앙을 네이티브 창 영역에서 빼서 안쪽 6픽셀만 표시한다. 창 표시 전에 `SetWindowDisplayAffinity(hwnd, 0x11)`를 호출한다. 단위영역 선택 창도 같은 제외 속성을 사용한다.

`src/EzShot.App/Views/RecordingPage.xaml.cs`는 안내 창을 표시한 뒤 녹화를 시작한다. `src/EzShot.Core/Recording/RealtimeRecordingFfmpegArgsBuilder.cs`의 입력은 FFmpeg `-f gdigrab -i desktop`이다. 안내 창을 녹화 시작 시 숨기도록 추가한 흐름은 없다.

기존 숨김 제품 창 검사에서는 운영체제의 제외 속성 `0x11`, 창 경계, 중앙이 비어 있는 테두리 영역을 확인했다. 화면 밖 검사였으므로 실제 모니터의 빨간 픽셀 표시와 녹화 결과의 픽셀 제외 여부는 입증하지 않았다. 원격 전송까지 구분한 검증도 아니다. [기존 검증 기록](2026-10-02-recording-border-inside-capture-exclusion.md)

## 원격 화면에서 사라질 수 있는 이유

Parsec 공식 기술 설명은 데스크톱 프레임을 캡처하고 인코딩한 뒤 전송하여 클라이언트에서 표시하는 구조를 설명한다. 해당 글은 Windows Desktop Duplication API 사용을 설명하는 기술 자료다. 사용자 설치 버전의 모든 캡처 경로를 증명하는 자료로 취급하지 않는다. [Parsec 공식 기술 설명](https://parsec.app/blog/description-of-parsec-technology-b2738dcc3842)

이 구조와 Windows 캡처 제외 동작을 함께 보면 호스트 모니터에 표시된 테두리가 원격 클라이언트에 전달되는 프레임에는 빠질 수 있다. 이는 자료와 사용자 답변에 근거한 추론이다. 속성 해제 후 원격 화면에 다시 나타나는지 확인하면 이 가설을 구분할 수 있다. 해제한 상태에서는 EzShot 녹화에도 안내 창이 들어갈 수 있으므로 최종 해결책으로 바로 적용해서는 안 된다.

## 다른 프로그램의 실제 방식

| 프로그램 | 공식 소스에서 확인한 방식 | 이번 요구와의 관계 |
| --- | --- | --- |
| ShareX | `ScreenRecordForm`은 촬영 사각형을 바깥으로 1픽셀 확장하고 중앙을 창 영역에서 뺀다. 촬영 영역은 창 위치에서 다시 1픽셀 안쪽으로 계산한다. | 부분 녹화에서 촬영 영역 바깥의 테두리를 표시할 수 있다. 전체 모니터 촬영에서는 테두리가 모니터 밖으로 나가는 한계가 있다. [공식 소스](https://github.com/ShareX/ShareX/blob/master/ShareX.ScreenCaptureLib/Forms/ScreenRecordForm.cs) |
| OBS Studio | 30.2.3의 `SetDisplayAffinity`는 자체 창 숨김 설정에 따라 `WDA_EXCLUDEFROMCAPTURE` 또는 `WDA_NONE`을 적용한다. 조사 시점의 `master` 설정 코드도 `HideOBSWindowsFromCapture`와 표시된 창에 대한 `SetDisplayAffinity` 호출을 유지한다. | OBS 자체 창의 제외 사례다. 빨간 녹화 영역 표시와 동일한 UI라는 뜻은 아니다. 같은 창 속성은 원격 캡처에도 영향을 줄 수 있다. [API 구현](https://github.com/obsproject/obs-studio/blob/30.2.3/UI/window-basic-main.cpp), [현재 설정 코드](https://github.com/obsproject/obs-studio/blob/master/frontend/settings/OBSBasicSettings.cpp) |
| FFmpeg | `gdigrab` 자체 영역 표시도 경계를 바깥으로 3픽셀 확장하고 중앙을 비우는 창이다. 데스크톱 취득은 `BitBlt`의 `SRCCOPY \| CAPTUREBLT`를 사용한다. | 현재 공개 입력 옵션에는 특정 안내 창을 지정해 제외하는 옵션이 없다. `show_region`도 모니터 경계에서 안쪽 표시를 해결하지 않는다. [공식 소스](https://github.com/FFmpeg/FFmpeg/blob/master/libavdevice/gdigrab.c) |

## 가능한 방향과 제약

| 방향 | 판단 |
| --- | --- |
| 현재 캡처 제외 속성 유지 | 실제 모니터 표시와 녹화 결과를 분리하는 공식 방식이다. 원격 화면에서도 테두리가 빠질 수 있어 원격 사용자의 영역 확인까지 충족한다고 할 수 없다. |
| 부분 녹화에서 테두리를 영역 바깥에 표시 | 원격 화면에는 표시하고 녹화 사각형에서 제외하는 구조를 만들 수 있다. 모니터 전체 촬영과 화면 끝에 붙은 영역에는 바깥 공간이 부족하다. |
| 대상 창을 직접 캡처 | 별도 안내 창을 원격 화면에 표시하면서 대상 창 프레임을 녹화하는 설계가 가능하다. 여러 창과 바탕화면을 포함한 전체 모니터 촬영을 그대로 대체하지 않는다. |
| 전체 화면에서 EzShot 안내 창만 제외하는 캡처 경로 검토 | 원격 화면 표시와 전체 화면 녹화를 함께 보존하는 목표다. 현재 `gdigrab` 옵션만으로 제공되지 않으며 특정 창을 제외한 화면 취득의 정확성과 성능을 먼저 검증해야 한다. |

Windows Graphics Capture는 디스플레이 또는 대상 창의 프레임 취득을 제공하므로 창 캡처 대안을 검토할 수 있다. 모니터 캡처로 API만 변경한다고 제외 범위를 EzShot 녹화에만 한정할 수 있는 것은 아니다. [Microsoft 화면 캡처 문서](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture)

`CAPTUREBLT`는 겹쳐진 레이어 창을 결과에 포함하는 옵션이다. 이를 빼는 실험은 레이어 안내 창의 제외 가능성을 확인하는 후보지만 특정 창만 선택하는 옵션은 아니다. 다른 앱의 레이어 창 누락과 현재 WinUI 표시 창 및 Windows 합성 경로를 검증해야 한다. 프로덕션 수정안으로 바로 채택하지 않는다. [Microsoft BitBlt 문서](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/nf-wingdi-bitblt)

매 프레임 촬영 전에 테두리를 숨겼다 다시 표시하는 방식은 별도의 원격 캡처와 시점을 맞출 수 없고 깜빡임이 생길 수 있어 권장하지 않는다. 촬영 뒤 테두리 픽셀을 검게 덮거나 주변 픽셀로 채우는 방식도 가려진 실제 원본을 복원하지 못한다.

## 다음 검증 기준

제품 수정 전에 같은 표시 창의 제외 속성 적용 전후를 비교한다. 호스트 실제 모니터, 원격 화면, EzShot 녹화 파일의 표시를 별도로 기록한다. 원격 화면 자체의 캡처만으로 호스트 모니터의 표시 여부를 판정하지 않는다.

원격 화면에서만 사라지고 속성 해제 후 다시 나타나면 창 속성의 범위로 설명할 수 있다. 실제 모니터에서도 사라지면 WinUI 표시와 창 영역, 합성 경로를 별도로 조사해야 한다. 전체 화면 녹화를 유지해야 하는 경우에는 선택적인 창 제외가 가능한 캡처 경로를 검증한 뒤 구현 계획을 정한다. 이번 검토에서 제품 코드와 빌드 산출물은 변경하지 않았다.

## 단위영역 파란 테두리 추가 확인

사용자가 원격 화면에서 단위영역의 파란 테두리도 전혀 보이지 않는다고 답했다. 실행 중인 앱 경로는 `artifacts/dev/EzShot-unit-region-border/EzShot.App.exe`로 확인했다. 이전 설치본을 실행해서 생기는 차이로 설명할 근거는 없다.

`UnitRegionSelectionWindow.ConfigureWindow()`도 최초 표시 전에 `ExcludeFromCapture()`를 호출한다. 후보 경계는 `RenderCandidateBounds()`에서 배치하고 XAML 사각형을 `Visibility.Visible`로 변경하지만, 같은 창에 적용된 `0x11` 속성 때문에 지원하는 원격 캡처에서는 제외될 수 있다. 이전 검사에서 확인한 사각형의 표시 속성과 크기는 원격 화면에 파란 픽셀이 실제로 표시된다는 증명이 아니었다.

선택 창은 `RequestClose()`에서 닫고 `UnitRegionSelectionWindow_Closed()`에서 선택 작업의 결과를 완료한다. 일반 단위영역 이미지 캡처는 이 작업을 기다린 뒤 `CaptureAndStoreAsync()`를 호출한다. 단위영역 녹화와 스크롤 캡처도 선택 결과를 받은 뒤 촬영을 시작한다. 따라서 선택 중에만 존재하는 파란 안내 창은 촬영 전 종료 흐름을 이용해 제외하는 방향을 검토할 수 있다. 녹화 중 계속 표시되는 빨간 창의 처리와 구분할 이유가 코드에서 확인됐다.

수정 후보는 단위영역 선택 창의 캡처 제외 속성을 제거하고 현재의 안쪽 배치를 유지하는 것이다. 적용 전에는 창 종료 후 화면 합성 반영까지 완료되어 첫 촬영에 파란선이 남지 않는지 검증해야 한다. 실제 창 목록을 읽은 시점에는 선택 창이 열려 있지 않아 현재 세션의 속성 적용 전후 화면 비교는 수행하지 않았다. 앱 활성화, 입력 전송 및 창 이동은 하지 않았다. 이번 추가 확인에서도 제품 코드는 수정하지 않았다.
