# Ctrl+C 편집 이미지 복사 변경

원인: Ctrl+C는 선택 주석을 내부 복사하는 CopySelected에 연결되어 있었고 전체 이미지 복사는 Ctrl+Shift+C에만 연결되어 있었다.

변경: Ctrl+C도 하단 복사 버튼과 같은 CopyCurrentEditAsync를 호출한다. 해당 경로는 진행 중 입력을 확정하고 세션의 모든 주석·효과를 합성한 PNG를 클립보드에 기록한다. 입력기 내부의 문자 복사는 보호한다. Ctrl+Shift+C의 기존 이미지 복사도 유지한다.

검증: 편집기 관련 회귀 검사 59개 통과. 실제 시스템 클립보드를 덮어쓰는 동작과 물리 키 입력은 실행하지 않았다. 사용자 화면을 활성화하지 않았다. 설치 파일은 생성하지 않는다.

실행 명령:

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-sharex-copy-image\EzShot.App.exe'
```

검사·빌드 자료: output/editor-copy-image-20260910.
