using System.Runtime.InteropServices.WindowsRuntime;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private VideoTimelineProject? _effectDraftWanted;
    private VideoCanvasBounds? _effectDraftBounds;
    private Task _effectDraftTask = Task.CompletedTask;
    private int _effectDraftVersion;
    private Action<Color>? _effectEyedropper;
    private byte[]? _effectSamplePixels;
    private VideoCanvasBounds? _effectSampleBounds;
    private IDisposable? _effectSampleLease;
    private int _effectSampleWidth, _effectSampleHeight, _effectSampleVersion;
    private Task _effectSampleTask = Task.CompletedTask;

    // 같은 조작의 입력은 수명을 바꾸지 않고 최신 대기 프로젝트 하나로 합칩니다.
    private void QueueEffectDraft(VideoTimelineProject project)
    {
        if (_closed || _closing) return;
        BeginCanvasInteraction();
        _effectDraftWanted = project;
        if (_effectDraftTask.IsCompleted) _effectDraftTask = RenderEffectDraftLoopAsync();
    }

    // 원본 준비 뒤에는 작업자에서 변경 타일만 계산하고 최신 대기 입력 한 건을 이어서 처리합니다.
    private async Task RenderEffectDraftLoopAsync()
    {
        while (!_closed && _effectDraftWanted is { } project)
        {
            _effectDraftWanted = null;
            var version = _effectDraftVersion;
            var session = _canvasInteraction;
            if (session is null) return;
            var token = session.Cancellation.Token;
            try
            {
                var rendering = RenderInteractionFrameAsync(session, project);
                session.Work = rendering;
                var frame = await rendering;
                if (_closed || version != _effectDraftVersion || token.IsCancellationRequested) continue;
                _interactionPresentedProject = project;
                PresentInteractionFrame(session, frame);
                DrawCompositionGuides();
                RefreshEffectGuides();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!_closed && version == _effectDraftVersion)
                { CancelEffectInteraction(); CancelPlacementInteraction(); ShowOperationError(error); }
            }
        }
    }

    // 사용권과 디코더 종료를 묶어 효과를 포함한 실제 최종 프레임을 읽습니다.
    private async Task<byte[]> RenderEffectFrameAsync(VideoTimelineProject project, int width, int height, CancellationToken token)
    {
        var assets = project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id,
            id => FindAsset(id) ?? throw new FileNotFoundException("효과 미리보기 원본을 찾을 수 없습니다."));
        var paths = assets.ToDictionary(p => p.Key, p => p.Value.VideoPath);
        var leases = new List<IDisposable>();
        VideoCompositionFrameSource? source = null;
        try
        {
            foreach (var id in assets.Keys) leases.Add(_library.AcquireLease(id));
            source = new VideoCompositionFrameSource(AppServices.FfmpegPath!, CreateFrameRatePreviewProject(project), paths, width, height, assets, singleFrame: true);
            return await source.RenderFrameAsync(project.Playhead, token);
        }
        finally
        {
            if (source is not null) { source.Dispose(); await source.Completion; }
            foreach (var lease in leases) lease.Dispose();
        }
    }

    // 취소된 세대의 화면과 버퍼를 해제하여 새 편집으로 남지 않게 합니다.
    private void ClearEffectDraft()
    {
        _effectDraftVersion++; _effectDraftWanted = null;
        _interactionPresentedProject = null;
        EffectDraftImage.Source = null; EffectDraftImage.Visibility = Visibility.Collapsed; _effectDraftBounds = null;
        InteractionSurface.Visibility = Visibility.Collapsed;
        InteractionTiles.Children.Clear(); _interactionTiles.Clear();
        if (_canvasInteraction is { } session)
        {
            _canvasInteraction = null; session.Cancellation.Cancel();
            var release = ReleaseInteractionAsync(session);
            _interactionReleaseTask = _interactionReleaseTask.IsCompleted ? release : Task.WhenAll(_interactionReleaseTask, release);
        }
        if (!_closed) PlayerElement.Visibility = Visibility.Visible;
    }

    // 색상 선택은 현재 시각의 최종 합성 픽셀을 준비한 뒤 캔버스 클릭을 기다립니다.
    private void BeginEffectEyedropper(Action<Color> apply)
    {
        if (!_effectSampleTask.IsCompleted) return;
        CancelEffectEyedropper();
        _effectSampleTask = PrepareEffectEyedropperAsync(apply);
    }

    // 소스 영상과 도형이 모두 포함된 샘플을 공통 RAM 예산 안에 보관합니다.
    private async Task PrepareEffectEyedropperAsync(Action<Color> apply)
    {
        var version = ++_effectSampleVersion;
        IDisposable? reservation = null;
        try
        {
            _player.Pause();
            var project = _editor.Project;
            if (!project.HasContent) { StatusText.Text = "색상을 추출할 영상이나 효과를 먼저 추가하세요."; return; }
            var bounds = project.CanvasBounds;
            var (width, height) = GetPreviewDimensions(bounds.Width, bounds.Height);
            using var session = await _previewMemoryController.RegisterSessionAsync(checked((long)width * height * 4), false, _lifetime.Token,
                scratchBytes: project.Effects.Count == 0 ? 0 : checked((long)width * height * 16));
            reservation = await _previewMemoryController.Managed.ReserveAsync(checked((long)width * height * 4), _lifetime.Token);
            var pixels = await RenderEffectFrameAsync(project, width, height, _lifetime.Token);
            if (_closed || version != _effectSampleVersion) return;
            _effectSamplePixels = pixels; _effectSampleBounds = bounds; _effectSampleWidth = width; _effectSampleHeight = height;
            _effectSampleLease = reservation; reservation = null; _effectEyedropper = apply;
            StatusText.Text = "스포이드: 캔버스의 색상을 클릭하세요. Esc 또는 오른쪽 클릭으로 취소합니다.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { ShowOperationError(error); }
        finally { reservation?.Dispose(); }
    }

    // 화면 좌표를 현재 합성 픽셀로 바꾸고 한 번 선택한 후 버퍼를 해제합니다.
    private bool TrySampleEffectColor(Point point, bool cancel)
    {
        if (_effectEyedropper is not { } apply || _effectSamplePixels is not { } pixels || _effectSampleBounds is not { } bounds) return false;
        if (cancel) { CancelEffectEyedropper(); return true; }
        var world = ScreenToWorld(point);
        if (world.X < bounds.X || world.Y < bounds.Y || world.X >= bounds.X + bounds.Width || world.Y >= bounds.Y + bounds.Height) return true;
        var x = Math.Clamp((int)((world.X - bounds.X) / bounds.Width * _effectSampleWidth), 0, _effectSampleWidth - 1);
        var y = Math.Clamp((int)((world.Y - bounds.Y) / bounds.Height * _effectSampleHeight), 0, _effectSampleHeight - 1);
        var offset = (y * _effectSampleWidth + x) * 4;
        var color = Color.FromArgb(255, pixels[offset + 2], pixels[offset + 1], pixels[offset]);
        CancelEffectEyedropper(); apply(color); return true;
    }

    // 색상 추출의 지연 결과와 메모리 사용권을 함께 무효화합니다.
    private void CancelEffectEyedropper()
    {
        _effectSampleVersion++; _effectEyedropper = null; _effectSamplePixels = null; _effectSampleBounds = null;
        _effectSampleLease?.Dispose(); _effectSampleLease = null;
    }
}
