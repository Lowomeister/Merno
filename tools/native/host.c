// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors
// Native Win32 entry point. No CLR is loaded until the protected child is created.
#ifndef UNICODE
#define UNICODE
#endif
#define _UNICODE
#include <windows.h>
#include <sddl.h>
#include <aclapi.h>
#include <shlobj.h>
#include <shellapi.h>
#include <bcrypt.h>
#include <wchar.h>
#include <wctype.h>
#include <stdio.h>

static __typeof__(&BCryptGenRandom) rng;
static __typeof__(&BCryptOpenAlgorithmProvider) hash_open;
static __typeof__(&BCryptCreateHash) hash_create;
static __typeof__(&BCryptHashData) hash_data;
static __typeof__(&BCryptFinishHash) hash_finish;
static __typeof__(&BCryptDestroyHash) hash_destroy;
static __typeof__(&BCryptCloseAlgorithmProvider) hash_close;
#define BCryptGenRandom rng
#define BCryptOpenAlgorithmProvider hash_open
#define BCryptCreateHash hash_create
#define BCryptHashData hash_data
#define BCryptFinishHash hash_finish
#define BCryptDestroyHash hash_destroy
#define BCryptCloseAlgorithmProvider hash_close

// Без PACKAGE_CHECK — запускатель Merno.exe в Program Files\Merno (ставит его Inno, tools/installer/Merno.iss).
// С PACKAGE_CHECK — Merno.Setup.Test.exe для tools/native/smoke.py: только сверяет файлы комплекта с хешами из payload.h.
#ifdef PACKAGE_CHECK
#include "payload.h"
#endif

static WCHAR root[MAX_PATH], self[MAX_PATH];
static PSECURITY_DESCRIPTOR sd;
static SECURITY_ATTRIBUTES sa;
static int elevated(void);
static void fail(const WCHAR *message) { MessageBoxW(NULL,message,L"Merno",MB_OK|MB_ICONERROR); ExitProcess(1); }
static int trusted_sid(PSID sid) {
    PSID installer=NULL;
    int special=ConvertStringSidToSidW(L"S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464",&installer)&&EqualSid(sid,installer);
    if(installer) LocalFree(installer);
    return special||IsWellKnownSid(sid,WinBuiltinAdministratorsSid)||IsWellKnownSid(sid,WinLocalSystemSid);
}
static int trusted_acl_reason(const WCHAR *path, int require_protected, const WCHAR **reason) {
    DWORD attributes=GetFileAttributesW(path);
    if(attributes==INVALID_FILE_ATTRIBUTES) { if(reason) *reason=L"путь не найден или недоступен"; return 0; }
    if(attributes&FILE_ATTRIBUTE_REPARSE_POINT) { if(reason) *reason=L"обнаружена символьная ссылка (reparse point)"; return 0; }
    PSID owner=NULL; PACL acl=NULL; PSECURITY_DESCRIPTOR descriptor=NULL;
    if(GetNamedSecurityInfoW((LPWSTR)path,SE_FILE_OBJECT,OWNER_SECURITY_INFORMATION|DACL_SECURITY_INFORMATION,&owner,NULL,&acl,NULL,&descriptor)!=ERROR_SUCCESS) {
        if(reason) *reason=L"не удалось прочитать права доступа (ACL)"; return 0;
    }
    int ok=1;
    const WCHAR *why=NULL;
    if(!trusted_sid(owner)) { ok=0; why=L"недоверенный владелец (нужны Администраторы, SYSTEM или TrustedInstaller)"; }
    else if(acl==NULL || acl->AceCount==0) { ok=0; why=L"пустой список прав доступа (DACL)"; }
    if(ok && require_protected) {
        SECURITY_DESCRIPTOR_CONTROL control=0; DWORD revision=0;
        if(!GetSecurityDescriptorControl(descriptor,&control,&revision) || !(control&SE_DACL_PROTECTED)) {
            ok=0; why=L"не отключено наследование прав на папке установки";
        }
    }
    for(DWORD i=0;ok && i<acl->AceCount;i++) {
        ACE_HEADER *header=NULL;
        if(!GetAce(acl,i,(void**)&header) || !header) { ok=0; why=L"не удалось прочитать запись в правах доступа (ACL)"; break; }
        if(header->AceFlags&INHERIT_ONLY_ACE) continue;
        if(header->AceType==ACCESS_ALLOWED_ACE_TYPE) {
            ACCESS_ALLOWED_ACE *ace=(ACCESS_ALLOWED_ACE*)header;
            DWORD writes=FILE_WRITE_DATA|FILE_APPEND_DATA|FILE_WRITE_EA|FILE_WRITE_ATTRIBUTES|DELETE|FILE_DELETE_CHILD|WRITE_DAC|WRITE_OWNER|GENERIC_WRITE|GENERIC_ALL;
            if((ace->Mask&writes) && !trusted_sid((PSID)&ace->SidStart)) {
                ok=0; why=L"у обычного пользователя есть права на запись или удаление";
            }
        } else if(header->AceType!=ACCESS_DENIED_ACE_TYPE) {
            ok=0; why=L"неподдерживаемый тип записи в правах доступа (ACL)";
        }
    }
    LocalFree(descriptor);
    if(!ok && reason) *reason=why;
    return ok;
}
static int trusted_acl(const WCHAR *path, int require_protected) { return trusted_acl_reason(path, require_protected, NULL); }
static int trusted(const WCHAR *path) { return trusted_acl(path, 0); }
static int tree(const WCHAR *path) {
    if(!trusted(path)) return 0;
    WCHAR pattern[MAX_PATH];if(_snwprintf(pattern,MAX_PATH,L"%ls\\*",path)<0)return 0;
    WIN32_FIND_DATAW data;HANDLE search=FindFirstFileW(pattern,&data);if(search==INVALID_HANDLE_VALUE)return 0;
    int ok=1;
    do {
        if(!wcscmp(data.cFileName,L".")||!wcscmp(data.cFileName,L".."))continue;
        WCHAR child[MAX_PATH];if(_snwprintf(child,MAX_PATH,L"%ls\\%ls",path,data.cFileName)<0){ok=0;break;}
        if(!trusted(child)||((data.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY)&&!tree(child))){ok=0;break;}
    }while(FindNextFileW(search,&data));
    FindClose(search);return ok;
}
static void join(WCHAR *out,const WCHAR *a,const WCHAR *b) {
    if(_snwprintf(out,MAX_PATH,L"%ls\\%ls",a,b)<0) fail(L"Слишком длинный путь установки.");
}
static void directory(const WCHAR *path) {
    if(!CreateDirectoryW(path,&sa) && GetLastError()!=ERROR_ALREADY_EXISTS) fail(L"Не удалось создать защищённую папку.");
    if(!trusted(path)) fail(L"Папка установки не прошла проверку безопасности.");
}
static void clear_overrides(void) {
    LPWCH block=GetEnvironmentStringsW();
    for(LPWCH item=block;item && *item;item+=wcslen(item)+1) {
        if(!_wcsnicmp(item,L"COR_",4)||!_wcsnicmp(item,L"CORECLR_",8)||!_wcsnicmp(item,L"DOTNET_",7)||!_wcsnicmp(item,L"COMPLUS_",8)) {
            WCHAR name[512]; const WCHAR *equal=wcschr(item,L'=');
            if(equal && equal-item<511) { wcsncpy(name,item,equal-item); name[equal-item]=0; SetEnvironmentVariableW(name,NULL); }
        }
    }
    if(block) FreeEnvironmentStringsW(block);
}
static void environment(void) {
    clear_overrides();
    if(elevated()) {
        WCHAR work[MAX_PATH], temp[MAX_PATH];
        join(work,root,L"work"); directory(work);
        unsigned char random[16]; if(BCryptGenRandom(NULL,random,sizeof random,BCRYPT_USE_SYSTEM_PREFERRED_RNG)) fail(L"Не удалось подготовить временную папку.");
        WCHAR name[64]; _snwprintf(name,64,L"native-%lu-%02x%02x%02x%02x%02x%02x%02x%02x",GetCurrentProcessId(),random[0],random[1],random[2],random[3],random[4],random[5],random[6],random[7]);
        join(temp,work,name); directory(temp);
        SetEnvironmentVariableW(L"TEMP",temp); SetEnvironmentVariableW(L"TMP",temp);
    }
    WCHAR sys[MAX_PATH], modules[2*MAX_PATH];
    GetSystemDirectoryW(sys,MAX_PATH);
    WCHAR programFiles[MAX_PATH]; SHGetFolderPathW(NULL,CSIDL_PROGRAM_FILES,NULL,SHGFP_TYPE_CURRENT,programFiles);
    _snwprintf(modules,2*MAX_PATH,L"%ls\\WindowsPowerShell\\v1.0\\Modules;%ls\\WindowsPowerShell\\Modules",sys,programFiles);
    SetEnvironmentVariableW(L"PSModulePath",modules);
    SetEnvironmentVariableW(L"DOTNET_EnableDiagnostics",L"0");
    SetEnvironmentVariableW(L"DOTNET_EnableDiagnostics_Profiler",L"0");
    SetDllDirectoryW(L"");
}
static const WCHAR *arguments(void) {
    const WCHAR *p=GetCommandLineW();
    if(*p==L'"') { p++; while(*p && *p!=L'"') p++; if(*p) p++; }
    else while(*p && *p!=L' ') p++;
    while(*p==L' ') p++; return p;
}
static int elevated(void) {
    HANDLE token; TOKEN_ELEVATION value; DWORD size;
    if(!OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&token)) return 0;
    int ok=GetTokenInformation(token,TokenElevation,&value,sizeof value,&size)&&value.TokenIsElevated;
    CloseHandle(token); return ok;
}
static int valid_install_name(const char *name) {
    size_t length=strlen(name);
    if(!length||length>63||name[0]=='.'||name[length-1]=='.'||strstr(name,".."))return 0;
    for(size_t i=0;i<length;i++)if((name[i]<'0'||name[i]>'9')&&name[i]!='.')return 0;
    return 1;
}
static void launch(const WCHAR *file,const WCHAR *args,int wait) {
    WCHAR command[32768];
    if(_snwprintf(command,32768,L"\"%ls\" %ls",file,args)<0) fail(L"Слишком длинная команда запуска.");
    STARTUPINFOW startup={0}; startup.cb=sizeof startup; PROCESS_INFORMATION process={0};
    if(!CreateProcessW(file,command,NULL,NULL,FALSE,CREATE_UNICODE_ENVIRONMENT,NULL,root,&startup,&process)) fail(L"Не удалось запустить Merno. Проверьте комплект установки.");
    CloseHandle(process.hThread);
    if(wait) { WaitForSingleObject(process.hProcess,INFINITE); DWORD code=1;GetExitCodeProcess(process.hProcess,&code);CloseHandle(process.hProcess);ExitProcess(code); }
    CloseHandle(process.hProcess);
}
#ifdef PACKAGE_CHECK
static int digest(HANDLE file,const unsigned char *expected) {
    BCRYPT_ALG_HANDLE algorithm=NULL; BCRYPT_HASH_HANDLE hash=NULL; unsigned char result[32],buffer[65536]; DWORD count;
    if(BCryptOpenAlgorithmProvider(&algorithm,BCRYPT_SHA256_ALGORITHM,NULL,0)) return 0;
    if(BCryptCreateHash(algorithm,&hash,NULL,0,NULL,0,0)) { BCryptCloseAlgorithmProvider(algorithm,0);return 0; }
    int ok=1;
    for(;;) {
        if(!ReadFile(file,buffer,sizeof buffer,&count,NULL)) { ok=0;break; }
        if(!count) break;
        if(BCryptHashData(hash,buffer,count,0)) { ok=0;break; }
    }
    if(BCryptFinishHash(hash,result,32,0)) ok=0;
    BCryptDestroyHash(hash);BCryptCloseAlgorithmProvider(algorithm,0);
    return ok && !memcmp(result,expected,32);
}
#endif
#ifndef PACKAGE_CHECK
static void strip_trailing_slashes(WCHAR *s) {
    size_t len=wcslen(s);
    while(len>3 && (s[len-1]==L'\\' || s[len-1]==L'/')) s[--len]=0;
}
static int is_valid_local_dir(const WCHAR *s) {
    size_t len=wcslen(s);
    if(len<=3 || !iswalpha(s[0]) || s[1]!=L':' || s[2]!=L'\\') return 0;
    if(wcschr(s+3,L':')!=NULL) return 0;
    for(const WCHAR *p=s+3; *p; ) {
        if(*p==L'\\' || *p==L'/') { p++; continue; }
        const WCHAR *start=p;
        while(*p && *p!=L'\\' && *p!=L'/') p++;
        size_t seg=(size_t)(p-start);
        if((seg==1 && start[0]==L'.') || (seg==2 && start[0]==L'.' && start[1]==L'.')) return 0;
    }
    return 1;
}
static int resolve_install_root(WCHAR *out, WCHAR *programFilesOut, int *underPf) {
    if(FAILED(SHGetFolderPathW(NULL,CSIDL_PROGRAM_FILES,NULL,SHGFP_TYPE_CURRENT,programFilesOut))) return 0;
    strip_trailing_slashes(programFilesOut);
    WCHAR regPath[MAX_PATH]={0};
    HKEY hKey=NULL;
    int gotReg=0;
    if(RegOpenKeyExW(HKEY_LOCAL_MACHINE,L"SOFTWARE\\Merno",0,KEY_READ|KEY_WOW64_64KEY,&hKey)==ERROR_SUCCESS) {
        DWORD type=0, cb=(DWORD)(sizeof(regPath)-sizeof(WCHAR));
        if(RegQueryValueExW(hKey,L"InstallDir",NULL,&type,(LPBYTE)regPath,&cb)==ERROR_SUCCESS &&
           type==REG_SZ && regPath[0]) {
            regPath[MAX_PATH-1]=0;
            strip_trailing_slashes(regPath);
            if(is_valid_local_dir(regPath)) { wcscpy(out,regPath); gotReg=1; }
        }
        RegCloseKey(hKey);
    }
    if(!gotReg) join(out,programFilesOut,L"Merno");
    size_t pfLen=wcslen(programFilesOut);
    *underPf = (_wcsnicmp(out,programFilesOut,pfLen)==0 && out[pfLen]==L'\\') ? 1 : 0;
    return 1;
}
static int verify_install_root(const WCHAR *installRoot, const WCHAR *programFiles, int underPf, const WCHAR **reason) {
    if(underPf) {
        if(trusted_acl_reason(installRoot,1,reason)) return 1;
        if(trusted_acl(programFiles,1) && trusted_acl_reason(installRoot,0,reason)) return 1;
        return 0;
    }
    return trusted_acl_reason(installRoot,1,reason);
}
static void ensure_install_location(const WCHAR *expected, const WCHAR *programFiles, int underPf) {
    WCHAR msg[1024];
    if(_wcsicmp(self,expected)) {
        _snwprintf(msg,1024,
            L"Запускайте установленный Merno.exe из защищённой папки установки.\n\n"
            L"Причина: путь запуска не совпадает с зарегистрированной папкой.\n"
            L"Запущено: %ls\nОжидалось: %ls\n\n"
            L"Рекомендация: запускайте Merno из ярлыка или переустановите программу с помощью актуального установщика.",
            self,expected);
        fail(msg);
    }
    const WCHAR *reason=NULL;
    if(!verify_install_root(root,programFiles,underPf,&reason)) {
        _snwprintf(msg,1024,
            L"Запускайте установленный Merno.exe из защищённой папки установки.\n\n"
            L"Причина: папка установки не прошла проверку прав (%ls).\n"
            L"Папка: %ls\n\n"
            L"Рекомендация: переустановите Merno с помощью актуального установщика от имени администратора, чтобы восстановить защищённые права доступа.",
            reason?reason:L"неизвестная ошибка ACL",root);
        fail(msg);
    }
    reason=NULL;
    if(!trusted_acl_reason(self,0,&reason)) {
        _snwprintf(msg,1024,
            L"Запускайте установленный Merno.exe из защищённой папки установки.\n\n"
            L"Причина: файл Merno.exe не прошёл проверку прав (%ls).\n"
            L"Файл: %ls\n\n"
            L"Рекомендация: переустановите Merno с помощью актуального установщика от имени администратора.",
            reason?reason:L"неизвестная ошибка ACL",self);
        fail(msg);
    }
}
#endif

int WINAPI wWinMain(HINSTANCE instance,HINSTANCE previous,LPWSTR unused,int show) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    HMODULE crypto=LoadLibraryExW(L"bcrypt.dll",NULL,LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!crypto)return 1;
    rng=(void*)GetProcAddress(crypto,"BCryptGenRandom");hash_open=(void*)GetProcAddress(crypto,"BCryptOpenAlgorithmProvider");
    hash_create=(void*)GetProcAddress(crypto,"BCryptCreateHash");hash_data=(void*)GetProcAddress(crypto,"BCryptHashData");
    hash_finish=(void*)GetProcAddress(crypto,"BCryptFinishHash");hash_destroy=(void*)GetProcAddress(crypto,"BCryptDestroyHash");hash_close=(void*)GetProcAddress(crypto,"BCryptCloseAlgorithmProvider");
    if(!rng||!hash_open||!hash_create||!hash_data||!hash_finish||!hash_destroy||!hash_close)return 1;
    clear_overrides();
    if(!wcscmp(arguments(),L"--environment-self-test")) {
        WCHAR value[2];
        return GetEnvironmentVariableW(L"DOTNET_STARTUP_HOOKS",value,2)||GetEnvironmentVariableW(L"CORECLR_ENABLE_PROFILING",value,2)||GetEnvironmentVariableW(L"COR_ENABLE_PROFILING",value,2)?1:0;
    }
    if(!GetModuleFileNameW(NULL,self,MAX_PATH)) return 1;
#ifdef PACKAGE_CHECK
    if(FAILED(SHGetFolderPathW(NULL,CSIDL_PROGRAM_FILES,NULL,SHGFP_TYPE_CURRENT,root))) return 1;
    if(!wcscmp(arguments(),L"--validate-package")) {
        WCHAR source[MAX_PATH];wcscpy(source,self);*wcsrchr(source,L'\\')=0;
        for(unsigned int i=0;i<PAYLOAD_COUNT;i++) {
            WCHAR payload[MAX_PATH],file[MAX_PATH];join(payload,source,L"payload");join(file,payload,payload_files[i].path);
            HANDLE input=CreateFileW(file,GENERIC_READ,FILE_SHARE_READ,NULL,OPEN_EXISTING,0,NULL);
            if(input==INVALID_HANDLE_VALUE)return 1000+i;
            int valid=digest(input,payload_files[i].hash);CloseHandle(input);if(!valid)return 2000+i;
        }
        return 0;
    }
    return 1; // проверочная сборка ничего не ставит и прав не просит
#else
    WCHAR programFiles[MAX_PATH]; int underPf=0;
    if(!resolve_install_root(root,programFiles,&underPf)) return 1;
    WCHAR expected[MAX_PATH];join(expected,root,L"Merno.exe");
    ensure_install_location(expected,programFiles,underPf);
    if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(L"O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;GRGX;;;BU)(A;OICI;RC;;;OW)",SDDL_REVISION_1,&sd,NULL)) return 1;
    sa.nLength=sizeof sa;sa.lpSecurityDescriptor=sd;sa.bInheritHandle=FALSE;
    // после повышения прав — ещё раз: между проверкой и запуском файлы могли подменить
    ensure_install_location(expected,programFiles,underPf);
    WCHAR current[MAX_PATH];join(current,root,L"current.txt");if(!trusted(current)) fail(L"Номер версии не прошёл проверку.");
    HANDLE file=CreateFileW(current,GENERIC_READ,FILE_SHARE_READ,NULL,OPEN_EXISTING,0,NULL);char version[65]={0};DWORD count;
    if(file==INVALID_HANDLE_VALUE||!ReadFile(file,version,sizeof version-1,&count,NULL)||count==0) fail(L"Не найдена установленная версия.");CloseHandle(file);
    if(count!=strlen(version)||!valid_install_name(version)) fail(L"Неверный номер установленной версии.");
    WCHAR relative[96],child[MAX_PATH],versionDirectory[MAX_PATH];_snwprintf(relative,96,L"versions\\%hs",version);join(versionDirectory,root,relative);
    WCHAR versions[MAX_PATH];join(versions,root,L"versions");
    join(child,versionDirectory,L"Merno.exe");if(!trusted(versions)||!tree(versionDirectory)) fail(L"Файлы установленной версии не прошли проверку.");
    environment();launch(child,arguments(),1);return 0;
#endif
}
