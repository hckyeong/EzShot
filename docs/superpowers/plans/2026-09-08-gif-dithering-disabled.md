# GIF 디더링 끄기

작성일: 2026-09-08

상태: 구현·자동 검사·실제 GIF 변환·Release 빌드·설치 파일 및 대응 소스 검증 완료

## 원인과 적용 범위

기존 GIF 변환은 `paletteuse=dither=bayer`를 사용한다. 이 옵션은 색상 표현을 위해 규칙적인 픽셀 무늬를 만들어 단색 배경에서도 격자가 보일 수 있다. 앞선 동일 팔레트 비교 표본에서는 원본 단색 영역이 Bayer 결과에서 15색, 디더링을 끈 결과에서 1색으로 확인됐다. 이는 무손실 합성 표본을 사용한 결과이며 사용자 원본 녹화의 복원 결과는 아니다.

사용자 요청에 따라 시험한 `dither=none`을 제품 GIF 저장에 적용한다. [FFmpeg의 paletteuse 문서](https://ffmpeg.org/ffmpeg-filters.html#paletteuse)를 기준으로 디더링만 끄고 팔레트 색 수, 크기, 프레임률, 트림, 배속, 차분 프레임 최적화는 유지한다. 색 수 제한 때문에 그라데이션의 색 경계는 남을 수 있다.

## 변경 계획

1. 원시 영상 전체 저장·트림 저장, 인코딩된 영상 저장·배속 저장의 네 명령 생성 위치에서 디더링을 끈다.
2. 해당 함수의 한국어 설명과 기존 명령 검사 기대값을 갱신한다. 공개 API와 설정 화면은 유지한다.
3. 실제 제품 명령 생성기와 포함된 FFmpeg로 무손실 표본을 변환하고 전체·트림·배속 결과의 크기, 길이, 단색 영역을 확인한다.
4. 관련 회귀 검사와 Release x64 빌드를 마친 후 설치 파일·대응 소스를 생성하고 게시 DLL 및 소스 해시를 검증한다.

## 수정 대상

- `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
- `tests/EzShot.Core.Tests/Recording/FfmpegPlaybackSpeedTests.cs`
- 본 계획서와 문서 인덱스

## 완료 확인

- [x] 네 GIF 명령 생성 위치와 기존 검사 갱신.
- [x] 자동 검사와 실제 GIF 변환 검증.
- [x] Release 빌드·설치 파일·대응 소스 검증.
- [x] 최종 결과 기록.

## 검증 결과

- FFmpeg 명령·배속 관련 기존 자동 검사 68개 통과.
- Release x64 솔루션 빌드 경고 0개·오류 0개.
- 실제 제품 명령으로 원시 전체 저장의 두 오버로드, 원시 트림, 인코딩 입력 전체·트림·2배속의 GIF 6개를 생성하고 재디코딩했다.
- 모두 768×432로 생성됐다. 전체 결과 60프레임·4초, 트림 결과 30프레임·2초, 배속 결과 15프레임·1초로 예상과 일치했다.
- 모든 결과의 전체 프레임에서 회색 단색 영역이 1색을 유지했다. 같은 원본의 이전 Bayer 대조군은 해당 영역이 15색이었다. 생성 결과도 직접 열어 배경 격자가 제거된 것을 확인했다.
- 사용자 원본 녹화의 재변환과 앱 화면 조작 검수는 수행하지 않았다.

[자동 검사](../../../output/gif-dither-fix-qa/gif-dither.trx), [실제 변환 결과](../../../output/gif-dither-fix-qa/actual-encoding-result.json), [빌드 기록](../../../output/gif-dither-fix-qa/release-build.log), [제품 명령으로 생성한 GIF](../../../output/gif-dither-fix-qa/encoded-full.gif).

## 배포 파일

- [설치 파일](../../../artifacts/installer/EzShotSetup.exe): 117,684,420바이트, 약 112.2MiB.
- 설치 파일 SHA-256: `99C49177A9EC09563BF7387671B7DCE221FAB18974B135BCA501AC176DEBB425`.
- [대응 소스](../../../artifacts/installer/EzShot-Source.zip): 소스 307개와 메타데이터 2개.
- 검증한 Core DLL과 게시본의 SHA-256: `A4EFE2DDC3A6259F9DFF7E3715FF7557760D1AA4E8327D181EEF64D2075F2707`.

설치 파일·게시 DLL·대응 소스·현재 작업 트리의 해시 일치와 필수 런타임·라이선스 고지 포함을 확인했다. 앞서 수정한 빈 WAV의 영상 전용 저장도 포함한다. 실제 설치는 실행하지 않았다. 소스 묶음의 최종 해시는 [설치물 검증 기록](../../../output/gif-dither-fix-qa/installer-result.json)에 보존한다.
