using EzShot.Infrastructure.Tests.Reference;
using System.Diagnostics;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoCropMediaTests
{
    // 실제 내보내기 합성의 홀수 원본 경계를 독립적으로 자른 기준 프레임과 픽셀 단위로 비교합니다.
    [Theory]
    [InlineData(1)] [InlineData(.5)]
    public async Task ExportMatchesOriginalRegionWithoutScalingWholeVideo(double scale)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "third_party"))) root = root.Parent;
        var ffmpeg = Path.Combine(root!.FullName, "third_party", "ffmpeg", "bin", "ffmpeg.exe");
        var directory = Path.Combine(Path.GetTempPath(), "EzShotCropMedia", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var video = Path.Combine(directory, "source.mkv");
            await RunAsync(ffmpeg, ["-y", "-f", "lavfi", "-i", "testsrc=size=64x32:rate=30:duration=1", "-c:v", "ffv1", "-pix_fmt", "yuv444p", video]);
            var asset = new VideoAsset { VideoPath = video, Duration = TimeSpan.FromSeconds(1), Width = 64, Height = 32, FrameRateNumerator = 30 };
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
            editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 64, 32, 0, 0);
            var placement = editor.Project.Placements[0];
            editor.UpdatePlacement(VideoPlacementCrop.FromBounds(placement, placement with { X = 33, Y = 9, Width = 30, Height = 14 }));
            var interval = Assert.Single(LegacyCompositionVideo.CalculateCompositionIntervals(editor.Project, 30, 1));
            var width = (int)Math.Round(30 * scale, MidpointRounding.AwayFromZero);
            var height = (int)Math.Round(14 * scale, MidpointRounding.AwayFromZero);
            var output = Path.Combine(directory, "crop.nut");
            await RunAsync(ffmpeg, LegacyCompositionVideo.BuildCompositionVideoBatch(editor.Project,
                new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, interval, editor.Project.Clips, null, width, height, 30, 1, scale, output));
            var actual = await RunAsync(ffmpeg, ["-i", output, "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            var expected = await RunAsync(ffmpeg, ["-i", video, "-vf", $"format=yuv444p,crop=30:14:33:9:exact=1,scale={width}:{height},setsar=1,format=yuv444p",
                "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            Assert.Equal(width * height * 4, actual.Length);
            Assert.Equal(expected, actual);
        }
        finally { Directory.Delete(directory, true); }
    }

    // 숨김 FFmpeg의 제한된 검사 출력을 회수하고 실패 또는 시간 초과를 명확히 전달합니다.
    private static async Task<byte[]> RunAsync(string executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var value in new[] { "-hide_banner", "-loglevel", "error", "-nostdin" }.Concat(arguments)) info.ArgumentList.Add(value);
        using var process = Process.Start(info)!;
        using var bytes = new MemoryStream();
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(bytes);
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        await stdout;
        Assert.True(process.ExitCode == 0, await stderr);
        return bytes.ToArray();
    }
}
