# Single Instance Activation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** EzShot 실행 파일을 다시 눌렀을 때 새 프로세스가 중복 실행되지 않고, 이미 실행 중인 EzShot 창이 표시되도록 만든다.

**Architecture:** 앱 시작 시 named mutex로 첫 실행 여부를 판별한다. 첫 번째 인스턴스는 named pipe 서버를 열고, 두 번째 인스턴스는 pipe로 `SHOW` 요청을 보낸 뒤 바로 종료한다. 기존 인스턴스는 요청을 받으면 UI 스레드에서 메인 창을 표시하고 활성화한다.

**Tech Stack:** WinUI 3, .NET 8, `System.Threading.Mutex`, `System.IO.Pipes`, `DispatcherQueue`, xUnit source contract tests.

---

## File Structure

- Create: `src/EzShot.App/Services/SingleInstanceService.cs`
  - named mutex 획득과 named pipe 활성화 요청 송수신을 담당한다.
  - UI 창 표시 자체는 직접 수행하지 않고 `DispatcherQueue`와 콜백으로 기존 창 복구 로직을 호출한다.
- Modify: `src/EzShot.App/App.xaml.cs`
  - 앱 시작 직후 단일 인스턴스 획득을 시도한다.
  - 이미 실행 중이면 기존 인스턴스에 활성화 요청을 보내고 현재 프로세스를 종료한다.
  - 첫 번째 인스턴스이면 기존 설정 로드, 메인 창 생성, pipe 서버 시작, 초기 숨김 상태를 유지한다.
- Modify: `src/EzShot.App/MainWindow.xaml.cs`
  - 외부 활성화 요청이 재사용할 공개 메서드 `ShowFromExternalActivation()`을 추가한다.
  - 해당 메서드는 기존 트레이 열기와 같은 동작인 `AppWindow.Show(true)`와 `Activate()`를 수행한다.
- Modify: `src/EzShot.App/Services/TrayService.cs`
  - 창 표시 동작을 `MainWindow.ShowFromExternalActivation()`과 동일하게 유지한다. 필요한 경우 메서드명만 맞춘다.
- Modify: `tests/EzShot.Core.Tests/App/MainWindowLayoutTests.cs`
  - App 시작 흐름과 단일 인스턴스 서비스 계약을 source test로 검증한다.

## Task 1: Add Single Instance Contract Tests

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/MainWindowLayoutTests.cs`

- [ ] **Step 1: Write the failing tests**

Append these tests to `tests/EzShot.Core.Tests/App/MainWindowLayoutTests.cs` before `FindAppFilePath`:

```csharp
    [Fact]
    public void App_Uses_Single_Instance_Service_Before_Creating_MainWindow()
    {
        var appCode = File.ReadAllText(FindAppFilePath("App.xaml.cs"));

        Assert.Contains("private SingleInstanceService? _singleInstanceService;", appCode);
        Assert.Contains("SingleInstanceService.TryStartPrimaryInstance()", appCode);
        Assert.Contains("await SingleInstanceService.RequestExistingInstanceActivationAsync();", appCode);
        Assert.Contains("Exit();", appCode);
        Assert.Contains("_singleInstanceService.StartActivationServer", appCode);
        AssertAppearsBefore(appCode, "SingleInstanceService.TryStartPrimaryInstance()", "_window = new MainWindow();");
        AssertAppearsBefore(appCode, "await SingleInstanceService.RequestExistingInstanceActivationAsync();", "Exit();");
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
        Assert.Contains("DispatcherQueue", code);
        Assert.Contains("TryEnqueue", code);
    }

    [Fact]
    public void MainWindow_Exposes_External_Activation_Show_Method()
    {
        var mainWindowCode = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));
        var trayCode = File.ReadAllText(FindAppFilePath("Services", "TrayService.cs"));

        Assert.Contains("public void ShowFromExternalActivation()", mainWindowCode);
        Assert.Contains("AppWindow.Show(true);", mainWindowCode);
        Assert.Contains("Activate();", mainWindowCode);
        Assert.Contains("ShowFromExternalActivation", trayCode);
    }
```

Add this helper before `FindAppFilePath`:

```csharp
    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"'{first}' was not found.");
        Assert.True(secondIndex >= 0, $"'{second}' was not found.");
        Assert.True(firstIndex < secondIndex, $"'{first}' should appear before '{second}'.");
    }
```

- [ ] **Step 2: Run the tests to verify RED**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter MainWindowLayoutTests
```

Expected: the new tests fail because `SingleInstanceService.cs` does not exist and `App.xaml.cs` does not contain the single instance flow.

## Task 2: Implement SingleInstanceService

**Files:**
- Create: `src/EzShot.App/Services/SingleInstanceService.cs`

- [ ] **Step 1: Create the service**

Create `src/EzShot.App/Services/SingleInstanceService.cs`:

```csharp
using System.IO.Pipes;
using Microsoft.UI.Dispatching;

namespace EzShot.App.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\EzShot.SingleInstance";
    private const string PipeName = "EzShot.SingleInstance.Activation";
    private const string ShowCommand = "SHOW";
    private static readonly TimeSpan ClientRetryDelay = TimeSpan.FromMilliseconds(80);

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _disposed;
    private bool _ownsMutex = true;

    private SingleInstanceService(Mutex mutex)
    {
        _mutex = mutex;
    }

    public static SingleInstanceService? TryStartPrimaryInstance()
    {
        var mutex = new Mutex(false, MutexName);
        try
        {
            if (mutex.WaitOne(0))
            {
                return new SingleInstanceService(mutex);
            }
        }
        catch (AbandonedMutexException)
        {
            return new SingleInstanceService(mutex);
        }

        mutex.Dispose();
        return null;
    }

    public static async Task RequestExistingInstanceActivationAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                await pipe.ConnectAsync(timeout.Token);
                await using var writer = new StreamWriter(pipe) { AutoFlush = true };
                await writer.WriteLineAsync(ShowCommand);
                return;
            }
            catch (OperationCanceledException)
            {
                await Task.Delay(ClientRetryDelay);
            }
            catch (IOException)
            {
                await Task.Delay(ClientRetryDelay);
            }
            catch (UnauthorizedAccessException)
            {
                await Task.Delay(ClientRetryDelay);
            }
        }
    }

    public void StartActivationServer(DispatcherQueue dispatcherQueue, Action activateExistingWindow)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(activateExistingWindow);

        _ = Task.Run(() => ListenForActivationRequestsAsync(dispatcherQueue, activateExistingWindow));
    }

    private async Task ListenForActivationRequestsAsync(DispatcherQueue dispatcherQueue, Action activateExistingWindow)
    {
        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipe.WaitForConnectionAsync(_cancellation.Token);
                using var reader = new StreamReader(pipe);
                var command = await reader.ReadLineAsync(_cancellation.Token);

                if (string.Equals(command, ShowCommand, StringComparison.Ordinal))
                {
                    dispatcherQueue.TryEnqueue(() => activateExistingWindow());
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                if (_cancellation.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cancellation.Cancel();
        _cancellation.Dispose();

        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
            _ownsMutex = false;
        }

        _mutex.Dispose();
    }
}
```

- [ ] **Step 2: Run the focused tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter MainWindowLayoutTests
```

Expected: tests still fail until `App.xaml.cs`, `MainWindow.xaml.cs`, and `TrayService.cs` are wired.

## Task 3: Wire App Startup And Window Activation

**Files:**
- Modify: `src/EzShot.App/App.xaml.cs`
- Modify: `src/EzShot.App/MainWindow.xaml.cs`
- Modify: `src/EzShot.App/Services/TrayService.cs`

- [ ] **Step 1: Modify App startup**

Update `src/EzShot.App/App.xaml.cs` to this structure:

```csharp
using Microsoft.UI.Xaml;
using EzShot.App.Services;

namespace EzShot.App;

public partial class App : Application
{
    private Window? _window;
    private SingleInstanceService? _singleInstanceService;

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _singleInstanceService = SingleInstanceService.TryStartPrimaryInstance();
        if (_singleInstanceService is null)
        {
            await SingleInstanceService.RequestExistingInstanceActivationAsync();
            Exit();
            return;
        }

        await AppServices.LoadSettingsAsync();
        _window = new MainWindow();
        _singleInstanceService.StartActivationServer(
            _window.DispatcherQueue,
            () => ((MainWindow)_window).ShowFromExternalActivation());
        _window.AppWindow.Hide();
    }
}
```

- [ ] **Step 2: Add a MainWindow activation method**

Add this method to `src/EzShot.App/MainWindow.xaml.cs` near `RefreshGlobalHotkeys()`:

```csharp
    public void ShowFromExternalActivation()
    {
        AppWindow.Show(true);
        Activate();
    }
```

- [ ] **Step 3: Reuse the same method in TrayService**

Update `src/EzShot.App/Services/TrayService.cs` so `ShowWindow()` becomes:

```csharp
    public void ShowWindow()
    {
        RunOnUiThread(() =>
        {
            if (_window is MainWindow mainWindow)
            {
                mainWindow.ShowFromExternalActivation();
                return;
            }

            _window.AppWindow.Show(true);
            _window.Activate();
        });
    }
```

- [ ] **Step 4: Run the focused tests**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter MainWindowLayoutTests
```

Expected: all `MainWindowLayoutTests` pass.

## Task 4: Verify Publish Behavior

**Files:**
- No source files unless verification reveals a defect.

- [ ] **Step 1: Run full automated checks**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build src\EzShot.App\EzShot.App.csproj
```

Expected: all tests and build pass with 0 failures and 0 errors.

- [ ] **Step 2: Publish**

Run:

```powershell
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

Expected: publish succeeds to `artifacts\publish\EzShot-win-x64\`.

- [ ] **Step 3: Manual behavior check**

Run the published exe once, then run it a second time:

```powershell
Start-Process -FilePath 'C:\Users\gksru\Dev\MyDev\EzShot\artifacts\publish\EzShot-win-x64\EzShot.App.exe'
Start-Sleep -Seconds 1
Start-Process -FilePath 'C:\Users\gksru\Dev\MyDev\EzShot\artifacts\publish\EzShot-win-x64\EzShot.App.exe'
Start-Sleep -Seconds 1
Get-Process EzShot.App -ErrorAction SilentlyContinue | Select-Object Id, Path
```

Expected:
- `Get-Process` shows one `EzShot.App` process for the publish path.
- If the app was hidden in the tray, the second launch asks the first instance to show the main window.

- [ ] **Step 4: Final cleanup check**

Run:

```powershell
git diff --check
git status --short
```

Expected: no whitespace errors. The status output may include pre-existing uncommitted project changes; do not revert unrelated files.

