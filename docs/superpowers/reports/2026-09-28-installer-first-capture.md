# 첫 캡처 자동 배치 포함 설치 빌드

작성일: 2026-09-28. 설치 파일 생성 완료.

## 포함 내용과 검증 기준

[첫 캡처 자동 배치](2026-09-28-video-first-capture-auto-insert.md)를 포함한 Release x64 자체 포함 개발 빌드를 설치 파일에 사용했다. 비어 있는 타임라인에는 캡처 전체를 0초부터 배치하며 기존 편집이 있으면 목록에만 추가한다. 이전 단축키·타임라인 스냅·패널 높이 조절도 포함한다. 이번 패키징에서 제품 기능 코드는 변경하지 않았다.

개발 단계의 숨김 검사 130단계를 통과한 제품 DLL·PRI·XBF 566개를 해시로 다시 확인했다. 정식 게시 폴더와 개발 폴더의 전체 838개 파일이 동일하며 FFmpeg 라이선스·필수 기능 검사도 통과했다. 기존 Inno Setup 스크립트를 사용하고, 압축 전후 게시 파일의 동일성과 대응 소스 ZIP의 해시를 검사한다.

실행 중인 `C:\Program Files\EzShot`의 파일 587개는 보호 대상으로 기록했다. 실제 설치나 사용자 앱 종료는 수행하지 않는다. 실제 녹화·물리 입력·재부팅을 새로 검수한 결과가 아니며, 기존 이미지 반복 창 생성 문제의 미해결 범위는 [앞선 설치 보고서](2026-09-28-installer-current-build.md)를 따른다.

## 산출물

- 설치 파일: `artifacts/installer/EzShotSetup.exe`.
- 대응 소스: `artifacts/installer/EzShot-Source.zip`.
- 게시 앱: `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`.
- 설치 생성·파일 식별: `artifacts/validation/installer-first-capture-20260928/release-ready.json`.
- 전체 게시 파일 동일성: `artifacts/validation/installer-first-capture-20260928/all-product-files.json`.
- 대응 소스·설치 파일·게시 DLL·실행 중인 앱 보존: `artifacts/validation/installer-first-capture-20260928/verification.json`.

설치 EXE 크기는 141,518,935바이트이며 SHA-256은 `BABC03E9FC716FCFFE678F820569DE7C9E12810F2F58843160D65F3E25164ACB`이다. 최종 검증 결과는 위 `verification.json`에 보관한다.
