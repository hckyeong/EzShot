# Editor Escape Selection Popups Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 편집창에서 도구/색상/선 굵기/폰트 크기 선택창이 활성화된 상태로 `Esc`를 누르면 편집창을 닫지 않고 선택창만 닫도록 한다.

**Architecture:** `ImageEditorWindow`의 루트 키 핸들러는 handled 이벤트까지 받기 때문에 ComboBox가 `Esc`를 처리해도 창 닫기 분기로 이어질 수 있다. 루트 `Esc` 처리 초반에 편집 도구 ComboBox 드롭다운 상태를 먼저 닫고, ComboBox 내부에서 이미 처리된 `Esc` 이벤트도 창 닫기로 전파되지 않게 소비한다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, xUnit 문자열 기반 회귀 테스트

---

## 범위

포함:
- 편집 도구 선택 ComboBox가 열린 상태에서 `Esc`를 누르면 해당 선택창만 닫는다.
- ComboBox가 이미 `Esc`를 처리한 뒤 루트 핸들러가 같은 이벤트를 받아도 편집창을 닫지 않는다.
- 선택창 취소 후에는 편집 루트로 포커스를 돌려 다음 키보드 단축키가 안정적으로 동작하게 한다.
- 자르기 모드 `Esc`, 텍스트 입력 `Esc`, 기본 상태 `Esc` 창 닫기 동작은 유지한다.

제외:
- 도구 UI 재배치
- ComboBox를 다른 컨트롤로 교체
- 편집 도구 기능 변경

## 대상 파일

- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

## 현재 원인

`IntegratedResultRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorWindowRoot_KeyDown), true);`는 이미 처리된 키 이벤트도 루트에서 다시 받는다. 따라서 `ComboBox`가 열린 선택창을 `Esc`로 닫은 경우에도 루트의 `EditorWindowRoot_KeyDown`이 실행될 수 있고, 현재 루트 핸들러는 선택창 상태를 먼저 확인하지 않아 `Close()`까지 도달한다.

## Task 1: 선택창 Escape 우선 처리

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`

- [ ] **Step 1: 실패하는 회귀 테스트 추가**

`ImageEditorWindowLayoutTests.cs`에 다음 테스트를 추가한다.

```csharp
[Fact]
public void ImageEditorWindow_EscapeClosesEditorSelectionPopupsBeforeWindow()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
    var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
    var closePopupMethod = ExtractMethod(code, "private bool TryCloseOpenEditorSelectionPopup");
    var sourceCheckMethod = ExtractMethod(code, "private bool IsEventSourceWithinEditorSelectionComboBox");
    var elementCheckMethod = ExtractMethod(code, "private static bool IsEventSourceWithinElement");

    Assert.Contains("TryCloseOpenEditorSelectionPopup(e)", keyDownMethod);
    AssertAppearsBefore(keyDownMethod, "TryCloseOpenEditorSelectionPopup(e)", "Close();");
    Assert.Contains("DrawToolSelector.IsDropDownOpen", closePopupMethod);
    Assert.Contains("ShapeToolSelector.IsDropDownOpen", closePopupMethod);
    Assert.Contains("EraserToolSelector.IsDropDownOpen", closePopupMethod);
    Assert.Contains("ColorSelector.IsDropDownOpen", closePopupMethod);
    Assert.Contains("ThicknessComboBox.IsDropDownOpen", closePopupMethod);
    Assert.Contains("TextSizeComboBox.IsDropDownOpen", closePopupMethod);
    Assert.Contains("IsDropDownOpen = false", closePopupMethod);
    Assert.Contains("e.Handled && IsEventSourceWithinEditorSelectionComboBox(e.OriginalSource)", closePopupMethod);
    Assert.Contains("FocusEditorRootForKeyboardShortcuts();", closePopupMethod);
    Assert.Contains("IsEventSourceWithinElement(source, DrawToolSelector)", sourceCheckMethod);
    Assert.Contains("IsEventSourceWithinElement(source, ShapeToolSelector)", sourceCheckMethod);
    Assert.Contains("IsEventSourceWithinElement(source, EraserToolSelector)", sourceCheckMethod);
    Assert.Contains("IsEventSourceWithinElement(source, ColorSelector)", sourceCheckMethod);
    Assert.Contains("IsEventSourceWithinElement(source, ThicknessComboBox)", sourceCheckMethod);
    Assert.Contains("IsEventSourceWithinElement(source, TextSizeComboBox)", sourceCheckMethod);
    Assert.Contains("VisualTreeHelper.GetParent", elementCheckMethod);
}
```

- [ ] **Step 2: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_EscapeClosesEditorSelectionPopupsBeforeWindow
```

Expected: 새 헬퍼들이 아직 없으므로 실패한다.

- [ ] **Step 3: 선택창 닫기 헬퍼 구현**

`ImageEditorWindow.xaml.cs`에 다음 메서드를 추가한다.

```csharp
private bool TryCloseOpenEditorSelectionPopup(KeyRoutedEventArgs e)
{
    if (TryCloseOpenComboBox(DrawToolSelector)
        || TryCloseOpenComboBox(ShapeToolSelector)
        || TryCloseOpenComboBox(EraserToolSelector)
        || TryCloseOpenComboBox(ColorSelector)
        || TryCloseOpenComboBox(ThicknessComboBox)
        || TryCloseOpenComboBox(TextSizeComboBox))
    {
        FocusEditorRootForKeyboardShortcuts();
        return true;
    }

    if (e.Handled && IsEventSourceWithinEditorSelectionComboBox(e.OriginalSource))
    {
        FocusEditorRootForKeyboardShortcuts();
        return true;
    }

    return false;
}

private static bool TryCloseOpenComboBox(ComboBox comboBox)
{
    if (!comboBox.IsDropDownOpen)
    {
        return false;
    }

    comboBox.IsDropDownOpen = false;
    return true;
}
```

- [ ] **Step 4: ComboBox 이벤트 원본 판별 구현**

기존 `IsEventSourceWithinInlineTextBox`의 VisualTree 탐색을 공용 헬퍼로 분리한다.

```csharp
private bool IsEventSourceWithinInlineTextBox(object? source)
{
    return IsEventSourceWithinElement(source, InlineTextBox);
}

private bool IsEventSourceWithinEditorSelectionComboBox(object? source)
{
    return IsEventSourceWithinElement(source, DrawToolSelector)
        || IsEventSourceWithinElement(source, ShapeToolSelector)
        || IsEventSourceWithinElement(source, EraserToolSelector)
        || IsEventSourceWithinElement(source, ColorSelector)
        || IsEventSourceWithinElement(source, ThicknessComboBox)
        || IsEventSourceWithinElement(source, TextSizeComboBox);
}

private static bool IsEventSourceWithinElement(object? source, DependencyObject target)
{
    if (ReferenceEquals(source, target))
    {
        return true;
    }

    if (source is not DependencyObject current)
    {
        return false;
    }

    while (current is not null)
    {
        if (ReferenceEquals(current, target))
        {
            return true;
        }

        current = VisualTreeHelper.GetParent(current);
    }

    return false;
}
```

- [ ] **Step 5: 루트 Escape 처리 순서 변경**

`EditorWindowRoot_KeyDown`에서 `Esc` 분기 앞에 선택창 닫기 우선 처리를 추가한다.

```csharp
if (e.Key == VirtualKey.Escape && TryCloseOpenEditorSelectionPopup(e))
{
    e.Handled = true;
    return;
}
```

이 코드는 `IsInlineTextInputEvent(e)` 검사 뒤, 기존 `if (e.Key == VirtualKey.Escape)` 창 닫기 분기보다 앞에 위치해야 한다.

- [ ] **Step 6: GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindow_EscapeClosesEditorSelectionPopupsBeforeWindow
```

Expected: 통과한다.

- [ ] **Step 7: 관련 테스트 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter ImageEditorWindowLayoutTests
```

Expected: 편집창 레이아웃 테스트가 모두 통과한다.

## 최종 검증

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build src\EzShot.App\EzShot.App.csproj
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

Expected:
- Core 테스트 통과
- Infrastructure 테스트 통과
- 앱 빌드 경고 0개, 오류 0개
- publish 성공 및 `artifacts\publish\EzShot-win-x64\EzShot.App.exe` 갱신

## 수동 확인 항목

1. 편집창에서 펜/형광펜 선택창을 연 뒤 `Esc`를 누르면 선택창만 닫히고 편집창은 유지된다.
2. 지우개 선택창, 색상 선택창, 선 굵기 선택창, 폰트 크기 선택창에서도 동일하게 동작한다.
3. 선택창이 닫힌 기본 상태에서 `Esc`를 누르면 편집창이 닫힌다.
4. 텍스트 입력 중 `Esc`는 텍스트 입력만 취소한다.
5. 자르기 모드에서 `Esc`는 자르기 모드만 취소하고, 그 다음 기본 상태에서 `Esc`를 눌러야 창이 닫힌다.
