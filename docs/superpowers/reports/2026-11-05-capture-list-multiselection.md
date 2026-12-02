# 사진·영상 캡처 목록 복수 선택

## 적용 내용

- 사진 최근 캡처 목록과 영상 캡처 목록에서 Ctrl 클릭으로 선택 추가·해제, Shift 클릭으로 범위 선택, Ctrl+A로 전체 선택을 지원한다.
- 사진은 처음 표시한 항목도 Shift 범위 기준점으로 설정한다. 마우스를 누른 시점의 조합키를 보관하여 클릭을 마치기 전에 키를 떼어도 선택 의도를 유지한다.
- Ctrl·Shift 선택은 편집 대상을 전환하지 않는다. 사진에서 Ctrl 선택 해제 후 한 항목만 남는 경우도 동일하다.
- 영상 목록은 WinUI의 `Extended` 선택 모드를 사용한다. 전체 목록을 지우고 재구성하던 갱신을 항목 추가·제거·이동으로 바꿔 기존 항목과 복수 선택을 유지한다.
- 영상 목록 Delete와 삭제 메뉴는 요청 시점의 선택 묶음을 처리한다. 미선택 항목, 편집·실행 취소·보관 프로젝트의 원본 보호와 외부 파일 보존 규칙을 유지한다. 경로가 끊긴 항목은 목록에서만 제거한다.
- 사진의 선택 묶음 복사와 내부·외부 드래그 동작은 유지한다. 영상의 기존 단일 소스 드래그·추가 동작은 이번 변경 범위에 포함하지 않는다.

확장 선택 동작은 [Microsoft의 목록 선택 모드 문서](https://learn.microsoft.com/en-us/windows/uwp/controls-and-patterns/listview-and-gridview)를 확인했다.

## 검증

- Release 휴대용 앱 빌드 성공.
- 실제 제품 DLL·XAML을 사용하는 숨김 이미지 편집기 검사 12단계 통과. 초기 Shift 기준점, Ctrl 선택 해제 시 편집 대상 유지, Ctrl+Shift 범위 추가, 갱신 후 선택 유지, 복수 삭제·PNG 전송·내부 드롭 포함.
- 숨김 영상 편집기 검사 9단계 통과. 확장 선택 모드, Ctrl+A, 목록 갱신 후 선택 유지, 복수 삭제·누락 항목 제거·외부 파일 보존·사용 중 원본 보호 및 기존 Delete 회귀 검사 포함.
- 검사 전용 작업 폴더를 사용했다. 사용자의 실제 목록·클립보드·설치본은 변경하지 않았다.
- 실제 마우스·키보드 입력과 전경 창 조작은 수행하지 않았다. 숨김 검사는 선택 처리기와 실제 목록 상태를 검증하며 물리 Ctrl·Shift 클릭의 종단 검사를 대신하지 않는다.

결과 파일:

- `artifacts/validation/capture-multiselect-image-01/results.json`
- `artifacts/validation/capture-multiselect-video-02/results.json`

개발 실행 파일: `artifacts/dev/EzShot-capture-multiselect/EzShot.App.exe`

제품 DLL SHA-256: `8BD9DE0241AEEE9E200BEC7D41394D2750AB44063F2E84CA7688EC302424EF4D`

설치 파일 생성·설치본 교체·이전 빌드 정리·커밋·푸시는 수행하지 않았다.
