// Native twin of tools/ext/t2r-ext.c's two settext hooks. Only installed when
// t2r-ext is absent; exact prologue + executable-memory checks make a different
// game build fail closed instead of detouring a moved address.

#include "settext-hook.hpp"
#include "settext-core.hpp"

#include <windows.h>

#include "log.hpp"
#include "boot.hpp"
#include "engine/flag.hpp"
#include "engine/locale.hpp"
#include "engine/ptr.hpp"
#include "engine/widget.hpp"
#include "net/online/requeue.hpp"

#include <safetyhook.hpp>

#include <cstddef>
#include <cstdio>
#include <cstring>

namespace net::ui::settext_hook {

    namespace {

        namespace core = net::ui::settext::core;

        // Exe RVAs from tools/ext/t2r-ext.c: FUN_180064450 (menu stack setter)
        // and FUN_18000DE90 (hud-root setter). The ext patches 12 / 13 bytes of
        // canonical MSVC prologue; the same bytes are checked here.
        constexpr uintptr_t kMenuRva = 0x64450;
        constexpr uintptr_t kHudRva  = 0xDE90;
        static const uint8_t kMenuPrologue[12] = {
            0x56, 0x57, 0x48, 0x81, 0xec, 0x28, 0x04, 0x00, 0x00, 0x48, 0x89, 0xce
        };
        static const uint8_t kHudPrologue[13] = {
            0x56, 0x57, 0x53, 0x48, 0x81, 0xec, 0x30, 0x02, 0x00, 0x00, 0x48, 0x89, 0xd7
        };

        SafetyHookInline s_menuHook{};
        SafetyHookInline s_hudHook{};

        uint64_t g_lobbyCountWidget = 0;
        char     g_lobbyCountText[core::kTextCap]{};

        thread_local char g_free[64];
        thread_local char g_waiting[core::kTextCap];
        thread_local bool g_inMenu = false;
        thread_local bool g_inHud = false;

        bool Executable(uintptr_t p, size_t bytes)
        {
            MEMORY_BASIC_INFORMATION mbi{};
            if (!::VirtualQuery(reinterpret_cast<const void*>(p), &mbi, sizeof mbi))
                return false;
            if (mbi.State != MEM_COMMIT)
                return false;
            constexpr DWORD kExec = PAGE_EXECUTE | PAGE_EXECUTE_READ
                | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
            return (mbi.Protect & kExec) != 0
                && reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize >= p + bytes;
        }

        bool PrologueMatches(uintptr_t fn, const uint8_t* pat, size_t n)
        {
            return engine::ptr::Readable(fn, n) && Executable(fn, n)
                && !std::memcmp(reinterpret_cast<const void*>(fn), pat, n);
        }

        template <typename Fn>
        bool TryHook(const char* what, uintptr_t address, const uint8_t* pat,
            size_t n, Fn handler, SafetyHookInline& hook)
        {
            if (!PrologueMatches(address, pat, n)) {
                TO1_LOG("[settext] %s: prologue differs / not executable, not hooked\n", what);
                return false;
            }
            try {
                hook = safetyhook::create_inline(reinterpret_cast<void*>(address),
                    reinterpret_cast<void*>(handler));
            }
            catch (...) {
                hook = SafetyHookInline{};
                TO1_LOG("[settext] %s: safetyhook threw, not hooked\n", what);
                return false;
            }
            if (!hook) {
                TO1_LOG("[settext] %s: safetyhook returned no hook\n", what);
                return false;
            }
            TO1_LOG("[settext] %s: native hook installed\n", what);
            return true;
        }

        // Exact ordering of the ext's settext_hook: row rewrite first (the
        // shared observers), then foreign-writer swaps, then localisation.
        const char* Rewrite(const char* text, bool menu)
        {
            if (!text || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(text), 1))
                return text;

            if (core::FreeLp(text, g_free, sizeof g_free))
                text = g_free;

            bool waiting = false;
            if (menu && net::requeue::TicketHeld() && core::WaitingLabel(text)) {
                text = "WAITING FOR PLAYERS...";
                waiting = true;
            }
            text = engine::locale::Translate(text);
            if (waiting) {
                int left = 0, back = 0, post = 0;
                net::requeue::LobbyCounts(left, back, post);
                core::AppendLobbyCounts(g_waiting, sizeof g_waiting, text, left, back, post);
                text = g_waiting;
            }
            return text;
        }

        void __fastcall MenuText(uint64_t widget, const char* text)
        {
            if (g_inMenu) {                       // ext's g_settext_in guard
                s_menuHook.fastcall<void>(widget, text);
                return;
            }
            g_inMenu = true;
            const char* out = text;
            if (widget && out) {
                engine::widget::NotifyRawText(widget, &out);
                if (g_lobbyCountWidget && widget == g_lobbyCountWidget && g_lobbyCountText[0])
                    out = g_lobbyCountText;
                else
                    out = Rewrite(out, true);
            }
            s_menuHook.fastcall<void>(widget, out);
            g_inMenu = false;
        }

        void __fastcall HudText(uint64_t widget, const char* text)
        {
            if (g_inHud) {
                s_hudHook.fastcall<void>(widget, text);
                return;
            }
            g_inHud = true;
            const char* out = text;
            if (widget && out) {
                engine::widget::NotifyRawText(widget, &out);
                out = Rewrite(out, false);
            }
            s_hudHook.fastcall<void>(widget, out);
            g_inHud = false;
        }

    } // namespace

    void Install()
    {
        static bool tried = false;
        if (tried)
            return;
        tried = true;
        if (boot::ExtLoaded()) {
            TO1_LOG("[settext] t2r-ext loaded: its pinned settext hooks stay authoritative\n");
            return;
        }
        const uintptr_t base = reinterpret_cast<uintptr_t>(::GetModuleHandleW(nullptr));
        if (!base)
            return;
        TryHook("menu setter", base + kMenuRva, kMenuPrologue, sizeof kMenuPrologue,
            &MenuText, s_menuHook);
        // Same sidecar the ext reads for its HUD twin. Native does not copy the
        // hidden-twin banner routing, but a player who opted out of the HUD
        // setter hook should not get a native one instead.
        if (!engine::flag::Absent("t2r-no-hud-settext-twin.txt")) {
            TO1_LOG("[settext] hud setter off (t2r-no-hud-settext-twin.txt)\n");
            return;
        }
        TryHook("hud setter", base + kHudRva, kHudPrologue, sizeof kHudPrologue,
            &HudText, s_hudHook);
    }

    void SetLobbyCount(uint64_t widget, const char* text)
    {
        g_lobbyCountWidget = widget;
        if (widget && text && text[0])
            std::snprintf(g_lobbyCountText, sizeof g_lobbyCountText, "%s", text);
        else
            g_lobbyCountText[0] = 0;
    }

    void ClearLobbyCount()
    {
        g_lobbyCountWidget = 0;
        g_lobbyCountText[0] = 0;
    }

    void Reset()
    {
        ClearLobbyCount();
    }

} // namespace net::ui::settext_hook
