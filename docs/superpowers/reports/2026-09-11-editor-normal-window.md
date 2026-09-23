# 편집창 일반 창 순서 적용

매번 새 캡처 결과를 표시하는 OpenOrActivateAsync 경로에서 기존 편집창도 활성화하고 앞으로 가져온다. HWND_TOPMOST 지정은 제거하여 이후 다른 창을 선택하면 편집창 뒤로 가려질 수 있다. 대화상자 종료 후에도 항상 위 상태를 복원하지 않는다. 일반 캡처와 스크롤 캡처 모두 해당 경로를 호출하는 것을 확인했다.

Release x64 앱 게시 및 편집창 관련 검사 43개 통과. 물리 입력과 전경 전환 검수는 수행하지 않았다. 설치 파일은 이번 변경으로 갱신하지 않았다.

실행 파일: `artifacts/dev/EzShot-normal-window/EzShot.App.exe`
검사 결과: `output/editor-normal-window-20260911/editor.trx`
