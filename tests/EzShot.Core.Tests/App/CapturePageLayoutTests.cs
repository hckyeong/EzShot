using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CapturePageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CapturePage_Uses_Control_Column_Without_Embedded_History_Frame()
    {
        var xaml = XDocument.Load(FindCapturePageXamlPath());
        var layoutGrid = FindLayoutGrid(xaml);

        var columns = layoutGrid
            .Element(Presentation + "Grid.ColumnDefinitions")
            ?.Elements(Presentation + "ColumnDefinition")
            .ToArray();

        Assert.NotNull(columns);
        Assert.Single(columns);

        var controlColumn = FindElementByName(layoutGrid, "CaptureControlsPanel");

        Assert.Equal("0", (string?)controlColumn.Attribute("Grid.Column") ?? "0");

        Assert.NotNull(FindElementByName(controlColumn, "AreaCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "UnitRegionCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FixedRectangleCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "ScrollCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FullScreenCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureMonitorComboBox"));
        Assert.NotNull(FindElementByName(controlColumn, "MonitorCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "OpenCaptureHistoryButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureStatusText"));
        Assert.DoesNotContain(
            layoutGrid.Descendants(Presentation + "Frame"),
            element => (string?)element.Attribute(Xaml + "Name") == "HistoryFrame");

        var monitorCaptureRow = FindElementByName(controlColumn, "MonitorCaptureRow");
        var columnWidths = monitorCaptureRow
            .Element(Presentation + "Grid.ColumnDefinitions")!
            .Elements(Presentation + "ColumnDefinition")
            .Select(element => (string?)element.Attribute("Width"))
            .ToArray();

        Assert.Equal(new[] { "Auto", "Auto" }, columnWidths);

        var monitorCaptureButton = FindElementByName(controlColumn, "MonitorCaptureButton");
        Assert.Equal("선택 모니터 캡처", (string?)monitorCaptureButton.Attribute("Content"));
        Assert.Equal("0", (string?)monitorCaptureButton.Attribute("Grid.Column"));
        Assert.Equal("180", (string?)monitorCaptureButton.Attribute("Width"));
        Assert.Equal("32", (string?)monitorCaptureButton.Attribute("Height"));

        var unitRegionCaptureButton = FindElementByName(controlColumn, "UnitRegionCaptureButton");
        Assert.Equal("단위영역 캡처", (string?)unitRegionCaptureButton.Attribute("Content"));
        Assert.Equal("180", (string?)unitRegionCaptureButton.Attribute("Width"));
        Assert.Equal("32", (string?)unitRegionCaptureButton.Attribute("Height"));

        var scrollCaptureButton = FindElementByName(controlColumn, "ScrollCaptureButton");
        Assert.Equal("스크롤 캡처", (string?)scrollCaptureButton.Attribute("Content"));
        Assert.Equal("180", (string?)scrollCaptureButton.Attribute("Width"));
        Assert.Equal("32", (string?)scrollCaptureButton.Attribute("Height"));

        var monitorComboBox = FindElementByName(controlColumn, "CaptureMonitorComboBox");
        Assert.Equal("Name", (string?)monitorComboBox.Attribute("DisplayMemberPath"));
        Assert.Equal("1", (string?)monitorComboBox.Attribute("Grid.Column"));
        Assert.Equal("180", (string?)monitorComboBox.Attribute("Width"));
        Assert.Equal("32", (string?)monitorComboBox.Attribute("Height"));
        Assert.Null(monitorComboBox.Attribute("Header"));
        Assert.Empty(monitorCaptureRow
            .Elements(Presentation + "TextBlock")
            .Where(element => (string?)element.Attribute("Text") == "모니터 선택"));

        var openHistoryButton = FindElementByName(controlColumn, "OpenCaptureHistoryButton");
        Assert.Equal("180", (string?)openHistoryButton.Attribute("Width"));
        Assert.Equal("32", (string?)openHistoryButton.Attribute("Height"));
        Assert.Equal("기록 보기", (string?)openHistoryButton.Attribute("Content"));
    }

    [Fact]
    // 상세 진단 내부 스크롤과 구분하여 기존 캡처 화면의 최소 너비 정책을 확인합니다.
    public void CapturePage_Uses_Minimum_Width_With_Horizontal_Scroll_For_Narrow_Screens()
    {
        var xaml = XDocument.Load(FindCapturePageXamlPath());
        var scrollViewer = xaml.Root!.Element(Presentation + "ScrollViewer")!;
        var layoutGrid = FindLayoutGrid(xaml);

        Assert.Equal("Auto", (string?)scrollViewer.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Auto", (string?)scrollViewer.Attribute("VerticalScrollBarVisibility"));
        Assert.True(ReadDoubleAttribute(layoutGrid, "MinWidth") >= 280);
        Assert.True(ReadDoubleAttribute(layoutGrid, "MaxWidth") <= 720);
    }

    [Fact]
    public void DisplayMonitorService_Throws_Diagnostic_Exception_When_Win32_Monitor_Enumeration_Fails()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "DisplayMonitorService.cs"));

        Assert.DoesNotContain("catch (Exception)", code);
        Assert.DoesNotContain(": Array.Empty<DisplayMonitor>()", code);
        Assert.Contains("Marshal.GetLastWin32Error()", code);
        Assert.Contains("EnumDisplayMonitors", code);
        Assert.Contains("GetMonitorInfo", code);
        Assert.Contains("InvalidOperationException", code);
        Assert.Contains("Win32 오류", code);
    }

    [Fact]
    public void CapturePage_Disables_Monitor_Capture_When_Monitor_Load_Fails()
    {
        var code = File.ReadAllText(FindCapturePageCodePath());

        Assert.Contains("catch (InvalidOperationException ex)", code);
        Assert.Contains("MonitorCaptureButton.IsEnabled = false;", code);
        Assert.Contains("CaptureMonitorComboBox.IsEnabled = false;", code);
        Assert.Contains("모니터 목록을 불러올 수 없습니다.", code);
    }

    [Fact]
    // 안내창과 촬영 전후 숨김 연결 없이 정상·부분 PNG를 같은 기록 경로에 한 번 전달합니다.
    public void CapturePage_Connects_Scroll_Capture_To_Existing_History_Flow()
    {
        var code = File.ReadAllText(FindCapturePageCodePath());
        var method = ExtractMethod(code, "private async Task ExecuteScrollCaptureAsync(bool restoreMainWindowAfterCapture)");

        Assert.Contains("public Task ExecuteScrollCaptureAsync()", code);
        Assert.Contains("await UnitRegionSelectionService.SelectWithTargetAsync(diagnostics)", method);
        Assert.DoesNotContain("ScrollCaptureTargetResolver", method);
        Assert.DoesNotContain("SelectScrollTargetAsync", method);
        Assert.DoesNotContain("SelectCaptureRegionAsync", method);
        Assert.DoesNotContain("SelectedRect", method);
        Assert.DoesNotContain("LastCaptureRect", method);
        Assert.Contains("AppServices.BrowserScrollCapture.CaptureAsync(selection, options)", method);
        Assert.DoesNotContain("ScrollCaptureProgressWindow", method);
        Assert.DoesNotContain("BeforeFrameCapture =", method);
        Assert.DoesNotContain("AfterFrameCapture =", method);
        Assert.DoesNotContain("SC-PROGRESS", method);
        Assert.Contains("Diagnostics = diagnostics", method);
        Assert.Contains("await AddHistoryAsync(captureName, result.PngBytes);", method);
        Assert.Contains("result.IsPartial", method);
        Assert.Contains("스크롤 부분 캡처", method);
        Assert.DoesNotContain("if (diagnostics.GetSnapshot().IsFailure)", method);
        Assert.Contains("catch (OperationCanceledException)", method);
        Assert.Contains("if (selection is null)", method);
        Assert.Contains("ScrollCaptureButton.IsEnabled = isEnabled;", code);
        Assert.Equal(1, method.Split("await AddHistoryAsync(captureName, result.PngBytes);").Length - 1);
    }

    // 상세 진단 UI는 화면에서 제외하고 선택·복사 가능한 원본 XAML을 복원용 주석에 보관합니다.
    [Fact]
    public void CapturePage_Hides_Scroll_Diagnostics_And_Preserves_Restorable_Markup()
    {
        var document = XDocument.Load(FindCapturePageXamlPath());
        var diagnosticNames = new[]
        {
            "ScrollDiagnosticToggleSwitch", "ScrollDiagnosticInfoBar",
            "ScrollDiagnosticDetailsText", "CopyScrollDiagnosticButton"
        };
        Assert.DoesNotContain(document.Descendants(),
            element => diagnosticNames.Contains((string?)element.Attribute(Xaml + "Name")));
        var preserved = Assert.Single(document.DescendantNodes().OfType<XComment>(),
            comment => comment.Value.Contains("스크롤 상세 진단 UI 복원", StringComparison.Ordinal));
        var markupStart = preserved.Value.IndexOf("<ToggleSwitch", StringComparison.Ordinal);
        Assert.True(markupStart >= 0);
        var markup = XElement.Parse(
            $"<StackPanel xmlns=\"{Presentation}\" xmlns:x=\"{Xaml}\">{preserved.Value[markupStart..]}</StackPanel>");
        var toggle = FindElementByName(markup, "ScrollDiagnosticToggleSwitch");
        var notice = FindElementByName(markup, "ScrollDiagnosticInfoBar");
        var details = FindElementByName(markup, "ScrollDiagnosticDetailsText");
        var copy = FindElementByName(markup, "CopyScrollDiagnosticButton");
        Assert.Equal("False", (string?)toggle.Attribute("IsOn"));
        Assert.Equal("InfoBar", notice.Name.LocalName);
        Assert.Equal("False", (string?)notice.Attribute("IsClosable"));
        Assert.Equal("True", (string?)details.Attribute("IsTextSelectionEnabled"));
        Assert.Equal("Wrap", (string?)details.Attribute("TextWrapping"));
        Assert.Equal("진단 내용 복사", (string?)copy.Attribute("Content"));
        Assert.Equal("CopyScrollDiagnosticButton_Click", (string?)copy.Attribute("Click"));
    }

    // 진단 UI 복원 코드를 보관하면서 결과창 표시와 창 정리 오류 수집 경로를 유지합니다.
    [Fact]
    public void CapturePage_Preserves_Diagnostic_Restoration_And_Waits_For_Result_Window()
    {
        var code = File.ReadAllText(FindCapturePageCodePath());
        var copy = ExtractMethod(code, "private void CopyScrollDiagnosticButton_Click");
        var finish = ExtractMethod(code, "private async Task FinishScrollCaptureWindowsAsync");
        var restore = ExtractMethod(code, "private static void TryRestoreScrollCaptureWindow");
        Assert.Contains("// private static ScrollCaptureDiagnosticSnapshot? _lastScrollDiagnostics;", code);
        Assert.Contains("private static ScrollCaptureDiagnosticSession? _activeScrollDiagnostics;", code);
        Assert.Contains("ScrollCaptureDiagnosticFormatter.FormatDetails(snapshot)", copy);
        Assert.DoesNotContain("_lastScrollDiagnostics =", copy);
        Assert.Contains("await CaptureHistoryDialog.OpenAndConfirmImageAsync(_scrollResultItem)", finish);
        Assert.Contains("diagnostics.Fail(\"SC-RESULT\"", finish);
        Assert.Contains("diagnostics.AddCleanupFailure(exception);", restore);
    }

    [Fact]
    // 일반 직접 지정과 단위영역 캡처가 기존 선택 API를 계속 사용하는지 확인합니다.
    public void CapturePage_Preserves_Existing_Selection_For_Other_Capture_Modes()
    {
        var code = File.ReadAllText(FindCapturePageCodePath());
        var direct = ExtractMethod(code, "private Task ExecuteDirectCaptureAsync(bool restoreMainWindowAfterCapture)");
        var unit = ExtractMethod(code, "private Task ExecuteUnitRegionCaptureAsync(bool restoreMainWindowAfterCapture)");

        Assert.Contains("await SelectCaptureRegionAsync();", direct);
        Assert.Contains("await UnitRegionSelectionService.SelectAsync();", unit);
        Assert.DoesNotContain("SelectWithTargetAsync", direct);
        Assert.DoesNotContain("SelectWithTargetAsync", unit);
    }

    // 다른 캡처 메서드의 코드가 검증에 섞이지 않도록 지정한 본문만 추출합니다.
    private static string ExtractMethod(string code, string signature)
    {
        var start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var openingBrace = code.IndexOf('{', start);
        Assert.True(openingBrace >= 0);
        var depth = 0;
        for (var index = openingBrace; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                depth++;
            }
            else if (code[index] == '}' && --depth == 0)
            {
                return code[start..(index + 1)];
            }
        }

        throw new InvalidOperationException($"{signature} 메서드 본문을 찾지 못했습니다.");
    }

    private static XElement FindLayoutGrid(XDocument xaml)
    {
        return xaml
            .Descendants(Presentation + "Grid")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "CaptureLayoutGrid");
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static double ReadDoubleAttribute(XElement element, string attributeName)
    {
        var value = (string?)element.Attribute(attributeName);
        Assert.False(string.IsNullOrWhiteSpace(value));

        return double.Parse(value);
    }

    private static string FindCapturePageXamlPath()
    {
        return FindAppFilePath("Views", "CapturePage.xaml");
    }

    private static string FindCapturePageCodePath()
    {
        return FindAppFilePath("Views", "CapturePage.xaml.cs");
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var parts = new[]
            {
                directory.FullName,
                "src",
                "EzShot.App"
            }.Concat(relativePathParts).ToArray();
            var path = Path.Combine(parts);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} was not found.");
    }
}
