#define UNICODE
#define _UNICODE
#include <windows.h>
#include <msiquery.h>
#include <tlhelp32.h>
#include <shlobj.h>
#include <string>
#include <cwchar>
#pragma comment(lib,"msi.lib")
#pragma comment(lib,"advapi32.lib")
#pragma comment(lib,"shell32.lib")
bool isFile(const std::wstring& path) {
    DWORD a=GetFileAttributesW(path.c_str());
    return a != INVALID_FILE_ATTRIBUTES && !(a & FILE_ATTRIBUTE_DIRECTORY);
}
bool x64Image(const std::wstring& path) {
    HANDLE file=CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr);
    if(file==INVALID_HANDLE_VALUE) return false;
    IMAGE_DOS_HEADER dos{}; DWORD size{},sig{}; IMAGE_FILE_HEADER header{};
    bool valid=ReadFile(file,&dos,sizeof dos,&size,nullptr) && size==sizeof dos && dos.e_magic==IMAGE_DOS_SIGNATURE && dos.e_lfanew>0 &&
        SetFilePointer(file,dos.e_lfanew,nullptr,FILE_BEGIN)!=INVALID_SET_FILE_POINTER &&
        ReadFile(file,&sig,sizeof sig,&size,nullptr) && size==sizeof sig && sig==IMAGE_NT_SIGNATURE &&
        ReadFile(file,&header,sizeof header,&size,nullptr) && size==sizeof header && header.Machine==IMAGE_FILE_MACHINE_AMD64;
    CloseHandle(file); return valid;
}
bool serviced(const std::wstring& root) {
    std::wstring base=root+L"\\shared\\Microsoft.WindowsDesktop.App\\";
    WIN32_FIND_DATAW entry{}; HANDLE search=FindFirstFileW((base+L"10.0.*").c_str(),&entry);
    if(search==INVALID_HANDLE_VALUE) return false;
    bool found=false;
    do {
        std::wstring version=entry.cFileName;
        if(version.size()<=5 || version.find_first_not_of(L"0123456789",5)!=std::wstring::npos || wcstoul(version.c_str()+5,nullptr,10)<16) continue;
        std::wstring core=root+L"\\shared\\Microsoft.NETCore.App\\"+version;
        found=isFile(base+version+L"\\System.Windows.Forms.dll") && isFile(base+version+L"\\Microsoft.WindowsDesktop.App.deps.json") &&
              isFile(core+L"\\System.Net.Sockets.dll") && x64Image(core+L"\\coreclr.dll");
    } while(!found && FindNextFileW(search,&entry));
    FindClose(search); return found;
}
// Only a single detected predecessor may own the existing advertised launcher.
// FindRelatedProducts runs before this action in both UI and execute sequences.
static bool predecessorShortcut(MSIHANDLE session, const std::wstring& path) {
    wchar_t prior[MAX_GUID_CHARS + 1]{};
    DWORD length = _countof(prior);
    if (MsiGetPropertyW(session, L"WIX_UPGRADE_DETECTED", prior, &length) != ERROR_SUCCESS ||
        length != MAX_GUID_CHARS) return false;

    wchar_t product[MAX_GUID_CHARS + 1]{}, component[MAX_GUID_CHARS + 1]{};
    wchar_t feature[MAX_FEATURE_CHARS + 1]{};
    if (MsiGetShortcutTargetW(path.c_str(), product, feature, component) != ERROR_SUCCESS ||
        _wcsicmp(prior, product) != 0 || wcscmp(feature, L"Application") != 0 ||
        _wcsicmp(component, L"{3E69448E-290F-5CC0-AA2B-755F9B6813BD}") != 0) return false;

    wchar_t related[MAX_GUID_CHARS + 1]{};
    for (DWORD i = 0; MsiEnumRelatedProductsW(L"{0FA41C93-8049-438A-9C30-4FB225B1AC94}", 0,
                                             i, related) == ERROR_SUCCESS; ++i) {
        if (_wcsicmp(product, related) == 0) return true;
    }
    return false;
}

// Refuse servicing the running edition before Windows Installer removes any files.
// Other editions use the same executable name, so compare the installed path as well.
static UINT checkEdition(MSIHANDLE session) {
    wchar_t folder[MAX_PATH]{};
    if (FAILED(SHGetFolderPathW(nullptr, CSIDL_PROGRAM_FILES, nullptr, SHGFP_TYPE_CURRENT, folder)))
        return ERROR_INSTALL_FAILURE;
    const std::wstring exe = std::wstring(folder) + L"\\Praetorian Systems\\mRemoteNG\\mRemoteNG.exe";
    bool running = false;
    if (isFile(exe)) {
        HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE) return ERROR_INSTALL_FAILURE;
        PROCESSENTRY32W item{};
        item.dwSize = sizeof(item);
        for (BOOL next = Process32FirstW(snapshot, &item); next; next = Process32NextW(snapshot, &item)) {
            if (_wcsicmp(item.szExeFile, L"mRemoteNG.exe") != 0) continue;
            HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, item.th32ProcessID);
            if (!process) {
                // A process may exit between enumeration and OpenProcess.
                running = GetLastError() != ERROR_INVALID_PARAMETER;
            } else {
                wchar_t image[32768]{};
                DWORD size = ARRAYSIZE(image);
                running = !QueryFullProcessImageNameW(process, 0, image, &size) ||
                          _wcsicmp(image, exe.c_str()) == 0;
                CloseHandle(process);
            }
            if (running) break;
        }
        CloseHandle(snapshot);
    }
    if (MsiSetPropertyW(session, L"EditionRunning", running ? L"1" : nullptr) != ERROR_SUCCESS)
        return ERROR_INSTALL_FAILURE;
    if (FAILED(SHGetFolderPathW(nullptr, CSIDL_COMMON_DESKTOPDIRECTORY, nullptr, SHGFP_TYPE_CURRENT, folder)))
        return ERROR_INSTALL_FAILURE;
    const auto link = std::wstring(folder) + L"\\mRemoteNG - Praetorian Systems.lnk";
    const DWORD attributes = GetFileAttributesW(link.c_str());
    bool occupied = true;
    if (attributes == INVALID_FILE_ATTRIBUTES) {
        const DWORD error = GetLastError();
        occupied = error != ERROR_FILE_NOT_FOUND && error != ERROR_PATH_NOT_FOUND;
    } else if (!(attributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT))) {
        occupied = !predecessorShortcut(session, link);
    }
    return MsiSetPropertyW(session, L"DesktopNameInUse", occupied ? L"1" : nullptr);
}

extern "C" __declspec(dllexport) UINT __stdcall DetectRuntime(MSIHANDLE session) {
    if (checkEdition(session) != ERROR_SUCCESS) return ERROR_INSTALL_FAILURE;
    wchar_t root[32768]{}; DWORD bytes=sizeof root;
    bool ok=false;
    if(RegGetValueW(HKEY_LOCAL_MACHINE,L"SOFTWARE\\dotnet\\Setup\\InstalledVersions\\x64",L"InstallLocation",
       RRF_RT_REG_SZ|RRF_SUBKEY_WOW6432KEY,nullptr,root,&bytes)==ERROR_SUCCESS) ok=serviced(root);
    if(!ok && SUCCEEDED(SHGetFolderPathW(nullptr,CSIDL_PROGRAM_FILES,nullptr,SHGFP_TYPE_CURRENT,root))) ok=serviced(std::wstring(root)+L"\\dotnet");
    return MsiSetPropertyW(session,L"PathBDesktopReady",ok?L"1":nullptr);
}