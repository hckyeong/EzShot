# EzShot 보안 점검 및 수정 보고서

작성일: 2026-12-04. 기준: 공개 v0.2.6, 커밋 `c51b9d75e8ad384adc96c9d85b59c75d4bab1b84`와 이번 수정.

## 결과

확인한 앱 내부 제어 경계 우회 1건을 차단하고, 개발 도구의 취약한 의존성 2종을 갱신했다. 아래 위험도는 이 프로젝트에서의 노출 조건을 고려한 평가이며, 모든 코드에 취약점이 없다는 인증은 아니다.

| 항목 | 노출 조건과 영향 | 수정 |
| --- | --- | --- |
| 바이너리 IPC의 녹화 제어 우회 — 중간 | 메인 WebView에서 비정상 IPC를 보낼 수 있는 경우, `backend_binary`에 `recording.start`를 전달하면 `Control::start`의 세션·취소 검사를 거치지 않았다. 독립적인 원격 침입이나 화면의 일반 조작만으로 악용되는 현상은 확인하지 않았다. | 창별 권한 검사를 유지하면서 바이너리 경로를 정확한 프레임·썸네일·오디오 조회 명령 10종으로 제한했다. 녹화 시작·중지와 파일 변경 명령은 엔진에 전송하기 전에 거절한다. |
| Vite 개발 서버 — 높음, 개발 환경 한정 | 사용 중인 7.3.1은 개발 서버의 파일 접근 제한 우회·WebSocket 파일 읽기 등 공개 권고의 대상이다. 설치 앱은 정적 자산을 사용하며 Vite 서버를 포함하지 않는다. | 같은 주 버전의 패치판 7.3.8로 고정하고 잠금 파일을 갱신했다. |
| esbuild 개발 서버 — 낮음, 잠재 노출 | 사용 중인 0.27.7은 npm 보안 검사에서 Windows 파일 경로 처리 취약 범위로 분류됐다. EzShot의 Vite 구성에서는 esbuild의 독립 서버 기능을 직접 사용하지 않으므로 현재 구성에서의 악용은 확인하지 않았다. | Vite가 허용하는 의존성 범위 안에서 0.28.2로 갱신했다. |

Vite·esbuild의 적용 버전과 수정 여부는 실제 `package-lock.json`, `npm audit` 결과 및 [Vite 공식 보안 권고](https://github.com/vitejs/vite/security/advisories/GHSA-p9ff-h696-f583), [esbuild 공식 보안 권고](https://github.com/evanw/esbuild/security/advisories/GHSA-g7r4-m6w7-qqqr)를 확인했다. `npm audit`에 나온 다른 Vite 권고들도 갱신 후 해소됐다.

## 코드에서 확인한 원인과 호환성

일반 `backend`는 녹화 시작·중지를 `recording_control::Control`에 전달한다. 반면 기존 `backend_binary`는 같은 접두사 권한 검사 이후 곧바로 `state.host.call`을 호출했다. 따라서 메인 창에서 허용되는 `recording.start`가 바이너리 경로를 통해 세션 검사 없이 녹화 엔진으로 전달될 수 있었다.

이번에는 `windows::authorize_binary`를 추가하고 바이너리 핸들러가 엔진 연결 전에 이 함수를 통과하도록 변경했다. 새로운 회귀 검사는 기존 일반 권한에서는 통과하는 제어·변경 명령이 바이너리 경로에서는 거부되는지 검증한다. 실제 녹화를 몰래 시작하는 방식의 검증은 하지 않았다.

기존 사진 프레임·효과 미리보기·캡처 썸네일, 영상 프레임·크기 조절 미리보기·트림·오디오 요청은 모두 보존했다. 다른 편집창의 명령, 미등록 창, 명령 이름 뒤에 내용을 덧붙인 입력도 거절한다. UI와 공개 저장 형식은 변경하지 않았다. Tauri에서도 IPC 경계를 통과하는 데이터와 권한 검증을 앱의 책임으로 설명한다. [Tauri 보안 모델](https://v2.tauri.app/security/)

## 함께 확인한 보호 장치

- 업데이트: 내장 공개키의 원문 서명, 고정 저장소 ID, 정식 태그·제품·플랫폼, 상위 버전, 파일 크기·SHA-256, 다운로드 도메인 검사를 확인했다. 내려받은 실행파일은 실행 직전에 다시 검사하고 쓰기·삭제 금지 핸들을 유지한다. 기존 변조·다른 키·다른 저장소·구버전 회귀 검사가 통과했다.
- 서명키: 내용은 읽지 않고 ACL만 조회했다. 개인키 폴더는 상속이 차단되어 있고, 현재 사용자·SYSTEM·관리자만 접근한다. 키 파일도 같은 제한을 상속한다. 개인키를 변경·회전·전송하지 않았다.
- Git 추적 파일: 2MiB 이하 파일 1,968개에서 GitHub 토큰, AWS 접근키, PEM 개인키, Minisign 비밀키 표식의 알려진 패턴을 검사했다. 일치 0건이다. Git 전체 과거 이력이나 모든 비밀 형식을 검사한 결과는 아니다.
- WebView: 로컬 앱 콘텐츠, CSP, 외부 창·이동 제한, 창 이름별 명령 권한을 확인했다. 살펴본 HTML 삽입은 고정 템플릿이며 외부 파일명·텍스트가 직접 실행 코드로 삽입되는 경로는 확인하지 않았다.
- 파일 처리: 관리 파일 삭제의 소유 루트·파일명 검사와 재분석 지점 거부, 설정의 사용자별 ACL, 파이프 메시지 길이·동시 요청 제한, 이미지 입력 크기와 미디어 컨테이너의 일부 경계 검사를 검토했다. 파일 시스템 경쟁 조건이나 모든 코덱을 전수 검증했다는 뜻은 아니다.

## 의존성 점검과 남는 위험

Cargo 잠금 파일 4개의 공개 레지스트리 의존성 502개 이름·버전 조합을 [OSV API](https://google.github.io/osv.dev/api/)에 대조했다. 반환된 4개 알림은 모두 유지보수 중단 안내였다. Windows x64 대상 `cargo tree`에는 해당 4개 패키지가 포함되지 않았다. Windows 제품 기능을 바꾸는 불필요한 대규모 의존성 교체는 하지 않았다.

| 패키지 | 버전 | 알림 |
| --- | --- | --- |
| chrono | 0.4.45 | [RUSTSEC-2026-0543](https://rustsec.org/advisories/RUSTSEC-2026-0543.html) |
| zbus_names | 4.3.5 | [RUSTSEC-2026-0371](https://rustsec.org/advisories/RUSTSEC-2026-0371.html) |
| zvariant | 5.15.1 | [RUSTSEC-2026-0370](https://rustsec.org/advisories/RUSTSEC-2026-0370.html) |
| zvariant_derive | 5.15.1 | [RUSTSEC-2026-0372](https://rustsec.org/advisories/RUSTSEC-2026-0372.html) |

배포용 SkiaSharp.NativeAssets.Win32 3.119.4와 HarfBuzzSharp.NativeAssets.Win32 8.3.1.5에 대한 OSV 조회도 반환 알림이 없었다. 이는 내부에 포함된 모든 C/C++ 코드와 운영체제 구성요소에 대한 안전성 보장이 아니다.

남는 주요 위험은 악성 이미지·영상에 의한 네이티브 디코더/그래픽 드라이버 결함, 같은 Windows 사용자 권한을 이미 얻은 악성 프로그램에 의한 서명키 탈취, 앞으로 공개될 WebView2·라이브러리 취약점이다. 현재 호스트는 UI와 별도 프로세스지만 제한 토큰을 사용하는 보안 샌드박스는 아니다. 이번 점검에서 이러한 침입을 재현한 것은 아니므로 추측성 엔진 변경은 하지 않았다. 장기적으로는 코덱 입력 퍼징과 제한된 디코더 프로세스 설계를 별도 검토할 대상이다.

## 검증

- `npm audit`: 수정 전 취약 패키지 2종 → 수정 후 0종.
- `npm run build`: TypeScript 형식 검사와 정식 프론트엔드 빌드 성공.
- Tauri Rust Release 검사: 22개 통과. 신규 바이너리 요청 경계 검사 2개와 기존 업데이트·Esc 검사를 포함한다.
- 녹화 Esc 브라우저 회귀 검사: 8개 통과.
- Windows 의존성 트리: 유지보수 중단 알림 4개 패키지 모두 빌드 대상에 없음.
- 테스트 실행파일: `artifacts/dev/EzShot-security-reviewed/EzShot.App.exe`에 빌드 완료했다. 폴더 전체가 필요하다. 기존 호스트의 미사용 함수 경고 3개는 남아 있으며 이번 수정과 무관하다.

검사 근거는 `artifacts/security-npm-audit*.json`, `security-rust-osv.json`, `security-windows-dependencies.txt`, `security-secret-scan.json`, `security-tauri-tests.log`, `security-build.log`에 있다. 제품에 임시 디버그 로깅을 추가하지 않았다.

이 보안 수정은 v0.2.7 정식 배포에 포함한다. 기존 설치 앱에는 v0.2.7 업데이트를 설치해야 적용된다. 릴리스 준비 과정에서 Rust 검사 22개·Esc 검사 8개와 npm 취약점 0건을 다시 확인했다.
