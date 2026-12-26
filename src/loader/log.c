#include "loader.h"
#include <stdarg.h>

static CRITICAL_SECTION g_logCs;
static int g_logCsReady = 0;
static wchar_t g_logPath[kMaxPathWide];
static wchar_t g_nativeLogPath[kMaxPathWide];
static int g_pathsReady = 0;

int FileExistsW(const wchar_t *path)
{
    DWORD a = GetFileAttributesW(path);
    return a != INVALID_FILE_ATTRIBUTES && (a & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

static void RotateIfBig(const wchar_t *path)
{
    WIN32_FILE_ATTRIBUTE_DATA info;
    if (!path || !path[0])
        return;
    if (!GetFileAttributesExW(path, GetFileExInfoStandard, &info))
        return;
    if (info.nFileSizeHigh == 0 && info.nFileSizeLow <= 512u * 1024u)
        return;
    wchar_t oldPath[kMaxPathWide];
    size_t n = 0;
    while (path[n] && n + 5 < kMaxPathWide)
    {
        oldPath[n] = path[n];
        n++;
    }
    oldPath[n] = 0;
    if (n + 4 >= kMaxPathWide)
        return;
    oldPath[n] = L'.';
    oldPath[n + 1] = L'o';
    oldPath[n + 2] = L'l';
    oldPath[n + 3] = L'd';
    oldPath[n + 4] = 0;
    DeleteFileW(oldPath);
    MoveFileW(path, oldPath);
}

int LogInit(const wchar_t *folder)
{
    if (!g_logCsReady)
    {
        InitializeCriticalSection(&g_logCs);
        g_logCsReady = 1;
    }
    if (JoinPath(g_logPath, kMaxPathWide, folder, LOG_FILE) != 0)
        return -1;
    if (JoinPath(g_nativeLogPath, kMaxPathWide, folder, NATIVE_LOG_FILE) != 0)
        return -1;
    g_pathsReady = 1;
    RotateIfBig(g_logPath);
    RotateIfBig(g_nativeLogPath);
    LogInfo("==== River Bots 2 Loader " LOADER_VERSION " by " LOADER_AUTHOR " ====");
    LogInfo("Log mode: open-append-close per line, FILE_SHARE_READ|WRITE|DELETE");
    return 0;
}

void LogClose(void)
{
    /* No persistent handle. */
}

static void AppendLineTo(const wchar_t *path, const char *s, int len)
{
    if (!path || !path[0] || !s || len <= 0)
        return;
    HANDLE h = CreateFileW(path, FILE_APPEND_DATA,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                           NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h == INVALID_HANDLE_VALUE)
        return;
    DWORD written;
    WriteFile(h, s, (DWORD)len, &written, NULL);
    CloseHandle(h);
}

void LogFmt(const char *fmt, ...)
{
    char line[2048];
    SYSTEMTIME st;
    GetLocalTime(&st);
    int n = wsprintfA(line, "%02u:%02u:%02u.%03u [loader] ",
                      (unsigned)st.wHour, (unsigned)st.wMinute,
                      (unsigned)st.wSecond, (unsigned)st.wMilliseconds);
    if (n < 0)
        n = 0;
    va_list ap;
    va_start(ap, fmt);
    n += wvsprintfA(line + n, fmt, ap);
    va_end(ap);
    if (n < 0)
        return;
    if (n > (int)sizeof(line) - 3)
        n = (int)sizeof(line) - 3;
    line[n++] = '\r';
    line[n++] = '\n';
    line[n] = 0;
    if (g_logCsReady)
        EnterCriticalSection(&g_logCs);
    if (g_pathsReady)
    {
        AppendLineTo(g_logPath, line, n);
        AppendLineTo(g_nativeLogPath, line, n);
    }
    if (g_logCsReady)
        LeaveCriticalSection(&g_logCs);
}

void LogInfo(const char *msg)
{
    LogFmt("%s", msg ? msg : "");
}

void LogError(const char *msg)
{
    LogFmt("ERROR: %s", msg ? msg : "");
}
