#include "loader.h"

int GetGameDir(wchar_t *buf, int bufChars)
{
    DWORD n = GetModuleFileNameW(NULL, buf, (DWORD)bufChars);
    if (n == 0 || n >= (DWORD)bufChars)
        return -1;
    wchar_t *slash = NULL;
    for (wchar_t *p = buf; *p; p++)
    {
        if (*p == L'\\' || *p == L'/')
            slash = p;
    }
    if (!slash)
        return -1;
    *slash = 0;
    return 0;
}

int JoinPath(wchar_t *buf, int bufChars, const wchar_t *a, const wchar_t *b)
{
    int i = 0;
    if (!a || !b)
        return -1;
    while (a[i] && i < bufChars - 2)
    {
        buf[i] = a[i];
        i++;
    }
    if (i == 0 || (buf[i - 1] != L'\\' && buf[i - 1] != L'/'))
        buf[i++] = L'\\';
    int j = 0;
    while (b[j] && i < bufChars - 1)
    {
        buf[i++] = b[j++];
    }
    if (b[j])
        return -1;
    buf[i] = 0;
    return 0;
}

int WideToUtf8(const wchar_t *src, char *dst, int dstBytes)
{
    if (!src || !dst || dstBytes <= 0)
        return -1;
    int n = WideCharToMultiByte(CP_UTF8, 0, src, -1, dst, dstBytes, NULL, NULL);
    return n > 0 ? 0 : -1;
}

static wchar_t ToLowerW(wchar_t c)
{
    if (c >= L'A' && c <= L'Z')
        return (wchar_t)(c - L'A' + L'a');
    return c;
}

static char ToLowerA(char c)
{
    if (c >= 'A' && c <= 'Z')
        return (char)(c - 'A' + 'a');
    return c;
}

int EndsWithI(const wchar_t *s, const wchar_t *suffix)
{
    if (!s || !suffix)
        return 0;
    int sl = 0, tl = 0;
    while (s[sl]) sl++;
    while (suffix[tl]) tl++;
    if (tl > sl)
        return 0;
    for (int i = 0; i < tl; i++)
    {
        if (ToLowerW(s[sl - tl + i]) != ToLowerW(suffix[i]))
            return 0;
    }
    return 1;
}

int ContainsI(const wchar_t *s, const wchar_t *needle)
{
    if (!s || !needle || !needle[0])
        return 0;
    for (int i = 0; s[i]; i++)
    {
        int j = 0;
        while (needle[j] && s[i + j] && ToLowerW(s[i + j]) == ToLowerW(needle[j]))
            j++;
        if (!needle[j])
            return 1;
    }
    return 0;
}

int EqualsIAscii(const char *a, const char *b)
{
    if (!a || !b)
        return 0;
    while (*a && *b)
    {
        if (ToLowerA(*a) != ToLowerA(*b))
            return 0;
        a++;
        b++;
    }
    return *a == 0 && *b == 0;
}

int EndsWithIAscii(const char *s, const char *suffix)
{
    if (!s || !suffix)
        return 0;
    int sl = 0, tl = 0;
    while (s[sl]) sl++;
    while (suffix[tl]) tl++;
    if (tl > sl)
        return 0;
    int i;
    for (i = 0; i < tl; i++)
    {
        char a = s[sl - tl + i];
        char b = suffix[i];
        if (a >= 'A' && a <= 'Z') a = (char)(a - 'A' + 'a');
        if (b >= 'A' && b <= 'Z') b = (char)(b - 'A' + 'a');
        if (a != b)
            return 0;
    }
    return 1;
}
