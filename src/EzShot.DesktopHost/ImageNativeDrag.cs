using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace EzShot.DesktopHost;

internal static class ImageNativeDrag
{
    private const int DropCanceled = 0x00040101;
    private const int DropAccepted = 0x00040100;
    private const int UseDefaultCursors = 0x00040102;
    private const int UnsupportedFormat = unchecked((int)0x80040064);
    private const int AdvisoryUnsupported = unchecked((int)0x80040003);
    private const int FileDropFormat = 15;
    private static int _dragging;

    // Tauri 요청 스레드를 막지 않고 Windows 탐색기가 받는 OLE 파일 드래그를 전용 STA에서 시작합니다.
    internal static Task<bool> RunAsync(IReadOnlyList<string> paths, CancellationToken cancellation)
    {
        if (paths.Count == 0 || (GetAsyncKeyState(1) & 0x8000) == 0) return Task.FromResult(false);
        if (Interlocked.CompareExchange(ref _dragging, 1, 0) != 0) return Task.FromResult(false);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.TrySetResult(Run(paths, cancellation)); }
            catch (Exception error) { completion.TrySetException(error); }
            finally { Volatile.Write(ref _dragging, 0); }
        }) { IsBackground = true, Name = "EzShot 캡처 파일 전달" };
        try
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch { Volatile.Write(ref _dragging, 0); throw; }
        return completion.Task;
    }

    // 현재 단추 상태와 요청 취소를 확인해 늦게 준비된 드래그를 새로 시작하지 않습니다.
    private static bool Run(IReadOnlyList<string> paths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((GetAsyncKeyState(1) & 0x8000) == 0) return false;
        var initialized = OleInitialize(0);
        Marshal.ThrowExceptionForHR(initialized);
        try
        {
            var files = new FileData(ImageClipboard.FileDropBytes(paths));
            var result = DoDragDrop(files, new DropSource(token), 1, out var effect);
            Marshal.ThrowExceptionForHR(result);
            return result == DropAccepted && (effect & 1) != 0;
        }
        finally { OleUninitialize(); }
    }

    [ComVisible(true)]
    [Guid("00000121-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropSource
    {
        // OLE 드래그 루프의 입력 상태를 원래 HRESULT로 반환합니다.
        [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, uint keys);

        // 운영체제의 복사 가능 커서 피드백을 사용합니다.
        [PreserveSig] int GiveFeedback(uint effect);
    }

    [ComVisible(true)]
    private sealed class DropSource(CancellationToken token) : IDropSource
    {
        // Escape나 창 수명 취소는 드래그를 버리고, 마우스를 놓으면 대상에 전달합니다.
        public int QueryContinueDrag(bool escape, uint keys) => escape || token.IsCancellationRequested ? DropCanceled
            : (keys & 1) == 0 ? DropAccepted : 0;

        // 드롭 대상에서 알려 준 효과의 Windows 기본 커서를 사용합니다.
        public int GiveFeedback(uint effect) => UseDefaultCursors;
    }

    [ComVisible(true)]
    private sealed class FileData(byte[] bytes) : IDataObject
    {
        // 파일의 원래 경로를 수신자가 ReleaseStgMedium으로 해제할 이동 가능 블록에 제공합니다.
        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            Marshal.ThrowExceptionForHR(QueryGetData(ref format));
            var memory = GlobalAlloc(2, (nuint)bytes.Length);
            if (memory == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var address = GlobalLock(memory);
                if (address == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                try { Marshal.Copy(bytes, 0, address, bytes.Length); }
                finally { _ = GlobalUnlock(memory); }
                medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory, pUnkForRelease = null };
            }
            catch { _ = GlobalFree(memory); throw; }
        }

        // 수신자가 준비한 메모리에 직접 쓰는 전송 형식은 제공하지 않습니다.
        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => Marshal.ThrowExceptionForHR(UnsupportedFormat);

        // Windows의 파일 드롭과 전역 메모리 형식만 창 간에 제공합니다.
        public int QueryGetData(ref FORMATETC format) => format.cfFormat == FileDropFormat && format.lindex == -1
            && format.dwAspect == DVASPECT.DVASPECT_CONTENT && (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? 0 : UnsupportedFormat;

        // 한 종류의 정규 파일 목록만 제공하며 대상 장치 포인터는 전달하지 않습니다.
        public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output)
        {
            output = input;
            output.ptd = 0;
            return 0x00040130;
        }

        // 드롭 대상이 제공 객체의 원래 캡처 경로를 바꾸지 못하게 합니다.
        public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) => Marshal.ThrowExceptionForHR(UnsupportedFormat);

        // Windows 셸의 표준 열거기로 CF_HDROP 한 항목을 공개합니다.
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            if (direction != DATADIR.DATADIR_GET) Marshal.ThrowExceptionForHR(UnsupportedFormat);
            var format = new FORMATETC { cfFormat = FileDropFormat, lindex = -1, dwAspect = DVASPECT.DVASPECT_CONTENT, tymed = TYMED.TYMED_HGLOBAL };
            Marshal.ThrowExceptionForHR(SHCreateStdEnumFmtEtc(1, ref format, out var enumerator));
            return enumerator;
        }

        // 정적인 드래그 묶음에 변경 알림을 등록할 수 없음을 알립니다.
        public int DAdvise(ref FORMATETC format, ADVF flags, IAdviseSink sink, out int connection) { connection = 0; return AdvisoryUnsupported; }

        // 원래 데이터 개체는 변경 알림 구독을 만들지 않습니다.
        public void DUnadvise(int connection) => Marshal.ThrowExceptionForHR(AdvisoryUnsupported);

        // 사용할 수 있는 변경 알림 열거기가 없음을 반환합니다.
        public int EnumDAdvise(out IEnumSTATDATA enumerator) { enumerator = null!; return AdvisoryUnsupported; }
    }

    // OLE STA와 셸의 파일 드롭 인터페이스를 운영체제에 연결합니다.
    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
    [DllImport("ole32.dll")] private static extern int DoDragDrop([MarshalAs(UnmanagedType.Interface)] IDataObject data,
        [MarshalAs(UnmanagedType.Interface)] IDropSource source, uint allowedEffects, out uint effect);
    [DllImport("shell32.dll")] private static extern int SHCreateStdEnumFmtEtc(uint count, ref FORMATETC format, [MarshalAs(UnmanagedType.Interface)] out IEnumFORMATETC enumerator);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalFree(nint memory);
}
