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

## 2026-10-01 최신 작업 트리 재게시

영상·효과 조각의 복사·잘라내기·붙여넣기, 효과 이동 예정 막대 보정과 현재 재생 시각 유지까지 포함한 작업 트리를 새 Release x64 자체 포함 폴더에 게시했다. 제품 기능 코드는 이번 패키징에서 변경하지 않았다. 실행 중인 `artifacts/dev/EzShot-video-layer-clipboard` 앱과 별도 폴더에서 작업했다.

설치 구성 검사 28개와 FFmpeg 필수 기능·동봉 고지 검사가 통과했다. 새 게시 앱을 대상으로 숨김 편집창의 조각 클립보드·단축키·이력·입력 보호와 효과 이동 안내 7조건을 확인했고 최종 12개 기록이 완료·통과 상태다. 검사기에서 사용한 게시 파일 전체 835개는 설치 입력과 같은 SHA-256임을 확인했다. 사용자 클립보드는 검사 대역으로 보호했으며 물리 입력이나 실제 설치는 수행하지 않았다.

설치 입력은 `artifacts/publish/EzShot-win-x64-portable`, 최종 설치 파일은 `artifacts/installer/EzShotSetup.exe`, 대응 소스는 `artifacts/installer/EzShot-Source.zip`이다. 이번 생성 기록은 `artifacts/validation/installer-20261001/`에 보관한다. 해당 폴더의 `release-ready.json`은 설치 EXE·게시 파일 식별을, `verification.json`은 대응 소스·현재 소스·설치 파일·게시 DLL과 실행 중인 앱 파일 보존의 최종 검증을 기록한다. 이전 설치 검증에서 미확정으로 남긴 범위는 이 후속 패키징으로 해결됐다는 뜻이 아니다.

설치 EXE 생성이 완료됐다. 크기는 141,669,028바이트이며 SHA-256은 `509C89889886913144F4E1A9011BB852B093AE5A9A0E9944FAC407D3CC80DB9C`다. 압축 전후 게시 파일 835개가 동일하다. 실행 중인 개발 앱의 바이너리·리소스 569개를 보호 대상으로 기록했으며 설치 파일을 실행하지 않았다.

## 2026-10-02 단위영역 원격 표시 수정 빌드의 설치 패키징

사용자가 단위영역 표시 정상 작동을 확인한 `artifacts/dev/EzShot-unit-region-remote`의 Release win-x64 자체 포함 빌드로 설치 파일을 생성했다. 앱을 다시 컴파일하지 않고 검증한 개발 빌드의 파일을 정식 게시 경로에 복사해 동일 버전을 패키징했다. 제품 기능 코드는 변경하지 않았다.

파란 단위영역 창의 캡처 제외 설정 제거와 선택 창 종료·합성 반영 후 촬영 처리를 포함한다. 빨간 녹화선에는 기존 캡처 제외 설정이 남아 있어 원격 화면에서 보이지 않는 상태가 유지된다. [구현·검증 보고서](2026-10-02-unit-region-remote-visibility-implementation.md)의 미검수 범위를 설치 패키징으로 해결했다고 판정하지 않는다.

- 설치 구성 검사 28개 통과, FFmpeg 필수 기능과 고지 검증 통과.
- 개발 앱과 설치 입력 전체 835개 파일의 SHA-256 일치 확인.
- 해당 제품 DLL의 앞선 검증은 관련 회귀 검사 94개·화면 밖 제품 검사 17개이며 이번에는 제품 변경이 없어 반복하지 않았다.
- 설치 입력 `EzShot.App.dll` SHA-256: `E25258C24C8347152DAFBF33519D04C5DE28DAF314C27224321C8EA3BEEF24E4`.
- 설치 파일: `artifacts/installer/EzShotSetup.exe`, 141,674,455바이트, 2026-10-02 11:16:35 생성.
- 설치 파일 SHA-256: `0F459DEEDDD5B3DD6F319FDCC50C926F645318288DBEBF1352A4C0F84AC8CAA4`.
- 대응 소스: `artifacts/installer/EzShot-Source.zip`. 현재 소스·압축 내부·설치 EXE·제품 DLL·개발 파일의 최종 대조 결과는 `artifacts/validation/installer-20261002/verification.json`에 기록한다.
- 컴파일 로그, 제품별 해시, 설치 구성 검사 결과는 `artifacts/validation/installer-20261002/`에 보관한다.

설치 EXE를 실행하거나 실행 중인 개발 앱을 종료하지 않았다. 현재 버전의 설치 패키지 생성만 수행했다.

## 2026-10-02 15:57 녹화 인코더 선택·기억 설치 빌드와 전체 산출물 정리

`EzShot-recording-encoder-memory`의 검증된 Release x64 자체 포함 제품으로 새 설치 파일을 생성했다. NVIDIA → AMD → Intel QSV → MF 소프트웨어 순차 검사, 실제 시작 성공값 영구 저장·재사용, 준비 취소와 비정상 종료 처리를 포함한다. 제품 소스는 이번 패키징에서 변경하지 않았다.

- 설치 파일: `artifacts/installer/EzShotSetup.exe`, **141,683,963바이트**, 2026-10-02 15:57:24 생성.
- 설치 파일 SHA-256: `EDAFB9CFDF5E817AE23EF208746218D445518AFACE4E71C26309A0C4FA6D45D0`.
- 대응 소스: `artifacts/installer/EzShot-Source.zip`.
- 게시 앱: `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`.
- 제품 DLL SHA-256: `14CC01D2D6D5933A465672D8CCDFD39C493557CC58878322839FD08D06A6D69C`.

설치 구성 검사 28개와 FFmpeg 구성·동봉 고지 검사를 통과했다. 최신 개발 폴더의 835개 파일을 정식 게시 폴더로 복사해 동일성을 확인한 뒤 Inno Setup으로 패키징했다. 최종 대조에서 834개는 바이트 단위로 같고, 검사 도구가 다시 작성한 FFmpeg 구성 정보 1개는 인코딩 차이만 있으며 텍스트가 같음을 확인했다. 제품 DLL과 실행 파일·리소스는 검사한 최신 개발 버전과 동일하다.

사용자의 전체 정리 요청에 따라 다음 이전 산출물을 삭제했다. 총 85개 파일·폴더 대상, 파일 17,725개, 23,688,280,217바이트(22.06 GiB)다.

- 이전 개발 폴더: `EzShot-recording-border`, `EzShot-unit-region-border`, `EzShot-unit-region-remote`.
- 누적 `artifacts/validation`, `staging`, `diagnostics`, `video-timeline-probe`, `build`와 이전 빌드 로그.
- 이전 `EzShotSetup.zip`, 교체 전 설치 EXE·대응 소스 ZIP.
- `output`의 검증 결과·로그와 `tmp`의 UI 검수 실행기·검사 스크립트.
- `src`·`tests` 프로젝트의 `bin`·`obj` 중간 산출물.

실행 중인 최신 개발 폴더 `artifacts/dev/EzShot-recording-encoder-memory`는 유지했으며 앱을 종료하지 않았다. 최신 정식 게시 폴더·설치 EXE·대응 소스 ZIP, 빌드 도구 체인, 소스·테스트 코드·문서와 로고 제작 결과물은 보존했다. 사용자 캡처·영상 작업 저장소와 설정에는 접근하거나 삭제하지 않았다. 소스 ZIP은 위 정리·문서 갱신 이후 새로 생성하며 내부 설치·제품·소스 해시를 대조한다.

과거 보고서의 `artifacts/validation`·`output`·이전 개발 폴더 경로는 이번 정리로 더 이상 존재하지 않는다. 과거 결과의 요약은 해당 보고서에 유지한다. 실제 설치는 실행하지 않았으며, Intel 문제 PC의 실녹화·오디오 동기화 등의 미검수 범위는 [인코더 구현 보고서](2026-10-02-recording-encoder-selection-memory.md)와 같다.
