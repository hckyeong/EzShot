using EzShot.Core.History;

namespace EzShot.Core.Tests.History;

public sealed class SessionHistoryStoreTests
{
    [Fact]
    public void Add_Stores_Item_In_Newest_First_Order()
    {
        var store = new SessionHistoryStore();
        var first = ScreenshotHistoryItem.Create("영역 캡처", new byte[] { 1 }, true, new DateTimeOffset(2026, 6, 17, 10, 0, 0, TimeSpan.Zero));
        var second = ScreenshotHistoryItem.Create("전체 화면", new byte[] { 2 }, true, new DateTimeOffset(2026, 6, 17, 10, 1, 0, TimeSpan.Zero));

        store.Add(first);
        store.Add(second);

        Assert.Equal(second.Id, store.Items[0].Id);
        Assert.Equal(first.Id, store.Items[1].Id);
    }

    [Fact]
    public void Clear_Removes_All_Items()
    {
        var store = new SessionHistoryStore();
        store.Add(ScreenshotHistoryItem.Create("영역 캡처", new byte[] { 1 }, false, DateTimeOffset.UnixEpoch));

        store.Clear();

        Assert.Empty(store.Items);
    }

    [Fact]
    public void RemoveMany_Removes_Selected_Items_And_Keeps_Remaining_Order()
    {
        var store = new SessionHistoryStore();
        var first = ScreenshotHistoryItem.Create("첫 번째", new byte[] { 1 }, true, DateTimeOffset.UnixEpoch);
        var second = ScreenshotHistoryItem.Create("두 번째", new byte[] { 2 }, true, DateTimeOffset.UnixEpoch.AddSeconds(1));
        var third = ScreenshotHistoryItem.Create("세 번째", new byte[] { 3 }, true, DateTimeOffset.UnixEpoch.AddSeconds(2));

        store.Add(first);
        store.Add(second);
        store.Add(third);

        store.RemoveMany(new[] { third, first });

        var remaining = Assert.Single(store.Items);
        Assert.Equal(second.Id, remaining.Id);
    }

    [Fact]
    public void RemoveMany_Ignores_Null_And_Unknown_Items()
    {
        var store = new SessionHistoryStore();
        var item = ScreenshotHistoryItem.Create("캡처", new byte[] { 1 }, true, DateTimeOffset.UnixEpoch);
        var unknown = ScreenshotHistoryItem.Create("다른 캡처", new byte[] { 2 }, true, DateTimeOffset.UnixEpoch);

        store.Add(item);

        store.RemoveMany(new ScreenshotHistoryItem?[] { null, unknown });

        var remaining = Assert.Single(store.Items);
        Assert.Equal(item.Id, remaining.Id);
    }

    [Fact]
    public void Create_Preserves_Values_And_Defensively_Copies_Image_Bytes()
    {
        var pngBytes = new byte[] { 1, 2 };
        var capturedAt = new DateTimeOffset(2026, 6, 17, 10, 2, 0, TimeSpan.Zero);

        var item = ScreenshotHistoryItem.Create("영역 캡처", pngBytes, true, capturedAt);
        pngBytes[0] = 9;

        Assert.NotEqual(Guid.Empty, item.Id);
        Assert.Equal("영역 캡처", item.CaptureMode);
        Assert.Equal(new byte[] { 1, 2 }, item.PngBytes);
        Assert.True(item.ClipboardCopied);
        Assert.Equal(capturedAt, item.CapturedAt);
    }

    [Fact]
    public void Create_Rejects_Empty_Capture_Mode()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => ScreenshotHistoryItem.Create(" ", new byte[] { 1 }, true, DateTimeOffset.UnixEpoch));

        Assert.Equal("captureMode", exception.ParamName);
    }

    [Fact]
    public void Create_Rejects_Empty_Image_Bytes()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => ScreenshotHistoryItem.Create("영역 캡처", Array.Empty<byte>(), true, DateTimeOffset.UnixEpoch));

        Assert.Equal("pngBytes", exception.ParamName);
    }
}
