# Tauri 2 화면 이전

Tauri 2와 HTML 화면이 기존 WinUI 화면 기술을 대체한다. 캡처·녹화·편집·설정 화면의 배치, 문구, 단축키와 주요 사용자 흐름을 기존 화면에서 확인한다.

- 화면은 TypeScript와 DOM으로 구현한다. Rust 미디어 엔진과 ShareX 이미지 편집, Skia·HarfBuzz는 기존 구현을 연결한다. ShareX 실행에 필요한 .NET 코드는 WinUI와 Windows Desktop 참조가 없는 콘솔 호스트가 담당한다.
- Tauri가 호스트 하나를 시작하고 종료한다. 제어 요청에는 JSON을 사용하고 프레임과 오디오 바이트는 길이를 검증하는 바이너리 프레임으로 전송한다. 작업 취소와 창별 정리를 명시하며 렌더링은 화면 스레드에서 분리한다.
- 사용자별 설정의 ACL, 원자 저장, 미래 스키마 보호를 기존 저장기에 연결한다. 시험판의 영상 작업 폴더는 기존 제품 설정과 충돌하지 않게 새 실행 폴더의 사용자별 Workspace에 둔다. 기존 Windows 부팅별 정리 정책과 별도 검사 저장 위치를 사용한다.
- 캡처·녹화·설정, 이미지 편집, 영상 편집의 구현과 검증 범위를 각각 확인한다. 미구현 동작과 실행 검증을 하지 않은 범위를 결과에 기록한다.
- 기존 테스트 실행 파일과 설정은 보존한다. 빌드는 별도 Tauri 포터블 폴더에만 게시하고 자동 창 실행 없이 빌드와 호스트 프로토콜을 검증한다.


## 독립 테스트 빌드

저장소 루트에서 아래 명령을 실행한다. Windows x64 SDK, 저장소에 준비한 Rust·.NET 10 도구 체인, Node.js와 공개 Cargo·npm 레지스트리 접근이 필요하다.

    powershell -NoProfile -File scripts/Build-TauriPortable.ps1

게시 폴더는 artifacts/dev/EzShot-tauri-preview다. 실행 시 Windows WebView2 Runtime이 필요하며, .NET Core와 ShareX/Skia/HarfBuzz는 같은 게시 폴더에 포함한다. 기존 게시 폴더는 자동으로 덮어쓰지 않는다.
