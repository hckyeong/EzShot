using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public enum NativePreviewCacheKind : uint { Preview, Thumbnail, Audio, Waveform }

public readonly record struct NativePreviewKeyAsset(string Video, string? Audio, long Duration, int Width, int Height,
    int Numerator, int Denominator, int AudioKind, long Offset);

public readonly record struct NativePreviewKeyClip(NativePreviewKeyAsset Asset, long Start, long SourceIn, long SourceOut, double Speed);

public sealed unsafe partial class NativePreviewDiskCache : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    private readonly string _root;

    // 캐시 경로의 플랫폼 표현을 정규화하고 Rust 상태를 생성합니다.
    public NativePreviewDiskCache(string root) : base(true)
    {
        NativeBackend.EnsureCompatible();
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        fixed (char* text = _root)
        {
            NativeBackend.Check(CreateNative(new(text, _root.Length), out var owner));
            SetHandle(owner);
        }
    }

    // 캐시 상태의 소유권을 반환해도 이미 발급한 작업과 사용권은 유효합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;

    // 기존과 같은 파일 경로를 사용해 독립적인 사용권을 받습니다.
    public IDisposable Acquire(string previewPath)
    {
        var path = Path.GetFullPath(previewPath);
        fixed (char* text = path)
        {
            var status = AcquireNative(this, new(text, path.Length), out var lease);
            if (status == 285) throw new FileNotFoundException("사용할 미리보기 캐시가 없습니다.", path);
            NativeBackend.Check(status);
            return new Lease(new LeaseHandle(lease), _root);
        }
    }

    private sealed class Lease(LeaseHandle owner, string root) : IDisposable
    {
        private LeaseHandle? _owner = owner;

        // 명시 반환마다 정리 결과를 전달하며 중복 호출은 같은 사용권을 다시 내주지 않습니다.
        public void Dispose()
        {
            var lease = Interlocked.Exchange(ref _owner, null);
            if (lease is null) return;
            try { Check(ReleaseNative(lease, out var error), error, root); }
            finally { lease.Dispose(); }
        }
    }

    private sealed class LeaseHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 개별 사용권의 소유권을 관리 핸들에 연결합니다.
        internal LeaseHandle(nint value) : base(true) => SetHandle(value);

        // 최종화에서도 남아 있는 Rust 사용권과 메모리를 반환합니다.
        protected override bool ReleaseHandle() => DestroyLeaseNative(handle) == 0;
    }

    // 보호 경로와 바이트 상한을 Rust 캐시에 전달합니다.
    public void Trim(string? protectedPath, long limit)
    {
        fixed (char* text = protectedPath)
            Check(TrimNative(this, new(text, protectedPath?.Length ?? 0), limit, out var error), error, _root);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Paths
    {
        public nuint Target, Pending;
    }

    // 완료 파일 또는 새 임시 파일을 가리키는 작업을 받습니다.
    public Job Begin(NativePreviewCacheKind kind, string key, double seconds = 0)
    {
        fixed (char* text = key)
        {
            Check(BeginNative(this, kind, new(text, key.Length), seconds, out var job, out var paths, out var error),
                error, _root);
            return new Job(new JobHandle(job), paths.Target, paths.Pending);
        }
    }

    internal sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 임시 경로의 소유권을 관리 핸들에 연결합니다.
        internal JobHandle(nint value) : base(true) => SetHandle(value);

        // 관리 작업이 완료되거나 중단되면 Rust의 임시 파일 소유권을 반환합니다.
        protected override bool ReleaseHandle() => DestroyJobNative(handle) == 0;
    }

    public sealed class Job : IDisposable
    {
        private readonly JobHandle _owner;

        public string TargetPath { get; }
        public string? PendingPath { get; }

        // 작업 핸들이 소유한 경로를 렌더러가 사용하는 관리 문자열로 복사합니다.
        internal Job(JobHandle owner, nuint targetLength, nuint pendingLength)
        {
            _owner = owner;
            try
            {
                var target = new char[checked((int)targetLength)];
                var pending = new char[checked((int)pendingLength)];
                fixed (char* t = target, p = pending)
                    NativeBackend.Check(CopyJobPathsNative(_owner, t, targetLength, p, pendingLength));
                TargetPath = new string(target);
                PendingPath = pending.Length == 0 ? null : new string(pending);
            }
            catch { _owner.Dispose(); throw; }
        }

        // 혼합 오디오 렌더러가 비어 있지 않은 결과를 만들었는지 확인합니다.
        public void ValidateAudio() => Run(0);

        // 취소되지 않은 완성 결과의 원자적 게시를 요청합니다.
        public void Publish(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Run(1);
        }

        // 관리 호출에 기존 파일 정리 예외를 전달한 뒤 작업의 네이티브 소유권을 반환합니다.
        public void Dispose()
        {
            if (_owner.IsClosed) return;
            try { Run(2); }
            finally { _owner.Dispose(); }
        }

        // 작업 명령의 파일 오류를 기존 관리 예외로 바꿉니다.
        private void Run(uint mode) =>
            Check(JobCommandNative(_owner, mode, out var error), error, PendingPath ?? TargetPath);

        // 기존 비동기 계약을 따르며 캐시 적중 시 축소된 진폭을 받습니다.
        public Task<bool> ReadWaveformAsync(float[] result, CancellationToken token) =>
            Task.Run(() => TransferWaveform(null, result, token), token);

        // 원본 진폭을 임시 JSON에 기록하며 요청한 구간 진폭을 함께 받습니다.
        public Task WriteWaveformAsync(float[] peaks, float[] result, CancellationToken token) =>
            Task.Run(() => TransferWaveform(peaks, result, token), token);

        // Rust가 고정된 배열에서 읽거나 쓰는 동안에만 해당 메모리를 빌려줍니다.
        private bool TransferWaveform(float[]? peaks, float[] result, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            fixed (float* input = peaks, output = result)
            {
                Check(WaveformNative(_owner, new(input, peaks?.Length ?? 0), output, (nuint)result.Length,
                    out var hit, out var error), error, peaks is null ? TargetPath : PendingPath!);
                token.ThrowIfCancellationRequested();
                return hit != 0;
            }
        }
    }

    // 파형 분석 전에 원본에 읽을 바이트가 남아 있는지 Rust에 묻습니다.
    public static bool HasAudioSamples(string path)
    {
        var full = Path.GetFullPath(path);
        fixed (char* text = full)
        {
            Check(HasAudioNative(new(text, full.Length), out var value, out var error), error, full);
            return value != 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Text
    {
        public uint Start, Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Asset
    {
        public long Duration, Offset;
        public int Width, Height, Numerator, Denominator, AudioKind;
        public Text Video, Audio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Clip
    {
        public Asset Asset;
        public long Start, SourceIn, SourceOut;
        public Text Speed;
    }

    // 영상 원본과 캐시 종류를 넘겨 기존 SHA-256 키를 받습니다.
    public static string PreviewKey(NativePreviewKeyAsset asset, bool diskPreview) =>
        Key(diskPreview ? 1u : 0u, [new(asset, 0, 0, 0, 0)], 0, string.Empty);

    // 프로젝트 배속의 왕복 표현을 직렬화해 혼합 오디오 키 계산을 호출합니다.
    public static string AudioKey(long duration, double speed, ReadOnlySpan<NativePreviewKeyClip> clips) =>
        Key(2, clips, duration, speed.ToString("R", CultureInfo.InvariantCulture));

    // 경로 및 배속 문자열을 한 주소 범위에 모으며 지문 조립은 Rust에 맡깁니다.
    private static string Key(uint mode, ReadOnlySpan<NativePreviewKeyClip> clips, long duration, string speed)
    {
        NativeBackend.EnsureCompatible();
        var descriptors = new Clip[clips.Length];
        var text = new StringBuilder();
        for (var index = 0; index < clips.Length; index++)
        {
            var clip = clips[index];
            var asset = clip.Asset;
            descriptors[index] = new Clip
            {
                Asset = new Asset
                {
                    Duration = asset.Duration, Offset = asset.Offset, Width = asset.Width, Height = asset.Height,
                    Numerator = asset.Numerator, Denominator = asset.Denominator, AudioKind = asset.AudioKind,
                    Video = Append(text, Path.GetFullPath(asset.Video)),
                    Audio = asset.Audio is null ? default : Append(text, Path.GetFullPath(asset.Audio))
                },
                Start = clip.Start, SourceIn = clip.SourceIn, SourceOut = clip.SourceOut,
                Speed = mode == 2 ? Append(text, clip.Speed.ToString("R", CultureInfo.InvariantCulture)) : default
            };
        }
        var strings = text.ToString();
        var sign = CultureInfo.CurrentCulture.NumberFormat.NegativeSign;
        Span<byte> output = stackalloc byte[64];
        fixed (byte* key = output)
        fixed (Clip* metadata = descriptors)
        fixed (char* t = strings, s = speed, n = sign)
        {
            var status = KeyNative(mode, new(metadata, descriptors.Length), new(t, strings.Length), duration,
                new(s, speed.Length), new(n, sign.Length), key, out var error);
            if (status == 289)
                throw new FileNotFoundException("미리보기 원본이 없습니다.", clips[checked((int)error)].Asset.Video);
            if (status == 290)
                throw new FileNotFoundException("미리보기 오디오 원본이 없습니다.", clips[checked((int)error)].Asset.Audio);
            Check(status, error, string.Empty);
        }
        return Encoding.ASCII.GetString(output);
    }

    // UTF-16 문자열의 기존 시작 위치와 코드 단위 길이를 기록합니다.
    private static Text Append(StringBuilder buffer, string value)
    {
        var range = new Text { Start = (uint)buffer.Length, Length = (uint)value.Length };
        buffer.Append(value);
        return range;
    }

    // 사용자의 기존 공간 부족·혼합 오디오 실패 예외를 보존합니다.
    private static void Check(int status, uint error, string path)
    {
        switch (status)
        {
            case 286: throw new IOException("미리보기 파일을 만들 디스크 공간이 부족합니다. 저장 공간을 확보한 뒤 다시 시도하세요. 원본은 보존됩니다.");
            case 287: throw new InvalidDataException("혼합 오디오를 만들지 못했습니다.");
            case 288: throw new OverflowException("예상 미리보기 파일 크기가 지원 범위를 초과했습니다.");
            case 291: throw new IOException($"미리보기 캐시 키를 계산할 수 없습니다. (0x{error:X8})");
            default: NativeStorageError.Check(status, error, path, default); break;
        }
    }

    // 캐시 루트 상태를 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(NativeTimelineRange root, out nint cache);

    // 캐시 루트 상태의 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint cache);

    // 지정한 완성 파일에 사용권을 발급합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_acquire")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AcquireNative(NativePreviewDiskCache cache, NativeTimelineRange path, out nint lease);

    // 개별 사용권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReleaseNative(LeaseHandle lease, out uint error);

    // 사용권 네이티브 메모리의 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_lease_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyLeaseNative(nint lease);

    // 캐시의 바이트 상한과 보호 경로를 제어합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_trim")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TrimNative(NativePreviewDiskCache cache, NativeTimelineRange path, long limit, out uint error);

    // 파일 캐시 작업을 준비합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_begin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int BeginNative(NativePreviewDiskCache cache, NativePreviewCacheKind kind, NativeTimelineRange key,
        double seconds, out nint job, out Paths paths, out uint error);

    // 작업 경로를 고정 UTF-16 버퍼에 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_job_paths")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CopyJobPathsNative(JobHandle job, char* target, nuint targetLength, char* pending, nuint pendingLength);

    // 작업 결과를 검증·게시하거나 작업 파일을 정리합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_job_command")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int JobCommandNative(JobHandle job, uint mode, out uint error);

    // 파일 캐시 작업의 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_job_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyJobNative(nint job);

    // 파형 분석 원본의 바이트 유무를 확인합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_has_audio")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int HasAudioNative(NativeTimelineRange path, out uint value, out uint error);

    // 기존 JSON 파형을 읽거나 기록하고 구간별 최대값을 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_waveform")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WaveformNative(JobHandle job, NativeTimelineRange input, float* output, nuint length,
        out uint hit, out uint error);

    // 파일 지문과 캐시 키를 계산해 소문자 16진수 출력 버퍼에 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_cache_key")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int KeyNative(uint mode, NativeTimelineRange clips, NativeTimelineRange text, long duration,
        NativeTimelineRange speed, NativeTimelineRange sign, byte* output, out uint error);
}
