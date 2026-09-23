# 편집기 색상 스포이드

작성일: 2026-09-14

## 사용 방법과 범위

- 펜·도형·텍스트 등 도구의 색상 선택기 옆에 **스포이드** 버튼을 추가했다.
- 배경색·그라데이션 보조 색상의 색상 선택창, 색상 매개변수가 있는 효과 설정에도 같은 버튼을 추가했다.
- 버튼을 누른 뒤 편집 이미지의 픽셀을 클릭하면 해당 입력기에 색상을 전달한다. 이동 중 상태 표시줄에 투명도를 포함한 색상값을 보여 준다.
- Esc 또는 오른쪽 클릭으로 취소한다. Esc를 길게 눌러도 추출 취소가 편집창 종료로 이어지지 않는다.
- 선택한 주석이 있으면 그 주석의 색상도 바뀌며 기존 실행 취소 이력으로 복원한다. 선택이 없으면 이후 그리기의 색상을 변경한다.
- 편집 이미지와 효과 미리보기에서 추출한다. 다른 앱이나 모니터 전체를 대상으로 하는 화면 스포이드는 포함하지 않는다.

## 구현

`ImageEditorWindow.Eyedropper.cs`가 색상 입력기 연결, 추출 시작·확정·취소, 키 처리와 픽셀 읽기를 담당한다. `EyedropperLayer`는 추출 중 이미지의 클릭을 받아 기존 그리기로 전달하지 않고 십자 커서를 표시한다. 커서는 추출을 끝내거나 계층을 언로드할 때 해제한다.

현재 표시된 `WriteableBitmap`의 BGRA32 픽셀 버퍼에서 한 픽셀, 4바이트만 읽는다. 마우스를 움직일 때 전체 이미지를 복사·합성하거나 PNG로 변환하지 않는다. 이미지 내부 좌표와 실제 표시 크기로 원래 픽셀 위치를 계산하므로 배율과 스크롤을 반영한다. 반투명 픽셀은 미리 곱한 알파를 되돌린다. 완전 투명 픽셀에서 보존되지 않는 RGB는 0으로 처리한다.

색상은 기존 콤보박스와 `ColorPicker.ColorChanged` 경로에 전달한다. 엔진의 색상 적용이나 실행 취소 처리를 복제하지 않는다. 편집 대상·세션 버전이 바뀌면 이전 추출을 적용하지 않으며 도구 전환, 기록 교체, 효과 설정 교체·닫기·적용 시 추출과 예약 콜백을 정리한다.

## 검증

- 개발 앱 Release 게시 빌드 성공.
- 편집기 UI 관련 자동 검사 42개 통과.
- 숨김 WinUI 검사에 배율 0.1·0.25·1·2배, 스크롤 좌표, 경계 밖 입력, 반투명 픽셀, 확정 주석의 합성 색상, 선택 주석의 단일 실행 취소, 다음 펜 색상, 배경·보조·효과 색상, 취소·기록 교체·실제 Esc 키 반복 검사를 추가했다.
- 최종 제품으로 분리 실행한 스포이드 4개 시나리오·21단계 통과: `eyedropper-final/results.json`.
- 같은 제품의 기존 Esc 실제 키 입력 6개 시나리오 통과: `escape-final/results.json`.
- 각 숨김 검사는 제품 DLL·PRI·XBF 565개 파일의 원본/검사 복사본 해시 일치를 확인했다.

전체 검사 이력: `check-1`에서 스포이드 검사는 통과했으나 후반의 새 편집창 제목 표시줄 생성에서 자원 부족 예외가 발생했다. `final` 실행은 기존 선택 속성 컨트롤에 포커스를 주는 단계에서 실패했다. 전체 회귀 검사의 성공을 주장하지 않으며 신규 동작과 Esc 검사를 새 프로세스로 분리해 확인한다. 제품 제목 표시줄이나 포커스 로직에 추측성 수정을 하지 않았다.

숨김 창에 마우스 메시지를 보내 실제 포인터 이벤트까지 검증하려던 `check-2` 시도는 이벤트가 전달되지 않아 중단했다. 해당 방식은 유효한 자동 검사로 포함하지 않았다. 실제 물리 클릭, 색상 팝업의 화면 표시와 모니터 DPI별 시각 검수는 미실시다. 사용자 화면과 실행 중인 설치 앱을 조작하지 않았다.

결과와 빌드 로그: `output/eyedropper-20260914/`. 검사 실행 시 `EZSHOT_EDITOR_SMOKE_CASE_PREFIX`를 지정하면 해당 접두어의 시나리오만 실행하며 결과 JSON에도 검사 범위를 기록한다. 미지정 시 기존 전체 검사를 수행한다.

## 개발 실행 파일

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-eyedropper\EzShot.App.exe'
```

이번 변경은 별도 개발 실행 파일에만 포함된다. 설치 파일 `artifacts/installer/EzShotSetup.exe`와 배포용 앱은 이전의 이미지 전환 자동 확정·Esc 수정 버전을 유지한다. 설치 파일은 사용자 요청 시 갱신한다.

검증한 개발 앱 DLL SHA-256: `08830BA5DE72086EF4C9ECE8463E91E1AFBD001332CCAAD026E7B9154BFA1E24`.

유지한 설치 파일 SHA-256: `18995BCABACB16F73F04797D0FC3FA364A77703CD93FAE0F10177D03E65EAFFC`.

## 참고

- [Microsoft 색상 선택기 안내](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/color-picker)
- [픽셀 버퍼와 BGRA 접근](https://learn.microsoft.com/en-us/uwp/api/windows.ui.xaml.media.imaging.writeablebitmap.pixelbuffer)
- [InputSystemCursor 수명과 해제](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.input.inputsystemcursor)
