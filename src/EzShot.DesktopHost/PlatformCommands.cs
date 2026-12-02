using System.Runtime.InteropServices;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.Activation;
using EzShot.Core.Capture;
using EzShot.Core.History;
using SkiaSharp;
using Windows.Graphics;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private readonly DisplayMonitorService _monitors = new();
    private readonly UnitRegionDetectionService _regions;
    private readonly object _captureLock = new();
    private CancellationTokenSource? _capture;
    private string? _captureDiagnostic;

    // Win32 화면 좌표를 다른 DPI의 모니터에서도 물리 픽셀 단위로 사용합니다.
    internal static void InitializePlatform() => _ = SetProcessDpiAwarenessContext(-4);

    // 화면 선택·촬영·기록 상태만 관리하며 원본 픽셀은 바이너리 호출로 반환합니다.
    private async Task<HostResponse> HandlePlatformAsync(string method, JsonElement args, CancellationToken token)
    {
        switch (method)
        {
            case "platform.monitors":
                return new(_monitors.GetMonitors().Select(monitor => new
                {
                    DeviceName = monitor.Name, monitor.Bounds, monitor.IsPrimary,
                    Label = $"{monitor.Name} ({monitor.Bounds.Width} × {monitor.Bounds.Height})"
                }).ToArray());
            case "capture.hit":
                var x = args.GetProperty("x").GetInt32();
                var y = args.GetProperty("y").GetInt32();
                token.ThrowIfCancellationRequested();
                return new(_regions.DetectTargetAtPoint(new PointInt32(x, y))?.Candidate.Bounds);
            case "platform.externalEdit":
                var command = ReadOptional<string[]>(args, "arguments") ?? [];
                if (!ExternalEditRequest.TryParseArguments(command, out var request, out var error)) throw new ArgumentException(error);
                if (request is null) return new(null);
                var video = string.Equals(Path.GetExtension(request.Path), ".mp4", StringComparison.OrdinalIgnoreCase);
                return new(new { Kind = video ? "video" : "image", Path = request.Path });
            case "capture.snapshotPrepare":
                PrepareSnapshot(token);
                return new(null);
            case "capture.snapshotFrame":
                return new(null, SnapshotPng(args.Deserialize<ScreenRect>(HostProtocol.Json), token));
            case "capture.snapshotClear":
                ClearSnapshot();
                return new(null);
            case "capture.take":
                return await CaptureAsync(args, token).ConfigureAwait(false);
            case "capture.cancel":
                lock (_captureLock) _capture?.Cancel();
                return new(null);
            case "capture.diagnostic":
                return new(new { message = Volatile.Read(ref _captureDiagnostic) });
            case "capture.history":
                lock (History) return new(History.Items.Select(item => new { item.Id, item.CaptureMode, item.CapturedAt, item.ClipboardCopied }).ToArray());
            case "capture.historyImage":
                return new(null, HistoryThumbnail(args));
            case "capture.historyRemove":
                var ids = (ReadOptional<Guid[]>(args, "ids") ?? []).ToHashSet();
                lock (History) History.RemoveMany(History.Items.Where(item => ids.Contains(item.Id)).ToArray());
                return new(null);
            case "capture.historyClear":
                lock (History) History.Clear();
                return new(null);
            case "capture.historyCopy":
                byte[] bytes;
                lock (History) bytes = HistoryItem(args).DisplayPngBytes;
                ImageClipboard.WriteImage(bytes, token);
                return new(null);
            default:
                throw new ArgumentException("지원하지 않는 캡처 요청입니다.");
        }
    }

    // 단위 영역은 물리 커서 지점으로, 전체·모니터 캡처는 현재 표시 장치 정보로 계산합니다.
    private (ScreenRect Rectangle, UnitRegionSelectionResult? Target) CaptureBounds(JsonElement args)
    {
        var mode = ReadRequiredText(args, "mode");
        if (mode is "unit" or "scroll")
        {
            var point = args.GetProperty("point");
            var x = point.GetProperty("x").GetInt32();
            var y = point.GetProperty("y").GetInt32();
            var target = _regions.DetectTargetAtPoint(new PointInt32(x, y))
                ?? throw new InvalidOperationException("선택 위치에서 캡처할 단위영역을 찾을 수 없습니다.");
            return (target.Candidate.Bounds, target);
        }

        var displays = _monitors.GetMonitors();
        if (displays.Count == 0) throw new InvalidOperationException("사용할 모니터가 없습니다.");
        if (mode == "monitor")
        {
            var name = ReadRequiredText(args, "monitor");
            var selected = displays.FirstOrDefault(monitor => monitor.Name == name)
                ?? throw new InvalidOperationException("선택한 모니터가 더 이상 연결되어 있지 않습니다.");
            return (selected.Bounds, null);
        }
        var left = displays.Min(display => display.Bounds.X);
        var top = displays.Min(display => display.Bounds.Y);
        var right = displays.Max(display => display.Bounds.X + display.Bounds.Width);
        var bottom = displays.Max(display => display.Bounds.Y + display.Bounds.Height);
        var desktop = new ScreenRect(left, top, right - left, bottom - top);
        if (mode == "screen") return (desktop, null);
        if (mode is not ("area" or "fixed")) throw new ArgumentException("지원하지 않는 캡처 영역입니다.");

        var requested = args.GetProperty("rect").Deserialize<ScreenRect>(HostProtocol.Json);
        if (requested.X < left || requested.Y < top || requested.Width < 1 || requested.Height < 1 ||
            (long)requested.X + requested.Width > right || (long)requested.Y + requested.Height > bottom)
            throw new ArgumentException("선택 영역이 현재 모니터 범위를 벗어났습니다.");
        return (requested, null);
    }

    // 원본 촬영을 하나씩 처리하고 기존 세션 기록과 클립보드 계약을 공유합니다.
    private async Task<HostResponse> CaptureAsync(JsonElement args, CancellationToken token)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_captureLock)
        {
            if (_capture is not null) throw new InvalidOperationException("다른 캡처가 진행 중입니다.");
            _capture = canceled;
        }
        ScrollCaptureDiagnosticSession? diagnostic = null;
        try
        {
            var mode = ReadRequiredText(args, "mode");
            var title = mode switch
            {
                "area" => "직접 지정", "fixed" => "영역 캡처", "unit" => "단위영역 캡처",
                "screen" => "전체 화면 캡처", "monitor" => "선택 모니터 캡처", "scroll" => "스크롤 캡처",
                _ => throw new ArgumentException("지원하지 않는 캡처 방식입니다.")
            };
            var (rectangle, target) = CaptureBounds(args);
            byte[] bytes;
            string? note = null;
            if (mode == "scroll")
            {
                diagnostic = new ScrollCaptureDiagnosticSession("EzShot Tauri");
                var result = await new BrowserScrollCaptureService(new ScreenshotCaptureService())
                    .CaptureAsync(target!, new ScrollCaptureSessionOptions { SessionId = diagnostic.SessionId, Diagnostics = diagnostic }, canceled.Token)
                    .ConfigureAwait(false);
                bytes = result.PngBytes;
                if (result.IsPartial) note = result.StopReason ?? "일부 이음새를 추정했습니다.";
                diagnostic.Complete();
            }
            else if (ReadOptional<bool?>(args, "frozen") == true)
            {
                bytes = SnapshotPng(rectangle, canceled.Token);
            }
            else
            {
                bytes = await Task.Run(() => ScreenshotCaptureService.CapturePng(rectangle, canceled.Token), canceled.Token).ConfigureAwait(false);
            }
            var clipboardCopied = false;
            if (CurrentSettings.CopyScreenshotToClipboard)
            {
                try { ImageClipboard.WriteImage(bytes, canceled.Token); clipboardCopied = true; }
                catch (Exception error) when (error is not OperationCanceledException) { note ??= "클립보드 복사에는 실패했지만 기록에 저장되었습니다."; }
            }
            var item = ScreenshotHistoryItem.Create(title, bytes, clipboardCopied, DateTimeOffset.Now);
            lock (History) History.Add(item);
            return new(new { item.Id, item.CaptureMode, item.CapturedAt, item.ClipboardCopied, note });
        }
        catch (OperationCanceledException)
        {
            diagnostic?.Cancel();
            throw;
        }
        catch (Exception error)
        {
            diagnostic?.Fail("SC-CAPTURE", error);
            throw;
        }
        finally
        {
            if (diagnostic is not null) Volatile.Write(ref _captureDiagnostic, ScrollCaptureDiagnosticFormatter.FormatSummary(diagnostic.GetSnapshot()));
            lock (_captureLock) _capture = null;
        }
    }

    // 공유 기록 안에서만 선택한 항목을 읽습니다. 호출자는 기록 잠금을 가집니다.
    private ScreenshotHistoryItem HistoryItem(JsonElement args)
    {
        var id = args.GetProperty("id").GetGuid();
        return History.Items.FirstOrDefault(item => item.Id == id)
            ?? throw new KeyNotFoundException("캡처 기록을 찾을 수 없습니다.");
    }

    // 목록 행에는 제한된 썸네일만 반환해 원본 프레임을 반복 전송하지 않습니다.
    private byte[] HistoryThumbnail(JsonElement args)
    {
        byte[] bytes;
        lock (History) bytes = HistoryItem(args).DisplayPngBytes;
        using var codec = SKCodec.Create(new SKMemoryStream(bytes))
            ?? throw new InvalidDataException("캡처 이미지를 열 수 없습니다.");
        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > 128L * 1024 * 1024)
            throw new InvalidDataException("캡처 기록의 크기가 허용 범위를 초과했습니다.");
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("캡처 이미지를 해석할 수 없습니다.");
        var scale = Math.Min(1d, Math.Min(240d / source.Width, 144d / source.Height));
        var info = new SKImageInfo(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
        using var thumbnail = bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear));
        using var encoded = thumbnail?.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("캡처 썸네일을 만들 수 없습니다.");
        return encoded.ToArray();
    }

    // 호스트의 운영체제 좌표 인식 모드를 지정합니다.
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint dpiContext);
}
