# 현재 수정본의 설치 파일 빌드

작성일: 2026-09-11

사용자의 설치 파일 요청에 따라 현재 작업 트리로 Release x64 자체 포함 앱과 Inno Setup 설치 파일을 생성했다. 이미지 목록 드래그 합성, 펜·도형 및 주석·강조 최적화, 선택 모드 Esc 종료까지 포함한다. 기능 코드와 설치 동작은 이번 빌드에서 변경하지 않았다.

- 설치 파일: [EzShotSetup.exe](../../../artifacts/installer/EzShotSetup.exe), 141,368,503바이트, 약 134.8MiB.
- 대응 소스: [EzShot-Source.zip](../../../artifacts/installer/EzShot-Source.zip).
- 설치 파일 SHA-256: `4500C6323E1BD77D841314B579ED2613BC981F6EDEEEBA6BBA0D18D583E8D153`.
- 실행에 필요한 .NET·Windows App SDK 런타임, FFmpeg 및 라이선스 고지를 포함한다.

설치 구성 검사 28개, FFmpeg LGPL 검증, 설치 입력 앱의 숨김 편집기 1,268단계 검사가 통과했다. 숨김 검사는 실제 게시 DLL·PRI·XBF를 복사하고 전후 해시를 확인하며, 실제 모니터·물리 키·한글 IME 검수를 대신하지 않는다.

빌드 기록은 `output/installer-20260911/build.log`, 자동 검사 자료는 같은 폴더의 `tests/`와 `smoke/`, 소스 ZIP·설치 파일·게시 DLL 및 실행 중 앱 보존의 최종 대조 결과는 `verification.json`에 기록한다. 대응 ZIP은 문서 갱신 후 다시 생성하여 현재 소스와 설치 파일을 연결한다.

실행 중인 개발 앱을 종료하거나 설치 파일을 실행하지 않았다. 이번 요청은 설치 파일 생성에 한하며 이후 설치 파일 자동 빌드를 재개하는 지침으로 확대하지 않는다.
