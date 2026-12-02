# Rust 미리보기 픽셀 저장소 연결

작성일: 2026-12-01. 전체 백엔드 이전은 진행 중이다.

## 변경

완성 프레임 캐시의 관리 `byte[]` 할당을 Rust가 소유하는 `NativePixelBuffer`로 전환했다. 64KiB 이상 픽셀은 Windows 가상 메모리로, 그보다 작은 픽셀은 정렬된 Rust 힙으로 할당한다. 큰 프레임은 마지막 소유권 반환 시 주소 예약과 실제 페이지를 함께 해제한다.

기존 렌더·재생·내보내기의 `Memory<byte>` 계약은 `MemoryManager<byte>`로 유지한다. 같은 프레임의 조회와 복제 임대는 동일 저장소를 공유한다. `Pin`마다 Rust 공유 소유권을 추가하므로 캐시나 원래 소유자가 먼저 닫혀도 고정 주소는 유지된다. 고정된 버퍼는 렌더용 풀에서 재사용하지 않는다. 실제 마지막 해제 시에만 공유 RAM 예약과 할당량을 반환하고, 편집창의 캐시 종료 완료도 그때 알린다.

이전의 관리 픽셀 배열을 회수하기 위해 사용하던 `VideoPreviewMemoryRelease`와 캐시 종료·상한 축소·압력 회수의 강제 GC 호출을 제거했다. 운영체제 감시, 상한, 필수 공급 공간, 이전 프레임 재사용 정책은 유지한다. 작은 캐시 메타데이터나 다른 관리 객체를 모두 네이티브로 이전했다는 뜻은 아니다.

WinRT 재생 샘플의 `byte[]` 전제도 `Memory<byte>`로 변경했다. `VideoPlaybackSampleBuffer`가 원본에서 Windows 샘플 저장소로 한 번 복사한다. 기존 Windows 재생기용 복사는 유지하며 중간 관리 배열을 추가하지 않는다. 샘플 처리 완료에 따른 별도 메모리 예약 반환과 표시 시각은 유지한다.

## 확인

- 캐시·예산·현재 프레임 공급·내보내기·독립 고정 수명 검사 **89개 통과**.
- 실제 영상·효과를 관리 버퍼와 Rust 버퍼에 렌더해 같은 픽셀을 확인한 검사 **3개 통과**.
- 원본 Rust 프레임 해제 후 실제 WinRT 샘플의 바이트와 시각 유지 검사 **1개 통과**. 창을 생성하거나 화면을 조작하지 않았다.
- Rust 검사 **1개 통과**. 1MiB 페이지의 마지막 소유권 반환 후 `VirtualQuery`의 `MEM_FREE`를 확인했다.
- Rust 형식·정적 검사 통과. 앱 Release x64 빌드 통과, 경고·오류 0개.

결과는 `artifacts/migration/pixel-buffer/rust-pixel-buffer.trx`, `rust-pixel-source.trx`, `rust-winrt-buffer.trx`에 기록했다. 검사 초기의 `Array.Fill` 두 곳과 실제 재생 샘플의 배열 가정은 발견한 컴파일 오류를 수정한 뒤 다시 확인했다. 제품에 배열 복사 우회를 추가하지 않았다.

## 남은 범위

프레임 키·보관 목록·재사용 순서와 렌더 요청 조정기는 아직 추가 이전이 필요하다. 이미지 편집·타임라인 명령·파일과 설정 저장·미디어 호환성 보완·최종 배포 및 성능 비교도 남아 있다. 이번 결과는 장시간 실제 재생이나 대용량 프로젝트 전체의 성능 개선률을 증명하지 않으며 최종 설치본은 생성하지 않았다.

## 공식 근거

큰 버퍼의 전체 주소 반환은 [Windows VirtualFree 규약](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualfree)을 따른다. 독립 고정 수명은 [.NET MemoryHandle의 IPinnable 계약](https://learn.microsoft.com/en-us/dotnet/api/system.buffers.memoryhandle?view=net-10.0)을 사용한다. Windows 재생 버퍼는 [IBuffer와 같은 메모리를 가리키는 AsStream](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.windowsruntime.windowsruntimebufferextensions.asstream?view=dotnet-uwp-10.0)을 통해 채운다.
