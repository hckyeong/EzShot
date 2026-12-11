# 이 빌드의 소스와 재빌드

이 소스 묶음은 설치 파일과 함께 생성한 현재 작업 트리의 스냅샷이다. 파일별 SHA-256은 묶음 안의 `source-files.sha256.json`, 대응 설치 파일 해시는 `source-build.json`에 있다. 사용자 캡처·설정·작업 로그·Git 내부 데이터·로컬 캐시는 포함하지 않는다.

## 빌드 환경

- Windows x64, `global.json`에 지정한 .NET SDK 10.0.401. 앱과 ShareX 편집 프로젝트는 .NET 10이며 기존 Core·Infrastructure 라이브러리는 .NET 8 대상 참조를 유지한다.
- 기존 .NET 8 검사 프로젝트 실행에는 .NET 8 런타임을 함께 사용하거나, 새 앱과 같은 런타임에서 검증할 때만 `DOTNET_ROLL_FORWARD=Major`를 지정한다.
- Windows 10/11 SDK 및 .NET용 Windows 데스크톱 빌드 도구.
- 설치 파일 생성에는 Inno Setup 6이 필요하다.
- NuGet 의존성 버전은 각 `.csproj`에 고정돼 있다. `dotnet restore EzShot.sln`으로 복원한다.

PowerShell에서 소스 루트로 이동한 뒤 실행한다.

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj -c Release
dotnet test tests/EzShot.Infrastructure.Tests/EzShot.Infrastructure.Tests.csproj -c Release
dotnet test tests/EzShot.ScrollTarget.Tests/EzShot.ScrollTarget.Tests.csproj -c Release
dotnet test tests/EzShot.ImageEditing.ShareX.Tests/EzShot.ImageEditing.ShareX.Tests.csproj -c Release
dotnet publish src/EzShot.App/EzShot.App.csproj -c Release -r win-x64 -p:PublishProfile=win-x64-portable
```

## 자체 포함 설치 파일

2026-09-10 사용자 요청으로 현재 버전의 설치 파일과 대응 소스 ZIP 생성을 재개했다. 이후 앱 검사·빌드만 요청된 작업에서는 설치 파일을 자동 생성하지 않는다.

현재 제품 게시·설치에는 FFmpeg 실행 파일이 필요하지 않다. Rust DLL은 게시 단계에서 함께 빌드·복사하며 ShareX·Skia·HarfBuzz와 각 고지는 유지한다. `Build-PortableFolder.ps1`는 필수 실행 파일·고지를 확인하고 FFmpeg·ONNX·DirectML·PDB가 포함되면 실패한다. 게시 폴더의 앱이 실행 중이면 강제 종료하지 않고 빌드를 중단한다.

개발 비교 시험에만 FFmpeg가 필요하다. 해당 바이너리는 소스의 `third_party/ffmpeg/bin/`에 별도로 준비하며 소스 ZIP·제품에 중복 포함하지 않는다. 기준 버전의 고정 URL·해시와 빌드 설정은 `third_party/ffmpeg/licenses/`에 있다. `Verify-FfmpegLgpl.ps1`는 비교 도구의 고지·해시·빌드 설정을 검사하는 독립 스크립트이며 제품 게시 과정에서는 호출하지 않는다. 오디오 비교 중 libopus 기준이 필요한 항목은 해당 디코더를 포함한 기준 바이너리를 사용한다.

```powershell
powershell -NoProfile -File scripts/Build-SelfContainedInstaller.ps1 -Configuration Release
```

완료 시 `artifacts/installer/EzShotSetup.exe`와 `artifacts/installer/EzShot-Source.zip`이 생성된다. 소스 묶음을 다시 만들 때도 설치 파일과 DLL 해시를 기록하므로 서로 다른 빌드를 섞지 않는다. 빌드 스크립트는 게시 폴더를 비우므로 해당 폴더에서 실행 중인 앱이 없는 환경에서 실행한다. 화면 검수는 별도다.

## 라이선스

EzShot과 ShareX 파생 코드에는 GPL v3를 적용하며 `LICENSE.txt`·`NOTICE.md`·`third_party/sharex/`·`third_party/sharex-image-editor/`를 보존한다. 새 편집 프로젝트는 고정 원본 파일을 직접 링크하고 변경이 필요한 코어·호환 파일은 `src/EzShot.ImageEditing.ShareX/Upstream/`에서 별도로 이식한다. 원본 폴더가 빠지면 재빌드할 수 없다. Microsoft/.NET/NuGet/FFmpeg/SkiaSharp 등 별도 의존성의 라이선스는 각 배포물에 따른다.

## Windows 11 탐색기 편집 메뉴

기존 `WindowsPackageType=None` 자체 포함 앱에 외부 위치 MSIX identity와 별도 x64 네이티브 COM DLL을 연결한다. 대상은 Windows 11 빌드 22621 이상이다. 기본 파일 연결은 변경하지 않으며, 탐색기를 강제 종료하지 않는다. 메뉴 구성 시 단일 파일의 셸 메타데이터와 확장자만 검사한다. 정지/애니메이션 WebP와 파일 손상 여부는 메뉴 실행 후 앱이 콘텐츠를 검증한다.

추가 빌드 도구는 Visual Studio 2022 C++ x64 도구(v143)와 Windows SDK의 MakeAppx/SignTool이다. C++ 프로젝트는 기존 .NET 솔루션에서 분리되어 일반 `dotnet build`에는 영향을 주지 않는다.

```powershell
# 설치하지 않고 DLL과 미서명 개발 패키지만 생성한다.
powershell -NoProfile -File scripts/Build-ShellExtension.ps1 -Unsigned
# 실제 배포에는 CurrentUser/My의 신뢰 가능한 코드서명 인증서가 필요하다.
powershell -NoProfile -File scripts/Build-SelfContainedInstaller.ps1 -IncludeShellExtension -ShellCertificateThumbprint <인증서지문>
```

기본 설치 빌드는 셸 확장 없이 기존과 동일하게 가능하다. `-IncludeShellExtension`을 지정하면 서명 검증을 통과해야 `탐색기 편집 메뉴 추가` 옵션을 포함한다. 미서명 패키지를 신뢰하도록 인증서를 자동 등록하거나 개발자 모드를 변경하지 않는다. 인증서·개인 키는 소스 묶음에 포함하지 않는다. 배포 인증서 Subject는 현재 고정 identity의 `CN=EzShot`과 일치해야 하며, 실제 배포 게시자가 다르면 앱/패키지 매니페스트 및 제거 스크립트의 게시자 ID를 함께 변경해야 한다.

셸 확장을 선택한 설치 경로는 보호된 Program Files 하위로 제한하며, 설치 전에 소유자·일반 사용자 쓰기 권한·재분석 지점을 검사한다. 이 검사는 설치 파일에 내장한 스크립트를 임시 폴더로 추출해서 실행한다. 설치·옵션 해제·기본 설치·제거의 패키지 관리 명령은 항상 Program Files의 고유 임시 파일로 먼저 복사하고, 소유자와 쓰기 권한을 관리자/시스템으로 제한한 후 컴파일 시 고정한 SHA-256과 대조한다. 검증된 복사본만 실행하며, 원본 설치 경로의 스크립트를 직접 관리자 실행하지 않는다. 관리 파일이 변조되거나 누락되면 실행을 거부하므로 원본 설치 파일로 복구해야 한다. 일반 앱만 설치할 때에는 이 제한을 추가하지 않는다.

컴퓨터 전체 설치는 관리자 컨텍스트에서 `Add-AppxPackage -Stage -ExternalLocation` 후 `Add-AppxProvisionedPackage`를 실행한다. 설치를 시작한 원사용자에게도 `runasoriginaluser`로 등록한다. 다른 기존 계정과 신규 계정은 Windows 프로비저닝 정책에 따라 로그인 때 등록된다. 관리자 자격 증명을 입력한 계정에만 등록하는 방식을 사용하지 않는다. 제거는 고정 이름과 게시자가 일치하는 EzShot 프로비저닝/모든 사용자 패키지만 해제한다.

패키지 내용이 바뀌는 배포는 `Build-ShellExtension.ps1 -Version`의 네 자리 버전을 증가시켜야 한다. 동일 버전 재설치는 동일 콘텐츠에 한하며, 수정 패키지를 같은 버전으로 덮어써서 복구하지 않는다. 업데이트 시 기존 identity를 먼저 삭제하지 않는다. 새 패키지 배포 실패 시 이번에 새로 스테이징한 identity를 정리하고 기존 등록을 보존한다. 다만 Inno 파일 교체와 Windows 패키지 배포는 하나의 원자적 트랜잭션이 아니므로, 실 배포 전 서명된 패키지로 업데이트/복구/실패 롤백을 별도 VM에서 검증해야 한다. 앱 파일 복원을 포함하는 전체 설치 롤백은 아직 검증되지 않았다.

현재 환경에서는 DLL 컴파일, 셸 메타데이터·명령행 인자 테스트, 미서명 sparse 패키지 생성, Inno 기본/셸 포함 구성 컴파일만 검증한다. 신뢰 서명, 실제 첫 메뉴 표시, 여러 계정 등록·제거, 설치 경로 변경, 동일 버전 복구 및 업데이트 롤백의 실환경 검증은 배포 전 필수이며 현재 완료로 간주하지 않는다.

공식 근거: [탐색기 메뉴 확장](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/integrate-packaged-app-with-file-explorer), [외부 위치 패키지 identity](https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps).

## Rust 연산 백엔드

기존 WinUI 3 화면을 유지하면서 연산을 `ezshot_native.dll`로 이전하고 있다. 현재 페인트통, 영상 모자이크·흐림, 영상 크기 조절, 완성 프레임 인덱스가 연결되었으며 전체 백엔드 이전은 진행 중이다. C#으로 조용히 되돌리는 대체 경로는 없다. WinUI와 .NET 자체 포함 런타임은 계속 필요하다.

Rust는 `src/EzShot.Native/rust-toolchain.toml`의 1.100.1, 의존성은 `Cargo.lock`으로 고정한다. Visual Studio의 C++ x64 빌드 도구와 Windows SDK도 필요하다. 공식 `https://win.rustup.rs/x86_64`에서 받은 rustup-init.exe를 `https://win.rustup.rs/x86_64.sha256`의 SHA-256과 대조한 뒤 소스 루트에서 다음과 같이 저장소 안에 준비한다. 시스템 PATH를 변경하지 않는다.

```powershell
$env:RUSTUP_HOME=Join-Path $PWD 'artifacts/toolchain/rust/rustup'
$env:CARGO_HOME=Join-Path $PWD 'artifacts/toolchain/rust/cargo'
# 내려받고 해시를 확인한 rustup-init.exe의 경로를 사용한다.
& '<검증된 rustup-init.exe 경로>' -y --no-modify-path --profile minimal --default-toolchain 1.100.1
powershell -NoProfile -File scripts/Build-RustBackend.ps1 -Configuration Release
```

일반 .NET 빌드에서도 Rust DLL을 먼저 빌드하며, 현재 배포 대상은 Windows x64다. `.cargo/config.toml`에서 CRT를 정적으로 연결하므로 새 DLL 때문에 Visual C++ 런타임 설치가 추가로 필요하지 않다. 게시 결과는 `ezshot_native.dll`, `EzShot.NativeBridge.dll`과 `licenses/rust/`를 포함한다. Rust 소스·Cargo 설정·잠금 파일과 의존성 라이선스는 대응 소스 ZIP에도 포함한다. 의존성을 변경하면 라이선스 복사본도 갱신한다.

Windows App SDK는 같은 1.8 버전의 화면 구성 패키지로 참조를 나누어 사용하지 않는 AI·ML 런타임을 제외한다. 배포 폴더에는 ONNX Runtime·DirectML·PDB가 없으며, PDB는 개발 빌드 폴더에 보존한다. 업그레이드 시 정리하는 파일은 `installer/RemovedRuntimeFiles.iss`에 지정된 이전 앱 전용 파일로 제한하고 사용자 Config는 보존한다.

2026-12-01 사용자 결정으로 ShareX 기반 이미지 편집기와 Skia·HarfBuzz를 그대로 유지한다. 이미지 편집 모델·이력·그리기 엔진의 직접 재구현은 Rust 이전 대상에서 제외하며 이미 연결된 Rust 픽셀 연산은 유지한다. 배포 심볼 제외는 앱 공통 게시 대상에 적용하고 설치파일에서도 `*.pdb`를 제외한다. 공식 배포는 `win-x64-portable`을 사용한다. 남아 있는 과거 `win-x64-lightweight` 프로필은 현재 분리한 Windows App SDK 참조에 필요한 Runtime 패키지가 없어 게시할 수 없으며, `Build-LightweightInstaller.ps1`은 현재 포터블 설치 스크립트로 위임한다.
Rust 미디어 엔진의 독립 검사는 powershell -NoProfile -File scripts/Test-RustMedia.ps1 -IncludeHighResolution로 실행한다. 기준 FFmpeg는 표본 생성·출력 비교에만 사용한다. 새 미디어 모듈의 제품 연결과 FFmpeg 최종 제거는 아직 진행 중이며, 범위·성능·미검증 항목은 docs/superpowers/reports/2026-11-30-rust-media-foundation-progress.md를 확인한다.

프레임 선택·회전 비교도 같은 미디어 검사에 포함된다. 선택 후 색 변환의 4K 성능 비교는 -IncludeHighResolution -BenchmarkSampling 옵션을 함께 지정한다. 최신 범위와 제한은 docs/superpowers/reports/2026-12-01-rust-preview-sampling-progress.md에 기록한다.

픽셀 변환·합성 수치와 ABI, 영상용 RGB 14조건과 실제 영상 126조건 비교는 기본 미디어 검사에 포함된다. 실제 원본 변환만 검사하려면 검사 프로그램의 네 번째 인자 --video-raster를 사용한다. 극단 축소·색 태그 비교는 통과했지만 제품 합성 연결은 진행 중이다. 4K 지속 변환 비교와 단계별 측정은 -IncludeHighResolution -BenchmarkRendering 옵션으로 실행한다. 실제 앱 입력 설정과 자동 병렬 FFmpeg를 구분해 측정하며, Rust의 첫 프레임과 전체 처리량은 비교 조건별로 평가한다. 최신 범위·수치·제한은 docs/superpowers/reports/2026-12-01-rust-preview-cascade-colour-progress.md를 확인한다.

일반 이미지 행 캐시 비교는 python scripts/Measure-RustRaster.py <검사 DLL 경로> <결과 JSON 경로>로 실행한다. 이전 단계의 측정은 docs/superpowers/reports/2026-12-01-rust-raster-progress.md에 보존한다.

다중 원본 합성과 고정 효과 마스크 비교도 기본 검사에 포함된다. 개별 실행은 검사 프로그램의 네 번째 인자 `--composition`, `--composition-effects`를 사용한다. `--composition-benchmark`는 네 개의 4K 원본 시계를 합성하며 실제 앱의 입력 스레드 설정과 자동 병렬 설정을 구분한다. 최신 결과와 제품 연결의 남은 범위는 `docs/superpowers/reports/2026-12-01-rust-video-composition-progress.md`를 따른다.

영상 프레임 공급기의 제품 연결·메모리 효과 픽셀 비교는 `NativeVideoFrameSourceTests`와 `VideoEffectMemoryRasterTests`로 검사한다. 기존 공급기는 테스트 프로젝트에만 기준본으로 보존하며 제품은 Rust 합성기를 호출한다. 실제 공급기 성능 비교는 `EZSHOT_NATIVE_SOURCE_BENCHMARK=1`로 설정한 뒤 `NativeVideoFrameBenchmarkTests`를 실행하거나 위 스크립트의 `-IncludeHighResolution -BenchmarkRendering`을 사용한다. 결과는 `artifacts/migration/raster-compat/native-source-benchmark.json`에 기록한다. FFV1 호환성 및 디코더 전체 메모리 예산 연결을 포함한 미완료 범위는 `docs/superpowers/reports/2026-12-01-rust-frame-source-integration-progress.md`를 확인한다. 이 연결 단계는 최종 호환 배포 완료가 아니다.

FFV1 디코더·표시 변환 검사는 `powershell -NoProfile -File scripts/Test-RustFfv1.ps1 -Python <Python 실행 파일>`로 재현한다. 표본 생성·기준 비교에만 저장소의 FFmpeg를 사용하고 디코딩·미리보기는 Rust로 수행한다. `-Benchmark`를 추가하면 1080p·4K 원본 디코더 병렬/직렬 픽셀·취소 복구 및 FFmpeg 대비 성능도 측정한다. 실제 제품 연결은 `NativeFfv1FrameSourceTests`, 실제 공급기 성능은 `EZSHOT_FFV1_SOURCE_BENCHMARK=1`로 설정한 `NativeFfv1BenchmarkTests`로 비교한다. 후자의 원시는 `artifacts/migration/ffv1-reference/preview-benchmark.json`에 기록한다. 최신 범위·표시 반올림 차이·전체 이전의 남은 한계는 `docs/superpowers/reports/2026-12-01-rust-ffv1-preview-integration.md`를 따른다.

Rust 파형 집계는 `EzShot.Infrastructure.Tests`의 `FullyQualifiedName~Waveform`으로 검사한다. `EZSHOT_WAVEFORM_BENCHMARK=1`과 결과 JSON 절대 경로인 `EZSHOT_WAVEFORM_OUTPUT`을 설정하면 `RustWaveformParityTests`에서 기존 C# 집계와 성능도 비교한다. 오디오 디코딩과 타일 관리는 아직 이전 중이며 범위·비교 결과는 `docs/superpowers/reports/2026-12-01-rust-waveform-aggregation-progress.md`를 따른다.

녹화 PCM 파일부터 파형까지의 직접 경로는 `NativePcmAudioTests`로 검사한다. `EZSHOT_PCM_BENCHMARK=1`, `EZSHOT_PCM_BENCHMARK_OUTPUT=<결과 JSON 절대 경로>`를 설정하면 기존 실행 경로와 성능을 비교한다. `python scripts/Make-RustAudioSamples.py <기준 FFmpeg 경로> <표본 폴더>`로 표본을 만든 뒤 미디어 검사 프로그램에 `<표본 폴더> <기준 FFmpeg 경로> <결과 JSON> --audio-pcm`을 전달하면 PCM 표본·탐색을 비교한다. `--audio`는 미완료 압축 오디오 시제품도 포함하며 현재 확인된 차이를 비정상 종료로 보고한다. 범위와 수치는 `docs/superpowers/reports/2026-12-01-rust-pcm-audio-progress.md`를 따른다.

독립 FLAC 표본은 `Make-RustFlacSamples.py`, `Make-RustFlacBoundarySamples.py`에 같은 `<기준 FFmpeg 경로> <표본 폴더>`를 전달해 생성한다. 미디어 검사 프로그램의 `--audio-flac`은 전체 표본·탐색, `--audio-flac-benchmark`는 같은 읽기 API의 출력 해시·성능을 비교한다. 간단한 손상·취소·파일 수명은 `NativeFlacAudioTests`에도 포함한다. 현재 전체 해독 처리량은 기준보다 느리며, Ogg/MP4 FLAC과 전체 압축 오디오 이전은 미완료다. 자세한 결과는 `docs/superpowers/reports/2026-12-01-rust-flac-decoder-progress.md`를 따른다.

MKV FLAC 표본은 `Make-RustMatroskaAudioSamples.py <기준 FFmpeg> <위 FLAC 표본 폴더> <MKV 표본 폴더>`와 `Make-RustMatroskaAudioBoundarySamples.py <기준 FFmpeg> <MKV 표본 폴더>`로 생성한다. 미디어 검사의 `--audio`는 해당 표본·탐색을 비교하며, `--audio-mkv-benchmark`는 63초 전체 읽기와 50초 탐색을 측정한다. `NativeMatroskaAudioTests`는 외부 도구 없이 손상·취소·레이스 복원·파일 수명을 검사한다. MKV FLAC 직접 읽기는 연결했지만 전체 처리량 퇴행과 다른 압축 오디오·타임라인 동기화는 남아 있다. 최신 결과는 `docs/superpowers/reports/2026-12-01-rust-matroska-audio-progress.md`를 따른다.

AAC 표본은 `Make-RustAacSamples.py <기준 FFmpeg> <표본 폴더>`와 `Make-RustAacBoundarySamples.py <기준 FFmpeg> <같은 표본 폴더>`로 생성한다. 미디어 검사의 `--audio`는 미지원 채널 배치를 포함해 비교하며, `--audio-aac-benchmark`는 같은 원본의 첫 반환·전체 읽기와 표본을 비교한다. `NativeAacAudioTests`는 외부 도구 없이 패딩·탐색·취소·실패·파일 수명을 검사한다. 현재 33조건 중 4조건이 실패하고 PNS·MP4 AAC·전체 오디오 이전과 처리량 최적화가 남아 있다. 비교 명령의 실패를 무시해 배포하지 않으며 `docs/superpowers/reports/2026-12-01-rust-aac-packet-progress.md`의 조건과 미완료 범위를 따른다.

MP4 AAC 표본은 `Make-RustMp4AudioSamples.py <기준 FFmpeg> <MKV AAC 표본 폴더> <MP4 표본 폴더>`와 `Make-RustMp4AudioBoundarySamples.py <기준 FFmpeg> <같은 MP4 폴더>`로 생성한다. 미디어 검사의 `--audio`로 표본·탐색을 비교하고 `--audio-aac-mp4-benchmark`로 전체 읽기·첫 출력·먼 위치 탐색을 측정한다. `NativeMp4AudioTests`는 외부 도구 없이 편집 목록·파일 경계·실패 복구를 검증한다. 패킷 읽기 자체의 비교는 `EZSHOT_MP4_AUDIO_FILE=<MP4 파일>`과 Rust의 `packet_io_benchmark -- --ignored --nocapture`로 실행한다. 분할 주소·교차 배치 표본은 `Make-RustMp4FragmentSamples.py <기준 FFmpeg> <같은 MP4 폴더>`로 추가하고 `NativeMp4FragmentTests`로 독립 손상·경계도 검사한다. 현재 일반·분할 MP4 오디오 직접 읽기를 연결했지만 52조건 중 6조건이 실패한다. 최신 수치·성능 퇴행과 남은 범위는 `docs/superpowers/reports/2026-12-01-rust-mp4-audio-progress.md`에 기록한다.

독립 오디오 표본률 변환은 `NativeAudioResamplerTests`와 Rust의 `audio_dsp` 검사로 확인한다. NumPy가 있는 Python으로 `scripts/Measure-RustAudioResampler.py <Rust DLL> <기준 FFmpeg> <결과 JSON> --benchmark`를 실행하면 60개 형식·경계 조건과 60초 전체 출력·성능을 비교한다. Windows에서 기준 도구는 숨김 실행되며 제품 필터는 FFmpeg를 호출하지 않는다. 현재 제품의 전체 오디오 합성 전환은 아직 남아 있다. 구체적인 측정 범위와 제한은 `docs/superpowers/reports/2026-12-01-rust-audio-resampling-progress.md`를 따른다.

독립 스테레오 변환·WAV 기록은 `NativeAudioOutputTests`와 Rust `audio_dsp` 검사로 확인한다. `scripts/Measure-RustStereoAudio.py <Rust DLL> <기준 FFmpeg> <결과 JSON> --benchmark`는 채널·표본률·짧은 입력 164조건, PCM16/float32 양자화 경계, 실제 파일 읽기·교차 성능을 비교한다. 이 도구에는 NumPy가 필요하지만 제품 Rust 처리기에는 필요하지 않다. 제품 전체 오디오 합성 전환은 아직 남아 있으며, 범위·RF64 검증 한계·최신 수치는 `docs/superpowers/reports/2026-12-01-rust-stereo-wave-output-progress.md`에 기록한다.

후속 연결: 타임라인 재생/합성 내보내기의 오디오 준비는 `NativeAudioComposition`이 원본 읽기부터 배속·합산·제한·WAV 저장까지 수행한다. `NativeAudioCompositionTests`, `NativeAudioTempoTests`, `NativeAudioMixTests`와 기존 동기화 검사를 사용한다. 실제 연결 성능은 `scripts/Measure-RustAudioComposition.py <Rust DLL> <기준 FFmpeg> <결과 JSON>`으로 두 대표 조건만 비교한다. 부품 비교에는 `Measure-RustAudioTempo.py`와 `Measure-RustAudioMix.py`를 사용하며 NumPy가 필요하다. 원본 오디오의 알려진 미해결 호환성과 최종 영상 출력 등은 남아 있다. 최신 결과와 기준 필터의 단일 채널 차이는 `docs/superpowers/reports/2026-12-01-rust-audio-composition-integration.md`를 따른다.

프록시 MP4 출력은 `NativeMp4Writer`가 프레임 색 변환·Windows H.264/AAC·MP4 인덱스 이동을 담당하며 제품 경로에서 FFmpeg를 호출하지 않는다. `NativeMp4WriterTests`는 실제 출력 비교와 제품 프록시·취소·게시를 검사한다. 비교용 FFmpeg는 검사에서만 사용한다. `scripts/Measure-RustMp4Output.py <Rust DLL> <기준 FFmpeg> <결과 JSON>`은 NumPy·psutil을 사용하는 단일 1080p 저장 비교이며 전체 편집기 성능 검사는 아니다. 일반 MP4 합성 출력과 GIF·녹화는 아직 전환 중이다. 구현·확인된 Windows 인덱스 문제·측정 범위는 `docs/superpowers/reports/2026-12-01-rust-mp4-proxy-integration.md`에 기록한다.

후속 일반 MP4 출력도 `NativeVideoFrameSource`와 같은 기록기에 연결했다. `NativeCompositionExportTests`는 FFmpeg 없는 실제 합성 출력·PNG 호환·취소·파일 보존을 검사한다. `EZSHOT_NATIVE_EXPORT_BENCHMARK=1`로 설정하고 `NativeCompositionExportBenchmarkTests`만 실행하면 기존 FFmpeg 중간 합성 방식과 대표 내보내기를 교차 비교하고 `artifacts/migration/composition-export/benchmark.json`에 기록한다. 원본은 기존 `media-sampling-final/samples/seek-1080-h264.mp4` 표본이며 빌드나 다른 검사와 동시에 측정하지 않는다. GIF·녹화 등 나머지 경로와 최종 배포는 미완료다. 최신 확인 범위·색 차이와 성능은 `docs/superpowers/reports/2026-12-01-rust-mp4-composition-integration.md`를 따른다.

후속 GIF 출력도 Rust 전역 팔레트·LZW 기록기로 연결했다. `NativeGifWriterTests`, `NativeCompositionExportTests`, `VideoEffectMediaTests`에서 실제 디코딩·색상·시간·효과·실패·취소를 검사한다. 위 성능 실행에 `EZSHOT_NATIVE_EXPORT_FORMAT=gif`를 추가하면 같은 대표 합성의 GIF 비교를 `artifacts/migration/composition-export/gif-benchmark.json`으로 기록한다. 제품은 FFmpeg를 호출하지 않으며 검사 기준 출력만 FFmpeg를 사용한다. 새 엔진 외에 GIF 라이브러리를 추가하지 않았다. 녹화 등 남은 경로와 최종 배포는 미완료이며 현재 범위는 `docs/superpowers/reports/2026-12-01-rust-gif-export-integration.md`를 따른다.

원본 정보·썸네일은 Rust로 연결했다. `FfmpegMediaMetadataProbeTests`, `NativeImportMediaTests`, `VideoTimelineMediaServiceTests.Thumbnail_CachesSingleSmallFrame`이 파일 길이·회전·픽셀 비율·PNG·캐시 계약을 검사한다. 실제 제품 경로에는 FFmpeg가 필요하지 않으며 표본 생성과 기준 비교에만 사용한다. 상세 범위는 `docs/superpowers/reports/2026-12-01-rust-import-thumbnail-integration.md`를 따른다. 녹화·파형 등 남은 FFmpeg 경로와 전체 백엔드·배포 이전은 아직 완료하지 않았다.

파형 파일 분석은 `NativeWaveform.AnalyzeFileAsync`와 `AnalyzeSummaryFileAsync`가 Rust에서 수행한다. `NativeWaveformFileTests`가 압축 음원·실제 서비스·시간 좌표·취소를 확인한다. 예전 FFmpeg 명령과 스트림 집계 어댑터는 검사 프로젝트 `Reference`로 옮겼다. 상세는 실제 재생 표본 좌표를 사용하므로 일부 MKV의 기존 입력 탐색 파형과 달라질 수 있으며 타일 캐시는 v5다. 근거와 남은 범위는 `docs/superpowers/reports/2026-12-01-rust-waveform-file-integration.md`에 기록한다. 전체 백엔드 이전·배포 제거는 계속 진행 중이다.

시스템 오디오 녹음의 기본 경로는 Rust WASAPI 실행부를 사용합니다. Windows 오디오 바인딩 외 별도 오디오 런타임을 추가하지 않습니다. UI 세션 API는 유지하며 화면 영상 녹화의 FFmpeg 제거는 아직 진행 중입니다. 확인 범위는 `docs/superpowers/reports/2026-12-01-rust-loopback-recording-integration.md`를 참고하세요.

Rust 녹화용 H.264·MKV 기록기를 추가했습니다. Windows MFT 제조사 식별과 비동기 출력, 직접 MKV 저장을 검사한 단계이며, 앱의 실제 화면 녹화 경로 전환은 아직 진행 중입니다. 진행 범위는 `docs/superpowers/reports/2026-12-01-rust-recording-mkv-encoder-progress.md`에 기록했습니다.

화면 녹화의 앱 경로는 NativeScreenRecorder에서 Rust GDI·Windows MFT·MKV 기록기를 사용합니다. NativeScreenRecorderTests와 RecordingStartupCoordinatorTests가 세션·실패·선택 정책을 검사하며 Rust의 media::record_encode::screen::tests는 프레임 누락 시 시각 보존을 확인합니다. 실제 화면을 캡처하는 검사가 아니므로 실기기 녹화 동등성과 최종 배포 완료를 뜻하지 않습니다. 최신 범위는 docs/superpowers/reports/2026-12-01-rust-screen-recording-integration.md를 참고하세요.

공유 RAM 예산의 계층 예약·반환·회수 우선순위와 캐시 보호 구간은 `NativeMemoryBudget`을 통해 Rust에서 계산합니다. `VideoPreviewMemory*`, `VideoPreviewFrameCache*`, `VideoPreviewCache*`, `VideoCachedExportFrames*`, `VideoPreviewRenderCoordinator*`, `NativeMemoryBudgetTests` 관리 검사와 Rust `memory_budget::tests`를 사용합니다. 프레임 배열과 나머지 조정 상태는 아직 관리 측에 있으며 전체 이전 완료를 뜻하지 않습니다. 범위는 `docs/superpowers/reports/2026-12-01-rust-memory-budget-integration.md`를 참고하세요.

후속 연결에서 완성 프레임 저장소는 `NativePixelBuffer`로 이전했고 캐시 반환용 강제 GC를 제거했습니다. 위 검사에 `NativePixelBufferTests`, 실제 영상 공급기의 `ApplicationAdapterUsesNativeFrames`·`EffectsAreLazyAndPreparedFrameOwnsPixels`, `VideoPlaybackSampleBufferTests`와 Rust `pixel_buffer::tests`를 함께 사용합니다. 큰 페이지의 실제 반환과 WinRT 샘플 소유권을 확인하며 전체 캐시 조정·백엔드 이전 완료를 뜻하지 않습니다. 최신 범위는 `docs/superpowers/reports/2026-12-01-rust-preview-pixel-storage.md`를 참고하세요.

캐시의 키·보관·임대·회수·풀 정책은 `NativeFrameCache`로 연결했습니다. 위 관리 검사 집합으로 현재/과거 프레임 재사용과 종료 수명을 확인합니다. 결과는 `artifacts/migration/cache-catalog/rust-cache-catalog.trx`, 변경 범위는 `docs/superpowers/reports/2026-12-01-rust-cache-catalog.md`를 참고하세요. 렌더 요청 조정과 계획 생성의 나머지 이전은 진행 중입니다.

렌더 우선순위 큐는 `NativeRenderQueue`로 연결했습니다. `VideoPreviewRenderCoordinatorTests`·`VideoCachedExportFramesTests`와 Rust `render_queue::tests`로 현재 프레임 우선·공유 요청 취소·고정 노드 상한을 확인합니다. 결과와 남은 정책 이전 범위는 `docs/superpowers/reports/2026-12-01-rust-render-queue.md`에 기록했습니다.

선행 렌더의 포커스·보류·압박 재개·누적 탐색은 `NativePreviewSchedule`, 같은 프레임의 요청 등록은 `NativeRenderQueue`로 이전했습니다. 위 관리 검사에 `SparseMetadataLimitStopsPrefetchButStillSuppliesRequiredLease`를 포함하고 Rust `preview_schedule::tests`·`render_queue::tests`를 사용합니다. 최종 연결 결과는 `artifacts/migration/preview-schedule/rust-preview-registry.trx`, 범위는 `docs/superpowers/reports/2026-12-01-rust-preview-scheduling-state.md`를 참고하세요. 비동기 완료 연결과 전체 백엔드 이전은 계속 진행 중입니다.

렌더 구간·키와 프레임 시간은 `NativePreviewPlan`·`NativePreviewTime`, 자르기·캔버스·수동 해상도 계산은 `NativePlacementGeometry`를 사용합니다. `NativePreviewPlanTests`·`NativePreviewTimeTests`·`NativeSpatialGeometryTests`가 보존한 기존 구현과 결과를 비교하며 직접 영향 검사·빌드 범위는 `docs/superpowers/reports/2026-12-01-rust-preview-plan-spatial-geometry.md`에 기록했습니다. 나머지 타임라인·이미지·저장 처리와 최종 배포 이전은 진행 중입니다.

복수 배치 변형과 영상·효과 이동은 `NativePlacementGroup`, 이동·크기 정렬 상태는 `NativePlacementSnap`을 사용합니다. 기존 배치 검사와 `NativePlacementInteractionTests`가 연속 입력·선택 제외·원본 속성·해제를 확인합니다. 결과와 남은 범위는 `docs/superpowers/reports/2026-12-01-rust-group-placement-snapping.md`를 참고하세요. 전체 이전 및 최종 배포 완료를 뜻하지 않습니다.

시간·배속은 `NativeTimelineTime`, 렌더용 컷 정규화는 `NativeTimelineNormalizer`, 활성 조회는 `NativeTimelineQuery`, 배속·영상 컷·트림·위치 계산은 `NativeTimelineEdit`를 사용합니다. `NativeTimelineTimeTests`, `NativeTimelineNormalizerTests`, `NativeTimelineQueryTests`, `NativeTimelineEditTests`와 기존 편집·미리보기·스냅 검사가 이전 구현과 직접 영향을 비교합니다. 최종 관련 검사 116개와 앱 빌드를 확인했으며 상세 범위는 `docs/superpowers/reports/2026-12-01-rust-timeline-commands.md`를 따릅니다. 편집 상태·이력과 나머지 백엔드·최종 배포 이전은 진행 중입니다.

현재 편집과 실행 취소·다시 실행은 `NativeTimelineHistory`가 소유합니다. 공개 현재 모델은 유지하며 내부 전달 형식은 프로젝트 JSON과 분리되어 있습니다. `NativeTimelineHistoryTests`와 기존 영상 편집 검사 204개, Rust `timeline_history::tests` 및 앱 빌드를 확인했습니다. 임시·교체·종료 시 `VideoTimelineEditor.Dispose`로 소유권을 반환하며 상세 범위는 `docs/superpowers/reports/2026-12-01-rust-timeline-history.md`를 참고하세요. 프로젝트 검증과 나머지 편집·이미지·저장·미디어 및 최종 배포 이전은 계속 진행 중입니다.

후속 프로젝트 검증은 `NativeTimelineValidation`으로 연결했습니다. `NativeTimelineValidationTests`가 보존한 기존 검증과 오류 우선순서·문자열·시간·영역·손상 입력을 비교합니다. 최종 편집 검사 215개와 저장·복구·미디어 서비스 검사 58개, Rust 이력 수명 검사 및 앱 빌드가 통과했습니다. 내부 전달 형식만 함께 갱신하고 프로젝트 JSON은 유지했으며 상세 범위는 `docs/superpowers/reports/2026-12-01-rust-project-validation.md`를 참고하세요. 나머지 편집 명령·이미지·저장·설정·미디어 호환성과 최종 배포 이전은 계속 진행 중입니다.

복수 선택 이동·효과 컷·복사/삭제·붙여넣기의 계산은 `NativeTimelineSelection`, 혼합 레이어 동기화·공통 재정렬은 `NativeTimelineLayers`를 사용합니다. `NativeTimelineSelectionTests`가 보존한 기존 구현과 배속·트랙·참조·오류·이력을 비교하며 최종 편집 검사 230개, 저장·복구·미디어 서비스 검사 58개 및 앱 빌드가 통과했습니다. 구체적인 변경과 남은 범위는 `docs/superpowers/reports/2026-12-01-rust-timeline-selection-layers.md`를 참고하세요. 나머지 단일 편집·캔버스·이미지·저장·설정·미디어 및 최종 배포 이전은 진행 중입니다.

전체 캔버스 변환은 `NativeTimelineCanvas`, 빈 구간 삽입·단일 목표 길이·효과 시간 계산은 `NativeTimelineCommands`를 사용합니다. `NativeCanvasCommandTests`를 포함한 관련 검사 248개와 앱 빌드가 통과했습니다. 사용자 결정에 따라 이미지 편집 오픈소스는 유지하며 PDB는 공통 게시·설치 단계에서 제외합니다. 공식 포터블 게시 목록과 범위 변경은 `docs/superpowers/reports/2026-12-01-rust-canvas-command-calculations.md`를 확인하세요. 남은 Rust 이전·미디어 호환성과 최종 배포·전체 비교는 계속 진행합니다.

설정·프로젝트·영상 목록의 파일 읽기는 `NativeFileReader`, 임시 파일 기록·디스크 반영·교체·정리는 `NativeAtomicFile`이 수행합니다. 기존 JSON 형식·비동기 API·스키마/백업 정책을 유지합니다. `NativeAtomicFileTests`와 기존 설정·프로젝트·목록·가져오기·세션 정리 검사 127개 및 앱 빌드가 통과했습니다. 변경 범위와 남은 정책 이전은 `docs/superpowers/reports/2026-12-01-rust-atomic-storage.md`를 참고하세요.

앱·영상 설정 보정과 창 크기는 `NativeSettingsPolicy`·`NativeVideoSettingsPolicy`, 이전 프로젝트 변환은 `NativeTimelineMigration`을 사용합니다. 기존 수치·반올림·오류·JSON·백업 계약을 유지하며 직접 영향 검사 125개 및 앱 빌드가 통과했습니다. `docs/superpowers/reports/2026-12-01-rust-settings-project-migration.md`에 비교 조건과 실제 .NET 10 런타임 기준을 기록했습니다. 이미지 편집 오픈소스는 사용자 결정에 따라 유지하며 나머지 백엔드 이전과 최종 배포·비교는 진행 중입니다.

패딩 정보가 있는 MP3는 Rust `container::mp3`·`media::audio::mp3`와 Windows MP3 변환기를 사용합니다. `scripts/Make-RustMp3Samples.py`로 만든 매니페스트를 미디어 비교 도구의 `--audio`에 전달하며 `--audio-mp3-benchmark`로 처리·탐색 시간을 측정합니다. 최종 표본 22개·오디오 회귀 35개와 앱 빌드를 확인했습니다. 전체 처리량의 남은 퇴행, 다른 오디오 형식과 최종 배포 미완료 범위는 `docs/superpowers/reports/2026-12-01-rust-mp3-packet-progress.md`를 확인하세요.

단일 모노·스테레오 Ogg Opus는 `container::opus`·`media::audio::opus`와 Windows Opus 변환기를 사용합니다. `scripts/Make-RustOpusSamples.py`는 기존 FFmpeg 내장 기준과 공식 libopus 실수 기준을 별도로 보존합니다. 후자의 전체 표본·탐색 비교는 미디어 비교 도구의 `--audio`로 실행하며 20개 표본·160개 탐색이 통과했습니다. 두 기준의 차이와 음성 모드 탐색 비용·미지원 범위는 `docs/superpowers/reports/2026-12-01-rust-opus-packet-progress.md`에 기록합니다. ShareX·Skia·HarfBuzz 유지 및 최종 배포 미완료 조건은 동일합니다.

제품 FFmpeg 실행기·명령 생성기는 시험의 `Reference/Recording`으로 옮겼습니다. 공식 포터블·설치 스크립트에서 FFmpeg 경로 인수·복사를 제거했으며 Rust DLL·이미지 고지와 제외 파일을 검사합니다. 포터블 281.02MiB의 실제 미디어 읽기 및 기준 XAML 해시를 확인했습니다. 최종 설치본 생성과 나머지 이전·전체 비교는 아직 남아 있으며 `docs/superpowers/reports/2026-12-01-rust-product-runtime-boundary.md`에 검사 범위를 기록합니다.

녹화 프로필·인코더 후보·저장 품질·예상 용량·배속 시간·구간은 `NativeRecordingPolicy`에서 계산합니다. 이전 계산은 Core 시험의 `Reference/RecordingPolicy`에 보존하며 관련 검사 214개와 서비스 연결 검사 202개 및 앱 빌드가 통과했습니다. `docs/superpowers/reports/2026-12-01-rust-recording-policy.md`에 비교 범위와 남은 작업을 기록합니다. 이미지 편집 오픈소스는 유지하며 이 단계에서는 포터블·설치본을 다시 게시하지 않았습니다.

영상 보관소의 복사·삭제·파일 복구는 `NativeLibraryFileTransaction`이 소유합니다. 저널은 공통 Rust 원자 저장기로 기록하며 목록 저장 성공 후에만 파일 작업을 확정합니다. 기존 저장 검사 124개·새 실패/연결 경로 검사 8개·네이티브 복사 중 취소 검사와 앱 빌드가 통과했습니다. 목록·사용권·루트 관리 정책의 남은 범위와 재현 방법은 `docs/superpowers/reports/2026-12-01-rust-library-file-transactions.md`를 확인하세요.

목록 색인·제외/삭제 계획·사용권은 `NativeLibraryCatalog`, 관리 루트 등록·소유 경로 검증은 `NativeLibraryRoots`가 소유합니다. 관련 검사 79개와 앱 빌드가 통과했으며 결과는 `docs/superpowers/reports/2026-12-01-rust-library-catalog-roots.md`에 있습니다. 보관소의 남은 디렉터리/백업 실행·메타데이터 검증과 전체 이전·최종 비교·설치본은 아직 진행 중입니다.


## Rust 공개 업데이트 배포

현재 Tauri/Rust 제품의 설치파일은 `scripts/Build-TauriRustInstaller.ps1`로 생성합니다. 정식 게시에는 `scripts/Publish-SignedUpdate.ps1 -Version 0.2.1`처럼 기존 릴리스보다 높은 버전을 지정합니다. 깨끗한 main 커밋이 GitHub main에 먼저 푸시되어 있어야 합니다. 서명용 개인키는 이 PC에만 보관하며 GitHub에는 올리지 않습니다. 자세한 신뢰 구조, 설정과 검증 범위는 [공개 업데이트 보고서](docs/superpowers/reports/2026-12-02-public-signed-updates.md)를 참고하세요.


## 현재 Rust/Tauri 설치파일과 대응 소스

Windows x64에서 Node.js 24, Rust 1.100.1, MSVC C++ 빌드 도구·Windows SDK, Inno Setup 6을 준비한다. 저장소 또는 소스 ZIP 루트에서 다음 명령을 실행한다. 첫 명령은 고정 버전의 Skia·HarfBuzz 네이티브 패키지를 준비한다.

```powershell
./scripts/Get-ReleaseNativeAssets.ps1
./scripts/Build-TauriRustInstaller.ps1 -Version 0.2.11 -OutputName EzShot-0-2-11 -UseSystemToolchain -NativeAssetsRoot "$PWD/artifacts/native-packages"
```

앱 내부 업데이트 버전, Windows 실행파일 버전, 설치파일, 대응 소스의 `source-build.json`은 같은 버전을 사용한다. Git 작업 폴더에서 생성한 소스에는 커밋과 변경 여부도 기록한다. 정식 릴리스는 깨끗한 main의 동일 커밋을 푸시한 뒤 `Publish-SignedUpdate.ps1`로 게시한다. 일반 재빌드에는 정식 업데이트 서명용 개인키가 필요하지 않다.

라이선스 고지는 Cargo의 고정 의존성에 포함된 파일에서 수집하며 `LICENCE` 표기도 인식한다. 원본 패키지에 전문이 없으면 `src/EzShot.Desktop/licenses/rust-supplemental/manifest.json`에서 정확한 버전·라이선스·원본 커밋·SHA-256을 확인한 로컬 고지만 사용한다. 수집 실패는 빌드 오류이며 빈 고지 목록을 배포하지 않는다. 보완 파일은 소스 ZIP에도 포함된다.
