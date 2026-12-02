#include "ExplorerCommand.cpp"
#include <shellapi.h>
#include <shlobj.h>
#include <iostream>
// 명령행 왕복과 실제 셸 항목의 선택 상태를 설치 없이 검사합니다.
int wmain(int argc, wchar_t** argv) {
    if (argc != 2 || FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) return 1;
    int failures = 0;
    for (const auto& path : {L"C:\\한글 폴더\\a b.png", L"\\\\server\\share\\x.mp4", L"C:\\끝\\", L"C:\\a\"b\\c.png", L"C:\\%TEMP% & (x).png"}) {
        auto line = L"EzShot.App.exe --edit-file " + Quote(path);
        int count = 0;
        auto parsed = CommandLineToArgvW(line.c_str(), &count);
        if (!parsed || count != 3 || std::wstring(parsed[2]) != path) ++failures;
        if (parsed) LocalFree(parsed);
    }
    auto command = new Command;
    EXPCMDSTATE state;
    if (FAILED(command->GetState(nullptr, FALSE, &state)) || state != ECS_HIDDEN) ++failures;
    for (const auto& name : {L"sample.PNG", L"sample.mp4", L"sample.webp", L"sample.txt", L"folder.png"}) {
        std::wstring path = std::wstring(argv[1]) + L"\\" + name;
        ComPtr<IShellItem> item;
        ComPtr<IShellItemArray> items;
        if (FAILED(SHCreateItemFromParsingName(path.c_str(), nullptr, IID_PPV_ARGS(&item))) || FAILED(SHCreateShellItemArrayFromShellItem(item.Get(), IID_PPV_ARGS(&items)))) { ++failures; continue; }
        command->GetState(items.Get(), FALSE, &state);
        bool hidden = std::wstring(name) == L"sample.txt" || std::wstring(name) == L"folder.png";
        if (state != static_cast<EXPCMDSTATE>(hidden ? ECS_HIDDEN : ECS_ENABLED)) ++failures;
    }
    PIDLIST_ABSOLUTE first = nullptr, second = nullptr;
    auto firstPath = std::wstring(argv[1]) + L"\\sample.PNG";
    auto secondPath = std::wstring(argv[1]) + L"\\sample.mp4";
    if (SUCCEEDED(SHParseDisplayName(firstPath.c_str(), nullptr, &first, 0, nullptr)) &&
        SUCCEEDED(SHParseDisplayName(secondPath.c_str(), nullptr, &second, 0, nullptr))) {
        PCIDLIST_ABSOLUTE selected[] = {first, second};
        ComPtr<IShellItemArray> multiple;
        if (FAILED(SHCreateShellItemArrayFromIDLists(2, selected, &multiple))) ++failures;
        else { command->GetState(multiple.Get(), FALSE, &state); if (state != ECS_HIDDEN) ++failures; }
    } else ++failures;
    CoTaskMemFree(first); CoTaskMemFree(second);
    command->Release();
    if (DllCanUnloadNow() != S_OK) ++failures;
    CoUninitialize();
    std::wcout << L"검사 실패: " << failures << std::endl;
    return failures ? 1 : 0;
}
