# EzShot 배포 전 점검 보고서

작성일: 2026-06-29

## 요약

현재 배포 산출물은 생성 가능하며, `Release` 빌드와 테스트는 통과했다. self-contained 방식으로 .NET 런타임, Windows App Runtime 관련 파일, FFmpeg 실행 파일과 FFmpeg 라이선스 파일을 portable 폴더와 installer에 포함했다.

배포 전 가장 큰 리스크는 코드 서명 부재, 테스트 프로젝트의 전이 취약 패키지, clean PC 설치 검증 미완료다. 앱 런타임 프로젝트 자체의 NuGet 취약점은 조회 결과 발견되지 않았다.

## 생성된 배포 산출물

- Portable 폴더: `artifacts/publish/EzShot-win-x64-portable`
- Installer: `artifacts/installer/EzShotSetup.exe`
- Portable 크기: 406.4 MB
- Installer 크기: 112.1 MB
- Portable 파일 수: 814개
- Portable 디렉터리 수: 108개
- 포함 확인:
  - `EzShot.App.exe`: 있음
  - `tools/ffmpeg/ffmpeg.exe`: 있음
  - `licenses/ffmpeg`: 있음

## 검증 결과

- `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj`
  - 결과: 통과
  - 테스트 수: 344개
- `dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj`
  - 결과: 통과
  - 테스트 수: 61개
- `dotnet build EzShot.sln -c Release`
  - 결과: 통과
  - 경고: 0개
  - 오류: 0개
- `scripts\Build-SelfContainedInstaller.ps1`
  - 결과: 통과
  - FFmpeg LGPL 검증: 통과
  - Inno Setup 컴파일: 성공

## 독립성 평가

현재 패키지는 설치 폴더 안에 실행에 필요한 주요 런타임을 포함하는 구조다. 일반적인 .NET 8 런타임 사전 설치나 별도 FFmpeg 설치 없이 실행되도록 구성되어 있다.

제한 사항:

- Windows x64 전용이다.
- 운영체제의 화면 캡처, 오디오 장치, 그래픽, 보안 정책에는 계속 의존한다.
- 설치 프로그램은 `PrivilegesRequired=admin`으로 관리자 권한 설치가 필요하다.
- 설치 파일과 실행 파일이 코드 서명되어 있지 않아 SmartScreen 또는 백신 경고 가능성이 높다.
- clean Windows 환경에서 실제 설치, 실행, 제거, 재설치 검증은 별도로 필요하다.

## 취약점 및 패키지 상태

`dotnet list EzShot.sln package --vulnerable --include-transitive` 결과:

- `EzShot.Core`: 취약 패키지 없음
- `EzShot.Infrastructure`: 취약 패키지 없음
- `EzShot.App`: 취약 패키지 없음
- `EzShot.Core.Tests`: 전이 취약 패키지 있음
  - `System.Net.Http 4.3.0`: High, `GHSA-7jgj-8wvc-jh57`
  - `System.Text.RegularExpressions 4.3.0`: High, `GHSA-cmhx-cq75-c4mj`
- `EzShot.Infrastructure.Tests`: 전이 취약 패키지 있음
  - `System.Net.Http 4.3.0`: High, `GHSA-7jgj-8wvc-jh57`
  - `System.Text.RegularExpressions 4.3.0`: High, `GHSA-cmhx-cq75-c4mj`

해석:

- 취약점은 테스트 프로젝트 전이 의존성에서만 발견되었고, 앱 배포 런타임 프로젝트에서는 발견되지 않았다.
- 배포 파일에 직접 포함되는 앱 프로젝트 기준으로는 즉시 배포 차단 리스크는 낮다.
- 저장소 전체 보안 기준이 "취약점 0개"라면 배포 전 테스트 패키지 업그레이드가 필요하다.

`dotnet list EzShot.sln package --deprecated --include-transitive` 결과:

- `EzShot.Core.Tests`, `EzShot.Infrastructure.Tests`에서 `xunit 2.5.3` 계열이 Legacy로 표시된다.
- 권장 대체는 `xunit.v3` 계열이다.

`dotnet list EzShot.sln package --outdated --include-transitive` 결과:

- 앱 프로젝트 업데이트 후보:
  - `Microsoft.WindowsAppSDK 1.8.260529003` -> `2.2.0`
  - `Microsoft.Windows.SDK.BuildTools 10.0.26100.7705` -> `10.0.28000.2270`
  - `Microsoft.Windows.SDK.BuildTools.WinApp 0.3.1` -> `0.4.0`
  - 전이 항목으로 `Microsoft.Web.WebView2`, `Microsoft.WindowsAppSDK.*`, `System.Numerics.Tensors` 최신 버전 존재
- 테스트 프로젝트 업데이트 후보:
  - `Microsoft.NET.Test.Sdk 17.8.0` -> `18.7.0`
  - `xunit 2.5.3` -> `2.9.3`
  - `xunit.runner.visualstudio 2.5.3` -> `3.1.5`
  - `coverlet.collector 6.0.0` -> `10.0.1`

## FFmpeg 상태

- 포함 버전: `ffmpeg version n8.1.2-20260624`
- 실행 파일 크기: 107.3 MB
- LGPL 검증 스크립트: 통과
- 포함 위치: `tools/ffmpeg/ffmpeg.exe`
- 라이선스 포함 위치: `licenses/ffmpeg`

주의 사항:

- FFmpeg 실행 파일은 코드 서명되어 있지 않다.
- FFmpeg는 외부 바이너리이므로 릴리스마다 해시, 라이선스 파일, 소스 고지 파일을 같이 검증해야 한다.

## 서명 및 무결성

현재 `Get-AuthenticodeSignature` 결과:

- `artifacts/installer/EzShotSetup.exe`: `NotSigned`
- `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`: `NotSigned`
- `artifacts/publish/EzShot-win-x64-portable/tools/ffmpeg/ffmpeg.exe`: `NotSigned`

SHA256:

- `EzShotSetup.exe`: `B3488C5E18283C0C28DCA0883446CE7B427D1D2BAA8CF61BC0CFD9119934D29C`
- `EzShot.App.exe`: `AF761CD36BE3E1418833F57EAD23E09A7A13C34C645B0D2E1B76CCD4E4FB0780`
- `ffmpeg.exe`: `E4E8D4F7012CE014358984279A0A440CA6FE5925E12F9238D2806F576BF0CFA4`

배포 전 권장:

- 코드 서명 인증서로 installer와 앱 실행 파일을 서명한다.
- 가능하면 FFmpeg 바이너리도 신뢰 가능한 배포 출처와 해시를 릴리스 노트에 기록한다.
- 서명 후 SHA256을 다시 계산해 최종 릴리스 노트에 반영한다.

## Installer 구조 평가

현재 installer는 portable publish 출력 전체를 `{app}` 설치 폴더에 복사한다.

장점:

- 외부 .NET 런타임 설치 의존성이 낮다.
- FFmpeg 설치 의존성이 없다.
- 기존 bootstrap dependency 설치 스크립트 없이 단순한 파일 배포 구조다.
- 이전 방식의 `tools/ffmpeg`, `licenses/ffmpeg`, bootstrap, prerequisites 잔여물을 설치 시 제거하도록 구성되어 있다.

주의 사항:

- `CloseApplications=force`가 설정되어 있어 업그레이드 중 실행 중인 앱이 강제 종료될 수 있다.
- `PrivilegesRequired=admin`으로 관리자 권한이 필요하다.
- 설치 후 `Run` 섹션에서 앱 실행 옵션을 제공한다.
- 언인스톨 후 HKCU 시작프로그램 등록값 `EzShot`을 제거한다.

## 배포 전 필수 수동 점검

1. 깨끗한 Windows x64 환경에서 `EzShotSetup.exe` 설치를 수행한다.
2. 설치 직후 앱이 실행되는지 확인한다.
3. 스크린샷 캡처 단축키가 오버레이를 최상단에 띄우는지 확인한다.
4. 화면 끝 영역 선택 시 캡처 좌표 clamp로 실패하지 않는지 확인한다.
5. 최근 캡처 목록에서 복수 선택 후 `Ctrl+S`로 선택 항목만 저장되는지 확인한다.
6. 화면 녹화에서 시스템 오디오가 포함되는지 확인한다.
7. 트레이 숨긴 아이콘에서 더블클릭 시 최소화된 메인 창이 최상단으로 복원되는지 확인한다.
8. 앱 실행 중 installer 업그레이드 시 데이터 손실이나 비정상 종료가 없는지 확인한다.
9. 제거 후 설치 폴더, 시작프로그램 등록값, FFmpeg 잔여 폴더가 정리되는지 확인한다.
10. Windows Defender 또는 배포 대상 백신에서 installer와 portable 폴더를 검사한다.

## 배포 전 권장 조치

우선순위 높음:

- 코드 서명 적용
- clean VM 설치, 실행, 업그레이드, 제거 테스트
- 테스트 프로젝트 취약 전이 패키지 해소 또는 릴리스 기준에서 테스트 프로젝트 제외 정책 명시

우선순위 중간:

- Windows App SDK 2.x 업그레이드 영향 평가
- xUnit 및 테스트 SDK 업그레이드
- FFmpeg 바이너리 출처와 해시를 릴리스 문서에 기록

우선순위 낮음:

- installer 크기와 portable 크기 최적화 검토
- 불필요한 다국어 리소스 제거 가능성 검토

## 결론

현재 산출물은 빌드와 패키징 관점에서는 배포 가능한 상태다. 다만 공개 배포 전에는 코드 서명과 clean PC 설치 검증을 먼저 완료해야 한다. 보안 감사 기준이 저장소 전체 취약점 0개라면 테스트 프로젝트 의존성 업그레이드도 배포 전 처리하는 것이 맞다.
