# 텍스트 기본 글꼴과 굵기 변경 결과

- 굵게 보인 원인은 같은 색으로 그려지는 기본 4px 텍스트 외곽선이었다. 새 텍스트는 외곽선 0과 일반 굵기를 사용한다.
- 기본 글꼴은 이 PC에 설치된 Noto Sans KR로 변경했다. 텍스트·말풍선 옵션과 인라인 입력기에 적용했다. 글꼴 파일은 별도 번들하지 않았다.
- 기존 텍스트의 굵기와 외곽선은 색상 등 속성을 편집해도 보존한다. 말풍선 도형 테두리는 유지한다.
- 엔진 검사 533개 통과. Release x64 자체 포함 앱 게시 완료. 숨김 WinUI 검사를 통과했다. 실제 물리 입력·한글 조합의 전경 검수는 수행하지 않았다.
- 검사 자료: output/editor-text-font-20260910 및 artifacts/validation/editor-text-font-winui-01.
- 설치 파일과 소스 ZIP은 생성하지 않았다.

실행 명령:

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-sharex-text-font\EzShot.App.exe'
```
