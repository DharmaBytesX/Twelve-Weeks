#include "flashlight.hpp"

#include "flashlight-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp" // script.hpp template diagnostics
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/memory.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "engine/window.hpp"
#include "net/game/player-status.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <vector>

namespace net::match::flashlight {

    namespace {

        namespace core = net::match::flashlight::core;

        constexpr int kLogCap = 40;
        constexpr const char* kFogKey =
            "new-volumetrics:run-time-lights:player-flashlight-mult";
        constexpr const char* kFogGlobalKey =
            "new-volumetrics:fog-run-time-light-contribution";

        struct Own {
            bool     on = false;
            bool     wasIn = false;
            bool     wasToggle = false;
            bool     haveObject = false;
            uint64_t onMs = 0;
            uint64_t hbMs = 0;
            uint64_t spawnSinceMs = 0;
            uint64_t spawnNextMs = 0;
            uint64_t spawnTryMs = 0;
            int      spawnTries = 0;
            uint64_t assertMs = 0;
            int      asserts = 0;
            bool     usingLogged = false;
            core::Verdict verdict;
            int64_t  markRc = -1;
            uint64_t markKickFrame = 0;
            uint64_t markTarget = 0;
            uint64_t fogNextMs = 0;
        };

        Own          g;
        core::Remote g_rem[kMaxNetPlayers];
        uint8_t*     g_winmm = nullptr;
        bool         g_installTried = false;
        bool         g_installed = false;
        bool         g_patchApplied = false;
        bool         g_patchBad = false;
        bool         g_inertLogged = false;
        int          g_logN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }

        bool LogCap() noexcept { return g_logN < kLogCap ? (++g_logN, true) : false; }

        uint64_t NowMs() noexcept
        {
            const double ms = engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 0ull;
        }

        bool Sidecar(const char* file) noexcept { return engine::flag::Present(file); }

        bool OptIn() noexcept { return Sidecar(core::kOn); }

        bool OwnObject() noexcept
        {
            const uint64_t h = DC::Call<"player-get-flashlight">();
            return h && h != static_cast<uint64_t>(-1);
        }

        // Check writability without leaving a code page unprotected: a normal
        // executable page is RX until PatchBytes takes its own protection copy.
        bool SiteWritable(uintptr_t p) noexcept
        {
            if (engine::ptr::Writable(p, 2))
                return true;
            const auto old = Utility::memory::Patch::protect(p, 2, PAGE_EXECUTE_READWRITE);
            if (!old)
                return false;
            const bool ok = engine::ptr::Writable(p, 2);
            Utility::memory::Patch::protect(p, 2, *old);
            return ok;
        }

        bool Gate(bool suppress) noexcept
        {
            if (!g_installed || !g_winmm || g_patchBad)
                return false;
            if (g_patchApplied == suppress)
                return true;
            const uintptr_t p = reinterpret_cast<uintptr_t>(g_winmm);
            if (!engine::ptr::Readable(p, 2))
                return false;
            uint8_t cur[2] = {};
            std::memcpy(cur, g_winmm, 2);
            const uint8_t* from = suppress ? core::kWinmmOrig : core::kWinmmPatch;
            const uint8_t* want = suppress ? core::kWinmmPatch : core::kWinmmOrig;
            if (std::memcmp(cur, from, 2) != 0) {
                if (std::memcmp(cur, want, 2) == 0) {
                    g_patchApplied = suppress;
                    return true;
                }
                g_patchBad = true;
                if (LogCap()) {
                    TO1_LOG("[FLASH] winmm turn-off bytes changed - flashlight stays off\n");
                }
                return false;
            }
            const std::vector<int16_t> bytes = {
                static_cast<int16_t>(want[0]), static_cast<int16_t>(want[1])
            };
            if (!Utility::memory::Patch::PatchBytes(p, bytes)) {
                g_patchBad = true;
                if (LogCap())
                    TO1_LOG("[FLASH] winmm turn-off patch failed - flashlight stays off\n");
                return false;
            }
            g_patchApplied = suppress;
            if (LogCap()) {
                TO1_LOG("[FLASH] winmm per-frame turn-off %s\n",
                        suppress ? "SUPPRESSED" : "restored");
            }
            return true;
        }

        void Broadcast(bool on) noexcept
        {
            uint8_t body[5] = {};
            uint8_t len = 1;
            core::EncodeLegacy(on, body);
            if (on) {
                uint64_t cam = DC::Call<"camera-through-reticle-locator">();
                if (cam && cam != static_cast<uint64_t>(-1)) {
                    const uintptr_t rp = DC::Call<"get-locator-rotation">(cam);
                    if (engine::ptr::Readable(rp, 16)) {
                        float q[4] = {};
                        std::memcpy(q, reinterpret_cast<const void*>(rp), 16);
                        float f[3] = {
                            2.0f * (q[0] * q[2] + q[3] * q[1]),
                            2.0f * (q[1] * q[2] - q[3] * q[0]),
                            1.0f - 2.0f * (q[0] * q[0] + q[1] * q[1])
                        };
                        const float n = std::sqrt(f[0] * f[0] + f[1] * f[1] + f[2] * f[2]);
                        if (n > 0.9f && n < 1.1f) {
                            f[0] /= n;
                            f[1] /= n;
                            f[2] /= n;
                            const float pitch = std::asin(std::clamp(f[1], -1.0f, 1.0f));
                            core::Wire w;
                            w.on = on;
                            w.yaw = static_cast<int16_t>(std::lround(std::atan2(f[0], f[2]) * 10000.0f));
                            w.pitch = static_cast<int16_t>(std::lround(std::clamp(pitch * 10000.0f, -15999.0f, 15999.0f)));
                            w.haveAim = true;
                            core::Encode(w, body);
                            len = 5;
                        }
                    }
                }
            }
            ::net::session::SendEventRaw(core::kMsgFlash, body, len, kBroadcastSlot);
        }

        bool EnsureOwnObject(uint64_t now) noexcept
        {
            if (OwnObject()) {
                if (!g.haveObject) {
                    g.haveObject = true;
                    if (LogCap())
                        TO1_LOG("[FLASH] player flashlight object present - strap model comes with it\n");
                }
                return true;
            }
            g.haveObject = false;
            if (g.spawnTries >= 8 || now < g.spawnTryMs + 2000)
                return false;
            ++g.spawnTries;
            g.spawnTryMs = now;
            DC::Call<"send-event">(SID("spawn-flashlight"), SID("player"));
            return OwnObject();
        }

        bool SetOwn(bool on, const char* why, uint64_t now) noexcept
        {
            if (on == g.on)
                return true;
            if (on) {
                if (!g_installed || !Gate(true)) {
                    if (LogCap())
                        TO1_LOG("[FLASH] ON %s refused - winmm gate unavailable\n", why);
                    return false;
                }
                if (!EnsureOwnObject(now)) {
                    Gate(false);
                    if (LogCap())
                        TO1_LOG("[FLASH] ON %s refused - player-get-flashlight has no object after spawn\n", why);
                    return false;
                }
                DC::Call<"send-event">(SID("turn-on-flashlight"), SID("player"));
                if (!OwnObject()) {
                    DC::Call<"send-event">(SID("turn-off-flashlight"), SID("player"));
                    Gate(false);
                    if (LogCap())
                        TO1_LOG("[FLASH] ON %s rolled back - engine has no flashlight object\n", why);
                    return false;
                }
                g.on = true;
                g.onMs = now;
                g.hbMs = now;
                g.assertMs = now + 400;
                g.asserts = 0;
                g.usingLogged = false;
            } else {
                DC::Call<"send-event">(SID("turn-off-flashlight"), SID("player"));
                Gate(false);
                g.on = false;
                g.asserts = 0;
                g.verdict = core::Verdict{};
            }
            Broadcast(on);
            if (!on)
                Broadcast(false); // a lost off would leave a remote light on for 6 s
            if (LogCap()) {
                TO1_LOG("[FLASH] %s (%s) - winmm turn-off %s\n",
                        on ? "ON" : "OFF", why, g_patchApplied ? "suppressed" : "running");
            }
            return true;
        }

        bool ValidEnemy(uint64_t hit) noexcept
        {
            if (!hit)
                return false;
            for (const StringId64 enemy : FEDRA::GET_ALL_ENEMIES()) {
                if (enemy == hit)
                    return true;
            }
            return false;
        }

        // Approximation of winmm's mark verdict: kick the same script spherecast
        // the native mark perk uses, and accept only an enemy the engine lists.
        void TickMark() noexcept
        {
            const uint64_t frame = DC::Call<"get-current-frame-count">();
            if (g.markRc < 0) {
                const uint64_t start = DC::Call<"camera-through-reticle-locator">();
                if (!start || start == static_cast<uint64_t>(-1))
                    return;
                const uint64_t fwd = DC::Call<"alloc-vector">(0, 0, 60.0f, 1.0f, 0);
                const uint64_t end = DC::Call<"offset-locator">(start, fwd);
                const uint64_t rc = DC::Call<"kick-spherecast">(start, end, 0.25f, SID("player"), 0x107);
                if (!rc || rc == static_cast<uint64_t>(-1))
                    return;
                g.markRc = static_cast<int64_t>(rc);
                g.markKickFrame = frame;
                return;
            }
            if (frame == g.markKickFrame + 1) {
                const uint64_t hit = DC::Call<"wait-raycast-get-object">(
                    static_cast<uint64_t>(g.markRc));
                // The engine's mark only lands while scoped, exactly like the
                // native mark perk's gate (hawk_eyed.cpp).
                const bool aiming = (DC::Call<"player-is-aiming?">() & 1) != 0;
                g.markTarget = aiming && ValidEnemy(hit) ? hit : 0;
                g.markRc = -1;
            } else if (frame > g.markKickFrame + 1) {
                g.markRc = -1;
                g.markTarget = 0;
            }
        }

        bool ToggleEdge(uint64_t now) noexcept
        {
            const bool command = DC::JOYPAD_COMMAND_ACTIVE(SID("flashlight-toggle"));
            const bool keyT = Sidecar(core::kKeyT) && (::GetAsyncKeyState('T') & 0x8000) != 0;
            const bool held = engine::window::Focused() && (command || keyT);
            const bool edge = held && !g.wasToggle;
            g.wasToggle = held;

            if (edge && !g.verdict.hold_ms) {
                core::Press(g.verdict, now, 0, 0, 0, g.markTarget, false);
            }
            if (!g.verdict.hold_ms || g.verdict.fired)
                return false;
            // A live reticle enemy means the mark landed: no flashlight toggle.
            const bool pinged = g.markTarget != 0;
            const core::VerdictResult r = core::Decide(g.verdict, now, pinged, 0, 0, 0);
            if (r == core::VerdictResult::kToggle && LogCap()) {
                TO1_LOG("[FLASH] mark press marked nothing - toggle\n");
                return true;
            }
            if (r == core::VerdictResult::kNoToggle && LogCap()) {
                TO1_LOG("[FLASH] mark press marked an enemy - no toggle\n");
            }
            return false;
        }

        void AssertOwn(uint64_t now) noexcept
        {
            if (g.asserts >= 2 || now < g.assertMs)
                return;
            g.assertMs = now + 1000;
            if (!OwnObject()) {
                DC::Call<"send-event">(SID("spawn-flashlight"), SID("player"));
                ++g.asserts;
                DC::Call<"send-event">(SID("turn-on-flashlight"), SID("player"));
                if (LogCap())
                    TO1_LOG("[FLASH] engine reports no light after the event - turn-on re-sent (#%d)\n", g.asserts);
                return;
            }
            const uint64_t usingRaw = DC::Call<"player-using-flashlight?">();
            if (!g.usingLogged) {
                g.usingLogged = true;
                TO1_LOG("[FLASH] engine reports using = %d (own light)\n",
                        usingRaw != static_cast<uint64_t>(-1) ? static_cast<int>(usingRaw & 1) : -1);
            }
            g.asserts = 2;
        }

        void FogTick(uint64_t now) noexcept
        {
            if (Sidecar(core::kNoFogFix) || now < g.fogNextMs)
                return;
            g.fogNextMs = now + 2000;

            core::FogConfig cfg;
            FILE* f = engine::exe_side::Open(core::kFogMult, "r");
            if (f) {
                char text[64] = {};
                if (std::fgets(text, static_cast<int>(sizeof text), f))
                    core::ParseFogMult(text, cfg);
                std::fclose(f);
            }
            const uint64_t key = SID(kFogKey);
            const uint64_t global = SID(kFogGlobalKey);
            const uint64_t rd = DC::Call<"get-render-setting-value-float">(key);
            const float cur = floatFromUint64(rd);
            const bool have = rd != static_cast<uint64_t>(-1) && std::isfinite(cur);
            const float gv = core::FogGlobal(have);
            const StringId64 groups[] = {
                SID("*pat-rs-pat*"), SID("*pat-rs-pat-cloudy*"),
                SID("*pat-rs-pat-snow-accum*"), SID("*pat-rs-pat-more-sunfog*"),
                SID("*pat-rs-pat-supermarket-flashlight*"),
                SID("*pat-rs-pat-supermarket-main-bld*"),
                SID("*pat-rs-pat-forest-blizzard*")
            };
            uint64_t first = 0;
            for (const StringId64 group : groups) {
                const uint64_t r = DC::Call<"change-render-setting-value-float">(group, key, cfg.mult);
                if (!first)
                    first = r;
                if (!have)
                    DC::Call<"change-render-setting-value-float">(group, global, gv);
            }
            if (LogCap()) {
                TO1_LOG("[FLASH] fogfix player-flashlight-mult %s -> %g, read-back %g (change %llx), global %g%s\n",
                        have ? "readable" : "UNREADABLE", static_cast<double>(cfg.mult),
                        static_cast<double>(floatFromUint64(DC::Call<"get-render-setting-value-float">(key))),
                        static_cast<unsigned long long>(first), static_cast<double>(gv),
                        have ? "" : " (fallback written)");
            }
        }

        void ReportInertPaths()
        {
            if (g_inertLogged)
                return;
            g_inertLogged = true;
            const bool asked = Sidecar(core::kPuppets) || Sidecar(core::kNoDefPatch)
                            || Sidecar(core::kSrcNear) || Sidecar(core::kPoolNoSrc)
                            || Sidecar(core::kOwnAim) || Sidecar(core::kNoLShadow);
            if (LogCap()) {
                TO1_LOG("[FLASH] puppet / pool / define / local-shadow paths remain inert%s\n",
                        asked ? " (sidecar read; no safe slot-to-puppet seam)" : "");
            }
        }

        void ClearRuntime()
        {
            if (g_patchApplied)
                Gate(false);
            g = Own{};
            for (auto& r : g_rem)
                r = core::Remote{};
        }

    } // namespace

    void Install()
    {
        if (ExtOwns() || g_installTried)
            return;
        g_installTried = true;
        if (!OptIn()) {
            if (LogCap())
                TO1_LOG("[FLASH] OFF by default (t2r-flashlight-on.txt)\n");
            return;
        }
        HMODULE winmm = ::GetModuleHandleW(L"winmm.dll");
        if (!winmm) {
            g_patchBad = true;
            if (LogCap())
                TO1_LOG("[FLASH] winmm.dll not loaded - flashlight stays off\n");
            return;
        }
        const uintptr_t p = reinterpret_cast<uintptr_t>(winmm) + core::kWinmmRva;
        if (!engine::ptr::Readable(p, 2) || !SiteWritable(p)) {
            g_patchBad = true;
            if (LogCap())
                TO1_LOG("[FLASH] winmm turn-off site unreadable / unwritable - flashlight stays off\n");
            return;
        }
        uint8_t cur[2] = {};
        std::memcpy(cur, reinterpret_cast<const void*>(p), 2);
        if (std::memcmp(cur, core::kWinmmOrig, 2) && std::memcmp(cur, core::kWinmmPatch, 2)) {
            g_patchBad = true;
            if (LogCap())
                TO1_LOG("[FLASH] winmm 0x%llx bytes differ - flashlight stays off\n",
                        static_cast<unsigned long long>(p));
            return;
        }
        g_winmm = reinterpret_cast<uint8_t*>(p);
        g_installed = true;
        g_patchApplied = std::memcmp(cur, core::kWinmmPatch, 2) == 0;
        ReportInertPaths();
        if (LogCap())
            TO1_LOG("[FLASH] winmm turn-off site validated at %llx\n", static_cast<unsigned long long>(p));
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns() || !data || !OptIn())
            return;
        if (!net::player_status::MatchLive())
            return;
        const int me = ::net::session::MySlot();
        if (me >= 0 && static_cast<int>(senderSlot) == me)
            return;
        if (senderSlot >= kMaxNetPlayers)
            return;

        core::Wire w;
        if (!core::Decode(data, size, w))
            return;
        float dir[3] = {};
        const bool haveDir = core::Direction(w, dir);
        const uint64_t now = NowMs();
        const bool was = g_rem[senderSlot].on;
        core::Note(g_rem[senderSlot], now, w.on, haveDir ? dir : nullptr);
        if (was != w.on && LogCap()) {
            TO1_LOG("[FLASH] slot %u light %s\n", static_cast<unsigned>(senderSlot), w.on ? "on" : "off");
        }
    }

    void Tick()
    {
        if (ExtOwns())
            return;
        const uint64_t now = NowMs();
        if (!net::player_status::MatchLive()) {
            if (g.wasIn)
                ClearRuntime();
            return;
        }
        g.wasIn = true;
        if (!OptIn()) {
            if (g.on)
                SetOwn(false, "opt-in sidecar absent", now);
            else
                Gate(false);
            return;
        }
        ReportInertPaths();
        FogTick(now);
        TickMark();

        const bool alive = net::player_status::LocalAlive() && !net::player_status::LocalDowned();
        if (g.on && !alive)
            SetOwn(false, "down / dead", now);
        if (alive && ToggleEdge(now))
            SetOwn(!g.on, "toggle", now);

        if (g.on) {
            if (now - g.hbMs >= core::kAimMs) {
                g.hbMs = now;
                Broadcast(true);
            }
            AssertOwn(now);
        }

        for (auto& r : g_rem) {
            if (!r.have)
                continue;
            if (!core::AimFresh(r, now)) {
                r.have = false;
                continue;
            }
            core::Smooth(r);
        }

        if (!alive) {
            g.spawnSinceMs = 0;
            return;
        }
        if (!g.spawnSinceMs)
            g.spawnSinceMs = now;
        if (now >= g.spawnSinceMs + 2500 && now >= g.spawnNextMs) {
            g.spawnNextMs = now + 2000;
            (void)EnsureOwnObject(now);
        }
    }

    void Reset()
    {
        if (ExtOwns())
            return;
        // Restore the winmm site and drop every runtime latch. The Install()
        // result is pinned for the process: Install() runs once at boot, so a
        // network reset must not make this module permanently unable to re-arm.
        ClearRuntime();
        g_inertLogged = false;
        g_logN = 0;
        engine::flag::Reset();
    }

} // namespace net::match::flashlight
