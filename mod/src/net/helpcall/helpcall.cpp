// Native owner of tools/ext/helpcall.c. Pure rules (wire, cooldowns, nearest
// teammate, notice text) live in helpcall-core.hpp.

#include "helpcall.hpp"
#include "helpcall-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp"                 // TO1_LOG / AUDIO before engine/script.hpp
#include "engine/flag.hpp"
#include "engine/locale.hpp"
#include "engine/lobby.hpp"
#include "engine/local-player.hpp"
#include "engine/pad.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "engine/window.hpp"
#include "net/anim/paired.hpp"
#include "net/match/downed-state.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"
#include "net/ui/notify.hpp"

#include <windows.h>

#include <cmath>
#include <cstdint>
#include <cstring>

namespace net::helpcall {

    namespace {

        namespace core = net::helpcall::core;
        namespace downed = net::match::downed;

        struct MarkState {
            uint64_t start = 0;
            uint64_t until = 0;
            uint8_t  by = 0;
            uint8_t  help = 0;
        };

        MarkState g_mark[kMaxNetPlayers] = {};
        uint64_t  g_lastRecv[kMaxNetPlayers] = {};   // ext hc_recv's per-target spam gate
        uint64_t  g_pingReady[kMaxNetPlayers] = {};  // ext g_hc_ping_ready
        uint64_t  g_helpReady = 0;                   // ext g_hc_help_ready
        uint64_t  g_downSince = 0;                   // ext hc_tick's down_since
        uint64_t  g_lastPoll = 0;
        uint64_t  g_lastProbe = 0;
        int       g_prevOn = 1;                      // treated as down while not downed
        int       g_rush = -1;                       // ext g_hc_rush (ping producer absent)
        int       g_logN = 0;

        bool ExtOwns() { return boot::ExtLoaded(); }

        bool LogCap()
        {
            return g_logN < 30 ? (++g_logN, true) : false;
        }

        bool HelpOff()
        {
            return engine::flag::Absent("t2r-no-help-call.txt");
        }

        bool PingOff()
        {
            return engine::flag::Present("t2r-no-downed-ping.txt");   // ext hc_ping_off
        }

        int MySlot()
        {
            NetPlayer* me = NetPlayers::Local();
            return me ? me->netSlot : -1;
        }

        bool Teammate(int slot)
        {
            return slot >= 0 && slot < kMaxNetPlayers && NetPlayers::SlotIsFriendly(slot);
        }

        // A standing (alive, up) teammate with a live puppet (ext hc_standing).
        bool Standing(int slot)
        {
            if (!Teammate(slot) || slot == MySlot()) return false;
            const NetPlayer& p = NetPlayers::BySlot(slot);
            return p.active && p.spawned && !p.dead && !p.dying && p.Exists()
                && downed::PeerState(static_cast<uint8_t>(slot)) == downed::kStateUp;
        }

        // A downed teammate, not (yet) dying / executed here (ext hc_downed_mate).
        bool DownedMate(int slot)
        {
            if (!Teammate(slot) || slot == MySlot()) return false;
            const NetPlayer& p = NetPlayers::BySlot(slot);
            return p.active && p.spawned && !p.dead && !p.dying && p.Exists()
                && downed::PeerState(static_cast<uint8_t>(slot)) == downed::kStateDown;
        }

        bool PeerPos(int slot, float out[3])
        {
            const NetPlayer& p = NetPlayers::BySlot(slot);
            if (!out || !p.hasState || !p.spawned) return false;
            const PlayerNetState& s = p.State();
            if (!std::isfinite(s.posX + s.posY + s.posZ)) return false;
            out[0] = s.posX; out[1] = s.posY; out[2] = s.posZ;
            return true;
        }

        bool LocalPos(float out[3])
        {
            if (!out) return false;
            const uint64_t pos = DC::Call<"player-position">();
            if (!pos || pos == ~0ULL) return false;
            if (!engine::ptr::Readable(static_cast<uintptr_t>(pos), 12)) return false;
            const float* p = reinterpret_cast<const float*>(static_cast<uintptr_t>(pos));
            if (!std::isfinite(p[0] + p[1] + p[2])) return false;
            out[0] = p[0]; out[1] = p[1]; out[2] = p[2];
            return true;
        }

        float LocalDist(int slot)
        {
            float me[3], them[3];
            if (!LocalPos(me) || !PeerPos(slot, them)) return -1.0f;
            return core::Dist(me, them);
        }

        const char* TeammateName(int slot)
        {
            const NetPlayer& p = NetPlayers::BySlot(slot);
            return p.name[0] ? p.name : "Teammate";
        }

        void MarkSet(int downed, int by, bool help)
        {
            if (downed < 0 || downed >= kMaxNetPlayers) return;
            const uint64_t now = ::GetTickCount64();
            g_mark[downed].start = now;
            g_mark[downed].until = now + core::kMarkMs;
            g_mark[downed].by = static_cast<uint8_t>(by);
            g_mark[downed].help = help ? 1 : 0;
        }

        // Our own body may call for help: downed, not dying, no paired move, hp left.
        bool CanCall()
        {
            if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return false;
            if (!downed::IsDown() || downed::LocalDying()) return false;
            if (engine::local_player::Health() <= 0.0f) return false;
            return !net::anim::paired::Active();
        }

        // The call button: Space (window focused) or the jump command's raw pad bit.
        // The engine disables the jump command while downed, so the raw held mask is
        // what the ext reads too; engine::pad::Held() is that seam here.
        bool CallPressed()
        {
            const bool space = engine::window::Focused()
                && (::GetAsyncKeyState(VK_SPACE) & 0x8000) != 0;
            return space || engine::pad::Held("jump");
        }

        unsigned Send(uint8_t kind, uint8_t slot)
        {
            const uint8_t body[2] = { kind, slot };
            unsigned sent = 0;
            for (int t = 0; t < kMaxNetPlayers; ++t) {
                if (!Standing(t)) continue;
                net::session::SendEventRaw(static_cast<uint8_t>(NEVT_HELPCALL),
                    body, sizeof body, static_cast<uint8_t>(t));
                ++sent;
            }
            return sent;
        }

        // Are we the nearest standing teammate (ext hc_closest / core::Closest)?
        int Closest(int downed, int pinger, int& nearerThanPinger)
        {
            float me[3], dp[3];
            nearerThanPinger = 1;
            if (!LocalPos(me) || !PeerPos(downed, dp)) return -1;
            const float mine = core::Dist(me, dp);

            if (pinger >= 0 && pinger < kMaxNetPlayers && pinger != downed) {
                float pp[3];
                if (PeerPos(pinger, pp) && core::Dist(pp, dp) < mine)
                    nearerThanPinger = 0;
            }

            float others[kMaxNetPlayers];
            int n = 0;
            for (int t = 0; t < kMaxNetPlayers; ++t) {
                if (t == MySlot() || t == downed || t == pinger || !Standing(t)) continue;
                float tp[3];
                others[n++] = PeerPos(t, tp) ? core::Dist(tp, dp) : -1.0f;
            }
            return core::Closest(mine, -1.0f, 0, n, others, &nearerThanPinger);
        }

        void NotifyMate(int downed, int by, bool help)
        {
            int nearer = 1;
            const int closest = Closest(downed, by, nearer);
            // A ping only asks the teammates nearer than the pinger to go.
            if (!help && !nearer && closest != 1) return;

            const float d = LocalDist(downed);
            const int distM = d >= 0.0f ? static_cast<int>(d + 0.5f) : -1;
            char text[96];
            core::NoticeText(text, sizeof text, TeammateName(downed), distM, closest, help);
            if (!text[0]) return;
            net::notify::Push(net::notify::NTF_REVIVE, text, 4.0f);
            if (LogCap()) {
                TO1_LOG("helpcall: notice for slot %d (%s by slot %d, closest %d, nearer "
                        "than the pinger %d): %s\n",
                    downed, help ? "help call" : "ping", by, closest, nearer, text);
            }
        }

    } // namespace

    bool Mark(uint8_t slot, bool& help)
    {
        help = false;
        if (ExtOwns() || slot >= kMaxNetPlayers) return false;
        const MarkState& m = g_mark[slot];
        if (!m.until || ::GetTickCount64() >= m.until) return false;
        help = m.help != 0;
        return true;
    }

    int RushSlot()
    {
        return ExtOwns() ? -1 : g_rush;
    }

    bool GlowOf(uint8_t slot, float& pulse, bool& help)
    {
        pulse = 0.0f; help = false;
        if (ExtOwns() || slot >= kMaxNetPlayers) return false;
        const bool inMatch = engine::lobby::Substate() == engine::lobby::kSubstateInMatch;
        if (!inMatch) return false;
        const uint64_t now = ::GetTickCount64();
        const MarkState& m = g_mark[slot];
        if (!m.until || now >= m.until || !DownedMate(slot)) return false;
        const float age = static_cast<float>(now - m.start) / 1000.0f;
        const float left = static_cast<float>(m.until - now);
        float fade = 1.0f;
        if (age < 0.15f) fade = age / 0.15f;
        if (left < 500.0f) fade = left / 500.0f;
        const float per = m.help ? 1.1f : 1.4f;
        float ph = age / per;
        ph -= static_cast<float>(static_cast<int>(ph));
        pulse = fade * (0.35f + 0.65f * core::Beat(ph));
        help = m.help != 0;
        return true;
    }

    void Tick()
    {
        if (ExtOwns()) return;
        const uint64_t now = ::GetTickCount64();

        // The jump input bit is learned while the command is still enabled.
        if (!HelpOff() && !downed::IsDown() && now - g_lastProbe >= 2000) {
            g_lastProbe = now;
            engine::pad::ProbeRead("jump");
        }

        if (now - g_lastPoll < 33) return;   // ~30 Hz is plenty for a button edge
        g_lastPoll = now;

        // Markers end with the down (revived / dead / left) or the match.
        const bool inMatch = engine::lobby::Substate() == engine::lobby::kSubstateInMatch;
        for (int s = 0; s < kMaxNetPlayers; ++s) {
            if (!g_mark[s].until) continue;
            if (now >= g_mark[s].until || !inMatch || !DownedMate(s))
                g_mark[s].until = 0;
        }

        if (!inMatch) {
            g_downSince = 0;
            g_prevOn = 1;
            return;
        }

        if (HelpOff() || !CanCall()) {
            g_downSince = 0;
            g_prevOn = 1;   // a key held from before the down is not a press
            return;
        }

        if (!g_downSince) g_downSince = now;

        const bool on = CallPressed();
        const bool edge = on && !g_prevOn;
        g_prevOn = on ? 1 : 0;
        if (!edge || now - g_downSince < core::kFirstMs || now < g_helpReady)
            return;

        g_helpReady = now + core::kHelpCdMs;
        const int me = MySlot();
        if (me < 0) return;
        const unsigned sent = Send(core::kHelp, static_cast<uint8_t>(me));
        if (LogCap()) {
            TO1_LOG("helpcall: we called for help while downed - message to %u "
                    "teammate(s), next call in %d s\n",
                sent, static_cast<int>(core::kHelpCdMs / 1000));
        }
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns()) return;
        if (senderSlot >= kMaxNetPlayers) return;
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return;

        const int me = MySlot();
        if (static_cast<int>(senderSlot) == me || !Teammate(senderSlot)) {
            if (LogCap())
                TO1_LOG("helpcall: message from slot %u refused (not a teammate)\n", senderSlot);
            return;
        }

        core::Wire wire;
        if (!core::ParseWire(data, size, wire)) return;
        int tgt = wire.slot;
        if (wire.kind == core::kHelp) tgt = senderSlot;   // a call is from the downed one itself
        if (tgt < 0 || tgt >= kMaxNetPlayers || tgt == me || !Teammate(tgt)) return;

        const uint64_t now = ::GetTickCount64();
        if (now - g_lastRecv[tgt] < core::kSpamGateMs) return;   // spam / a repeat by two teammates
        if (!DownedMate(tgt)) {
            if (LogCap())
                TO1_LOG("helpcall: slot %d is not downed here - %s from slot %u ignored\n",
                    tgt, wire.kind == core::kHelp ? "call" : "ping", senderSlot);
            return;
        }

        g_lastRecv[tgt] = now;
        MarkSet(tgt, senderSlot, wire.kind == core::kHelp);
        if (!downed::IsDown() && engine::local_player::Health() > 0.0f)
            NotifyMate(tgt, senderSlot, wire.kind == core::kHelp);
    }

    void Reset()
    {
        std::memset(g_mark, 0, sizeof g_mark);
        std::memset(g_lastRecv, 0, sizeof g_lastRecv);
        std::memset(g_pingReady, 0, sizeof g_pingReady);
        g_helpReady = 0;
        g_downSince = 0;
        g_lastPoll = 0;
        g_lastProbe = 0;
        g_prevOn = 1;
        g_rush = -1;
        g_logN = 0;
    }

    void TagLine(char* out, size_t n, float dist, bool help)
    {
        if (!out || !n) return;
        if (help) std::snprintf(out, n, "+ %s  %.0f m", engine::locale::Translate("CALLING FOR HELP"), dist);
        else std::snprintf(out, n, "+ %.0f m", dist);
    }

    bool NoTags() { return engine::flag::Present("t2r-no-tags.txt"); }

    bool SendPing(uint8_t slot)
    {
        if (ExtOwns() || slot >= kMaxNetPlayers) return false;
        const bool inMatch = engine::lobby::Substate() == engine::lobby::kSubstateInMatch;
        if (!inMatch || PingOff() || downed::IsDown()) return false;
        if (!DownedMate(slot)) return false;
        const uint64_t now = ::GetTickCount64();
        if (now < g_pingReady[slot]) return false;
        g_pingReady[slot] = now + core::kPingCdMs;
        // ext hc_send to every standing teammate + hc_mark_set + g_hc_rush
        (void)Send(core::kPing, slot);
        MarkSet(slot, MySlot(), false);
        if (g_rush != static_cast<int>(slot)) { /* log */ }
        g_rush = slot;
        return true;
    }

    bool RushTowards(float vx, float vz)
    {
        if (ExtOwns() || g_rush < 0) return false;
        const bool inMatch = engine::lobby::Substate() == engine::lobby::kSubstateInMatch;
        if (!inMatch || !DownedMate(static_cast<uint32_t>(g_rush))) { g_rush = -1; return false; }
        float me[3], dp[3];
        if (!LocalPos(me) || !PeerPos(static_cast<uint32_t>(g_rush), dp)) return false;
        const float dx = dp[0] - me[0], dz = dp[2] - me[2];
        const float d2 = dx * dx + dz * dz, v2 = vx * vx + vz * vz;
        if (d2 < 2.0f * 2.0f || v2 < 0.25f) return false;
        const float dot = vx * dx + vz * dz;
        return dot > 0.0f && dot * dot >= 0.64f * d2 * v2;
    }

} // namespace net::helpcall
