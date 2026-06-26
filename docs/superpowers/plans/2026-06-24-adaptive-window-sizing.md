# 해상도 기반 창 크기 자동 조정 구현 계획

> **For gksru:** 필수 서브스킬: `superpowers:executing-plans`

## 목표

현재 `2560x1440` 환경에서 보기 좋은 창 크기를 기준값으로 삼고, 실행 중인 모니터의 작업 영역 해상도에 맞춰 메인창, 캡처 결과/편집창, 녹화 저장창, 저장 진행창의 초기 크기를 자동 계산한다.

현재 기준 크기는 다음 값으로 확정한다.

| 창 | 2560x1440 기준 크기 |
| --- | ---: |
| 메인창 | 540 x 435 |
| 캡처 결과/편집창 | 1120 x 760 |
| 녹화 저장창 | 1200 x 620 |
| 저장 진행창 | 440 x 180 |

## 원인 정리

현재 창 크기는 `AppWindow.Resize(new SizeInt32(...))` 또는 `InitialWindowSize` 상수로 고정되어 있다. Windows App SDK/WinUI 창 크기는 실제 화면 픽셀, DPI 배율, 작업 영역 크기의 영향을 받기 때문에 `2560x1440`에서 맞춘 고정값은 `3560x2160` 또는 `3840x2160` 같은 고해상도 환경에서 상대적으로 작거나, 반대로 낮은 해상도에서 공간을 비효율적으로 차지할 수 있다.

## 크기 계산 규칙

기준 작업 영역은 `2560 x 1440`으로 둔다.

실행 시점에는 현재 창이 표시될 모니터의 작업 영역을 읽고, 아래 비율을 사용한다.

```text
scaleX = 현재 작업 영역 너비 / 2560
scaleY = 현재 작업 영역 높이 / 1440
scale = min(scaleX, scaleY)
```

가로와 세로 중 더 작은 비율을 사용해야 창이 모니터 밖으로 커지지 않는다.

소수점 반올림은 `.5`가 내려가는 문제를 피하기 위해 `MidpointRounding.AwayFromZero`로 통일한다.

작업 표시줄과 창 테두리 여유를 위해 작업 영역에서 가로/세로 각각 `80px`을 뺀 값을 최대 크기로 둔다.

낮은 해상도에서 사용성이 무너지지 않도록 창별 최소 크기를 둔다. 단, 작업 영역 최대 크기가 최소 크기보다 작으면 작업 영역 최대 크기를 우선한다.

| 창 | 최소 크기 |
| --- | ---: |
| 메인창 | 540 x 435 |
| 캡처 결과/편집창 | 1000 x 680 |
| 녹화 저장창 | 1040 x 560 |
| 저장 진행창 | 440 x 180 |

## 예상 계산 결과

### 3560x2160 환경

```text
scaleX = 3560 / 2560 = 1.390625
scaleY = 2160 / 1440 = 1.5
scale = 1.390625
```

| 창 | 계산 결과 |
| --- | ---: |
| 메인창 | 751 x 605 |
| 캡처 결과/편집창 | 1558 x 1057 |
| 녹화 저장창 | 1669 x 862 |
| 저장 진행창 | 612 x 250 |

### 3840x2160 환경

```text
scaleX = 3840 / 2560 = 1.5
scaleY = 2160 / 1440 = 1.5
scale = 1.5
```

| 창 | 계산 결과 |
| --- | ---: |
| 메인창 | 810 x 653 |
| 캡처 결과/편집창 | 1680 x 1140 |
| 녹화 저장창 | 1800 x 930 |
| 저장 진행창 | 660 x 270 |

### 1920x1080 환경

```text
scaleX = 1920 / 2560 = 0.75
scaleY = 1080 / 1440 = 0.75
scale = 0.75
```

| 창 | 계산 결과 |
| --- | ---: |
| 메인창 | 540 x 435 |
| 캡처 결과/편집창 | 1000 x 680 |
| 녹화 저장창 | 1040 x 560 |
| 저장 진행창 | 440 x 180 |

## 구현 계획

### 1. 크기 계산 로직을 Core에 추가

파일을 추가한다.

`src/EzShot.Core/Windowing/WindowWorkArea.cs`

```csharp
namespace EzShot.Core.Windowing;

public readonly record struct WindowWorkArea
{
    public WindowWorkArea(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "작업 영역 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "작업 영역 높이는 0보다 커야 합니다.");
        }

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }
}
```

`src/EzShot.Core/Windowing/WindowPixelSize.cs`

```csharp
namespace EzShot.Core.Windowing;

public readonly record struct WindowPixelSize
{
    public WindowPixelSize(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "창 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "창 높이는 0보다 커야 합니다.");
        }

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }
}
```

`src/EzShot.Core/Windowing/AdaptiveWindowSizeCalculator.cs`

```csharp
namespace EzShot.Core.Windowing;

public static class AdaptiveWindowSizeCalculator
{
    private const double BaselineWorkAreaWidth = 2560d;
    private const double BaselineWorkAreaHeight = 1440d;
    private const int WorkAreaMargin = 80;

    private static readonly WindowPixelSize MainBaselineSize = new(540, 435);
    private static readonly WindowPixelSize ImageEditorBaselineSize = new(1120, 760);
    private static readonly WindowPixelSize RecordingSaveBaselineSize = new(1200, 620);
    private static readonly WindowPixelSize RecordingSaveProgressBaselineSize = new(440, 180);

    private static readonly WindowPixelSize MainMinimumSize = new(540, 435);
    private static readonly WindowPixelSize ImageEditorMinimumSize = new(1000, 680);
    private static readonly WindowPixelSize RecordingSaveMinimumSize = new(1040, 560);
    private static readonly WindowPixelSize RecordingSaveProgressMinimumSize = new(440, 180);

    public static WindowPixelSize CalculateMainWindowSize(WindowWorkArea workArea)
    {
        return CalculateAdaptiveSize(workArea, MainBaselineSize, MainMinimumSize);
    }

    public static WindowPixelSize CalculateImageEditorWindowSize(WindowWorkArea workArea)
    {
        return CalculateAdaptiveSize(workArea, ImageEditorBaselineSize, ImageEditorMinimumSize);
    }

    public static WindowPixelSize CalculateRecordingSaveWindowSize(WindowWorkArea workArea)
    {
        return CalculateAdaptiveSize(workArea, RecordingSaveBaselineSize, RecordingSaveMinimumSize);
    }

    public static WindowPixelSize CalculateRecordingSaveProgressWindowSize(WindowWorkArea workArea)
    {
        return CalculateAdaptiveSize(workArea, RecordingSaveProgressBaselineSize, RecordingSaveProgressMinimumSize);
    }

    private static WindowPixelSize CalculateAdaptiveSize(
        WindowWorkArea workArea,
        WindowPixelSize baselineSize,
        WindowPixelSize minimumSize)
    {
        var scale = Math.Min(workArea.Width / BaselineWorkAreaWidth, workArea.Height / BaselineWorkAreaHeight);

        var preferredWidth = ScaleLength(baselineSize.Width, scale);
        var preferredHeight = ScaleLength(baselineSize.Height, scale);
        var maximumWidth = Math.Max(1, workArea.Width - WorkAreaMargin);
        var maximumHeight = Math.Max(1, workArea.Height - WorkAreaMargin);

        return new WindowPixelSize(
            ClampWithMaximumPriority(preferredWidth, minimumSize.Width, maximumWidth),
            ClampWithMaximumPriority(preferredHeight, minimumSize.Height, maximumHeight));
    }

    private static int ScaleLength(int baselineLength, double scale)
    {
        return (int)Math.Round(baselineLength * scale, MidpointRounding.AwayFromZero);
    }

    private static int ClampWithMaximumPriority(int value, int minimum, int maximum)
    {
        if (maximum < minimum)
        {
            return maximum;
        }

        return Math.Clamp(value, minimum, maximum);
    }
}
```

### 2. Core 단위 테스트 추가

파일을 추가한다.

`tests/EzShot.Core.Tests/Windowing/AdaptiveWindowSizeCalculatorTests.cs`

테스트 항목:

1. `CalculateMainWindowSize`가 `2560x1440`에서 `540x435`를 반환한다.
2. `CalculateImageEditorWindowSize`가 `2560x1440`에서 `1120x760`을 반환한다.
3. `CalculateRecordingSaveWindowSize`가 `2560x1440`에서 `1200x620`을 반환한다.
4. `CalculateRecordingSaveProgressWindowSize`가 `2560x1440`에서 `440x180`을 반환한다.
5. `3560x2160`에서 각각 `751x605`, `1558x1057`, `1669x862`, `612x250`을 반환한다.
6. `3840x2160`에서 각각 `810x653`, `1680x1140`, `1800x930`, `660x270`을 반환한다.
7. `1920x1080`에서 최소 크기 규칙이 적용되어 각각 `540x435`, `1000x680`, `1040x560`, `440x180`을 반환한다.
8. `1024x720`에서 작업 영역 최대 크기 우선 규칙이 적용되어 캡처 결과/편집창이 `944x640`을 반환한다.
9. `WindowWorkArea`와 `WindowPixelSize`는 0 이하 값에서 `ArgumentOutOfRangeException`을 던진다.

### 3. App 전용 창 크기 정책 추가

파일을 추가한다.

`src/EzShot.App/Services/WindowSizingPolicy.cs`

```csharp
using EzShot.Core.Windowing;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace EzShot.App.Services;

public static class WindowSizingPolicy
{
    public static SizeInt32 GetMainWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateMainWindowSize(GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetImageEditorWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateImageEditorWindowSize(GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetRecordingSaveWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateRecordingSaveWindowSize(GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetRecordingSaveProgressWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateRecordingSaveProgressWindowSize(GetWorkArea(appWindow)));
    }

    private static WindowWorkArea GetWorkArea(AppWindow appWindow)
    {
        var displayArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var workArea = displayArea.WorkArea;
        return new WindowWorkArea(workArea.Width, workArea.Height);
    }

    private static SizeInt32 ToSizeInt32(WindowPixelSize size)
    {
        return new SizeInt32(size.Width, size.Height);
    }
}
```

### 4. 메인창 초기 크기 교체

파일을 수정한다.

`src/EzShot.App/MainWindow.xaml.cs`

수정 내용:

1. `private static readonly SizeInt32 InitialWindowSize = new SizeInt32(540, 435);`를 삭제한다.
2. `using EzShot.App.Services;`가 없다면 추가한다.
3. 생성자에서 `AppWindow.Resize(InitialWindowSize);`를 아래 코드로 교체한다.

```csharp
AppWindow.Resize(WindowSizingPolicy.GetMainWindowSize(AppWindow));
```

### 5. 캡처 결과/편집창 초기 크기 교체

파일을 수정한다.

`src/EzShot.App/Views/ImageEditorWindow.xaml.cs`

수정 내용:

1. `private static readonly SizeInt32 InitialWindowSize = new(1120, 760);`를 삭제한다.
2. `using EzShot.App.Services;`가 없다면 추가한다.
3. 생성자에서 `AppWindow.Resize(InitialWindowSize);`를 아래 코드로 교체한다.

```csharp
AppWindow.Resize(WindowSizingPolicy.GetImageEditorWindowSize(AppWindow));
```

이미지 크기에 따라 창을 직접 키우는 로직은 추가하지 않는다. 사용자의 요구는 창 크기에 이미지를 맞추는 방식이므로, 창 크기 계산은 모니터 작업 영역만 기준으로 한다.

### 6. 녹화 저장창 초기 크기와 위치 복구 로직 교체

파일을 수정한다.

`src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`

수정 내용:

1. `private static readonly SizeInt32 InitialWindowSize = new SizeInt32(1200, 620);`를 삭제한다.
2. `using EzShot.App.Services;`가 없다면 추가한다.
3. 생성자에서 아래 순서로 크기와 위치 복구를 수행한다.

```csharp
var initialWindowSize = WindowSizingPolicy.GetRecordingSaveWindowSize(AppWindow);
AppWindow.Resize(initialWindowSize);
RestoreLastClosedPosition(initialWindowSize);
```

4. `RestoreLastClosedPosition()` 시그니처를 아래처럼 바꾼다.

```csharp
private void RestoreLastClosedPosition(SizeInt32 initialWindowSize)
```

5. 내부의 `MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, InitialWindowSize);`를 아래 코드로 교체한다.

```csharp
MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, initialWindowSize);
```

### 7. 저장 진행창 초기 크기 교체

파일을 수정한다.

`src/EzShot.App/Views/RecordingSaveProgressWindow.xaml.cs`

수정 내용:

1. `private static readonly SizeInt32 InitialWindowSize = new SizeInt32(440, 180);`를 삭제한다.
2. `using EzShot.App.Services;`가 없다면 추가한다.
3. 생성자에서 `AppWindow.Resize(InitialWindowSize);`를 아래 코드로 교체한다.

```csharp
AppWindow.Resize(WindowSizingPolicy.GetRecordingSaveProgressWindowSize(AppWindow));
```

### 8. 기존 문자열 기반 레이아웃 테스트 갱신

파일을 수정한다.

`tests/EzShot.Core.Tests/App/MainWindowLayoutTests.cs`

검증 내용을 아래 기준으로 교체한다.

1. `WindowSizingPolicy.GetMainWindowSize(AppWindow)` 호출이 존재한다.
2. `new SizeInt32(540, 435)`가 존재하지 않는다.
3. `InitialWindowSize`가 존재하지 않는다.

`tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

검증 내용을 아래 기준으로 교체한다.

1. `WindowSizingPolicy.GetImageEditorWindowSize(AppWindow)` 호출이 존재한다.
2. `new(1120, 760)`가 존재하지 않는다.
3. `InitialWindowSize`가 존재하지 않는다.
4. 이미지 크기를 기준으로 `AppWindow.Resize(new SizeInt32(...))`를 호출하지 않는다.

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

검증 내용을 아래 기준으로 교체한다.

1. `RecordingSaveDialog.xaml.cs`에 `WindowSizingPolicy.GetRecordingSaveWindowSize(AppWindow)`가 존재한다.
2. `AppWindow.Resize(initialWindowSize);`가 존재한다.
3. `RestoreLastClosedPosition(initialWindowSize);`가 존재한다.
4. `MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, initialWindowSize);`가 존재한다.
5. `RecordingSaveProgressWindow.xaml.cs`에 `WindowSizingPolicy.GetRecordingSaveProgressWindowSize(AppWindow)`가 존재한다.

### 9. 빌드와 테스트

아래 명령을 실행한다.

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build src\EzShot.App\EzShot.App.csproj
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

### 10. 수동 확인

수동 확인 항목:

1. `2560x1440` 환경에서 메인창이 기존과 같은 `540x435` 수준으로 열린다.
2. `3560x2160` 환경에서 메인창이 약 `751x605` 크기로 열린다.
3. `3560x2160` 환경에서 캡처 결과/편집창이 약 `1558x1057` 크기로 열린다.
4. `3560x2160` 환경에서 녹화 저장창이 약 `1669x862` 크기로 열린다.
5. `3560x2160` 환경에서 저장 진행창이 약 `612x250` 크기로 열린다.
6. 작업 표시줄이 있는 모니터에서도 창이 화면 밖으로 나가지 않는다.
7. 저장창과 기록창의 마지막 위치 복구가 기존처럼 유지된다.
8. 캡처 결과/편집창은 이미지 원본 크기로 창을 키우지 않고, 창 내부에서 이미지가 맞춰져 보인다.

## 리스크와 대응

1. `DisplayArea.GetFromWindowId`가 창 생성 직후 주 모니터 작업 영역을 반환할 수 있다.
   - 대응: 현재 창이 생성되는 모니터 기준의 초기 크기가 필요하므로 `DisplayAreaFallback.Primary`를 사용한다. 이후 사용자가 창을 이동한 뒤 다음 실행 위치 복구 로직은 기존 위치 저장 로직을 유지한다.

2. 낮은 해상도에서 최소 크기가 작업 영역보다 클 수 있다.
   - 대응: 최대 크기 우선 클램프를 사용해 작업 영역보다 큰 창을 만들지 않는다.

3. 문자열 기반 App 테스트가 구현 세부사항에 민감하다.
   - 대응: 순수 계산 로직은 Core 단위 테스트로 검증하고, App 테스트는 실제 WinUI 타입을 직접 실행하지 않고 호출 구조만 확인한다.

## 완료 기준

1. 모든 고정 초기 창 크기 상수가 제거된다.
2. 창 크기 계산은 `AdaptiveWindowSizeCalculator` 한 곳에서 수행된다.
3. `2560x1440`, `3560x2160`, `3840x2160`, `1920x1080` 기준 테스트가 통과한다.
4. `dotnet test`, `dotnet build`, `dotnet publish`가 통과한다.
5. 퍼블리시된 `EzShot.App.exe`가 생성된다.
