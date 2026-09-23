using EzShot.App.Views;

namespace EzShot.Core.Tests.App;

public sealed class NumberBoxDragStateTests
{
    // 네 방향과 소수 증감 단위가 원래 값에서 정확히 계산되는지 확인합니다.
    [Theory]
    [InlineData(12, 0, 1, 37)]
    [InlineData(-12, 0, 1, 33)]
    [InlineData(0, -12, 1, 37)]
    [InlineData(0, 12, 1, 33)]
    [InlineData(18, 0, 0.1, 35.3)]
    [InlineData(0, 18, 0.01, 34.97)]
    public void MoveUsesDirectionAndConfiguredIncrement(double x, double y, double step, double expected)
    {
        var state = new NumberBoxDragState();
        Assert.True(state.Begin(35, 1, 100, step, 0, 0));
        Assert.True(state.TryMove(x, y, out var value));
        Assert.Equal(expected, value, 8);
        Assert.Equal(35, state.InitialValue);
    }

    // 클릭 손떨림은 값을 바꾸지 않고 초기 방향을 정한 이후에는 다른 축에 흔들리지 않습니다.
    [Fact]
    public void ClickJitterAndAxisChangesDoNotJump()
    {
        var state = new NumberBoxDragState();
        state.Begin(35, 1, 100, 1, 0, 0);
        Assert.False(state.TryMove(5, -5, out _));
        Assert.False(state.IsDragging);
        Assert.True(state.TryMove(12, -7, out var first));
        Assert.Equal(37, first);
        state.TryMove(12, -60, out var second);
        Assert.Equal(first, second);
        state.TryMove(-6, -60, out var reversed);
        Assert.Equal(34, reversed);
    }

    // 경계 밖 이동을 누적하지 않아 반대 방향으로 돌아오면 곧바로 조절할 수 있습니다.
    [Theory]
    [InlineData(600, 594, 100, 99)]
    [InlineData(-600, -594, 1, 2)]
    public void ClampAllowsImmediateReverse(double outside, double back, double boundary, double expected)
    {
        var state = new NumberBoxDragState();
        state.Begin(35, 1, 100, 1, 0, 0);
        state.TryMove(outside, 0, out var bounded);
        Assert.Equal(boundary, bounded);
        state.TryMove(back, 0, out var reversed);
        Assert.Equal(expected, reversed);
        Assert.Equal(35, state.InitialValue);
    }

    // 제스처 종료 후 이동은 무시하고 다음 조절은 새 시작값을 사용합니다.
    [Fact]
    public void ResetPreventsStaleMovementAndPreservesNewOrigin()
    {
        var state = new NumberBoxDragState();
        state.Begin(35, 1, 100, 1, 100, 100);
        state.TryMove(106, 100, out _);
        state.Reset();
        Assert.False(state.IsDragging);
        Assert.False(state.TryMove(118, 100, out _));
        state.Begin(70, 1, 100, 1, 100, 100);
        state.TryMove(100, 94, out var next);
        Assert.Equal(71, next);
        Assert.Equal(70, state.InitialValue);
    }

    // 비어 있는 값이나 무효 증감 단위·범위는 드래그로 임의 값을 만들지 않습니다.
    [Theory]
    [InlineData(double.NaN, 0, 100, 1)]
    [InlineData(double.PositiveInfinity, 0, 100, 1)]
    [InlineData(35, 0, 100, 0)]
    [InlineData(35, 0, 100, -1)]
    [InlineData(35, 100, 0, 1)]
    [InlineData(101, 0, 100, 1)]
    public void InvalidInputsCannotStart(double value, double minimum, double maximum, double step)
    {
        var state = new NumberBoxDragState();
        Assert.False(state.Begin(value, minimum, maximum, step, 0, 0));
        Assert.False(state.TryMove(12, 0, out _));
    }
}
