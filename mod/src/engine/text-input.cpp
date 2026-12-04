#include "text-input.hpp"

#include "window.hpp"
#include "log.hpp"
#include "engine/ptr.hpp"
#include "engine/exe_side.hpp"
#include "engine/ktdedupe-core.hpp"
#include "loader/boot.hpp"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cctype>
#include <cstring>

namespace engine::text_input {

    namespace {

        constexpr int kQueueCap = 96;
        constexpr int kHookCap  = 128;
        constexpr uint64_t kPollTimeoutMs = 500;
        constexpr uint64_t kThreadStopMs  = 1500;

        bool        g_cur[256]{};
        bool        g_prev[256]{};
        Key         g_queue[kQueueCap]{};
        int         g_queueN = 0;
        std::atomic<int> g_owner{ static_cast<int>(Owner::None) };

        // Producers: the dedicated low-level hook thread and the game thread's
        // GetRawInputData thunk. A key normally reaches only one of them.
        struct HookKey { uint16_t vk = 0; uint16_t ch = 0; };
        HookKey g_hookRing[kHookCap]{};
        std::atomic<unsigned> g_hookW{ 0 };
        std::atomic<unsigned> g_hookR{ 0 };
        std::atomic_flag g_hookRingLock = ATOMIC_FLAG_INIT;
        std::atomic<uint8_t> g_hookDown[256]{};
        std::atomic<uint8_t> g_rawDown[256]{};
        // build-202 ktdedupe + t2r-kt-dedupe-old.txt
        engine::ktdedupe::KtDedupe g_ktd{};
        int g_ktOld = -1;
        uint64_t g_ktOldAt = 0;

        bool KtOld()
        {
            const uint64_t n = ::GetTickCount64();
            if (g_ktOld < 0 || n - g_ktOldAt > 2000) {
                g_ktOldAt = n;
                g_ktOld = engine::exe_side::Exists("t2r-kt-dedupe-old.txt") ? 1 : 0;
            }
            return g_ktOld != 0;
        }
        std::atomic<uint64_t> g_seen{ 0 };
        std::atomic<int> g_threadOn{ 0 };
        std::atomic<bool> g_lowLevelReady{ false };
        std::atomic<bool> g_rawGateReady{ false };
        std::atomic<bool> g_installTried{ false };

        void Push(int vk, uint32_t ch)
        {
            if (g_queueN >= kQueueCap) return;
            g_queue[g_queueN++] = Key{ vk, ch, true };
        }

        // Ring of keys produced by either hook. The lock only covers one write /
        // read; the game thread drains it in BeginFrame.
        void PushHook(int vk, uint32_t ch, int src)
        {
            while (g_hookRingLock.test_and_set(std::memory_order_acquire))
                ::YieldProcessor();
            // build-202 ktdedupe: drop a duplicate seen by the other producer.
            if (!KtOld() && g_ktd.Drop(src, vk, ::GetTickCount64())) {
                g_hookRingLock.clear(std::memory_order_release);
                return;
            }
            const unsigned w = g_hookW.load(std::memory_order_relaxed);
            const unsigned r = g_hookR.load(std::memory_order_acquire);
            if (w - r < kHookCap) {
                g_hookRing[w % kHookCap] = HookKey{
                    static_cast<uint16_t>(vk), static_cast<uint16_t>(ch) };
                g_hookW.store(w + 1, std::memory_order_release);
            }
            g_hookRingLock.clear(std::memory_order_release);
        }

        bool TakeHook(HookKey& out)
        {
            while (g_hookRingLock.test_and_set(std::memory_order_acquire))
                ::YieldProcessor();
            const unsigned r = g_hookR.load(std::memory_order_relaxed);
            const unsigned w = g_hookW.load(std::memory_order_acquire);
            bool ok = false;
            if (r != w) {
                out = g_hookRing[r % kHookCap];
                g_hookR.store(r + 1, std::memory_order_release);
                ok = true;
            }
            g_hookRingLock.clear(std::memory_order_release);
            return ok;
        }

        void ClearHooks()
        {
            for (int vk = 0; vk < 256; ++vk) {
                g_hookDown[vk].store(0, std::memory_order_relaxed);
                g_rawDown[vk].store(0, std::memory_order_relaxed);
            }
            g_hookR.store(g_hookW.load(std::memory_order_relaxed),
                std::memory_order_relaxed);
            g_ktd.Reset();
        }

        bool Capturing()
        {
            return g_owner.load(std::memory_order_relaxed) != static_cast<int>(Owner::None);
        }

        bool Fresh()
        {
            return ::GetTickCount64() - g_seen.load(std::memory_order_relaxed) < kPollTimeoutMs;
        }

        bool CaptureReady()
        {
            return g_lowLevelReady.load(std::memory_order_relaxed)
                || g_rawGateReady.load(std::memory_order_relaxed);
        }

        bool Modifier(int vk)
        {
            switch (vk) {
            case VK_SHIFT: case VK_LSHIFT: case VK_RSHIFT:
            case VK_CONTROL: case VK_LCONTROL: case VK_RCONTROL:
            case VK_MENU: case VK_LMENU: case VK_RMENU:
            case VK_LWIN: case VK_RWIN:
            case VK_CAPITAL: case VK_NUMLOCK:
                return true;
            default:
                return false;
            }
        }

        // ToUnicodeEx with flags=4 does not change the keyboard state, so dead
        // keys / AltGr Polish letters follow the player's own layout safely.
        uint32_t Translate(int vk, UINT scan, HKL layout)
        {
            BYTE ks[256]{};
            if (::GetAsyncKeyState(VK_SHIFT) & 0x8000)
                ks[VK_SHIFT] = ks[VK_LSHIFT] = 0x80;
            if (::GetAsyncKeyState(VK_CONTROL) & 0x8000)
                ks[VK_CONTROL] = ks[VK_LCONTROL] = 0x80;
            if (::GetAsyncKeyState(VK_MENU) & 0x8000)
                ks[VK_MENU] = ks[VK_RMENU] = 0x80;
            if (::GetKeyState(VK_CAPITAL) & 1)
                ks[VK_CAPITAL] = 1;
            WCHAR wb[4]{};
            const int n = ::ToUnicodeEx(static_cast<UINT>(vk), scan, ks, wb, 4, 4, layout);
            return n == 1 ? static_cast<uint32_t>(wb[0]) : 0;
        }

        bool AltWithoutControl()
        {
            return (::GetAsyncKeyState(VK_MENU) & 0x8000)
                && !(::GetAsyncKeyState(VK_CONTROL) & 0x8000);
        }

        bool WindowsDown()
        {
            return ((::GetAsyncKeyState(VK_LWIN) | ::GetAsyncKeyState(VK_RWIN)) & 0x8000) != 0;
        }

        // GetAsyncKeyState gives the virtual key, not the character. This is the
        // fallback when no hook could be installed; ToUnicode uses the live state.
        void QueueKey(int vk)
        {
            BYTE ks[256]{};
            if (!::GetKeyboardState(ks)) {
                Push(vk, 0);
                return;
            }
            const UINT scan = ::MapVirtualKeyW(static_cast<UINT>(vk), MAPVK_VK_TO_VSC);
            WCHAR w[8]{};
            const int n = ::ToUnicode(static_cast<UINT>(vk), scan, ks, w, 8, 0);
            if (n <= 0) {
                Push(vk, 0);
                return;
            }
            for (int i = 0; i < n && i < 8; ++i) {
                WCHAR cp = w[i];
                if (cp == 0) continue;
                if (cp >= 0xD800 && cp < 0xE000 && i + 1 < n) cp = w[++i];
                Push(vk, static_cast<uint32_t>(cp));
            }
        }

        // ---- low-level keyboard hook (gearup13.c kt_ll_proc / kt_thread) ------------
        LRESULT CALLBACK LowLevelProc(int code, WPARAM wp, LPARAM lp)
        {
            if (code == HC_ACTION) {
                const KBDLLHOOKSTRUCT* k = reinterpret_cast<const KBDLLHOOKSTRUCT*>(lp);
                const int vk = static_cast<int>(k->vkCode & 0xFF);
                const bool down = wp == WM_KEYDOWN || wp == WM_SYSKEYDOWN;
                const bool up = wp == WM_KEYUP || wp == WM_SYSKEYUP;
                if (up && g_hookDown[vk].exchange(0, std::memory_order_relaxed))
                    return 1;   // the engine never sees an up without its down
                if (down && Capturing() && !Modifier(vk) && Fresh()
                    && !AltWithoutControl() && !WindowsDown()
                    && engine::window::Focused()) {
                    HWND fg = ::GetForegroundWindow();
                    HKL hkl = ::GetKeyboardLayout(::GetWindowThreadProcessId(fg, nullptr));
                    PushHook(vk, Translate(vk, k->scanCode, hkl), 0);
                    g_hookDown[vk].store(1, std::memory_order_relaxed);
                    return 1;
                }
            }
            return ::CallNextHookEx(nullptr, code, wp, lp);
        }

        DWORD WINAPI HookThread(void*)
        {
            HHOOK h = ::SetWindowsHookExW(WH_KEYBOARD_LL, &LowLevelProc,
                ::GetModuleHandleW(nullptr), 0);
            g_lowLevelReady.store(h != nullptr, std::memory_order_relaxed);
            TO1_LOG("[text-input] low-level keyboard hook %s\n", h ? "installed" : "FAILED");
            if (!h) {
                g_threadOn.store(0, std::memory_order_relaxed);
                return 0;
            }
            ::SetTimer(nullptr, 1, 250, nullptr);
            MSG m;
            while (::GetMessageW(&m, nullptr, 0, 0) > 0) {
                if (m.message == WM_TIMER
                    && ::GetTickCount64() - g_seen.load(std::memory_order_relaxed) > kThreadStopMs)
                    break;
                ::TranslateMessage(&m);
                ::DispatchMessageW(&m);
            }
            ::KillTimer(nullptr, 1);
            ::UnhookWindowsHookEx(h);
            g_lowLevelReady.store(false, std::memory_order_relaxed);
            g_threadOn.store(0, std::memory_order_relaxed);
            return 0;
        }

        void KeepAlive()
        {
            g_seen.store(::GetTickCount64(), std::memory_order_relaxed);
            int expected = 0;
            if (!g_threadOn.compare_exchange_strong(expected, 1, std::memory_order_relaxed)) {
                if (expected != 0)
                    return;
            }
            HANDLE t = ::CreateThread(nullptr, 0, &HookThread, nullptr, 0, nullptr);
            if (t)
                ::CloseHandle(t);
            else
                g_threadOn.store(0, std::memory_order_relaxed);
        }

        // ---- raw-input import gate (gearup13.c kt_grid_hook / kt_raw_install) -------
        using FnGetRawInputData = UINT (WINAPI *)(HRAWINPUT, UINT, LPVOID, PUINT, UINT);
        FnGetRawInputData g_realRawInput = nullptr;

        bool AsciiEq(const char* a, const char* b)
        {
            while (*a && *b) {
                const unsigned ca = static_cast<unsigned char>(*a++);
                const unsigned cb = static_cast<unsigned char>(*b++);
                if (std::tolower(ca) != std::tolower(cb)) return false;
            }
            return *a == 0 && *b == 0;
        }

        bool RawEat(RAWKEYBOARD* kb)
        {
            const int vk = kb->VKey & 0xFF;
            const bool up = (kb->Flags & RI_KEY_BREAK) != 0;
            if (!vk || vk == 0xFF) return false;
            if (up) {
                if (g_rawDown[vk].exchange(0, std::memory_order_relaxed)) return true;
                return false;
            }
            if (!Capturing() || !Fresh() || Modifier(vk)
                || AltWithoutControl() || WindowsDown())
                return false;
            const UINT scan = static_cast<UINT>(kb->MakeCode)
                | ((kb->Flags & RI_KEY_E0) ? 0xE000u : 0u);
            PushHook(vk, Translate(vk, scan, ::GetKeyboardLayout(0)), 1);
            g_rawDown[vk].store(1, std::memory_order_relaxed);
            return true;
        }

        UINT WINAPI RawInputThunk(HRAWINPUT h, UINT cmd, LPVOID data, PUINT sz, UINT hs)
        {
            const UINT r = g_realRawInput(h, cmd, data, sz, hs);
            if (cmd != RID_INPUT || !data || r == static_cast<UINT>(-1)
                || r < sizeof(RAWINPUTHEADER) + sizeof(RAWKEYBOARD))
                return r;
            RAWINPUT* ri = static_cast<RAWINPUT*>(data);
            if (ri->header.dwType == RIM_TYPEKEYBOARD && RawEat(&ri->data.keyboard)) {
                ri->data.keyboard.VKey = 0xFF;
                ri->data.keyboard.MakeCode = KEYBOARD_OVERRUN_MAKE_CODE;
                ri->data.keyboard.Message = 0;
            }
            return r;
        }

        void InstallRawGate()
        {
            uint8_t* base = reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
            if (!base || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(base),
                    sizeof(IMAGE_DOS_HEADER)))
                return;
            const IMAGE_DOS_HEADER* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
            if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(base + dos->e_lfanew),
                    sizeof(IMAGE_NT_HEADERS64)))
                return;
            const IMAGE_NT_HEADERS64* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(
                base + dos->e_lfanew);
            const IMAGE_DATA_DIRECTORY dd =
                nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
            if (!dd.VirtualAddress || !engine::ptr::Readable(
                    reinterpret_cast<uintptr_t>(base + dd.VirtualAddress),
                    sizeof(IMAGE_IMPORT_DESCRIPTOR)))
                return;

            FARPROC real = ::GetProcAddress(::GetModuleHandleW(L"user32.dll"),
                "GetRawInputData");
            void** slot = nullptr;
            const IMAGE_IMPORT_DESCRIPTOR* id = reinterpret_cast<const IMAGE_IMPORT_DESCRIPTOR*>(
                base + dd.VirtualAddress);
            for (int n = 0; n < 512 && id->Name && !slot; ++n, ++id) {
                if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(id), sizeof *id)
                    || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(base + id->Name), 12))
                    break;
                if (!AsciiEq(reinterpret_cast<const char*>(base + id->Name), "user32.dll"))
                    continue;
                IMAGE_THUNK_DATA64* ft = reinterpret_cast<IMAGE_THUNK_DATA64*>(
                    base + id->FirstThunk);
                const IMAGE_THUNK_DATA64* ot = id->OriginalFirstThunk
                    ? reinterpret_cast<const IMAGE_THUNK_DATA64*>(base + id->OriginalFirstThunk)
                    : nullptr;
                for (int i = 0; i < 512; ++i) {
                    if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(&ft[i]),
                            sizeof(IMAGE_THUNK_DATA64)))
                        break;
                    if (!ft[i].u1.Function)
                        break;
                    bool match = false;
                    if (ot && engine::ptr::Readable(reinterpret_cast<uintptr_t>(&ot[i]),
                            sizeof(IMAGE_THUNK_DATA64))
                        && !IMAGE_SNAP_BY_ORDINAL64(ot[i].u1.Ordinal)
                        && engine::ptr::Readable(
                            reinterpret_cast<uintptr_t>(base + ot[i].u1.AddressOfData),
                            sizeof(IMAGE_IMPORT_BY_NAME))) {
                        const IMAGE_IMPORT_BY_NAME* nm = reinterpret_cast<const IMAGE_IMPORT_BY_NAME*>(
                            base + ot[i].u1.AddressOfData);
                        match = AsciiEq(nm->Name, "GetRawInputData");
                    }
                    if (!match && real)
                        match = reinterpret_cast<FARPROC>(ft[i].u1.Function) == real;
                    if (match) { slot = reinterpret_cast<void**>(&ft[i].u1.Function); break; }
                }
            }
            if (!slot || !engine::ptr::Writable(reinterpret_cast<uintptr_t>(slot), sizeof *slot)) {
                TO1_LOG("[text-input] raw input gate not installed (no writable import)\n");
                return;
            }
            DWORD old = 0;
            if (!::VirtualProtect(slot, sizeof *slot, PAGE_READWRITE, &old))
                return;
            g_realRawInput = reinterpret_cast<FnGetRawInputData>(*slot);
            ::InterlockedExchangePointer(slot, reinterpret_cast<void*>(&RawInputThunk));
            ::VirtualProtect(slot, sizeof *slot, old, &old);
            g_rawGateReady.store(true, std::memory_order_relaxed);
            TO1_LOG("[text-input] raw input gate installed (exe+%llx)\n",
                static_cast<unsigned long long>(reinterpret_cast<uint8_t*>(slot) - base));
        }

    } // namespace

    void Install()
    {
        bool expected = false;
        if (!g_installTried.compare_exchange_strong(expected, true))
            return;
        if (boot::ExtLoaded()) {
            TO1_LOG("[text-input] t2r-ext loaded: its keyboard hook stays authoritative\n");
            return;
        }
        InstallRawGate();
        // The low-level hook thread starts from Begin()/KeepAlive(), only while a
        // text field actually owns the keyboard.
    }

    void BeginFrame()
    {
        g_queueN = 0;
        const bool active = Capturing();
        const bool hooked = active && CaptureReady();
        if (active)
            g_seen.store(::GetTickCount64(), std::memory_order_relaxed);
        if (hooked) {
            HookKey hk;
            while (TakeHook(hk))
                Push(hk.vk, hk.ch);
        }
        for (int vk = 0; vk < 256; ++vk) {
            bool now;
            if (hooked)
                now = g_hookDown[vk].load(std::memory_order_relaxed) != 0
                    || (Modifier(vk) && engine::window::KeyDown(vk));
            else
                now = engine::window::KeyDown(vk);
            g_prev[vk] = g_cur[vk];
            g_cur[vk] = now;
            if (!hooked && now && !g_prev[vk])
                QueueKey(vk);
        }
    }

    bool Down(int vk)
    {
        if (vk < 0 || vk >= 256) return false;
        return g_cur[vk & 0xff];
    }

    bool Edge(int vk)
    {
        if (vk < 0 || vk >= 256) return false;
        return g_cur[vk & 0xff] && !g_prev[vk & 0xff];
    }

    bool TakeEdge(int vk)
    {
        if (!Edge(vk)) return false;
        g_prev[vk & 0xff] = g_cur[vk & 0xff];
        return true;
    }

    bool Next(Key& out)
    {
        if (g_queueN <= 0) return false;
        out = g_queue[0];
        for (int i = 1; i < g_queueN; i++) g_queue[i - 1] = g_queue[i];
        g_queueN--;
        return true;
    }

    bool Paste(char* out, size_t cap)
    {
        if (!out || cap == 0 || !engine::window::Focused()) return false;
        out[0] = 0;
        if (!::OpenClipboard(nullptr)) return false;
        HANDLE h = ::GetClipboardData(CF_UNICODETEXT);
        bool ok = false;
        if (h) {
            const wchar_t* w = static_cast<const wchar_t*>(::GlobalLock(h));
            if (w) {
                const int n = ::WideCharToMultiByte(CP_UTF8, 0, w, -1, out,
                    static_cast<int>(cap), nullptr, nullptr);
                ::GlobalUnlock(h);
                if (n > 0) {
                    out[cap - 1] = 0;
                    ok = true;
                }
            }
        }
        ::CloseClipboard();
        return ok;
    }

    bool Begin(Owner owner)
    {
        if (owner == Owner::None) return false;
        int expected = static_cast<int>(Owner::None);
        if (!g_owner.compare_exchange_strong(expected, static_cast<int>(owner)))
            return false;
        ClearHooks();
        g_seen.store(::GetTickCount64(), std::memory_order_relaxed);
        KeepAlive();
        return true;
    }

    void End(Owner owner)
    {
        int expected = static_cast<int>(owner);
        if (!g_owner.compare_exchange_strong(expected, static_cast<int>(Owner::None)))
            return;
        g_seen.store(0, std::memory_order_relaxed);   // pass keys through at once
    }

    bool Active() { return Holder() != Owner::None; }

    Owner Holder() { return static_cast<Owner>(g_owner.load()); }

    void Reset()
    {
        g_owner.store(static_cast<int>(Owner::None));
        g_seen.store(0, std::memory_order_relaxed);
        ClearHooks();
        std::memset(g_cur, 0, sizeof g_cur);
        std::memset(g_prev, 0, sizeof g_prev);
        g_queueN = 0;
    }

} // namespace engine::text_input
