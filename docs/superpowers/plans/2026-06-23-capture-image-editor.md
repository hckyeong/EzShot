# Capture Image Editor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 캡처 기록의 이미지를 더블 클릭하면 EzShot 내부의 간단한 그림 편집 창을 열고, 편집한 이미지를 새 캡처 기록/클립보드/파일로 저장할 수 있게 만든다.

**Architecture:** 원본 `ScreenshotHistoryItem`은 직접 수정하지 않고 불변으로 유지한다. 편집 창은 원본 PNG 위에 펜/형광펜/사각형/화살표 같은 주석 작업을 이미지 좌표계로 기록하고, 적용 시 `System.Drawing` 기반 렌더러가 원본 해상도 PNG로 합성한다. 편집 결과는 기존 기록을 덮어쓰지 않고 새 기록 항목으로 추가해 되돌리기 부담을 줄인다.

**Tech Stack:** WinUI 3, C#/.NET 8, `System.Drawing`, `SessionHistoryStore`, `ClipboardService`, `FileSavePicker`, xUnit 소스 구조 테스트

---

## 범위

이번 1차 범위는 “캡처 이미지 주석 편집”이다.

- 포함:
  - 캡처 기록 목록 또는 미리보기 이미지를 더블 클릭해 편집 창 열기
  - 펜, 형광펜, 사각형, 화살표 도구
  - 색상 선택, 선 두께 선택
  - 실행 취소/다시 실행
  - 편집 결과를 새 기록으로 추가
  - 편집 결과를 클립보드 복사
  - 편집 결과를 PNG 파일로 저장
  - 편집 창 위치 기억, 기존 어두운 타이틀바 스타일 적용
  - 캡처/녹화 수행 중 편집 창 자동 숨김 및 복원
- 제외:
  - 텍스트 입력
  - 모자이크/블러
  - 자르기
  - 외부 그림판(`mspaint.exe`) 연동
  - 원본 기록 항목 덮어쓰기

## 파일 구조

- Create: `src/EzShot.Core/ImageEditing/ImageEditTool.cs`
  - 편집 도구 enum을 정의한다.
- Create: `src/EzShot.Core/ImageEditing/ImageEditPoint.cs`
  - 원본 이미지 픽셀 좌표의 점을 정의한다.
- Create: `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`
  - 펜/형광펜/사각형/화살표 작업 데이터를 정의한다.
- Create: `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`
  - 편집 작업 목록, undo/redo 상태를 관리한다.
- Create: `src/EzShot.App/Services/ImageEditRenderService.cs`
  - 원본 PNG와 `ImageEditDocument`를 합성해 새 PNG 바이트를 만든다.
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml`
  - 독립 이미지 편집 창 UI를 정의한다.
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
  - 편집 입력, 렌더링, 저장/복사/적용 동작, 창 상태를 담당한다.
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`
  - 기록 목록과 미리보기 표면에 `DoubleTapped` 이벤트를 연결한다.
- Modify: `src/EzShot.App/Views/HistoryPage.xaml.cs`
  - 선택된 캡처를 편집 창으로 전달한다.
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
  - 캡처 시작 전 편집 창을 숨기고, 작업 후 필요 시 복원한다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - 녹화 시작 전 편집 창을 숨기고, 작업 후 필요 시 복원한다.
- Test: `tests/EzShot.Core.Tests/ImageEditing/ImageEditDocumentTests.cs`
  - undo/redo와 작업 모델을 검증한다.
- Test: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
  - WinUI 창 구조와 히스토리 더블 클릭 연결을 소스 기반으로 검증한다.

---

## Task 1: Core Edit Model

**Files:**
- Create: `src/EzShot.Core/ImageEditing/ImageEditTool.cs`
- Create: `src/EzShot.Core/ImageEditing/ImageEditPoint.cs`
- Create: `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`
- Create: `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`
- Test: `tests/EzShot.Core.Tests/ImageEditing/ImageEditDocumentTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

Create `tests/EzShot.Core.Tests/ImageEditing/ImageEditDocumentTests.cs`:

```csharp
using EzShot.Core.ImageEditing;

namespace EzShot.Core.Tests.ImageEditing;

public sealed class ImageEditDocumentTests
{
    [Fact]
    public void AddOperation_AppendsOperationAndClearsRedoStack()
    {
        var document = new ImageEditDocument();
        var first = ImageEditOperation.CreateStroke(
            ImageEditTool.Pen,
            "#FF0000",
            4,
            new[] { new ImageEditPoint(1, 2), new ImageEditPoint(3, 4) });
        var second = ImageEditOperation.CreateRectangle("#00FF00", 3, new ImageEditPoint(10, 10), new ImageEditPoint(20, 20));

        document.AddOperation(first);
        document.Undo();
        document.AddOperation(second);

        Assert.Single(document.Operations);
        Assert.Equal(second, document.Operations[0]);
        Assert.False(document.CanRedo);
    }

    [Fact]
    public void UndoAndRedo_MoveOperationsBetweenStacks()
    {
        var document = new ImageEditDocument();
        var operation = ImageEditOperation.CreateArrow("#FFFFFF", 5, new ImageEditPoint(10, 20), new ImageEditPoint(100, 120));

        document.AddOperation(operation);
        document.Undo();

        Assert.Empty(document.Operations);
        Assert.True(document.CanRedo);

        document.Redo();

        Assert.Single(document.Operations);
        Assert.Equal(operation, document.Operations[0]);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditDocumentTests
```

예상 결과: `EzShot.Core.ImageEditing` 네임스페이스와 타입이 없어 실패한다.

- [ ] **Step 3: 편집 모델 구현**

Create `src/EzShot.Core/ImageEditing/ImageEditTool.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public enum ImageEditTool
{
    Pen,
    Highlighter,
    Rectangle,
    Arrow
}
```

Create `src/EzShot.Core/ImageEditing/ImageEditPoint.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public readonly record struct ImageEditPoint(double X, double Y);
```

Create `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public sealed record ImageEditOperation(
    ImageEditTool Tool,
    string Color,
    double Thickness,
    IReadOnlyList<ImageEditPoint> Points)
{
    public static ImageEditOperation CreateStroke(
        ImageEditTool tool,
        string color,
        double thickness,
        IEnumerable<ImageEditPoint> points)
    {
        if (tool is not (ImageEditTool.Pen or ImageEditTool.Highlighter))
        {
            throw new ArgumentException("스트로크 도구만 자유선 작업으로 만들 수 있습니다.", nameof(tool));
        }

        return Create(tool, color, thickness, points);
    }

    public static ImageEditOperation CreateRectangle(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        return Create(ImageEditTool.Rectangle, color, thickness, new[] { start, end });
    }

    public static ImageEditOperation CreateArrow(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        return Create(ImageEditTool.Arrow, color, thickness, new[] { start, end });
    }

    private static ImageEditOperation Create(
        ImageEditTool tool,
        string color,
        double thickness,
        IEnumerable<ImageEditPoint> points)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            throw new ArgumentException("색상 값은 비어 있을 수 없습니다.", nameof(color));
        }

        if (thickness <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(thickness), "선 두께는 0보다 커야 합니다.");
        }

        var pointList = points.ToArray();
        if (pointList.Length < 2)
        {
            throw new ArgumentException("편집 작업에는 최소 두 개의 좌표가 필요합니다.", nameof(points));
        }

        return new ImageEditOperation(tool, color, thickness, pointList);
    }
}
```

Create `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public sealed class ImageEditDocument
{
    private readonly List<ImageEditOperation> _operations = new();
    private readonly Stack<ImageEditOperation> _redoStack = new();

    public IReadOnlyList<ImageEditOperation> Operations => _operations;

    public bool CanUndo => _operations.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    public void AddOperation(ImageEditOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _operations.Add(operation);
        _redoStack.Clear();
    }

    public void Undo()
    {
        if (!CanUndo)
        {
            return;
        }

        var last = _operations[^1];
        _operations.RemoveAt(_operations.Count - 1);
        _redoStack.Push(last);
    }

    public void Redo()
    {
        if (!CanRedo)
        {
            return;
        }

        _operations.Add(_redoStack.Pop());
    }

    public void Clear()
    {
        _operations.Clear();
        _redoStack.Clear();
    }
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditDocumentTests
```

예상 결과: `ImageEditDocumentTests`가 모두 통과한다.

---

## Task 2: PNG Render Service

**Files:**
- Create: `src/EzShot.App/Services/ImageEditRenderService.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 소스 구조 테스트 작성**

Create `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`:

```csharp
namespace EzShot.Core.Tests.App;

public sealed class ImageEditorWindowLayoutTests
{
    [Fact]
    public void ImageEditRenderService_CompositesOriginalPngWithEditOperations()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ImageEditRenderService.cs"));

        Assert.Contains("public sealed class ImageEditRenderService", code);
        Assert.Contains("RenderPng", code);
        Assert.Contains("ImageEditDocument", code);
        Assert.Contains("Graphics.FromImage", code);
        Assert.Contains("SmoothingMode.AntiAlias", code);
        Assert.Contains("DrawStroke", code);
        Assert.Contains("DrawRectangle", code);
        Assert.Contains("DrawArrow", code);
        Assert.Contains("ImageFormat.Png", code);
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(new[] { directory.FullName, "src", "EzShot.App" }.Concat(relativePathParts).ToArray());
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(Path.Combine(relativePathParts));
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditRenderService_CompositesOriginalPngWithEditOperations
```

예상 결과: `ImageEditRenderService.cs` 파일이 없어 실패한다.

- [ ] **Step 3: PNG 렌더러 구현**

Create `src/EzShot.App/Services/ImageEditRenderService.cs`:

```csharp
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using EzShot.Core.ImageEditing;

namespace EzShot.App.Services;

public sealed class ImageEditRenderService
{
    public byte[] RenderPng(byte[] sourcePngBytes, ImageEditDocument document)
    {
        ArgumentNullException.ThrowIfNull(sourcePngBytes);
        ArgumentNullException.ThrowIfNull(document);

        using var input = new MemoryStream(sourcePngBytes);
        using var source = new Bitmap(input);
        using var output = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(output);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.DrawImage(source, 0, 0, source.Width, source.Height);

        foreach (var operation in document.Operations)
        {
            DrawOperation(graphics, operation);
        }

        using var outputStream = new MemoryStream();
        output.Save(outputStream, ImageFormat.Png);
        return outputStream.ToArray();
    }

    private static void DrawOperation(Graphics graphics, ImageEditOperation operation)
    {
        switch (operation.Tool)
        {
            case ImageEditTool.Pen:
            case ImageEditTool.Highlighter:
                DrawStroke(graphics, operation);
                break;
            case ImageEditTool.Rectangle:
                DrawRectangle(graphics, operation);
                break;
            case ImageEditTool.Arrow:
                DrawArrow(graphics, operation);
                break;
        }
    }

    private static void DrawStroke(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        var points = operation.Points.Select(ToPointF).ToArray();
        graphics.DrawLines(pen, points);
    }

    private static void DrawRectangle(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        var start = operation.Points[0];
        var end = operation.Points[1];
        var x = Math.Min(start.X, end.X);
        var y = Math.Min(start.Y, end.Y);
        var width = Math.Abs(end.X - start.X);
        var height = Math.Abs(end.Y - start.Y);
        graphics.DrawRectangle(pen, (float)x, (float)y, (float)width, (float)height);
    }

    private static void DrawArrow(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        pen.CustomEndCap = new AdjustableArrowCap((float)(operation.Thickness * 2), (float)(operation.Thickness * 2));
        graphics.DrawLine(pen, ToPointF(operation.Points[0]), ToPointF(operation.Points[1]));
    }

    private static Pen CreatePen(ImageEditOperation operation)
    {
        var color = ColorTranslator.FromHtml(operation.Color);
        if (operation.Tool == ImageEditTool.Highlighter)
        {
            color = Color.FromArgb(96, color);
        }

        return new Pen(color, (float)operation.Thickness)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
    }

    private static PointF ToPointF(ImageEditPoint point)
    {
        return new PointF((float)point.X, (float)point.Y);
    }
}
```

- [ ] **Step 4: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditRenderService_CompositesOriginalPngWithEditOperations
```

예상 결과: 테스트가 통과한다.

---

## Task 3: Image Editor Window UI

**Files:**
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml`
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 편집 창 구조 테스트 추가**

Append to `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`:

```csharp
[Fact]
public void ImageEditorWindow_IsIndependentWindowWithEditingTools()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("x:Class=\"EzShot.App.Views.ImageEditorWindow\"", xaml);
    Assert.Contains("x:Name=\"EditorWindowRoot\"", xaml);
    Assert.Contains("x:Name=\"ToolSelector\"", xaml);
    Assert.Contains("x:Name=\"ColorSelector\"", xaml);
    Assert.Contains("x:Name=\"ThicknessSlider\"", xaml);
    Assert.Contains("x:Name=\"ImageSurface\"", xaml);
    Assert.Contains("x:Name=\"DrawingCanvas\"", xaml);
    Assert.Contains("x:Name=\"ApplyEditButton\"", xaml);
    Assert.Contains("x:Name=\"CopyEditButton\"", xaml);
    Assert.Contains("x:Name=\"SaveEditButton\"", xaml);
    Assert.Contains("OpenOrActivateAsync", code);
    Assert.Contains("ApplyIntegratedTitleBar();", code);
    Assert.Contains("ImageEditDocument", code);
    Assert.Contains("ImageEditRenderService", code);
    Assert.Contains("HideForCaptureOrRecording", code);
    Assert.Contains("RestoreAfterCaptureOrRecording", code);
    Assert.Contains("VirtualKey.Escape", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_IsIndependentWindowWithEditingTools
```

예상 결과: `ImageEditorWindow.xaml` 파일이 없어 실패한다.

- [ ] **Step 3: XAML 작성**

Create `src/EzShot.App/Views/ImageEditorWindow.xaml`:

```xml
<?xml version="1.0" encoding="utf-8" ?>
<Window
    x:Class="EzShot.App.Views.ImageEditorWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    Title="">
    <Grid
        x:Name="EditorWindowRoot"
        Background="#202020"
        FontFamily="{StaticResource AppFontFamily}"
        IsTabStop="True"
        KeyDown="EditorWindowRoot_KeyDown"
        PointerPressed="EditorWindowRoot_PointerPressed"
        PointerMoved="EditorWindowRoot_PointerMoved"
        PointerReleased="EditorWindowRoot_PointerReleased"
        PointerCanceled="EditorWindowRoot_PointerCanceled"
        PointerCaptureLost="EditorWindowRoot_PointerCaptureLost">
        <Grid.RowDefinitions>
            <RowDefinition Height="32" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="*" />
            <RowDefinition Height="Auto" />
        </Grid.RowDefinitions>

        <Grid x:Name="WindowTitleBar" Background="#202020" />

        <CommandBar
            Grid.Row="1"
            Background="#202020"
            DefaultLabelPosition="Right"
            IsOpen="False">
            <AppBarButton Icon="Edit" Label="펜" Tag="Pen" Click="ToolButton_Click" />
            <AppBarButton Icon="Highlight" Label="형광펜" Tag="Highlighter" Click="ToolButton_Click" />
            <AppBarButton Icon="OutlineStar" Label="사각형" Tag="Rectangle" Click="ToolButton_Click" />
            <AppBarButton Icon="Forward" Label="화살표" Tag="Arrow" Click="ToolButton_Click" />
            <CommandBar.Content>
                <StackPanel Orientation="Horizontal" Spacing="12">
                    <ComboBox x:Name="ToolSelector" Width="120" SelectionChanged="ToolSelector_SelectionChanged">
                        <ComboBoxItem Content="펜" Tag="Pen" IsSelected="True" />
                        <ComboBoxItem Content="형광펜" Tag="Highlighter" />
                        <ComboBoxItem Content="사각형" Tag="Rectangle" />
                        <ComboBoxItem Content="화살표" Tag="Arrow" />
                    </ComboBox>
                    <ComboBox x:Name="ColorSelector" Width="110" SelectionChanged="ColorSelector_SelectionChanged">
                        <ComboBoxItem Content="빨강" Tag="#E5484D" IsSelected="True" />
                        <ComboBoxItem Content="노랑" Tag="#F5D90A" />
                        <ComboBoxItem Content="초록" Tag="#30A46C" />
                        <ComboBoxItem Content="파랑" Tag="#0090FF" />
                        <ComboBoxItem Content="흰색" Tag="#FFFFFF" />
                    </ComboBox>
                    <Slider x:Name="ThicknessSlider" Width="160" Minimum="2" Maximum="20" Value="4" />
                    <Button x:Name="UndoButton" Content="실행 취소" Click="UndoButton_Click" />
                    <Button x:Name="RedoButton" Content="다시 실행" Click="RedoButton_Click" />
                </StackPanel>
            </CommandBar.Content>
        </CommandBar>

        <Border
            Grid.Row="2"
            Margin="24"
            Background="Black"
            BorderBrush="#3A3A3A"
            BorderThickness="1">
            <ScrollViewer
                x:Name="EditorScrollViewer"
                HorizontalScrollBarVisibility="Auto"
                VerticalScrollBarVisibility="Auto"
                ZoomMode="Enabled">
                <Grid
                    x:Name="ImageSurface"
                    PointerPressed="ImageSurface_PointerPressed"
                    PointerMoved="ImageSurface_PointerMoved"
                    PointerReleased="ImageSurface_PointerReleased"
                    PointerCanceled="ImageSurface_PointerCanceled">
                    <Image x:Name="SourceImage" Stretch="Uniform" />
                    <Canvas x:Name="DrawingCanvas" Background="Transparent" />
                </Grid>
            </ScrollViewer>
        </Border>

        <StackPanel Grid.Row="3" Margin="24" Orientation="Horizontal" Spacing="8">
            <Button x:Name="ApplyEditButton" MinWidth="140" Content="새 기록으로 적용" Click="ApplyEditButton_Click" />
            <Button x:Name="CopyEditButton" MinWidth="120" Content="복사" Click="CopyEditButton_Click" />
            <Button x:Name="SaveEditButton" MinWidth="120" Content="파일 저장" Click="SaveEditButton_Click" />
            <Button x:Name="CancelEditButton" MinWidth="120" Content="닫기" Click="CancelEditButton_Click" />
            <TextBlock x:Name="EditorStatusText" VerticalAlignment="Center" Foreground="#C8C8C8" TextWrapping="Wrap" />
        </StackPanel>
    </Grid>
</Window>
```

- [ ] **Step 4: 코드비하인드 1차 구현**

Create `src/EzShot.App/Views/ImageEditorWindow.xaml.cs` with these responsibilities:

```csharp
using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.Core.ImageEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow : Window
{
    private static ImageEditorWindow? _current;
    private static bool _isHiddenForCaptureOrRecording;

    private readonly ImageEditDocument _document = new();
    private readonly ImageEditRenderService _renderService = new();
    private ScreenshotHistoryItem _sourceItem;
    private ImageEditTool _currentTool = ImageEditTool.Pen;
    private string _currentColor = "#E5484D";
    private readonly List<ImageEditPoint> _activePoints = new();

    private ImageEditorWindow(ScreenshotHistoryItem sourceItem)
    {
        InitializeComponent();
        _sourceItem = sourceItem;
        ApplyIntegratedTitleBar();
        _ = LoadSourceImageAsync(sourceItem);
    }

    public static Task OpenOrActivateAsync(ScreenshotHistoryItem sourceItem)
    {
        if (_current is not null)
        {
            _current.SetSourceItem(sourceItem);
            _current.AppWindow.Show(true);
            _current.Activate();
            _isHiddenForCaptureOrRecording = false;
            return Task.CompletedTask;
        }

        _current = new ImageEditorWindow(sourceItem);
        _current.Activate();
        return Task.CompletedTask;
    }

    public static bool HideForCaptureOrRecording()
    {
        if (_current is null)
        {
            return false;
        }

        _current.AppWindow.Hide();
        _isHiddenForCaptureOrRecording = true;
        return true;
    }

    public static void RestoreAfterCaptureOrRecording()
    {
        if (_current is null || !_isHiddenForCaptureOrRecording)
        {
            return;
        }

        _current.AppWindow.Show(true);
        _current.Activate();
        _isHiddenForCaptureOrRecording = false;
    }

    private void ApplyIntegratedTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(WindowTitleBar);
    }

    private void SetSourceItem(ScreenshotHistoryItem sourceItem)
    {
        _sourceItem = sourceItem;
        _document.Clear();
        DrawingCanvas.Children.Clear();
        _ = LoadSourceImageAsync(sourceItem);
    }

    private async Task LoadSourceImageAsync(ScreenshotHistoryItem item)
    {
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(item.PngBytes);
        await writer.StoreAsync();
        await writer.FlushAsync();
        writer.DetachStream();
        stream.Seek(0);

        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        SourceImage.Source = image;
    }

    private async void ApplyEditButton_Click(object sender, RoutedEventArgs e)
    {
        var pngBytes = RenderCurrentPng();
        var copied = await AppServices.Clipboard.CopyPngAsync(pngBytes);
        AppServices.History.Add(ScreenshotHistoryItem.Create($"{_sourceItem.CaptureMode} 편집본", pngBytes, copied, DateTimeOffset.Now));
        EditorStatusText.Text = "편집본을 새 기록으로 추가했습니다.";
    }

    private async void CopyEditButton_Click(object sender, RoutedEventArgs e)
    {
        var copied = await AppServices.Clipboard.CopyPngAsync(RenderCurrentPng());
        EditorStatusText.Text = copied ? "편집본을 클립보드에 복사했습니다." : "클립보드 복사에 실패했습니다.";
    }

    private async void SaveEditButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = $"EzShot_Edit_{DateTimeOffset.Now:yyyyMMdd_HHmmss}"
        };
        picker.FileTypeChoices.Add("PNG 이미지", new List<string> { ".png" });
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            EditorStatusText.Text = "저장이 취소되었습니다.";
            return;
        }

        await FileIO.WriteBytesAsync(file, RenderCurrentPng());
        EditorStatusText.Text = $"{file.Name} 저장이 완료되었습니다.";
    }

    private byte[] RenderCurrentPng()
    {
        return _renderService.RenderPng(_sourceItem.PngBytes, _document);
    }

    private void CancelEditButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void EditorWindowRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
```

이 단계에서는 창 뼈대만 독립적으로 검토할 수 있도록 세부 포인터 드로잉 구현은 Task 4로 분리한다.

- [ ] **Step 5: 구조 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_IsIndependentWindowWithEditingTools
```

예상 결과: 편집 창 구조 테스트가 통과한다.

---

## Task 4: Drawing Interaction

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 포인터 입력 테스트 추가**

Append to `ImageEditorWindowLayoutTests`:

```csharp
[Fact]
public void ImageEditorWindow_RecordsPointerInputAsImageCoordinates()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("ImageSurface_PointerPressed", code);
    Assert.Contains("ImageSurface_PointerMoved", code);
    Assert.Contains("ImageSurface_PointerReleased", code);
    Assert.Contains("MapPointerToImagePoint", code);
    Assert.Contains("_activePoints", code);
    Assert.Contains("_document.AddOperation", code);
    Assert.Contains("RedrawOperations", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_RecordsPointerInputAsImageCoordinates
```

예상 결과: 포인터 처리 메서드가 아직 없어 실패한다.

- [ ] **Step 3: 포인터 입력 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private bool _isDrawing;

private void ImageSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
{
    if (SourceImage.Source is null)
    {
        return;
    }

    _activePoints.Clear();
    _activePoints.Add(MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position));
    _isDrawing = true;
    ImageSurface.CapturePointer(e.Pointer);
    e.Handled = true;
}

private void ImageSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
{
    if (!_isDrawing)
    {
        return;
    }

    var point = MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position);
    if (_currentTool is ImageEditTool.Pen or ImageEditTool.Highlighter)
    {
        _activePoints.Add(point);
    }
    else if (_activePoints.Count == 1)
    {
        _activePoints.Add(point);
    }
    else
    {
        _activePoints[^1] = point;
    }

    RedrawOperations(previewPoints: _activePoints.ToArray());
    e.Handled = true;
}

private void ImageSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
{
    if (!_isDrawing)
    {
        return;
    }

    _isDrawing = false;
    ImageSurface.ReleasePointerCapture(e.Pointer);

    if (_activePoints.Count >= 2)
    {
        _document.AddOperation(CreateOperationFromActivePoints());
    }

    _activePoints.Clear();
    RedrawOperations();
    e.Handled = true;
}

private void ImageSurface_PointerCanceled(object sender, PointerRoutedEventArgs e)
{
    _isDrawing = false;
    _activePoints.Clear();
    ImageSurface.ReleasePointerCaptures();
    RedrawOperations();
}

private ImageEditPoint MapPointerToImagePoint(Windows.Foundation.Point point)
{
    var source = (BitmapImage)SourceImage.Source;
    var scaleX = source.PixelWidth / Math.Max(1d, ImageSurface.ActualWidth);
    var scaleY = source.PixelHeight / Math.Max(1d, ImageSurface.ActualHeight);
    return new ImageEditPoint(point.X * scaleX, point.Y * scaleY);
}

private ImageEditOperation CreateOperationFromActivePoints()
{
    return _currentTool switch
    {
        ImageEditTool.Rectangle => ImageEditOperation.CreateRectangle(_currentColor, ThicknessSlider.Value, _activePoints[0], _activePoints[^1]),
        ImageEditTool.Arrow => ImageEditOperation.CreateArrow(_currentColor, ThicknessSlider.Value, _activePoints[0], _activePoints[^1]),
        _ => ImageEditOperation.CreateStroke(_currentTool, _currentColor, ThicknessSlider.Value, _activePoints)
    };
}
```

- [ ] **Step 4: 화면 표시 보강**

`DrawingCanvas`에 배율이 적용된 미리보기 도형을 그리는 `RedrawOperations` 구현을 추가한다. 미리보기는 렌더러와 같은 작업 데이터를 사용하므로 저장 결과와 화면 주석이 같은 기준을 따른다.

```csharp
private void RedrawOperations(IReadOnlyList<ImageEditPoint>? previewPoints = null)
{
    DrawingCanvas.Children.Clear();

    foreach (var operation in _document.Operations)
    {
        DrawPreviewOperation(operation);
    }

    if (previewPoints is { Count: >= 2 })
    {
        DrawPreviewOperation(CreateOperationFromPoints(previewPoints));
    }
}

private ImageEditOperation CreateOperationFromPoints(IReadOnlyList<ImageEditPoint> points)
{
    return _currentTool switch
    {
        ImageEditTool.Rectangle => ImageEditOperation.CreateRectangle(_currentColor, ThicknessSlider.Value, points[0], points[^1]),
        ImageEditTool.Arrow => ImageEditOperation.CreateArrow(_currentColor, ThicknessSlider.Value, points[0], points[^1]),
        _ => ImageEditOperation.CreateStroke(_currentTool, _currentColor, ThicknessSlider.Value, points)
    };
}
```

작업자는 `DrawPreviewOperation`을 WinUI `Polyline`, `Rectangle`, `Line` 요소로 구현한다. 이 코드는 실시간 미리보기 전용이므로 창 코드에 둔다. 최종 PNG 내보내기의 기준 경로는 계속 `ImageEditRenderService`다.

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_RecordsPointerInputAsImageCoordinates
```

예상 결과: 포인터 입력 구조 테스트가 통과한다.

---

## Task 5: History Double Click Integration

**Files:**
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`
- Modify: `src/EzShot.App/Views/HistoryPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 더블 클릭 연결 테스트 추가**

Append to `ImageEditorWindowLayoutTests`:

```csharp
[Fact]
public void HistoryPage_OpensImageEditorOnDoubleClick()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

    Assert.Contains("HistoryListView_DoubleTapped", xaml);
    Assert.Contains("PreviewSurface_DoubleTapped", xaml);
    Assert.Contains("private async void HistoryListView_DoubleTapped", code);
    Assert.Contains("private async void PreviewSurface_DoubleTapped", code);
    Assert.Contains("await OpenSelectedItemInEditorAsync();", code);
    Assert.Contains("ImageEditorWindow.OpenOrActivateAsync(item)", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter HistoryPage_OpensImageEditorOnDoubleClick
```

예상 결과: 더블 클릭 이벤트가 없어 실패한다.

- [ ] **Step 3: XAML 이벤트 연결**

Modify `src/EzShot.App/Views/HistoryPage.xaml`:

```xml
<ListView
    x:Name="HistoryListView"
    SelectionMode="Extended"
    SelectionChanged="HistoryListView_SelectionChanged"
    DoubleTapped="HistoryListView_DoubleTapped">
```

그리고 `PreviewSurface`에 다음 이벤트를 추가한다.

```xml
DoubleTapped="PreviewSurface_DoubleTapped"
```

- [ ] **Step 4: 코드비하인드 연결**

Modify `src/EzShot.App/Views/HistoryPage.xaml.cs`:

```csharp
private async void HistoryListView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
{
    await OpenSelectedItemInEditorAsync();
}

private async void PreviewSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
{
    await OpenSelectedItemInEditorAsync();
}

private async Task OpenSelectedItemInEditorAsync()
{
    if (HistoryListView.SelectedItem is not ScreenshotHistoryItem item)
    {
        return;
    }

    await ImageEditorWindow.OpenOrActivateAsync(item);
}
```

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter HistoryPage_OpensImageEditorOnDoubleClick
```

예상 결과: 더블 클릭 연결 테스트가 통과한다.

---

## Task 6: Window Interaction Policy

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 창 숨김 정책 테스트 추가**

Append to `ImageEditorWindowLayoutTests`:

```csharp
[Fact]
public void CaptureAndRecordingHideImageEditorWindowDuringSensitiveOperations()
{
    var capturePageCode = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
    var recordingPageCode = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

    Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording();", capturePageCode);
    Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording();", capturePageCode);
    Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording();", recordingPageCode);
    Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording();", recordingPageCode);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureAndRecordingHideImageEditorWindowDuringSensitiveOperations
```

예상 결과: 캡처/녹화 페이지에 편집 창 숨김 호출이 없어 실패한다.

- [ ] **Step 3: 캡처 페이지에 숨김/복원 추가**

`CapturePage.xaml.cs`에서 기존 캡처 기록창 숨김/복원 패턴을 같은 방식으로 따른다.

```csharp
private bool _shouldRestoreImageEditorAfterCapture;

private void HideImageEditorForCapture()
{
    if (ImageEditorWindow.HideForCaptureOrRecording())
    {
        _shouldRestoreImageEditorAfterCapture = true;
    }
}

private void RestoreImageEditorAfterCapture()
{
    if (!_shouldRestoreImageEditorAfterCapture)
    {
        return;
    }

    ImageEditorWindow.RestoreAfterCaptureOrRecording();
    _shouldRestoreImageEditorAfterCapture = false;
}
```

영역 선택 또는 스크린샷 작업 직전에 `HideImageEditorForCapture()`를 호출하고, 캡처 기록창을 복원하는 같은 `finally` 블록에서 `RestoreImageEditorAfterCapture()`를 호출한다.

- [ ] **Step 4: 녹화 페이지에 숨김/복원 추가**

`RecordingPage.xaml.cs`에서 기존 캡처 기록창 녹화 정책을 같은 방식으로 따른다.

```csharp
private bool _shouldRestoreImageEditorAfterRecording;

private void HideImageEditorForRecording()
{
    if (ImageEditorWindow.HideForCaptureOrRecording())
    {
        _shouldRestoreImageEditorAfterRecording = true;
    }
}

private void RestoreImageEditorAfterRecording()
{
    if (!_shouldRestoreImageEditorAfterRecording)
    {
        return;
    }

    ImageEditorWindow.RestoreAfterCaptureOrRecording();
    _shouldRestoreImageEditorAfterRecording = false;
}
```

녹화 영역 선택 또는 녹화 시작 전에 숨김 메서드를 호출하고, 기존 녹화 정리 경로에서 복원한다.

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureAndRecordingHideImageEditorWindowDuringSensitiveOperations
```

예상 결과: 숨김 정책 테스트가 통과한다.

---

## Task 7: Keyboard Shortcuts and Save Picker Topmost Handling

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 단축키/저장창 정책 테스트 추가**

Append to `ImageEditorWindowLayoutTests`:

```csharp
[Fact]
public void ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("VirtualKey.Z", code);
    Assert.Contains("VirtualKey.Y", code);
    Assert.Contains("VirtualKey.C", code);
    Assert.Contains("VirtualKey.S", code);
    Assert.Contains("UndoButton_Click", code);
    Assert.Contains("RedoButton_Click", code);
    Assert.Contains("CopyEditButton_Click", code);
    Assert.Contains("SaveEditButton_Click", code);
    Assert.Contains("SuspendTopmostForModalDialog", code);
    Assert.Contains("await picker.PickSaveFileAsync();", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker
```

예상 결과: 단축키와 topmost suspend 구현이 부족해 실패한다.

- [ ] **Step 3: 단축키 처리 추가**

Update `EditorWindowRoot_KeyDown`:

```csharp
private async void EditorWindowRoot_KeyDown(object sender, KeyRoutedEventArgs e)
{
    if (e.Key == VirtualKey.Escape)
    {
        e.Handled = true;
        Close();
        return;
    }

    if (IsControlPressed() && e.Key == VirtualKey.Z)
    {
        e.Handled = true;
        Undo();
        return;
    }

    if (IsControlPressed() && e.Key == VirtualKey.Y)
    {
        e.Handled = true;
        Redo();
        return;
    }

    if (IsControlPressed() && e.Key == VirtualKey.C)
    {
        e.Handled = true;
        await CopyCurrentEditAsync();
        return;
    }

    if (IsControlPressed() && e.Key == VirtualKey.S)
    {
        e.Handled = true;
        await SaveCurrentEditAsync();
    }
}
```

Ctrl 감지는 `HistoryPage`에서 이미 사용하는 `GetAsyncKeyState` 패턴을 그대로 사용한다.

- [ ] **Step 4: 저장 picker topmost 처리 추가**

`CaptureHistoryDialog.SuspendTopmostForModalDialog()`와 같은 범위형 topmost 해제 메서드를 `ImageEditorWindow`에 추가한다. `PickSaveFileAsync()` 주변에서 다음처럼 사용한다.

```csharp
using (SuspendTopmostForModalDialog())
{
    file = await picker.PickSaveFileAsync();
}
```

저장 picker 취소 경로에서는 편집 창을 닫지 않고, 이후 topmost 상태를 복원한다.

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker
```

예상 결과: 단축키/저장창 정책 테스트가 통과한다.

---

## Task 8: 최종 검증과 Publish

**Files:**
- 이전 작업 검증 실패를 고치는 경우를 제외하면 새 기능 파일을 추가하지 않는다.

- [ ] **Step 1: Core tests 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

예상 결과: 모든 Core 테스트가 통과한다.

- [ ] **Step 2: Infrastructure tests 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

예상 결과: 모든 Infrastructure 테스트가 통과한다. Windows SDK 경로 접근 문제로 샌드박스에서 실패하면 같은 명령을 권한 상승으로 재실행한다.

- [ ] **Step 3: 앱 빌드**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
```

예상 결과: 경고 0개, 오류 0개.

- [ ] **Step 4: publish**

Run:

```powershell
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

예상 결과: `artifacts\publish\EzShot-win-x64\EzShot.App.exe`가 갱신된다.

- [ ] **Step 5: 수동 확인**

publish된 앱을 실행한다.

```powershell
Start-Process .\artifacts\publish\EzShot-win-x64\EzShot.App.exe
```

수동 확인 목록:

- 캡처 후 기록창이 열린다.
- 기록 목록 항목을 더블 클릭하면 편집 창이 열린다.
- 미리보기 이미지를 더블 클릭해도 편집 창이 열린다.
- 펜으로 선을 그린 뒤 `새 기록으로 적용`을 누르면 최신 기록으로 편집본이 추가된다.
- 원본 기록 항목은 유지된다.
- `Ctrl+Z`, `Ctrl+Y`, `Ctrl+C`, `Ctrl+S`, `Esc`가 동작한다.
- `Ctrl+S` 파일 저장 picker에서 취소해도 편집 창은 닫히지 않는다.
- 편집 창이 열린 상태에서 캡처/녹화를 시작하면 편집 창이 캡처 결과에 포함되지 않는다.
- 저장된 PNG는 원본 해상도를 유지한다.

- [ ] **Step 6: diff check**

Run:

```powershell
git diff --check
git status --short
```

예상 결과: 공백 오류가 없고, 변경 파일이 이번 기능 범위에 한정되어 있다.

## 자체 검토

- 요구사항 “캡처한 이미지를 더블 클릭하면 그림창”은 `HistoryPage_OpensImageEditorOnDoubleClick` 작업으로 반영된다.
- “간단한 편집”은 펜/형광펜/사각형/화살표/undo/redo/복사/저장/새 기록 적용으로 제한한다.
- 원본 기록 덮어쓰기는 제외해 데이터 손실 가능성을 줄인다.
- 편집 결과 렌더링은 미리보기 UI 캡처가 아니라 원본 PNG와 이미지 좌표 기반 작업을 합성하므로 표시 배율과 저장 결과가 분리된다.
- 캡처/녹화 시 편집 창을 숨겨 편집 창이 캡처 결과에 포함되는 문제를 막는다.
