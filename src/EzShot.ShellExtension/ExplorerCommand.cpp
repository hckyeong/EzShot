#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <wrl.h>
#include <atomic>
#include <string>
#include <new>
using Microsoft::WRL::ComPtr;
static HMODULE moduleHandle;
static std::atomic<long> objects{0};
static const CLSID CommandId = {0xd73b967a,0x8ef0,0x45e2,{0x88,0x97,0x67,0x25,0xbb,0x79,0xa8,0xeb}};
// 현재 DLL과 함께 설치한 실행 파일의 절대 경로를 구합니다.
static HRESULT Executable(std::wstring& value) {
    wchar_t buffer[32768];
    DWORD length = GetModuleFileNameW(moduleHandle, buffer, ARRAYSIZE(buffer));
    if (!length || length >= ARRAYSIZE(buffer)) return HRESULT_FROM_WIN32(ERROR_BAD_PATHNAME);
    value.assign(buffer, length);
    value.resize(value.find_last_of(L"\\/") + 1);
    value += L"EzShot.App.exe";
    return S_OK;
}
// 단일 파일의 셸 메타데이터와 확장자만 검사하며 콘텐츠는 읽지 않습니다.
static HRESULT Selection(IShellItemArray* items, std::wstring& path) {
    DWORD count = 0;
    if (!items || FAILED(items->GetCount(&count)) || count != 1) return E_INVALIDARG;
    ComPtr<IShellItem> item;
    HRESULT hr = items->GetItemAt(0, &item);
    if (FAILED(hr)) return hr;
    SFGAOF attributes = 0;
    hr = item->GetAttributes(SFGAO_FILESYSTEM | SFGAO_FOLDER, &attributes);
    if (FAILED(hr) || (attributes & SFGAO_FOLDER) || !(attributes & SFGAO_FILESYSTEM)) return E_INVALIDARG;
    PWSTR raw = nullptr;
    hr = item->GetDisplayName(SIGDN_FILESYSPATH, &raw);
    if (FAILED(hr)) return hr;
    try { path = raw; } catch (...) { CoTaskMemFree(raw); return E_OUTOFMEMORY; }
    CoTaskMemFree(raw);
    const wchar_t* extension = PathFindExtensionW(path.c_str());
    for (auto allowed : {L".png", L".jpg", L".jpeg", L".bmp", L".webp", L".mp4"})
        if (_wcsicmp(extension, allowed) == 0) return S_OK;
    return E_INVALIDARG;
}
// Windows 명령행 규칙에 따라 역슬래시와 따옴표를 보존합니다.
static std::wstring Quote(const std::wstring& value) {
    std::wstring result = L"\"";
    size_t slashes = 0;
    for (wchar_t ch : value) {
        if (ch == L'\\') { ++slashes; continue; }
        result.append(slashes * (ch == L'"' ? 2 : 1), L'\\');
        slashes = 0;
        if (ch == L'"') result += L'\\';
        result += ch;
    }
    result.append(slashes * 2, L'\\');
    return result + L'"';
}
class Command final : public IExplorerCommand {
    std::atomic<ULONG> refs{1};
public:
    // DLL의 살아 있는 객체를 추적합니다.
    Command() { ++objects; }
    // 객체 수를 해제합니다.
    ~Command() { --objects; }
    // 지원하는 COM 인터페이스만 반환합니다.
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** result) override {
        if (!result) return E_POINTER; *result = nullptr;
        if (id == IID_IUnknown || id == IID_IExplorerCommand) { *result = static_cast<IExplorerCommand*>(this); AddRef(); return S_OK; }
        return E_NOINTERFACE;
    }
    // 참조를 추가합니다.
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    // 마지막 참조에서 객체를 파괴합니다.
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --refs; if (!n) delete this; return n; }
    // 메뉴 제목을 반환합니다.
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*, PWSTR* result) override { return SHStrDupW(L"EzShot으로 편집", result); }
    // 실제 설치 실행 파일의 아이콘을 반환합니다.
    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, PWSTR* result) override {
        try { std::wstring exe; HRESULT hr = Executable(exe); if (FAILED(hr)) return hr; return SHStrDupW((exe + L",0").c_str(), result); } catch (...) { return E_OUTOFMEMORY; }
    }
    // 별도 도움말은 제공하지 않습니다.
    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, PWSTR* result) override { if (!result) return E_POINTER; *result = nullptr; return E_NOTIMPL; }
    // 명령의 고정 식별자를 반환합니다.
    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* result) override { if (!result) return E_POINTER; *result = CommandId; return S_OK; }
    // 미지원 선택은 메뉴에서 숨깁니다.
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* result) override {
        if (!result) return E_POINTER; *result = ECS_HIDDEN;
        try { std::wstring path; if (SUCCEEDED(Selection(items, path))) *result = ECS_ENABLED; return S_OK; } catch (...) { return E_OUTOFMEMORY; }
    }
    // 셸 해석 없이 지정한 실행 파일에 선택 경로 하나를 전달합니다.
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) override {
        try {
            // 상승된 호스트에서는 편집기를 관리자 권한으로 실행하지 않습니다.
            HANDLE token = nullptr;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return HRESULT_FROM_WIN32(GetLastError());
            TOKEN_ELEVATION elevation{}; DWORD size = 0;
            BOOL queried = GetTokenInformation(token, TokenElevation, &elevation, sizeof(elevation), &size);
            DWORD tokenError = queried ? ERROR_SUCCESS : GetLastError();
            CloseHandle(token);
            if (!queried) return HRESULT_FROM_WIN32(tokenError);
            if (elevation.TokenIsElevated) return E_ACCESSDENIED;
            std::wstring path, exe;
            HRESULT hr = Selection(items, path); if (FAILED(hr)) return hr;
            hr = Executable(exe); if (FAILED(hr)) return hr;
            std::wstring command = Quote(exe) + L" --edit-file " + Quote(path);
            STARTUPINFOW startup{sizeof(startup)}; PROCESS_INFORMATION process{};
            if (!CreateProcessW(exe.c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &process)) return HRESULT_FROM_WIN32(GetLastError());
            CloseHandle(process.hThread); CloseHandle(process.hProcess); return S_OK;
        } catch (...) { return E_OUTOFMEMORY; }
    }
    // 하위 메뉴 없는 기본 명령으로 표시합니다.
    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* result) override { if (!result) return E_POINTER; *result = ECF_DEFAULT; return S_OK; }
    // 하위 명령은 제공하지 않습니다.
    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** result) override { if (!result) return E_POINTER; *result = nullptr; return E_NOTIMPL; }
};
class Factory final : public IClassFactory {
    std::atomic<ULONG> refs{1};
public:
    // 팩터리 수명을 추적합니다.
    Factory() { ++objects; }
    // 팩터리 수명을 정리합니다.
    ~Factory() { --objects; }
    // 팩터리 인터페이스를 반환합니다.
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** result) override { if (!result) return E_POINTER; *result = nullptr; if (id == IID_IUnknown || id == IID_IClassFactory) { *result = static_cast<IClassFactory*>(this); AddRef(); return S_OK; } return E_NOINTERFACE; }
    // 참조를 추가합니다.
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    // 마지막 참조를 해제합니다.
    ULONG STDMETHODCALLTYPE Release() override { ULONG n = --refs; if (!n) delete this; return n; }
    // 집합 객체를 거부하고 독립 명령을 생성합니다.
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID id, void** result) override { if (!result) return E_POINTER; *result = nullptr; if (outer) return CLASS_E_NOAGGREGATION; auto command = new(std::nothrow) Command; if (!command) return E_OUTOFMEMORY; HRESULT hr = command->QueryInterface(id, result); command->Release(); return hr; }
    // COM 서버 잠금을 유지합니다.
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override { if (lock) ++objects; else --objects; return S_OK; }
};
// DLL 위치만 저장하며 로더 잠금 안에서 외부 작업을 하지 않습니다.
BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) { if (reason == DLL_PROCESS_ATTACH) { moduleHandle = instance; DisableThreadLibraryCalls(instance); } return TRUE; }
// EzShot 명령에 대해서만 팩터리를 반환합니다.
extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID id, void** result) { if (!result) return E_POINTER; *result = nullptr; if (clsid != CommandId) return CLASS_E_CLASSNOTAVAILABLE; auto factory = new(std::nothrow) Factory; if (!factory) return E_OUTOFMEMORY; HRESULT hr = factory->QueryInterface(id, result); factory->Release(); return hr; }
// 남은 COM 참조가 없는 경우에만 언로드를 허용합니다.
extern "C" HRESULT __stdcall DllCanUnloadNow() { return objects == 0 ? S_OK : S_FALSE; }
