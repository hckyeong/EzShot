# Capture Image Editor Full Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 캡처 기록 이미지를 더블 클릭하면 EzShot 내부 편집 창을 열고, 펜/형광펜/사각형/화살표/자르기/텍스트 편집 후 클립보드 복사 또는 PNG 저장을 할 수 있게 만든다.

**Architecture:** 편집 기능은 원본 PNG를 직접 수정하지 않고, 원본 이미지 좌표계에 편집 작업을 쌓는 문서 모델로 관리한다. WinUI 편집 창은 실시간 미리보기만 담당하고, 최종 저장/복사는 `System.Drawing` 기반 렌더러가 원본 PNG와 편집 작업을 합성해 새 PNG 바이트를 만든다. 외부 그래픽 라이브러리를 추가하지 않아 배포 용량 증가를 1MB 안팎으로 유지한다.

**Tech Stack:** WinUI 3, C#/.NET 8, `System.Drawing`, `SessionHistoryStore`, `ClipboardService`, `FileSavePicker`, xUnit 소스 구조 테스트

---

## 범위

포함 기능:

- 기록창 목록 또는 미리보기 이미지를 더블 클릭하면 편집 창 열기
- 펜: 자유선 그리기
- 형광펜: 반투명 자유선 그리기
- 사각형: 외곽선 사각형 그리기
- 화살표: 시작점에서 끝점으로 화살표 그리기
- 텍스트: 클릭 위치에 텍스트 입력 후 배치
- 자르기: 드래그한 영역을 최종 출력 영역으로 지정
- 색상 선택: 빨강, 노랑, 초록, 파랑, 흰색, 검정
- 선 두께 선택
- 텍스트 크기 선택
- 실행 취소/다시 실행
- 편집본을 새 캡처 기록으로 추가
- 편집본을 클립보드에 복사
- 편집본을 PNG 파일로 저장
- `Ctrl+Z`, `Ctrl+Y`, `Ctrl+C`, `Ctrl+S`, `Esc` 지원
- 캡처/녹화 수행 중 편집 창 자동 숨김 및 복원
- 저장 picker가 열릴 때 편집 창 topmost를 잠시 해제하고 picker 종료 후 복원
- publish 갱신

제외 기능:

- 모자이크/블러
- 브러시 질감
- 레이어 패널
- 회전
- 이미지 리사이즈
- 외부 그림판 연동
- 원본 기록 항목 덮어쓰기

## 권장 설계

내부 편집기는 “간단 주석 도구 + 자르기”로 제한한다. 원본 기록은 유지하고 편집 결과를 새 기록으로 추가한다. 사용자가 저장만 누르는 경우에는 새 기록 추가 없이 파일 저장만 수행한다. 클립보드 복사는 현재 편집 상태를 렌더링해 클립보드에 넣는다.

자르기는 별도 작업 목록에 넣지 않고 `ImageEditDocument.CropRect` 하나로 관리한다. 사용자가 자르기 영역을 다시 잡으면 기존 자르기 영역을 대체한다. 실행 취소 대상에는 포함하되, 렌더링 순서는 “원본 위에 주석 합성 후 CropRect로 잘라내기”로 고정한다.

텍스트는 별도 `ImageEditTextOperation`으로 분리하지 않고 `ImageEditOperation`의 `Text` 필드를 사용한다. 텍스트 작업은 위치 1개, 문자열, 색상, 글꼴 크기만 가진다. 글꼴은 앱 기본 폰트인 Noto Sans 계열을 우선하되, 렌더링 시 시스템에 없으면 `Segoe UI`로 fallback한다.

## 파일 구조

- Create: `src/EzShot.Core/ImageEditing/ImageEditTool.cs`
  - 편집 도구 enum.
- Create: `src/EzShot.Core/ImageEditing/ImageEditPoint.cs`
  - 원본 이미지 픽셀 좌표.
- Create: `src/EzShot.Core/ImageEditing/ImageEditRect.cs`
  - 자르기와 사각형 영역 계산용 불변 rect.
- Create: `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`
  - 펜/형광펜/사각형/화살표/텍스트 작업 데이터.
- Create: `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`
  - 작업 목록, 자르기 영역, undo/redo 관리.
- Create: `src/EzShot.App/Services/ImageEditRenderService.cs`
  - 편집 문서를 최종 PNG 바이트로 렌더링.
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml`
  - 독립 편집 창 UI.
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
  - 입력 처리, 미리보기, 저장/복사/기록 추가.
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`
  - 기록 목록/미리보기 더블 클릭 이벤트 연결.
- Modify: `src/EzShot.App/Views/HistoryPage.xaml.cs`
  - 선택 항목을 편집 창으로 전달.
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
  - 캡처 중 편집 창 숨김/복원.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - 녹화 중 편집 창 숨김/복원.
- Test: `tests/EzShot.Core.Tests/ImageEditing/ImageEditDocumentTests.cs`
  - 문서 모델, undo/redo, crop 상태 검증.
- Test: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
  - 편집 창 XAML/코드 구조, 히스토리 연동, 창 정책 검증.

---

## Task 1: Core Image Editing Model

**Files:**
- Create: `src/EzShot.Core/ImageEditing/ImageEditTool.cs`
- Create: `src/EzShot.Core/ImageEditing/ImageEditPoint.cs`
- Create: `src/EzShot.Core/ImageEditing/ImageEditRect.cs`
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
        var second = ImageEditOperation.CreateRectangle(
            "#00FF00",
            3,
            new ImageEditPoint(10, 10),
            new ImageEditPoint(20, 20));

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
        var operation = ImageEditOperation.CreateArrow(
            "#FFFFFF",
            5,
            new ImageEditPoint(10, 20),
            new ImageEditPoint(100, 120));

        document.AddOperation(operation);
        document.Undo();

        Assert.Empty(document.Operations);
        Assert.True(document.CanRedo);

        document.Redo();

        Assert.Single(document.Operations);
        Assert.Equal(operation, document.Operations[0]);
    }

    [Fact]
    public void SetCropRect_ReplacesCurrentCropAndSupportsUndo()
    {
        var document = new ImageEditDocument();
        var firstCrop = ImageEditRect.FromPoints(new ImageEditPoint(10, 20), new ImageEditPoint(110, 220));
        var secondCrop = ImageEditRect.FromPoints(new ImageEditPoint(30, 40), new ImageEditPoint(230, 240));

        document.SetCropRect(firstCrop);
        document.SetCropRect(secondCrop);

        Assert.Equal(secondCrop, document.CropRect);

        document.Undo();

        Assert.Equal(firstCrop, document.CropRect);
    }

    [Fact]
    public void CreateTextOperation_StoresTextPositionColorAndFontSize()
    {
        var operation = ImageEditOperation.CreateText(
            "메모",
            "#000000",
            24,
            new ImageEditPoint(50, 60));

        Assert.Equal(ImageEditTool.Text, operation.Tool);
        Assert.Equal("메모", operation.Text);
        Assert.Equal(24, operation.FontSize);
        Assert.Single(operation.Points);
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditDocumentTests
```

예상 결과: `EzShot.Core.ImageEditing` 네임스페이스와 타입이 없어 실패한다.

- [ ] **Step 3: 도구 enum 작성**

Create `src/EzShot.Core/ImageEditing/ImageEditTool.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public enum ImageEditTool
{
    Pen,
    Highlighter,
    Rectangle,
    Arrow,
    Crop,
    Text
}
```

- [ ] **Step 4: 좌표와 영역 모델 작성**

Create `src/EzShot.Core/ImageEditing/ImageEditPoint.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public readonly record struct ImageEditPoint(double X, double Y);
```

Create `src/EzShot.Core/ImageEditing/ImageEditRect.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public readonly record struct ImageEditRect(double X, double Y, double Width, double Height)
{
    public static ImageEditRect FromPoints(ImageEditPoint start, ImageEditPoint end)
    {
        var x = Math.Min(start.X, end.X);
        var y = Math.Min(start.Y, end.Y);
        var width = Math.Abs(end.X - start.X);
        var height = Math.Abs(end.Y - start.Y);

        if (width < 1 || height < 1)
        {
            throw new ArgumentException("편집 영역은 최소 1픽셀 이상이어야 합니다.");
        }

        return new ImageEditRect(x, y, width, height);
    }
}
```

- [ ] **Step 5: 편집 작업 모델 작성**

Create `src/EzShot.Core/ImageEditing/ImageEditOperation.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public sealed record ImageEditOperation(
    ImageEditTool Tool,
    string Color,
    double Thickness,
    IReadOnlyList<ImageEditPoint> Points,
    string? Text = null,
    double FontSize = 0)
{
    public static ImageEditOperation CreateStroke(
        ImageEditTool tool,
        string color,
        double thickness,
        IEnumerable<ImageEditPoint> points)
    {
        if (tool is not (ImageEditTool.Pen or ImageEditTool.Highlighter))
        {
            throw new ArgumentException("스트로크 작업은 펜 또는 형광펜 도구만 사용할 수 있습니다.", nameof(tool));
        }

        return Create(tool, color, thickness, points, null, 0);
    }

    public static ImageEditOperation CreateRectangle(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        return Create(ImageEditTool.Rectangle, color, thickness, new[] { start, end }, null, 0);
    }

    public static ImageEditOperation CreateArrow(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        return Create(ImageEditTool.Arrow, color, thickness, new[] { start, end }, null, 0);
    }

    public static ImageEditOperation CreateText(
        string text,
        string color,
        double fontSize,
        ImageEditPoint position)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("텍스트는 비어 있을 수 없습니다.", nameof(text));
        }

        if (fontSize < 8)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize), "텍스트 크기는 8 이상이어야 합니다.");
        }

        return Create(ImageEditTool.Text, color, 1, new[] { position }, text, fontSize);
    }

    private static ImageEditOperation Create(
        ImageEditTool tool,
        string color,
        double thickness,
        IEnumerable<ImageEditPoint> points,
        string? text,
        double fontSize)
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
        if (tool == ImageEditTool.Text)
        {
            if (pointList.Length != 1)
            {
                throw new ArgumentException("텍스트 작업에는 좌표 하나만 필요합니다.", nameof(points));
            }
        }
        else if (pointList.Length < 2)
        {
            throw new ArgumentException("편집 작업에는 최소 두 개의 좌표가 필요합니다.", nameof(points));
        }

        return new ImageEditOperation(tool, color, thickness, pointList, text, fontSize);
    }
}
```

- [ ] **Step 6: 문서 모델 작성**

Create `src/EzShot.Core/ImageEditing/ImageEditDocument.cs`:

```csharp
namespace EzShot.Core.ImageEditing;

public sealed class ImageEditDocument
{
    private readonly List<ImageEditOperation> _operations = new();
    private readonly Stack<ImageEditDocumentSnapshot> _undoStack = new();
    private readonly Stack<ImageEditDocumentSnapshot> _redoStack = new();

    public IReadOnlyList<ImageEditOperation> Operations => _operations;

    public ImageEditRect? CropRect { get; private set; }

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    public void AddOperation(ImageEditOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        SaveUndoSnapshot();
        _operations.Add(operation);
        _redoStack.Clear();
    }

    public void SetCropRect(ImageEditRect cropRect)
    {
        SaveUndoSnapshot();
        CropRect = cropRect;
        _redoStack.Clear();
    }

    public void ClearCropRect()
    {
        if (CropRect is null)
        {
            return;
        }

        SaveUndoSnapshot();
        CropRect = null;
        _redoStack.Clear();
    }

    public void Undo()
    {
        if (!CanUndo)
        {
            return;
        }

        _redoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_undoStack.Pop());
    }

    public void Redo()
    {
        if (!CanRedo)
        {
            return;
        }

        _undoStack.Push(CaptureSnapshot());
        RestoreSnapshot(_redoStack.Pop());
    }

    public void Clear()
    {
        SaveUndoSnapshot();
        _operations.Clear();
        CropRect = null;
        _redoStack.Clear();
    }

    private void SaveUndoSnapshot()
    {
        _undoStack.Push(CaptureSnapshot());
    }

    private ImageEditDocumentSnapshot CaptureSnapshot()
    {
        return new ImageEditDocumentSnapshot(_operations.ToArray(), CropRect);
    }

    private void RestoreSnapshot(ImageEditDocumentSnapshot snapshot)
    {
        _operations.Clear();
        _operations.AddRange(snapshot.Operations);
        CropRect = snapshot.CropRect;
    }

    private sealed record ImageEditDocumentSnapshot(
        IReadOnlyList<ImageEditOperation> Operations,
        ImageEditRect? CropRect);
}
```

- [ ] **Step 7: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditDocumentTests
```

예상 결과: `ImageEditDocumentTests`가 모두 통과한다.

---

## Task 2: PNG Render Service

**Files:**
- Create: `src/EzShot.App/Services/ImageEditRenderService.cs`
- Test: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 렌더러 구조 테스트 작성**

Create `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`:

```csharp
namespace EzShot.Core.Tests.App;

public sealed class ImageEditorWindowLayoutTests
{
    [Fact]
    public void ImageEditRenderService_RendersAnnotationsTextAndCrop()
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
        Assert.Contains("DrawText", code);
        Assert.Contains("CropBitmap", code);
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
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditRenderService_RendersAnnotationsTextAndCrop
```

예상 결과: `ImageEditRenderService.cs` 파일이 없어 실패한다.

- [ ] **Step 3: 렌더러 구현**

Create `src/EzShot.App/Services/ImageEditRenderService.cs`:

```csharp
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using EzShot.Core.ImageEditing;

namespace EzShot.App.Services;

public sealed class ImageEditRenderService
{
    private const string PrimaryTextFontFamily = "Noto Sans";
    private const string FallbackTextFontFamily = "Segoe UI";

    public byte[] RenderPng(byte[] sourcePngBytes, ImageEditDocument document)
    {
        ArgumentNullException.ThrowIfNull(sourcePngBytes);
        ArgumentNullException.ThrowIfNull(document);

        using var input = new MemoryStream(sourcePngBytes);
        using var source = new Bitmap(input);
        using var composed = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(composed))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.DrawImage(source, 0, 0, source.Width, source.Height);

            foreach (var operation in document.Operations)
            {
                DrawOperation(graphics, operation);
            }
        }

        using var finalBitmap = document.CropRect is { } cropRect
            ? CropBitmap(composed, cropRect)
            : new Bitmap(composed);
        using var outputStream = new MemoryStream();
        finalBitmap.Save(outputStream, ImageFormat.Png);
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
            case ImageEditTool.Text:
                DrawText(graphics, operation);
                break;
        }
    }

    private static void DrawStroke(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        graphics.DrawLines(pen, operation.Points.Select(ToPointF).ToArray());
    }

    private static void DrawRectangle(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        var rect = ImageEditRect.FromPoints(operation.Points[0], operation.Points[1]);
        graphics.DrawRectangle(pen, (float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height);
    }

    private static void DrawArrow(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        pen.CustomEndCap = new AdjustableArrowCap((float)(operation.Thickness * 2), (float)(operation.Thickness * 2));
        graphics.DrawLine(pen, ToPointF(operation.Points[0]), ToPointF(operation.Points[1]));
    }

    private static void DrawText(Graphics graphics, ImageEditOperation operation)
    {
        using var brush = new SolidBrush(ColorTranslator.FromHtml(operation.Color));
        using var font = CreateTextFont((float)operation.FontSize);
        graphics.DrawString(operation.Text ?? string.Empty, font, brush, ToPointF(operation.Points[0]));
    }

    private static Bitmap CropBitmap(Bitmap source, ImageEditRect cropRect)
    {
        var x = Math.Clamp((int)Math.Round(cropRect.X), 0, source.Width - 1);
        var y = Math.Clamp((int)Math.Round(cropRect.Y), 0, source.Height - 1);
        var width = Math.Clamp((int)Math.Round(cropRect.Width), 1, source.Width - x);
        var height = Math.Clamp((int)Math.Round(cropRect.Height), 1, source.Height - y);
        return source.Clone(new Rectangle(x, y, width, height), PixelFormat.Format32bppArgb);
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

    private static Font CreateTextFont(float size)
    {
        try
        {
            return new Font(PrimaryTextFontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch (ArgumentException)
        {
            return new Font(FallbackTextFontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
        }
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
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditRenderService_RendersAnnotationsTextAndCrop
```

예상 결과: 렌더러 구조 테스트가 통과한다.

---

## Task 3: Image Editor Window Layout

**Files:**
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml`
- Create: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 창 구조 테스트 추가**

Append to `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`:

```csharp
[Fact]
public void ImageEditorWindow_ContainsToolbarCanvasAndActions()
{
    var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("x:Class=\"EzShot.App.Views.ImageEditorWindow\"", xaml);
    Assert.Contains("x:Name=\"EditorWindowRoot\"", xaml);
    Assert.Contains("x:Name=\"WindowTitleBar\"", xaml);
    Assert.Contains("x:Name=\"ToolSelector\"", xaml);
    Assert.Contains("x:Name=\"ColorSelector\"", xaml);
    Assert.Contains("x:Name=\"ThicknessSlider\"", xaml);
    Assert.Contains("x:Name=\"TextSizeComboBox\"", xaml);
    Assert.Contains("x:Name=\"TextInputBox\"", xaml);
    Assert.Contains("x:Name=\"ImageSurface\"", xaml);
    Assert.Contains("x:Name=\"SourceImage\"", xaml);
    Assert.Contains("x:Name=\"DrawingCanvas\"", xaml);
    Assert.Contains("x:Name=\"CropOverlay\"", xaml);
    Assert.Contains("x:Name=\"ApplyEditButton\"", xaml);
    Assert.Contains("x:Name=\"CopyEditButton\"", xaml);
    Assert.Contains("x:Name=\"SaveEditButton\"", xaml);
    Assert.Contains("OpenOrActivateAsync", code);
    Assert.Contains("ApplyIntegratedTitleBar();", code);
    Assert.Contains("ImageEditDocument", code);
    Assert.Contains("ImageEditRenderService", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_ContainsToolbarCanvasAndActions
```

예상 결과: `ImageEditorWindow` 파일이 없어 실패한다.

- [ ] **Step 3: 편집 창 XAML 작성**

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
        KeyDown="EditorWindowRoot_KeyDown">
        <Grid.RowDefinitions>
            <RowDefinition Height="32" />
            <RowDefinition Height="Auto" />
            <RowDefinition Height="*" />
            <RowDefinition Height="Auto" />
        </Grid.RowDefinitions>

        <Grid x:Name="WindowTitleBar" Background="#202020" />

        <Grid Grid.Row="1" Padding="16,10" ColumnSpacing="10">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="140" />
                <ColumnDefinition Width="120" />
                <ColumnDefinition Width="180" />
                <ColumnDefinition Width="110" />
                <ColumnDefinition Width="*" />
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="Auto" />
            </Grid.ColumnDefinitions>

            <ComboBox x:Name="ToolSelector" SelectedIndex="0" SelectionChanged="ToolSelector_SelectionChanged">
                <ComboBoxItem Content="펜" Tag="Pen" />
                <ComboBoxItem Content="형광펜" Tag="Highlighter" />
                <ComboBoxItem Content="사각형" Tag="Rectangle" />
                <ComboBoxItem Content="화살표" Tag="Arrow" />
                <ComboBoxItem Content="자르기" Tag="Crop" />
                <ComboBoxItem Content="텍스트" Tag="Text" />
            </ComboBox>

            <ComboBox Grid.Column="1" x:Name="ColorSelector" SelectedIndex="0" SelectionChanged="ColorSelector_SelectionChanged">
                <ComboBoxItem Content="빨강" Tag="#E5484D" />
                <ComboBoxItem Content="노랑" Tag="#F5D90A" />
                <ComboBoxItem Content="초록" Tag="#30A46C" />
                <ComboBoxItem Content="파랑" Tag="#0090FF" />
                <ComboBoxItem Content="흰색" Tag="#FFFFFF" />
                <ComboBoxItem Content="검정" Tag="#000000" />
            </ComboBox>

            <Slider Grid.Column="2" x:Name="ThicknessSlider" Minimum="2" Maximum="20" Value="4" />

            <ComboBox Grid.Column="3" x:Name="TextSizeComboBox" SelectedIndex="2">
                <ComboBoxItem Content="16" />
                <ComboBoxItem Content="20" />
                <ComboBoxItem Content="24" />
                <ComboBoxItem Content="32" />
                <ComboBoxItem Content="48" />
            </ComboBox>

            <TextBox
                Grid.Column="4"
                x:Name="TextInputBox"
                PlaceholderText="텍스트"
                Visibility="Collapsed" />

            <Button Grid.Column="5" x:Name="UndoButton" Content="실행 취소" Click="UndoButton_Click" />
            <Button Grid.Column="6" x:Name="RedoButton" Content="다시 실행" Click="RedoButton_Click" />
        </Grid>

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
                    PointerCanceled="ImageSurface_PointerCanceled"
                    PointerMoved="ImageSurface_PointerMoved"
                    PointerPressed="ImageSurface_PointerPressed"
                    PointerReleased="ImageSurface_PointerReleased"
                    SizeChanged="ImageSurface_SizeChanged">
                    <Image x:Name="SourceImage" Stretch="Uniform" />
                    <Canvas x:Name="DrawingCanvas" Background="Transparent" />
                    <Rectangle
                        x:Name="CropOverlay"
                        Fill="Transparent"
                        Stroke="#FFFFFF"
                        StrokeDashArray="4,2"
                        StrokeThickness="2"
                        Visibility="Collapsed" />
                </Grid>
            </ScrollViewer>
        </Border>

        <Grid Grid.Row="3" Padding="24" ColumnSpacing="8">
            <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="Auto" />
                <ColumnDefinition Width="*" />
            </Grid.ColumnDefinitions>

            <Button x:Name="ApplyEditButton" MinWidth="140" Content="새 기록으로 적용" Click="ApplyEditButton_Click" />
            <Button Grid.Column="1" x:Name="CopyEditButton" MinWidth="120" Content="복사" Click="CopyEditButton_Click" />
            <Button Grid.Column="2" x:Name="SaveEditButton" MinWidth="120" Content="파일 저장" Click="SaveEditButton_Click" />
            <Button Grid.Column="3" x:Name="CloseEditButton" MinWidth="120" Content="닫기" Click="CloseEditButton_Click" />
            <TextBlock
                Grid.Column="4"
                x:Name="EditorStatusText"
                VerticalAlignment="Center"
                Foreground="#C8C8C8"
                TextWrapping="Wrap" />
        </Grid>
    </Grid>
</Window>
```

- [ ] **Step 4: 코드비하인드 뼈대 작성**

Create `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`:

```csharp
using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.Core.ImageEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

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
        Closed += ImageEditorWindow_Closed;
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
        CropOverlay.Visibility = Visibility.Collapsed;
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

    private void ImageEditorWindow_Closed(object sender, WindowEventArgs args)
    {
        Closed -= ImageEditorWindow_Closed;
        if (ReferenceEquals(_current, this))
        {
            _current = null;
            _isHiddenForCaptureOrRecording = false;
        }
    }
}
```

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_ContainsToolbarCanvasAndActions
```

예상 결과: 창 구조 테스트가 통과한다.

---

## Task 4: Drawing, Crop, and Text Interaction

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 입력 처리 테스트 추가**

Append to `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`:

```csharp
[Fact]
public void ImageEditorWindow_RecordsPointerInputForAllTools()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("ImageSurface_PointerPressed", code);
    Assert.Contains("ImageSurface_PointerMoved", code);
    Assert.Contains("ImageSurface_PointerReleased", code);
    Assert.Contains("MapPointerToImagePoint", code);
    Assert.Contains("CreateOperationFromActivePoints", code);
    Assert.Contains("ImageEditOperation.CreateStroke", code);
    Assert.Contains("ImageEditOperation.CreateRectangle", code);
    Assert.Contains("ImageEditOperation.CreateArrow", code);
    Assert.Contains("ImageEditOperation.CreateText", code);
    Assert.Contains("_document.SetCropRect", code);
    Assert.Contains("RedrawOperations", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_RecordsPointerInputForAllTools
```

예상 결과: 포인터 입력 처리 메서드가 없어 실패한다.

- [ ] **Step 3: 도구 선택 상태 처리 추가**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private void ToolSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
{
    if (ToolSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag)
    {
        _currentTool = Enum.Parse<ImageEditTool>(tag);
        TextInputBox.Visibility = _currentTool == ImageEditTool.Text
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
}

private void ColorSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
{
    if (ColorSelector.SelectedItem is ComboBoxItem item && item.Tag is string color)
    {
        _currentColor = color;
    }
}
```

- [ ] **Step 4: 이미지 좌표 변환 추가**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private ImageEditPoint MapPointerToImagePoint(Windows.Foundation.Point point)
{
    var source = (BitmapImage)SourceImage.Source;
    var scaleX = source.PixelWidth / Math.Max(1d, ImageSurface.ActualWidth);
    var scaleY = source.PixelHeight / Math.Max(1d, ImageSurface.ActualHeight);
    return new ImageEditPoint(point.X * scaleX, point.Y * scaleY);
}

private Windows.Foundation.Point MapImageToSurfacePoint(ImageEditPoint point)
{
    var source = (BitmapImage)SourceImage.Source;
    var scaleX = Math.Max(1d, ImageSurface.ActualWidth) / source.PixelWidth;
    var scaleY = Math.Max(1d, ImageSurface.ActualHeight) / source.PixelHeight;
    return new Windows.Foundation.Point(point.X * scaleX, point.Y * scaleY);
}
```

- [ ] **Step 5: 포인터 입력 처리 추가**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private bool _isDrawing;

private void ImageSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
{
    if (SourceImage.Source is null)
    {
        return;
    }

    var point = MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position);

    if (_currentTool == ImageEditTool.Text)
    {
        AddTextOperation(point);
        e.Handled = true;
        return;
    }

    _activePoints.Clear();
    _activePoints.Add(point);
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

    RedrawOperations(_activePoints.ToArray());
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
        if (_currentTool == ImageEditTool.Crop)
        {
            _document.SetCropRect(ImageEditRect.FromPoints(_activePoints[0], _activePoints[^1]));
        }
        else
        {
            _document.AddOperation(CreateOperationFromActivePoints());
        }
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
```

- [ ] **Step 6: 작업 생성 추가**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private ImageEditOperation CreateOperationFromActivePoints()
{
    return _currentTool switch
    {
        ImageEditTool.Rectangle => ImageEditOperation.CreateRectangle(_currentColor, ThicknessSlider.Value, _activePoints[0], _activePoints[^1]),
        ImageEditTool.Arrow => ImageEditOperation.CreateArrow(_currentColor, ThicknessSlider.Value, _activePoints[0], _activePoints[^1]),
        _ => ImageEditOperation.CreateStroke(_currentTool, _currentColor, ThicknessSlider.Value, _activePoints)
    };
}

private void AddTextOperation(ImageEditPoint point)
{
    if (string.IsNullOrWhiteSpace(TextInputBox.Text))
    {
        EditorStatusText.Text = "텍스트를 입력한 뒤 이미지 위를 클릭하세요.";
        return;
    }

    _document.AddOperation(ImageEditOperation.CreateText(
        TextInputBox.Text,
        _currentColor,
        GetSelectedTextSize(),
        point));
    RedrawOperations();
}

private double GetSelectedTextSize()
{
    if (TextSizeComboBox.SelectedItem is ComboBoxItem item
        && double.TryParse(item.Content?.ToString(), out var size))
    {
        return size;
    }

    return 24;
}
```

- [ ] **Step 7: 미리보기 다시 그리기 추가**

Implement `RedrawOperations` with WinUI shape elements:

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
        if (_currentTool == ImageEditTool.Crop)
        {
            DrawCropPreview(ImageEditRect.FromPoints(previewPoints[0], previewPoints[^1]));
        }
        else
        {
            DrawPreviewOperation(CreateOperationFromPreviewPoints(previewPoints));
        }
    }

    if (_document.CropRect is { } cropRect)
    {
        DrawCropPreview(cropRect);
    }
}
```

`DrawPreviewOperation` must use `Polyline` for pen/highlighter, `Rectangle` for rectangle, `Line` plus a simple arrow head polyline for arrow, and `TextBlock` for text. Use `MapImageToSurfacePoint` for coordinate conversion.

- [ ] **Step 8: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_RecordsPointerInputForAllTools
```

예상 결과: 입력 처리 테스트가 통과한다.

---

## Task 5: History Double Click Integration

**Files:**
- Modify: `src/EzShot.App/Views/HistoryPage.xaml`
- Modify: `src/EzShot.App/Views/HistoryPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 더블 클릭 연결 테스트 추가**

Append to `ImageEditorWindowLayoutTests.cs`:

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

예상 결과: 더블 클릭 이벤트 연결이 없어 실패한다.

- [ ] **Step 3: XAML 이벤트 연결**

Modify `src/EzShot.App/Views/HistoryPage.xaml`:

```xml
<ListView
    x:Name="HistoryListView"
    SelectionMode="Extended"
    SelectionChanged="HistoryListView_SelectionChanged"
    DoubleTapped="HistoryListView_DoubleTapped">
```

Add to `PreviewSurface`:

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

## Task 6: Apply, Clipboard Copy, Save

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 출력 동작 테스트 추가**

Append to `ImageEditorWindowLayoutTests.cs`:

```csharp
[Fact]
public void ImageEditorWindow_AppliesCopiesAndSavesRenderedPng()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("ApplyEditButton_Click", code);
    Assert.Contains("CopyEditButton_Click", code);
    Assert.Contains("SaveEditButton_Click", code);
    Assert.Contains("RenderCurrentPng", code);
    Assert.Contains("AppServices.History.Add", code);
    Assert.Contains("AppServices.Clipboard.CopyPngAsync", code);
    Assert.Contains("FileSavePicker", code);
    Assert.Contains("FileIO.WriteBytesAsync", code);
    Assert.Contains("OpenSavedFolder", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_AppliesCopiesAndSavesRenderedPng
```

예상 결과: 적용/복사/저장 메서드가 없어 실패한다.

- [ ] **Step 3: 공통 렌더링 메서드 추가**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private byte[] RenderCurrentPng()
{
    return _renderService.RenderPng(_sourceItem.PngBytes, _document);
}
```

- [ ] **Step 4: 새 기록 적용 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private async void ApplyEditButton_Click(object sender, RoutedEventArgs e)
{
    var pngBytes = RenderCurrentPng();
    var copied = await AppServices.Clipboard.CopyPngAsync(pngBytes);
    AppServices.History.Add(ScreenshotHistoryItem.Create(
        $"{_sourceItem.CaptureMode} 편집본",
        pngBytes,
        copied,
        DateTimeOffset.Now));
    EditorStatusText.Text = "편집본을 새 기록으로 추가했습니다.";
}
```

- [ ] **Step 5: 클립보드 복사 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private async void CopyEditButton_Click(object sender, RoutedEventArgs e)
{
    await CopyCurrentEditAsync();
}

private async Task CopyCurrentEditAsync()
{
    var copied = await AppServices.Clipboard.CopyPngAsync(RenderCurrentPng());
    EditorStatusText.Text = copied
        ? "편집본을 클립보드에 복사했습니다."
        : "클립보드 복사에 실패했습니다.";
}
```

- [ ] **Step 6: 파일 저장 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private async void SaveEditButton_Click(object sender, RoutedEventArgs e)
{
    await SaveCurrentEditAsync();
}

private async Task SaveCurrentEditAsync()
{
    var picker = new FileSavePicker
    {
        SuggestedStartLocation = PickerLocationId.PicturesLibrary,
        SuggestedFileName = $"EzShot_Edit_{DateTimeOffset.Now:yyyyMMdd_HHmmss}"
    };
    picker.FileTypeChoices.Add("PNG 이미지", new List<string> { ".png" });
    InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

    StorageFile? file;
    using (SuspendTopmostForModalDialog())
    {
        file = await picker.PickSaveFileAsync();
    }

    if (file is null)
    {
        EditorStatusText.Text = "저장이 취소되었습니다.";
        return;
    }

    await FileIO.WriteBytesAsync(file, RenderCurrentPng());
    EditorStatusText.Text = $"{file.Name} 저장이 완료되었습니다.";
    OpenSavedFolder(file.Path);
}
```

- [ ] **Step 7: 저장 폴더 열기 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private void OpenSavedFolder(string outputPath)
{
    var directory = Path.GetDirectoryName(outputPath);
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
    {
        return;
    }

    Process.Start(new ProcessStartInfo
    {
        FileName = directory,
        UseShellExecute = true
    });
}
```

- [ ] **Step 8: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_AppliesCopiesAndSavesRenderedPng
```

예상 결과: 출력 동작 테스트가 통과한다.

---

## Task 7: Keyboard Shortcuts and Topmost Handling

**Files:**
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 단축키/topmost 테스트 추가**

Append to `ImageEditorWindowLayoutTests.cs`:

```csharp
[Fact]
public void ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

    Assert.Contains("VirtualKey.Z", code);
    Assert.Contains("VirtualKey.Y", code);
    Assert.Contains("VirtualKey.C", code);
    Assert.Contains("VirtualKey.S", code);
    Assert.Contains("VirtualKey.Escape", code);
    Assert.Contains("GetAsyncKeyState", code);
    Assert.Contains("UndoButton_Click", code);
    Assert.Contains("RedoButton_Click", code);
    Assert.Contains("SuspendTopmostForModalDialog", code);
    Assert.Contains("RestoreTopmostAfterModalDialog", code);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker
```

예상 결과: 단축키와 topmost 처리 코드가 없어 실패한다.

- [ ] **Step 3: Undo/Redo 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private void UndoButton_Click(object sender, RoutedEventArgs e)
{
    Undo();
}

private void RedoButton_Click(object sender, RoutedEventArgs e)
{
    Redo();
}

private void Undo()
{
    _document.Undo();
    RedrawOperations();
}

private void Redo()
{
    _document.Redo();
    RedrawOperations();
}
```

- [ ] **Step 4: 키보드 처리 구현**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
private const int KeyStatePressed = 0x8000;
private const int VirtualKeyControl = 0x11;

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

private static bool IsControlPressed()
{
    return (GetAsyncKeyState(VirtualKeyControl) & KeyStatePressed) != 0;
}
```

- [ ] **Step 5: topmost suspend 구현**

Add the same Win32 topmost pattern used by `CaptureHistoryDialog`:

```csharp
private const nint HwndNotopmost = -2;
private const nint HwndTopmost = -1;
private const uint SwpNoActivate = 0x0010;
private const uint SwpNoMove = 0x0002;
private const uint SwpNoSize = 0x0001;
private readonly nint _hwnd;
private bool _isClosed;

public IDisposable SuspendTopmostForModalDialog()
{
    ClearWindowTopmost();
    return new TopmostRestoreScope(this);
}

private void KeepWindowTopmost()
{
    TrySetWindowTopmost(HwndTopmost);
}

private void ClearWindowTopmost()
{
    TrySetWindowTopmost(HwndNotopmost);
}

private void RestoreTopmostAfterModalDialog()
{
    if (!_isClosed)
    {
        KeepWindowTopmost();
    }
}
```

Initialize `_hwnd = WindowNative.GetWindowHandle(this);` in the constructor and call `KeepWindowTopmost()` after activation.

- [ ] **Step 6: P/Invoke 선언 추가**

Modify `ImageEditorWindow.xaml.cs`:

```csharp
[DllImport("user32.dll")]
private static extern short GetAsyncKeyState(int virtualKey);

[DllImport("user32.dll", SetLastError = true)]
private static extern bool SetWindowPos(
    nint hwnd,
    nint hwndInsertAfter,
    int x,
    int y,
    int cx,
    int cy,
    uint flags);
```

- [ ] **Step 7: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker
```

예상 결과: 단축키/topmost 테스트가 통과한다.

---

## Task 8: Capture and Recording Window Policy

**Files:**
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

- [ ] **Step 1: 캡처/녹화 숨김 정책 테스트 추가**

Append to `ImageEditorWindowLayoutTests.cs`:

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

- [ ] **Step 3: 캡처 페이지 정책 추가**

Modify `src/EzShot.App/Views/CapturePage.xaml.cs`:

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

Call `HideImageEditorForCapture()` before selection/capture work and call `RestoreImageEditorAfterCapture()` in the existing `finally` cleanup path.

- [ ] **Step 4: 녹화 페이지 정책 추가**

Modify `src/EzShot.App/Views/RecordingPage.xaml.cs`:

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

Call `HideImageEditorForRecording()` before region selection or recording start and restore in the existing recording cleanup path.

- [ ] **Step 5: 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureAndRecordingHideImageEditorWindowDuringSensitiveOperations
```

예상 결과: 캡처/녹화 숨김 정책 테스트가 통과한다.

---

## Task 9: Final Verification and Publish

**Files:**
- No new feature files unless a previous task fails verification.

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

Run:

```powershell
Start-Process .\artifacts\publish\EzShot-win-x64\EzShot.App.exe
```

수동 확인 목록:

- 캡처 후 기록창이 열린다.
- 기록 목록 항목을 더블 클릭하면 편집 창이 열린다.
- 미리보기 이미지를 더블 클릭해도 편집 창이 열린다.
- 펜으로 자유선을 그릴 수 있다.
- 형광펜은 반투명하게 표시된다.
- 사각형은 외곽선만 그려진다.
- 화살표는 방향이 보인다.
- 텍스트 입력 후 이미지 위를 클릭하면 텍스트가 배치된다.
- 자르기 영역을 지정하면 저장/복사 결과가 해당 영역만 출력된다.
- `새 기록으로 적용`을 누르면 편집본이 최신 기록으로 추가된다.
- 원본 기록 항목은 유지된다.
- `Ctrl+Z`, `Ctrl+Y`, `Ctrl+C`, `Ctrl+S`, `Esc`가 동작한다.
- `Ctrl+S` 파일 저장 picker에서 취소해도 편집 창은 닫히지 않는다.
- 편집 창이 열린 상태에서 캡처/녹화를 시작하면 편집 창이 캡처/녹화 결과에 포함되지 않는다.
- 저장된 PNG는 자르기를 하지 않은 경우 원본 해상도를 유지한다.
- 자르기를 한 경우 저장된 PNG 해상도는 자르기 영역 크기와 일치한다.

- [ ] **Step 6: diff check**

Run:

```powershell
git diff --check
git status --short
```

예상 결과: 공백 오류가 없고, 변경 파일이 이번 기능 범위에 한정되어 있다.

## 자체 검토

- 펜, 형광펜, 사각형, 화살표는 `ImageEditOperation`과 Task 4에서 처리된다.
- 텍스트는 `CreateText`와 텍스트 입력 UI로 처리된다.
- 자르기는 `ImageEditDocument.CropRect`와 `ImageEditRenderService.CropBitmap`으로 처리된다.
- 클립보드 복사와 파일 저장은 Task 6에서 처리된다.
- 기록 더블 클릭 진입은 Task 5에서 처리된다.
- 캡처/녹화 중 편집 창이 결과물에 포함되는 문제는 Task 8에서 막는다.
- 외부 라이브러리를 추가하지 않아 배포 용량 증가가 작다.
