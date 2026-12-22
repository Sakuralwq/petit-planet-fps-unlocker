/*
 * PetitPlanetHudAgent.c — Experimental decoupled HUD visibility module (Windows x64)
 *
 * Explicit opt-in only. Loaded exclusively by the main edition into a verified
 * PetitPlanet.exe session. Communicates over a per-session restricted named pipe:
 *   \\.\pipe\PetitPlanetHudAgent.<pid>.<creationFileTime>
 *
 * Guarantees:
 *   - No files or logs written to disk; no personal paths or UIDs embedded.
 *   - No inline hooks; uses runtime IL2CPP reflection (CanvasRenderer.SetAlpha / GetAlpha).
 *   - Never alters activeSelf, enabled, raycastTarget, blocksRaycasts, or interactable.
 *   - New process always defaults to shown (desired=shown).
 *   - Disconnecting the pipe leaves the current HUD state unchanged.
 *   - Refuses all writes if the runtime self-check fails.
 *   - Foreground-only configurable hotkey (default F10); refuses blind toggle if unknown.
 */

#define _WIN32_WINNT 0x0602
#include <windows.h>
#include <psapi.h>
#include <sddl.h>
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>

#ifndef LOAD_LIBRARY_SEARCH_SYSTEM32
#define LOAD_LIBRARY_SEARCH_SYSTEM32 0x00000800
#endif

typedef void (*get_api_table_t)(void**);

/* IL2CPP API table indices verified on PetitPlanet CN 1.0.0 (236 entries). */
enum {
    API_GET_CORLIB = 11,
    API_ARRAY_LENGTH = 17,
    API_ASSEMBLY_GET_IMAGE = 24,
    API_CLASS_FROM_NAME = 33,
    API_CLASS_GET_METHOD_FROM_NAME = 45,
    API_CLASS_GET_TYPE = 61,
    API_DOMAIN_GET = 71,
    API_DOMAIN_ASSEMBLY_OPEN = 72,
    API_DOMAIN_GET_ASSEMBLIES = 73,
    API_OBJECT_GET_CLASS = 157,
    API_OBJECT_NEW = 160,
    API_RUNTIME_INVOKE = 170,
    API_STRING_LENGTH = 176,
    API_STRING_CHARS = 177,
    API_THREAD_ATTACH = 185,
    API_TYPE_GET_OBJECT = 198
};

#define API_TABLE_MIN 236
#define MAX_TARGETS 512
#define WATCHDOG_INTERVAL_MS 120
#define WATCHDOG_REWRITE_LIMIT 20
#define POLL_SLEEP_MS 25
#define PIPE_BUF_SIZE 4096

/* Verified PE fingerprints for PetitPlanet CN 1.0.0 (Unity 2022.3.43f1).
 * Refuse invoking unverified il2cpp_get_api_table slots on unknown builds. */
static const DWORD kVerifiedGaStamp = 0x6AF5ED26u;
static const DWORD kVerifiedGaSize = 0x158A3000u;
static const DWORD kVerifiedUpStamp = 0x6AF445C6u;
static const DWORD kVerifiedUpSize = 0x20B6000u;

static const char* const kHudRoots[] = {
    "/MainPage(Clone)/EntrancePanel(Clone)",
    "/MainPage(Clone)/StrengthBarPanel(Clone)",
    "/MainPage(Clone)/Joystick_WheelPanel(Clone)",
    "/MainPage(Clone)/TrackingMainPanel(Clone)",
    "/MainPage(Clone)/ToolWheelPanel(Clone)",
    "/PlayerControllerScene(Clone)/KeyMouseInput(Clone)",
    "/TopLayer/UIDpage(Clone)",
    "/HUDInfoPage(Clone)"
};

static volatile LONG g_started = 0;
static CRITICAL_SECTION g_lock;
static void* g_api[300];
static uintptr_t g_ga_base = 0;
static DWORD g_ga_size = 0;
static DWORD g_ga_stamp = 0;

static DWORD g_session_pid = 0;
static unsigned long long g_session_created = 0;

static volatile int g_phase = 0; /* 0=initializing, 1=ready, 2=unsupported, 3=error */
static int g_self_check_ok = 0;
static char g_error[96] = "initializing";

static void* g_dom = NULL;
static void* g_obj_u = NULL;
static void* g_cr = NULL;
static void* m_get_go = NULL;
static void* m_get_tr = NULL;
static void* m_get_name = NULL;
static void* m_get_parent = NULL;
static void* m_find = NULL;
static void* m_cr_set_alpha = NULL;
static void* m_cr_get_alpha = NULL;

static void* g_crs[MAX_TARGETS];
static float g_orig[MAX_TARGETS];
static void* g_prev_crs[MAX_TARGETS];
static float g_prev_orig[MAX_TARGETS];
static int g_ncr = 0;
static int g_hidden = 0; /* desired state: 0 = shown, 1 = hidden */
static int g_observed = 0; /* 0 = unknown, 1 = shown, 2 = hidden, 3 = partial */
static int g_zero_alpha = 0;
static int g_valid_count = 0;
static unsigned long long g_rewrites = 0;
static int g_consec_rewrites = 0;
static int g_watchdog_tripped = 0;
static char g_last_cmd[48] = "init";

/* Hotkey state (protected by g_lock): mods bitmask 1=Alt, 2=Ctrl, 4=Shift. vk=0 disables hotkey. */
static int g_hotkey_vk = VK_F10;
static int g_hotkey_mods = 0;
static int g_prev_hotkey_down = 0;

static char g_path_buf[2048];
static HANDLE g_pipe_thread = NULL;

static void set_error(const char* msg)
{
    EnterCriticalSection(&g_lock);
    snprintf(g_error, sizeof(g_error), "%s", msg ? msg : "");
    LeaveCriticalSection(&g_lock);
}

static int is_readable(const void* p, size_t n)
{
    MEMORY_BASIC_INFORMATION mbi;
    uintptr_t start, end, reg_end;
    if (!p || n == 0) return 0;
    if (!VirtualQuery(p, &mbi, sizeof(mbi))) return 0;
    if (mbi.State != MEM_COMMIT) return 0;
    if (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)) return 0;
    start = (uintptr_t)p;
    end = start + n;
    if (end < start) return 0;
    reg_end = (uintptr_t)mbi.BaseAddress + mbi.RegionSize;
    return reg_end >= end;
}

static int in_module_range(const void* p)
{
    uintptr_t addr = (uintptr_t)p;
    return g_ga_base != 0 && g_ga_size != 0 &&
        addr >= g_ga_base && addr < (g_ga_base + (uintptr_t)g_ga_size);
}

static int is_valid_component(void* obj, void* expected_klass)
{
    void* k;
    if (!obj || !expected_klass || !is_readable(obj, sizeof(void*))) return 0;
    k = ((void* (*)(void*))g_api[API_OBJECT_GET_CLASS])(obj);
    return k == expected_klass;
}

static void* get_class(void* dom, const char* asm_name, const char* ns, const char* nm)
{
    void* asmb = ((void* (*)(void*, const char*))g_api[API_DOMAIN_ASSEMBLY_OPEN])(dom, asm_name);
    void* img = asmb ? ((void* (*)(void*))g_api[API_ASSEMBLY_GET_IMAGE])(asmb) : NULL;
    return img ? ((void* (*)(void*, const char*, const char*))g_api[API_CLASS_FROM_NAME])(img, ns, nm) : NULL;
}

static void* get_method(void* klass, const char* name, int argc)
{
    if (!klass) return NULL;
    return ((void* (*)(void*, const char*, int))g_api[API_CLASS_GET_METHOD_FROM_NAME])(klass, name, argc);
}

static void* invoke_safe(void* method, void* obj, void** args)
{
    void* exc = NULL;
    if (!method) return NULL;
    void* ret = ((void* (*)(void*, void*, void**, void**))g_api[API_RUNTIME_INVOKE])(method, obj, args, &exc);
    return exc ? NULL : ret;
}

static void* build_type_object(void* klass)
{
    void* t = klass ? ((void* (*)(void*))g_api[API_CLASS_GET_TYPE])(klass) : NULL;
    return t ? ((void* (*)(void*))g_api[API_TYPE_GET_OBJECT])(t) : NULL;
}

static void copy_il2_ascii(void* il2str, char* out, size_t out_sz)
{
    uint32_t len, i;
    size_t pos = 0;
    const wchar_t* ch;
    if (!out || out_sz == 0) return;
    out[0] = 0;
    if (!il2str || !is_readable(il2str, 0x18)) return;
    len = ((uint32_t (*)(void*))g_api[API_STRING_LENGTH])(il2str);
    ch = ((const wchar_t* (*)(void*))g_api[API_STRING_CHARS])(il2str);
    if (len == 0 || !is_readable(ch, sizeof(wchar_t))) return;
    for (i = 0; i < len && i < 200 && pos + 1 < out_sz; i++) {
        if ((((uintptr_t)&ch[i] + 1u) & 0xFFFu) <= 1u) {
            if (!is_readable(&ch[i], sizeof(wchar_t))) break;
        }
        wchar_t c = ch[i];
        out[pos++] = (c >= 32 && c < 127) ? (char)c : '?';
    }
    out[pos] = 0;
}

static const char* build_path(void* tr)
{
    char seg[220];
    char tmp[2048];
    int first = 1, guard = 0;
    void* cur = tr;
    g_path_buf[0] = 0;
    while (cur && guard++ < 48) {
        void* go = invoke_safe(m_get_go, cur, NULL);
        void* nm = go ? invoke_safe(m_get_name, go, NULL) : NULL;
        if (nm) copy_il2_ascii(nm, seg, sizeof(seg));
        else { seg[0] = '?'; seg[1] = 0; }
        if (first) {
            snprintf(g_path_buf, sizeof(g_path_buf), "%s", seg);
            first = 0;
        } else {
            size_t sl = strlen(seg), pl = strlen(g_path_buf);
            if (sl + pl + 2 < sizeof(g_path_buf)) {
                memcpy(tmp, seg, sl);
                tmp[sl] = '/';
                memcpy(tmp + sl + 1, g_path_buf, pl + 1);
                memcpy(g_path_buf, tmp, sl + pl + 2);
            }
        }
        cur = invoke_safe(m_get_parent, cur, NULL);
    }
    return g_path_buf;
}

static int is_hud_path(const char* path)
{
    size_t i;
    if (!path) return 0;
    for (i = 0; i < sizeof(kHudRoots) / sizeof(kHudRoots[0]); i++) {
        if (strstr(path, kHudRoots[i]) != NULL) return 1;
    }
    return 0;
}

static void refresh_observed_locked(void)
{
    int i, valid = 0, zero = 0, vis_valid = 0, vis_zero = 0;
    if (!g_self_check_ok) {
        g_valid_count = 0;
        g_zero_alpha = 0;
        g_observed = 0;
        return;
    }
    for (i = 0; i < g_ncr; i++) {
        if (!is_valid_component(g_crs[i], g_cr)) continue;
        void* r = invoke_safe(m_cr_get_alpha, g_crs[i], NULL);
        if (r && is_readable(r, 0x14)) {
            float a = *(float*)((char*)r + 0x10);
            valid++;
            if (a < 0.01f) zero++;
            /* Exclude elements whose baseline alpha was already zero (e.g. inactive fx nodes)
             * so baseline shown state does not stay stuck reporting 'partial'. */
            if (g_orig[i] >= 0.01f) {
                vis_valid++;
                if (a < 0.01f) vis_zero++;
            }
        }
    }
    g_valid_count = valid;
    g_zero_alpha = zero;
    if (valid == 0) g_observed = 0;
    else {
        int chk_valid = (vis_valid > 0) ? vis_valid : valid;
        int chk_zero = (vis_valid > 0) ? vis_zero : zero;
        if (chk_zero == chk_valid) g_observed = 2;
        else if (chk_zero == 0) g_observed = 1;
        else g_observed = 3;
    }
}

static int find_prev_orig_locked(void* comp, int prev_count, float* out_orig)
{
    int i;
    for (i = 0; i < prev_count; i++) {
        if (g_prev_crs[i] == comp) {
            *out_orig = g_prev_orig[i];
            return 1;
        }
    }
    return 0;
}

static void rescan_crs_locked(void)
{
    int sort_mode = 0;
    int prev_ncr = g_ncr;
    void* args[2];
    void* ret;
    if (prev_ncr > 0) {
        memcpy(g_prev_crs, g_crs, (size_t)prev_ncr * sizeof(g_crs[0]));
        memcpy(g_prev_orig, g_orig, (size_t)prev_ncr * sizeof(g_orig[0]));
    }
    g_ncr = 0;
    if (!g_self_check_ok) return;
    args[0] = build_type_object(g_cr);
    args[1] = &sort_mode;
    if (!args[0]) return;
    ret = invoke_safe(m_find, NULL, args);
    if (ret && is_readable(ret, 0x20)) {
        uint32_t n = ((uint32_t (*)(void*))g_api[API_ARRAY_LENGTH])(ret);
        void** vec = (void**)((char*)ret + 0x20);
        uint32_t k;
        for (k = 0; k < n && k < 5000 && g_ncr < MAX_TARGETS; k++) {
            if (!is_readable(&vec[k], sizeof(void*))) break;
            void* c = vec[k];
            if (!is_valid_component(c, g_cr)) continue;
            void* tr = invoke_safe(m_get_tr, c, NULL);
            if (!tr) continue;
            const char* p = build_path(tr);
            if (is_hud_path(p)) {
                float orig = 1.0f;
                /* Preserve original pre-hide alpha when rescanning while already hidden. */
                if (!(g_hidden && find_prev_orig_locked(c, prev_ncr, &orig))) {
                    void* r = invoke_safe(m_cr_get_alpha, c, NULL);
                    orig = (r && is_readable(r, 0x14)) ? *(float*)((char*)r + 0x10) : 1.0f;
                }
                g_crs[g_ncr] = c;
                g_orig[g_ncr] = orig;
                g_ncr++;
            }
        }
    }
    refresh_observed_locked();
}

static void do_hide_locked(const char* src)
{
    int i;
    float z = 0.0f;
    snprintf(g_last_cmd, sizeof(g_last_cmd), "%s", src);
    if (!g_self_check_ok) {
        g_observed = 0;
        return;
    }
    if (!g_hidden || g_valid_count == 0) rescan_crs_locked();
    if (g_ncr <= 0 || g_valid_count == 0) {
        g_observed = 0;
        snprintf(g_error, sizeof(g_error), "no_targets");
        return;
    }
    g_consec_rewrites = 0;
    g_watchdog_tripped = 0;
    g_error[0] = 0;
    for (i = 0; i < g_ncr; i++) {
        if (!is_valid_component(g_crs[i], g_cr)) continue;
        if (g_orig[i] < 0.01f) continue;
        void* a[2] = { &z, NULL };
        invoke_safe(m_cr_set_alpha, g_crs[i], a);
    }
    g_hidden = 1;
    refresh_observed_locked();
}

static void do_show_locked(const char* src)
{
    int i;
    snprintf(g_last_cmd, sizeof(g_last_cmd), "%s", src);
    if (!g_self_check_ok) {
        g_observed = 0;
        return;
    }
    g_consec_rewrites = 0;
    g_watchdog_tripped = 0;
    g_error[0] = 0;
    /* Do not overwrite live game alphas with cached startup snapshots when already shown. */
    if (!g_hidden) {
        refresh_observed_locked();
        return;
    }
    if (g_ncr > 0) {
        for (i = 0; i < g_ncr; i++) {
            if (!is_valid_component(g_crs[i], g_cr)) continue;
            float orig = g_orig[i];
            void* a[2] = { &orig, NULL };
            invoke_safe(m_cr_set_alpha, g_crs[i], a);
        }
    }
    g_hidden = 0;
    refresh_observed_locked();
}

static void do_toggle_hotkey_locked(void)
{
    if (!g_self_check_ok) return;
    if (!g_hidden) {
        rescan_crs_locked();
        if (g_observed == 0) {
            snprintf(g_last_cmd, sizeof(g_last_cmd), "hotkey:skip_unknown");
            return;
        }
        do_hide_locked("hotkey");
    } else {
        do_show_locked("hotkey");
    }
}

static void format_status_locked(char* buf, size_t sz)
{
    const char* obs = (g_observed == 1) ? "shown"
        : (g_observed == 2) ? "hidden"
        : (g_observed == 3) ? "partial"
        : "unknown";
    const char* phase = (g_phase == 1) ? "ready"
        : (g_phase == 2) ? "unsupported"
        : (g_phase == 3) ? "error"
        : "initializing";
    snprintf(buf, sz,
        "agent=PetitPlanetHudAgent-1.0.4\n"
        "session_pid=%lu\n"
        "session_created=%llu\n"
        "phase=%s\n"
        "selfCheck=%s\n"
        "clientStamp=0x%08lX\n"
        "clientImageSize=0x%lX\n"
        "desired=%s\n"
        "observed=%s\n"
        "hudTargets=%d\n"
        "validTargets=%d\n"
        "zeroAlpha=%d\n"
        "rewrites=%llu\n"
        "hotkeyVk=%d\n"
        "hotkeyMods=%d\n"
        "lastCmd=%s\n"
        "error=%s\n"
        "updatedTickMs=%llu\n"
        "END\n",
        (unsigned long)g_session_pid,
        g_session_created,
        phase,
        g_self_check_ok ? "ok" : "failed",
        (unsigned long)g_ga_stamp,
        (unsigned long)g_ga_size,
        g_hidden ? "hidden" : "shown",
        obs,
        g_ncr,
        g_valid_count,
        g_zero_alpha,
        g_rewrites,
        (int)g_hotkey_vk,
        (int)g_hotkey_mods,
        g_last_cmd,
        g_error,
        (unsigned long long)GetTickCount64());
}

static int read_pe_fingerprint(HMODULE mod, DWORD* out_stamp, DWORD* out_size)
{
    const unsigned char* base = (const unsigned char*)mod;
    const IMAGE_DOS_HEADER* dos;
    const IMAGE_NT_HEADERS64* nt;
    if (!mod || !is_readable(base, sizeof(IMAGE_DOS_HEADER))) return 0;
    dos = (const IMAGE_DOS_HEADER*)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE || dos->e_lfanew <= 0 || dos->e_lfanew > 0x1000) return 0;
    nt = (const IMAGE_NT_HEADERS64*)(base + dos->e_lfanew);
    if (!is_readable(nt, sizeof(IMAGE_NT_HEADERS64)) || nt->Signature != IMAGE_NT_SIGNATURE) return 0;
    if (nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64 ||
        nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return 0;
    if (out_stamp) *out_stamp = nt->FileHeader.TimeDateStamp;
    if (out_size) *out_size = nt->OptionalHeader.SizeOfImage;
    return 1;
}

static int run_self_check(HMODULE ga)
{
    HMODULE up;
    DWORD up_stamp = 0, up_size = 0;
    get_api_table_t gt;
    int i;
    size_t asm_count = 0;
    void* corlib;
    void* sys_obj;
    void* inst;
    void* m_to_string;
    void* str_ret;
    char check_text[64];

    if (!read_pe_fingerprint(ga, &g_ga_stamp, &g_ga_size)) {
        set_error("bad_pe_header");
        return 0;
    }
    g_ga_base = (uintptr_t)ga;

    if (g_ga_stamp != kVerifiedGaStamp || g_ga_size != kVerifiedGaSize) {
        set_error("version_mismatch");
        return 0;
    }
    up = GetModuleHandleW(L"UnityPlayer.dll");
    if (!up || !read_pe_fingerprint(up, &up_stamp, &up_size) ||
        up_stamp != kVerifiedUpStamp || up_size != kVerifiedUpSize) {
        set_error("unity_version_mismatch");
        return 0;
    }

    gt = (get_api_table_t)(void*)GetProcAddress(ga, "il2cpp_get_api_table");
    if (!gt || !in_module_range((const void*)gt)) {
        set_error("missing_api_table");
        return 0;
    }

    memset(g_api, 0, sizeof(g_api));
    gt(g_api);
    for (i = 0; i < API_TABLE_MIN; i++) {
        if (!in_module_range(g_api[i])) {
            set_error("api_bounds_failed");
            return 0;
        }
    }

    for (i = 0; i < 300; i++) {
        g_dom = ((void* (*)(void))g_api[API_DOMAIN_GET])();
        if (g_dom) break;
        Sleep(100);
    }
    if (!g_dom) {
        set_error("domain_not_ready");
        return 0;
    }

    ((void* (*)(void*))g_api[API_THREAD_ATTACH])(g_dom);
    corlib = ((void* (*)(void))g_api[API_GET_CORLIB])();
    if (!corlib) {
        set_error("corlib_null");
        return 0;
    }
    ((void* (*)(void*, size_t*))g_api[API_DOMAIN_GET_ASSEMBLIES])(g_dom, &asm_count);
    if (asm_count < 20) {
        set_error("assemblies_low");
        return 0;
    }

    sys_obj = ((void* (*)(void*, const char*, const char*))g_api[API_CLASS_FROM_NAME])(corlib, "System", "Object");
    m_to_string = get_method(sys_obj, "ToString", 0);
    inst = sys_obj ? ((void* (*)(void*))g_api[API_OBJECT_NEW])(sys_obj) : NULL;
    str_ret = (inst && m_to_string) ? invoke_safe(m_to_string, inst, NULL) : NULL;
    copy_il2_ascii(str_ret, check_text, sizeof(check_text));
    if (strcmp(check_text, "System.Object") != 0) {
        set_error("tostring_selfcheck_failed");
        return 0;
    }

    g_obj_u = get_class(g_dom, "UnityEngine.CoreModule.dll", "UnityEngine", "Object");
    g_cr = get_class(g_dom, "UnityEngine.UIModule.dll", "UnityEngine", "CanvasRenderer");
    m_get_go = get_method(get_class(g_dom, "UnityEngine.CoreModule.dll", "UnityEngine", "Component"), "get_gameObject", 0);
    m_get_tr = get_method(get_class(g_dom, "UnityEngine.CoreModule.dll", "UnityEngine", "Component"), "get_transform", 0);
    m_get_name = get_method(g_obj_u, "get_name", 0);
    m_get_parent = get_method(get_class(g_dom, "UnityEngine.CoreModule.dll", "UnityEngine", "Transform"), "get_parent", 0);
    m_find = get_method(g_obj_u, "FindObjectsByType", 2);
    m_cr_set_alpha = get_method(g_cr, "SetAlpha", 1);
    m_cr_get_alpha = get_method(g_cr, "GetAlpha", 0);

    if (!g_obj_u || !g_cr || !m_get_go || !m_get_tr || !m_get_name ||
        !m_get_parent || !m_find || !m_cr_set_alpha || !m_cr_get_alpha) {
        set_error("unity_method_missing");
        return 0;
    }

    set_error("");
    return 1;
}

static PSECURITY_DESCRIPTOR build_user_pipe_sd(void)
{
    HANDLE token = NULL;
    DWORD len = 0;
    TOKEN_USER* tu = NULL;
    LPWSTR sid_str = NULL;
    WCHAR sddl[256];
    PSECURITY_DESCRIPTOR sd = NULL;

    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return NULL;
    GetTokenInformation(token, TokenUser, NULL, 0, &len);
    if (len == 0) { CloseHandle(token); return NULL; }
    tu = (TOKEN_USER*)HeapAlloc(GetProcessHeap(), 0, len);
    if (!tu) { CloseHandle(token); return NULL; }
    if (GetTokenInformation(token, TokenUser, tu, len, &len) &&
        ConvertSidToStringSidW(tu->User.Sid, &sid_str)) {
        _snwprintf(sddl, sizeof(sddl) / sizeof(sddl[0]),
            L"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;%ls)", sid_str);
        ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, &sd, NULL);
        LocalFree(sid_str);
    }
    HeapFree(GetProcessHeap(), 0, tu);
    CloseHandle(token);
    return sd;
}

static void handle_command(const char* raw, char* resp, size_t resp_sz)
{
    char line[128];
    size_t i = 0;
    while (*raw == ' ' || *raw == '\t' || *raw == '\r' || *raw == '\n') raw++;
    while (raw[i] && raw[i] != '\r' && raw[i] != '\n' && i + 1 < sizeof(line)) {
        line[i] = raw[i];
        i++;
    }
    line[i] = 0;
    while (i > 0 && (line[i - 1] == ' ' || line[i - 1] == '\t')) line[--i] = 0;

    static int pipe_attached = 0;
    EnterCriticalSection(&g_lock);
    if (g_self_check_ok && g_dom && !pipe_attached) {
        ((void* (*)(void*))g_api[API_THREAD_ATTACH])(g_dom);
        pipe_attached = 1;
    }
    if (strcmp(line, "STATUS") == 0) {
        refresh_observed_locked();
    } else if (strcmp(line, "RESCAN") == 0) {
        rescan_crs_locked();
        snprintf(g_last_cmd, sizeof(g_last_cmd), "rescan");
    } else if (strcmp(line, "HIDE") == 0) {
        do_hide_locked("pipe:hide");
    } else if (strcmp(line, "SHOW") == 0) {
        do_show_locked("pipe:show");
    } else if (strncmp(line, "HOTKEY ", 7) == 0) {
        int vk = 0, mods = 0;
        char extra = 0;
        if (sscanf(line + 7, "%d %d %c", &vk, &mods, &extra) == 2 &&
            vk >= 0 && vk <= 0xFE && mods >= 0 && mods <= 7 &&
            !(vk == 0 && mods != 0)) {
            g_hotkey_vk = vk;
            g_hotkey_mods = mods;
            g_prev_hotkey_down = 0;
            g_error[0] = 0;
            snprintf(g_last_cmd, sizeof(g_last_cmd), "hotkey_cfg");
        } else {
            snprintf(g_error, sizeof(g_error), "bad_hotkey");
        }
    } else {
        snprintf(g_error, sizeof(g_error), "unknown_cmd");
    }
    format_status_locked(resp, resp_sz);
    LeaveCriticalSection(&g_lock);
}

static DWORD WINAPI pipe_server_thread(LPVOID param)
{
    WCHAR pipe_name[128];
    PSECURITY_DESCRIPTOR sd = build_user_pipe_sd();
    SECURITY_ATTRIBUTES sa;
    char req[256];
    char resp[1024];
    (void)param;

    _snwprintf(pipe_name, sizeof(pipe_name) / sizeof(pipe_name[0]),
        L"\\\\.\\pipe\\PetitPlanetHudAgent.%lu.%llu",
        (unsigned long)g_session_pid, g_session_created);
    ZeroMemory(&sa, sizeof(sa));
    sa.nLength = sizeof(sa);
    sa.lpSecurityDescriptor = sd;
    sa.bInheritHandle = FALSE;

    for (;;) {
        HANDLE hp = CreateNamedPipeW(
            pipe_name,
            PIPE_ACCESS_DUPLEX,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
            1,
            PIPE_BUF_SIZE,
            PIPE_BUF_SIZE,
            2000,
            sd ? &sa : NULL);
        if (hp == INVALID_HANDLE_VALUE) {
            Sleep(500);
            continue;
        }
        if (ConnectNamedPipe(hp, NULL) || GetLastError() == ERROR_PIPE_CONNECTED) {
            DWORD total = 0;
            while (total + 1 < sizeof(req)) {
                DWORD rd = 0;
                if (!ReadFile(hp, req + total, (DWORD)(sizeof(req) - 1 - total), &rd, NULL) || rd == 0)
                    break;
                total += rd;
                req[total] = 0;
                if (strchr(req, '\n') != NULL) break;
            }
            if (total > 0) {
                DWORD wr = 0;
                req[total] = 0;
                handle_command(req, resp, sizeof(resp));
                WriteFile(hp, resp, (DWORD)strlen(resp), &wr, NULL);
                FlushFileBuffers(hp);
            }
            /* Never restore HUD on pipe disconnect: caller exit must leave game unchanged. */
            DisconnectNamedPipe(hp);
        }
        CloseHandle(hp);
    }
    if (sd) LocalFree(sd);
    return 0;
}

static int is_hotkey_combo_down_locked(int* out_is_foreground)
{
    int vk = g_hotkey_vk;
    int mods = g_hotkey_mods;
    HWND fg;
    DWORD fpid = 0;
    int alt_down, ctrl_down, shift_down, win_down;
    if (out_is_foreground) *out_is_foreground = 0;
    if (vk <= 0) return 0;
    fg = GetForegroundWindow();
    if (!fg) return 0;
    GetWindowThreadProcessId(fg, &fpid);
    if (fpid != g_session_pid) return 0;
    if (out_is_foreground) *out_is_foreground = 1;
    win_down = ((GetAsyncKeyState(VK_LWIN) | GetAsyncKeyState(VK_RWIN)) & 0x8000) != 0;
    if (win_down) return 0;
    if ((GetAsyncKeyState(vk) & 0x8000) == 0) return 0;
    alt_down = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
    ctrl_down = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
    shift_down = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
    if (((mods & 1) != 0) != alt_down) return 0;
    if (((mods & 2) != 0) != ctrl_down) return 0;
    if (((mods & 4) != 0) != shift_down) return 0;
    return 1;
}

static DWORD WINAPI worker_thread(LPVOID param)
{
    HMODULE ga = NULL;
    FILETIME ct, et, kt, ut;
    int already_loaded = (GetModuleHandleW(L"GameAssembly.dll") != NULL);
    unsigned long long last_wd = 0;
    int i;
    (void)param;

    InitializeCriticalSection(&g_lock);
    g_session_pid = GetCurrentProcessId();
    if (GetProcessTimes(GetCurrentProcess(), &ct, &et, &kt, &ut)) {
        ULARGE_INTEGER u;
        u.LowPart = ct.dwLowDateTime;
        u.HighPart = ct.dwHighDateTime;
        g_session_created = u.QuadPart;
    }

    /* Start pipe server early so UI can see initializing/unsupported status cleanly. */
    g_pipe_thread = CreateThread(NULL, 0, pipe_server_thread, NULL, 0, NULL);

    for (i = 0; i < 900; i++) {
        ga = GetModuleHandleW(L"GameAssembly.dll");
        if (ga && GetModuleHandleW(L"UnityPlayer.dll")) break;
        Sleep(100);
    }
    if (!ga) {
        EnterCriticalSection(&g_lock);
        g_phase = 3;
        snprintf(g_error, sizeof(g_error), "game_assembly_missing");
        LeaveCriticalSection(&g_lock);
        return 0;
    }

    if (!already_loaded) {
        int waited = 0;
        while (waited < 20000 && FindWindowW(L"UnityWndClass", NULL) == NULL) {
            Sleep(100);
            waited += 100;
        }
        Sleep(8000);
    }

    /* Run self-check without holding g_lock so STATUS queries never stall. */
    {
        int ok = run_self_check(ga);
        EnterCriticalSection(&g_lock);
        g_self_check_ok = ok;
        g_phase = ok ? 1 : 2;
        if (ok) {
            rescan_crs_locked();
            snprintf(g_last_cmd, sizeof(g_last_cmd), "ready");
        }
        LeaveCriticalSection(&g_lock);
    }

    for (;;) {
        unsigned long long now = GetTickCount64();
        DWORD sleep_ms = POLL_SLEEP_MS;
        EnterCriticalSection(&g_lock);
        {
            int hk_vk = g_hotkey_vk;
            int hidden = g_hidden;
            int wd_active = g_self_check_ok && hidden && !g_watchdog_tripped;
            int is_fg = 0;
            int down = is_hotkey_combo_down_locked(&is_fg);
            if (down && !g_prev_hotkey_down) {
                do_toggle_hotkey_locked();
            }
            g_prev_hotkey_down = down;
            if (!wd_active) {
                if (hk_vk <= 0) sleep_ms = 250;
                else if (!is_fg) sleep_ms = 120;
            }
        }
        if (g_self_check_ok && g_hidden && !g_watchdog_tripped &&
            now - last_wd >= WATCHDOG_INTERVAL_MS) {
            last_wd = now;
            {
                float z = 0.0f;
                int rewritten = 0;
                int valid = 0;
                for (i = 0; i < g_ncr; i++) {
                    if (!is_valid_component(g_crs[i], g_cr)) continue;
                    valid++;
                    if (g_orig[i] < 0.01f) continue;
                    void* r = invoke_safe(m_cr_get_alpha, g_crs[i], NULL);
                    if (r && is_readable(r, 0x14)) {
                        float a = *(float*)((char*)r + 0x10);
                        if (a > 0.01f) {
                            void* av[2] = { &z, NULL };
                            invoke_safe(m_cr_set_alpha, g_crs[i], av);
                            rewritten++;
                            g_rewrites++;
                        }
                    }
                }
                if (valid == 0) {
                    g_observed = 0;
                } else if (rewritten > 0) {
                    g_consec_rewrites++;
                    if (g_consec_rewrites >= WATCHDOG_REWRITE_LIMIT) {
                        g_watchdog_tripped = 1;
                        snprintf(g_error, sizeof(g_error), "rewrite_limit");
                    }
                    refresh_observed_locked();
                } else {
                    g_consec_rewrites = 0;
                }
            }
        }
        LeaveCriticalSection(&g_lock);
        Sleep(sleep_ms);
    }
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE hinst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(hinst);
        if (InterlockedCompareExchange(&g_started, 1, 0) == 0) {
            HANDLE t = CreateThread(NULL, 0, worker_thread, NULL, 0, NULL);
            if (t) CloseHandle(t);
        }
    }
    return TRUE;
}
