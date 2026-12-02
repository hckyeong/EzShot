using System.Globalization;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.History;
using SkiaSharp;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private readonly SemaphoreSlim _imageGate = new(1);
    private ImageDocument? _image;
    private long _imageGeneration;
    private CancellationTokenSource? _imageWork;
    private CaptureTransferFileStore? _imageTransfers;

    // 렌더링·조작과 세션 교체를 한 사용권에서 처리하고 오래된 세대 요청은 거절합니다.
    private async Task<HostResponse> HandleImageAsync(string method, JsonElement args, CancellationToken token)
    {
        if (method == "image.effect.cancel")
        {
            CancelImageWork();
            return new(null);
        }
        if (method == "image.history.drag") return await DragImagesAsync(args, token);
        if (method == "image.close") CancelImageWork();
        await _imageGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (method == "image.catalog") return new(ImageToolOptions.Catalog());
            if (method == "image.preferences.get") return new(GetImagePreferences());
            if (method == "image.preferences.save") return await SaveImagePreferencesAsync(args, token);
            if (method == "image.history") return new(ListImageHistory());
            if (method == "image.history.thumbnail") return new(null, Thumbnail(FindImage(ImageInput.Id(args) ?? throw new ArgumentException("캡처를 선택하세요.")).DisplayPngBytes));
            if (method == "image.open") { OpenImage(args, token); return new(ImageState()); }
            if (method == "image.close") { CloseImage(); return new(null); }
            if (method == "image.status") return new(ImageState());
            if (ImageInput.Get(args, "generation").ValueKind != JsonValueKind.Undefined &&
                ImageInput.Integer(args, "generation") != _imageGeneration)
                throw new OperationCanceledException("이미지 편집 세션이 변경되었습니다.");
            if (method == "image.history.delete") { RemoveImages(args, token); return new(ImageState()); }
            if (method is "image.history.copy" or "image.history.transfer" or "image.history.save")
                return await TransferImagesAsync(method, args, token);
            if (method == "image.paste") return await PasteImagesAsync(args, token);
            if (method == "image.frame" && _image is null)
                return new(null, ImageFrame.Pack(0, 0, 1, 1, [], token));

            var document = _image ?? throw new InvalidOperationException("이미지나 빈 캔버스를 여세요.");
            switch (method)
            {
                case "image.frame": return new(null, document.Frame(ImageInput.Flag(args, "force"), token));
                case "image.tool": document.SelectTool(ImageInput.String(args, "tool", 48)); break;
                case "image.option": document.SetOption(ImageInput.String(args, "key", 128), ImageInput.Get(args, "value")); break;
                case "image.option.interaction": document.OptionInteraction(ImageInput.Flag(args, "begin")); break;
                case "image.zoom": document.SetZoom(ImageInput.Number(args, "zoom")); break;
                case "image.original": document.ToggleOriginal(ImageInput.Flag(args, "show")); break;
                case "image.pointer": await ImageWorkAsync(async ct => { await document.PointerAsync(ImageInput.Get(args, "events"), ct); return true; }, token); break;
                case "image.command": document.Execute(ImageInput.String(args, "action", 48)); break;
                case "image.text": document.CommitText(args); break;
                case "image.nudge": document.Nudge(ImageInput.Point(args)); break;
                case "image.expand":
                    document.Session.ExpandCanvas(Margin(args, "left"), Margin(args, "top"), Margin(args, "right"), Margin(args, "bottom"));
                    break;
                case "image.sample": return new(document.Sample(ImageInput.Point(args)));
                case "image.copy":
                    ImageClipboard.WriteImage(document.Copy(ImageInput.Flag(args, "all")), token);
                    if (ImageInput.Flag(args, "all")) CommitImageHistory();
                    break;
                case "image.save":
                    await ImageFiles.SaveAsync(ImageInput.String(args, "path"), document.Output(), token);
                    CommitImageHistory();
                    break;
                case "image.insert": InsertImages(document, args, token); break;
                case "image.effect.preview":
                    return new(null, await ImageWorkAsync(ct => document.EffectFrameAsync(ImageInput.String(args, "id", 128, ""), ImageInput.Get(args, "values"), ct), token));
                case "image.effect.apply":
                    var applied = await ImageWorkAsync(ct => document.ApplyEffectAsync(ImageInput.String(args, "id", 128, ""), ImageInput.Get(args, "values"), ct), token);
                    if (!applied) throw new InvalidOperationException("현재 이미지에 효과를 적용할 수 없습니다.");
                    document.SelectTool("Select");
                    break;
                default: throw new ArgumentException("지원하지 않는 이미지 편집 요청입니다.");
            }
            return new(ImageState());
        }
        finally { _imageGate.Release(); }
    }

    // 캔버스 확장 여백을 정수와 엔진의 한 변 한도 안에서 받습니다.
    private static int Margin(JsonElement args, string key)
    {
        var value = ImageInput.Integer(args, key);
        if (value is < 0 or > 32768) throw new ArgumentOutOfRangeException(key);
        return (int)value;
    }

    // 효과·채우기의 취소 소스를 창 수명과 요청 토큰에 연결합니다.
    private async Task<T> ImageWorkAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
        Volatile.Write(ref _imageWork, work);
        try { return await action(work.Token); }
        finally { _ = Interlocked.CompareExchange(ref _imageWork, null, work); }
    }

    // 취소 명령은 진행 중인 작업이 엔진 잠금을 반납하기 전에도 도착합니다.
    private void CancelImageWork()
    {
        try { Volatile.Read(ref _imageWork)?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // 기록 전환이나 외부 파일 열기는 새 문서가 준비된 다음 이전 편집을 저장합니다.
    private void OpenImage(JsonElement args, CancellationToken token)
    {
        if (ImageInput.Flag(args, "blank")) { OpenBlankImage(2000, 1500); return; }
        if (ImageInput.Flag(args, "history"))
        {
            ScreenshotHistoryItem? item;
            lock (History) item = History.Items.FirstOrDefault();
            if (item is null) OpenBlankImage(2000, 1500);
            else if (_image?.Id != item.Id) ReplaceImage(new(item.PngBytes, item.EditedPngBytes, item.OriginalIsEmptyCanvas, item.Id, null));
            return;
        }
        var id = ImageInput.Id(args);
        var path = ImageInput.String(args, "path", fallback: "");
        if (id.HasValue)
        {
            if (_image?.Id == id) return;
            var item = FindImage(id.Value);
            ReplaceImage(new(item.PngBytes, item.EditedPngBytes, item.OriginalIsEmptyCanvas, item.Id, null));
            return;
        }
        if (path.Length == 0)
        {
            if (_image is not null) return;
            ScreenshotHistoryItem? latest;
            lock (History) latest = History.Items.FirstOrDefault();
            if (latest is not null) ReplaceImage(new(latest.PngBytes, latest.EditedPngBytes, latest.OriginalIsEmptyCanvas, latest.Id, null));
            return;
        }
        var input = ImageFiles.Read(path, token);
        var png = ImageFiles.Normalize(input);
        token.ThrowIfCancellationRequested();
        var entry = ScreenshotHistoryItem.Create(Path.GetFileName(path), png, false, DateTimeOffset.Now);
        var document = new ImageDocument(entry.PngBytes, null, false, entry.Id, path);
        ReplaceImage(document);
        lock (History) History.Add(entry);
    }

    // 새 투명 캔버스는 원본 기록과 첫 이미지 자동 맞춤 표식을 함께 보존합니다.
    private void OpenBlankImage(int width, int height)
    {
        ImageFiles.ValidateSize(width, height);
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (bitmap.GetPixels() == 0) throw new OutOfMemoryException("빈 캔버스를 할당할 수 없습니다.");
        bitmap.Erase(SKColors.Transparent);
        var item = ScreenshotHistoryItem.Create("빈 캔버스", ImageFiles.Encode(bitmap, SKEncodedImageFormat.Png), false, DateTimeOffset.Now) with
        {
            OriginalIsEmptyCanvas = true
        };
        ReplaceImage(new(item.PngBytes, null, true, item.Id, null));
        lock (History) History.Add(item);
    }

    // 이전 문서의 확정이 실패하면 새 문서만 해제하고 이전 편집을 보존합니다.
    private void ReplaceImage(ImageDocument document)
    {
        try
        {
            foreach (var (key, value) in GetImagePreferences()) document.Session.SetOption(key, value);
            CommitImageHistory();
        }
        catch { document.Dispose(); throw; }
        var old = _image;
        _image = document;
        _imageGeneration++;
        old?.Dispose();
    }

    // 저장 가능한 변경만 원본과 별도 필드에 기록하고 변경되지 않은 합성은 건너뜁니다.
    private void CommitImageHistory()
    {
        if (_image is not { } document) return;
        document.CommitPending();
        if (document.Id is not { } id || document.StoredVersion == document.Session.ContentVersion) return;
        var edited = document.Session.HasChanges ? document.Session.RenderPng() : null;
        lock (History) _ = History.UpdateEditedImage(id, edited);
        document.StoredVersion = document.Session.ContentVersion;
    }

    // 편집창을 닫기 전에 기록을 확정한 뒤 세션 자원을 놓습니다.
    private void CloseImage()
    {
        if (_image is null) return;
        CommitImageHistory();
        _image.Dispose();
        _image = null;
        _imageGeneration++;
    }

    // 호스트 수명 종료는 진행 중 취소를 먼저 요청하고 문서 자원을 반드시 반환합니다.
    private void DisposeImage()
    {
        CancelImageWork();
        _imageGate.Wait();
        try { CloseImage(); }
        finally
        {
            _image?.Dispose();
            _image = null;
            _imageGate.Release();
        }
    }

    // 이미지 없는 초기 창도 유효한 빈 표시 상태와 세대 번호를 반환합니다.
    private object ImageState() => _image?.State(_imageGeneration) ?? new { generation = _imageGeneration, width = 0, height = 0, toolId = "Select" };

    // 현재 기록 목록의 작은 표시 데이터를 별도 픽셀 전송과 연결합니다.
    private object[] ListImageHistory()
    {
        lock (History)
            return History.Items.Select(item => (object)new
            {
                item.Id, title = item.CaptureMode, date = item.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                edited = item.EditedPngBytes is not null, item.OriginalIsEmptyCanvas
            }).ToArray();
    }

    // 기록에 없는 식별자는 로컬 경로로 대체하지 않습니다.
    private ScreenshotHistoryItem FindImage(Guid id)
    {
        lock (History) return History.Items.FirstOrDefault(item => item.Id == id) ?? throw new FileNotFoundException("캡처 기록을 찾을 수 없습니다.");
    }

    // 기록 배열은 최대 길이와 모든 식별자를 먼저 확인합니다.
    private static HashSet<Guid> ImageIds(JsonElement args)
    {
        var input = ImageInput.Get(args, "ids");
        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() > 8192)
            throw new ArgumentException("선택한 캡처가 올바르지 않습니다.");
        var ids = new HashSet<Guid>();
        foreach (var value in input.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var id)) throw new ArgumentException("캡처 식별자가 올바르지 않습니다.");
            ids.Add(id);
        }
        return ids;
    }

    // 기록 삭제는 선택한 항목만 해제하고 열려 있던 항목이 사라지면 다음 기록을 표시합니다.
    private void RemoveImages(JsonElement args, CancellationToken token)
    {
        var all = ImageInput.Flag(args, "all");
        HashSet<Guid> ids = all ? [] : ImageIds(args);
        bool active = _image?.Id is { } current && (all || ids.Contains(current));
        if (active) CloseImage();
        lock (History)
        {
            if (all) History.Clear();
            else History.RemoveMany(History.Items.Where(item => ids.Contains(item.Id)).ToArray());
        }
        if (active) OpenImage(default, token);
    }

    // 한 번 확정한 기록을 외부 드래그·탐색기 복사·폴더 저장에 같은 순서로 제공합니다.
    private async Task<HostResponse> TransferImagesAsync(string method, JsonElement args, CancellationToken token)
    {
        CommitImageHistory();
        var all = ImageInput.Flag(args, "all");
        HashSet<Guid> ids = all ? [] : ImageIds(args);
        ScreenshotHistoryItem[] items;
        lock (History) items = History.Items.Where(item => all || ids.Contains(item.Id)).ToArray();
        if (items.Length == 0) return new(Array.Empty<string>());
        if (method == "image.history.save")
        {
            var folder = ImageInput.String(args, "folder");
            if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) throw new DirectoryNotFoundException("캡처를 저장할 폴더를 찾을 수 없습니다.");
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                var fileName = FormattableString.Invariant($"EzShot_{item.CapturedAt:yyyyMMdd_HHmmss}_{item.Id:N}.png");
                await ImageFiles.SaveAsync(Path.Combine(folder, fileName), item.DisplayPngBytes, token, overwrite: false);
            }
            return new(new { count = items.Length });
        }

        if (_imageTransfers is null)
        {
            var store = new CaptureTransferFileStore(Path.Combine(_paths.Root, "Transfer"));
            await store.InitializeAsync(WindowsBootSession.ReadIdentity());
            _imageTransfers = store;
        }
        token.ThrowIfCancellationRequested();
        var paths = await _imageTransfers.PrepareAsync(items);
        token.ThrowIfCancellationRequested();
        if (method == "image.history.copy") ImageClipboard.WriteFiles(paths, token);
        return new(paths);
    }

    // 캡처 파일 묶음을 준비한 뒤 OLE 드래그 중에는 다른 편집 명령을 가로막지 않습니다.
    private async Task<HostResponse> DragImagesAsync(JsonElement args, CancellationToken token)
    {
        string[] paths;
        await _imageGate.WaitAsync(token);
        try
        {
            if (ImageInput.Get(args, "generation").ValueKind != JsonValueKind.Undefined &&
                ImageInput.Integer(args, "generation") != _imageGeneration)
                throw new OperationCanceledException("이미지 편집 세션이 변경되었습니다.");
            paths = (string[])(await TransferImagesAsync("image.history.transfer", args, token)).Data!;
        }
        finally { _imageGate.Release(); }
        return new(new { transferred = await ImageNativeDrag.RunAsync(paths, token) });
    }

    // 기록 썸네일은 실제 캡처를 표시 크기로 줄여 이미지 바이트만 보냅니다.
    private static byte[] Thumbnail(byte[] png)
    {
        using var image = SKBitmap.Decode(png) ?? throw new InvalidDataException("캡처 썸네일을 읽을 수 없습니다.");
        float scale = Math.Min(1, Math.Min(144f / image.Width, 96f / image.Height));
        if (scale >= 1) return ImageFiles.Encode(image, SKEncodedImageFormat.Png);
        using var resized = image.Resize(new SKSizeI(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale))),
            new SKSamplingOptions(SKFilterMode.Linear)) ?? throw new InvalidOperationException("캡처 썸네일 크기를 바꿀 수 없습니다.");
        return ImageFiles.Encode(resized, SKEncodedImageFormat.Png);
    }

    // 선택한 파일이나 기록 PNG를 캔버스 좌표에 삽입하며 전체 합계 상한을 지킵니다.
    private void InsertImages(ImageDocument document, JsonElement args, CancellationToken token)
    {
        var paths = ImageInput.Get(args, "paths");
        var position = ImageInput.Get(args, "x").ValueKind == JsonValueKind.Undefined ? (SKPoint?)null : ImageInput.Point(args);
        var images = new List<byte[]>();
        var remaining = ImageFiles.MaximumInputBytes;
        if (paths.ValueKind != JsonValueKind.Undefined)
        {
            if (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() > 1024) throw new ArgumentException("이미지 파일은 한 번에 최대 1024개입니다.");
            foreach (var path in paths.EnumerateArray())
            {
                if (path.ValueKind != JsonValueKind.String || path.GetString() is not { Length: > 0 and <= 32767 } text)
                    throw new ArgumentException("이미지 경로가 올바르지 않습니다.");
                var source = ImageFiles.Read(text, token, remaining);
                remaining -= source.Length;
                images.Add(ImageFiles.Normalize(source, allowFirstFrame: true));
            }
        }
        else
        {
            var ids = ImageIds(args);
            ScreenshotHistoryItem[] items;
            lock (History) items = History.Items.Where(item => ids.Contains(item.Id)).ToArray();
            foreach (var item in items)
            {
                var png = item.DisplayPngBytes;
                remaining -= png.Length;
                if (remaining < 0) throw new InvalidOperationException("삽입할 이미지는 합계 256MiB 이하여야 합니다.");
                images.Add(png);
            }
        }
        token.ThrowIfCancellationRequested();
        document.Insert(images, position);
    }

    // 클립보드 파일·픽셀은 호스트에서 읽고 빈 창의 첫 붙여넣기는 원본 크기로 엽니다.
    private Task<HostResponse> PasteImagesAsync(JsonElement args, CancellationToken token)
    {
        var images = ImageClipboard.ReadImages(token);
        if (images.Count == 0) throw new InvalidOperationException("클립보드에 붙여넣을 이미지가 없습니다.");
        if (_image is null)
        {
            var first = ImageFiles.Size(images[0]);
            OpenBlankImage(first.Width, first.Height);
        }
        token.ThrowIfCancellationRequested();
        var position = ImageInput.Get(args, "x").ValueKind == JsonValueKind.Undefined ? (SKPoint?)null : ImageInput.Point(args);
        _image!.Insert(images, position);
        return Task.FromResult(new HostResponse(ImageState()));
    }
}
