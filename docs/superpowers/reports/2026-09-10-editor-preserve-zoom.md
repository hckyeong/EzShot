# 편집 배율 유지 변경 결과

- 원인: 도구 옵션 영역의 높이가 바뀌면 EditorScrollViewer_SizeChanged에서 자동 화면 맞춤을 호출했다. 선택 전환·확정에도 사용자 배율이 초기화되는 경로였다.
- 수정: 표시 영역 크기 변경에서는 정보만 갱신한다. 새 이미지 로딩과 화면 맞춤 버튼은 기존 맞춤 동작을 유지한다. 배경·효과 패널은 별도 열을 유지하면서 열기·닫기에 따른 배율 초기화를 하지 않는다.
- Release x64 별도 앱 게시 성공. 숨김 편집기 회귀 검사 통과. 75%에서 텍스트 확정과 선택 모드 전환 후 배율 유지를 추가 검증했다.
- 실제 전경 화면과 물리 키 입력 검수는 수행하지 않았다. 설치 파일은 생성하지 않고 기존 앱 폴더는 보존했다.

## 실행

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-preserve-zoom\EzShot.App.exe'
```

## 검증 자료

- 게시 로그: `output/editor-preserve-zoom-20260910/build.log`
- 숨김 검사 결과: `artifacts/validation/editor-preserve-zoom/results.json`
