#define _WIN32_MSI 500
#include <windows.h>
#include <msi.h>
#include <msiquery.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <string>

#pragma comment(lib, "msi.lib")
#pragma comment(lib, "uuid.lib")
#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")

static bool DirectoryExists(const std::wstring& path)
{
    DWORD attr = GetFileAttributesW(path.c_str());
    return attr != INVALID_FILE_ATTRIBUTES && (attr & FILE_ATTRIBUTE_DIRECTORY);
}

extern "C" __declspec(dllexport) UINT __stdcall PickFolder(MSIHANDLE hInstall)
{
    wchar_t buf[1024] = L"";
    DWORD len = 1024;
    std::wstring current;
    if (MsiGetPropertyW(hInstall, L"INSTALLFOLDER", buf, &len) == ERROR_SUCCESS)
    {
        current.assign(buf);
        while (!current.empty() && current.back() == L'\\')
        {
            current.pop_back();
        }
    }

    HRESULT hrInit = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    IFileDialog* dlg = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&dlg));
    if (SUCCEEDED(hr))
    {
        DWORD opts = 0;
        if (SUCCEEDED(dlg->GetOptions(&opts)))
        {
            dlg->SetOptions(opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
        }
        dlg->SetTitle(L"\u9009\u62E9\u5B89\u88C5\u4F4D\u7F6E");

        std::wstring initial = current;
        if (!initial.empty() && !DirectoryExists(initial))
        {
            size_t pos = initial.find_last_of(L'\\');
            if (pos != std::wstring::npos)
            {
                initial = initial.substr(0, pos);
            }
        }
        if (!initial.empty() && DirectoryExists(initial))
        {
            IShellItem* folder = nullptr;
            if (SUCCEEDED(SHCreateItemFromParsingName(initial.c_str(), nullptr, IID_PPV_ARGS(&folder))))
            {
                dlg->SetFolder(folder);
                folder->Release();
            }
        }

        hr = dlg->Show(nullptr);
        if (hr == S_OK)
        {
            IShellItem* result = nullptr;
            if (SUCCEEDED(dlg->GetResult(&result)))
            {
                PWSTR path = nullptr;
                if (SUCCEEDED(result->GetDisplayName(SIGDN_FILESYSPATH, &path)))
                {
                    std::wstring p = path;
                    if (!p.empty() && p.back() != L'\\')
                    {
                        p += L'\\';
                    }
                    MsiSetPropertyW(hInstall, L"PICKEDFOLDER", p.c_str());
                    CoTaskMemFree(path);
                }
                result->Release();
            }
        }
        dlg->Release();
    }
    if (SUCCEEDED(hrInit))
    {
        CoUninitialize();
    }
    return ERROR_SUCCESS;
}

static const wchar_t* kUpgradeCode = L"{0B45969C-3C69-4598-9AD0-A1E24F1A71A9}";

static bool IsExistingDirectory(const std::wstring& path)
{
    DWORD attr = GetFileAttributesW(path.c_str());
    return attr != INVALID_FILE_ATTRIBUTES && (attr & FILE_ATTRIBUTE_DIRECTORY);
}

static bool TrySuggestFromComponentPath(MSIHANDLE hInstall)
{
    wchar_t oldProduct[64] = L"";
    if (MsiEnumRelatedProductsW(kUpgradeCode, 0, 0, oldProduct) != ERROR_SUCCESS)
    {
        return false;
    }

    MSIHANDLE db = MsiGetActiveDatabase(hInstall);
    if (!db)
    {
        return false;
    }

    wchar_t componentId[64] = L"";
    MSIHANDLE view = 0;
    if (MsiDatabaseOpenViewW(db, L"SELECT `ComponentId`, `KeyPath` FROM `Component`", &view) == ERROR_SUCCESS)
    {
        if (MsiViewExecute(view, 0) == ERROR_SUCCESS)
        {
            MSIHANDLE rec = 0;
            while (!*componentId && MsiViewFetch(view, &rec) == ERROR_SUCCESS)
            {
                wchar_t keyPath[256] = L"";
                DWORD klen = 256;
                MsiRecordGetStringW(rec, 2, keyPath, &klen);
                if (wcscmp(keyPath, L"MainExe") == 0)
                {
                    DWORD clen = 64;
                    MsiRecordGetStringW(rec, 1, componentId, &clen);
                }
                MsiCloseHandle(rec);
            }
        }
        MsiViewClose(view);
        MsiCloseHandle(view);
    }
    MsiCloseHandle(db);
    if (!*componentId)
    {
        return false;
    }

    wchar_t path[1024] = L"";
    DWORD plen = 1024;
    if (MsiGetComponentPathW(oldProduct, componentId, path, &plen) != INSTALLSTATE_LOCAL)
    {
        return false;
    }

    std::wstring dir(path);
    size_t pos = dir.find_last_of(L'\\');
    if (pos == std::wstring::npos || pos == 0)
    {
        return false;
    }
    dir.resize(pos + 1);
    if (!IsExistingDirectory(dir))
    {
        return false;
    }

    MsiSetPropertyW(hInstall, L"SUGGESTEDINSTALLDIR", dir.c_str());
    return true;
}

extern "C" __declspec(dllexport) UINT __stdcall DetectPreviousInstall(MSIHANDLE hInstall)
{
    MsiSetPropertyW(hInstall, L"SUGGESTEDINSTALLDIR", L"");

    if (TrySuggestFromComponentPath(hInstall))
    {
        return ERROR_SUCCESS;
    }

    wchar_t remembered[1024] = L"";
    DWORD rlen = 1024;
    if (MsiGetPropertyW(hInstall, L"REMEMBEREDINSTALLDIR", remembered, &rlen) != ERROR_SUCCESS || !*remembered)
    {
        return ERROR_SUCCESS;
    }

    std::wstring dir(remembered);
    if (dir.back() != L'\\')
    {
        dir += L'\\';
    }
    if (!IsExistingDirectory(dir))
    {
        return ERROR_SUCCESS;
    }

    MsiSetPropertyW(hInstall, L"SUGGESTEDINSTALLDIR", dir.c_str());
    return ERROR_SUCCESS;
}
