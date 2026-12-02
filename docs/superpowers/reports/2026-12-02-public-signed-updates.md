# 공개 저장소와 로컬 서명 업데이트

## 사용자 결정

- 저장소를 공개로 전환하고 로그인 없이 업데이트를 받는다.
- 서명용 개인키는 개발 PC에만 보관한다. GitHub 비밀 저장소에는 업로드하지 않는다.
- 코드 푸시와 정식 배포를 분리한다. 다른 PC는 새 릴리스를 자동 확인하고 사용자가 설치를 선택한다.

## 구현

- 앱 설정에 현재 버전, 업데이트 확인, 다운로드·설치를 추가했다. 메인 화면은 새 버전이 확인되면 알림을 표시한다.
- 시작 15초 후와 이후 5분 간격으로 확인한다. 캡처·편집 스레드를 네트워크 요청으로 막지 않는다.
- 저장소 `hckyeong/EzShot`과 숫자 ID `1401309548`을 함께 검사한다. API 주소는 사용자 설정이나 서버 응답으로 교체할 수 없다.
- HTTPS 인증서 검증을 유지하며 자산의 이동 대상은 `release-assets.githubusercontent.com`, `objects.githubusercontent.com`으로 한정한다. 다른 호스트·프로토콜·포트·인증 정보가 포함된 URL은 거절한다.
- 내장 Minisign 공개키로 `ezshot-update.json` 원문 서명을 먼저 검증한다. 제품·저장소·플랫폼·릴리스 태그·크기·SHA-256·버전도 검사한다.
- 현재보다 높은 정식 버전만 설치한다. 파일을 내려받아 해시를 검증한 뒤, 쓰기·삭제 금지 잠금을 잡고 다시 검사한 다음 기존 Inno 설치창을 연다.
- 자동 설치나 앱 강제 종료를 추가하지 않았다. 설치창의 기존 미저장 작업 안내와 사용자 선택을 유지한다.
- 앱에는 공개키만 포함한다. 개인키는 `artifacts/private/update-signing/ezshot-update.key`에 있으며 해당 폴더는 현재 사용자·SYSTEM·관리자만 접근하도록 제한했다. 개인키는 Git과 소스 묶음에서 제외한다.

## 공개 저장소 설정

- 2026-12-02 공개 전환 후 로그인 없는 API 조회로 저장소 ID와 공개 상태를 확인했다.
- 게시한 릴리스의 파일과 태그를 수정할 수 없게 GitHub의 릴리스 불변 설정을 켰다.
- `release` 환경은 main만 허용하지만 서명 비밀키를 등록하지 않았고 현재 작업 흐름에서도 이 환경을 사용하지 않는다.
- Git 기록의 1,994개 파일에서 검사한 GitHub 토큰·개인키 PEM·AWS 접근키 패턴은 발견되지 않았다. 이는 모든 민감 정보를 완전히 배제한다는 보장은 아니다.

## 배포 방법

변경 사항을 main에 커밋·푸시한 다음 이 PC에서 실행한다.

```powershell
./scripts/Publish-SignedUpdate.ps1 -Version 0.2.1
```

스크립트는 깨끗한 main 작업 폴더와 원격 main의 동일 커밋을 요구한다. 로컬 빌드 → 대응 소스 묶음 → 로컬 서명 → 네 자산을 릴리스 초안에 업로드 → 정식 공개 순서로 처리한다. 개인키 내용은 네트워크로 전송하지 않는다. GitHub의 기존 Git 로그인은 릴리스 업로드 인증에만 사용한다. 새 버전은 기존 최신 릴리스보다 높아야 한다.

`.github/workflows/build.yml`은 푸시 후 설치파일 빌드와 관련 검사를 수행하는 구성이다. 서명키·릴리스 게시 단계는 없다. 공식 작업은 확인한 전체 커밋 해시로 고정했다. 아직 이번 변경을 커밋·푸시하지 않았으므로 원격에서 이 구성이 실행되지는 않았다.

## 확인 결과와 한계

- 서명 원문 변조·다른 키·다른 저장소/태그/파일·구버전·잘못된 다운로드 호스트·설치파일 내용/크기 변조 검사 4개 통과.
- TypeScript·Vite 빌드, Windows x64 Rust 제품 빌드, Inno 설치파일 생성 성공.
- 설치파일 버전은 0.2.0. 포터블은 `artifacts/dev/EzShot-tauri-rust-secure-update`에 생성했다.
- 개인키가 GitHub 환경 비밀 저장소에 존재하지 않음을 확인했다.
- 실제 앱 실행·기존 설치본 교체·첫 정식 릴리스 게시·다른 PC의 업데이트 설치는 수행하지 않았다. 원격 CI도 아직 실행 전이다.
- 이 서명은 앱 내부 업데이트 검증용이다. Windows Authenticode 인증서 서명과는 별개이므로 운영체제의 게시자 신뢰 표시를 보장하지 않는다.
- 개인키를 잃으면 현재 공개키를 신뢰하는 설치본에 새 업데이트를 서명할 수 없다. 키를 안전하게 백업하고, 이전할 때만 다른 PC에서도 정식 배포할 수 있다.

## 근거

- [GitHub Actions 보안 지침](https://docs.github.com/en/actions/reference/security/secure-use)
- [GitHub 릴리스 불변 설정](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases)
- [GitHub 릴리스 자산 API](https://docs.github.com/en/rest/releases/assets)
- [Minisign 검증 라이브러리](https://docs.rs/minisign-verify/latest/minisign_verify/)
