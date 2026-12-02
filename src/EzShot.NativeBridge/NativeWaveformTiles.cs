using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeWaveformStatistics
{
    public readonly float Minimum, Maximum;
    public readonly double SquareSum;
    public readonly long Count;

    // 주입한 구간 통계를 기존 v5 레코드와 같은 순서로 전달합니다.
    public NativeWaveformStatistics(float minimum, float maximum, double squareSum, long count) =>
        (Minimum, Maximum, SquareSum, Count) = (minimum, maximum, squareSum, count);
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeWaveformTileBin
{
    public readonly float Minimum, Maximum, Rms;
}

public delegate void NativeWaveformTileDecoder(double start, double end, double resolution, NativeWaveformSink sink);

public static unsafe partial class NativeWaveformTiles
{
    private const string Library = "ezshot_native";

    // 파일 작업과 디코딩을 작업 스레드로 보내고 화면 열 버퍼만 마샬링합니다.
    public static Task<NativeWaveformTileBin[]> ReadAsync(string cacheRoot, string? audioPath, double audioOffset,
        double duration, double start, double end, int columns, bool detailed, Func<string> fingerprint,
        NativeWaveformTileDecoder? decoder, CancellationToken token) =>
        Task.Run(() => Read(cacheRoot, audioPath, new(duration, start, end, audioOffset,
            detailed ? 1u : 0u, audioPath is null ? 0u : 1u), columns, fingerprint, decoder, token), token);

    // 타일 작업 중에만 경로·결과 배열·콜백을 고정하고 콜백의 원래 예외를 복원합니다.
    private static NativeWaveformTileBin[] Read(string cacheRoot, string? audioPath, Request request, int columns,
        Func<string> fingerprint, NativeWaveformTileDecoder? decoder, CancellationToken token)
    {
        NativeBackend.EnsureCompatible();
        if (columns is < 1 or > 8192) throw new ArgumentException("파형 요청 범위가 올바르지 않습니다.");
        var result = new NativeWaveformTileBin[columns];
        var rootPath = Path.GetFullPath(cacheRoot);
        var sourcePath = audioPath is null ? null : Path.GetFullPath(audioPath);
        var state = new CallbackState(fingerprint, decoder, token);
        var callback = GCHandle.Alloc(state);
        try
        {
            fixed (char* root = rootPath)
            fixed (char* audio = sourcePath)
            fixed (NativeWaveformTileBin* bins = result)
            {
                var status = ReadNative(new(root, (nuint)rootPath.Length), new(audio, (nuint)(sourcePath?.Length ?? 0)),
                    request, bins, (nuint)columns, &ReadFingerprint, decoder is null ? null : &DecodeInjected,
                    &IsCancelled, (nuint)GCHandle.ToIntPtr(callback), out var error);
                state.Error?.Throw();
                Check(status, error, rootPath, token);
            }
            return result;
        }
        finally { callback.Free(); }
    }

    // 캐시 정리 요청의 경로와 예산을 Rust에 전달합니다.
    public static void Trim(string cacheRoot, string protectedPath, long reserve, long limit)
    {
        NativeBackend.EnsureCompatible();
        ArgumentOutOfRangeException.ThrowIfNegative(reserve);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        var root = Path.GetFullPath(cacheRoot);
        var target = protectedPath.Length == 0 ? string.Empty : Path.GetFullPath(protectedPath);
        fixed (char* rootText = root)
        fixed (char* targetText = target)
        {
            var status = TrimNative(new(rootText, (nuint)root.Length), new(targetText, (nuint)target.Length),
                (ulong)reserve, (ulong)limit, out var error);
            Check(status, error, root, default);
        }
    }

    // 주입 디코더의 표본 추가 계산에 기존 Rust 누적기를 사용합니다.
    public static NativeWaveformStatistics Add(NativeWaveformStatistics value, float sample)
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(AddNative(value, sample, out var output));
        return output;
    }

    // 주입 디코더가 사용한 구간을 제품의 타일 병합과 같은 방식으로 합칩니다.
    public static NativeWaveformStatistics Merge(NativeWaveformStatistics first, NativeWaveformStatistics second)
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(MergeNative(first, second, out var output));
        return output;
    }

    // 원본 표본 수가 보존된 누적 통계를 화면 표시에 사용하는 값으로 바꿉니다.
    public static NativeWaveformTileBin ToBin(NativeWaveformStatistics value)
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(ToBinNative(value, out var output));
        return output;
    }

    private sealed class CallbackState(Func<string> fingerprint, NativeWaveformTileDecoder? decoder, CancellationToken token)
    {
        public readonly Func<string> Fingerprint = fingerprint;
        public readonly NativeWaveformTileDecoder? Decoder = decoder;
        public readonly CancellationToken Token = token;
        public ExceptionDispatchInfo? Error;
    }

    private sealed class OutputFailure(int status) : Exception
    {
        public readonly int Status = status;
    }

    // 동기 호출이 보유하는 콜백 상태를 복원합니다.
    private static CallbackState State(nuint context) => (CallbackState)GCHandle.FromIntPtr((nint)context).Target!;

    // Rust가 요청하는 시점에 기존 원본 지문을 다시 읽습니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadFingerprint(nuint context, byte* output)
    {
        var state = State(context);
        try
        {
            var key = state.Fingerprint();
            if (key.Length != 64) return 2;
            Encoding.ASCII.GetBytes(key.AsSpan(), new Span<byte>(output, 64));
            return 0;
        }
        catch (Exception error)
        {
            state.Error = ExceptionDispatchInfo.Capture(error);
            return 4;
        }
    }

    // 주입된 디코더의 완료 구간만 동기 콜백으로 넘기고 제품 디코더는 Rust 안에서 처리합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DecodeInjected(nuint context, double start, double end, double resolution,
        delegate* unmanaged[Cdecl]<nuint, NativeWaveformRecord*, nuint, int> emit, nuint emitContext)
    {
        var state = State(context);
        var gate = new object();
        var active = true;
        try
        {
            state.Decoder!(start, end, resolution, records =>
            {
                lock (gate)
                {
                    if (!active) throw new InvalidOperationException("디코더가 끝난 뒤 파형 구간을 전달할 수 없습니다.");
                    fixed (NativeWaveformRecord* buffer = records)
                    {
                        var status = emit(emitContext, buffer, (nuint)records.Length);
                        if (status != 0) throw new OutputFailure(status);
                    }
                }
            });
            return 0;
        }
        catch (OutputFailure error) { return error.Status; }
        catch (Exception error)
        {
            state.Error = ExceptionDispatchInfo.Capture(error);
            return 4;
        }
        finally { lock (gate) active = false; }
    }

    // 디코딩과 디스크 작업에서 동일한 취소 요청을 확인합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => State(context).Token.IsCancellationRequested ? 1 : 0;

    // 파일·캐시·원본 변경의 기존 관리 예외 계약을 복원합니다.
    private static void Check(int status, uint error, string path, CancellationToken token)
    {
        switch (status)
        {
            case 2: throw new ArgumentException("파형 요청 범위가 올바르지 않습니다.");
            case 115: throw new InvalidDataException("파형 캐시 형식이 올바르지 않습니다.");
            case 116: throw new IOException("파형 캐시를 생성할 디스크 공간이 부족합니다.");
            case 117: throw new IOException("사용 중인 파형 캐시 때문에 디스크 예산을 확보할 수 없습니다.");
            case 118: throw new IOException("파형 분석 중 원본 파일이 변경되었습니다.");
            case 119: throw new InvalidDataException("오디오 원본 또는 요청 구간이 올바르지 않습니다.");
            case < 0: throw new IOException($"오디오 원본 읽기 실패 (0x{status:X8})", Marshal.GetExceptionForHR(status));
            default: NativeStorageError.Check(status, error, path, token); return;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Utf16(char* data, nuint length)
    {
        public readonly char* Data = data;
        public readonly nuint Length = length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Request(double duration, double start, double end, double audioOffset, uint detailed, uint hasAudio)
    {
        public readonly double Duration = duration, Start = start, End = end, AudioOffset = audioOffset;
        public readonly uint Detailed = detailed, HasAudio = hasAudio;
    }

    // Rust는 반환 전까지 값·콜백·고정 버퍼를 빌립니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_tiles_slice")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadNative(Utf16 root, Utf16 audio, Request request, NativeWaveformTileBin* output, nuint columns,
        delegate* unmanaged[Cdecl]<nuint, byte*, int> fingerprint,
        delegate* unmanaged[Cdecl]<nuint, double, double, double, delegate* unmanaged[Cdecl]<nuint, NativeWaveformRecord*, nuint, int>, nuint, int> decoder,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out uint error);

    // 파형 캐시 정리를 읽기와 동일한 Rust 폴더 사용권으로 수행합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_tiles_trim")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TrimNative(Utf16 root, Utf16 target, ulong reserve, ulong limit, out uint error);

    // 기존 Rust 상세 파형 누적 함수를 사용합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_statistics_add")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AddNative(NativeWaveformStatistics value, float sample, out NativeWaveformStatistics output);

    // 기존 v5 타일의 인접 통계 결합 함수를 사용합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_statistics_merge")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MergeNative(NativeWaveformStatistics first, NativeWaveformStatistics second, out NativeWaveformStatistics output);

    // 네이티브 통계를 화면에 전달할 수 있는 구조로 바꿉니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_statistics_bin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ToBinNative(NativeWaveformStatistics value, out NativeWaveformTileBin output);
}
