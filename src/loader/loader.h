#ifndef RIVERBOTS_LOADER_H
#define RIVERBOTS_LOADER_H

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>

#define LOADER_VERSION        "0.5b"
#define LOADER_PRODUCT        "River Bots"
#define LOADER_AUTHOR         "MrRobotoDomoArigato"
#define LOADER_FOLDER         L"RiverBots"
#define BOOTSTRAP_DLL         L"RiverBots.Bootstrap.dll"
#define BOOTSTRAP_DLL_A       "RiverBots.Bootstrap.dll"
#define PLUGIN_DLL            L"RiverBots.dll"
#define PLUGIN_DLL_A          "RiverBots.dll"
#define BOOTSTRAP_NS          "RiverBots"
#define BOOTSTRAP_CLASS       "Bootstrap"
#define BOOTSTRAP_METHOD      "Main"
#define LOADER_CLASS          "Loader"
#define LOADER_METHOD         "Init"
#define MONO_DLL              L"mono-2.0-bdwgc.dll"
#define LOG_FILE              L"RiverBots.log"
#define NATIVE_LOG_FILE       L"RiverBots.native.log"
#define MANAGED_LOG_FILE      L"RiverBots.managed.log"
#define SENTINEL_FILE         L"bootstrap-ran.txt"

#define kMaxPathWide          4096

extern void *g_real_winhttp_fn[];
extern const int kWinHttpExportCount;
const char *const *WinHttpExportNames(void);

/* log.c — opens, appends, and closes the log for every line so managed
   writers are never blocked by a held native handle. */
int  LogInit(const wchar_t *folder);
void LogInfo(const char *msg);
void LogError(const char *msg);
void LogFmt(const char *fmt, ...);
void LogClose(void);
int  FileExistsW(const wchar_t *path);

/* path.c */
int  GetGameDir(wchar_t *buf, int bufChars);
int  JoinPath(wchar_t *buf, int bufChars, const wchar_t *a, const wchar_t *b);
int  WideToUtf8(const wchar_t *src, char *dst, int dstBytes);
int  EndsWithI(const wchar_t *s, const wchar_t *suffix);
int  ContainsI(const wchar_t *s, const wchar_t *needle);
int  EqualsIAscii(const char *a, const char *b);
int  EndsWithIAscii(const char *s, const char *suffix);

/* iat.c */
int  IatHook(HMODULE module, const char *dllName, const char *funcName, void *newFn, void **oldFn);
void HookKernel32InModule(HMODULE module);

/* mono.c */
void LoaderTryHookMono(HMODULE mono);
void PatchMonoExportIfAlreadyLoaded(HMODULE mono);
void *WrapMonoJitInit(void *real);
void *WrapIfMonoApi(HMODULE module, const char *name, void *real);
void *WinHttpHook_GetProcAddress(HMODULE module, const char *name);
HMODULE WinHttpHook_LoadLibraryExW(const wchar_t *name, HANDLE file, DWORD flags);
HMODULE WinHttpHook_LoadLibraryW(const wchar_t *name);
HMODULE WinHttpHook_LoadLibraryExA(const char *name, HANDLE file, DWORD flags);
HMODULE WinHttpHook_LoadLibraryA(const char *name);
void InstallLoadHooks(void);

extern wchar_t g_gameDir[kMaxPathWide];
extern wchar_t g_modsDir[kMaxPathWide];
extern HMODULE g_self;

#endif
