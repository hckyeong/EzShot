# 텍스트 확정·선택 해제·글자 경계 맞춤

Enter 확정과 Shift+Enter 줄바꿈을 유지하고 확정 후 입력창과 선택 손잡이를 해제했다. 다시 선택하여 편집하는 기능과 문자 입력기 내부의 글자 선택은 유지한다.

텍스트 경계를 입력창의 최소 너비 180/화면 배율로 만들던 경로 대신 출력 렌더러와 같은 글꼴 조판, 명시적 줄바꿈, 줄 높이와 렌더 여백으로 계산한다. 신규 생성과 기존 텍스트의 재편집 모두 내용과 경계를 한 이력으로 변경한다. 기존 텍스트 스타일은 보존한다. 말풍선 도형은 기존 크기 계산을 유지하고 선택 해제만 공통으로 적용했다.

검증: 엔진 571개·UI 관련 59개·숨김 WinUI 검사 통과. 10%·25%·100%·200%에서 글자 경계, 여러 줄과 큰 글꼴, 짧게 재편집할 때 영역 축소, 선택·손잡이 해제, 단일 실행 취소를 확인했다. 실제 물리 Enter·Shift+Enter와 한글 IME 입력은 별도 검수하지 않았다.

자료: output/editor-text-confirm-20260910 및 artifacts/validation/editor-text-confirm-winui-01.

별도 앱을 빌드했으며 기존 실행 파일과 폴더는 유지했다. 설치 파일은 생성하지 않았다.

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-text-confirm\EzShot.App.exe'
```

후속 요청: 텍스트·말풍선 선택 시 겹침 순서 버튼 네 개를 숨기고 복제·삭제만 표시하도록 변경했다. 실행 경로는 artifacts/dev/EzShot-text-actions/EzShot.App.exe이며 별도 앱 빌드로 확인한다.
