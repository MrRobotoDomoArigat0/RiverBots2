#include "loader.h"

static int StrEqI(const char *a, const char *b)
{
    return EqualsIAscii(a, b);
}

static uint8_t *RvaToPtr(HMODULE module, DWORD rva)
{
    if (!module || rva == 0)
        return NULL;
    return (uint8_t *)module + rva;
}

static int HookInThunks(HMODULE module, IMAGE_THUNK_DATA *oft, IMAGE_THUNK_DATA *ft,
                        const char *funcName, void *newFn, void **oldFn)
{
    for (; oft && ft && ft->u1.AddressOfData; oft++, ft++)
    {
        if (oft->u1.Ordinal & IMAGE_ORDINAL_FLAG)
            continue;
        IMAGE_IMPORT_BY_NAME *ibn =
            (IMAGE_IMPORT_BY_NAME *)RvaToPtr(module, (DWORD)oft->u1.AddressOfData);
        if (!ibn || !StrEqI((const char *)ibn->Name, funcName))
            continue;

        DWORD oldProt = 0;
        if (!VirtualProtect(&ft->u1.Function, sizeof(void *), PAGE_EXECUTE_READWRITE, &oldProt))
            return 0;
        if (oldFn && *oldFn == NULL)
            *oldFn = (void *)(uintptr_t)ft->u1.Function;
        ft->u1.Function = (ULONGLONG)(uintptr_t)newFn;
        VirtualProtect(&ft->u1.Function, sizeof(void *), oldProt, &oldProt);
        FlushInstructionCache(GetCurrentProcess(), &ft->u1.Function, sizeof(void *));
        return 1;
    }
    return 0;
}

int IatHook(HMODULE module, const char *dllName, const char *funcName, void *newFn, void **oldFn)
{
    if (!module || !dllName || !funcName || !newFn)
        return 0;

    uint8_t *base = (uint8_t *)module;
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE)
        return 0;
    IMAGE_NT_HEADERS *nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE)
        return 0;

    DWORD importRva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    if (importRva)
    {
        IMAGE_IMPORT_DESCRIPTOR *imp = (IMAGE_IMPORT_DESCRIPTOR *)RvaToPtr(module, importRva);
        for (; imp && imp->Name; imp++)
        {
            const char *name = (const char *)RvaToPtr(module, imp->Name);
            if (!name || !StrEqI(name, dllName))
                continue;
            IMAGE_THUNK_DATA *oft = (IMAGE_THUNK_DATA *)RvaToPtr(
                module, imp->OriginalFirstThunk ? imp->OriginalFirstThunk : imp->FirstThunk);
            IMAGE_THUNK_DATA *ft = (IMAGE_THUNK_DATA *)RvaToPtr(module, imp->FirstThunk);
            if (HookInThunks(module, oft, ft, funcName, newFn, oldFn))
                return 1;
        }
    }

    DWORD delayRva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_DELAY_IMPORT].VirtualAddress;
    if (delayRva)
    {
        /* IMAGE_DELAYLOAD_DESCRIPTOR */
        typedef struct {
            DWORD Attributes;
            DWORD DllNameRVA;
            DWORD ModuleHandleRVA;
            DWORD ImportAddressTableRVA;
            DWORD ImportNameTableRVA;
            DWORD BoundImportAddressTableRVA;
            DWORD UnloadInformationTableRVA;
            DWORD TimeDateStamp;
        } DELAY_DESC;
        DELAY_DESC *d = (DELAY_DESC *)RvaToPtr(module, delayRva);
        for (; d && d->DllNameRVA; d++)
        {
            const char *name = (const char *)RvaToPtr(module, d->DllNameRVA);
            if (!name || !StrEqI(name, dllName))
                continue;
            IMAGE_THUNK_DATA *oft = (IMAGE_THUNK_DATA *)RvaToPtr(module, d->ImportNameTableRVA);
            IMAGE_THUNK_DATA *ft = (IMAGE_THUNK_DATA *)RvaToPtr(module, d->ImportAddressTableRVA);
            if (HookInThunks(module, oft, ft, funcName, newFn, oldFn))
                return 1;
        }
    }
    return 0;
}

typedef HMODULE (WINAPI *LoadLibraryExW_t)(LPCWSTR, HANDLE, DWORD);
typedef HMODULE (WINAPI *LoadLibraryW_t)(LPCWSTR);
typedef HMODULE (WINAPI *LoadLibraryExA_t)(LPCSTR, HANDLE, DWORD);
typedef HMODULE (WINAPI *LoadLibraryA_t)(LPCSTR);
typedef FARPROC (WINAPI *GetProcAddress_t)(HMODULE, LPCSTR);

LoadLibraryExW_t  real_LoadLibraryExW  = NULL;
LoadLibraryW_t    real_LoadLibraryW    = NULL;
LoadLibraryExA_t  real_LoadLibraryExA  = NULL;
LoadLibraryA_t    real_LoadLibraryA    = NULL;
GetProcAddress_t  real_GetProcAddress  = NULL;

HMODULE WinHttpHook_LoadLibraryExW(const wchar_t *name, HANDLE file, DWORD flags)
{
    HMODULE m = real_LoadLibraryExW ? real_LoadLibraryExW(name, file, flags)
                                    : LoadLibraryExW(name, file, flags);
    if (m && name && ContainsI(name, L"mono-2.0-bdwgc.dll"))
    {
        LogFmt("LoadLibraryExW loaded mono: noticed");
        LoaderTryHookMono(m);
    }
    return m;
}

HMODULE WinHttpHook_LoadLibraryW(const wchar_t *name)
{
    HMODULE m = real_LoadLibraryW ? real_LoadLibraryW(name) : LoadLibraryW(name);
    if (m && name && ContainsI(name, L"mono-2.0-bdwgc.dll"))
    {
        LogFmt("LoadLibraryW loaded mono");
        LoaderTryHookMono(m);
    }
    return m;
}

static void Utf8ToWideSimple(const char *src, wchar_t *dst, int dstChars)
{
    int i = 0;
    if (!src)
    {
        dst[0] = 0;
        return;
    }
    MultiByteToWideChar(CP_ACP, 0, src, -1, dst, dstChars);
    (void)i;
}

HMODULE WinHttpHook_LoadLibraryExA(const char *name, HANDLE file, DWORD flags)
{
    HMODULE m = real_LoadLibraryExA ? real_LoadLibraryExA(name, file, flags)
                                    : LoadLibraryExA(name, file, flags);
    if (m && name)
    {
        wchar_t w[kMaxPathWide];
        Utf8ToWideSimple(name, w, kMaxPathWide);
        if (ContainsI(w, L"mono-2.0-bdwgc.dll"))
        {
            LogFmt("LoadLibraryExA loaded mono");
            LoaderTryHookMono(m);
        }
    }
    return m;
}

HMODULE WinHttpHook_LoadLibraryA(const char *name)
{
    HMODULE m = real_LoadLibraryA ? real_LoadLibraryA(name) : LoadLibraryA(name);
    if (m && name)
    {
        wchar_t w[kMaxPathWide];
        Utf8ToWideSimple(name, w, kMaxPathWide);
        if (ContainsI(w, L"mono-2.0-bdwgc.dll"))
        {
            LogFmt("LoadLibraryA loaded mono");
            LoaderTryHookMono(m);
        }
    }
    return m;
}

void *WinHttpHook_GetProcAddress(HMODULE module, const char *name)
{
    FARPROC p = real_GetProcAddress ? real_GetProcAddress(module, name)
                                    : GetProcAddress(module, name);
    if (p && name)
        return WrapIfMonoApi(module, name, (void *)p);
    return (void *)p;
}

void HookKernel32InModule(HMODULE module)
{
    if (!module)
        return;
    IatHook(module, "kernel32.dll", "GetProcAddress",  (void *)WinHttpHook_GetProcAddress,  (void **)&real_GetProcAddress);
    IatHook(module, "kernel32.dll", "LoadLibraryExW",  (void *)WinHttpHook_LoadLibraryExW,  (void **)&real_LoadLibraryExW);
    IatHook(module, "kernel32.dll", "LoadLibraryW",    (void *)WinHttpHook_LoadLibraryW,    (void **)&real_LoadLibraryW);
    IatHook(module, "kernel32.dll", "LoadLibraryExA",  (void *)WinHttpHook_LoadLibraryExA,  (void **)&real_LoadLibraryExA);
    IatHook(module, "kernel32.dll", "LoadLibraryA",    (void *)WinHttpHook_LoadLibraryA,    (void **)&real_LoadLibraryA);
}

void InstallLoadHooks(void)
{
    HMODULE exe = GetModuleHandleW(NULL);
    HMODULE player = GetModuleHandleW(L"UnityPlayer.dll");
    HookKernel32InModule(exe);
    HookKernel32InModule(player);
    LogFmt("Installed LoadLibrary/GetProcAddress IAT hooks on exe and UnityPlayer");

    HMODULE mono = GetModuleHandleW(MONO_DLL);
    if (mono)
    {
        LogFmt("mono-2.0-bdwgc.dll was already loaded — patching export");
        extern void PatchMonoExportIfAlreadyLoaded(HMODULE mono);
        PatchMonoExportIfAlreadyLoaded(mono);
    }
}
