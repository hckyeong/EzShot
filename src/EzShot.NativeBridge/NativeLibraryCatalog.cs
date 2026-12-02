using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public sealed record NativeLibraryItem(Guid Id, int Ownership, bool Removed, bool Deleted, int AudioKind, string Video, string? Audio);
public enum NativeLibraryPlanKind : uint { RemoveExternal, RemoveMissing, Erase, Tombstone, LiveManaged, Deleted, TimelineRemoved }
public enum NativeLibraryQueryKind : uint { EnsureNew, Registered, Exists, SharesOtherLive, SharesAny, RestoreDeletion, SharesOther }

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeLibraryChoice
{
    public readonly Guid Id;
    public readonly int Index;
    public readonly uint Flags;
}
public sealed record NativeLibraryPlan(NativeLibraryChoice[] Choices, int Target);

public sealed unsafe partial class NativeLibraryCatalog : SafeHandleZeroOrMinusOneIsInvalid
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        internal Guid Id;
        internal int Ownership;
        internal uint Flags;
        internal int AudioKind;
        internal uint VideoStart, VideoLength, AudioStart, AudioLength;
    }

    // 목록 정책의 공개 예외와 안내 문구를 유지합니다.
    private static void Check(int status)
    {
        switch (status)
        {
            case 240: throw new InvalidOperationException("캡처 원본은 영구 삭제 확인이 필요합니다.");
            case 241: throw new InvalidOperationException("원본이 있는 영상은 기존 삭제 명령을 사용해야 합니다.");
            case 242: throw new InvalidOperationException("가져온 영상의 원본은 영구 삭제할 수 없습니다.");
            case 243: throw new InvalidOperationException("사용 중인 영상 원본은 삭제할 수 없습니다.");
            case 244: throw new InvalidOperationException("사용할 영상 원본이 없습니다.");
            case 245: throw new InvalidOperationException("사용 중인 영상 보관소는 초기화할 수 없습니다.");
            case 247: throw new InvalidOperationException("이미 등록된 원본 식별자입니다.");
            case 249: throw new InvalidDataException("중복 원본 식별자입니다.");
            case 250: throw new OverflowException();
            default: NativeBackend.Check(status); break;
        }
    }

    // 빈 목록과 사용권을 보관하는 네이티브 상태를 생성합니다.
    public NativeLibraryCatalog() : base(true)
    {
        NativeBackend.EnsureCompatible();
        Check(CreateNative(out var handle));
        SetHandle(handle);
    }

    public sealed class PreparedSnapshot : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 경로를 한 문자열로 묶고 디스크 저장 전에 새 목록의 메모리와 색인을 준비합니다.
        internal PreparedSnapshot(IReadOnlyList<NativeLibraryItem> items) : base(true)
        {
            NativeBackend.EnsureCompatible();
            var text = new StringBuilder();
            var entries = new Entry[items.Count];
            for (var index = 0; index < entries.Length; index++)
            {
                var item = items[index];
                var video = Path.GetFullPath(item.Video);
                var audio = item.Audio is null ? string.Empty : Path.GetFullPath(item.Audio);
                entries[index] = new Entry { Id = item.Id, Ownership = item.Ownership,
                    Flags = (item.Removed ? 1u : 0u) | (item.Deleted ? 2u : 0u), AudioKind = item.AudioKind,
                    VideoStart = (uint)text.Length, VideoLength = (uint)video.Length };
                text.Append(video);
                entries[index].AudioStart = (uint)text.Length;
                entries[index].AudioLength = (uint)audio.Length;
                text.Append(audio);
            }
            var paths = text.ToString();
            fixed (Entry* input = entries)
            fixed (char* data = paths)
            {
                Check(PrepareNative(new(input, entries.Length), new(data, paths.Length), out var handle));
                SetHandle(handle);
            }
        }
        // 사용하지 않은 준비 결과도 예외·취소 경로에서 반환합니다.
        protected override bool ReleaseHandle() => PreparedDestroyNative(handle) == 0;
    }

    // 새 목록을 준비하되 현재 공개 목록과 사용권은 변경하지 않습니다.
    public PreparedSnapshot Prepare(IReadOnlyList<NativeLibraryItem> items) => new(items);

    // 저장 성공 뒤 추가 할당 없이 준비된 목록을 공개합니다.
    public void Publish(PreparedSnapshot prepared) => Check(PublishNative(this, prepared));

    private sealed class PlanHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal readonly int Count, Target;
        // 조회 시점의 독립 계획을 받아 길이 변환 실패에도 소유권을 반환합니다.
        internal PlanHandle(NativeLibraryCatalog owner, NativeLibraryPlanKind kind, Guid id) : base(true)
        {
            Check(PlanNative(owner, (uint)kind, id, out var handle, out var length, out Target));
            SetHandle(handle);
            try { Count = checked((int)length); } catch { Dispose(); throw; }
        }
        // 임시 계획 배열을 반환합니다.
        protected override bool ReleaseHandle() => PlanDestroyNative(handle) == 0;
    }

    // 독립 식별자·인덱스·상태 계획을 관리 DTO 연결 계층에 전달합니다.
    public NativeLibraryPlan Plan(NativeLibraryPlanKind kind, Guid id = default)
    {
        using var plan = new PlanHandle(this, kind, id);
        var choices = new NativeLibraryChoice[plan.Count];
        fixed (NativeLibraryChoice* output = choices) Check(PlanCopyNative(plan, output, (nuint)choices.Length));
        return new(choices, plan.Target);
    }

    // 기존 사용권과 삭제 예약 사이의 충돌 판단을 Rust에 맡깁니다.
    private int Lease(uint mode, Guid id = default, uint flags = 0)
    {
        Check(LeaseNative(this, mode, id, flags, out var result));
        return result;
    }

    // 삭제 작업 동안 새 사용권 발급을 차단하고 대상의 현재 인덱스를 반환합니다.
    public int ReserveDeletion(Guid id, bool retainRecord, bool referenced) => Lease(2, id, (retainRecord ? 1u : 0u) | (referenced ? 2u : 0u));
    // 성공·실패 모두에서 삭제 예약을 해제합니다.
    public void ReleaseDeletion(Guid id) => Lease(3, id);
    // 세션 정리는 전체 원본이 사용 중이 아닐 때만 예약합니다.
    public void ReserveAll() => Lease(4);
    // 세션 정리의 모든 미사용 예약을 해제합니다.
    public void ReleaseAll() => Lease(5);

    // 사용권이 살아 있는 동안 네이티브 목록의 소유자도 유지합니다.
    private sealed class AssetLease(NativeLibraryCatalog owner, Guid id) : IDisposable
    {
        private NativeLibraryCatalog? _owner = owner;
        // 원본 사용권을 중복 없이 해제하고 그동안 네이티브 상태의 수명을 유지합니다.
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Lease(1, id);
    }

    // 사용권 발급 뒤 연결 객체 생성 실패 시에도 사용 횟수를 복원합니다.
    public IDisposable Acquire(Guid id)
    {
        Lease(0, id);
        try { return new AssetLease(this, id); }
        catch { Lease(1, id); throw; }
    }

    // 등록 여부와 공유 파일·복구 판단에 필요한 경로만 전달합니다.
    public bool Query(NativeLibraryQueryKind kind, Guid id, string? video = null, string? audio = null)
    {
        video = video is null ? string.Empty : Path.GetFullPath(video);
        audio = audio is null ? string.Empty : Path.GetFullPath(audio);
        fixed (char* v = video, a = audio)
        {
            Check(QueryNative(this, (uint)kind, id, new(v, video.Length), new(a, audio.Length), out var result));
            return result != 0;
        }
    }

    // 관리 원본 파일 용량을 Rust에서 중복 없이 합산합니다.
    public long StorageBytes()
    {
        Check(StorageNative(this, out var bytes));
        return bytes;
    }

    // 목록과 사용권의 마지막 네이티브 소유자를 해제합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;

    // 목록 상태를 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(out nint handle);
    // 목록 상태를 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 새 목록을 준비합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_prepare")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PrepareNative(NativeTimelineRange input, NativeTimelineRange text, out nint handle);
    // 준비된 목록을 공개합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_publish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PublishNative(NativeLibraryCatalog handle, PreparedSnapshot prepared);
    // 준비된 목록을 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_prepared_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PreparedDestroyNative(nint handle);
    // 사용권과 삭제 예약을 변경합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_lease")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int LeaseNative(NativeLibraryCatalog handle, uint mode, Guid id, uint flags, out int result);
    // 조회·변경 계획을 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_plan")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PlanNative(NativeLibraryCatalog handle, uint kind, Guid id, out nint plan, out nuint length, out int target);
    // 계획 결과를 복사합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_plan_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PlanCopyNative(PlanHandle plan, NativeLibraryChoice* output, nuint length);
    // 임시 계획을 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_plan_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PlanDestroyNative(nint handle);
    // 등록·복구·공유 경로 여부를 조회합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_query")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int QueryNative(NativeLibraryCatalog handle, uint kind, Guid id, NativeTimelineRange video, NativeTimelineRange audio, out uint result);
    // 중복 없는 실제 관리 원본 용량을 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_catalog_storage_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int StorageNative(NativeLibraryCatalog handle, out long bytes);
}
