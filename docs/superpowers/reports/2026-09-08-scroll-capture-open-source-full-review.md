# 스크롤 캡처 오픈소스 전체 기능 검토

작성일: 2026-09-08

**최우선 완료 기준: 단위영역을 클릭하면 자동으로 스크롤한 내용을 이어 붙인 한 장의 PNG가 생성되고, 결과창에서 확인하고 저장할 수 있어야 한다. 현재는 PNG 결과 자체가 나오지 않으므로 핵심 기능이 미완성이다.**

이전 참고는 수집 순서·원시 이미지·종료 재확인에 치우쳤다. 비교 계산의 개선은 최종 PNG를 얻기 위한 수단이다. 이번 검토는 선택부터 결과 처리까지 포함하며, 아래 개선 방향은 최종 이미지 생성과 검증까지 완료해야 성립한다.

제품 코드·설치본은 변경하지 않았다. 외부 프로그램을 실행한 속도 비교도 아니다. 아래의 외부 동작은 소스 확인 결과이며, EzShot의 실행 수치는 앞선 원인 감사에서 측정한 값이다.

## 1. 조사 범위와 기준

검토 대상은 앞서 참고했던 세 프로젝트의 **스크롤 캡처 기능 전체 경로**다. 일반 이미지 편집기·업로더 전체 구현은 범위에서 제외하고, 스크롤 결과가 해당 기능으로 전달되는 지점까지 확인했다.

| 프로젝트 | 조사 시점 소스 | 주요 확인 경로 |
| --- | --- | --- |
| ShareX | `develop`, `df5097520dffbfa1997d6556e38a6a6fb25a9fa5` | 선택창 → 스크롤 서비스·관리자 → 입력·화면 취득 보조 함수 → 결과창 |
| Snapboard | `master`, `379651086cd7ce6eb50733925ffe4c74f006fdab` | 앱 진입 → 선택창 → 세션·테두리창 → 이미지 비교·합성 → 저장 |
| TerminalShot | `main`, `d792910b2ae7c07a68b54f13aa7616775a933f65` | 영역 선택 → 자동·수동 세션 → 입력·연속 화면 취득 → 합성 → PNG·미리보기·검증 스크립트 |

위 커밋은 조사한 브랜치 상태이며 배포판과 같다고 가정하지 않는다. 출처와 파일 해시는 [조사 자료 목록](E:/DEV/DEV_RND/EzShot/output/scroll-open-source-review-20260908/source-manifest.json)에 기록했다. 외부 파일은 연구용 `output` 하위에만 보관했고 제품 소스나 빌드 의존성에 추가하지 않았다.

## 2. 기능별 비교

### 선택·입력·촬영

| 기능 | ShareX | Snapboard | TerminalShot |
| --- | --- | --- | --- |
| 대상 선택 | 창·컨트롤 하이라이트 클릭과 사각형 드래그 지원 [선택창][sx-select] | 하이라이트 후 클릭. 자식 창이 작으면 조상·루트 사용 [선택창][sb-select] | 드래그 영역 지정 [영역 선택][ts-overlay] |
| 선택 직후 | 자동 촬영 시작 [공식 안내][sx-doc] | 선택 HWND·클릭점을 세션에 전달 [앱 진입][sb-app] | 자동 또는 수동 모드로 세션 시작 [진입 처리][ts-main] |
| 입력 위치·대상 | 선택 영역과 활성화할 창 전달 [선택 완료][sx-select] | 클릭점 아래 창으로 메시지 전송 후 일반 휠도 전송 [세션][sb-session] | 영역 중앙의 자식·루트에 메시지 전송. 매 입력마다 좌표로 재탐색 [휠 입력][ts-wheel] |
| 입력 종류 | 휠·아래 화살표·PageDown·세로 스크롤 메시지 [관리자][sx-manager] | 메시지와 일반 휠이 조건 없이 모두 실행 [세션][sb-session] | 자식 반응이 없으면 루트 입력 시험 [자동 세션][ts-session] |
| 기본 간격·이동량 | 시작·스크롤 간격 300ms, 휠 2칸. 사용자 설정 [옵션][sx-options] | 500ms 타이머, 보통 2칸 [세션][sb-session] | 자동 이동량 조절, 수동 모드 기본 380ms [세션][ts-session] |
| 맨 위 이동 | 선택 사항, 기본 꺼짐 [옵션][sx-options] | 해당 세션에 없음 [세션][sb-session] | 자동 모드는 위로 되감음 [세션][ts-session] |
| 화면 취득 | 데스크톱 GDI 복사. 선택적으로 HDR 보정 [화면 취득][sx-shot] | 화면 사각형 `CopyFromScreen`, 기본 커서 제외 [화면 취득][sb-shot] | 자동은 연속 화면 스트림, 실패 시 단발 취득 [세션][ts-session]·[취득 연결][ts-grab] |
| 자체 UI 제외 | 촬영 사각형 바깥의 통과형 테두리 [테두리창][sx-outline] | 캡처 제외 속성·다른 자체 창 숨김 [세션][sb-session] | 툴바 자리 부족 시 선택 영역 상단을 줄임 [진입 처리][ts-main] |
| 좌표·모니터 | 가상 화면 기반 선택, 테두리 배율 적용 [선택 작업][sx-tasks]·[테두리창][sx-outline] | 가상 화면 선택·WPF 배율 변환 [선택창][sb-select] | 모니터 하나 선택, 배율을 장치 픽셀로 변환 [화면 취득][ts-capture] |
| 가로·역방향 합성 | 검토 경로는 아래 방향 세로 합성 | 검토 경로는 아래 방향 세로 합성 | 수동 모드도 아래 방향 이동량만 합성 |

가로·역방향 지원 여부는 각 프로젝트의 [ShareX 관리자][sx-manager], [Snapboard 합성기][sb-stitch], [TerminalShot 합성기][ts-stitch] 기준이다. 다른 기능에서의 지원을 의미하지 않는다. 혼합 배율 모니터·원격 환경의 실제 성공 여부는 이번 소스 조사로 보증하지 않는다.

### 출력·중단·보관

| 기능 | ShareX | Snapboard | TerminalShot |
| --- | --- | --- | --- |
| 합성 시점 | 수집 중 누적 결과 갱신 [관리자][sx-manager] | 수집 종료 후 합성 [세션][sb-session] | 수집 중 새 행 보관, 종료 시 결합 [합성기][ts-stitch] |
| 끝 감지 | 직전 두 이미지의 완전 동일 비교 [이미지 비교][sx-image] | 유사 중복 누적 후 추가 큰 휠로 재확인 [세션][sb-session] | 정지 관측 3회 또는 증가 없는 관측 10회 [세션][ts-session] |
| 반복 상한 | 관리자에 명시적 프레임·픽셀 상한 없음 [관리자][sx-manager] | 타이머 360회 상한. 바이트 상한은 없음 [세션][sb-session] | 자동 400프레임, 출력 기본 40000행 [세션][ts-session]·[합성기][ts-stitch] |
| 사용자 중단 | 시작·정지 단축키, 창 활성화 시 정지 [결과창][sx-ui] | 중단 후 저장·취소 버튼 [도구창][sb-ui] | 중단 후 저장·취소, Enter·Esc [도구창][ts-ui] |
| 결과 | 성공·부분 성공·실패 표시, 미리보기 이동·복사·후속 처리 [결과창][sx-ui] | 클립보드와 저장 대화상자. PNG·JPEG [결과 처리][sb-session] | PNG 자동 저장, 선택적 복사·미리보기·편집기로 전달 [결과 처리][ts-main] |
| 수동 이음새 보정 | 조사한 스크롤 결과창에 없음 | 조사한 스크롤 결과 처리에 없음 | 조사한 스크롤 결과 처리에 없음 |
| 자원 정리 | 임시 이미지 해제, 결과는 창 종료까지 유지 [관리자][sx-manager]·[결과창][sx-ui] | 취소·합성 완료 시 프레임 해제, 창 종료 시 커서·숨긴 창 복원 [세션][sb-session] | 중단·취소 시 타이머 또는 스트림 정지 [세션][ts-session] |

수동 이음새 보정과 일반 이미지 자르기는 다른 기능이다. 또한 화면이 더 길게 만들어졌다는 사실만으로 누락·중복 없는 성공을 판단할 수 없다.

## 3. 실제 비교 알고리즘과 한계

### ShareX: 행 단위 빠른 비교와 조기 중단

누적 이미지 아래쪽과 새 프레임을 메모리에서 행 단위로 비교한다. 양옆을 제외하고, 불일치 행에서 해당 후보 검사를 끊는다. 충분한 연속 일치가 있으면 탐색을 끝낸다. 하단 동일 행을 참고해 고정 하단의 제외 폭도 조정한다. **후보마다 거대한 점수 목록을 만들고 정렬하지 않는다.**

휠을 보낸 뒤 이미 확보한 화면을 합성하므로 대상의 렌더 시간과 연산 시간이 겹친다. 설정 간격에서 합성에 쓴 시간을 뺀 나머지만 기다린다. [실행 순서][sx-manager]

다만 한 행 이상의 일치로 진행할 수 있고, 실패하면 과거 최선 위치를 재사용해 부분 성공을 반환하기도 한다. 최악의 경우 반복 탐색 비용도 남는다. 따라서 이 방식을 모든 화면에 정확한 선형 알고리즘이라고 설명할 수 없다. `GetScrollInfo`를 읽는 보조 함수는 있지만 현재 촬영 루프에서 호출하지 않는다. [구현 근거][sx-manager]

고정 요소·영상·호버 효과는 공식 문서도 실패 요인으로 설명하며, 사용자에게 영역을 좁히는 방법 등을 안내한다. EzShot의 클릭만 하는 UX에서 그대로 전제할 해결책은 아니다. [공식 제약][sx-doc]

### Snapboard: 수집 중 중복 검사, 종료 후 좁은 영역 정렬

수집 중에는 대략 64×32 격자의 색상 차이로 중복을 판단한다. 합성 시에는 새 프레임의 상단과 높이 1/3 지점에서 **각 14행·약 64열**만 비교한다. 현재 최선보다 오차가 커지면 해당 후보를 중단한다. 3840×1944에서는 후보당 최대 1792개 픽셀 표본이며 후보별 전체 정렬이 없다.

겹침은 최소 662행에서 1942행까지 찾는다. 고정된 상단을 명시적으로 제거하거나 차선 후보와의 차이를 검증하지는 않는다. 두 띠의 평균 오차가 기준을 넘으면 겹침 0으로 반환하고 새 프레임 전체를 붙인다. 결과가 만들어져도 중복 본문이 남을 수 있다. [구현 근거][sb-stitch]

### TerminalShot: 움직인 열의 행 요약값 비교

변화한 열 구간을 찾고 좁은 조각을 제외한 최대 8개 구간을 사용한다. 각 행을 해시 또는 8개 밝기 요약값으로 바꾼 뒤 이동량을 탐색한다. 구간 너비의 60% 이상이 동의하는 행을 세어 후보를 평가한다. 위쪽 12%는 비교에서 제외한다.

세로 후보 전수 탐색은 남지만, 후보마다 원본 픽셀 목록을 생성·정렬하지 않는다. 점수 차가 작은 후보에서는 작은 이동량을 선호하며, 별도의 최선·차선 분리 기준은 없다. 실제 경로는 이전 프레임을 갱신한 뒤 불일치를 반환하므로, 미확정 이동 구간을 이후 프레임과 다시 연결하지 못할 위험이 있다. 고정 사이드바를 비교에서 제외해도 출력은 전체 너비의 새 행이어서 사이드바 자체가 제거되지는 않는다. [구현 근거][ts-stitch]

## 4. 주석·설명만 믿으면 놓치는 부분

| 확인 사항 | 판단과 근거 |
| --- | --- |
| Snapboard의 대체 입력 | 실패했을 때만 다른 입력을 보내는 구조가 아니다. 양쪽에 반응하는 대상의 과도한 이동 가능성을 고려해야 한다. [세션][sb-session] |
| Snapboard의 촬영 오류 | 타이머 촬영 예외를 무시하고 다음 입력으로 진행한다. 누락 없는 결과를 보장하는 정책으로 채택할 수 없다. [세션][sb-session] |
| 창 이동 추적 | Snapboard는 같은 크기 창의 촬영 위치를 따라가지만 저장된 입력점은 그대로다. 촬영 위치 추적만으로 입력 대상 유지가 보장되지는 않는다. [세션][sb-session]·[테두리][sb-outline] |
| TerminalShot의 대기 없는 연속 처리 설명 | 실제 자동 경로는 스트림 사용 시 60ms 후 촬영하고 하단 안정 검사를 45ms 간격으로 최대 10회 수행한다. 한도까지 불안정해도 마지막 프레임을 비교에 넣는다. [세션][ts-session] |
| 연속 스트림의 품질·속도 | 캔버스로 옮겨 색상 순서를 바꾸고 IPC로 전달한다. 소스 주석의 약 20ms 수치는 이 환경에서 실측한 값이 아니다. 프레임 요청마다 새 영상 프레임 도착을 기다리는 구조도 아니다. [스트림 구현][ts-render] |
| 입력 성공의 의미 | `SendInput` 성공은 입력 스트림 삽입 결과다. `PostMessage` 성공도 대상의 실제 이동·렌더 완료를 보장하지 않는다. 둘 다 권한 수준 제약이 있다. [SendInput][ms-send]·[PostMessage][ms-post] |
| 대상 고정 | TerminalShot은 처음 구한 HWND를 세션 내내 고정하지 않고 매번 재탐색하며 전송 반환값도 검사하지 않는다. [휠 입력][ts-wheel] |

위 위험은 코드 경로에서 도출한 판단이다. 외부 프로그램에서 이번에 재현한 장애 목록이 아니다.

중단 버튼의 존재와 계산 중 즉시 취소는 구분해야 한다. ShareX는 정지 플래그를 사용하고, Snapboard의 합성 작업에는 취소 토큰이 없으며, TerminalShot의 동기 비교 중에는 다음 이벤트 처리가 지연될 수 있다. [관리자][sx-manager]·[세션][sb-session]·[합성기][ts-stitch]

## 5. 메모리·정확도·검증 범위

전체 프레임 보관, 누적 이미지 재생성, 새 행 조각 보관은 서로 다른 비용을 가진다. 따라서 “PNG 압축을 없애면 무조건 좋아진다”는 결론은 성립하지 않는다. 3840×1944의 32비트 원시 이미지 한 장은 약 28.5MiB이고, 100장을 동시에 보관하면 이미지 데이터만 약 2.78GiB다. 비교용 복사본·최종 이미지·인코더 메모리는 별도다.

이번 검토에서 필요한 검증 기준은 다음과 같다.

| 검증 항목 | 확인한 근거와 남은 범위 |
| --- | --- |
| 외부 프로젝트의 테스트 | TerminalShot에 중복·고정 상단·사이드바·스크롤바·색상 잡음 합성 검사가 있다. 이번에는 실행하지 않았다. [검증 스크립트][ts-tests] |
| 자동 전체 흐름 | TerminalShot 검사는 자체 Electron 대상 창을 생성한다. 출력 높이 2배 초과 등을 확인하지만 최종 전체 행의 누락·중복을 전부 검증하지 않는다. 일반 Chrome 실측 증거로 사용할 수 없다. [검증 스크립트][ts-tests] |
| 다른 두 프로젝트 | 조회한 트리와 관련 파일에서 스크롤 캡처 전용 자동 검증 경로는 확인하지 못했다. 테스트가 절대로 없다는 뜻은 아니다 |
| EzShot 기존 통과 결과 | 이전 700개 회귀 통과가 대형 프레임의 실제 시간 제한 통과를 보증하지 못했다. 가상 시계와 실제 CPU 처리 시간을 분리해서 봐야 한다 |
| 실제 페이지 정확도 | 반복 문단, 넓은 여백, 고정 상·하단, 영상, 느린 렌더, 지연 로딩, 중첩 스크롤을 포함한 정답 표본이 필요 |
| 실행 환경 | 3840×1944, 혼합 배율·음수 좌표, 창 이동·가림·소멸, 취소, 자원 상한 도달을 각각 구분해야 함 |

## 6. EzShot과 대조한 판단

현재 실제 경로는 [일반 단위영역 선택 후 자동 실행](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Views/CapturePage.xaml.cs:130)이다. 별도 본문 해석기는 호환 API에 남아 있지만 이 UI 흐름에서는 호출하지 않는다. 사용자가 정한 **스크롤 캡처 → 단위영역 하이라이트 → 클릭 → 해당 영역 자동스크롤·촬영 → PNG 결과**를 기준으로 판단한다.

| 영역 | 현재 EzShot | 판단 |
| --- | --- | --- |
| 선택·대상 유지 | HWND·루트·PID·경계·클릭점 보관, 입력·촬영 전후 검증 | 현재 요구에 맞는 계약을 유지할 부분 |
| 원시 화면 취득 | BGRA 직접 비교, 확정 프레임만 PNG 보관 | 이미 반영된 개선. 최신 로그의 주 병목은 아님 |
| 겹침 탐색 | 대형 화면에서도 모든 세로 후보의 겹침 행을 방문하고 후보별 점수 정렬 | 가장 먼저 해결할 확정 병목 |
| 분석 재사용 | 정지·겹침·동일 위치 안정 검사에서 특징 생성·탐색 반복 가능 | 동일 프레임에 대한 중복 비용 제거 필요 |
| 동일 위치 검사 | RGB 한 바이트 차이에도 전체 이동 탐색까지 진입 가능 | 가벼운 시간 변화 검사와 위치 정합 검사의 역할 재검토 필요 |
| 불확실성 | 차선과 차이가 부족하면 확정하지 않음 | 정답 표본 없이 기준만 낮출 근거는 없음 |
| 고정 영역 | 고정 하단 검사가 겹침 확정 이후 실행됨 | 모호함으로 반환되면 하단 0은 미검사 기본값. 고정 요소의 비교 전 분리 검토 필요 |
| 종료 | 같은 입력에서 중복 재확인, 추가 휠 뒤 재확인. `Duplicate`는 현재 완전 동일 픽셀 경로 | 움직이는 작은 요소가 남는 페이지의 종료 정책도 따로 검증해야 함 |
| 시간 제한 | 입력 10초·세션 3분. 작업 완료 후 초과 확인 | 계산 비용 개선과 비교 내부의 시간 제한 반영을 함께 검토 |
| 긴 출력 | 3000만 픽셀·높이 60000·120프레임·보관 PNG 64MiB 등 | **폭 3840에서는 픽셀 제한상 높이 최대 7812**. 긴 페이지 지원 범위가 별도 과제 |
| 실패·결과 | 정상 수집 종료 후에만 최종 합성. 그 전에 예외가 나면 결과 PNG와 결과창에 도달하지 못함 | 오류 안내만으로 끝나는 현재 구조도 수정 대상. 확정된 연속 구간의 결과 생성과 수집 종료 상태를 분리해야 함 |

근거: [입력 검증](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Services/BrowserScrollInputService.cs), [원시 촬영·합성](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Services/ScreenshotCaptureService.cs), [비교 호출](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Services/ScrollCaptureFrameAnalyzer.cs), [겹침 비교기](E:/DEV/DEV_RND/EzShot/src/EzShot.Core/Capture/ScrollCaptureOverlapDetector.cs), [수집·종료](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Services/ScrollCaptureSessionRunner.cs), [자원 상한](E:/DEV/DEV_RND/EzShot/src/EzShot.Core/Capture/ScrollCaptureLimits.cs).

사용자 최신 로그에서 겹침·이동 판정 4647.5ms와 동일 위치 검사 4458.2ms가 발생했고 입력 전체가 14504ms로 10초를 넘었다. 앞선 독립 합성 표본 측정에서는 3840×1944 겹침 검사에 약 15.45초, 계측 사본에서는 정렬에 약 87.9%를 사용했다. **현재 실패를 프로그램 간 충돌로 설명할 근거는 없고, EzShot 비교기가 자기 시간 제한을 넘긴 것은 확인됐다.** [원인 감사와 측정 자료](E:/DEV/DEV_RND/EzShot/docs/superpowers/reports/2026-09-08-scroll-capture-processing-root-cause.md)

알캡처는 공개 소스 조사 대상이 아니다. [공식 설명](https://altools.co.kr/product/ALCAPTURE)에서 스크롤 캡처 지원은 확인했지만 내부 비교 알고리즘은 확인할 수 없다. 사용자가 관측한 빠른 연속 스크롤을 목표 동작으로 삼되 특정 기술을 쓴다고 추정하지 않는다.

## 7. 참고할 원리와 우선순위

다음은 조사 결과에 따른 설계 방향이며 이번에 구현한 사항은 아니다.

### 가장 먼저 충족할 결과 계약

- **정상 완료:** 시작 위치부터 끝까지 여러 화면의 내용을 누락·중복 없이 이어 붙인 단일 PNG를 만들고 결과창에 표시한다. 사용자가 한 파일로 저장할 수 있어야 한다.
- **진행 중 결과 보존:** 확정된 프레임과 연결 정보를 누적해, 정상 종료 확인만이 최종 PNG 생성의 유일한 진입 조건이 되지 않도록 한다. 매 촬영마다 전체 PNG를 다시 인코딩해야 한다는 뜻은 아니다.
- **수집 도중 오류:** 이미 연결이 확인된 구간이 있으면 해당 구간을 한 장의 PNG로 제공하고, 일부 구간까지만 촬영됐다는 상태와 중단 사유를 함께 표시한다. 미확정 프레임을 추측해서 붙이지 않는다. 사용자 취소의 기존 의미는 별도로 유지한다.
- **완료 검수:** 실제 여러 화면 길이의 대상을 캡처한 뒤 저장된 PNG를 다시 열어 단일 파일 여부, 전체 높이, 첫·중간·마지막 내용과 이음새를 확인한다. 첫 화면 한 장만 저장되거나 부분 결과만 나오는 것은 스크롤 캡처 정상 완료로 인정하지 않는다.

따라서 현재의 `시간 초과 → 오류 메시지만 표시`를 반복하는 상태에서 완료를 선언할 수 없다. 아래 알고리즘·자원 개선은 이 결과 계약을 충족하는 전체 흐름 안에서 검증한다.

### 결과 생성을 위한 기술 과제

1. **프레임당 작은 비교 자료를 준비하고 재사용한다.** 대형 후보별 점수 배열·전체 정렬·특징 재생성을 없애는 방향부터 검증한다.
2. **빠른 후보 탐색과 최종 검증을 분리한다.** 여러 위치의 정보로 후보를 좁히고 소수 후보를 원시 픽셀로 확인한다. 반복 무늬에서 첫 일치나 가장 작은 이동량을 무조건 정답으로 삼지 않는다.
3. **비교 제외 영역과 출력 영역을 구분한다.** 고정 UI·작은 동적 영역을 비교에서 제외해도 선택한 출력 사각형을 임의로 줄이지 않는다. 고정 하단을 한 번만 출력하는 정책은 별도로 검증한다.
4. **마지막 확정 프레임과의 연결을 보존한다.** 재촬영 실패로 중간 구간이 빠졌는데 이후 프레임부터 조용히 계속 붙이는 동작을 허용하지 않는다.
5. **이동량과 간격 조절은 비교 성능을 고친 뒤 결정한다.** 한 칸의 실제 이동량도 대상·설정에 따라 달라진다. 겹침 여유와 렌더 상태를 확인한 범위에서만 더 빨리 내린다. 입력 방식 변경은 실제 이동 실패 증거가 있을 때 검토한다.
6. **대형 실제 시간·정답 이미지로 판단한다.** 전체 PNG의 행 누락·중복, 입력당 처리 시간, 순간 메모리와 누적 할당, 취소 반응을 확인한다. 4K 폭에서의 최대 페이지 길이도 별도로 정의한다.

사용자 요구의 클릭 선택 UX, 현재 위치에서 시작, 단일 자동 흐름은 유지 대상이다. 수동 스크롤 필수화·자동 맨 위 이동·툴바 때문에 영역 축소·검사 실패 무시는 이번 조사로 정당화되지 않는다.

라이선스 파일은 ShareX의 GPL 문서와 나머지 두 프로젝트의 MIT 문서를 확인했다. 이번 산출물은 동작과 원리에 대한 검토이며, 외부 코드의 복사·번역 이식이나 라이브러리 도입은 하지 않았다. 이후 구현 역시 자체 자료 구조·함수·검증 기준으로 작성하는 범위를 전제로 한다.

[sx-manager]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/ScrollingCaptureManager.cs
[sx-options]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/ScrollingCaptureOptions.cs
[sx-select]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/Presentation/RegionCapture/RegionCaptureWindow.axaml.cs
[sx-tasks]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/RegionCaptureTasks.cs
[sx-shot]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/Screenshot.cs
[sx-image]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.HelpersLib/Helpers/ImageHelpers.cs
[sx-ui]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/Presentation/ScrollingCapture/ScrollingCaptureWindow.axaml.cs
[sx-outline]: https://github.com/ShareX/ShareX/blob/df5097520dffbfa1997d6556e38a6a6fb25a9fa5/ShareX.ScreenCaptureLib/Presentation/ScrollingCapture/ScrollingCaptureRegionWindow.axaml.cs
[sx-doc]: https://getsharex.com/docs/scrolling-screenshot
[sb-select]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/ScrollingCapture/ScrollingSelectorWindow.xaml.cs
[sb-session]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/ScrollingCapture/ScrollingSessionWindow.xaml.cs
[sb-stitch]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/Helpers/ImageStitcher.cs
[sb-app]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/App.xaml.cs
[sb-shot]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/Helpers/ScreenCapture.cs
[sb-ui]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/ScrollingCapture/ScrollingSessionWindow.xaml
[sb-outline]: https://github.com/Flowdesktech/Snapboard/blob/379651086cd7ce6eb50733925ffe4c74f006fdab/Snapboard/ScrollingCapture/ScrollingTargetOutlineWindow.xaml.cs
[ts-stitch]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/main/stitch.js
[ts-session]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/main/scrollcap.js
[ts-wheel]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/main/wheel.js
[ts-grab]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/main/grab.js
[ts-render]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/renderer/grabber/grabber.js
[ts-capture]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/main/capture.js
[ts-main]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/main/main.js
[ts-overlay]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/renderer/overlay/overlay.js
[ts-ui]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/renderer/scrollctl/scrollctl.js
[ts-tests]: https://github.com/crossps/TerminalShot/blob/d792910b2ae7c07a68b54f13aa7616775a933f65/scripts/verify.js
[ms-send]: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput
[ms-post]: https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew
