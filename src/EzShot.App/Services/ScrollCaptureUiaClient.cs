using System.Runtime.InteropServices;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

/// <summary>Windows SDK 10.0.26100 UIAutomationClient.h의 ABI를 사용하는 MTA 전용 클라이언트입니다.</summary>
internal sealed class ScrollCaptureUiaClient : IDisposable
{
    private readonly Action _checkBudget;
    private nint _automation;
    private nint _walker;
    private bool _comInitialized;

    // IUIAutomation2를 직접 요청하고 연결·요청 제한을 설정한 경우에만 탐지를 허용합니다.
    internal ScrollCaptureUiaClient(Action checkBudget)
    {
        _checkBudget = checkBudget;
        _checkBudget();
        var classId = new Guid("e22ad333-b25f-460c-83d0-0581107395c9");
        var interfaceId = new Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a");
        try
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(nint.Zero, 0));
            _comInitialized = true;
            Marshal.ThrowExceptionForHR(CoCreateInstance(ref classId, nint.Zero, 1, ref interfaceId, out _automation));
            // SDK IUIAutomation2의 put_ConnectionTimeout과 put_TransactionTimeout 슬롯입니다.
            Marshal.ThrowExceptionForHR(Method<SetTimeout>(_automation, 61)(_automation, 250));
            Marshal.ThrowExceptionForHR(Method<SetTimeout>(_automation, 63)(_automation, 150));
            Marshal.ThrowExceptionForHR(Method<GetTimeout>(_automation, 60)(_automation, out var connectionTimeout));
            Marshal.ThrowExceptionForHR(Method<GetTimeout>(_automation, 62)(_automation, out var transactionTimeout));
            if (connectionTimeout != 250 || transactionTimeout != 150)
                throw new COMException("접근성 연결 및 요청 제한 시간을 확인하지 못했습니다.");
            Marshal.ThrowExceptionForHR(Method<GetPointer>(_automation, 16)(_automation, out _walker));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // 물리 화면 좌표의 접근성 요소를 가져오며 소유권은 호출자에게 전달합니다.
    internal nint FromPoint(int x, int y)
    {
        Marshal.ThrowExceptionForHR(Method<GetElementAtPoint>(_automation, 7)(_automation, new NativePoint(x, y), out var element));
        return element;
    }

    // 명시한 HWND만 조회해 시험과 재확인 시 다른 화면 요소를 탐색하지 않습니다.
    internal nint FromWindow(nint window)
    {
        Marshal.ThrowExceptionForHR(Method<GetElementForWindow>(_automation, 6)(_automation, window, out var element));
        return element;
    }

    // 원시 접근성 트리에서 부모 하나만 가져와 전체 트리 열거를 피합니다.
    internal nint GetParent(nint element)
    {
        Marshal.ThrowExceptionForHR(Method<GetParentElement>(_walker, 3)(_walker, element, out var parent));
        return parent;
    }

    // 제공자가 지원하지 않는 속성은 변환하거나 참으로 추정하지 않습니다.
    private object? GetProperty(nint element, int property)
    {
        Marshal.ThrowExceptionForHR(Method<GetPropertyValue>(element, 10)(element, property, out var value));
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
            return null;
        }
        return value;
    }

    // 정수형 UIA 속성만 읽고 다른 형식은 지원하지 않는 값으로 처리합니다.
    internal int GetInt(nint element, int property) => GetProperty(element, property) is int value ? value : 0;

    // 명시적으로 참인 UIA 속성만 허용합니다.
    internal bool GetBool(nint element, int property) => GetProperty(element, property) is true;

    // 문자열 속성을 로그나 UI로 노출하지 않고 문서 역할 비교에만 사용합니다.
    internal string? GetString(nint element, int property) => GetProperty(element, property) as string;

    // 클라이언트 ABI의 RECT는 공급자 UiaRect와 달리 32비트 정수 네 개입니다.
    internal ScreenRect GetBounds(nint element)
    {
        Marshal.ThrowExceptionForHR(Method<GetRectangle>(element, 43)(element, out var bounds));
        return new ScreenRect(bounds.Left, bounds.Top,
            checked(bounds.Right - bounds.Left), checked(bounds.Bottom - bounds.Top));
    }

    // SAFEARRAY의 정수 식별자만 관리형 배열로 복사해 COM 수명에서 분리합니다.
    internal int[] GetRuntimeId(nint element)
    {
        Marshal.ThrowExceptionForHR(Method<GetIdentifier>(element, 4)(element, out var runtimeId));
        return runtimeId ?? [];
    }

    // SDK에서 확인한 슬롯과 호출 규약으로만 COM 함수를 결합하며 호출 예산을 검사합니다.
    private T Method<T>(nint instance, int slot) where T : Delegate
    {
        _checkBudget();
        if (instance == nint.Zero)
            throw new COMException("접근성 인터페이스가 없습니다.");
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), checked(slot * nint.Size)));
    }

    // 요소 포인터를 생성한 MTA 스레드에서 참조를 반환합니다.
    internal static void Release(nint instance)
    {
        if (instance != nint.Zero)
            Marshal.Release(instance);
    }

    // 클라이언트와 탐색기 참조는 모든 성공·실패 경로에서 같은 스레드로 해제합니다.
    public void Dispose()
    {
        Release(_walker);
        _walker = nint.Zero;
        Release(_automation);
        _automation = nint.Zero;
        if (_comInitialized)
        {
            CoUninitialize();
            _comInitialized = false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // 제한 시간 설정의 DWORD와 HRESULT ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetTimeout(nint instance, uint timeout);

    // 설정한 제한 시간이 실제 적용됐는지 DWORD 반환 ABI로 확인합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetTimeout(nint instance, out uint timeout);

    // 원시 트리 탐색기 반환의 인터페이스 포인터 ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPointer(nint instance, out nint pointer);

    // ElementFromPoint의 값 형식 POINT 전달 ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetElementAtPoint(nint instance, NativePoint point, out nint element);

    // ElementFromHandle의 UIA_HWND 포인터 크기 전달 ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetElementForWindow(nint instance, nint window, out nint element);

    // 부모 요소 인터페이스 포인터 반환 ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetParentElement(nint instance, nint element, out nint parent);

    // VARIANT를 관리형 값으로 변환하고 마샬러가 네이티브 값을 정리하도록 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPropertyValue(nint instance, int property, [MarshalAs(UnmanagedType.Struct)] out object? value);

    // 물리 화면 RECT 반환 ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetRectangle(nint instance, out NativeRect rectangle);

    // 런타임 식별자의 SAFEARRAY(VT_I4) 반환 ABI를 선언합니다.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIdentifier(nint instance, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] out int[]? identifier);

    // SDK에 정의된 COM 클래스와 인터페이스를 직접 생성합니다.
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid classId, nint outer, uint context,
        ref Guid interfaceId, out nint instance);

    // 네이티브 COM 호출에 앞서 현재 작업 스레드의 MTA를 명시적으로 초기화합니다.
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint coInit);

    // 성공한 COM 초기화 횟수와 같은 횟수로 현재 스레드의 COM 사용을 종료합니다.
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
}
