# 자르기 Enter 적용 후 도구 상태 복귀 오류 수정 계획서

## 목표

편집창의 자르기 모드에서 `Enter`를 눌러 자르기를 적용하면 실제 이미지 미리보기가 잘린 이미지로 갱신되고, 도구 상태가 자동으로 `펜` 모드로 전환되어야 한다.

현재 의심 원인은 `CropToolButton`에 키보드 포커스가 남아 있는 상태에서 `Enter`가 처리되면서, 전역 키 처리로 자르기 적용 후에도 버튼의 키보드 활성화가 이어져 `ToolButton_Click`이 다시 `Crop`을 선택하는 경로다.

## 수정 방향

1. 자르기 모드에서 `Enter`를 처리하기 시작할 때 편집 루트로 포커스를 즉시 이동한다.
2. 도구 버튼 클릭으로 도구를 선택한 뒤에도 편집 루트로 포커스를 이동해 이후 단축키가 버튼에 묶이지 않게 한다.
3. 자르기 적용 중 발생하는 `CropToolButton` 재진입 클릭은 무시하는 좁은 가드를 추가한다.
4. 자르기 적용 성공 후 `SelectTool(ImageEditTool.Pen)`과 편집 루트 포커스 이동을 보장한다.
5. 기존 이미지 로드 실패, 소스 변경 감지, 실행 취소 흐름은 유지한다.

## 대상 파일

- `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`

## 구현 세부 사항

### 1. 편집 루트 포커스 헬퍼 추가

`ImageEditorWindow.xaml.cs`에 다음 형태의 헬퍼를 추가한다.

```csharp
private void FocusEditorRootForKeyboardShortcuts()
{
    IntegratedResultRoot.Focus(FocusState.Programmatic);
}
```

### 2. 자르기 적용 중 재진입 가드 추가

필드 추가:

```csharp
private bool _isApplyingCropFromKeyboard;
```

`ToolButton_Click`에서 자르기 적용 중 `CropToolButton` 클릭이 들어오면 무시한다.

```csharp
if (_isApplyingCropFromKeyboard
    && sender is ToggleButton { Tag: string pendingTag }
    && pendingTag == nameof(ImageEditTool.Crop))
{
    return;
}
```

도구 선택이 정상 처리된 경우에는 포커스를 편집 루트로 이동한다.

```csharp
SelectTool(tool);
FocusEditorRootForKeyboardShortcuts();
```

### 3. Enter 처리 시작 시 포커스 이동

`EditorWindowRoot_KeyDown`에서 `Enter + Crop`을 감지하면 `ApplyCropEditFromKeyboardAsync()` 호출 전에 포커스를 먼저 편집 루트로 옮긴다.

```csharp
if (e.Key == VirtualKey.Enter && _currentTool == ImageEditTool.Crop)
{
    e.Handled = true;
    FocusEditorRootForKeyboardShortcuts();
    await ApplyCropEditFromKeyboardAsync();
    return;
}
```

### 4. 자르기 적용 함수 보호

`ApplyCropEditFromKeyboardAsync()`의 실제 적용 구간을 `try/finally`로 감싸 `_isApplyingCropFromKeyboard`가 항상 해제되게 한다.

성공적으로 `LoadWorkingImageAsync()`가 끝난 뒤에는 반드시 `펜` 도구로 바꾸고 편집 루트 포커스를 복구한다.

```csharp
_isApplyingCropFromKeyboard = true;
try
{
    ...
    if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))
    {
        return;
    }

    SelectTool(ImageEditTool.Pen);
    FocusEditorRootForKeyboardShortcuts();
    EditorStatusText.Text = "...";
}
finally
{
    _isApplyingCropFromKeyboard = false;
}
```

## 테스트 계획

문자열 기반 레이아웃 테스트에 다음 검증을 추가한다.

1. `ToolButton_Click`이 도구 선택 후 `FocusEditorRootForKeyboardShortcuts()`를 호출한다.
2. `ToolButton_Click`이 `_isApplyingCropFromKeyboard` 상태의 `Crop` 클릭을 무시한다.
3. `EditorWindowRoot_KeyDown`이 `Enter + Crop` 처리 전에 `FocusEditorRootForKeyboardShortcuts()`를 호출한다.
4. `ApplyCropEditFromKeyboardAsync()`가 `try/finally`로 `_isApplyingCropFromKeyboard`를 해제한다.
5. 자르기 적용 성공 후 `SelectTool(ImageEditTool.Pen)`과 `FocusEditorRootForKeyboardShortcuts()`가 함께 호출된다.

## 검증 명령

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build src\EzShot.App\EzShot.App.csproj
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

## 완료 기준

- 자르기 모드에서 `Enter`를 누르면 실제 잘린 이미지가 미리보기에 반영된다.
- 적용 직후 도구는 `펜` 모드로 전환된다.
- 같은 `Enter` 입력 때문에 자르기 도구가 다시 선택되지 않는다.
- 테스트, 빌드, publish가 통과한다.
