using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using EzShot.App.Services;
using Xunit.Abstractions;

namespace EzShot.ScrollTarget.Tests;

[CollectionDefinition("자체 창 시험", DisableParallelization = true)]
public sealed class OwnedWindowCollection;

/// <summary>전용 데스크톱을 준비한 검수자가 명시적으로 실행하는 화면 점 탐지 시험입니다.</summary>
public sealed class DesktopProbeFactAttribute : FactAttribute
{
    // 다른 최상위 창과 사용자가 없는 검수 환경에서만 실제 화면 점 탐지를 실행합니다.
    public DesktopProbeFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("EZSHOT_RUN_DESKTOP_PROBES"), "1", StringComparison.Ordinal))
            Skip = "공유 데스크톱의 최상위 창에 영향을 받는 수동 검수 표본입니다. 전용 환경에서 EZSHOT_RUN_DESKTOP_PROBES=1로 실행합니다.";
    }
}

[Collection("자체 창 시험")]
public sealed class ScrollCaptureOverlayHitTests
{
    private readonly ITestOutputHelper _output;

    // 시험 소유 창 식별자만 진단 출력으로 전달합니다.
    public ScrollCaptureOverlayHitTests(ITestOutputHelper output) => _output = output;

    // 제품과 같은 확장 스타일 및 색키가 UIA 점 탐지와 Win32 탐지에 미치는 영향을 실측합니다.
    [DesktopProbeFact]
    [Trait("Category", "ManualDesktop")]
    public async Task OwnedLayeredOverlayReportsActualUiaHitTargets()
    {
        var completion = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => RunPhysicalCoordinateOverlay(completion)) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        foreach (var line in await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)))
            _output.WriteLine(line);
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    // 제품과 같은 물리 좌표 조건을 시험 STA에만 적용하고 종료 시 원래 DPI 문맥을 복원합니다.
    private static void RunPhysicalCoordinateOverlay(TaskCompletionSource<string[]> completion)
    {
        var previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            Assert.NotEqual(nint.Zero, previous);
            RunOwnedOverlay(completion);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        finally
        {
            if (previous != nint.Zero)
                SetThreadDpiAwarenessContext(previous);
        }
    }

    // 자체 폼 위에만 시험 오버레이를 배치하고 색키 및 영역 절단 표본을 비교합니다.
    private static void RunOwnedOverlay(TaskCompletionSource<string[]> completion)
    {
        using var target = new Form
        {
            Text = "접근성 점 탐지 자체 대상",
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(120, 120),
            ClientSize = new Size(480, 320),
            TopMost = true
        };
        using var overlay = new ProbeOverlay();
        target.Shown += async (_, _) =>
        {
            try
            {
                var bounds = target.RectangleToScreen(target.ClientRectangle);
                overlay.Bounds = bounds;
                overlay.Show(target);
                Assert.True(SetLayeredWindowAttributes(overlay.Handle, 0, 0, 1));
                overlay.Refresh();
                Assert.True(SetWindowPos(target.Handle, -1, 0, 0, 0, 0, 0x0053));
                Assert.True(SetWindowPos(overlay.Handle, -1, 0, 0, 0, 0, 0x0053));
                var body = new Point(bounds.X + 100, bounds.Y + 100);
                var guidance = new Point(bounds.X + 400, bounds.Y + 260);
                var worker = new ScrollCaptureResolverWorker();
                var rows = new List<string>();
                rows.Add(await Probe(worker, "전체 사각형·색키 본문", body, target.Handle, overlay.Handle));
                rows.Add(await Probe(worker, "전체 사각형·불투명 안내", guidance, target.Handle, overlay.Handle));

                var shape = new Region(new Rectangle(0, 0, bounds.Width, bounds.Height));
                shape.Exclude(new Rectangle(4, 4, bounds.Width - 8, bounds.Height - 8));
                shape.Union(new Rectangle(350, 220, 125, 95));
                overlay.Region = shape;
                overlay.Refresh();
                rows.Add(await Probe(worker, "영역 절단·본문 중앙", body, target.Handle, overlay.Handle));
                rows.Add(await Probe(worker, "영역 절단·안내 내부", guidance, target.Handle, overlay.Handle));
                Assert.All(rows, row => Assert.Contains("Win32=대상, UIA=대상", row));
                SetWindowLong(overlay.Handle, -20, GetWindowLong(overlay.Handle, -20) & ~0x00000020);
                var control = await Probe(worker, "양성 대조·TRANSPARENT 제거", guidance, target.Handle, overlay.Handle);
                Assert.Contains("UIA=오버레이", control);
                rows.Add(control);
                completion.TrySetResult(rows.ToArray());
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
            finally
            {
                overlay.Close();
                target.Close();
            }
        };
        Application.Run(target);
    }

    // 확인된 자체 HWND 위치만 UIA로 조회하고 소유 창까지 제한된 부모 탐색을 수행합니다.
    private static async Task<string> Probe(ScrollCaptureResolverWorker worker, string label, Point point,
        nint target, nint overlay)
    {
        var hit = WindowFromPhysicalPoint(new NativePoint(point.X, point.Y));
        var root = GetAncestor(hit, 2);
        if (root != target && root != overlay)
        {
            GetWindowThreadProcessId(hit, out var hitProcess);
            GetWindowRect(target, out var targetBounds);
            GetWindowRect(overlay, out var overlayBounds);
            var physical = new NativePoint(point.X, point.Y);
            var converted = LogicalToPhysicalPointForPerMonitorDPI(target, ref physical);
            var physicalHit = converted ? WindowFromPhysicalPoint(physical) : nint.Zero;
            Assert.Fail($"{label}: 자체 창 위치 불일치; 좌표={point}; hit={hit}, PID={hitProcess}; "
                + $"대상={target}, 경계={targetBounds}, DPI={GetDpiForWindow(target)}; "
                + $"오버레이={overlay}, 경계={overlayBounds}, DPI={GetDpiForWindow(overlay)}; "
                + $"스레드={Environment.CurrentManagedThreadId}, DPI문맥={GetThreadDpiAwarenessContext()}, "
                + $"동기화문맥={SynchronizationContext.Current?.GetType().Name}; "
                + $"물리변환={converted}/{physical}, 물리hit={physicalHit}");
        }
        string? row = null;
        await worker.Enqueue(_ =>
        {
            var previousDpi = SetThreadDpiAwarenessContext(-4);
            try
            {
                using var client = new ScrollCaptureUiaClient(() => { });
                var element = client.FromPoint(point.X, point.Y);
                var chain = new List<string>();
                var owner = nint.Zero;
                try
                {
                    for (var depth = 0; depth < 12 && element != nint.Zero; depth++)
                    {
                        var process = client.GetInt(element, 30002);
                        Assert.Equal(Environment.ProcessId, process);
                        var hwnd = (nint)client.GetInt(element, 30020);
                        chain.Add($"PID={process}, HWND={hwnd}");
                        if (hwnd == target || hwnd == overlay)
                        {
                            owner = hwnd;
                            break;
                        }
                        var parent = client.GetParent(element);
                        ScrollCaptureUiaClient.Release(element);
                        element = parent;
                    }
                }
                finally
                {
                    ScrollCaptureUiaClient.Release(element);
                }
                Assert.NotEqual(nint.Zero, owner);
                row = $"{label}: Win32={(root == target ? "대상" : "오버레이")}, UIA={(owner == target ? "대상" : "오버레이")}; {string.Join(" → ", chain)}";
                return new(null, "자체 점 탐지 완료");
            }
            finally
            {
                if (previousDpi != nint.Zero)
                    SetThreadDpiAwarenessContext(previousDpi);
            }
        }, CancellationToken.None);
        return row!;
    }

    /// <summary>제품과 같은 색키·클릭 통과·비활성 스타일 및 불투명 안내를 가진 자체 시험 창입니다.</summary>
    private sealed class ProbeOverlay : Form
    {
        // 색키 배경과 안내 영역을 가진 비활성 도구 창을 구성합니다.
        internal ProbeOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            TopMost = true;
        }

        // 제품의 네 가지 확장 스타일을 그대로 적용합니다.
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x00080000 | 0x00000020 | 0x08000000 | 0x00000080;
                return parameters;
            }
        }

        // 시험 오버레이가 대상 입력 포커스를 가져가지 않도록 합니다.
        protected override bool ShowWithoutActivation => true;

        // 색키로 뚫리는 본문과 색키가 아닌 안내·테두리를 함께 그립니다.
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.FillRectangle(Brushes.DarkRed, new Rectangle(350, 220, 125, 95));
            using var pen = new Pen(Color.Yellow, 4);
            e.Graphics.DrawRectangle(pen, new Rectangle(2, 2, Width - 4, Height - 4));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    // 시험 오버레이의 색키 설정을 제품과 동일하게 적용합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    // 입력 HWND가 시험이 소유한 루트 창인지 확인합니다.
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    // 양성 대조군에서 현재 확장 스타일을 확인합니다.
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    // 자체 오버레이의 클릭 통과만 해제해 시험이 오버레이를 검출할 수 있는지 확인합니다.
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

    // 실패 시 실제 hit의 PID만 확인하며 다른 창의 내용은 읽지 않습니다.
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    // 실패 어설트에 시험 소유 창의 현재 경계만 남깁니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);

    // 자체 시험 창의 배율을 확인해 논리 좌표와 물리 좌표 혼용을 구분합니다.
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    // 실패한 호출 스레드의 현재 DPI 인식 문맥을 어설트로 확인합니다.
    [DllImport("user32.dll")]
    private static extern nint GetThreadDpiAwarenessContext();

    // 전용 시험 스레드만 모니터별 물리 좌표를 사용하도록 구성합니다.
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    // 기존 최상위 창의 순서와 무관하게 시험이 소유한 두 창만 명시적으로 앞에 배치합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    // 자체 창 기준의 논리 좌표를 물리 화면 좌표로 변환해 좌표 혼용 여부를 확인합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogicalToPhysicalPointForPerMonitorDPI(nint window, ref NativePoint point);

    // 물리 좌표 해석으로 실제 hit 핸들만 비교합니다.
    [DllImport("user32.dll")]
    private static extern nint WindowFromPhysicalPoint(NativePoint point);
}
