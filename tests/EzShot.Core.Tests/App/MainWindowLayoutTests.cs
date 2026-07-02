using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class MainWindowLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void MainWindow_Starts_Compact_With_Collapsed_Navigation_Pane()
    {
        var xaml = XDocument.Load(FindAppFilePath("MainWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));

        var navigationView = xaml
            .Descendants(Presentation + "NavigationView")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "RootNavigation");

        Assert.Equal("False", (string?)navigationView.Attribute("IsPaneOpen"));
        Assert.Contains("WindowSizingPolicy.GetMainWindowSize(AppWindow)", code);
        Assert.Contains("AppWindow.Resize", code);
        Assert.DoesNotContain("new SizeInt32(540, 435)", code);
        Assert.DoesNotContain("InitialWindowSize", code);
    }

    [Fact]
    public void App_Starts_With_Main_Window_Hidden_Until_Tray_Open()
    {
        var appCode = File.ReadAllText(FindAppFilePath("App.xaml.cs"));
        var trayCode = File.ReadAllText(FindAppFilePath("Services", "TrayService.cs"));

        Assert.Contains("_window = new MainWindow();", appCode);
        Assert.Contains("_window?.AppWindow.Hide();", appCode);
        Assert.DoesNotContain("_window.Activate();", appCode);
        Assert.DoesNotContain("AppWindow.Show", appCode);
        Assert.Contains("public void ShowWindow()", trayCode);
        Assert.Contains("_window.AppWindow.Show(true);", trayCode);
        Assert.Contains("_window.Activate();", trayCode);
        Assert.Contains("menu.Items.Add(\"열기\", null, (_, _) => ShowWindow());", trayCode);
        Assert.Contains("NotifyIcon_DoubleClick", trayCode);
    }

    [Fact]
    public void MainWindow_Uses_Icon_Only_Navigation()
    {
        var xaml = XDocument.Load(FindAppFilePath("MainWindow.xaml"));
        var navigationView = xaml
            .Descendants(Presentation + "NavigationView")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "RootNavigation");

        Assert.Equal("False", (string?)navigationView.Attribute("IsPaneToggleButtonVisible"));
        Assert.Equal("56", (string?)navigationView.Attribute("CompactPaneLength"));
        Assert.Equal("56", (string?)navigationView.Attribute("OpenPaneLength"));
        Assert.Null((string?)navigationView.Attribute("PaneTitle"));

        foreach (var item in xaml.Descendants(Presentation + "NavigationViewItem"))
        {
            Assert.Null((string?)item.Attribute("Content"));
            Assert.NotNull((string?)item.Attribute("Icon"));
        }
    }

    [Fact]
    public void MainWindow_Synchronizes_Left_Navigation_Selection_For_Programmatic_Page_Navigation()
    {
        var xaml = XDocument.Load(FindAppFilePath("MainWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));
        var navigateMethod = ExtractMethod(code, "private void NavigateToPage");

        Assert.NotNull(FindElementByName(xaml.Root!, "CaptureNavigationItem"));
        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingNavigationItem"));
        Assert.NotNull(FindElementByName(xaml.Root!, "SettingsNavigationItem"));
        Assert.Contains("GetNavigationItemForPage(pageType)", navigateMethod);
        Assert.Contains("RootNavigation.SelectedItem = navigationItem;", navigateMethod);
        AssertAppearsBefore(navigateMethod, "GetNavigationItemForPage(pageType)", "ContentFrame.Navigate(pageType)");
        Assert.Contains("pageType == typeof(RecordingPage)", code);
        Assert.Contains("return RecordingNavigationItem;", code);
        Assert.Contains("pageType == typeof(SettingsPage)", code);
        Assert.Contains("return SettingsNavigationItem;", code);
    }

    [Fact]
    public void MainWindow_Uses_Absolute_AppIcon_Path_For_Taskbar_Icon()
    {
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));

        Assert.Contains("GetAppIconPath()", code);
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"Assets\", \"AppIcon.ico\")", code);
        Assert.Contains("AppWindow.SetIcon(GetAppIconPath());", code);
        Assert.DoesNotContain("AppWindow.SetIcon(\"Assets/AppIcon.ico\")", code);
    }

    [Fact]
    public void App_Uses_Single_Instance_Service_Before_Creating_MainWindow()
    {
        var appCode = File.ReadAllText(FindAppFilePath("App.xaml.cs"));

        Assert.Contains("private SingleInstanceService? _singleInstanceService;", appCode);
        Assert.Contains("SingleInstanceService.TryStartPrimaryInstance()", appCode);
        Assert.Contains("await SingleInstanceService.RequestExistingInstanceActivationAsync();", appCode);
        Assert.Contains("Exit();", appCode);
        Assert.Contains("_singleInstanceService.StartActivationServer", appCode);
        Assert.Contains("DispatcherQueue.GetForCurrentThread()", appCode);
        Assert.Contains("private bool _showMainWindowWhenReady;", appCode);
        Assert.Contains("ShowMainWindowFromExternalActivation", appCode);
        Assert.Contains("ShowOrHideInitialMainWindow();", appCode);
        Assert.Contains("_window.Closed += AppWindow_Closed;", appCode);
        Assert.Contains("_singleInstanceService?.Dispose();", appCode);
        AssertAppearsBefore(appCode, "SingleInstanceService.TryStartPrimaryInstance()", "_window = new MainWindow();");
        AssertAppearsBefore(appCode, "_singleInstanceService.StartActivationServer", "await AppServices.LoadSettingsAsync();");
        AssertAppearsBefore(appCode, "await SingleInstanceService.RequestExistingInstanceActivationAsync();", "Exit();");
    }

    [Fact]
    public void App_Forces_Dark_Theme_Regardless_Of_Windows_Theme()
    {
        var appXaml = XDocument.Load(FindAppFilePath("App.xaml"));

        Assert.Equal("Dark", (string?)appXaml.Root!.Attribute("RequestedTheme"));
    }

    [Fact]
    public void SingleInstanceService_Uses_Mutex_And_NamedPipe_For_Activation()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "SingleInstanceService.cs"));

        Assert.Contains("Local\\EzShot.SingleInstance", code);
        Assert.Contains("EzShot.SingleInstance.Activation", code);
        Assert.Contains("new Mutex(false, MutexName)", code);
        Assert.Contains("NamedPipeServerStream", code);
        Assert.Contains("NamedPipeClientStream", code);
        Assert.Contains("SHOW", code);
        Assert.Contains("ServerReadTimeout", code);
        Assert.Contains("CreateLinkedTokenSource", code);
        Assert.Contains("CancelAfter", code);
        Assert.Contains("DispatcherQueue", code);
        Assert.Contains("TryEnqueue", code);
    }

    [Fact]
    public void MainWindow_Exposes_External_Activation_Show_Method()
    {
        var mainWindowCode = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));
        var trayCode = File.ReadAllText(FindAppFilePath("Services", "TrayService.cs"));

        Assert.Contains("public void ShowFromExternalActivation()", mainWindowCode);
        Assert.Contains("RestoreMainWindowForExternalActivation();", mainWindowCode);
        Assert.Contains("AppWindow.Presenter is OverlappedPresenter presenter", mainWindowCode);
        Assert.Contains("presenter.State == OverlappedPresenterState.Minimized", mainWindowCode);
        Assert.Contains("presenter.Restore();", mainWindowCode);
        Assert.Contains("AppWindow.Show(true);", mainWindowCode);
        Assert.Contains("Activate();", mainWindowCode);
        Assert.Contains("SetForegroundWindow(_windowHandle);", mainWindowCode);
        Assert.Contains("ShowFromExternalActivation", trayCode);
    }

    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"'{first}' was not found.");
        Assert.True(secondIndex >= 0, $"'{second}' was not found.");
        Assert.True(firstIndex < secondIndex, $"'{first}' should appear before '{second}'.");
    }

    private static string ExtractMethod(string code, string methodSignature)
    {
        var methodStart = code.IndexOf(methodSignature, StringComparison.Ordinal);
        Assert.True(methodStart >= 0);

        var braceStart = code.IndexOf('{', methodStart);
        Assert.True(braceStart >= 0);

        var depth = 0;
        for (var i = braceStart; i < code.Length; i++)
        {
            if (code[i] == '{')
            {
                depth++;
            }
            else if (code[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[methodStart..(i + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{methodSignature} method body was not found.");
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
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
