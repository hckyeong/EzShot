using EzShot.Core.VideoEditing;
using Windows.ApplicationModel.DataTransfer;

namespace EzShot.App.Services;

public interface IVideoTimelineClipboard
{
    bool HasSelection { get; }
    // 선택한 편집값을 운영체제 클립보드와 연결해 보관합니다.
    void SetSelection(VideoTimelineSelection selection);
    // 운영체제 클립보드가 바뀌지 않은 경우에만 보관한 편집값을 반환합니다.
    Task<VideoTimelineSelection?> GetSelectionAsync();
    // 창 수명이 끝날 때 편집값 참조를 해제합니다.
    void Clear();
}

public sealed class VideoTimelineClipboardService : IVideoTimelineClipboard
{
    private const string Format = "EzShot.VideoTimeline.Selection.v1";
    private VideoTimelineSelection? _selection;
    private string? _token;
    public bool HasSelection => _selection is not null;

    // 운영체제 클립보드 기록이 성공한 뒤에만 창 수명의 편집 스냅샷을 교체합니다.
    public void SetSelection(VideoTimelineSelection selection)
    {
        var token = Guid.NewGuid().ToString("N");
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetData(Format, token);
        Clipboard.SetContent(package);
        _token = token; _selection = selection;
    }

    // 다른 앱이나 텍스트 복사가 클립보드를 바꿨으면 오래된 조각을 붙이지 않습니다.
    public async Task<VideoTimelineSelection?> GetSelectionAsync()
    {
        var content = Clipboard.GetContent();
        if (_selection is null || !content.Contains(Format)) return null;
        return await content.GetDataAsync(Format) is string token && token == _token ? _selection : null;
    }

    // 편집창이 닫히면 보관한 편집값만 해제하고 다른 앱의 클립보드는 건드리지 않습니다.
    public void Clear() { _selection = null; _token = null; }
}
