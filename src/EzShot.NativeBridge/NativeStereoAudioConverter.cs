using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;



public sealed unsafe partial class NativeStereoAudioConverter : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library="ezshot_native";
    public int Channels { get; }

    // 채널 위치·표본률 규약을 검증하고 스테레오 변환 상태를 소유합니다.
    public NativeStereoAudioConverter(int inputRate,int outputRate,int channels,uint channelMask=0):base(true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputRate);ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);NativeBackend.EnsureCompatible();
        NativeBackend.Check(Create((uint)inputRate,(uint)outputRate,(uint)channels,channelMask,out var pointer));SetHandle(pointer);Channels=channels;
    }

    // 소비량은 원본 채널 프레임, 생산량은 스테레오 프레임이며 부분 소비와 종료 배출을 지원합니다.
    public NativeAudioResampleProgress Process(ReadOnlySpan<float> input,Span<float> output,bool finish=false,CancellationToken token=default)
    {
        if(input.Length%Channels!=0||output.Length%2!=0||output.IsEmpty)throw new ArgumentException("완전한 채널 프레임 단위의 입력·출력 버퍼가 필요합니다.");
        token.ThrowIfCancellationRequested();var cancellation=GCHandle.Alloc(token);
        try
        {
            fixed(float* source=input)fixed(float* target=output)
            {
                NativeBackend.Check(ProcessNative(this,source,(nuint)input.Length,target,(nuint)output.Length,finish?1u:0u,out var result,
                    &IsCancelled,(nuint)GCHandle.ToIntPtr(cancellation)),token);
                return new(checked((int)result.Consumed),checked((int)result.Produced),result.Finished!=0);
            }
        }
        finally{cancellation.Free();}
    }

    // 취소·새 원본 처리 전에 필터를 유지하면서 표본 위치와 대기 데이터를 비웁니다.
    public void Reset()=>NativeBackend.Check(ResetNative(this));

    // 진행 중인 P/Invoke 참조가 끝나면 Rust 버퍼와 계수를 해제합니다.
    protected override bool ReleaseHandle()=>Destroy(handle)==0;

    // 현재 호출에 한해서 유효한 취소 요청을 Rust에 전달합니다.
    [UnmanagedCallersOnly(CallConvs=[typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context)=>((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested?1:0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Progress { internal nuint Consumed,Produced;internal uint Finished,Reserved; }

    // Rust 처리기 생성 결과를 관리 안전 핸들로 받습니다.
    [LibraryImport(Library,EntryPoint="ezshot_stereo_create")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int Create(uint inputRate,uint outputRate,uint channels,uint mask,out nint pointer);
    // 안전 핸들과 관리 버퍼를 호출 중에 고정합니다.
    [LibraryImport(Library,EntryPoint="ezshot_stereo_process")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int ProcessNative(NativeStereoAudioConverter resampler,float* input,nuint inputCount,float* output,nuint outputCount,
        uint finish,out Progress progress,delegate* unmanaged[Cdecl]<nuint,int> cancel,nuint context);
    // Rust 처리기의 위치·오류 상태를 초기화합니다.
    [LibraryImport(Library,EntryPoint="ezshot_stereo_reset")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int ResetNative(NativeStereoAudioConverter resampler);
    // 안전 핸들의 최종 반환을 Rust에 전달합니다.
    [LibraryImport(Library,EntryPoint="ezshot_stereo_destroy")]
    [UnmanagedCallConv(CallConvs=[typeof(CallConvCdecl)])]
    private static partial int Destroy(nint pointer);
}
