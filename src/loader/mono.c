#include "loader.h"

typedef void *(*mono_jit_init_version_t)(const char *name, const char *version);
typedef void *(*mono_domain_assembly_open_t)(void *domain, const char *name);
typedef void *(*mono_assembly_get_image_t)(void *assembly);
typedef void *(*mono_class_from_name_t)(void *image, const char *ns, const char *name);
typedef void *(*mono_class_get_method_from_name_t)(void *klass, const char *name, int param_count);
typedef void *(*mono_runtime_invoke_t)(void *method, void *obj, void **params, void **exc);
typedef void *(*mono_object_to_string_t)(void *obj, void **exc);
typedef char *(*mono_string_to_utf8_t)(void *str);
typedef void  (*mono_free_t)(void *ptr);
typedef void *(*mono_string_new_utf16_t)(void *domain, const wchar_t *text, int len);
typedef void *(*mono_domain_create_appdomain_t)(const char *friendly, const char *config);
typedef int   (*mono_domain_set_t)(void *domain, int force);
typedef void *(*mono_domain_get_t)(void);
typedef const char *(*mono_domain_get_friendly_name_t)(void *domain);
typedef void *(*mono_assembly_load_from_full_t)(void *image, const char *fname, int *status, int refonly);
typedef void *(*mono_assembly_open_t)(const char *filename, int *status);
typedef const char *(*mono_image_get_name_t)(void *image);

static mono_jit_init_version_t         real_jit_init = NULL;
static mono_domain_assembly_open_t     p_domain_assembly_open = NULL;
static mono_domain_assembly_open_t     real_domain_assembly_open = NULL;
static mono_assembly_get_image_t       p_assembly_get_image = NULL;
static mono_class_from_name_t          p_class_from_name = NULL;
static mono_class_get_method_from_name_t p_class_get_method = NULL;
static mono_runtime_invoke_t           p_runtime_invoke = NULL;
static mono_object_to_string_t         p_object_to_string = NULL;
static mono_string_to_utf8_t           p_string_to_utf8 = NULL;
static mono_free_t                     p_mono_free = NULL;
static mono_string_new_utf16_t         p_string_new_utf16 = NULL;
static mono_domain_create_appdomain_t  real_create_appdomain = NULL;
static mono_domain_set_t               real_domain_set = NULL;
static mono_domain_get_t               p_domain_get = NULL;
static mono_domain_get_friendly_name_t p_domain_friendly = NULL;
static mono_assembly_load_from_full_t  real_load_from_full = NULL;
static mono_assembly_open_t            real_assembly_open = NULL;
static mono_image_get_name_t           p_image_get_name = NULL;

static HMODULE g_mono = NULL;
static volatile LONG g_injected = 0;
static volatile LONG g_in_inject = 0;
static volatile LONG g_patchedExport = 0;
static void *g_injected_domain = NULL;

static int FileIsInsideModsFolder(const wchar_t *path)
{
    wchar_t full[kMaxPathWide];
    wchar_t modsFull[kMaxPathWide];
    DWORD n1 = GetFullPathNameW(path, kMaxPathWide, full, NULL);
    DWORD n2 = GetFullPathNameW(g_modsDir, kMaxPathWide, modsFull, NULL);
    if (n1 == 0 || n2 == 0 || n1 >= kMaxPathWide || n2 >= kMaxPathWide)
        return 0;
    int i = 0;
    while (modsFull[i] && full[i])
    {
        wchar_t a = modsFull[i], b = full[i];
        if (a >= L'A' && a <= L'Z') a = (wchar_t)(a - L'A' + L'a');
        if (b >= L'A' && b <= L'Z') b = (wchar_t)(b - L'A' + L'a');
        if (a != b)
            return 0;
        i++;
    }
    if (modsFull[i] != 0)
        return 0;
    return full[i] == 0 || full[i] == L'\\' || full[i] == L'/';
}

static void ResolveMono(HMODULE mono)
{
    g_mono = mono;
#define RESOLVE(var, name) do { if (!(var)) var = (void *)GetProcAddress(mono, name); } while (0)
    RESOLVE(p_domain_assembly_open, "mono_domain_assembly_open");
    RESOLVE(p_assembly_get_image, "mono_assembly_get_image");
    RESOLVE(p_class_from_name, "mono_class_from_name");
    RESOLVE(p_class_get_method, "mono_class_get_method_from_name");
    RESOLVE(p_runtime_invoke, "mono_runtime_invoke");
    RESOLVE(p_object_to_string, "mono_object_to_string");
    RESOLVE(p_string_to_utf8, "mono_string_to_utf8");
    RESOLVE(p_mono_free, "mono_free");
    RESOLVE(p_string_new_utf16, "mono_string_new_utf16");
    RESOLVE(p_domain_get, "mono_domain_get");
    RESOLVE(p_domain_friendly, "mono_domain_get_friendly_name");
    RESOLVE(p_image_get_name, "mono_image_get_name");
#undef RESOLVE
}

static const char *DomainName(void *domain)
{
    if (!domain || !p_domain_friendly)
        return "?";
    const char *n = p_domain_friendly(domain);
    return n ? n : "?";
}

static void LogMonoException(void *exc)
{
    if (!exc)
        return;
    if (!p_object_to_string || !p_string_to_utf8)
    {
        LogError("managed exception (no string converter)");
        return;
    }
    void *ign = NULL;
    void *s = p_object_to_string(exc, &ign);
    if (!s)
    {
        LogError("managed exception (object_to_string failed)");
        return;
    }
    char *utf = p_string_to_utf8(s);
    if (utf)
    {
        LogFmt("managed exception: %s", utf);
        if (p_mono_free)
            p_mono_free(utf);
    }
}

static void *OpenInDomain(void *domain, const wchar_t *fileName)
{
    wchar_t wpath[kMaxPathWide];
    char apath[kMaxPathWide * 3];
    if (JoinPath(wpath, kMaxPathWide, g_modsDir, fileName) != 0)
        return NULL;
    if (!FileIsInsideModsFolder(wpath))
    {
        LogError("refusing to load a file outside the RiverBots folder");
        return NULL;
    }
    if (GetFileAttributesW(wpath) == INVALID_FILE_ATTRIBUTES)
    {
        char nameUtf[512];
        WideToUtf8(fileName, nameUtf, (int)sizeof(nameUtf));
        LogFmt("skip (not present): %s", nameUtf);
        return NULL;
    }
    if (WideToUtf8(wpath, apath, (int)sizeof(apath)) != 0)
        return NULL;
    if (!p_domain_assembly_open)
    {
        LogError("mono_domain_assembly_open is missing");
        return NULL;
    }
    void *a = p_domain_assembly_open(domain, apath);
    if (!a)
        LogFmt("ERROR: mono_domain_assembly_open failed: %s", apath);
    else
        /* release: skip per-assembly open lines */
    return a;
}

static int InvokeStatic(void *domain, void *assembly, const char *ns, const char *cls,
                        const char *method, int argc, void **argv)
{
    if (!assembly || !p_assembly_get_image || !p_class_from_name || !p_class_get_method || !p_runtime_invoke)
    {
        LogError("Mono invoke APIs missing");
        return 0;
    }
    void *image = p_assembly_get_image(assembly);
    if (!image)
    {
        LogError("mono_assembly_get_image failed");
        return 0;
    }
    void *klass = p_class_from_name(image, ns, cls);
    if (!klass)
    {
        LogFmt("ERROR: could not find %s.%s", ns, cls);
        return 0;
    }
    void *meth = p_class_get_method(klass, method, argc);
    if (!meth)
    {
        LogFmt("ERROR: could not find %s.%s.%s (%d args)", ns, cls, method, argc);
        return 0;
    }
    void *exc = NULL;
    LogFmt("Invoking %s.%s.%s (argc=%d) in domain %p (%s)", ns, cls, method, argc, domain, DomainName(domain));
    p_runtime_invoke(meth, NULL, argv, &exc);
    if (exc)
    {
        LogMonoException(exc);
        return 0;
    }
    LogFmt("%s.%s.%s returned (no exception)", ns, cls, method);
    return 1;
}

static void InjectIntoDomain(void *domain, const char *reason)
{
    if (!domain)
    {
        LogError("InjectIntoDomain: domain is null");
        return;
    }
    if (InterlockedCompareExchange(&g_in_inject, 1, 0) != 0)
    {
        LogInfo("InjectIntoDomain re-entered; skipping");
        return;
    }

    if (g_injected && g_injected_domain == domain)
    {
        LogFmt("Already injected into domain %p (%s); skipping (%s)", domain, DomainName(domain), reason);
        InterlockedExchange(&g_in_inject, 0);
        return;
    }

    LogFmt("InjectIntoDomain %p (%s) reason=%s", domain, DomainName(domain), reason ? reason : "?");

    static const wchar_t *deps[] = {
        L"Mono.Cecil.dll",
        L"Mono.Cecil.Pdb.dll",
        L"Mono.Cecil.Mdb.dll",
        L"Mono.Cecil.Rocks.dll",
        L"MonoMod.Utils.dll",
        L"MonoMod.RuntimeDetour.dll",
        L"0Harmony.dll",
        NULL
    };
    int i;
    for (i = 0; deps[i]; i++)
        OpenInDomain(domain, deps[i]);

    void *plugin = OpenInDomain(domain, PLUGIN_DLL);
    if (!plugin)
    {
        LogError("failed to open RiverBots.dll in the target domain");
        InterlockedExchange(&g_in_inject, 0);
        return;
    }

    /* Prefer Loader.Init(string folder); fall back to Init(). */
    int ok = 0;
    if (p_string_new_utf16)
    {
        int len = 0;
        while (g_modsDir[len])
            len++;
        void *folderStr = p_string_new_utf16(domain, g_modsDir, len);
        void *args[1];
        args[0] = folderStr;
        ok = InvokeStatic(domain, plugin, "RiverBots", "Loader", "Init", 1, args);
    }
    if (!ok)
        ok = InvokeStatic(domain, plugin, "RiverBots", "Loader", "Init", 0, NULL);
    if (!ok)
        ok = InvokeStatic(domain, plugin, "RiverBots", "Loader", "Main", 0, NULL);

    if (ok)
    {
        g_injected_domain = domain;
        InterlockedExchange(&g_injected, 1);
        LogInfo("InjectIntoDomain finished");
    }
    else
        LogError("InjectIntoDomain invoke failed; will retry if another target assembly loads");
    InterlockedExchange(&g_in_inject, 0);
}

static int NameLooksLike(const char *name, const char *leaf)
{
    if (!name || !leaf)
        return 0;
    if (EqualsIAscii(name, leaf))
        return 1;
    /* allow full paths and ".dll" suffix */
    if (EndsWithIAscii(name, leaf))
        return 1;
    char withDll[256];
    int i = 0;
    while (leaf[i] && i < 240)
    {
        withDll[i] = leaf[i];
        i++;
    }
    withDll[i++] = '.';
    withDll[i++] = 'd';
    withDll[i++] = 'l';
    withDll[i++] = 'l';
    withDll[i] = 0;
    if (EndsWithIAscii(name, withDll))
        return 1;
    return 0;
}

static void MaybeInjectForAssembly(const char *name, void *assembly)
{
    (void)assembly;
    if (!name)
        return;
    void *domain = p_domain_get ? p_domain_get() : NULL;
    /* release: skip per-assembly load lines */

    if (NameLooksLike(name, "Assembly-CSharp") ||
        NameLooksLike(name, "UnityEngine.CoreModule"))
    {
        if (domain)
            InjectIntoDomain(domain, name);
        else
            LogError("assembly of interest loaded but mono_domain_get is null");
    }
}

static void InvokeBootstrap(void *domain)
{
    LogInfo("Root domain created — loading RiverBots.Bootstrap.dll from RiverBots\\");

    if (!p_domain_assembly_open || !p_assembly_get_image || !p_class_from_name ||
        !p_class_get_method || !p_runtime_invoke)
    {
        LogError("Required Mono APIs are missing");
        return;
    }

    void *assembly = OpenInDomain(domain, BOOTSTRAP_DLL);
    if (!assembly)
        return;

    void *method1 = NULL, *method0 = NULL;
    void *image = p_assembly_get_image(assembly);
    void *klass = image ? p_class_from_name(image, BOOTSTRAP_NS, BOOTSTRAP_CLASS) : NULL;
    if (!klass)
    {
        LogError("could not find RiverBots.Bootstrap");
        return;
    }
    method1 = p_class_get_method(klass, BOOTSTRAP_METHOD, 1);
    method0 = p_class_get_method(klass, BOOTSTRAP_METHOD, 0);

    void *exc = NULL;
    if (method1 && p_string_new_utf16)
    {
        int len = 0;
        while (g_modsDir[len])
            len++;
        void *folderStr = p_string_new_utf16(domain, g_modsDir, len);
        void *args[1];
        args[0] = folderStr;
        LogInfo("Invoking RiverBots.Bootstrap.Main(string folder)");
        p_runtime_invoke(method1, NULL, args, &exc);
    }
    else if (method0)
    {
        LogInfo("Invoking RiverBots.Bootstrap.Main() (no string overload or mono_string_new_utf16)");
        p_runtime_invoke(method0, NULL, NULL, &exc);
    }
    else
    {
        LogError("could not find RiverBots.Bootstrap.Main");
        return;
    }
    if (exc)
        LogMonoException(exc);
    else
        LogInfo("RiverBots.Bootstrap.Main returned");

    wchar_t sent[kMaxPathWide];
    if (JoinPath(sent, kMaxPathWide, g_modsDir, SENTINEL_FILE) == 0)
    {
        if (FileExistsW(sent))
            LogInfo("Managed sentinel bootstrap-ran.txt is present (Main body ran and could write files)");
        else
            LogError("Managed sentinel bootstrap-ran.txt is MISSING — Main may have failed before writing, or file I/O failed");
    }
}

static void *WINAPI our_jit_init(const char *name, const char *version)
{
    LogFmt("mono_jit_init_version(\"%s\", \"%s\")", name ? name : "", version ? version : "");
    void *domain = real_jit_init(name, version);
    if (domain)
        InvokeBootstrap(domain);
    else
        LogError("mono_jit_init_version returned null");
    return domain;
}

void *WrapMonoJitInit(void *real)
{
    if (real && real != (void *)our_jit_init && !real_jit_init)
        real_jit_init = (mono_jit_init_version_t)real;
    return (void *)our_jit_init;
}

/* ---- Mono API wrappers (installed via GetProcAddress) ---- */

static void *wrap_create_appdomain(const char *friendly, const char *config)
{
    LogFmt("mono_domain_create_appdomain(\"%s\", \"%s\")",
           friendly ? friendly : "", config ? config : "");
    void *d = real_create_appdomain ? real_create_appdomain(friendly, config) : NULL;
    LogFmt("  -> domain %p (%s)", d, DomainName(d));
    return d;
}

static int wrap_domain_set(void *domain, int force)
{
    LogFmt("mono_domain_set(%p (%s), force=%d)", domain, DomainName(domain), force);
    return real_domain_set ? real_domain_set(domain, force) : 0;
}

static void *wrap_load_from_full(void *image, const char *fname, int *status, int refonly)
{
    void *a = real_load_from_full ? real_load_from_full(image, fname, status, refonly) : NULL;
    const char *n = fname;
    if ((!n || !n[0]) && image && p_image_get_name)
        n = p_image_get_name(image);
    if (!g_in_inject)
        MaybeInjectForAssembly(n, a);
    return a;
}

static void *wrap_assembly_open(const char *filename, int *status)
{
    void *a = real_assembly_open ? real_assembly_open(filename, status) : NULL;
    if (!g_in_inject)
        MaybeInjectForAssembly(filename, a);
    return a;
}

static void *wrap_domain_assembly_open(void *domain, const char *name)
{
    void *a = real_domain_assembly_open ? real_domain_assembly_open(domain, name)
                                        : (p_domain_assembly_open ? p_domain_assembly_open(domain, name) : NULL);
    if (!g_in_inject)
        MaybeInjectForAssembly(name, a);
    return a;
}

void *WrapIfMonoApi(HMODULE module, const char *name, void *real)
{
    if (!real || !name || !module)
        return real;
    if (g_mono && module != g_mono)
    {
        /* still allow first jit_init wrap before ResolveMono stored the handle */
        if (!EqualsIAscii(name, "mono_jit_init_version") &&
            !EqualsIAscii(name, "mono_assembly_load_from_full") &&
            !EqualsIAscii(name, "mono_assembly_open") &&
            !EqualsIAscii(name, "mono_domain_assembly_open") &&
            !EqualsIAscii(name, "mono_domain_create_appdomain") &&
            !EqualsIAscii(name, "mono_domain_set"))
            return real;
    }

    if (EqualsIAscii(name, "mono_jit_init_version"))
    {
        LogFmt("GetProcAddress(%s) — wrapping", name);
        LoaderTryHookMono(module);
        return WrapMonoJitInit(real);
    }
    if (EqualsIAscii(name, "mono_domain_create_appdomain"))
    {
        LogFmt("GetProcAddress(%s) — wrapping", name);
        real_create_appdomain = (mono_domain_create_appdomain_t)real;
        return (void *)wrap_create_appdomain;
    }
    if (EqualsIAscii(name, "mono_domain_set"))
    {
        LogFmt("GetProcAddress(%s) — wrapping", name);
        real_domain_set = (mono_domain_set_t)real;
        return (void *)wrap_domain_set;
    }
    if (EqualsIAscii(name, "mono_assembly_load_from_full"))
    {
        LogFmt("GetProcAddress(%s) — wrapping", name);
        real_load_from_full = (mono_assembly_load_from_full_t)real;
        return (void *)wrap_load_from_full;
    }
    if (EqualsIAscii(name, "mono_assembly_open"))
    {
        LogFmt("GetProcAddress(%s) — wrapping", name);
        real_assembly_open = (mono_assembly_open_t)real;
        return (void *)wrap_assembly_open;
    }
    if (EqualsIAscii(name, "mono_domain_assembly_open"))
    {
        LogFmt("GetProcAddress(%s) — wrapping", name);
        real_domain_assembly_open = (mono_domain_assembly_open_t)real;
        p_domain_assembly_open = real_domain_assembly_open;
        return (void *)wrap_domain_assembly_open;
    }
    return real;
}

/* --- optional export trampoline if Mono was already loaded --- */

static int LdeSize(const uint8_t *p, const uint8_t *end)
{
    if (p >= end)
        return 0;
    const uint8_t *start = p;
    int has66 = 0, rex_w = 0;

    for (;;)
    {
        if (p >= end)
            return 0;
        uint8_t b = *p;
        if (b == 0x66) { has66 = 1; p++; continue; }
        if (b == 0x67) { p++; continue; }
        if (b == 0xF0 || b == 0xF2 || b == 0xF3) { p++; continue; }
        if ((b & 0xF0) == 0x40) { rex_w = (b & 8) != 0; p++; continue; }
        break;
    }
    if (p >= end)
        return 0;
    uint8_t op = *p++;
    if (op == 0xE8 || op == 0xE9 || op == 0xEB || (op >= 0x70 && op <= 0x7F))
        return -1;
    if (op == 0x0F)
    {
        if (p >= end) return 0;
        uint8_t op2 = *p++;
        if (op2 >= 0x80 && op2 <= 0x8F)
            return -1;
        if (p >= end) return 0;
        uint8_t modrm = *p++;
        int mod = (modrm >> 6) & 3, rm = modrm & 7;
        if (mod != 3)
        {
            if (rm == 4) { if (p >= end) return 0; p++; }
            if (mod == 1) { if (p >= end) return 0; p++; }
            else if (mod == 2 || (mod == 0 && rm == 5)) { if (p + 4 > end) return 0; p += 4; }
        }
        return (int)(p - start);
    }
    if ((op >= 0x50 && op <= 0x5F) || op == 0x90 || op == 0xC3)
        return (int)(p - start);
    if (op == 0x6A)
    {
        if (p >= end) return 0;
        p++;
        return (int)(p - start);
    }
    if (op >= 0xB8 && op <= 0xBF)
    {
        int n = rex_w ? 8 : (has66 ? 2 : 4);
        if (p + n > end) return 0;
        p += n;
        return (int)(p - start);
    }
    int need_modrm = 0, imm = 0;
    if (op == 0x01 || op == 0x03 || op == 0x09 || op == 0x0B ||
        op == 0x29 || op == 0x2B || op == 0x31 || op == 0x33 ||
        op == 0x39 || op == 0x3B || op == 0x85 || op == 0x89 ||
        op == 0x8B || op == 0x8D || op == 0x81 || op == 0x83 ||
        op == 0xC7 || op == 0xC6)
        need_modrm = 1;
    if (op == 0x81 || op == 0xC7)
        imm = has66 && !rex_w ? 2 : 4;
    else if (op == 0x83 || op == 0xC6)
        imm = 1;
    if (!need_modrm)
        return 0;
    if (p >= end) return 0;
    uint8_t modrm = *p++;
    int mod = (modrm >> 6) & 3, rm = modrm & 7;
    if (mod != 3)
    {
        if (rm == 4) { if (p >= end) return 0; p++; }
        if (mod == 1) { if (p >= end) return 0; p++; }
        else if (mod == 2 || (mod == 0 && rm == 5)) { if (p + 4 > end) return 0; p += 4; }
    }
    if (imm)
    {
        if (p + imm > end) return 0;
        p += imm;
    }
    (void)has66;
    return (int)(p - start);
}

static int BuildTrampoline(uint8_t *func)
{
    uint8_t *end = func + 32;
    int need = 12;
    int got = 0;
    while (got < need)
    {
        int n = LdeSize(func + got, end);
        if (n <= 0)
        {
            LogFmt("could not decode prologue at +%d (err %d) — relying on GetProcAddress wrap", got, n);
            return 0;
        }
        got += n;
    }
    uint8_t *tr = (uint8_t *)VirtualAlloc(NULL, 64, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
    if (!tr)
        return 0;
    int i;
    for (i = 0; i < got; i++)
        tr[i] = func[i];
    tr[got + 0] = 0x48;
    tr[got + 1] = 0xB8;
    uintptr_t back = (uintptr_t)(func + got);
    for (i = 0; i < 8; i++)
        tr[got + 2 + i] = (uint8_t)(back >> (8 * i));
    tr[got + 10] = 0xFF;
    tr[got + 11] = 0xE0;
    real_jit_init = (mono_jit_init_version_t)tr;
    DWORD old;
    VirtualProtect(func, 16, PAGE_EXECUTE_READWRITE, &old);
    func[0] = 0x48;
    func[1] = 0xB8;
    uintptr_t dest = (uintptr_t)our_jit_init;
    for (i = 0; i < 8; i++)
        func[2 + i] = (uint8_t)(dest >> (8 * i));
    func[10] = 0xFF;
    func[11] = 0xE0;
    for (i = 12; i < got; i++)
        func[i] = 0x90;
    VirtualProtect(func, 16, old, &old);
    FlushInstructionCache(GetCurrentProcess(), func, 16);
    LogFmt("Installed a %d-byte trampoline on mono_jit_init_version", got);
    return 1;
}

static void TryIatWrap(HMODULE host, const char *api, void *wrap, void **realSlot)
{
    if (!host || !g_mono || !api || !wrap || !realSlot)
        return;
    void *sym = (void *)GetProcAddress(g_mono, api);
    if (!sym)
        return;
    if (!*realSlot)
        *realSlot = sym;
    if (IatHook(host, "mono-2.0-bdwgc.dll", api, wrap, realSlot))
        LogFmt("IAT hooked %s in module %p", api, host);
}

void LoaderTryHookMono(HMODULE mono)
{
    if (!mono)
        return;
    ResolveMono(mono);
    void *sym = (void *)GetProcAddress(mono, "mono_jit_init_version");
    if (!sym)
    {
        LogError("mono_jit_init_version not exported");
        return;
    }
    if (!real_jit_init && sym != (void *)our_jit_init)
        real_jit_init = (mono_jit_init_version_t)sym;

    /* Belt and suspenders: if UnityPlayer imported Mono APIs by IAT, wrap those too. */
    HMODULE hosts[3];
    hosts[0] = GetModuleHandleW(NULL);
    hosts[1] = GetModuleHandleW(L"UnityPlayer.dll");
    hosts[2] = GetModuleHandleW(L"UnityPlayer");
    int i;
    for (i = 0; i < 3; i++)
    {
        if (!hosts[i])
            continue;
        if (i == 2 && hosts[2] == hosts[1])
            continue;
        TryIatWrap(hosts[i], "mono_assembly_load_from_full", (void *)wrap_load_from_full, (void **)&real_load_from_full);
        TryIatWrap(hosts[i], "mono_assembly_open", (void *)wrap_assembly_open, (void **)&real_assembly_open);
        TryIatWrap(hosts[i], "mono_domain_assembly_open", (void *)wrap_domain_assembly_open, (void **)&real_domain_assembly_open);
        TryIatWrap(hosts[i], "mono_domain_create_appdomain", (void *)wrap_create_appdomain, (void **)&real_create_appdomain);
        TryIatWrap(hosts[i], "mono_domain_set", (void *)wrap_domain_set, (void **)&real_domain_set);
        TryIatWrap(hosts[i], "mono_jit_init_version", (void *)our_jit_init, (void **)&real_jit_init);
    }
}

void PatchMonoExportIfAlreadyLoaded(HMODULE mono)
{
    if (!mono)
        return;
    ResolveMono(mono);
    void *sym = (void *)GetProcAddress(mono, "mono_jit_init_version");
    if (!sym || sym == (void *)our_jit_init)
        return;
    if (InterlockedCompareExchange(&g_patchedExport, 1, 0) != 0)
        return;
    BuildTrampoline((uint8_t *)sym);
}
