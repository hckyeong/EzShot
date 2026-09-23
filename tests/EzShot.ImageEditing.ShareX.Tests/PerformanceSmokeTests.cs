using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class PerformanceSmokeTests
{
    /// <summary>대표 해상도와 긴 이미지의 실제 엔진 처리 시간 및 회수 진단을 기록합니다.</summary>
    [Fact]
    public void MeasureReleaseEngineBaselineAndLongImageIntegrity()
    {
        var samples = new List<Sample>();
        foreach (var dimensions in new[] { (1920, 1080), (3840, 2160), (2560, 6605), (1278, 20000) })
            samples.Add(MeasureSample(dimensions.Item1, dimensions.Item2));
        var disposal = MeasureRepeatedDisposal();
        var result = new
        {
            Timestamp = DateTimeOffset.Now,
            Configuration = BuildConfiguration,
            Runtime = RuntimeInformation.FrameworkDescription,
            OS = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            ProcessorCount = Environment.ProcessorCount,
            Samples = samples,
            Disposal = disposal,
            Scope = "별도 검사 프로세스의 ShareX/Skia 엔진 측정입니다. WinUI 표시·포인터 반응·사용자 작업 지연은 측정하지 않습니다.",
            MemoryCaveat = "최대 작업 집합은 프로세스 시작 이후 누적 고점입니다. GC 뒤 잔류 메모리는 네이티브 캐시·할당자·런타임을 포함하므로 누수 확정값이 아닙니다."
        };
        string output = FindOutputDirectory();
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "performance-baseline.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        File.WriteAllText(Path.Combine(output, "performance-baseline.md"), BuildReport(samples, disposal), Encoding.UTF8);
    }

    /// <summary>각 이미지에서 세션·백 개 주석·합성·PNG·자르기와 이력의 실제 결과를 확인합니다.</summary>
    private static Sample MeasureSample(int width, int height)
    {
        byte[] input = CreateInput(width, height);
        byte[] originalHash = SHA256.HashData(input);
        CollectFinalizers();
        var before = ReadMemory();
        var watch = Stopwatch.StartNew();
        using var session = new ShareXEditorSession(input);
        double open = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        for (int index = 0; index < 100; index++)
        {
            float left = 12 + index % 10 * (width - 120) / 10f;
            float top = 12 + index / 10 * (height - 120) / 10f;
            session.Core.AddAnnotation(new RectangleAnnotation { StartPoint = new(left, top), EndPoint = new(left + 80, top + 60),
                StrokeColor = "#EF4444", StrokeWidth = 4, FillColor = "#402060E0", CornerRadius = 4, ZIndex = index });
        }
        double annotations = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(100, session.Core.Annotations.Count);
        watch.Restart();
        string compositeHash;
        double render;
        double png;
        int pngBytes;
        using (var bitmap = session.Render())
        {
            render = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(width, bitmap.Width);
            Assert.Equal(height, bitmap.Height);
            compositeHash = HashBitmap(bitmap);
            watch.Restart();
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            png = watch.Elapsed.TotalMilliseconds;
            pngBytes = checked((int)encoded.Size);
            using var decoded = SKBitmap.Decode(encoded);
            Assert.Equal(height, decoded.Height);
            Assert.Equal(width, decoded.Width);
            Assert.Equal(compositeHash, HashBitmap(decoded));
        }
        session.SelectTool("Crop");
        session.PointerPressed(new SKPoint(10, 10));
        session.PointerReleased(new SKPoint(width - 10, height - 10));
        Assert.Equal(width, session.Width);
        Assert.Equal(height, session.Height);
        watch.Restart();
        Assert.True(session.Execute("Crop"));
        double crop = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(width - 20, session.Width);
        Assert.Equal(height - 20, session.Height);
        string croppedHash;
        using (var cropped = session.Render()) croppedHash = HashBitmap(cropped);
        watch.Restart();
        session.Undo();
        double undo = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(width, session.Width);
        Assert.Equal(height, session.Height);
        Assert.Equal(100, session.Core.Annotations.Count);
        using (var restored = session.Render()) Assert.Equal(compositeHash, HashBitmap(restored));
        watch.Restart();
        session.Redo();
        double redo = watch.Elapsed.TotalMilliseconds;
        Assert.Equal(width - 20, session.Width);
        Assert.Equal(height - 20, session.Height);
        using (var redone = session.Render()) Assert.Equal(croppedHash, HashBitmap(redone));
        Assert.Equal(originalHash, SHA256.HashData(input));
        return new Sample(width, height, open, annotations, render, png, crop, undo, redo, pngBytes, before, ReadMemory());
    }

    /// <summary>서른 번의 세션 생성·그리기·합성·폐기를 수행하고 강제 수집 후 회수 수치를 기록합니다.</summary>
    private static DisposalResult MeasureRepeatedDisposal()
    {
        byte[] png = CreateInput(1920, 1080);
        byte[] hash = SHA256.HashData(png);
        var references = new List<WeakReference>();
        CollectFinalizers();
        var before = ReadMemory();
        var checkpoints = new List<DisposalCheckpoint>();
        var watch = Stopwatch.StartNew();
        for (int index = 1; index <= 30; index++)
        {
            references.Add(OpenDrawAndDispose(png));
            if (index % 5 == 0)
            {
                CollectFinalizers();
                checkpoints.Add(new DisposalCheckpoint(index, references.Count(reference => reference.IsAlive), ReadMemory()));
            }
        }
        Assert.Equal(hash, SHA256.HashData(png));
        return new DisposalResult(watch.Elapsed.TotalMilliseconds, before, checkpoints, references.Count(reference => reference.IsAlive));
    }

    /// <summary>호출 프레임이 종료되면 세션에 대한 강한 참조가 남지 않도록 한 회차를 분리합니다.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenDrawAndDispose(byte[] png)
    {
        using var session = new ShareXEditorSession(png);
        session.SelectTool("Rectangle");
        session.PointerPressed(new SKPoint(10, 10));
        session.PointerMoved(new SKPoint(300, 200));
        session.PointerReleased(new SKPoint(400, 250));
        Assert.Single(session.Core.Annotations);
        using var bitmap = session.Render();
        Assert.Equal(1920, bitmap.Width);
        Assert.Equal(1080, bitmap.Height);
        return new WeakReference(session);
    }

    /// <summary>균일색보다 복잡한 문서형 배경과 색상 띠를 가진 결정적 입력 PNG를 만듭니다.</summary>
    private static byte[] CreateInput(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { IsAntialias = false };
        for (int row = 0; row < height; row += 36)
        {
            paint.Color = new SKColor((byte)(220 + row % 35), (byte)(210 + row % 45), (byte)(200 + row % 55));
            canvas.DrawRect(0, row, width, 24, paint);
            paint.Color = new SKColor((byte)(row % 200), (byte)(80 + row % 160), (byte)(100 + row % 120));
            canvas.DrawRect(width / 5, row + 4, width / 2, 8, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>이미지 전체 복제를 피하고 행 단위 픽셀 해시로 긴 이미지의 무손실 복원을 확인합니다.</summary>
    private static string HashBitmap(SKBitmap bitmap)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] row = new byte[checked(bitmap.Width * 4)];
        for (int y = 0; y < bitmap.Height; y++)
        {
            Marshal.Copy(bitmap.GetPixels() + y * bitmap.RowBytes, row, 0, row.Length);
            hash.AppendData(row);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>관리 힙과 프로세스 작업 집합·전용 메모리·누적 고점을 바이트 단위로 읽습니다.</summary>
    private static MemorySample ReadMemory()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return new MemorySample(process.WorkingSet64, process.PrivateMemorySize64, process.PeakWorkingSet64, GC.GetTotalMemory(false));
    }

    /// <summary>회수 진단 지점에서 완료자를 포함한 관리 객체 수집을 요청합니다.</summary>
    private static void CollectFinalizers()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>측정 대상과 한계를 함께 담은 한국어 보고서를 만듭니다.</summary>
    private static string BuildReport(IReadOnlyList<Sample> samples, DisposalResult disposal)
    {
        var text = new StringBuilder();
        text.AppendLine($"# ShareX 엔진 성능 기준선 ({BuildConfiguration})");
        text.AppendLine($"\n측정 시각: {DateTimeOffset.Now:O} · {RuntimeInformation.FrameworkDescription} · {RuntimeInformation.OSDescription}");
        text.AppendLine("\nWinUI를 실행하지 않은 별도 검사 프로세스의 엔진 실측입니다. 화면 표시 지연이나 사용자 입력 지연 수치가 아닙니다. 각 크기는 한 번 측정하며 PNG 입력 생성·검증 해시 계산은 단계 시간에서 제외했습니다. 최초 표본은 JIT와 초기화 비용을 포함할 수 있습니다. 시간 상한을 통과 조건으로 두지 않았습니다.");
        text.AppendLine("\n| 이미지 | 열기 ms | 주석100개 ms | 합성 ms | PNG ms | 자르기 ms | 실행취소 ms | 다시실행 ms | PNG 바이트 | 누적 최대 작업집합 MiB |");
        text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var sample in samples)
            text.AppendLine(FormattableString.Invariant($"| {sample.Width}×{sample.Height} | {sample.OpenMs:F1} | {sample.AnnotationsMs:F1} | {sample.RenderMs:F1} | {sample.PngMs:F1} | {sample.CropMs:F1} | {sample.UndoMs:F1} | {sample.RedoMs:F1} | {sample.PngBytes} | {sample.After.PeakWorkingSetBytes / 1048576d:F1} |"));
        text.AppendLine("\n모든 크기에서 합성 및 PNG의 폭·높이, PNG 전체 픽셀 해시, 자르기 전 크기 유지, 자르기 후 크기, 실행취소·다시실행 전체 픽셀 해시, 호출자가 전달한 원본 PNG 바이트 해시를 검사했습니다.");
        text.AppendLine($"\n1920×1080 세션 열기·사각형 그리기·합성·폐기 30회: {disposal.ElapsedMs.ToString("F1", CultureInfo.InvariantCulture)} ms. 매 5회 강제 GC 및 완료자 실행 이후 측정했습니다. 최종 생존 세션 약한 참조: {disposal.AliveSessionReferences}개.");
        text.AppendLine("\n| 폐기 횟수 | 생존 세션 참조 | 작업집합 MiB | 전용 메모리 MiB | 관리 힙 MiB |");
        text.AppendLine("|---:|---:|---:|---:|---:|");
        foreach (var checkpoint in disposal.Checkpoints)
            text.AppendLine(FormattableString.Invariant($"| {checkpoint.Iterations} | {checkpoint.AliveSessionReferences} | {checkpoint.Memory.WorkingSetBytes / 1048576d:F1} | {checkpoint.Memory.PrivateBytes / 1048576d:F1} | {checkpoint.Memory.ManagedBytes / 1048576d:F1} |"));
        text.AppendLine("\n세션 약한 참조의 회수는 관리 세션 객체의 생존 여부만 확인합니다. 프로세스 전용 메모리에는 네이티브 할당자·Skia 캐시·런타임이 포함되므로 잔류량만으로 누수를 확정하거나 부재를 증명할 수 없습니다. 최대 작업집합은 단계별 순증가가 아니라 해당 검사 프로세스의 누적 고점입니다. 장시간 실제 앱 사용과 WinUI 자원 누수는 이 검사 범위 밖입니다. 원시 바이트 측정과 환경 정보는 performance-baseline.json에 기록했습니다.");
        return text.ToString();
    }

    /// <summary>지정된 산출물 폴더를 저장소 기준으로 찾습니다.</summary>
    private static string FindOutputDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "EzShot.ImageEditing.ShareX")))
                return Path.Combine(directory.FullName, "output", "sharex-editor-engine-20260910");
        throw new DirectoryNotFoundException("측정 산출물을 저장할 저장소를 찾지 못했습니다.");
    }

#if DEBUG
    private const string BuildConfiguration = "Debug";
#else
    private const string BuildConfiguration = "Release";
#endif
    private sealed record MemorySample(long WorkingSetBytes, long PrivateBytes, long PeakWorkingSetBytes, long ManagedBytes);
    private sealed record Sample(int Width, int Height, double OpenMs, double AnnotationsMs, double RenderMs, double PngMs,
        double CropMs, double UndoMs, double RedoMs, int PngBytes, MemorySample Before, MemorySample After);
    private sealed record DisposalCheckpoint(int Iterations, int AliveSessionReferences, MemorySample Memory);
    private sealed record DisposalResult(double ElapsedMs, MemorySample Before, IReadOnlyList<DisposalCheckpoint> Checkpoints, int AliveSessionReferences);
}
