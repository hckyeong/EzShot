using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

// SafeHandle은 네이티브 호출 중 해제를 막고 종료 시 페이지 저장소를 반환합니다.
public sealed unsafe partial class NativeFrameIndex : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    // ABI 검사 후 Rust 페이지 저장소를 생성합니다.
    public NativeFrameIndex() : base(true)
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(Create(out nint pointer)); SetHandle(pointer);
    }

    // 최종 해제는 호출자가 소유한 Rust 상태에만 적용합니다.
    protected override bool ReleaseHandle() => Destroy(handle) == 0;

    // 음수 등록을 막고 기존 프레임의 완성 여부를 변경합니다.
    public void Change(long frame, bool add)
    {
        if (add) ArgumentOutOfRangeException.ThrowIfNegative(frame);
        NativeBackend.Check(ChangeNative(this, frame, add ? 1u : 0u));
    }

    // 페이지 수 또는 지정 범위의 첫 미완성 프레임을 조회합니다.
    public long Query(bool missing, long start = 0, long end = 0)
    {
        if (missing) ArgumentOutOfRangeException.ThrowIfNegative(start);
        NativeBackend.Check(QueryNative(this, missing ? 1u : 0u, start, end, out long value)); return value;
    }

    // 독립 페이지 복사본을 기존 공개 자료 형식으로 변환합니다.
    public KeyValuePair<long, ulong[]>[] Capture()
    {
        int count = checked((int)Query(false)); var keys = new long[count]; var words = new ulong[checked(count*64)];
        fixed(long* keyPointer=keys) fixed(ulong* wordPointer=words)
            NativeBackend.Check(CaptureNative(this,keyPointer,wordPointer,(nuint)count));
        var result = new KeyValuePair<long,ulong[]>[count];
        for(int i=0;i<count;i++) result[i]=new(keys[i],words.AsSpan(i*64,64).ToArray());
        return result;
    }

    // 입력 페이지를 연속 버퍼로 전달하고 Rust에서 병합한 구간을 관리 값으로 복사합니다.
    public static (long Start,long EndExclusive)[] Merge(KeyValuePair<long,ulong[]>[] pages)
    {
        NativeBackend.EnsureCompatible();
        var keys=new long[pages.Length]; var words=new ulong[checked(pages.Length*64)];
        for(int i=0;i<pages.Length;i++) { keys[i]=pages[i].Key; pages[i].Value.AsSpan(0,64).CopyTo(words.AsSpan(i*64,64)); }
        fixed(long* keyPointer=keys) fixed(ulong* wordPointer=words)
        {
            nuint count;
            NativeBackend.Check(MergeNative(keyPointer,wordPointer,(nuint)pages.Length,null,0,&count));
            var native=new Range[checked((int)count)];
            fixed(Range* output=native) NativeBackend.Check(MergeNative(keyPointer,wordPointer,(nuint)pages.Length,output,count,&count));
            var result=new (long,long)[native.Length];
            for(int i=0;i<result.Length;i++) result[i]=(native[i].Start,native[i].End);
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Range { internal long Start,End; }

    // 저장소 생성 결과를 포인터 값으로 받습니다.
    [LibraryImport(Library,EntryPoint="ezshot_index_create")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int Create(out nint pointer);
    // 저장소의 최종 해제를 Rust에 전달합니다.
    [LibraryImport(Library,EntryPoint="ezshot_index_destroy")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int Destroy(nint pointer);
    // 프레임 등록·삭제를 실행하는 동안 SafeHandle 참조를 유지합니다.
    [LibraryImport(Library,EntryPoint="ezshot_index_change")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int ChangeNative(NativeFrameIndex index,long frame,uint add);
    // 페이지 조회를 실행하는 동안 SafeHandle 참조를 유지합니다.
    [LibraryImport(Library,EntryPoint="ezshot_index_query")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int QueryNative(NativeFrameIndex index,uint kind,long start,long end,out long output);
    // 고정된 관리 배열에 페이지 복사본을 받습니다.
    [LibraryImport(Library,EntryPoint="ezshot_index_capture")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int CaptureNative(NativeFrameIndex index,long* keys,ulong* words,nuint count);
    // 고정된 페이지 배열을 병합하여 필요한 구간 수와 값을 받습니다.
    [LibraryImport(Library,EntryPoint="ezshot_index_merge")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int MergeNative(long* keys,ulong* words,nuint count,Range* output,nuint capacity,nuint* written);
}