using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CaptureHistoryDialogLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CaptureHistoryDialog_Delegates_To_Integrated_ImageEditorWindow()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CaptureHistoryDialog.xaml.cs"));

        Assert.Contains("ImageEditorWindow.OpenOrActivateLatestAsync()", code);
        Assert.Contains("ImageEditorWindow.CurrentWindowHandle", code);
        Assert.Contains("ImageEditorWindow.SuspendCurrentTopmostForModalDialog()", code);
        Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording()", code);
        Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording()", code);
        Assert.DoesNotContain("HistoryFrame.Navigate(typeof(HistoryPage));", code);
    }

    [Fact]
    public void CapturePage_Opens_Independent_HistoryWindow_Through_Public_Method_Without_Stub_Message()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var normalizedCode = NormalizeWhitespace(code);

        Assert.Contains("public async Task OpenHistoryDialogAsync()", code);
        Assert.Contains("await OpenHistoryDialogAsync();", code);
        Assert.Contains("await CaptureHistoryDialog.OpenOrActivateAsync();", code);
        Assert.DoesNotContain("ResolveDialogXamlRoot", code);
        Assert.DoesNotContain("AppServices.MainWindow?.Content?.XamlRoot", code);
        Assert.DoesNotContain("XamlRoot", code);
        Assert.DoesNotContain("ShowAsync", code);
        Assert.DoesNotContain("다음 작업", code);
        Assert.True(
            normalizedCode.IndexOf("OpenCaptureHistoryButton_Click", StringComparison.Ordinal)
            < normalizedCode.IndexOf("await OpenHistoryDialogAsync();", StringComparison.Ordinal));
    }

    // PNG 기록 반환 여부와 관계없이 기존 창 복원 순서를 유지하는지 확인합니다.
    [Fact]
    public void CapturePage_Restores_Main_Window_After_Capture_By_Trigger_Policy()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var visibilityStateCode = File.ReadAllText(FindAppFilePath("Services", "MainWindowVisibilityState.cs"));
        var addHistoryStart = code.IndexOf("private async Task<ScreenshotHistoryItem> AddHistoryAsync", StringComparison.Ordinal);
        var nextMethodStart = code.IndexOf("    private void SetButtonsEnabled", addHistoryStart, StringComparison.Ordinal);

        Assert.True(addHistoryStart >= 0);
        Assert.True(nextMethodStart > addHistoryStart);

        var addHistoryMethod = code[addHistoryStart..nextMethodStart];
        var addItemIndex = addHistoryMethod.IndexOf("AppServices.History.Add(item);", StringComparison.Ordinal);
        var markOpenIndex = addHistoryMethod.IndexOf("_openHistoryAfterCapture = true;", StringComparison.Ordinal);

        Assert.True(addItemIndex >= 0);
        Assert.True(markOpenIndex >= 0);
        Assert.True(addItemIndex < markOpenIndex);

        var runCaptureStart = code.IndexOf("private async Task RunCaptureAsync", StringComparison.Ordinal);
        var captureAndStoreStart = code.IndexOf("    private Task CaptureAndStoreAsync", runCaptureStart, StringComparison.Ordinal);

        Assert.True(runCaptureStart >= 0);
        Assert.True(captureAndStoreStart > runCaptureStart);

        var runCaptureMethod = code[runCaptureStart..captureAndStoreStart];
        var shouldOpenIndex = runCaptureMethod.IndexOf("shouldOpenHistory = true;", StringComparison.Ordinal);
        var clearBusyIndex = runCaptureMethod.IndexOf("_isCaptureBusy = false;", StringComparison.Ordinal);
        var restoreMainWindowIndex = runCaptureMethod.IndexOf("mainWindowState?.RestoreIfNeeded();", StringComparison.Ordinal);
        var openHistoryIndex = runCaptureMethod.IndexOf("_ = OpenHistoryDialogAsync();", StringComparison.Ordinal);

        Assert.True(shouldOpenIndex >= 0);
        Assert.True(clearBusyIndex >= 0);
        Assert.True(restoreMainWindowIndex >= 0);
        Assert.True(openHistoryIndex >= 0);
        Assert.True(shouldOpenIndex < clearBusyIndex);
        Assert.True(clearBusyIndex < restoreMainWindowIndex);
        Assert.True(restoreMainWindowIndex < openHistoryIndex);
        Assert.DoesNotContain("await OpenHistoryDialogAsync();", runCaptureMethod);
        Assert.Contains("restoreMainWindowAfterCapture", runCaptureMethod);
        Assert.Contains("mainWindowState = MainWindowVisibilityState.Capture(AppServices.MainWindow, restoreWhenHidden: restoreMainWindowAfterCapture);", NormalizeWhitespace(runCaptureMethod));
        Assert.Contains("mainWindowState?.RestoreIfNeeded();", runCaptureMethod);
        Assert.Contains("CaptureHistoryDialog.HideForCaptureOrRecording();", runCaptureMethod);
        Assert.Contains("CaptureHistoryDialog.RestoreAfterCaptureOrRecording();", runCaptureMethod);

        Assert.Contains("IsWindowVisible", visibilityStateCode);
        Assert.Contains("AppWindow.Position", visibilityStateCode);
        Assert.Contains("restoreWhenHidden", visibilityStateCode);
        Assert.Contains("_shouldRestore", visibilityStateCode);
        Assert.Contains("restoreWhenHidden || IsWindowVisible(hwnd)", visibilityStateCode);
        Assert.Contains("_position", visibilityStateCode);
        Assert.Contains("AppWindow.Move(_position);", visibilityStateCode);
        Assert.Contains("AppWindow.Show(true);", visibilityStateCode);
        Assert.Contains("_window.Activate();", visibilityStateCode);
        Assert.Contains("if (!_shouldRestore)", visibilityStateCode);
    }

    // 진단 옵션을 추가해도 버튼과 단축키의 기존 창 복원 정책을 유지하는지 확인합니다.
    [Fact]
    public void CapturePage_Button_Commands_Force_Main_Window_Restore_While_Hotkey_Commands_Do_Not()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));

        Assert.Contains("await ExecuteDirectCaptureAsync(restoreMainWindowAfterCapture: true);", code);
        Assert.Contains("await ExecuteUnitRegionCaptureAsync(restoreMainWindowAfterCapture: true);", code);
        Assert.Contains("await ExecuteRegionCaptureAsync(restoreMainWindowAfterCapture: true);", code);
        Assert.Contains("await ExecuteFullScreenCaptureAsync(restoreMainWindowAfterCapture: true);", code);
        Assert.Contains("await ExecuteMonitorCaptureAsync(restoreMainWindowAfterCapture: true);", code);

        Assert.Contains("public Task ExecuteDirectCaptureAsync()", code);
        Assert.Contains("return ExecuteDirectCaptureAsync(restoreMainWindowAfterCapture: false);", code);
        Assert.Contains("private Task ExecuteDirectCaptureAsync(bool restoreMainWindowAfterCapture)", code);
        Assert.Contains("private async Task RunCaptureAsync(Func<Task> captureAction, bool hideMainWindowBeforeAction = false, bool restoreMainWindowAfterCapture = false, ScrollCaptureDiagnosticSession? scrollDiagnostics = null)", NormalizeWhitespace(code));
    }

    // 결과 표시 완료는 선택한 PNG의 로딩을 기다리며 편집 전환 취소나 닫힌 창을 성공으로 처리하지 않습니다.
    [Fact]
    public void ScrollResultConfirmation_WaitsForRequestedImageLoad_AndPreservesRestoreOnCancellation()
    {
        var dialogCode = File.ReadAllText(FindAppFilePath("Views", "CaptureHistoryDialog.xaml.cs"));
        var editorCode = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var pageCode = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var confirm = ExtractMethod(editorCode, "public static async Task<bool> OpenAndConfirmImageAsync");
        var finish = ExtractMethod(pageCode, "private async Task FinishScrollCaptureWindowsAsync");

        Assert.Contains("ImageEditorWindow.OpenAndConfirmImageAsync(item)", dialogCode);
        Assert.Contains("await window._sourceImageLoadTask;", confirm);
        Assert.Contains("window._sourceItem?.Id != sourceItem.Id", confirm);
        Assert.Contains("ReferenceEquals(_current, window)", confirm);
        Assert.Contains("loadVersion == window._imageLoadVersion", confirm);
        Assert.Contains("_sourceImageLoadTask = LoadSourceImageAsync(item, loadVersion);", editorCode);
        Assert.Contains("diagnostics.Cancel();", finish);
        Assert.DoesNotContain("return;", finish);
        Assert.Contains("TryRestoreScrollCaptureWindow(RestoreImageEditorAfterCapture, diagnostics);", finish);
    }

    [Fact]
    public void CapturePage_Crops_Direct_And_Region_Captures_From_Selection_Snapshot()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var directMethod = ExtractMethod(code, "private Task ExecuteDirectCaptureAsync(bool restoreMainWindowAfterCapture)");
        var regionMethod = ExtractMethod(code, "private Task ExecuteRegionCaptureAsync(bool restoreMainWindowAfterCapture)");

        Assert.Contains("var selection = await SelectCaptureRegionAsync();", directMethod);
        Assert.Contains("selection.SelectedRect", directMethod);
        Assert.Contains("CaptureAndStoreSnapshotSelectionAsync", directMethod);
        Assert.DoesNotContain("CaptureAndStoreAsync", directMethod);
        Assert.DoesNotContain("Task.Delay(120)", directMethod);

        Assert.Contains("var selection = await SelectCaptureRegionAsync(AppServices.LastCaptureRect);", regionMethod);
        Assert.Contains("selection.SelectedRect", regionMethod);
        Assert.Contains("CaptureAndStoreSnapshotSelectionAsync", regionMethod);
        Assert.DoesNotContain("CaptureAndStoreAsync", regionMethod);
        Assert.DoesNotContain("Task.Delay(120)", regionMethod);

        Assert.Contains("private static async Task<CaptureSelectionResult?> SelectCaptureRegionAsync", code);
        Assert.Contains("AppServices.ScreenshotCapture.CropRegionFromSnapshotPng", code);
    }

    [Fact]
    public void HistoryPage_Hides_Save_Accelerator_Hint_And_Selects_Latest_Item()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

        Assert.Contains("KeyDown=\"HistoryPage_KeyDown\"", xaml);
        Assert.DoesNotContain("KeyboardAccelerator", code);
        Assert.DoesNotContain("KeyboardAccelerators.Add", code);
        Assert.Contains("GetAsyncKeyState", code);
        Assert.Contains("VirtualKey.S", code);
        Assert.Contains("HistoryListView.SelectedIndex = 0;", code);
    }

    [Fact]
    public void HistoryPage_Copies_Selected_Item_To_Clipboard_With_Ctrl_C()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

        Assert.Contains("VirtualKey.C", code);
        Assert.Contains("CopySelectedItemAsync", code);
        Assert.Contains("AppServices.Clipboard.CopyPngAsync(item.PngBytes)", code);
        Assert.Contains("클립보드", code);
    }

    [Fact]
    public void HistoryPage_Uses_Extended_Selection_And_Delete_Key_Removes_Selected_Items()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));
        var keyDownMethod = ExtractMethod(code, "private async void HistoryPage_KeyDown");

        Assert.Contains("SelectionMode=\"Extended\"", xaml);
        Assert.DoesNotContain("SelectionMode=\"Multiple\"", xaml);
        Assert.DoesNotContain("CheckBox", xaml);
        Assert.Contains("VirtualKey.Delete", keyDownMethod);
        Assert.Contains("DeleteSelectedItems();", keyDownMethod);
        Assert.Contains("private void DeleteSelectedItems()", code);
        Assert.Contains("HistoryListView.SelectedItems", code);
        Assert.Contains("AppServices.History.RemoveMany(selectedItems);", code);
    }

    [Fact]
    public void HistoryPage_Opens_Save_Folder_After_Successful_Save()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));
        var saveMethod = ExtractMethod(code, "private async Task SaveSelectedItemAsync");

        Assert.Contains("await FileIO.WriteBytesAsync(file, item.PngBytes);", saveMethod);
        Assert.Contains("OpenSavedFolder(file.Path);", saveMethod);
        Assert.Contains("private void OpenSavedFolder(string outputPath)", code);
        Assert.Contains("ProcessStartInfo", code);
        Assert.Contains("UseShellExecute = true", code);
    }

    [Fact]
    public void HistoryPage_Suspends_History_Topmost_While_Save_Picker_Is_Open()
    {
        var historyPageCode = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));
        var dialogCode = File.ReadAllText(FindAppFilePath("Views", "CaptureHistoryDialog.xaml.cs"));
        var editorCode = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var saveMethod = ExtractMethod(historyPageCode, "private async Task SaveSelectedItemAsync");

        Assert.Contains("CaptureHistoryDialog.CurrentWindowHandle", saveMethod);
        Assert.Contains("InitializeWithWindow.Initialize(picker, ownerWindowHandle);", saveMethod);
        Assert.Contains("using (CaptureHistoryDialog.SuspendTopmostForModalDialog())", saveMethod);
        Assert.Contains("await picker.PickSaveFileAsync();", saveMethod);
        Assert.DoesNotContain("WindowNative.GetWindowHandle(window)", saveMethod);

        Assert.Contains("SuspendTopmostForModalDialog", dialogCode);
        Assert.Contains("ImageEditorWindow.SuspendCurrentTopmostForModalDialog()", dialogCode);
        Assert.Contains("HwndNotopmost", editorCode);
        Assert.Contains("ClearWindowTopmost", editorCode);
        Assert.Contains("RestoreTopmostAfterModalDialog", editorCode);
    }

    [Fact]
    public void HistoryPage_Preview_Supports_Mouse_Wheel_Zoom_And_Drag_Pan()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

        Assert.Contains("x:Name=\"PreviewSurface\"", xaml);
        Assert.Contains("PointerWheelChanged=\"PreviewSurface_PointerWheelChanged\"", xaml);
        Assert.Contains("PointerPressed=\"PreviewSurface_PointerPressed\"", xaml);
        Assert.Contains("PointerMoved=\"PreviewSurface_PointerMoved\"", xaml);
        Assert.Contains("PointerReleased=\"PreviewSurface_PointerReleased\"", xaml);
        Assert.Contains("PointerCaptureLost=\"PreviewSurface_PointerCaptureLost\"", xaml);
        Assert.Contains("SizeChanged=\"PreviewSurface_SizeChanged\"", xaml);
        Assert.Contains("x:Name=\"PreviewTransform\"", xaml);
        Assert.Contains("CompositeTransform", xaml);
        Assert.Contains("PreviewSurface.Clip = new RectangleGeometry", code);
        Assert.Contains("new Rect(0, 0, e.NewSize.Width, e.NewSize.Height)", code);
        Assert.Contains("PreviewTransform.ScaleX", code);
        Assert.Contains("PreviewTransform.TranslateX", code);
        Assert.Contains("PreviewSurface.CapturePointer", code);
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static string NormalizeWhitespace(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(startIndex >= 0);

        var openingBraceIndex = code.IndexOf('{', startIndex);
        Assert.True(openingBraceIndex >= 0);

        var depth = 0;
        for (var index = openingBraceIndex; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                depth++;
            }
            else if (code[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[startIndex..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{signature} method body was not found.");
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
