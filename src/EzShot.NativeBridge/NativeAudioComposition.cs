using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public sealed record NativeAudioClip(string Path, long SourceInTicks, long SourceOutTicks,
    long AudioOffsetTicks, long StartTicks, long EndTicks, double Speed);

public static partial class NativeAudioComposition
{
    // 원본·시간 계획을 고정해 UI 스레드 밖에서 전체 오디오 렌더를 시작합니다.
    public static Task RenderAsync(IReadOnlyList<NativeAudioClip> clips, long durationTicks, string pendingPath,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(clips); ArgumentException.ThrowIfNullOrWhiteSpace(pendingPath);
        var snapshot = clips.ToArray(); var path = Path.GetFullPath(pendingPath);
        return Task.Run(() => Render(snapshot, durationTicks, path, true, token), token);
    }

    // 단일 영상 저장·프록시는 기존 경로처럼 추가 음량 제한 없이 시간 배치와 배속만 처리합니다.
    public static Task RenderPreservingVolumeAsync(IReadOnlyList<NativeAudioClip> clips, long durationTicks, string pendingPath,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(clips); ArgumentException.ThrowIfNullOrWhiteSpace(pendingPath);
        var snapshot = clips.ToArray(); var path = Path.GetFullPath(pendingPath);
        return Task.Run(() => Render(snapshot, durationTicks, path, false, token), token);
    }

    // 경로 메모리는 네이티브 호출 동안만 고정하고 작업 종료·취소 뒤 모두 반환합니다.
    private static unsafe void Render(NativeAudioClip[] clips, long durationTicks, string pendingPath, bool limiter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        var pins = new GCHandle[clips.Length]; var descriptors = new Clip[clips.Length]; var cancellation = GCHandle.Alloc(token);
        try
        {
            for (var index = 0; index < clips.Length; index++)
            {
                var clip = clips[index]; ArgumentNullException.ThrowIfNull(clip);
                ArgumentException.ThrowIfNullOrWhiteSpace(clip.Path);
                var path = Path.GetFullPath(clip.Path);
                pins[index] = GCHandle.Alloc(path, GCHandleType.Pinned);
                descriptors[index] = new Clip {
                    Path = (char*)pins[index].AddrOfPinnedObject(), PathLength = (nuint)path.Length,
                    SourceIn = clip.SourceInTicks, SourceOut = clip.SourceOutTicks, AudioOffset = clip.AudioOffsetTicks,
                    Start = clip.StartTicks, End = clip.EndTicks, Speed = clip.Speed
                };
            }
            fixed (Clip* source = descriptors)
            fixed (char* output = pendingPath)
                NativeBackend.Check(RenderNative(source, (nuint)descriptors.Length, durationTicks, output,
                    (nuint)pendingPath.Length, limiter ? 1u : 0u, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally
        {
            foreach (var pin in pins) if (pin.IsAllocated) pin.Free();
            cancellation.Free();
        }
    }

    // 네이티브 작업 완료 대기 중 취소 상태를 전달합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) =>
        ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Clip
    {
        internal char* Path; internal nuint PathLength;
        internal long SourceIn, SourceOut, AudioOffset, Start, End;
        internal double Speed;
    }

    // C ABI가 원본 읽기·필터·시간 배치·합산·완료 파일 생성을 소유합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_audio_composition_render_options")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int RenderNative(Clip* clips, nuint count, long duration,
        char* output, nuint outputLength, uint limiter, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
}
