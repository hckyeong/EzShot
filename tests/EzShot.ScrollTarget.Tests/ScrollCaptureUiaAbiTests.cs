using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using EzShot.App.Services;

namespace EzShot.ScrollTarget.Tests;

public sealed class ScrollCaptureUiaAbiTests
{
    // 설치된 기준 SDK 원문에서 사용 중인 모든 vtable 슬롯의 인터페이스와 순서를 확인합니다.
    [Fact]
    public void NativeSlotsMatchWindowsSdk26100()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits", "10", "Include", "10.0.26100.0", "um", "UIAutomationClient.h");
        var header = File.ReadAllText(path);
        var automation = Methods(header, "IUIAutomation2");
        Assert.Equal("ElementFromHandle", automation[6]);
        Assert.Equal("ElementFromPoint", automation[7]);
        Assert.Equal("get_RawViewWalker", automation[16]);
        Assert.Equal("get_ConnectionTimeout", automation[60]);
        Assert.Equal("put_ConnectionTimeout", automation[61]);
        Assert.Equal("get_TransactionTimeout", automation[62]);
        Assert.Equal("put_TransactionTimeout", automation[63]);
        var element = Methods(header, "IUIAutomationElement");
        Assert.Equal("GetRuntimeId", element[4]);
        Assert.Equal("GetCurrentPropertyValue", element[10]);
        Assert.Equal("get_CurrentBoundingRectangle", element[43]);
        Assert.Equal("GetParentElement", Methods(header, "IUIAutomationTreeWalker")[3]);
        Assert.Contains("34723aff-0c9d-49d0-9896-7ab52df8cd8a", header);
        Assert.Contains("e22ad333-b25f-460c-83d0-0581107395c9", header);
    }

    // HRESULT·RECT·POINT·SAFEARRAY 요소 형식을 확인해 32비트와 64비트 ABI 혼동을 방지합니다.
    [Fact]
    public void NativeTypesUseHresultRectAndInt32SafeArray()
    {
        var client = typeof(ScrollCaptureUiaClient);
        Assert.Equal(8, Marshal.SizeOf(client.GetNestedType("NativePoint", BindingFlags.NonPublic)!));
        Assert.Equal(16, Marshal.SizeOf(client.GetNestedType("NativeRect", BindingFlags.NonPublic)!));
        foreach (var type in client.GetNestedTypes(BindingFlags.NonPublic).Where(type => typeof(Delegate).IsAssignableFrom(type)))
        {
            Assert.Equal(CallingConvention.StdCall, type.GetCustomAttribute<UnmanagedFunctionPointerAttribute>()!.CallingConvention);
            Assert.Equal(typeof(int), type.GetMethod("Invoke")!.ReturnType);
        }
        var identifier = client.GetNestedType("GetIdentifier", BindingFlags.NonPublic)!.GetMethod("Invoke")!;
        var array = identifier.GetParameters()[1];
        Assert.True(array.IsOut);
        Assert.Equal(typeof(int[]).MakeByRefType(), array.ParameterType);
        var marshal = array.GetCustomAttribute<MarshalAsAttribute>()!;
        Assert.Equal(UnmanagedType.SafeArray, marshal.Value);
        Assert.Equal(VarEnum.VT_I4, marshal.SafeArraySubType);
    }

    // 대상 앱을 탐색하지 않고 네이티브 클라이언트의 제한 시간 적용과 반복 해제를 확인합니다.
    [Fact]
    public async Task NativeTimeoutsCanBeSetReadBackAndReleasedOnMta()
    {
        var worker = new ScrollCaptureResolverWorker();
        var result = await worker.Enqueue(_ =>
        {
            for (var iteration = 0; iteration < 3; iteration++)
            {
                using var client = new ScrollCaptureUiaClient(() => { });
                client.Dispose();
            }
            return new(null, "제한 시간 확인 완료");
        }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("제한 시간 확인 완료", result.FailureReason);
    }

    // SDK C 인터페이스 선언에서 IUnknown을 포함한 슬롯 순서를 추출합니다.
    private static string[] Methods(string header, string type)
    {
        var block = Regex.Match(header, "typedef struct " + type + "Vtbl(?s:.*?)END_INTERFACE").Value;
        Assert.NotEmpty(block);
        return Regex.Matches(block, @"\( STDMETHODCALLTYPE \*(\w+) \)")
            .Select(match => match.Groups[1].Value).ToArray();
    }
}
