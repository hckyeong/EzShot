using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
internal readonly unsafe struct NativeTimelineRange
{
    private readonly void* _data;
    private readonly nuint _length;
    // 호출 수명 안에서 고정한 배열 주소와 원소 개수만 전달합니다.
    internal NativeTimelineRange(void* data, int length) { _data = data; _length = (nuint)length; }
}
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineSelectionItem
{
    private readonly Guid _id, _track, _placement;
    private readonly long _start, _end;
    // 선택 계산에 필요한 참조와 시간만 전달하며 원본 픽셀은 포함하지 않습니다.
    public NativeTimelineSelectionItem(Guid id, Guid track, Guid placement, long start, long end) =>
        (_id, _track, _placement, _start, _end) = (id, track, placement, start, end);
}
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineMovement
{
    public readonly Guid Track;
    public readonly long Start, End;
    public readonly uint DuplicatePlacement;
    private readonly uint _reserved;
}
public sealed record NativeTimelineMovementResult(NativeTimelineMovement[] Clips, NativeTimelineMovement[] Effects, byte[] Tracks, byte[] EffectTracks);
public sealed record NativeTimelineSelectionFilter(byte[] Clips, byte[] Effects, byte[] Tracks, byte[] EffectTracks, byte[] Placements, byte[] Layers);
public sealed record NativeTimelinePasteResult(NativeTimelineClip[] Clips, NativeTimelineMovement[] Effects);

public static unsafe partial class NativeTimelineSelection
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PasteInput
    {
        internal NativeTimelineRange Clips, Effects, Current;
        internal NativeTimelineSettings Settings;
        internal double SourceSpeed;
        internal long Time;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FilterInput
    {
        internal NativeTimelineRange Clips, Effects, Tracks, EffectTracks, Placements, Layers, SelectedClips, SelectedEffects;
        internal uint Remove, Reserved;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal NativeTimelineRange Clips, Effects, Tracks, EffectTracks, SelectedClips, SelectedEffects;
        internal double Speed;
        internal long Delta;
        internal int Offset;
        internal uint Reserved;
    }
    // 선택·이동의 오류 종류와 기존 공개 메시지·매개변수 이름을 유지합니다.
    internal static void Check(int status)
    {
        switch (status)
        {
            case 33: throw new ArgumentException("편집 시간이 표현 범위를 벗어납니다.");
            case 70: throw new ArgumentException("선택한 항목을 찾을 수 없습니다.", "ids");
            case 71: throw new ArgumentException("영상과 효과를 함께 선택한 경우 수평으로만 이동할 수 있습니다.");
            case 72: throw new ArgumentException("이동 시간이 표현 범위를 벗어납니다.", new OverflowException());
            case 73: throw new ArgumentException("이동할 호환 트랙이 없습니다.");
            case 77: throw new InvalidOperationException("Sequence contains no elements");
            case 78: throw new ArgumentOutOfRangeException("at");
            case 79: throw new OverflowException("TimeSpan overflowed because the duration is too long.");
            default: NativeTimelineEdit.Check(status); break;
        }
    }
    // 다른 프로젝트에서 복사한 조각의 시간·배속을 대상 타임라인에 맞춰 받습니다.
    public static NativeTimelinePasteResult Paste(ReadOnlySpan<NativeTimelineClip> clips, ReadOnlySpan<NativeTimelineSelectionItem> effects,
        ReadOnlySpan<NativeTimelineClip> current, NativeTimelineSettings settings, double sourceSpeed, long time)
    {
        NativeBackend.EnsureCompatible(); var result = new NativeTimelineClip[clips.Length]; var resultEffects = new NativeTimelineMovement[effects.Length];
        fixed (NativeTimelineClip* c = clips)
        fixed (NativeTimelineSelectionItem* e = effects)
        fixed (NativeTimelineClip* t = current)
        fixed (NativeTimelineClip* output = result)
        fixed (NativeTimelineMovement* outputEffects = resultEffects)
        {
            var input = new PasteInput { Clips = new(c, clips.Length), Effects = new(e, effects.Length), Current = new(t, current.Length),
                Settings = settings, SourceSpeed = sourceSpeed, Time = time };
            Check(PasteNative(in input, output, outputEffects));
        }
        return new(result, resultEffects);
    }
    // 복사·삭제 후 남길 조각과 연결 모델의 인덱스 표시를 네이티브에서 받습니다.
    public static NativeTimelineSelectionFilter Filter(ReadOnlySpan<NativeTimelineSelectionItem> clips, ReadOnlySpan<NativeTimelineSelectionItem> effects,
        ReadOnlySpan<Guid> tracks, ReadOnlySpan<Guid> effectTracks, ReadOnlySpan<Guid> placements, ReadOnlySpan<Guid> layers,
        ReadOnlySpan<Guid> selectedClips, ReadOnlySpan<Guid> selectedEffects, bool remove)
    {
        NativeBackend.EnsureCompatible();
        var result = new byte[checked(clips.Length + effects.Length + tracks.Length + effectTracks.Length + placements.Length + layers.Length)];
        fixed (NativeTimelineSelectionItem* c = clips)
        fixed (NativeTimelineSelectionItem* e = effects)
        fixed (Guid* t = tracks)
        fixed (Guid* et = effectTracks)
        fixed (Guid* p = placements)
        fixed (Guid* l = layers)
        fixed (Guid* sc = selectedClips)
        fixed (Guid* se = selectedEffects)
        fixed (byte* output = result)
        {
            var input = new FilterInput { Clips = new(c, clips.Length), Effects = new(e, effects.Length), Tracks = new(t, tracks.Length),
                EffectTracks = new(et, effectTracks.Length), Placements = new(p, placements.Length), Layers = new(l, layers.Length),
                SelectedClips = new(sc, selectedClips.Length), SelectedEffects = new(se, selectedEffects.Length), Remove = remove ? 1u : 0u };
            Check(FilterNative(in input, output, (nuint)result.Length));
        }
        var offset = 0;
        return new(Take(result, ref offset, clips.Length), Take(result, ref offset, effects.Length), Take(result, ref offset, tracks.Length),
            Take(result, ref offset, effectTracks.Length), Take(result, ref offset, placements.Length), Take(result, ref offset, layers.Length));
    }
    // 결과 버퍼를 같은 입력 배열의 길이에 맞춰 나눕니다.
    private static byte[] Take(byte[] result, ref int offset, int count)
    {
        var value = result.AsSpan(offset, count).ToArray(); offset += count; return value;
    }
    // 네이티브에서 검증·중복 제거한 선택을 원래 열거 순서로 받습니다.
    public static Guid[] Validate(ReadOnlySpan<Guid> selected, ReadOnlySpan<Guid> available)
    {
        NativeBackend.EnsureCompatible(); var result = new Guid[selected.Length];
        fixed (Guid* ids = selected)
        fixed (Guid* all = available)
        fixed (Guid* output = result)
        {
            Check(ValidateNative(new(ids, selected.Length), new(all, available.Length), output, out var count));
            Array.Resize(ref result, checked((int)count));
        }
        return result;
    }
    // 시간·트랙 이동과 배치 분리·빈 행 정리를 한 번의 호출로 받습니다.
    public static NativeTimelineMovementResult? Move(ReadOnlySpan<NativeTimelineSelectionItem> clips, ReadOnlySpan<NativeTimelineSelectionItem> effects,
        ReadOnlySpan<Guid> tracks, ReadOnlySpan<Guid> effectTracks, ReadOnlySpan<Guid> selectedClips, ReadOnlySpan<Guid> selectedEffects,
        double speed, long delta, int offset)
    {
        NativeBackend.EnsureCompatible();
        var moved = new NativeTimelineMovement[clips.Length]; var movedEffects = new NativeTimelineMovement[effects.Length];
        var retained = new byte[tracks.Length]; var retainedEffects = new byte[effectTracks.Length];
        fixed (NativeTimelineSelectionItem* c = clips)
        fixed (NativeTimelineSelectionItem* e = effects)
        fixed (Guid* t = tracks)
        fixed (Guid* et = effectTracks)
        fixed (Guid* sc = selectedClips)
        fixed (Guid* se = selectedEffects)
        fixed (NativeTimelineMovement* mc = moved)
        fixed (NativeTimelineMovement* me = movedEffects)
        fixed (byte* rt = retained)
        fixed (byte* re = retainedEffects)
        {
            var input = new Input { Clips = new(c, clips.Length), Effects = new(e, effects.Length), Tracks = new(t, tracks.Length),
                EffectTracks = new(et, effectTracks.Length), SelectedClips = new(sc, selectedClips.Length), SelectedEffects = new(se, selectedEffects.Length),
                Speed = speed, Delta = delta, Offset = offset };
            Check(MoveNative(in input, mc, me, rt, re, out var changed));
            return changed == 0 ? null : new(moved, movedEffects, retained, retainedEffects);
        }
    }
    // 실제로 컷할 수 있는 효과의 위치만 네이티브 판정으로 반환합니다.
    public static byte[] SplitEffects(ReadOnlySpan<NativeTimelineSelectionItem> effects, ReadOnlySpan<Guid> selected, NativeTimelineSettings settings, long target)
    {
        NativeBackend.EnsureCompatible(); var result = new byte[effects.Length];
        fixed (NativeTimelineSelectionItem* items = effects)
        fixed (Guid* ids = selected)
        fixed (byte* output = result)
            Check(SplitNative(new(items, effects.Length), new(ids, selected.Length), settings, target, output));
        return result;
    }
    // 선택 참조의 검사와 중복 제거를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_selection_validate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValidateNative(NativeTimelineRange selected, NativeTimelineRange available, Guid* result, out nuint count);
    // 전체 이동 결과를 관리 버퍼에 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_selection_move")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MoveNative(in Input input, NativeTimelineMovement* clips, NativeTimelineMovement* effects, byte* tracks, byte* effectTracks, out uint changed);
    // 효과별 컷 가능 여부를 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_effect_split")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SplitNative(NativeTimelineRange effects, NativeTimelineRange selected, NativeTimelineSettings settings, long target, byte* result);
    // 선택 조각과 연결 참조의 결과를 한 버퍼로 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_selection_filter")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FilterNative(in FilterInput input, byte* result, nuint length);
    // 붙여넣기의 변경 시간과 배속만 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_selection_paste")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PasteNative(in PasteInput input, NativeTimelineClip* clips, NativeTimelineMovement* effects);
}
