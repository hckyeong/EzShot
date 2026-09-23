# 배경·효과 패널 배치 변경 결과

- 배경·효과 패널을 미리보기의 별도 오른쪽 열에 배치했다. 이미지 뷰포트는 남은 왼쪽 공간을 사용하며 패널이 이미지를 덮지 않는다.
- 패널 열기·닫기에 따른 뷰포트 크기 변경 시 기존 화면 맞춤을 사용한다. 닫힌 패널은 공간을 차지하지 않는다.
- 변경 범위는 ImageEditorWindow.xaml의 미리보기 배치다. 이미지 원본과 효과 연산은 변경하지 않았다.
- Release x64 자체 포함 앱 게시 성공. 숨김 편집기 회귀 검사 통과. 실제 전경 화면과 물리 마우스 입력 검수는 수행하지 않았다.
- 설치 파일은 생성하지 않았으며 기존 실행 폴더는 보존했다.

## 실행

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-effect-panel-layout\EzShot.App.exe'
```

## 검증 자료

- 게시 로그: `output/editor-effect-panel-layout-20260910/build.log`
- 숨김 검사 결과: `artifacts/validation/editor-effect-panel-layout/results.json`
