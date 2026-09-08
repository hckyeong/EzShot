using System.Drawing;
using System.Windows.Forms;
using EzShot.App.Services;
using EzShot.Core.Capture;
using Windows.Graphics;

namespace EzShot.ScrollTarget.Tests;

[Collection("자체 창 시험")]
public sealed class ScrollCaptureNativeTargetTests
{
    // 시험이 소유한 자동 스크롤 패널의 실제 클라이언트 경계와 재검증 동작을 확인합니다.
    [Fact]
    public async Task NativeAutoScrollPanelUsesClientBoundsAndRevalidatesIdentity()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => RunOwnedWindow(completion)) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    // 외부 창을 조작하지 않고 자체 폼의 메시지 루프에서 표준 스크롤바를 검증합니다.
    private static void RunOwnedWindow(TaskCompletionSource completion)
    {
        using var form = new Form
        {
            Text = "스크롤 대상 계약 시험",
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(100, 100),
            ClientSize = new Size(480, 320)
        };
        using var panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(0, 1800) };
        form.Controls.Add(panel);
        form.Shown += async (_, _) =>
        {
            try
            {
                var selection = Selection(form, panel);
                Assert.True(ScrollCaptureNativeTarget.TryRead(selection, out var measured));
                var actualClient = panel.RectangleToScreen(panel.ClientRectangle);
                Assert.Equal(new ScreenRect(actualClient.X, actualClient.Y, actualClient.Width, actualClient.Height), measured);
                Assert.True(measured.Width < selection.Candidate.Bounds.Width);

                var ownedHandle = panel.Handle;
                var nativeWorker = new ScrollCaptureResolverWorker();
                await nativeWorker.Enqueue(_ =>
                {
                    int[]? previousId = null;
                    for (var iteration = 0; iteration < 3; iteration++)
                    {
                        using var client = new ScrollCaptureUiaClient(() => { });
                        var element = client.FromWindow(ownedHandle);
                        try
                        {
                            var identity = client.GetRuntimeId(element);
                            Assert.NotEmpty(identity);
                            if (previousId is not null)
                                Assert.Equal(previousId, identity);
                            previousId = identity;
                            Assert.Equal(Environment.ProcessId, client.GetInt(element, 30002));
                            Assert.True(client.GetBounds(element).Width >= measured.Width);
                        }
                        finally
                        {
                            ScrollCaptureUiaClient.Release(element);
                        }
                    }
                    return new(null, "자체 HWND 식별자 복사 및 해제 확인");
                }, CancellationToken.None);

                var resolver = new ScrollCaptureTargetResolver();
                var resolved = await resolver.ResolveAsync(selection);
                var target = Assert.IsType<ScrollCaptureTarget>(resolved.Target);
                Assert.Equal(ScrollCaptureTargetSource.NativeScrollBar, target.Source);
                Assert.Equal(panel.Handle, target.NativeScrollWindowHandle);
                Assert.Equal(measured, target.CaptureBounds);
                Assert.Empty(target.RuntimeId);

                panel.AutoScrollPosition = new Point(0, 200);
                Assert.Equal(-200, panel.AutoScrollPosition.Y);
                Assert.True((await resolver.RevalidateAsync(target)).IsSupported);
                Assert.False(ScrollCaptureNativeTarget.TryRead(selection with { WindowProcessId = uint.MaxValue }, out _));

                form.ClientSize = new Size(560, 320);
                Assert.False((await resolver.RevalidateAsync(target)).IsSupported);
                panel.AutoScrollMinSize = Size.Empty;
                panel.AutoScroll = false;
                Assert.False(ScrollCaptureNativeTarget.TryRead(Selection(form, panel), out _));
                await VerifyUiaSelectionWindowGuard(form, panel, resolver);
                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
            finally
            {
                form.Close();
            }
        };
        Application.Run(form);
    }

    // UIA 원천 대상도 제공자 탐색 전에 실제 창의 PID·이동·종료를 독립적으로 거부하는지 확인합니다.
    private static async Task VerifyUiaSelectionWindowGuard(Form form, Panel panel, ScrollCaptureTargetResolver resolver)
    {
        var selection = Selection(form, panel);
        Assert.True(ScrollCaptureNativeTarget.HasSameWindowIdentityAndBounds(selection));
        var uiaTarget = new ScrollCaptureTarget(selection, selection.Candidate.Bounds, 1, [42, 7]);
        var wrongWindowPid = new ScrollCaptureTarget(selection with { WindowProcessId = uint.MaxValue },
            selection.Candidate.Bounds, 1, [42, 7]);
        var wrongRootPid = new ScrollCaptureTarget(selection with { RootProcessId = uint.MaxValue },
            selection.Candidate.Bounds, 1, [42, 7]);
        Assert.Equal("선택한 창의 신원 또는 경계가 변경되었습니다.",
            (await resolver.RevalidateAsync(wrongWindowPid)).FailureReason);
        Assert.Equal("선택한 창의 신원 또는 경계가 변경되었습니다.",
            (await resolver.RevalidateAsync(wrongRootPid)).FailureReason);
        var originalLocation = form.Location;
        form.Location = new Point(originalLocation.X + 40, originalLocation.Y + 30);
        Assert.Equal("선택한 창의 신원 또는 경계가 변경되었습니다.",
            (await resolver.RevalidateAsync(uiaTarget)).FailureReason);
        form.Location = originalLocation;
        Assert.True(ScrollCaptureNativeTarget.HasSameWindowIdentityAndBounds(selection));
        panel.Dispose();
        Assert.Equal("선택한 창의 신원 또는 경계가 변경되었습니다.",
            (await resolver.RevalidateAsync(uiaTarget)).FailureReason);
    }

    // 자체 패널의 전체 HWND 경계와 그 안의 실제 입력점을 선택 표본으로 만듭니다.
    private static UnitRegionSelectionResult Selection(Form form, Panel panel)
    {
        var origin = form.PointToScreen(panel.Location);
        var input = panel.PointToScreen(new Point(20, 20));
        return new(new UnitRegionCandidate(new ScreenRect(origin.X, origin.Y, panel.Width, panel.Height),
                UnitRegionSource.Window, null), panel.Handle, form.Handle,
            (uint)Environment.ProcessId, (uint)Environment.ProcessId, new PointInt32(input.X, input.Y));
    }
}
