using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using EzShot.App.Views;
using EzShot.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 백 번 중첩 보류와 재개를 반복해 이전 취소 세대가 즉시 해제되는지 확인합니다.
    private static void CheckPlaybackPauseGenerationLifetime()
    {
        using var source = new VideoCompositionPlaybackSource(TimeSpan.FromSeconds(1), 2, 2, 30, 1, null,
            (Func<TimeSpan, CancellationToken, Task<byte[]>>)((_, _) => Task.FromResult(new byte[16])));
        for (var index = 0; index < 100; index++)
        {
            var generation = Get<object>(source, "_interactionGeneration");
            var cancellation = InteractionField<CancellationTokenSource>(generation, "Cancellation");
            using var first = source.AcquireInteractionPause();
            using var second = source.AcquireInteractionPause();
            first.Dispose();
            Check(cancellation.IsCancellationRequested && ReferenceEquals(generation, Get<object>(source, "_interactionGeneration")),
                "중첩 보류가 남아 있는데 취소 세대가 교체됐습니다.");
            second.Dispose();
            var disposed = false;
            try { _ = cancellation.Token; }
            catch (ObjectDisposedException) { disposed = true; }
            Check(disposed, "재개 뒤 사용자가 없는 이전 취소 세대가 해제되지 않았습니다.");
        }
        Record("재생 공급 백 회 중첩 보류·재개 취소 세대 해제", new { cycles = 100 });
    }

    // 재사용되는 타일의 실제 픽셀을 안정된 세계 좌표 순서로 읽습니다.
    private static byte[] ReadInteractionPixels(VideoEditorWindow window)
    {
        var tiles = Get<Canvas>(window, "InteractionTiles").Children.OfType<Image>()
            .OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft).ToArray();
        using var result = new MemoryStream();
        foreach (var image in tiles)
        {
            Check(image.Source is WriteableBitmap, "조작 타일의 실제 픽셀 버퍼가 없습니다.");
            using var pixels = ((WriteableBitmap)image.Source).PixelBuffer.AsStream();
            pixels.CopyTo(result);
        }
        return result.ToArray();
    }

    // 특정 세계 좌표의 타일 픽셀을 읽어 효과와 영상의 실제 가림을 검사합니다.
    private static byte[] ReadInteractionPixel(VideoEditorWindow window, double x, double y)
    {
        foreach (var image in Get<Canvas>(window, "InteractionTiles").Children.OfType<Image>())
        {
            var left = Canvas.GetLeft(image); var top = Canvas.GetTop(image);
            if (x < left || y < top || x >= left + image.Width || y >= top + image.Height) continue;
            var bitmap = (WriteableBitmap)image.Source;
            var px = Math.Clamp((int)((x - left) * bitmap.PixelWidth / image.Width), 0, bitmap.PixelWidth - 1);
            var py = Math.Clamp((int)((y - top) * bitmap.PixelHeight / image.Height), 0, bitmap.PixelHeight - 1);
            using var stream = bitmap.PixelBuffer.AsStream();
            stream.Position = (py * bitmap.PixelWidth + px) * 4;
            var pixel = new byte[4]; stream.ReadExactly(pixel); return pixel;
        }
        throw new InvalidOperationException("검사할 세계 좌표의 조작 타일이 없습니다.");
    }

    // 비공개 세션의 공개 필드도 함께 읽어 자원 수명을 관측합니다.
    private static T InteractionField<T>(object target, string name) =>
        (T)(target.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(target) ?? throw new MissingFieldException(target.GetType().Name, name));

    // 취소 이후 작업자 종료와 원본·표시·공급 보류 임대 반환을 함께 확인합니다.
    private static async Task CheckInteractionReleasedAsync(VideoEditorWindow window, object? session)
    {
        await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
        await Get<Task>(window, "_interactionReleaseTask").WaitAsync(TimeSpan.FromSeconds(60));
        Check(Get<object?>(window, "_canvasInteraction") is null
            && Get<Canvas>(window, "InteractionTiles").Children.Count == 0
            && Get<Canvas>(window, "InteractionSurface").Visibility == Visibility.Collapsed,
            "취소 뒤 조작 세션 또는 표시 타일이 남았습니다.");
        if (session is not null)
            Check(InteractionField<IList>(session, "Pauses").Count == 0
                && InteractionField<IList>(session, "Reservations").Count == 0,
                "취소 뒤 공급 보류 또는 조작 메모리 임대가 반환되지 않았습니다.");
    }

    // 현재 FFmpeg 프로세스 식별자를 읽으며 프로세스 핸들을 즉시 반환합니다.
    private static HashSet<int> InteractionDecoderProcesses()
    {
        var ids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName("ffmpeg"))
            using (process) ids.Add(process.Id);
        return ids;
    }

    // 순수 화면 이동은 준비된 한 장을 재사용하고 취소 때 공급 임대를 반환합니다.
    private static async Task CheckCanvasPanInteractionAsync(VideoEditorWindow window)
    {
        Invoke(window, "CancelEffectInteraction");
        await Get<Task>(window, "_interactionReleaseTask").WaitAsync(TimeSpan.FromSeconds(60));
        var view = Editor(window).Project.CompositionView;
        object? session = null;
        try
        {
            Check((bool)Invoke(window, "TryBeginCompositionPan", new Point(20, 20), false, true)!,
                "중앙 버튼의 화면 이동이 시작되지 않았습니다.");
            session = Get<object>(window, "_canvasInteraction");
            Check(session is not null, "화면 이동 세션이 생성되지 않았습니다.");
            await InteractionField<Task>(session!, "Work").WaitAsync(TimeSpan.FromSeconds(60));
            var image = Get<Image>(window, "EffectDraftImage");
            var bitmap = image.Source;
            Check(bitmap is WriteableBitmap, "화면 이동의 현재 프레임이 준비되지 않았습니다.");
            var coordinator = Get<object>(window, "_frameCoordinator");
            var rendered = (long)coordinator.GetType().GetProperty("RenderedFrames")!.GetValue(coordinator)!;
            for (var index = 0; index < 12; index++)
            {
                Invoke(window, "UpdateCompositionPan", new Point(30 + index, 40 + index));
                await DispatcherTurnAsync();
                Check(ReferenceEquals(bitmap, image.Source), "화면 이동마다 표시 프레임이 다시 생성됐습니다.");
            }
            Check((long)coordinator.GetType().GetProperty("RenderedFrames")!.GetValue(coordinator)! == rendered,
                "순수 화면 이동 중 합성 프레임이 추가 렌더됐습니다.");
            Check(session!.GetType().GetField("Renderer")!.GetValue(session) is null,
                "순수 화면 이동이 타일 합성기를 만들었습니다.");
            Record("숨김 화면 이동의 현재 프레임 재사용 및 추가 합성 없음", new { updates = 12, rendered });
        }
        finally
        {
            Invoke(window, "CancelPlacementInteraction");
            await CheckInteractionReleasedAsync(window, session);
            Editor(window).SetCompositionView(view); Invoke(window, "RefreshComposition");
        }
    }
}
