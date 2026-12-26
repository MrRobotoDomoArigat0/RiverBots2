#include "loader.h"

wchar_t g_gameDir[kMaxPathWide];
wchar_t g_modsDir[kMaxPathWide];
HMODULE g_self = NULL;

static int LoadRealWinHttp(void)
{
    HMODULE real = LoadLibraryExW(L"winhttp.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!real)
    {
        wchar_t sys[kMaxPathWide];
        UINT n = GetSystemDirectoryW(sys, kMaxPathWide);
        if (n == 0 || n >= kMaxPathWide)
        {
            LogError("GetSystemDirectoryW failed");
            return -1;
        }
        if (JoinPath(sys, kMaxPathWide, sys, L"winhttp.dll") != 0)
            return -1;
        real = LoadLibraryW(sys);
    }
    if (!real)
    {
        LogError("failed to load System32\\winhttp.dll");
        return -1;
    }
    const char *const *names = WinHttpExportNames();
    int missing = 0;
    for (int i = 0; i < kWinHttpExportCount; i++)
    {
        g_real_winhttp_fn[i] = (void *)GetProcAddress(real, names[i]);
        if (!g_real_winhttp_fn[i])
        {
            LogFmt("warning: System32 winhttp is missing %s", names[i]);
            missing++;
        }
    }
    LogFmt("Forwarding %d winhttp exports (%d missing) to System32",
           kWinHttpExportCount, missing);
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_self = inst;
        DisableThreadLibraryCalls(inst);

        if (GetGameDir(g_gameDir, kMaxPathWide) != 0)
            return TRUE;
        if (JoinPath(g_modsDir, kMaxPathWide, g_gameDir, LOADER_FOLDER) != 0)
            return TRUE;

        /* CreateDirectory only inside the game folder (g_modsDir is game\RiverBots). */
        CreateDirectoryW(g_modsDir, NULL);
        LogInit(g_modsDir);
        {
            char dirUtf[kMaxPathWide * 3];
            if (WideToUtf8(g_gameDir, dirUtf, (int)sizeof(dirUtf)) == 0)
                LogFmt("Game directory: %s", dirUtf);
        }

        if (LoadRealWinHttp() != 0)
            return TRUE;

        InstallLoadHooks();
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        LogClose();
    }
    return TRUE;
}
