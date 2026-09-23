# 이미지 위 직접 텍스트 입력 결과

- 텍스트와 말풍선 설정의 내용 파라미터를 제거했다. 이미지 위를 눌러 입력한다.
- 새 입력은 항상 빈 내용으로 시작한다. 확정·취소 시 입력기를 비우며 기존 주석 재편집 시 원래 내용은 불러온다.
- Enter는 확정, Shift+Enter는 줄바꿈, Esc는 취소다. PreviewKeyDown에서 Enter를 처리하고 Shift+Enter와 한글 조합은 기본 입력기에 맡긴다.
- 여러 줄 렌더링은 엔진의 기존 줄바꿈 처리를 사용한다. 주석 설정을 빈 문자열로 덮어 기존 텍스트를 삭제하는 방식은 사용하지 않는다.
- Release x64 앱 게시 및 편집기 관련 검사 59개 통과. 숨김 WinUI 68개 시나리오 통과. 내용 옵션 제거·여러 줄 저장·다음 입력 초기화·기존 내용 불러오기·취소를 확인했다.
- 물리 Shift+Enter 키 입력과 실제 한글 IME 입력은 검수하지 않았다. 사용자 창을 활성화하거나 기존 앱을 종료하지 않았다.
- 검사 자료: output/editor-inline-text-20260910 및 artifacts/validation/editor-inline-text-winui-03. 초기 검사 코드의 null 선언과 줄바꿈 비교 형식을 수정한 후 최종 검사를 통과했다.
- 설치 파일은 생성하지 않았다.

실행 명령:

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-sharex-inline-text\EzShot.App.exe'
```

구현 참고: [Microsoft 키보드 이벤트](https://learn.microsoft.com/en-us/windows/apps/develop/input/keyboard-events), [Microsoft TextBox 문서](https://github.com/MicrosoftDocs/windows-dev-docs/blob/docs/hub/apps/develop/ui/controls/text-box.md).
