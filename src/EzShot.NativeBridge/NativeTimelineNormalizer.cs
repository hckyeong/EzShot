using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineEntry
{
    private readonly Guid _track, _asset, _placement;
    private readonly NativeTimelineClip _time;
    // 정규화 판단에 필요한 연결 식별자와 시간만 전달합니다.
    public NativeTimelineEntry(Guid track, Guid asset, Guid placement, NativeTimelineClip time) =>
        (_track, _asset, _placement, _time) = (track, asset, placement, time);
}
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeNormalizationPlacement
{
    private readonly Guid _id;
    private readonly NativeRect _bounds;
    private readonly NativeCrop _crop;
    private readonly uint _flags, _reserved;
    // 비율 유지 편집 옵션은 제외하고 실제 픽셀 속성과 널 상태만 전달합니다.
    public NativeNormalizationPlacement(Guid id, NativeRect bounds, NativeCrop crop, bool stretch, bool cropped, bool isNull = false) =>
        (_id, _bounds, _crop, _flags, _reserved) = (id, bounds, crop, (stretch ? 1u : 0u) | (cropped ? 2u : 0u) | (isNull ? 4u : 0u), 0);
}
[StructLayout(LayoutKind.Sequential)]
public struct NativeNormalizedClip { public nuint Index; public long SourceOut; }

public static unsafe partial class NativeTimelineNormalizer
{
    private const string Library = "ezshot_native";
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal NativeTimelineEntry* Entries; internal nuint Count;
        internal Guid* Tracks; internal nuint TrackCount;
        internal NativeNormalizationPlacement* Placements; internal nuint PlacementCount;
        internal double Speed; internal uint Audio, Reserved;
    }

    private sealed class Batch : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal readonly int Count;
        // 결과 포인터를 즉시 소유하고 배열 크기 변환 실패에도 반환합니다.
        internal Batch(in Input input) : base(true)
        {
            var status = CreateNative(in input, out var pointer, out var count);
            if (status == 8) throw new InvalidOperationException("원본 배치가 없거나 같은 식별자가 중복되어 있습니다.");
            if (status == 9) throw new NullReferenceException();
            NativeTimelineTime.Check(status);
            SetHandle(pointer);
            try { Count = checked((int)count); } catch { Dispose(); throw; }
        }
        // 임시 정규화 결과를 즉시 해제합니다.
        protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    }

    // 한 번의 계산으로 연속 컷 정규화를 완료하고 원본 인덱스와 끝 시각만 받습니다.
    public static NativeNormalizedClip[] Normalize(ReadOnlySpan<NativeTimelineEntry> entries, ReadOnlySpan<Guid> tracks,
        ReadOnlySpan<NativeNormalizationPlacement> placements, double speed, bool audio)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativeTimelineEntry* clips = entries)
        fixed (Guid* trackIds = tracks)
        fixed (NativeNormalizationPlacement* placementData = placements)
        {
            var input = new Input { Entries = clips, Count = (nuint)entries.Length, Tracks = trackIds, TrackCount = (nuint)tracks.Length,
                Placements = placementData, PlacementCount = (nuint)placements.Length, Speed = speed, Audio = audio ? 1u : 0u };
            using var batch = new Batch(in input);
            var results = new NativeNormalizedClip[batch.Count];
            fixed (NativeNormalizedClip* output = results) NativeBackend.Check(CopyNative(batch, output, (nuint)results.Length));
            return results;
        }
    }
    // 원본 정보로 정규화 결과를 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_timeline_normalize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(in Input input, out nint result, out nuint count);
    // 정확한 결과 배열로 메타데이터를 복사합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_timeline_normalized_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CopyNative(Batch batch, NativeNormalizedClip* output, nuint capacity);
    // 임시 결과의 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_timeline_normalized_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint batch);
}
