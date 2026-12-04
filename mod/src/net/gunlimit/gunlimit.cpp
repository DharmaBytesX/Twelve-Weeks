#include "gunlimit.hpp"
#include "gunlimit-core.hpp"

#include "loader/boot.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "log.hpp"                  // TO1_LOG / AUDIO::PLAY_SOUND before engine/script.hpp
#include "engine/script.hpp"
#include "net/base/net-account.hpp"
#include "net/match/match-liveness.hpp"
#include "net/online/daemon-rpc.hpp"
#include "net/protocol/net-protocol.hpp"
#include "net/ui/denynote.hpp"
#include "net/ui/gearup13.hpp"
#include "net/ui/postmatch-screens.hpp"
#include "sid/sid.hpp"

#include <winsock2.h>
#include <windows.h>

#include <atomic>
#include <cstdio>
#include <cstring>

namespace net::gunlimit {
namespace {

namespace core = net::gunlimit::core;
namespace gui = net::ui::gearup13;
namespace postmatch = net::ui::postmatch;

// ---------------------------------------------------------------------------
// State (mirrors tools/ext/gunlimit.c's g_gl / statics).
// ---------------------------------------------------------------------------

struct Runtime {
    core::State limits;         // the last applied 0xDF reply (on / held / deny / full / pend)
    uint32_t    asked    = 0;   // the mask of the request in flight
    uint64_t    at       = 0;   // GetTickCount64() of the last applied reply
    uint64_t    sent     = 0;   // GetTickCount64() of the last request
    int         fails    = 0;   // failed requests in a row (reset by an answer)
} g_gl;

uint32_t g_reqmask = 0;         // the mask the reply answers (the request in flight)
std::atomic<int> g_busy{ 0 };
std::atomic<int> g_have{ 0 };
uint8_t g_req[66]{};
char    g_rep[256]{};
char    g_tok[65]{};

// A refusal said on the menu waits up to 20 s for a page with the denynote panel
// (gl_say / gl_say_held_tick); dropped when the match HUD takes over.
struct HeldNotice {
    char     text[160] = {};
    float    secs = 0.0f;
    uint64_t until = 0;
} g_held;

uint64_t g_buzz_at = 0;         // the 300 ms refusal-buzz throttle

// ---------------------------------------------------------------------------
// Daemon request: [u16 len][op 0xDE][64B token][u16 mask].
// ---------------------------------------------------------------------------

constexpr size_t  kTokenLen = 64;
constexpr size_t  kReqLen   = 66;   // token + u16 mask
constexpr size_t  kRepCap   = 256;
constexpr uint8_t kOpReq    = static_cast<uint8_t>(NetDaemonOp::kGunlimitReq);   // 0xDE
constexpr uint8_t kOpRep    = static_cast<uint8_t>(NetDaemonOp::kGunlimitRep);   // 0xDF

enum AskResult : int {
    kAskNone = 0,
    kAskOk,
    kAskNoReply,
    kAskNoDaemon,
};

DWORD WINAPI Worker(LPVOID)
{
    uint8_t req[kReqLen];
    std::memcpy(req, g_req, sizeof req);   // the next Ask may overwrite the shared buffer

    int res = kAskNoDaemon;
    sockaddr_in a{};
    if (net::daemon::Addr(&a)) {
        uint8_t frame[3 + kReqLen];
        const int n = static_cast<int>(kReqLen) + 1;   // op + payload
        frame[0] = static_cast<uint8_t>(n);
        frame[1] = 0;
        frame[2] = kOpReq;
        std::memcpy(frame + 3, req, kReqLen);

        char rep[kRepCap + 4];
        int sent = 0;
        const int got = net::daemon::Rpc(a, frame, n + 2, rep,
            static_cast<int>(sizeof rep) - 1, 2000, 2000, 2000, &sent);
        if (sent)
            res = kAskNoReply;

        const int ln = got >= 3
            ? (static_cast<uint8_t>(rep[0]) | (static_cast<uint8_t>(rep[1]) << 8)) : 0;
        if (ln >= 1 && got >= ln + 2 && static_cast<uint8_t>(rep[2]) == kOpRep
            && static_cast<size_t>(ln - 1) < kRepCap) {
            std::memcpy(g_rep, rep + 3, static_cast<size_t>(ln - 1));
            g_rep[ln - 1] = 0;
            res = kAskOk;
            net::daemon::MarkAlive();
        }
    }
    g_have.store(res);
    g_busy.store(0);
    return 0;
}

bool TokenReady()
{
    if (g_tok[0]) return true;
    const char* tok = net::account::Token();
    if (!tok || std::strlen(tok) < kTokenLen) return false;
    std::memcpy(g_tok, tok, kTokenLen);
    g_tok[kTokenLen] = 0;
    return true;
}

bool Ask(uint32_t mask)
{
    if (!TokenReady()) return false;
    int expected = 0;
    if (g_have.load() != 0 || !g_busy.compare_exchange_strong(expected, 1)) return false;

    std::memcpy(g_req, g_tok, kTokenLen);
    g_req[kTokenLen]     = static_cast<uint8_t>(mask & 0xffu);
    g_req[kTokenLen + 1] = static_cast<uint8_t>((mask >> 8) & 0xffu);

    HANDLE h = ::CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
    if (!h) {
        g_busy.store(0);
        return false;
    }
    ::CloseHandle(h);

    g_gl.asked = mask;
    g_reqmask = mask;
    return true;
}

// ---------------------------------------------------------------------------
// Refusal notice (gl_say / gl_buzz / gl_say_held_tick).
// ---------------------------------------------------------------------------

void Buzz(uint64_t now)
{
    if (now - g_buzz_at < 300) return;
    g_buzz_at = now;
    AUDIO::PLAY_SOUND(SID("sfx-menu-error"));
}

// "TACTICAL SHOTGUN" -> "Tactical Shotgun" (ext gl_say).
void GunTitle(const char* name, char* out, size_t cap) noexcept
{
    if (!out || cap == 0) return;
    out[0] = 0;
    if (!name) return;
    size_t o = 0;
    bool upper = true;
    for (const char* c = name; *c && o + 1 < cap; ++c) {
        const bool lower = !upper && *c >= 'A' && *c <= 'Z';
        out[o++] = lower ? static_cast<char>(*c + ('a' - 'A')) : *c;
        upper = *c == ' ';
    }
    out[o] = 0;
}

void Say(uint32_t blocked, int to)
{
    char msg[160];
    const char* name = core::NameOf(blocked);
    if (to >= 0) {
        char title[48], loadout[64];
        GunTitle(name, title, sizeof title);
        gui::LoadoutName(to, loadout, sizeof loadout);
        const int max = core::MaxOf(blocked);
        std::snprintf(msg, sizeof msg,
            "Only %s %s per team - a teammate already has %s. Your loadout was switched to %s.",
            max == 1 ? "one" : "a few", title, max == 1 ? "it" : "them", loadout);
    } else {
        std::snprintf(msg, sizeof msg, "Too many of %s on team.", name ? name : "?");
    }
    const float secs = to >= 0 ? 6.0f : 4.0f;
    if (net::denynote::Show(msg, secs)) return;
    // No notice panel anywhere right now: hold it for the loadout page (gl_say_held_tick).
    std::snprintf(g_held.text, sizeof g_held.text, "%s", msg);
    g_held.secs = secs;
    g_held.until = ::GetTickCount64() + 20000;
    TO1_LOG("gunlimit: notice held for the loadout page (substate %d)\n",
        static_cast<int>(engine::lobby::Substate()));
}

void SayHeldTick(uint64_t now)
{
    if (!g_held.until) return;
    if (now >= g_held.until || net::match::liveness::Live()) {
        TO1_LOG("gunlimit: held notice dropped (%s) - \"%.100s\"\n",
            now >= g_held.until ? "no notice panel came" : "the match started", g_held.text);
        g_held = HeldNotice{};
        return;
    }
    if (net::denynote::Show(g_held.text, g_held.secs)) {
        TO1_LOG("gunlimit: held notice shown on the loadout page\n");
        g_held = HeldNotice{};
    }
}

// The server said no (or the cache says taken at the spawn): put the player on
// the first allowed loadout, before the spawn or pending for the next life.
void Switch(uint32_t blocked)
{
    const int idx = gui::FirstAllowedLoadout(blocked);
    const char* name = core::NameOf(blocked);
    TO1_LOG("gunlimit: %s taken on the team, %s\n", name ? name : "?",
        idx >= 0 ? "switching loadout" : "no allowed loadout to switch to");
    if (idx < 0) {
        Say(blocked, -1);
        return;
    }
    gui::ApplyGunlimitSwitch(idx);
    g_gl.asked = ~0u;        // claim the new loadout at once
    Say(blocked, idx);
}

// ---------------------------------------------------------------------------
// Reply apply (pure parse / apply from gunlimit-core.hpp + the switch fallout).
// ---------------------------------------------------------------------------

void ApplyReplyNow(uint64_t now)
{
    core::Reply reply;
    core::ParseReply(g_rep, reply);
    const uint32_t prevFull = g_gl.limits.full;
    g_gl.fails = 0;
    g_gl.limits = core::ApplyReply(reply, g_gl.limits, g_reqmask);
    g_gl.at = now;

    if (reply.on && reply.deny && engine::lobby::MatchPhase() == 2)
        TO1_LOG("gunlimit: pre-match - the server refused our claim (mask %u, team %d)\n",
            reply.deny, reply.team);
    if (reply.on && prevFull != g_gl.limits.full)
        TO1_LOG("gunlimit: team %d - taken by teammates: %u (we hold %u)\n",
            g_gl.limits.team, g_gl.limits.full, g_gl.limits.held);
    if (reply.on && reply.deny && (gui::IntendedLimitMask() & reply.deny))
        Switch(reply.deny);
}

// ---------------------------------------------------------------------------
// Predicates and the tick.
// ---------------------------------------------------------------------------

bool Off()
{
    if (boot::ExtLoaded()) return true;   // native owner yields to the loaded ext
    return engine::flag::Absent("t2r-no-gunlimit.txt");
}

bool ActiveAt(uint64_t now)
{
    const postmatch::LoState lo = postmatch::Lo();
    return !Off() && g_gl.limits.on && now - g_gl.at < 8000
        && ((lo != postmatch::LoState::List && lo != postmatch::LoState::Edit)
            || (lo == postmatch::LoState::List && engine::lobby::MatchPhase() == 2));
}

bool InMatchContext()
{
    const postmatch::LoState lo = postmatch::Lo();
    return lo == postmatch::LoState::Choose || lo == postmatch::LoState::Match
        || engine::lobby::Substate() >= 3 || engine::lobby::MatchPhase() == 2;
}

} // namespace

bool Active()
{
    return ActiveAt(::GetTickCount64());
}

bool RowBlocked(int idx)
{
    return Active() && core::Blocked(gui::LoadoutLimitMask(idx), g_gl.limits.full) != 0;
}

bool PickRefused(int idx)
{
    const uint32_t blocked = core::Blocked(gui::LoadoutLimitMask(idx), g_gl.limits.full);
    if (!Active() || blocked == 0) return false;
    const uint64_t now = ::GetTickCount64();
    Buzz(now);
    Say(blocked, -1);
    return true;
}

void Tick(uint64_t now)
{
    if (Off()) return;
    SayHeldTick(now);

    if (const int res = g_have.exchange(0)) {
        if (res == kAskOk) {
            ApplyReplyNow(now);
        } else {
            g_gl.fails++;
        }
    }

    if (!InMatchContext()) {
        if (g_gl.limits.on || g_gl.asked) {
            g_gl.limits = core::State{};
            g_gl.asked = 0;
            TO1_LOG("gunlimit: left the match context - restriction off\n");
        }
        return;
    }

    const uint32_t want = gui::IntendedLimitMask();
    const bool listOpen = postmatch::Lo() == postmatch::LoState::Choose
        || postmatch::Lo() == postmatch::LoState::Match;
    uint64_t every = (g_gl.limits.pend & want) ? 250
        : listOpen ? 500
        : engine::lobby::MatchPhase() == 2 ? 1000 : 2000;
    if (g_gl.fails >= 3) {
        const uint64_t backoff = net::daemon::BackoffMs(g_gl.fails - 2, 2000, 10000);
        if (every < backoff) every = backoff;
    }
    if ((want != g_gl.asked || now - g_gl.sent >= every)
        && !g_busy.load() && !g_have.load() && Ask(want)) {
        g_gl.sent = now;
    }

    // No native spawn-kit producer exists; drive the pre-match spawn fix from
    // the once-a-frame tick when the match is forming but not live yet.
    if (!engine::lobby::InMatch() && engine::lobby::MatchPhase() == 2)
        SpawnFix();
}

void SpawnFix()
{
    if (Off()) return;
    const bool inCtx = postmatch::Lo() == postmatch::LoState::Choose
        || postmatch::Lo() == postmatch::LoState::Match
        || engine::lobby::Substate() >= 3;
    if (!inCtx) return;
    const uint32_t want = gui::IntendedLimitMask();
    if (!want) return;
    const uint64_t now = ::GetTickCount64();
    // no usable cached decision: don't risk a second limited gun
    if (!ActiveAt(now)) { Switch(want); return; }
    const uint32_t b = want & g_gl.limits.full & ~g_gl.limits.held;
    if (b) Switch(b);
}

void Reset()
{
    g_gl = Runtime{};
    g_reqmask = 0;
    g_busy.store(0);
    g_have.store(0);
    g_req[0] = 0;
    g_rep[0] = 0;
    g_held = HeldNotice{};
    g_buzz_at = 0;
}

} // namespace net::gunlimit
