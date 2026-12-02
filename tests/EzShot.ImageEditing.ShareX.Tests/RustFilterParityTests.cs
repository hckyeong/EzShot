using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.NativeBridge;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class RustFilterParityTests
{
    // 서로 다른 크기·경계·반투명도에서 기존 필터와 Rust 결과를 바이트 단위로 대조합니다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FilterPixelsMatch(bool mosaic)
    {
        var random = new Random(731);
        foreach (var (width, height) in new[] { (1,1), (1,57), (73,1), (31,29), (64,71), (131,83), (513,515) })
        foreach (double strength in new[] { .01, 1, 3.5, 16, 255, 1024 })
        {
            using var input = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bytes = input.GetPixelSpan(); random.NextBytes(bytes);
            for (int i = 0; i < bytes.Length; i += 4)
                for (int c = 0; c < 3; c++) bytes[i+c] = (byte)(bytes[i+c] * bytes[i+3] / 255);
            int ox = width > 2 ? 1 : 0, oy = height > 2 ? 1 : 0;
            using var managed = new SKBitmap(width-ox, height-oy, SKColorType.Bgra8888, SKAlphaType.Premul);
            random.NextBytes(managed.GetPixelSpan());
            using var native = managed.Copy();
            var effect = Effect(mosaic, strength);
            new ManagedVideoFilterReference().ApplyFilter(input, managed, ox, oy, effect, default);
            ApplyNative(input, native, ox, oy, effect, new byte[bytes.Length], new float[width*height]);
            Assert.True(managed.GetPixelSpan().SequenceEqual(native.GetPixelSpan()), $"필터 픽셀 불일치: {mosaic}, {width}×{height}, 강도 {strength}");
        }
    }

    // 취소와 버퍼 중첩은 필터가 픽셀을 수정하기 전에 거부합니다.
    [Fact]
    public void FilterRejectsCancellationAndOverlappingMemory()
    {
        var bytes = new byte[16]; var mask = new byte[16];
        Assert.Throws<ArgumentException>(() => NativeBackend.VideoFilter(bytes, 2, 2, bytes, 2, 2, 8, 0, 0, true, 2, 2, 2, 2, [], default));
        Assert.Throws<OperationCanceledException>(() => NativeBackend.VideoFilter(bytes, 2, 2, mask, 2, 2, 8, 0, 0, true, 2, 2, 2, 2, [], new CancellationToken(true)));
        Assert.All(bytes, b => Assert.Equal(0, b));
    }

    // 같은 입력을 교차 실행하여 기준 C#과 Rust의 연산 시간·관리 할당량을 비교합니다.
    [Fact]
    [Trait("Category", "RustBenchmark")]
    public void MeasureManagedAndRust()
    {
        string? path = Environment.GetEnvironmentVariable("EZSHOT_RUST_BENCH_OUTPUT");
        if (string.IsNullOrWhiteSpace(path)) return;
        var results = new List<object>();
        foreach (var (width,height) in new[] {(1920,1080),(3840,2160),(7680,4320)})
        {
            using var input = new SKBitmap(width,height,SKColorType.Bgra8888,SKAlphaType.Premul);
            var pixels = input.GetPixelSpan();
            for (int i=0;i<pixels.Length;i+=4) { pixels[i]=(byte)(i/4%251); pixels[i+1]=(byte)(i/width%233); pixels[i+2]=91; pixels[i+3]=255; }
            using var reference = input.Copy(); using var native = input.Copy();
            var engine = new ManagedVideoFilterReference(); var buffer = new byte[pixels.Length]; var plane = new float[width*height];
            foreach (bool mosaic in new[] {true,false})
            {
                var effect = Effect(mosaic,16);
                Action managedAction = () => engine.ApplyFilter(input,reference,0,0,effect,default);
                Action nativeAction = () => ApplyNative(input,native,0,0,effect,buffer,plane);
                results.Add(Measure(mosaic ? "모자이크" : "흐림", width,height,managedAction,nativeAction));
                AssertPixels(reference, native, width, height, mosaic ? "모자이크" : "흐림");
            }
            foreach (bool contiguous in new[] {true,false})
            {
                input.Erase(SKColors.DarkGray);
                Action reset = () => { input.GetPixelSpan().CopyTo(reference.GetPixelSpan()); input.GetPixelSpan().CopyTo(native.GetPixelSpan()); };
                Action managedAction = () => ManagedBucketFillReference.Apply(reference,new(0,0),SKColors.Orange,0,100,contiguous,null,default);
                Action nativeAction = () => PixelBucketFill.Apply(native,new(0,0),SKColors.Orange,0,100,contiguous,null,default);
                results.Add(Measure(contiguous ? "연결 채우기" : "전체 채우기",width,height,managedAction,nativeAction,reset));
                AssertPixels(reference, native, width, height, contiguous ? "연결 채우기" : "전체 채우기");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path,JsonSerializer.Serialize(results,new JsonSerializerOptions {WriteIndented=true}));
        }
    }

    // 시간 계측 밖에서 입력을 복구하고 준비 실행 후 31개 교차 표본과 프로세스 CPU 시간을 수집합니다.
    private static object Measure(string name,int width,int height,Action managed,Action native,Action? reset=null)
    {
        for(int warmup=0;warmup<4;warmup++) { reset?.Invoke(); managed(); native(); }
        var times = new[]{new List<double>(),new List<double>()}; var cpu = new double[2]; var allocated = new long[2];
        using var process=Process.GetCurrentProcess();
        for(int run=0;run<31;run++)
        for(int order=0;order<2;order++)
        {
            if(order==0) reset?.Invoke(); int engine=(run+order)%2;
            long before=GC.GetTotalAllocatedBytes(true); var previousCpu=process.TotalProcessorTime;
            long start=Stopwatch.GetTimestamp(); (engine==0 ? managed : native)();
            times[engine].Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            cpu[engine]+=(process.TotalProcessorTime-previousCpu).TotalMilliseconds;
            allocated[engine]+=GC.GetTotalAllocatedBytes(true)-before;
        }
        times[0].Sort(); times[1].Sort();
        return new { Name=name,Width=width,Height=height,Count=31,
            ManagedMedianMs=times[0][15],RustMedianMs=times[1][15],ManagedP95Ms=times[0][29],RustP95Ms=times[1][29],
            ManagedCpuMs=cpu[0]/31,RustCpuMs=cpu[1]/31,ManagedAllocatedBytes=allocated[0]/31,RustAllocatedBytes=allocated[1]/31,
            ManagedSamplesMs=times[0],RustSamplesMs=times[1] };
    }

    // 최초 불일치 위치와 값으로 픽셀 회귀를 진단할 수 있도록 실패 정보를 남깁니다.
    private static void AssertPixels(SKBitmap expected, SKBitmap actual, int width, int height, string name)
    {
        var a=expected.GetPixelSpan(); var b=actual.GetPixelSpan();
        if(a.SequenceEqual(b)) return;
        for(int i=0;i<a.Length;i++) Assert.True(a[i]==b[i], $"{name} {width}×{height}, 바이트 {i}: C#={a[i]}, Rust={b[i]}");
    }

    // 제품과 같은 복사·작업 평면 재사용 경계로 Rust 필터를 실행합니다.
    private static void ApplyNative(SKBitmap input,SKBitmap mask,int ox,int oy,VideoEffect effect,byte[] buffer,float[] plane)
    {
        input.GetPixelSpan().CopyTo(buffer);
        var strength=effect.Style.Strength;
        NativeBackend.VideoFilter(buffer,input.Width,input.Height,mask.GetPixelSpan(),mask.Width,mask.Height,mask.RowBytes,ox,oy,
            effect.Kind==VideoEffectKind.Mosaic,Math.Clamp((int)Math.Round(strength),1,1024),Math.Clamp((int)Math.Round(strength),1,1024),
            Math.Clamp(strength,.01,1024),Math.Clamp(strength,.01,1024),plane,default);
    }

    // 동일한 필터 종류와 강도를 사용하는 검사 효과를 만듭니다.
    private static VideoEffect Effect(bool mosaic,double strength) => new(Guid.Empty,Guid.Empty,mosaic ? VideoEffectKind.Mosaic : VideoEffectKind.Blur,
        TimeSpan.Zero,TimeSpan.FromSeconds(1),0,0,1,1,new(Strength:strength));
}