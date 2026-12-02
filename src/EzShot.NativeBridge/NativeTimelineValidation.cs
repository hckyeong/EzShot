using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeTimelineValidation
{
    // Rust 검증의 오류 분류를 기존 공개 예외와 한국어 메시지로 변환합니다.
    public static void Validate(ReadOnlySpan<byte> project)
    {
        NativeBackend.EnsureCompatible();
        int status;
        fixed (byte* data = project) status = ValidateNative(data, (nuint)project.Length);
        if (status == 40) throw new InvalidDataException("영상 편집 상태의 내부 전달 형식이 유효하지 않습니다.");
        if (status == 50) throw new NotSupportedException("지원하지 않는 영상 프로젝트 버전입니다.");
        var message = status switch
        {
            51 => "영상 프로젝트 설정이 유효하지 않습니다.",
            52 => "빈 프로젝트 항목은 사용할 수 없습니다.",
            53 => "프로젝트 식별자 또는 트랙 이름이 유효하지 않습니다.",
            54 => "클립 구간 또는 참조가 유효하지 않습니다.",
            55 => "같은 트랙의 클립은 서로 겹칠 수 없습니다.",
            56 => "공통 레이어 순서 또는 트랙 식별자가 유효하지 않습니다.",
            57 => "배경색이 유효하지 않습니다.",
            58 => "보존된 캔버스 영역이 유효하지 않습니다.",
            59 => "효과 항목 또는 트랙이 유효하지 않습니다.",
            60 => "효과 식별자가 중복되었습니다.",
            61 => "효과 시간, 영역 또는 스타일이 유효하지 않습니다.",
            62 => "같은 트랙의 효과는 서로 겹칠 수 없습니다.",
            _ => null
        };
        if (message is not null) throw new ArgumentException(message);
        if (status is >= 10 and <= 17) NativePlacementGeometry.Check(status);
        else NativeTimelineTime.Check(status);
    }
    // 편집 상태 전달 버퍼는 호출 동안만 고정합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_validate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValidateNative(byte* project, nuint length);
}
