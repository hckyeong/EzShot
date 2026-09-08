using EzShot.App.Services;
using EzShot.Core.Capture;
using Windows.Graphics;

namespace EzShot.ScrollTarget.Tests;

public sealed class ScrollCaptureTargetTests
{
    // 음수 모니터 좌표에서 창 경계와 본문 경계를 독립적으로 보존합니다.
    [Fact]
    public void ClickUpdatePreservesWindowBoundsAndCopiesIdentity()
    {
        var selection = Selection();
        var id = new[] { 42, 12, 7 };
        var target = new ScrollCaptureTarget(selection, new ScreenRect(-900, 200, 700, 600), 5, id);
        id[0] = 99;
        var clicked = selection with { InputPoint = new PointInt32(-500, 500) };
        var updated = target.WithWindowSelection(clicked);

        Assert.Equal(selection.Candidate.Bounds, updated.WindowSelection.Candidate.Bounds);
        Assert.Equal(target.CaptureBounds, updated.CaptureBounds);
        Assert.Equal(clicked.InputPoint, updated.WindowSelection.InputPoint);
        Assert.Equal(42, updated.RuntimeId[0]);
        Assert.Equal(5, updated.Generation);
    }

    // 같은 좌표라도 다른 창 신원으로 교체하는 것을 차단합니다.
    [Fact]
    public void ClickUpdateRejectsDifferentWindow()
    {
        var selection = Selection();
        var target = new ScrollCaptureTarget(selection, new ScreenRect(-900, 200, 700, 600), 1, [4, 5]);
        Assert.Throws<ArgumentException>(() => target.WithWindowSelection(selection with { WindowHandle = 9 }));
        Assert.Throws<ArgumentException>(() => target.WithWindowSelection(selection with { RootProcessId = 90 }));
    }

    // 오른쪽·아래쪽 배타적 경계를 포함해 본문 밖의 클릭을 거부합니다.
    [Theory]
    [InlineData(-901, 250)]
    [InlineData(-200, 250)]
    [InlineData(-800, 199)]
    [InlineData(-800, 800)]
    public void ClickUpdateRejectsOutsideBody(int x, int y)
    {
        var selection = Selection();
        var target = new ScrollCaptureTarget(selection, new ScreenRect(-900, 200, 700, 600), 1, [4, 5]);
        Assert.Throws<ArgumentException>(() => target.WithWindowSelection(selection with { InputPoint = new PointInt32(x, y) }));
    }

    // 본문보다 큰 창과 음수 화면 좌표를 가진 독립적인 계약 표본을 만듭니다.
    private static UnitRegionSelectionResult Selection() => new(
        new UnitRegionCandidate(new ScreenRect(-1000, 100, 900, 800), UnitRegionSource.Window, null),
        1, 2, 3, 3, new PointInt32(-800, 250));
}
