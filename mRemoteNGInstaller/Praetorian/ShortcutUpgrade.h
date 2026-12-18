#pragma once
#include <shobjidl.h>
#include <propkey.h>
#include <propvarutil.h>
#include <wrl/client.h>
#include <thread>
#include <knownfolders.h>
#include <userenv.h>
#pragma comment(lib,"userenv.lib")
#include <memory>
#include <fstream>
#pragma comment(lib,"ole32.lib")
#pragma comment(lib,"uuid.lib")
#pragma comment(lib,"propsys.lib")

namespace EditionLinks {
using Microsoft::WRL::ComPtr;
constexpr auto AppId = L"PraetorianSystems.mRemoteNG";
constexpr auto Launcher = L"{3E69448E-290F-5CC0-AA2B-755F9B6813BD}";
constexpr auto Links = L"{CA3F21EB-40CC-458E-9452-3DB77D56D67A}";

inline bool regular(const std::wstring& path) {
    DWORD a = GetFileAttributesW(path.c_str());
    return a != INVALID_FILE_ATTRIBUTES && !(a & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT));
}

inline bool editionLink(const std::wstring& file, const std::wstring& target) {
    if (!regular(file)) return false;
    ComPtr<IShellLinkW> link;
    ComPtr<IPersistFile> persist;
    ComPtr<IPropertyStore> properties;
    if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link))) ||
        FAILED(link.As(&persist)) || FAILED(persist->Load(file.c_str(), STGM_READ)) ||
        FAILED(link.As(&properties))) return false;
    wchar_t args[2048]{}, path[MAX_PATH]{};
    if (FAILED(link->GetArguments(args, ARRAYSIZE(args))) || args[0]) return false;
    if (!target.empty() && (link->GetPath(path, ARRAYSIZE(path), nullptr, SLGP_RAWPATH) != S_OK ||
        _wcsicmp(path, target.c_str()) != 0)) return false;
    PROPVARIANT value{};
    bool same = SUCCEEDED(properties->GetValue(PKEY_AppUserModel_ID, &value)) &&
        value.vt == VT_LPWSTR && value.pwszVal && wcscmp(value.pwszVal, AppId) == 0;
    PropVariantClear(&value);
    return same;
}

inline bool ownsDirectShortcut(const wchar_t* prior, const std::wstring& path) {
    INSTALLSTATE state = INSTALLSTATE_UNKNOWN;
    if (MsiQueryComponentStateW(prior, nullptr, MSIINSTALLCONTEXT_MACHINE, Links, &state) != ERROR_SUCCESS ||
        state != INSTALLSTATE_LOCAL) return false;
    wchar_t exe[MAX_PATH]{};
    DWORD length = ARRAYSIZE(exe);
    if (MsiGetComponentPathW(prior, Launcher, exe, &length) != INSTALLSTATE_LOCAL) return false;
    auto hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    bool ok = (SUCCEEDED(hr) || hr == RPC_E_CHANGED_MODE) && editionLink(path, exe);
    if (SUCCEEDED(hr)) CoUninitialize();
    return ok;
}

inline bool legacy(const std::wstring& path) {
    wchar_t product[MAX_GUID_CHARS+1]{}, component[MAX_GUID_CHARS+1]{}, feature[MAX_FEATURE_CHARS+1]{};
    if (!regular(path) || MsiGetShortcutTargetW(path.c_str(), product, feature, component) != ERROR_SUCCESS ||
        wcscmp(feature, L"Application") || _wcsicmp(component, Launcher)) return false;
    return (!_wcsicmp(product,L"{AB0146D1-7F3B-47DE-A629-E5EB5D7C1F29}") ||
            !_wcsicmp(product,L"{56876170-5453-420A-88C6-90A88ECE5368}") ||
            !_wcsicmp(product,L"{90537E85-612D-44CB-BE06-FB362BDC2A93}")) && editionLink(path, L"");
}

// Keep the profile tied to the verified token. Never fall back to the installer profile.
struct Folders {
    std::wstring roaming, files;
};

enum class Lookup { Shell, Worker, Local, Denied };
inline bool folder(const std::wstring& path);

// Accept only the unredirected AppData registration for this profile. Do not
// expand caller-supplied environment variables or use an installer profile.
inline bool localRegistration(const std::wstring& root, const std::wstring& value, DWORD type) {
    if (root.size()<4 || root[1]!=L':' || root[2]!=L'\\' || root.back()==L'\\' ||
        value.find(L'\0')!=std::wstring::npos) return false;
    return (type==REG_EXPAND_SZ && !_wcsicmp(value.c_str(),L"%USERPROFILE%\\AppData\\Roaming")) ||
           ((type==REG_SZ || type==REG_EXPAND_SZ) &&
             !_wcsicmp(value.c_str(),(root+L"\\AppData\\Roaming").c_str()));
}

inline bool registeredLocalRoaming(HANDLE worker, std::wstring& out) {
    wchar_t root[MAX_PATH]{}, raw[MAX_PATH]{};
    DWORD chars=ARRAYSIZE(root), bytes=sizeof raw, type=0;
    if (!GetUserProfileDirectoryW(worker,root,&chars)) return false;
    HKEY hive=nullptr;
    if (RegOpenCurrentUser(KEY_READ,&hive)!=ERROR_SUCCESS) return false;
    const auto rc=RegGetValueW(hive,L"Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\User Shell Folders",
        L"AppData",RRF_RT_REG_SZ|RRF_RT_REG_EXPAND_SZ|RRF_NOEXPAND,&type,raw,&bytes);
    RegCloseKey(hive);
    if (rc!=ERROR_SUCCESS || bytes<sizeof(wchar_t) || bytes%sizeof(wchar_t) ||
        !localRegistration(root,std::wstring(raw,bytes/sizeof(wchar_t)-1),type)) return false;
    const std::wstring app=std::wstring(root)+L"\\AppData";
    if (!folder(root) || !folder(app) || !folder(app+L"\\Roaming")) return false;
    out=app+L"\\Roaming";
    return true;
}

// A linked handle can be usable for impersonation but fail Shell lookup.
// Reopen only our own worker and require its non-elevated logon to match.
inline bool workerMatches(HANDLE expected, HANDLE worker) {
    TOKEN_STATISTICS a{}, b{};
    TOKEN_ELEVATION e{};
    DWORD size=0;
    return GetTokenInformation(expected,TokenStatistics,&a,sizeof a,&size) &&
           GetTokenInformation(worker,TokenStatistics,&b,sizeof b,&size) &&
           b.TokenType==TokenImpersonation && b.ImpersonationLevel>=SecurityImpersonation &&
           a.AuthenticationId.HighPart==b.AuthenticationId.HighPart &&
           a.AuthenticationId.LowPart==b.AuthenticationId.LowPart &&
           GetTokenInformation(worker,TokenElevation,&e,sizeof e,&size) && !e.TokenIsElevated;
}

inline int resolveFolders(HANDLE user, Folders& paths, HRESULT& error,
                          decltype(&SHGetKnownFolderPath) lookup = SHGetKnownFolderPath,
                          Lookup* route = nullptr) {
    if (!user) { error = E_INVALIDARG; return -12; }
    auto get = [&](REFKNOWNFOLDERID id, HANDLE account, std::wstring& target) {
        PWSTR raw = nullptr;
        error = lookup(id, KF_FLAG_DEFAULT, account, &raw);
        std::unique_ptr<wchar_t, decltype(&CoTaskMemFree)> owned(raw, CoTaskMemFree);
        if (FAILED(error)) return false;
        if (!raw || !raw[0]) { error = E_UNEXPECTED; return false; }
        target.assign(raw);
        return true;
    };
    if (!get(FOLDERID_RoamingAppData, user, paths.roaming)) {
        if (error!=E_ACCESSDENIED || !route) return -12;
        *route=Lookup::Denied;
        HANDLE handle=nullptr;
        if (!OpenThreadToken(GetCurrentThread(),TOKEN_QUERY|TOKEN_IMPERSONATE|TOKEN_DUPLICATE,TRUE,&handle)) {
            error=HRESULT_FROM_WIN32(GetLastError()); return -12;
        }
        std::unique_ptr<void, decltype(&CloseHandle)> worker(handle,CloseHandle);
        if (!workerMatches(user,handle)) return -12;
        if (get(FOLDERID_RoamingAppData,handle,paths.roaming)) *route=Lookup::Worker;
        else if (error==E_ACCESSDENIED && registeredLocalRoaming(handle,paths.roaming)) *route=Lookup::Local;
        else return -12;
    }
    if (!get(FOLDERID_ProgramFilesX64, nullptr, paths.files)) return -14;
    return 0;
}

enum class Phase { Change, Undo, Commit };

inline bool folder(const std::wstring& path) {
    const DWORD a=GetFileAttributesW(path.c_str());
    return a!=INVALID_FILE_ATTRIBUTES && (a&FILE_ATTRIBUTE_DIRECTORY) && !(a&FILE_ATTRIBUTE_REPARSE_POINT);
}

inline bool sameBytes(const std::wstring& a, const std::wstring& b) {
    if (!regular(a) || !regular(b)) return false;
    std::ifstream left(a, std::ios::binary|std::ios::ate), right(b, std::ios::binary|std::ios::ate);
    const auto size=left.tellg();
    if (size<=0 || size>1048576 || size!=right.tellg()) return false;
    left.seekg(0); right.seekg(0);
    std::string x(static_cast<size_t>(size),'\0'), y(x);
    return left.read(&x[0],size) && right.read(&y[0],size) && x==y;
}

// The public Start link is still advertised here and will be removed by the
// old product. Build a direct link only inside the new user transaction folder.
inline bool createDirectLink(const std::wstring& file, const std::wstring& exe) {
    if (!regular(exe) || GetFileAttributesW(file.c_str())!=INVALID_FILE_ATTRIBUTES ||
        GetLastError()!=ERROR_FILE_NOT_FOUND) return false;
    const auto split=exe.find_last_of(L'\\');
    if (split==std::wstring::npos) return false;
    ComPtr<IShellLinkW> link;
    ComPtr<IPersistFile> persist;
    ComPtr<IPropertyStore> properties;
    if (FAILED(CoCreateInstance(CLSID_ShellLink,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&link))) ||
        FAILED(link.As(&persist)) || FAILED(link.As(&properties)) ||
        FAILED(link->SetPath(exe.c_str())) ||
        FAILED(link->SetWorkingDirectory(exe.substr(0,split).c_str())) ||
        FAILED(link->SetDescription(L"mRemoteNG - Praetorian Systems Edition")) ||
        FAILED(link->SetIconLocation(exe.c_str(),0))) return false;
    PROPVARIANT id{};
    if (FAILED(InitPropVariantFromString(AppId,&id))) return false;
    HRESULT hr=properties->SetValue(PKEY_AppUserModel_ID,id);
    PropVariantClear(&id);
    return SUCCEEDED(hr) && SUCCEEDED(properties->Commit()) &&
        SUCCEEDED(persist->Save(file.c_str(),TRUE)) && editionLink(file,exe);
}

// The directory is private to this MSI transaction. Keep the original bytes
// through commit and never restore over a subsequent user edit or a missing pin.
inline int migrate(const std::wstring& dir, const std::wstring& exe, const std::wstring& stash,
                   Phase phase, bool (*eligible)(const std::wstring&)=legacy) {
    const bool change=phase==Phase::Change;
    const auto direct=stash+L"\\replacement.lnk";
    if (!change && !folder(stash)) return 0;
    if (phase!=Phase::Commit && !folder(dir)) return -3;
    const auto scan=change ? dir : stash;
    WIN32_FIND_DATAW data{};
    HANDLE search=FindFirstFileW((scan+L"\\mRemoteNG*.lnk").c_str(), &data);
    if (search==INVALID_HANDLE_VALUE) {
        const DWORD error=GetLastError();
        if (!change && error==ERROR_FILE_NOT_FOUND) {
            if (editionLink(direct,exe) && !DeleteFileW(direct.c_str())) return -21;
            if (!RemoveDirectoryW(stash.c_str())) return -21;
        }
        return error==ERROR_FILE_NOT_FOUND ? 0 : -3;
    }
    int count=0;
    do {
        const auto pin=dir+L"\\"+data.cFileName;
        const auto saved=stash+L"\\"+data.cFileName;
        if (change) {
            if (!eligible(pin)) continue;
            if (count==0) {
                if (!CreateDirectoryW(stash.c_str(),nullptr)) { count=-15; break; }
                if (!folder(stash) || !createDirectLink(direct,exe)) {
                    RemoveDirectoryW(stash.c_str());
                    count=-2; break;
                }
            }
            if (!folder(stash) || !CopyFileW(pin.c_str(),saved.c_str(),TRUE)) { count=-16; break; }
            const auto temp=stash+L"\\staged.tmp";
            if (!CopyFileW(direct.c_str(),temp.c_str(),TRUE)) { count=-4; break; }
            if (!eligible(pin) || !sameBytes(saved,pin) || !sameBytes(temp,direct) ||
                !editionLink(temp,exe) ||
                !MoveFileExW(temp.c_str(),pin.c_str(),MOVEFILE_REPLACE_EXISTING|MOVEFILE_WRITE_THROUGH)) {
                DeleteFileW(temp.c_str());
                count=-5; break;
            }
        } else {
            if (!regular(saved)) { count=-17; break; }
            if (phase==Phase::Commit || sameBytes(pin,saved)) {
                if (!DeleteFileW(saved.c_str())) { count=-18; break; }
                ++count; continue;
            }
            if (!editionLink(direct,exe) || !sameBytes(pin,direct) || !eligible(saved) ||
                !MoveFileExW(saved.c_str(),pin.c_str(),MOVEFILE_REPLACE_EXISTING|MOVEFILE_WRITE_THROUGH)) {
                count=-19; break;
            }
        }
        SHChangeNotify(SHCNE_UPDATEITEM,SHCNF_PATHW|SHCNF_FLUSH,pin.c_str(),nullptr);
        ++count;
    } while (FindNextFileW(search,&data));
    if (count>=0 && GetLastError()!=ERROR_NO_MORE_FILES) count=-20;
    FindClose(search);
    if (!change && count>=0) {
        if (!regular(direct) || !DeleteFileW(direct.c_str()) || !RemoveDirectoryW(stash.c_str())) count=-21;
    }
    return count;
}

inline int refresh(HANDLE user, HRESULT& error, Phase phase, const std::wstring& tx, Lookup& route) {
    Folders paths;
    const int result=resolveFolders(user,paths,error,SHGetKnownFolderPath,&route);
    if (result) return result;
    const auto exe=paths.files+L"\\Praetorian Systems\\mRemoteNG\\mRemoteNG.exe";
    const auto dir=paths.roaming+L"\\Microsoft\\Internet Explorer\\Quick Launch\\User Pinned\\TaskBar";
    return migrate(dir,exe,paths.roaming+L"\\Praetorian-pin-"+tx,phase);
}

// Never parse or replace profile links as an elevated installer or service account.
// A dedicated thread keeps impersonation separate from Windows Installer's caller.
inline int asUser(HRESULT& error, Phase phase, const std::wstring& tx, Lookup& route) {
    HANDLE token = nullptr;
    if (!OpenThreadToken(GetCurrentThread(),TOKEN_QUERY|TOKEN_DUPLICATE|TOKEN_IMPERSONATE,TRUE,&token)) {
        if (GetLastError()!=ERROR_NO_TOKEN ||
            !OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY|TOKEN_DUPLICATE|TOKEN_IMPERSONATE,&token)) return -6;
    }
    TOKEN_ELEVATION elevation{};
    DWORD bytes=0;
    if (!GetTokenInformation(token,TokenElevation,&elevation,sizeof elevation,&bytes)) { CloseHandle(token); return -7; }
    if (elevation.TokenIsElevated) {
        TOKEN_LINKED_TOKEN linked{};
        bool ok=GetTokenInformation(token,TokenLinkedToken,&linked,sizeof linked,&bytes)!=FALSE;
        CloseHandle(token);
        if (!ok) return -8;
        token=linked.LinkedToken;
    }
    int result=-9;
    if (GetTokenInformation(token,TokenElevation,&elevation,sizeof elevation,&bytes) && !elevation.TokenIsElevated) {
        std::thread worker([&] {
            if (!ImpersonateLoggedOnUser(token)) return;
            HRESULT hr=CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED);
            if (SUCCEEDED(hr)) {
                try { result=refresh(token,error,phase,tx,route); } catch (...) { result=-10; }
                CoUninitialize();
            }
            RevertToSelf();
        });
        worker.join();
    }
    CloseHandle(token);
    return result;
}
}

extern "C" __declspec(dllexport) UINT __stdcall RefreshEditionPin(MSIHANDLE session) {
    int result=-11;
    HRESULT error = S_OK;
    using EditionLinks::Phase;
    using EditionLinks::Lookup;
    Lookup route=Lookup::Shell;
    const Phase phase=MsiGetMode(session,MSIRUNMODE_ROLLBACK) ? Phase::Undo :
                      MsiGetMode(session,MSIRUNMODE_COMMIT) ? Phase::Commit : Phase::Change;
    wchar_t id[39]{}, canonical[39]{};
    DWORD chars=ARRAYSIZE(id);
    GUID tx{};
    if (MsiGetPropertyW(session,L"CustomActionData",id,&chars)==ERROR_SUCCESS && chars==38 &&
        SUCCEEDED(CLSIDFromString(id,&tx)) && StringFromGUID2(tx,canonical,ARRAYSIZE(canonical))==39 &&
        wcscmp(id,canonical)==0) {
        try { result=EditionLinks::asUser(error,phase,id,route); } catch (...) {}
    }
    if (route!=Lookup::Shell) {
        PMSIHANDLE detail=MsiCreateRecord(1);
        MsiRecordSetStringW(detail,0,L"Praetorian pin RoamingAppData 0x80070005, same-user retry: [1]");
        MsiRecordSetStringW(detail,1,route==Lookup::Worker ? L"worker known folder" :
            route==Lookup::Local ? L"verified local registration" : L"unavailable");
        MsiProcessMessage(session,INSTALLMESSAGE_INFO,detail);
    }
    if (result == -12 || result == -14) {
        const wchar_t* stage = result == -12 ? L"RoamingAppData" : L"ProgramFilesX64";
        wchar_t status[16]{};
        swprintf_s(status,L"0x%08X",static_cast<unsigned>(error));
        PMSIHANDLE detail = MsiCreateRecord(2);
        MsiRecordSetStringW(detail,0,L"Praetorian pin folder [1] unavailable, HRESULT [2]");
        MsiRecordSetStringW(detail,1,stage);
        MsiRecordSetStringW(detail,2,status);
        MsiProcessMessage(session,INSTALLMESSAGE_INFO,detail);
    }
    PMSIHANDLE record = MsiCreateRecord(1);
    MsiRecordSetStringW(record,0,phase==Phase::Change ? L"Praetorian pin conversion count (negative indicates unavailable): [1]" :
        phase==Phase::Undo ? L"Praetorian pin rollback count: [1]" : L"Praetorian pin cleanup count: [1]");
    MsiRecordSetInteger(record,1,result);
    MsiProcessMessage(session,INSTALLMESSAGE_INFO,record);
    return ERROR_SUCCESS;
}
