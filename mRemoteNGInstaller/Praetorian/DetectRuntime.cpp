#define UNICODE
#define _UNICODE
#include <windows.h>
#include <msiquery.h>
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
extern "C" __declspec(dllexport) UINT __stdcall DetectRuntime(MSIHANDLE session) {
    wchar_t root[32768]{}; DWORD bytes=sizeof root;
    bool ok=false;
    if(RegGetValueW(HKEY_LOCAL_MACHINE,L"SOFTWARE\\dotnet\\Setup\\InstalledVersions\\x64",L"InstallLocation",
       RRF_RT_REG_SZ|RRF_SUBKEY_WOW6432KEY,nullptr,root,&bytes)==ERROR_SUCCESS) ok=serviced(root);
    if(!ok && SUCCEEDED(SHGetFolderPathW(nullptr,CSIDL_PROGRAM_FILES,nullptr,SHGFP_TYPE_CURRENT,root))) ok=serviced(std::wstring(root)+L"\\dotnet");
    return MsiSetPropertyW(session,L"PathBDesktopReady",ok?L"1":nullptr);
}