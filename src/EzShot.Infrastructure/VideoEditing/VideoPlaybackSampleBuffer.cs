using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Streams;

namespace EzShot.Infrastructure.VideoEditing;

// Windows 재생기의 샘플 소유권에 맞춰 원본 메모리를 한 번만 전달합니다.
public static class VideoPlaybackSampleBuffer
{
    // 같은 WinRT 저장소의 스트림에 직접 써서 중간 관리 배열 생성을 막습니다.
    public static IBuffer Copy(ReadOnlyMemory<byte> pixels)
    {
        var buffer = new Windows.Storage.Streams.Buffer(checked((uint)pixels.Length)) { Length = checked((uint)pixels.Length) };
        using (var stream = buffer.AsStream()) stream.Write(pixels.Span);
        return buffer;
    }
}
