# 영상 목록 Delete 원본 정리

## 적용 동작

- 오른쪽 영상 캡처 목록에서 소스를 선택하고 Delete를 누르면 즉시 정리한다. 확인창과 휴지통을 사용하지 않는다.
- 앱 보관 영상은 영상 파일·연결 오디오·해당 보관 폴더와 목록 정보를 영구 삭제한다. 외부에서 가져온 영상은 목록에서만 제거한다.
- 현재 편집·실행 취소/다시 실행·보관 프로젝트·출력에서 참조하는 원본은 기존 보호 규칙을 유지한다. 삭제할 수 없는 사유는 하단 상태에 표시한다.
- 목록의 삭제 메뉴도 같은 경로를 사용하고 Delete 키를 표시한다. 삭제 후 인접 항목을 선택한다.
- 문자·숫자 입력과 메뉴 자체 키는 보호한다. Delete를 길게 눌러도 다음 원본이나 타임라인 클립이 반복 삭제되지 않는다.
- 목록 밖에서는 기존 타임라인 클립 삭제를 유지한다. 목록 삭제가 타임라인 클립 삭제로 중복 전달되지 않는다.

## 구현 범위

`VideoEditorWindow.Shortcuts.cs`에서 목록 내부 포커스를 판별하여 삭제 명령을 호출한다. `VideoEditorWindow.Library.cs`는 기존 `VideoLibraryStore.DeleteAsync`의 영구 삭제·실패 복구·사용권 검사를 재사용한다.

원본 미리보기의 준비 작업과 사용권 해제 완료를 `VideoEditorWindow.Playback.cs`에서 추적한다. 삭제할 원본의 미리보기를 종료한 뒤 준비 중인 디코더와 썸네일 사용이 끝날 때까지 기다린다. 이 동안 해당 원본의 미리보기·드래그를 다시 시작하지 않는다. 고정 지연이나 재시도 우회는 추가하지 않았다.

초기 계획의 ‘목록에서는 Delete 금지’ 규칙을 이번 사용자 요청으로 대체했다. 프레임별 백그라운드 렌더 캐시는 보류하며 이번 작업에서 구현하지 않았다.

## 검증

- 개발 앱 빌드: 경고 0개, 오류 0개.
- 저장소 단위 검사: `VideoLibraryStoreTests` 31개 통과. 파일 잠금 실패 시 복원, 외부 원본 보존, 참조·사용권 보호 포함.
- 실제 제품 DLL·XAML을 사용하는 숨김 앱 검사: 186단계 통과.
- 새 검사: 목록 자식 포커스·조합키·키 반복 보호, 열린 원본의 영상/오디오 삭제, 썸네일 사용 종료 대기, 미리보기 준비 중 삭제, 외부 파일 보존, 타임라인·이력·보관 프로젝트 보호, 미선택 입력 및 목록 재로드.
- 기존 배속·복수 선택·파형·단축키·반복 창 열기/닫기 등도 동일 실행에서 확인했다.
- 실제 사용자 보관소는 건드리지 않고 검사 전용 폴더만 사용했다. 창 활성화·물리 키보드 입력은 수행하지 않았다.

결과 파일:

- `artifacts/validation/video-list-delete/build.log`
- `artifacts/validation/video-list-delete/video-library.trx`
- `artifacts/validation/video-list-delete-ui-02/results.json`
- `artifacts/validation/video-list-delete-ui-02/execution.json`

## 실행 파일

현재 실행 중인 앱을 덮어쓰지 않도록 새 개발 폴더에 빌드했다. 기존 EzShot을 종료한 뒤 실행한다.

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-video-list-delete\EzShot.App.exe'
```

앱 DLL SHA-256: `18E9F798D5DDA0C83E0AB4B8A12A1B5818298AB114E18C18D49BBCB03B1919AF`

설치 파일 생성·기존 빌드 삭제·실제 설치는 이번 범위에 포함하지 않았다.

키 이벤트 처리 참고: [Microsoft의 WinUI 키보드 이벤트 문서](https://learn.microsoft.com/en-us/windows/apps/develop/input/keyboard-events).
