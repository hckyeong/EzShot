# EzShot Native Migration Handoff

작성일: 2026-06-26
현재 브랜치: `EzShot_SimpleVideoEditor`
목적: 현재 C# WinUI 3 기반 EzShot을 C++ 네이티브 기반으로 전환할 작업자가 기존 제품 상태, 구조, 기능 흐름, 배포 구조를 빠르게 파악하도록 정리한다.

## 먼저 볼 문서

1. [01-current-product-state.md](./01-current-product-state.md)
   현재 제품 기능, UI 상태, 사용자 흐름을 정리한다.

2. [02-architecture-map.md](./02-architecture-map.md)
   현재 C# 솔루션의 프로젝트/서비스/도메인 계층과 주요 파일 위치를 설명한다.

3. [03-feature-flows.md](./03-feature-flows.md)
   캡처, 녹화, 저장, 이미지 편집, 단축키, 설치 흐름을 실행 순서 기준으로 정리한다.

4. [04-native-cpp-migration-guide.md](./04-native-cpp-migration-guide.md)
   C++ 전환 시 유지해야 할 제품 결정, 권장 모듈 분리, Win32/FFmpeg/API 매핑, 위험 지점을 정리한다.

5. [05-deployment-and-dependencies.md](./05-deployment-and-dependencies.md)
   현재 publish/installer/FFmpeg/runtime/라이선스 구조를 정리한다.

6. [06-tests-and-known-risks.md](./06-tests-and-known-risks.md)
   현재 테스트 범위와 알려진 리스크, 네이티브 전환 시 검증 체크리스트를 정리한다.

7. [07-existing-docs-inventory.md](./07-existing-docs-inventory.md)
   기존 `docs` 폴더의 설계안/계획서/인수인계 문서가 어떤 이력과 의미를 갖는지 정리한다.

8. [08-ui-window-state-map.md](./08-ui-window-state-map.md)
   메인 창, 캡처/녹화 오버레이, 녹화 저장창, 통합 편집창의 표시 상태, topmost, ESC, picker owner 규칙을 정리한다.

## 현재 구현 요약

EzShot은 Windows 전용 화면 캡처 및 화면 녹화 도구다. 현재 구현은 C#/.NET 8, WinUI 3, Windows App SDK, 일부 WinForms/WPF 브리지, Win32 P/Invoke, FFmpeg CLI 조합으로 구성되어 있다.

핵심 기능은 다음과 같다.

- 직접 지정/영역/전체/모니터/단위영역 캡처
- 캡처 직후 클립보드 복사 및 세션 메모리 기록
- 기록창과 이미지 편집창 통합
- 펜, 형광펜, 사각형, 원형, 화살표, 픽셀 지우개, 획 지우개, 자르기, 텍스트 편집
- 영역/단위영역/전체/모니터 녹화
- 녹화 중 ESC 중지 및 빨간 점멸 사각형 오버레이
- 녹화 저장 전 미리보기, 구간 자르기, MP4/GIF 저장 옵션, 예상 용량
- 전역 단축키 설정, PrintScreen 후보 지원
- 트레이 상주, 닫기 버튼은 숨김 처리, 트레이 메뉴에서 종료
- 단일 인스턴스 실행
- Inno Setup 기반 설치 프로그램
- 폴더째 배포용 portable 산출물은 .NET 런타임, Windows App SDK app-local 파일, FFmpeg, FFmpeg 라이선스 자료를 포함한다.

## 워킹트리 주의

이 문서를 작성한 시점의 워킹트리는 이미 여러 기능 파일이 수정된 상태였다. 이 문서는 현재 파일 시스템에 보이는 코드 상태를 기준으로 작성했다. 이전 커밋 기준의 안정 릴리스 문서가 아니라, 현재 진행 중인 구현 상태에 대한 인수인계 문서다.

새 문서 외 기존 수정 파일은 건드리지 않았다.
