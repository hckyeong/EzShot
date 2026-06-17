using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class SelectionSessionTests
{
    [Fact]
    public void Drag_Updates_Current_Rectangle()
    {
        var session = new SelectionSession();

        session.Begin(50, 60);
        session.Update(150, 180);

        Assert.Equal(new ScreenRect(50, 60, 100, 120), session.CurrentRect);
    }

    [Fact]
    public void Drag_Normalizes_Reverse_Direction()
    {
        var session = new SelectionSession();

        session.Begin(150, 180);
        session.Update(50, 60);

        Assert.Equal(new ScreenRect(50, 60, 100, 120), session.CurrentRect);
    }

    [Fact]
    public void Complete_Returns_Null_When_Rectangle_Is_Too_Small()
    {
        var session = new SelectionSession();

        session.Begin(10, 10);
        session.Update(12, 12);

        Assert.Null(session.Complete(8));
    }

    [Fact]
    public void Complete_Returns_Rectangle_And_Ends_Drag()
    {
        var session = new SelectionSession();

        session.Begin(10, 20);
        session.Update(110, 220);
        var rect = session.Complete(8);
        session.Update(300, 400);

        Assert.Equal(new ScreenRect(10, 20, 100, 200), rect);
        Assert.Equal(new ScreenRect(10, 20, 100, 200), session.CurrentRect);
    }

    [Fact]
    public void Cancel_Clears_Current_Rectangle()
    {
        var session = new SelectionSession();

        session.Begin(10, 20);
        session.Update(110, 220);
        session.Cancel();

        Assert.Equal(default, session.CurrentRect);
        Assert.Null(session.Complete(8));
    }
}
