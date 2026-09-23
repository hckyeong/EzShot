using System.Runtime.InteropServices;
using System.Text;
using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SkiaSharp;
using Windows.System;

internal sealed partial class SmokeApplication
{
    // 별도 숨김 제품 창의 실제 키 경로로 포커스·취소·반복 입력과 종료를 확인합니다.
    private static async Task EscapeKeyboard(ImageEditorWindow window, ShareXEditorSession session, string scenario)
    {
        var root = (UIElement)Field(window, "IntegratedResultRoot")!;
        var keyEvents = 0;
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (args.Key == VirtualKey.Escape) keyEvents++;
        }), true);

        if (scenario is "선택 숫자 포커스" or "선택 속성 버튼")
        {
            Invoke(window, "SelectEditorUiTool", "Rectangle");
            session.PointerPressed(new SKPoint(20, 20));
            session.PointerMoved(new SKPoint(150, 130));
            session.PointerReleased(new SKPoint(150, 130));
            Invoke(window, "SelectEditorUiTool", "Select");
            session.Core.Select(session.Core.Annotations[0]);
            await Queue(() => { });
            await Queue(() => Invoke(window, "SynchronizeSelectedAnnotation"));
            UIElement target = scenario == "선택 숫자 포커스"
                ? (NumberBox)Field(window, "ThicknessNumberBox")!
                : ((Panel)Field(window, "ToolPropertiesRow")!).Children.OfType<Button>().First();
            Check(target.Focus(FocusState.Programmatic), "선택 속성 컨트롤에 포커스를 주지 못했습니다.");
            Check((bool)Invoke(window, "IsUiPropertyInput", target)!, "속성 입력 보호 조건을 재현하지 못했습니다.");
            Check((string)Field(window, "_selectedUiToolId")! == "Select", "선택 모드가 아닙니다.");
        }
        else if (scenario == "효과 패널")
        {
            Invoke(window, "SelectEditorUiTool", "Padding");
            root.UpdateLayout();
            await Queue(() => { });
            var panel = (Panel)Field(window, "EffectPropertiesPanel")!;
            var input = FindEscapeNumberBox(panel) ?? throw new InvalidOperationException("효과 숫자 입력기가 없습니다.");
            Check(input.Focus(FocusState.Programmatic), "효과 숫자 입력기에 포커스를 주지 못했습니다.");
        }
        else if (scenario == "인라인 입력 취소")
        {
            Invoke(window, "SelectEditorUiTool", "Text");
            Invoke(window, "BeginInlineTextEdit", new SKPoint(30, 30), null!);
            Check(Field(window, "_inlineTextSession") is not null, "인라인 입력을 시작하지 못했습니다.");
        }
        else
        {
            Invoke(window, "SelectEditorUiTool", scenario == "도구 전환과 키 반복" ? "Rectangle" : "Select");
            Check(root.Focus(FocusState.Programmatic), "루트에 포커스를 주지 못했습니다.");
        }

        CheckEscapeProbeForeground();
        var inputSite = FindEscapeInputSite(window);
        await SendEscapeKey(inputSite, () => keyEvents, repeated: false, release: scenario != "도구 전환과 키 반복");
        if (scenario == "도구 전환과 키 반복")
        {
            Check(!(bool)Field(window, "_isClosed")! && (string)Field(window, "_selectedUiToolId")! == "Select", "첫 Esc가 도구 취소 대신 창을 닫았습니다.");
            await SendEscapeKey(inputSite, () => keyEvents, repeated: true, release: true);
            Check(!(bool)Field(window, "_isClosed")!, "길게 누른 Esc가 창까지 닫았습니다.");
            await SendEscapeKey(inputSite, () => keyEvents, repeated: false, release: true);
        }
        else if (scenario is "효과 패널" or "인라인 입력 취소")
        {
            Check(!(bool)Field(window, "_isClosed")!, "입력 취소가 창까지 닫았습니다.");
            if (scenario == "효과 패널")
                Check(((FrameworkElement)Field(window, "EditorEffectPanel")!).Visibility == Visibility.Collapsed, "속성 포커스 때문에 효과 패널이 닫히지 않았습니다.");
            else
                Check(Field(window, "_inlineTextSession") is null, "인라인 입력이 취소되지 않았습니다.");
            Invoke(window, "SelectEditorUiTool", "Select");
            root.Focus(FocusState.Programmatic);
            await SendEscapeKey(inputSite, () => keyEvents, repeated: false, release: true);
        }
        Check((bool)Field(window, "_isClosed")!, "선택 모드의 Esc가 편집창을 닫지 않았습니다.");
        CheckEscapeProbeForeground();
        Program.Results.Add(new { @case = Program.Case, stage = "실제 Esc 이벤트와 창 종료", pass = true, keyEvents });
        Program.Save(false);
    }

    // 주어진 패널 안의 실제 숫자 입력 컨트롤을 찾습니다.
    private static NumberBox? FindEscapeNumberBox(DependencyObject parent)
    {
        if (parent is NumberBox number) return number;
        for (var index = 0; index < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var result = FindEscapeNumberBox(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, index));
            if (result is not null) return result;
        }
        return null;
    }

    // 검사 프로세스의 창에 속하는 WinUI 입력 핸들만 사용합니다.
    private static nint FindEscapeInputSite(ImageEditorWindow window)
    {
        nint inputSite = 0;
        EscapeEnumChildWindows(WinRT.Interop.WindowNative.GetWindowHandle(window), (child, _) =>
        {
            var name = new StringBuilder(256);
            EscapeGetClassName(child, name, name.Capacity);
            if (name.ToString() == "InputSiteWindowClass") inputSite = child;
            return true;
        }, 0);
        EscapeGetWindowThreadProcessId(inputSite, out var processId);
        Check(inputSite != 0 && processId == Environment.ProcessId, "별도 검사 창의 입력 핸들을 찾지 못했습니다.");
        return inputSite;
    }

    // 실제 KeyDown 이벤트가 도착할 때까지 기다리며 전역 키 입력은 주입하지 않습니다.
    private static async Task SendEscapeKey(nint inputSite, Func<int> count, bool repeated, bool release)
    {
        var previous = count();
        Check(EscapePostMessage(inputSite, 0x0100, 0x1B, repeated ? 0x40010001 : 0x00010001), "Esc 누름 전달 실패");
        if (release) Check(EscapePostMessage(inputSite, 0x0101, 0x1B, unchecked((nint)0xC0010001)), "Esc 해제 전달 실패");
        var deadline = DateTime.UtcNow + StageTimeout;
        while (count() == previous)
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("실제 Esc 키 이벤트가 도착하지 않았습니다.");
            await Task.Delay(10);
        }
        await Queue(() => { });
        CheckEscapeProbeForeground();
    }

    // 테스트 창이 사용자 전경을 가져온 경우 성공으로 보고하지 않습니다.
    private static void CheckEscapeProbeForeground()
    {
        EscapeGetWindowThreadProcessId(EscapeGetForegroundWindow(), out var processId);
        Check(processId != Environment.ProcessId, "숨김 검사 창이 사용자 전경을 가져왔습니다.");
    }

    // 이 프로세스가 만든 창의 자식만 열거하는 콜백입니다.
    private delegate bool EscapeWindowCallback(nint hwnd, nint data);
    // 지정한 부모 창의 자식 핸들을 열거합니다.
    [DllImport("user32.dll", EntryPoint = "EnumChildWindows")] private static extern bool EscapeEnumChildWindows(nint parent, EscapeWindowCallback callback, nint data);
    // WinUI 입력 사이트를 구분할 창 클래스 이름을 읽습니다.
    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)] private static extern int EscapeGetClassName(nint hwnd, StringBuilder name, int count);
    // 입력 대상이 검사 프로세스 소유인지 확인합니다.
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] private static extern uint EscapeGetWindowThreadProcessId(nint hwnd, out uint processId);
    // 검사 창이 전경을 가져오지 않았는지 확인합니다.
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern nint EscapeGetForegroundWindow();
    // 전역 입력 대신 지정한 검사 창의 메시지 큐에만 키 이벤트를 보냅니다.
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool EscapePostMessage(nint hwnd, uint message, nuint key, nint data);
}
