# 최신 영상 편집 설치 파일 빌드

작성일: 2026-09-28

## 포함 범위

현재 작업 트리의 Release x64 자체 포함 앱을 설치 EXE로 생성했다. 9월 25일 설치본 이후의 미리보기·타임라인 높이 조절, 재생 선·자르기 시간 스냅, 기본 영상 편집 단축키를 포함한다. 이전 다중 영상·이미지 편집 변경도 함께 포함하며 제품 기능 코드는 이번 빌드에서 수정하지 않았다.

## 절차와 검증

- 기존 portable 게시 프로필과 .NET 10 SDK 10.0.401을 사용해 별도 스테이징 폴더에 게시했다.
- FFmpeg 구성과 라이선스를 검증하고 설치 파일에 포함했다.
- 설치 구성 단위 검사 28개 통과.
- 설치에 넣을 새 제품으로 숨김 영상 편집기 검사 125단계를 통과했다. 사용자 화면을 활성화하거나 실제 입력을 보내지 않았다.
- 검증 제품의 DLL·PRI·XBF 566개가 정식 게시 경로에서도 동일한 해시임을 확인했다.
- 기존 Inno Setup 스크립트로 설치 파일을 생성했다. 대응 소스 ZIP에는 설치 EXE·제품 DLL 해시와 소스별 해시를 함께 기록하며, 최종 일치 검사 결과는 아래 검증 기록에 보관한다.
- 실제 설치와 사용자 앱 강제 종료는 실행하지 않았다.

이번 검증은 9월 25일 [설치 빌드 보고서](2026-09-25-installer-build-cleanup.md)의 이미지 반복 창 생성 메모리 부족 문제를 수정하거나 해소를 확인하는 작업이 아니다. 기존 미해결 사항은 유지한다. 실제 설치, 물리 키보드·마우스, Windows 재부팅은 이번 검수 범위에서 제외한다.

## 배포 경로

- 설치 EXE: `artifacts/installer/EzShotSetup.exe`.
- 대응 소스: `artifacts/installer/EzShot-Source.zip`.
- 게시 앱: `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`.
- 빌드·검증 기록: `artifacts/validation/installer-20260928/`.

## 설치 파일 식별과 검증 기록

- 파일 크기: 141,538,987바이트.
- SHA-256: `E91FF9AF133B1AC53B602539EB5F94594C312F9D71228F0DECEC9050B3B9AF50`.
- 설치 생성·게시 파일 동일성: `artifacts/validation/installer-20260928/release-ready.json`.
- 숨김 영상 편집기 결과: `artifacts/validation/installer-20260928/video/results.json`.
- 소스 ZIP·현재 소스·게시 DLL·설치 EXE 최종 일치 검사: `artifacts/validation/installer-20260928/verification.json`.
