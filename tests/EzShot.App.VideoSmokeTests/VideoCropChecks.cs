using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 실제 제품 창에서 영상 하나를 배치해 자르기 토글·표시·저장·픽셀을 집중 검사합니다.
    private static async Task CropOnlyAsync(EzShot.Core.VideoLibrary.VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            await RequestAsync(window, "insert", assets[0].Id, TimeSpan.Zero, 1);
            await VideoCropChecksAsync(window);
        }
        finally { window.Close(); }
    }

    // 숨김 편집창에서 자르기 모드·고정 프레임·저장·복원 및 일반 크기 조절 복귀를 확인합니다.
    private static async Task VideoCropChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "캔버스 자르기와 고정 배율";
        var editor = Editor(window);
        var original = editor.Project;
        var selected = Get<Guid?>(window, "_selectedClip");
        var placement = original.Placements[0];
        var clip = original.Clips.First(c => c.PlacementId == placement.Id);
        var gestureField = typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await InvokeTask(window, "SeekProgramAsync", VideoTimelineLayout.GetClipStart(original, clip));
        Invoke(window, "ClearPlacementSelection");
        SetClipSpeedCheckField(window, "_selectedClip", clip.Id);
        Invoke(window, "SyncPlacementSelection", true);
        Invoke(window, "RefreshEditor");
        var cropButton = Get<ToggleButton>(window, "CropToolButton");
        Check((string)Get<ToggleButton>(window, "RazorToolButton").Content == "컷", "타임라인 도구 이름이 컷이 아닙니다.");
        cropButton.IsChecked = true;
        Invoke(window, "CropTool_Click", cropButton, new RoutedEventArgs());
        Check(Get<bool>(window, "_cropMode") && !Get<CheckBox>(window, "PlacementAspect").IsEnabled, "자르기 모드가 활성화되지 않았습니다.");
        var start = new Point(0, 0);
        var gesture = Invoke(window, "CreatePlacementGesture", placement, start, 0)!;
        gestureField.SetValue(window, gesture);
        var zoom = original.CompositionView.Zoom;
        Invoke(window, "UpdatePlacementGesture", new Point(placement.Width / 4 * zoom, placement.Height / 4 * zoom), false, false, true);
        var cropped = ResizeCurrent(gesture);
        Check(cropped.Crop == new VideoSourceCrop(.25, .25, 1, 1) && cropped.Width == placement.Width * .75 && cropped.Height == placement.Height * .75,
            "화면 배율을 고려한 자르기 영역이 다릅니다.");
        Check(VideoPlacementCrop.GetFullBounds(cropped) == placement, "자르기로 영상 배율이나 원본 위치가 달라졌습니다.");
        await InvokeTask(window, "PreparePlacementFramesAsync", gesture);
        await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
        SetClipSpeedCheckField(window, "_placementPrepared", true);
        Invoke(window, "RefreshComposition");
        var session = Get<object>(window, "_canvasInteraction");
        Check(ReadInteractionPixels(window).Length > 0, "자르기의 실제 합성 타일이 준비되지 않았습니다.");
        var center = ReadInteractionPixel(window, cropped.X + cropped.Width / 2, cropped.Y + cropped.Height / 2);
        Check(center[3] == 255, "자른 영상 내부의 실제 합성 픽셀이 비어 있습니다.");
        var mask = ((RectangleGeometry)Get<Canvas>(window, "InteractionSurface").Clip).Rect;
        var bounds = Get<VideoCanvasBounds>(window, "_effectDraftBounds");
        Check(mask.X == bounds.X && mask.Y == bounds.Y && mask.Width == bounds.Width && mask.Height == bounds.Height,
            "자르기 타일의 표시 경계가 합성 캔버스와 다릅니다.");
        await CaptureLayoutAsync(window);
        File.Move(Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
            Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-canvas-crop.png"), true);
        Invoke(window, "CancelPlacementInteraction");
        await CheckInteractionReleasedAsync(window, session);
        Check(editor.Project.Placements.SequenceEqual(original.Placements), "자르기 취소가 편집본을 바꿨습니다.");
        await InvokeTask(window, "ApplyPlacementAsync", cropped);
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        var saved = (await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync())!;
        Check(saved.Placements.Single(p => p.Id == placement.Id) == cropped, "자르기가 자동 저장에 반영되지 않았습니다.");
        var restoreGesture = Invoke(window, "CreatePlacementGesture", cropped, start, 0)!;
        gestureField.SetValue(window, restoreGesture);
        Invoke(window, "UpdatePlacementGesture", new Point(-placement.Width * zoom, -placement.Height * zoom), false, false, true);
        Check(ResizeCurrent(restoreGesture) == placement, "자르기 바깥 드래그로 원본 범위가 복원되지 않았습니다.");
        Invoke(window, "CancelPlacementInteraction");
        cropButton.IsChecked = false;
        Invoke(window, "CropTool_Click", cropButton, new RoutedEventArgs());
        var resize = Invoke(window, "CreatePlacementGesture", cropped, start, 5)!;
        gestureField.SetValue(window, resize);
        Invoke(window, "UpdatePlacementGesture", new Point(20 * zoom, 0), false, false, true);
        Check(ResizeCurrent(resize).Crop == cropped.Crop && Math.Abs(ResizeCurrent(resize).Width - cropped.Width - 20) < .001,
            "자르기를 끈 뒤 일반 크기 조절이 복원되지 않았습니다.");
        Invoke(window, "CancelPlacementInteraction");
        await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
        Check(editor.Project.Placements.SequenceEqual(original.Placements), "자르기 실행 취소가 원래 배치를 복원하지 못했습니다.");
        await ButtonEditAsync(window, "Redo_Click", original.Clips.Count);
        Check(editor.Project.Placements.Single(p => p.Id == placement.Id) == cropped, "자르기 다시 실행 결과가 다릅니다.");
        await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
        Invoke(window, "SetCropMode", true);
        Check((bool)Invoke(window, "TryExecuteVideoShortcut", Windows.System.VirtualKey.Escape, Windows.System.VirtualKeyModifiers.None, cropButton, false)! &&
            !Get<bool>(window, "_cropMode"), "Esc가 자르기 모드만 종료하지 않았습니다.");
        Invoke(window, "SetCropMode", true);
        Check((bool)Invoke(window, "TryExecuteVideoShortcut", Windows.System.VirtualKey.C, Windows.System.VirtualKeyModifiers.None, cropButton, false)! &&
            !Get<bool>(window, "_cropMode") && Get<VideoTimelineControl>(window, "Timeline").RazorMode, "C가 캔버스 자르기를 끄고 컷으로 전환하지 않았습니다.");
        Invoke(window, "SetRazor", false);
        SetClipSpeedCheckField(window, "_selectedClip", selected);
        await InvokeTask(window, "SeekProgramAsync", original.Playhead);
        Invoke(window, "RefreshEditor");
        Record("자르기 토글·원본 배율·표시 경계·자동 저장·일반 조절 복귀·실행 취소", new { cropped.Width, cropped.Height, cropped.Crop });
        await VideoCropPreviewPixelsAsync();
    }

    // 실제 파이프 미리보기의 자른 픽셀을 별도 FFmpeg 기준 프레임과 비교합니다.
    private static async Task VideoCropPreviewPixelsAsync()
    {
        Program.Stage = "자르기 미리보기 실제 픽셀";
        var sourcePath = Path.Combine(Program.Workspace, "crop-pattern.mkv");
        var ffmpeg = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe");
        await RunCropFfmpegAsync(ffmpeg, ["-y", "-f", "lavfi", "-i", "testsrc=size=64x32:rate=30:duration=1", "-c:v", "ffv1", "-pix_fmt", "yuv444p", sourcePath]);
        var asset = new VideoAsset { VideoPath = sourcePath, Duration = TimeSpan.FromSeconds(1), Width = 64, Height = 32, FrameRateNumerator = 30 };
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 64, 32, 0, 0);
        var cropped = VideoPlacementCrop.FromBounds(editor.Project.Placements[0], editor.Project.Placements[0] with { X = 33, Y = 9, Width = 30, Height = 14 });
        editor.UpdatePlacement(cropped);
        var type = typeof(VideoEditorWindow).Assembly.GetType("EzShot.App.Services.VideoCompositionFrameSource")!;
        foreach (var divisor in new[] { 1, 2, 4, 8 })
        {
            var dimensions = VideoPreviewQuality.GetDimensions(30, 14, divisor);
            var width = dimensions.Width; var height = dimensions.Height;
            using var frameSource = (IDisposable)Activator.CreateInstance(type, ffmpeg, editor.Project,
                new Dictionary<Guid, string> { [asset.Id] = sourcePath }, width, height, new Dictionary<Guid, VideoAsset> { [asset.Id] = asset })!;
            var task = (Task<byte[]>)type.GetMethod("RenderFrameAsync")!.Invoke(frameSource, [TimeSpan.Zero, CancellationToken.None])!;
            var pixels = await task.WaitAsync(Timeout);
            frameSource.Dispose();
            await ((Task)type.GetProperty("Completion")!.GetValue(frameSource)!).WaitAsync(Timeout);
            var reference = await RunCropFfmpegAsync(ffmpeg, ["-i", sourcePath, "-vf", $"format=bgra,crop=30:14:33:9:exact=1,scale={width}:{height}:flags=bilinear,setsar=1", "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            Check(pixels.SequenceEqual(reference), $"1/{divisor} 자르기 미리보기 픽셀이 실제 원본 영역과 다릅니다.");
            Record("자르기 파이프 미리보기 픽셀 일치", new { divisor, width, height, bytes = pixels.Length });
        }
    }

    // 자르기 검사의 작은 기준 프레임만 숨김 FFmpeg로 만들고 출력·오류를 함께 회수합니다.
    private static async Task<byte[]> RunCropFfmpegAsync(string executable, string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var value in new[] { "-hide_banner", "-loglevel", "error", "-nostdin" }.Concat(arguments)) info.ArgumentList.Add(value);
        using var process = Process.Start(info)!;
        using var bytes = new MemoryStream();
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(bytes);
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(Timeout); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        await stdout;
        Check(process.ExitCode == 0, await stderr);
        return bytes.ToArray();
    }
}
