# Integrated Capture Result Window Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 캡처 기록창과 이미지 편집창을 하나의 통합 결과창으로 합쳐, 알캡처처럼 상단 도구 모음, 중앙 편집 캔버스, 우측 최근 캡처 목록을 한 창에서 사용하게 만든다.

**Architecture:** 현재 편집 기능이 집중된 `ImageEditorWindow`를 통합 결과창으로 확장한다. 기존 `CaptureHistoryDialog.OpenOrActivateAsync()` 호출 경로는 호환용으로 남기되 내부에서 `ImageEditorWindow.OpenOrActivateLatestAsync()`로 위임해 별도 기록창을 더 이상 사용자에게 띄우지 않는다.

**Tech Stack:** C#/.NET 8, WinUI 3, `SessionHistoryStore`, `ImageEditRenderService`, xUnit 소스 구조 테스트, publish profile `win-x64-lightweight`

---

## 범위

- 포함:
  - `ImageEditorWindow`에 우측 최근 캡처 목록 패널 추가
  - 캡처 후 통합 결과창 열기 및 최신 캡처 자동 선택
  - 우측 목록 선택 시 중앙 편집 캔버스 이미지 전환
  - 저장, 복사, 새 기록으로 적용을 현재 중앙 편집 결과 기준으로 유지
  - `Ctrl`/`Shift` 복수 선택과 `Delete` 삭제 지원
  - 모두 저장, 모두 삭제 버튼 추가
  - 저장 picker를 열 때 통합 결과창 topmost를 잠시 해제하고 닫힌 뒤 복구
  - 기존 `CaptureHistoryDialog` 공개 API를 통합 결과창 위임 API로 변경
  - 테스트, 빌드, publish 갱신
- 제외:
  - 녹화 저장창 UI 변경
  - 캡처/녹화 엔진 변경
  - AI 배경 제거, 모자이크 도구, 알캡처와 동일한 아이콘 그래픽 제작

## 파일 구조

- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
  - 통합 결과창 레이아웃, 우측 최근 캡처 목록, 위임 경로, 목록 선택/삭제/모두 저장 구조 테스트를 추가한다.
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
  - 독립 기록창 전제 테스트를 통합 결과창 위임 전제로 바꾼다.
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml`
  - 기존 편집창 레이아웃에 밝은 작업 영역과 우측 최근 캡처 패널을 추가한다.
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
  - 히스토리 목록 바인딩, 최신 자동 선택, 선택 전환, 삭제, 모두 저장, topmost/picker 정책을 구현한다.
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
  - 공개 정적 메서드를 `ImageEditorWindow`로 위임한다.
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`
  - 더블 클릭으로 별도 편집창을 여는 연결은 제거하거나 비사용 상태로 둔다.
- Modify: `src/EzShot.App/Views/HistoryPage.xaml.cs`
  - 기존 페이지가 남아 있어도 통합 결과창을 다시 열지 않도록 더블 클릭 편집 경로를 제거한다.

---

## Task 1: 통합 결과창 테스트 갱신

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`

- [ ] **Step 1: `ImageEditorWindow` 통합 레이아웃 실패 테스트 추가**

`ImageEditorWindow_ContainsToolbarCanvasAndActions` 테스트에 다음 기대값을 추가한다.

```csharp
Assert.Contains("x:Name=\"IntegratedResultRoot\"", xaml);
Assert.Contains("x:Name=\"IntegratedToolBar\"", xaml);
Assert.Contains("x:Name=\"EditorWorkspaceGrid\"", xaml);
Assert.Contains("x:Name=\"RecentCapturePanel\"", xaml);
Assert.Contains("x:Name=\"RecentCaptureListView\"", xaml);
Assert.Contains("x:Name=\"SaveAllHistoryButton\"", xaml);
Assert.Contains("x:Name=\"DeleteAllHistoryButton\"", xaml);
Assert.Contains("OpenOrActivateLatestAsync", code);
Assert.Contains("RefreshHistoryItems", code);
Assert.Contains("RecentCaptureListView_SelectionChanged", code);
Assert.Contains("DeleteSelectedHistoryItems", code);
Assert.Contains("SaveAllHistoryAsync", code);
```

- [ ] **Step 2: 기록창 위임 실패 테스트로 교체**

`CaptureHistoryDialog_Is_Independent_Window_That_Hosts_HistoryPage_Frame`, `CaptureHistoryDialog_Uses_Client_Area_Drag_So_Escape_Closes_During_Window_Move`, `CaptureHistoryDialog_Keeps_Window_Above_Main_Page`, `CaptureHistoryDialog_Reopens_At_Last_Closed_Position` 테스트를 제거하고 아래 테스트를 둔다.

```csharp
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
```

- [ ] **Step 3: 기존 `HistoryPage` 더블 클릭 편집 테스트 교체**

`HistoryPage_OpensImageEditorOnDoubleClick` 테스트는 제거하고 다음 테스트를 추가한다.

```csharp
[Fact]
public void HistoryPage_NoLongerOpensSeparateEditorOnDoubleClick()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

    Assert.DoesNotContain("HistoryListView_DoubleTapped", xaml);
    Assert.DoesNotContain("PreviewSurface_DoubleTapped", xaml);
    Assert.DoesNotContain("OpenSelectedItemInEditorAsync", code);
    Assert.DoesNotContain("ImageEditorWindow.OpenOrActivateAsync(item)", code);
}
```

- [ ] **Step 4: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ImageEditorWindow_ContainsToolbarCanvasAndActions|CaptureHistoryDialog_Delegates_To_Integrated_ImageEditorWindow|HistoryPage_NoLongerOpensSeparateEditorOnDoubleClick"
```

Expected: 통합 결과창 이름과 위임 메서드가 아직 없어 실패한다.

---

## Task 2: 통합 결과창 레이아웃과 히스토리 패널 구현

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml`
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`

- [ ] **Step 1: XAML 레이아웃 변경**

`EditorWindowRoot`를 `IntegratedResultRoot` 이름으로 바꾸고, `Grid.Row="2"` 영역을 좌우 분할 구조로 바꾼다.

```xml
<Grid
    x:Name="IntegratedResultRoot"
    Background="#E9EDF4"
    IsTabStop="True"
    KeyDown="EditorWindowRoot_KeyDown">
```

상단 툴바 Border에는 `x:Name="IntegratedToolBar"`를 추가한다.

```xml
<Border
    x:Name="IntegratedToolBar"
    Grid.Row="1"
    Padding="16,10"
    Background="#F8F8F8">
```

중앙 작업 영역은 다음 구조를 사용한다.

```xml
<Grid
    x:Name="EditorWorkspaceGrid"
    Grid.Row="2"
    ColumnSpacing="0">
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*" />
        <ColumnDefinition Width="180" />
    </Grid.ColumnDefinitions>
    <!-- 기존 편집 캔버스 Border는 Grid.Column="0"에 둔다. -->
    <Border
        x:Name="RecentCapturePanel"
        Grid.Column="1"
        Background="#F9FBFF"
        BorderBrush="#D6DAE2"
        BorderThickness="1,0,0,0">
        <Grid Padding="12" RowSpacing="10">
            <Grid.RowDefinitions>
                <RowDefinition Height="Auto" />
                <RowDefinition Height="*" />
                <RowDefinition Height="Auto" />
            </Grid.RowDefinitions>
            <TextBlock FontWeight="SemiBold" Text="최근 캡처 목록" />
            <ListView
                x:Name="RecentCaptureListView"
                Grid.Row="1"
                SelectionMode="Extended"
                SelectionChanged="RecentCaptureListView_SelectionChanged" />
            <StackPanel Grid.Row="2" Orientation="Horizontal" Spacing="8">
                <Button x:Name="SaveAllHistoryButton" Content="모두 저장" Click="SaveAllHistoryButton_Click" />
                <Button x:Name="DeleteAllHistoryButton" Content="모두 삭제" Click="DeleteAllHistoryButton_Click" />
            </StackPanel>
        </Grid>
    </Border>
</Grid>
```

- [ ] **Step 2: 히스토리 목록 모델 추가**

`ImageEditorWindow.xaml.cs`에 내부 뷰 모델과 컬렉션을 추가한다.

```csharp
private readonly ObservableCollection<RecentCaptureEntry> _recentCaptures = new();
private readonly INotifyCollectionChanged _historyChanges = AppServices.History.Items;
private bool _isHistorySelectionInternal;
private bool _isSwitchingHistoryItem;

private sealed class RecentCaptureEntry
{
    public RecentCaptureEntry(ScreenshotHistoryItem item)
    {
        Item = item;
        Title = item.CaptureMode;
        CapturedAtText = item.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss");
    }

    public ScreenshotHistoryItem Item { get; }
    public string Title { get; }
    public string CapturedAtText { get; }
}
```

- [ ] **Step 3: 생성자에서 목록 연결**

생성자에서 다음을 실행한다.

```csharp
RecentCaptureListView.ItemsSource = _recentCaptures;
_historyChanges.CollectionChanged += HistoryItems_CollectionChanged;
RefreshHistoryItems(selectLatest: true);
```

`ImageEditorWindow_Closed`에서 구독을 해제한다.

```csharp
_historyChanges.CollectionChanged -= HistoryItems_CollectionChanged;
```

- [ ] **Step 4: 목록 갱신 구현**

```csharp
private void HistoryItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
{
    RefreshHistoryItems(selectLatest: true);
}

private void RefreshHistoryItems(bool selectLatest)
{
    var selectedId = (RecentCaptureListView.SelectedItem as RecentCaptureEntry)?.Item.Id;
    _recentCaptures.Clear();

    foreach (var item in AppServices.History.Items)
    {
        _recentCaptures.Add(new RecentCaptureEntry(item));
    }

    _isHistorySelectionInternal = true;
    try
    {
        if (_recentCaptures.Count == 0)
        {
            RecentCaptureListView.SelectedItem = null;
            return;
        }

        RecentCaptureListView.SelectedItem = selectLatest
            ? _recentCaptures[0]
            : _recentCaptures.FirstOrDefault(entry => entry.Item.Id == selectedId) ?? _recentCaptures[0];
    }
    finally
    {
        _isHistorySelectionInternal = false;
    }
}
```

- [ ] **Step 5: 목록 선택으로 중앙 캔버스 전환**

```csharp
private async void RecentCaptureListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
{
    if (_isHistorySelectionInternal || _isSwitchingHistoryItem)
    {
        return;
    }

    if (RecentCaptureListView.SelectedItem is not RecentCaptureEntry entry)
    {
        return;
    }

    _isSwitchingHistoryItem = true;
    try
    {
        if (!await ConfirmDiscardOrApplyPendingEditAsync())
        {
            RestoreHistorySelection(_sourceItem.Id);
            return;
        }

        SetSourceItem(entry.Item);
    }
    finally
    {
        _isSwitchingHistoryItem = false;
    }
}
```

`ConfirmDiscardOrApplyPendingEditAsync`는 `_document.Operations.Count == 0 && _document.CropRect is null`이면 `true`를 반환한다. 편집이 있으면 `ContentDialog`를 띄워 `새 기록으로 적용`, `버리기`, `취소`를 제공하고, 첫 선택에서는 `RenderCurrentPng()` 결과를 새 히스토리로 추가한다.

- [ ] **Step 6: 실행 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_ContainsToolbarCanvasAndActions
```

Expected: 통합 레이아웃 테스트가 통과한다.

---

## Task 3: 공개 API 위임과 저장/삭제 동작 연결

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`
- Modify: `src/EzShot.App/Views/HistoryPage.xaml.cs`

- [ ] **Step 1: `ImageEditorWindow` 공개 API 추가**

```csharp
public static nint CurrentWindowHandle => _current?._hwnd ?? nint.Zero;

public static Task OpenOrActivateLatestAsync()
{
    var latest = AppServices.History.Items.FirstOrDefault();
    if (latest is null)
    {
        return Task.CompletedTask;
    }

    return OpenOrActivateAsync(latest);
}

public static IDisposable SuspendCurrentTopmostForModalDialog()
{
    return _current?.SuspendTopmostForModalDialog() ?? EmptyTopmostScope.Instance;
}
```

`EmptyTopmostScope`를 `ImageEditorWindow` 안에 추가한다.

- [ ] **Step 2: 저장/삭제 버튼 구현**

`DeleteSelectedHistoryItems`는 `RecentCaptureListView.SelectedItems`를 `ScreenshotHistoryItem` 배열로 변환해 `AppServices.History.RemoveMany`를 호출한다.

```csharp
private void DeleteSelectedHistoryItems()
{
    var selectedItems = RecentCaptureListView.SelectedItems
        .OfType<RecentCaptureEntry>()
        .Select(entry => entry.Item)
        .ToArray();

    if (selectedItems.Length == 0)
    {
        return;
    }

    AppServices.History.RemoveMany(selectedItems);
    EditorStatusText.Text = selectedItems.Length == 1
        ? "선택한 캡처를 삭제했습니다."
        : $"{selectedItems.Length}개 캡처를 삭제했습니다.";
}
```

`SaveAllHistoryAsync`는 `FolderPicker`로 폴더를 고르고 모든 원본 캡처 PNG를 저장한다. picker 취소 시 창을 닫지 않고 상태 메시지만 표시한다.

- [ ] **Step 3: 단축키 처리 확장**

`EditorWindowRoot_KeyDown`에서 `VirtualKey.Delete`를 처리해 `DeleteSelectedHistoryItems()`를 호출한다. 기존 `Ctrl+C`, `Ctrl+S`는 현재 편집 결과 기준을 유지한다.

- [ ] **Step 4: `CaptureHistoryDialog` 위임**

`CaptureHistoryDialog.xaml.cs`의 정적 공개 API를 다음처럼 위임한다.

```csharp
public static Task OpenOrActivateAsync()
{
    return ImageEditorWindow.OpenOrActivateLatestAsync();
}

public static nint CurrentWindowHandle => ImageEditorWindow.CurrentWindowHandle;

public static IDisposable SuspendTopmostForModalDialog()
{
    return ImageEditorWindow.SuspendCurrentTopmostForModalDialog();
}

public static bool HideForCaptureOrRecording()
{
    return ImageEditorWindow.HideForCaptureOrRecording();
}

public static void RestoreAfterCaptureOrRecording()
{
    ImageEditorWindow.RestoreAfterCaptureOrRecording();
}
```

기존 독립 기록창 인스턴스 생성, `HistoryFrame.Navigate(typeof(HistoryPage));`, 별도 topmost/drag 상태 코드는 제거한다.

- [ ] **Step 5: `HistoryPage` 더블 클릭 경로 제거**

`HistoryPage.xaml`에서 `HistoryListView_DoubleTapped`, `PreviewSurface_DoubleTapped` 속성을 제거한다. `HistoryPage.xaml.cs`에서 두 이벤트 핸들러와 `OpenSelectedItemInEditorAsync` 메서드를 제거한다.

- [ ] **Step 6: 실패 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureHistoryDialog_Delegates_To_Integrated_ImageEditorWindow|HistoryPage_NoLongerOpensSeparateEditorOnDoubleClick"
```

Expected: 두 테스트가 통과한다.

---

## Task 4: 전체 검증과 Publish

**Files:**
- No additional production files unless verification exposes compile issues.

- [ ] **Step 1: 관련 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ImageEditorWindowLayoutTests|CaptureHistoryDialogLayoutTests"
```

Expected: 관련 앱 구조 테스트가 통과한다.

- [ ] **Step 2: 전체 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 테스트가 통과한다.

- [ ] **Step 3: 빌드와 publish**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

Expected: 빌드와 publish가 exit code 0으로 끝나고 `artifacts\publish\EzShot-win-x64\EzShot.App.exe`가 갱신된다.

- [ ] **Step 4: publish 앱 스모크 실행**

Run:

```powershell
$process = Start-Process -FilePath "artifacts\publish\EzShot-win-x64\EzShot.App.exe" -PassThru
Start-Sleep -Seconds 2
$process.HasExited
Stop-Process -Id $process.Id -Force
```

Expected: 중지 전 `$process.HasExited`가 `False`다.

- [ ] **Step 5: diff 점검**

Run:

```powershell
git diff --check
git status --short
```

Expected: 공백 오류가 없고, 변경 파일이 이번 기능 범위에 한정되어 있다.

## 자체 검토

- 스펙의 A안인 우측 기록 패널 구조를 Task 2에서 구현한다.
- 기록창 더블 클릭으로 별도 편집창을 여는 흐름 제거는 Task 3에서 처리한다.
- 캡처 후 자동 열기 경로는 기존 `CapturePage.OpenHistoryDialogAsync()`가 `CaptureHistoryDialog.OpenOrActivateAsync()`를 호출하고, 이 메서드가 통합 결과창으로 위임하면서 유지된다.
- 저장/복사/새 기록 적용은 기존 `ImageEditorWindow`의 렌더링 경로를 유지하므로 현재 중앙 캔버스의 편집 결과 기준으로 동작한다.
- 녹화 저장창과 캡처/녹화 엔진은 수정 범위에 포함하지 않는다.
