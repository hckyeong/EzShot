# 스크롤 이동 회귀 표본

이 폴더의 HTML은 검증용으로 직접 작성한 한국어 반복 문서다. 사용자 화면이나 개인정보를 포함하지 않는다. PNG 두 장은 Chrome의 독립 헤드리스 프로필에서 1300×1300 창, 기기 배율 1.5로 그렸다. 두 번째 표본은 본문을 CSS 기준 180픽셀 위로 평행 이동했다. 실제 픽셀 이동량은 270이다. 제품·설치 파일에는 포함하지 않는 검사 자료다.

수정 전 `repeated_browser_text_keeps_actual_scroll_distance`는 이동을 찾지 못해 실패했다. 작은 블록의 유일 후보는 잘못된 7픽셀 12개, 실제 270픽셀 4개였다. 넓은 연속 행 비교에서는 270픽셀이 1680행, 다른 후보는 최대 132행이었다.

긴 문서 검사는 이 HTML을 Chrome `--headless=new --disable-gpu --hide-scrollbars --window-size=1300,7500 --force-device-scale-factor=1.5 --virtual-time-budget=1000`으로 렌더한 PNG를 사용한다. 별도 `--user-data-dir`과 `--screenshot`은 저장소의 `artifacts/validation` 아래 경로로 지정한다. Windows에서는 `Start-Process -WindowStyle Hidden -Wait`로 실행한다.

생성 PNG 경로를 `EZSHOT_SCROLL_DOCUMENT` 환경 변수에 넣고 다음 검사를 수행한다.

```powershell
cargo test --locked --offline --release --manifest-path src/EzShot.RustHost/Cargo.toml --target x86_64-pc-windows-msvc browser_document_roundtrip -- --ignored --nocapture
```

이 검사는 실제 제품의 표본 판정·누적 합성 함수를 호출하고, 보통 본문과 고정 사이드바 조건 각각에서 전체 본문 픽셀을 원본과 비교한다. 휠 입력과 GDI 화면 취득은 포함하지 않는다. 실제 사용자 페이지의 UI 자동 검증을 대신했다고 주장하지 않는다.
