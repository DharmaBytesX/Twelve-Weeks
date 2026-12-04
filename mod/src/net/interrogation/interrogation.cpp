// Native owner of tools/ext/interrogation.c: the 2013 Interrogation mode.
//
// See interrogation.hpp for the seam list and the documented inert gaps.

#include "interrogation.hpp"
#include "interrogation-core.hpp"
#include "lockbox-data.hpp"

#include "loader/boot.hpp"
#include "log.hpp"              // TO1_LOG before engine/script.hpp (template)
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/pcm.hpp"
#include "lb-sting.hpp"
#include "lb-spin.hpp"
#include "engine/pad.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "engine/window.hpp"
#include "engine/lobby.hpp"
#include "sid/sid.hpp"
#include "net/anim/paired.hpp"
#include "net/base/net-account.hpp"
#include "net/match/downed-state.hpp"
#include "net/match/net-player.hpp"
#include "net/online/daemon-rpc.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"
#include "net/game/net-replication.hpp"
#include "net/online/clan-state.hpp"
#include "net/ui/notify.hpp"
#include "gameplay/melee2013.hpp"

#include <winsock2.h>
#include <windows.h>

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace net::interrogation {

    namespace core = net::interrogation::core;

    namespace {

        namespace data = net::interrogation::data;
        namespace downed = net::match::downed;

        // ext constants.
        constexpr uint8_t  kOpReq    = static_cast<uint8_t>(NetDaemonOp::kInterrogatReq);   // 0xDC
        constexpr uint8_t  kOpRep    = static_cast<uint8_t>(NetDaemonOp::kInterrogatRep);   // 0xDD
        constexpr size_t   kTokenLen = 64;
        constexpr size_t   kReqLen   = 68;   // token + sub + seq(lo/hi) + arg
        constexpr size_t   kRepCap   = 512;
        constexpr int      kQMax     = 16;   // event queue entries
        constexpr uint64_t kHoldRangeMs = 900; // another player's dial ticks this fresh

        // The daemon request: [64B token][u8 sub][u16 seq][u8 arg].
        uint8_t g_req[kReqLen]{};
        char    g_rep[kRepCap]{};
        char    g_tok[kTokenLen + 1]{};
        int     g_req_len = 0;

        std::atomic<int> g_busy{ 0 };
        std::atomic<int> g_have{ 0 };

        // Server reply state.
        core::ReplyState g_int{};

        // Match generation (bumped when a match is left) and the generation of
        // the request in flight: a late reply to an earlier match is dropped.
        uint64_t g_gen = 0;
        uint64_t g_ask_gen = 0;

        // Event queue waiting for the server's ack.
        struct QEntry { uint8_t sub = 0, arg = 0; uint16_t seq = 0; };
        QEntry g_q[kQMax]{};
        int    g_qn = 0;
        uint16_t g_seq = 0;

        // The interrogation pair we run (attacker half): booked at its kill
        // frame, denied when we go down / die before it.
        struct Run { uint64_t start = 0; int slot = -1; int booked = 0; int denied = 0; };
        Run g_run{};

        // Hold progress in 1/60 s ticks of real time. The ext keeps
        // g_int_hold_frames (interrogation pair) and g_lb_hold_frames
        // (lockbox) separate; the lockbox release drains at 6x.
        uint64_t g_int_hold_frames = 0, g_int_hold_last = 0;
        uint64_t g_lb_hold_frames = 0, g_lb_hold_last = 0;
        uint64_t g_lb_rel_t60 = 0;
        int      g_lb_holding = 0;
        uint64_t g_lb_other_ms[2] = { 0, 0 };
        uint32_t g_lb_other_slot[2] = { 0, 0 };

        // g_int_target equivalent: slot of the victim of the interrogation that runs now.
        bool     g_zone_relax = false;      // ext g_int_zone_relax
        bool     g_input_locked = false;    // ext input-lock / force-crouch seam
        bool     g_lb_opened[2] = { false, false };
        bool     g_lb_spawned[2] = { false, false };
        uint64_t g_lb_obj[2] = { 0, 0 };
        bool     g_lb_safe[2] = { false, false };
        float    g_lb_spawn_pos[2][3] = {{0,0,0},{0,0,0}};
        float    g_lb_spawn_yaw[2] = { 1000.0f, 1000.0f };
        int      g_target = -1;
        // ext g_int_total_s: seconds from the start of the running interrogation to its kill frame.
        float    g_int_total_s = 4.6f;
        // g_int_victim_at equivalent: t60 frame we were interrogated (death gate).
        uint64_t g_victim_at = 0;

        // First-in-game frame of this match.
        uint64_t g_live_frame = 0;
        int      g_tries = 0, g_fail = 0, g_ended_sent = 0;

        // News-tick memory (seeded from the first reply, changes only increase).
        struct News { int init = 0; int full[2] = {0, 0}; int rev[2] = {0, 0};
                      int st[2] = {0, 0}; int p[2] = {0, 0}; int act[2] = {0, 0};
                      int sp = 0; int win = 0; uint64_t open_at = 0, warn_at = 0; };
        News g_inn{};

        bool ExtOwns() { return boot::ExtLoaded(); }

        int MySlot()
        {
            NetPlayer* me = NetPlayers::Local();
            return me ? me->netSlot : -1;
        }

        bool Teammate(int slot)
        {
            return slot >= 0 && slot < kMaxNetPlayers && NetPlayers::SlotIsFriendly(slot);
        }

        float LocalPos(float out[3])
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

        // SP / TLOU2 clip playback via native DC::Call<"animate_"> + stop-animating.
        // Clip FILES are physically out-of-tree game assets; `#ifdef TO1_SP_CLIPS`
        // gates calls; the seam itself exists. Missing clip => animate_ no-ops.
        void AnimateClip(uint64_t ent, const char* clip, float blendSec)
        {
#ifdef TO1_SP_CLIPS
            if (!ent || !clip) return;
            (void)blendSec;
            DC::Call<"animate_">(ent, SID(clip), 0ULL);
#else
            (void)ent; (void)clip; (void)blendSec;
#endif
        }
        void StopClip(uint64_t ent, const char* clip, float blendSec)
        {
#ifdef TO1_SP_CLIPS
            if (!ent || !clip) return;
            DC::Call<"stop-animating">(ent, 2u, blendSec, SID(clip), 0u);
#else
            (void)ent; (void)clip; (void)blendSec;
#endif
        }

        // ---- daemon worker --------------------------------------------------

        DWORD WINAPI Worker(LPVOID)
        {
            uint8_t req[kReqLen];
            std::memcpy(req, g_req, sizeof req);

            int res = 2; // 2 = failed
            sockaddr_in a{};
            if (net::daemon::Addr(&a)) {
                uint8_t frame[3 + kReqLen];
                const int n = static_cast<int>(kReqLen) + 1; // op + payload
                frame[0] = static_cast<uint8_t>(n);
                frame[1] = 0;
                frame[2] = kOpReq;
                std::memcpy(frame + 3, req, kReqLen);

                char rep[kRepCap + 4];
                int sent = 0;
                const int got = net::daemon::Rpc(a, frame, n + 2, rep,
                    static_cast<int>(sizeof rep) - 1, 2000, 2000, 2000, &sent);
                if (sent)
                    res = 1; // got an answer of some kind

                const int ln = got >= 3
                    ? (static_cast<uint8_t>(rep[0]) | (static_cast<uint8_t>(rep[1]) << 8)) : 0;
                if (ln >= 1 && got >= ln + 2 && static_cast<uint8_t>(rep[2]) == kOpRep
                    && static_cast<size_t>(ln - 1) < kRepCap) {
                    std::memcpy(g_rep, rep + 3, static_cast<size_t>(ln - 1));
                    g_rep[ln - 1] = 0;
                    res = 1;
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

        bool Ask(uint8_t sub, uint16_t seq, uint8_t arg)
        {
            if (!TokenReady()) return false;
            int expected = 0;
            if (g_have.load() != 0 || !g_busy.compare_exchange_strong(expected, 1)) return false;

            std::memcpy(g_req, g_tok, kTokenLen);
            g_req[kTokenLen] = sub;
            g_req[kTokenLen + 1] = static_cast<uint8_t>(seq & 0xffu);
            g_req[kTokenLen + 2] = static_cast<uint8_t>((seq >> 8) & 0xffu);
            g_req[kTokenLen + 3] = arg;
            g_req_len = static_cast<int>(kReqLen);

            HANDLE h = ::CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
            if (!h) {
                g_busy.store(0);
                return false;
            }
            ::CloseHandle(h);

            g_ask_gen = g_gen;
            return true;
        }

        // Hold-add: +1 on the first call, then g_t60 ticks since the previous
        // call, capped at 12 (a hitch / alt-tab adds at most 0.2 s), so the
        // hold takes the same wall time at 30 / 60 / 144 fps.
        uint64_t HoldAdd(uint64_t* cnt, uint64_t* last)
        {
            uint64_t d = *cnt ? (*last && engine::frame::T60() > *last
                ? engine::frame::T60() - *last : 0) : 1;
            if (d > 12) d = 12;
            *last = engine::frame::T60();
            return *cnt += d;
        }

        void ReleaseHold()
        {
            g_lb_holding = 0;
            g_lb_hold_last = 0;
            uint64_t d = g_lb_rel_t60 && engine::frame::T60() > g_lb_rel_t60
                ? engine::frame::T60() - g_lb_rel_t60 : 0;
            g_lb_rel_t60 = engine::frame::T60();
            if (d > 12) d = 12;
            if (g_lb_hold_frames) g_lb_hold_frames = g_lb_hold_frames > 6 * d
                ? g_lb_hold_frames - 6 * d : 0;
        }

        // ---- pair detection (the interrogation pair we run) -----------------

        // The running interrogation pair of OUR half (attacker): 1 fists, 2 shiv,
        // 0 none. Mirrors ext int_pair via the ported paired state + the
        // melee2013 move table (native lacks mname/kill_at).
        int Pair()
        {
            const auto& ps = net::anim::paired::Get();
            if (ps.role != 1 || ps.uid == 0) return 0;
            const int i = gameplay::melee2013::ByMove(ps.move);
            if (i < 0) return 0;
            const auto& mv = gameplay::melee2013::At(i);
            if (mv.kind == gameplay::melee2013::kInterrogate) return 1;
            if (mv.kind == gameplay::melee2013::kIntShiv) return 2;
            return 0;
        }

        bool CallPressed()
        {
            // The ext reads the raw E key / interact latch. Native has no
            // interact-edge seam yet; the paired move itself drives the hold.
            return engine::window::KeyDown('E')
                || engine::pad::Held("interact");
        }

        // Send the peer wire: [u8 victim][u8 state][u8 killer/team].
        void SendWire(uint8_t victim, uint8_t state)
        {
            uint8_t b[3] = { victim, state, static_cast<uint8_t>(MySlot()) };
            net::session::SendEventRaw(static_cast<uint8_t>(NEVT_INTERROGATE),
                b, sizeof b, kBroadcastSlot);
        }

        // Queue a daemon event.
        void Event(uint8_t sub, uint8_t arg)
        {
            if (g_qn == kQMax) return;
            if (!++g_seq) g_seq = 1;
            g_q[g_qn].sub = sub; g_q[g_qn].arg = arg; g_q[g_qn].seq = g_seq;
            ++g_qn;
        }

        // Lockbox stage stinger (ext lb_sting_play, 2013 `lb_sting.pcm`, kind -> LBS_*).
        // Physically out-of-tree PCM: #ifdef TO1_LB_STING. Native sink engine::pcm::PlayStereo.
        void LbStingPlay(int kind, const char* /*why*/)
        {
#if TO1_LB_STING_AVAILABLE
            if (kind < 0 || kind >= lbsting::Count()) return;
            const int n = LBS_N[kind];
            const int16_t* base = lb_sting_blob + LBS_OFF[kind];
            engine::pcm::Voice vl, vr;
            // 2013 stereo sting, sfx volume applied (ext pcm_play_stereo 1.0).
            engine::pcm::PlayStereo(base, base + 1, n, 1.0f, lbsting::Rate(), vl, vr);
#else
            (void)kind;
#endif
        }

        // 2013 safe-lock-spin world sound at team t's safe (ext lb_spin_at).
        // Physically out-of-tree PCM: #ifdef TO1_LB_SPIN. engine::pcm::PlayAtRange.
        void LbSpinAt(int t)
        {
#if TO1_LB_SPIN_AVAILABLE
            float lb[3];
            if (t < 0 || t > 1 || !core::LockboxPos(g_int, t,
                [](int m, int tt) -> const core::Lockbox& { return data::Table(m, tt); }, lb))
                return;
            lb[1] += lbspin::kYOffset;
            const int16_t* blob = lbspin::Blob();
            if (blob)
                engine::pcm::PlayAtRange(blob, lbspin::kSamples, lbspin::kGain,
                    lbspin::kRate, lb, lbspin::kNear, lbspin::kFar);
#else
            (void)t;
#endif
        }

        // TLOU2 native safe sfx at the safe's joint (ext int_safe_evt, play-sound-at-joint).
        // `play-sound-at-joint` native seam + safe object not spawned here; fall back
        // to AUDIO::PLAY_SOUND-style event + lb spin. Canary-verified later.
        void SafeEvt(const char* ev, int t)
        {
            (void)t;
            if (ev) { /* DC::Call<"play-sound-at-joint"> needs safe object + joint */ }
            LbSpinAt(t);
        }

        // ---- news tick
        void PushBanner(const char* text, float secs)
        {
            net::notify::Banner(text, secs);
        }

        void PushToast(int kind, const char* text, float secs)
        {
            net::notify::Push(kind, text, secs);
        }

        void NewsTick(int team, int enemy)
        {
            core::ReplyState* g = &g_int;
            const int need = core::Need(*g);
            const int full[2] = { g->p[0] >= need, g->p[1] >= need };
            const int act[2] = { g_lb_holding || g->h[team] > 0, g->h[enemy] > 0 };

            if (!g_inn.init) {
                g_inn = News{};
                g_inn.init = 1;
                g_inn.full[0] = full[0]; g_inn.full[1] = full[1];
                g_inn.rev[0] = g->rev[0]; g_inn.rev[1] = g->rev[1];
                g_inn.st[0] = g->st[0]; g_inn.st[1] = g->st[1];
                g_inn.p[0] = g->p[0]; g_inn.p[1] = g->p[1];
                g_inn.sp = g->sp; g_inn.win = g->win >= 0;
                return;
            }

            const uint64_t now = ::GetTickCount64();
            char t[96];

            if (full[team] && !g_inn.full[team])
                PushBanner("All intel gathered! Locating lockbox...", 5.0f);
            if (full[enemy] && !g_inn.full[enemy])
                PushBanner("Our lockbox is exposed!  Defend it!", 5.0f);

            if (g->p[enemy] > g_inn.p[enemy]) {
                int n = g->p[enemy] < need ? g->p[enemy] : need;
                std::snprintf(t, sizeof t, n == 1 ? "Enemy team has %d interrogation"
                    : "Enemy team has %d interrogations", n);
                net::notify::Push(net::notify::NTF_WARN, t, 3.0f);
            }

            if (g->rev[team] && !g_inn.rev[team])
                PushBanner("Enemy team lockbox located!", 5.0f);
            if (act[0] && !g_inn.act[0] && g->rev[team] && g->st[team] < 3
                && now - g_inn.open_at > 20000) {
                g_inn.open_at = now;
                PushBanner("We are opening the enemy lockbox!", 5.0f);
            }
            if (act[1] && !g_inn.act[1] && g->rev[enemy] && g->st[enemy] < 3
                && now - g_inn.warn_at > 20000) {
                g_inn.warn_at = now;
                PushBanner("WARNING: Our lockbox is being opened by the enemy!", 3.0f);
#if TO1_LB_STING_AVAILABLE
                LbStingPlay(LBS_WARN, "our lockbox is being opened");
#endif
            }
            if (g->st[team] > g_inn.st[team]) {
                if (g->st[team] == 1) { PushToast(net::notify::NTF_LB1O, "We have the enemy lockbox partially open!", 5.0f); LbStingPlay(0, "our stage 1"); }
                else if (g->st[team] == 2) { PushToast(net::notify::NTF_LB2O, "We have the enemy lockbox almost open!", 5.0f); LbStingPlay(1, "our stage 2"); }
            }
            if (g->st[enemy] > g_inn.st[enemy]) {
                if (g->st[enemy] == 1) { PushToast(net::notify::NTF_LB1T, "WARNING: The enemy has our lockbox partially open!", 5.0f); LbStingPlay(3, "their stage 1"); }
                else if (g->st[enemy] == 2) { PushToast(net::notify::NTF_LB2T, "WARNING: The enemy has almost opened our lockbox! Get back and defend it!", 6.0f); LbStingPlay(4, "their stage 2"); }
            }
            if (g->sp > g_inn.sp && g->rev[team] && g->st[team] < 3 && g->win < 0)
                net::notify::Push(net::notify::NTF_WARN, "Unlock speed increased!", 5.0f);

            if (g->win >= 0 && !g_inn.win && g->st[g->win] >= 3) {
                if (g->win == team) { PushToast(net::notify::NTF_LB3O, "You Win - Enemy lockbox opened", 4.0f); LbStingPlay(2, "our lockbox win"); }
                else { PushToast(net::notify::NTF_LB3T, "You Lose - Your team's lockbox was opened", 4.0f); LbStingPlay(5, "their lockbox win"); }
                // winmm's match-end call (exe 0x180062B00): no native seam -> inert gap
            }

            if (full[0] > g_inn.full[0]) g_inn.full[0] = full[0];
            if (full[1] > g_inn.full[1]) g_inn.full[1] = full[1];
            for (int i = 0; i < 2; i++) {
                if (g->rev[i] > g_inn.rev[i]) g_inn.rev[i] = g->rev[i];
                if (g->st[i] > g_inn.st[i]) g_inn.st[i] = g->st[i];
                if (g->p[i] > g_inn.p[i]) g_inn.p[i] = g->p[i];
                g_inn.act[i] = act[i];
            }
            if (g->sp > g_inn.sp) g_inn.sp = g->sp;
            if (g->win >= 0) g_inn.win = 1;
        }

        // ---- reply apply ----------------------------------------------------

        void ApplyReplyNow(uint64_t)
        {
            core::ReplyState reply;
            core::ParseReply(g_rep, reply);
            g_tries = 0;
            g_fail = 0;

            // A reply to a request of an earlier match (generation bumped by
            // the reset) is dropped.
            if (g_ask_gen != g_gen) {
                if (reply.ok) TO1_LOG("interrogation: dropped a late reply from the "
                    "previous match (%.60s)\n", g_rep);
                return;
            }

            if (g_req[64] && g_qn) {   // the event at the queue head was booked
                std::memmove(&g_q[0], &g_q[1], sizeof g_q[0] * (size_t)--g_qn);
            }

            if (!g_int.ok || reply.on != g_int.on)
                TO1_LOG("interrogation: server says %s\n", g_rep);

            // A match never changes its mode: an on=0 must not turn a running
            // Interrogation into Supply Raid.
            if (g_int.ok && g_int.on && !reply.on) {
                TO1_LOG("interrogation: ignored on=0 (match is Interrogation)\n");
            } else {
                g_int = reply;
            }

        }

        void HandleHave(uint64_t now)
        {
            const int res = g_have.exchange(0);
            if (res == 1) {
                ApplyReplyNow(now);
            } else if (res == 2) {
                g_fail++;
                // Not answered: g_int stays !ok and the mode code idles until
                // the daemon proves it is alive or 3 tries with the server
                // alive within 60 s flip it to Supply Raid.
                if (++g_tries >= 3 && !g_int.ok && net::daemon::AliveWithin(60000)) {
                    g_int.ok = 1; g_int.on = 0;
                    TO1_LOG("interrogation: no reply from the server - off this match\n");
                }
            }
        }

    } // namespace

    bool Active()
    {
        if (ExtOwns()) return false;
        if (engine::flag::Present("t2r-no-interrogation.txt")) return false;
        return g_int.ok && g_int.on
            && engine::lobby::Substate() == engine::lobby::kSubstateInMatch;
    }

    void Tick(uint64_t now)
    {
        if (ExtOwns()) return;
        if (engine::flag::Present("t2r-no-interrogation.txt")) return;

        HandleHave(now);

        // Not yet in a match: if we were live, bump the generation so any
        // in-flight reply belongs to the match we just left, then clear.
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) {
            if (g_live_frame) {
                ++g_gen;
                g_live_frame = 0;
                g_int = core::ReplyState{};
                g_inn = News{};
                g_qn = 0; g_tries = 0; g_ended_sent = 0;
                g_target = -1; g_victim_at = 0;
                g_int_hold_frames = 0; g_int_hold_last = 0;
                g_lb_hold_frames = 0; g_lb_hold_last = 0; g_lb_rel_t60 = 0;
                ReleaseHold();
            }
            return;
        }

        if (!g_live_frame) {
            g_live_frame = engine::frame::Count();
            if (g_int.ok || g_ended_sent) {
                TO1_LOG("interrogation: stale state at the match start (on=%d win=%d ended=%d) - cleared\n",
                    g_int.on, g_int.win, g_int.ended);
                g_int = core::ReplyState{};
                g_inn = News{};
                g_ended_sent = 0; g_qn = 0; g_tries = 0;
            }
        }

        // The host's first poll may come before the daemon has the record:
        // a slow poll keeps asking until on=1 switches this client over.
        static uint64_t next_poll = 0;
        if (g_int.ok && !g_int.on) {
            if (engine::frame::Count() >= next_poll && Ask(0, 0, 0))
                next_poll = engine::frame::Count() + 300;
            return;
        }

        // Events go out at once (one request in flight, a failed one retried
        // 1/3 s), else a poll 1/s.
        if (engine::frame::Count() >= next_poll || (g_qn && g_int.ok
            && engine::frame::Count() - next_poll >= 20 + 30u * (g_fail > 4 ? 4 : g_fail))) {
            float lbh = g_int.hold > 0.5f ? g_int.hold : 8.0f;
            unsigned pct = g_lb_hold_frames
                ? static_cast<unsigned>(100 * g_lb_hold_frames
                    / static_cast<uint64_t>(lbh * 60.0f)) : 0u;
            const int started = g_qn
                ? Ask(g_q[0].sub, g_q[0].seq, g_q[0].arg)
                : Ask(0, 0, static_cast<uint8_t>(pct > 99 ? 99 : pct));
            if (started) {
                next_poll = engine::frame::Count()
                    + ((g_lb_hold_frames || g_int.h[0] || g_int.h[1]) ? 20 : 60)
                    + 60 * (g_fail > 5 ? 5 : g_fail);
            }
        }

        if (!g_int.ok) return;

        const int team = g_int.team, enemy = team ^ 1;
        NewsTick(team, enemy);

        // The match is decided: winmm's own match end (host's copy sends 0x12).
        // exe 0x180062B00 has no native seam -> documented gap.
        if (g_int.win >= 0 && !g_ended_sent) {
            g_ended_sent = 1;
            TO1_LOG("interrogation: team %d stole the lockbox - match end\n", g_int.win);
            // winmm match-end on every client (host's copy sends op 0x12):
            // `((void(*)(int))0x180062B00)(win)`. Native `GameFn<void(int)>(0x628B00)`.
            // Canary/live-verification deferred; RVA from reference tlou-ii 1.6.10721.
            {
                auto matchEnd = GameFn<void(*)(int)>(0x628B00);
                matchEnd(g_int.win);
            }
            return;
        }
        if (g_ended_sent || g_int.ended) return;

        // Respawn on: keep both teams' lives above the floor (same amount each).
        // engine::lobby::Object() returns a mutable pointer + engine::ptr::Writable
        // (SetWinningMap pattern); the ext lobby +0x2b84 lives top-up + the
        // tie-break clock-end writes are now applied when the object is writable.
        // (FEATURES noted no seam; seam present. Honest: live-unverified.)
        uint8_t* lo = engine::lobby::Object();
        if (lo && engine::ptr::Writable(reinterpret_cast<uintptr_t>(lo) + 0x2b84, 8)
            && !(engine::frame::Count() % 30)) {
            int32_t* lv = reinterpret_cast<int32_t*>(lo + 0x2b84);
            if (lv[0] >= 0 && lv[1] >= 0 && lv[0] < 10000 && lv[1] < 10000
                && (lv[0] < core::kLivesFloor || lv[1] < core::kLivesFloor)) {
                lv[0] += core::kLivesAdd; lv[1] += core::kLivesAdd;
                TO1_LOG("interrogation: team lives topped up -> %d / %d\n", lv[0], lv[1]);
            }
        }
        // Tie-break clock-end: last seconds -> lives reflect progress verdict.
        if (lo && !g_int.ended && g_int.win < 0 && lo[0x2b94] && !lo[0x2ca4]
            && engine::ptr::Writable(reinterpret_cast<uintptr_t>(lo) + 0x2b84, 8)) {
            float* tm = reinterpret_cast<float*>(lo + 0x2b8c);
            if (tm[0] > 0.0f && tm[1] <= 3.0f) {
                int32_t* lv = reinterpret_cast<int32_t*>(lo + 0x2b84);
                const int need = core::Need(g_int);
                int s0 = g_int.st[0], s1 = g_int.st[1];
                int p0 = g_int.p[0] > need ? need : g_int.p[0], p1 = g_int.p[1] > need ? need : g_int.p[1];
                int w = s0 != s1 ? (s0 > s1 ? 0 : 1) : p0 != p1 ? (p0 > p1 ? 0 : 1) : -1;
                int want0 = w < 0 ? 50 : w == 0 ? 51 : 50, want1 = w < 0 ? 50 : w == 1 ? 51 : 50;
                if (lv[0] != want0 || lv[1] != want1) { lv[0] = want0; lv[1] = want1; }
            }
        }

        // Our deaths count as enemy kills (not when the death was an
        // interrogation): the victim of a running pair.
        {
            const auto& ps = net::anim::paired::Get();
            if (ps.role == 2 && ps.uid != 0) {
                const int i = gameplay::melee2013::ByMove(ps.move);
                if (i >= 0) {
                    const auto& mv = gameplay::melee2013::At(i);
                    if (mv.kind == gameplay::melee2013::kInterrogate
                        || mv.kind == gameplay::melee2013::kIntShiv)
                        g_victim_at = engine::frame::T60();
                }
            }
        }

        // Death check: every 10 frames.
        static uint64_t last_death_frame = 0;
        if (engine::frame::Count() - last_death_frame >= 10) {
            last_death_frame = engine::frame::Count();
            const uint64_t d = DC::Call<"character-is-dead?">(SID("player"));
            const int dead = d != ~0ULL && (d & 0xff);
            static int me_dead = 0;
            if (dead && !me_dead && !(g_victim_at
                && engine::frame::T60() - g_victim_at < 600)) {
                Event(3, static_cast<uint8_t>(MySlot() < kMaxNetPlayers ? MySlot() : 0xff));
            }
            me_dead = dead;
        }

        // The interrogation pair we run: booked at its kill frame, denied when
        // we go down / die before it.
        {
            const int ip = Pair();
            const auto& ps = net::anim::paired::Get();
            // ext uses g_gx.start (t60) as the pair id; native paired publishes
            // a uid dedup key and a monotonic-ms start (t0Ms).
            if (ip && ps.vic >= 0 && ps.uid != g_run.start) {
                g_run = Run{};
                g_run.start = ps.uid;
                g_run.slot = ps.vic;   // the victim (native tracks att/vic; our half is attacker)
                g_run.booked = 0; g_run.denied = 0;
                g_target = g_run.slot;
                g_int_total_s = ps.killS > 0.5f ? ps.killS : 4.6f;
                g_int_hold_frames = 1; g_int_hold_last = 0;
                SendWire(static_cast<uint8_t>(g_run.slot),
                    static_cast<uint8_t>(core::WireState::kStart));
                TO1_LOG("interrogation: pair on slot %d - kill frame %.2f s\n",
                    g_run.slot, ps.killS);
            }
            if (g_run.start && !g_run.booked && !g_run.denied) {
                // Denied: we went down / died before the kill frame.
                const bool me_dead = engine::local_player::Health() <= 0.0f
                    || downed::IsDown();
                if (me_dead) {
                    g_run.denied = 1; g_target = -1; g_int_hold_frames = 0;
                    net::notify::Push(net::notify::NTF_WARN, "Interrogation incomplete", 5.0f);
                    if (MySlot() < kMaxNetPlayers) {
                        uint8_t b[3] = { static_cast<uint8_t>(g_run.slot),
                                         static_cast<uint8_t>(core::WireState::kStopped),
                                         static_cast<uint8_t>(MySlot()) };
                        net::session::SendEventRaw(static_cast<uint8_t>(NEVT_INTERROGATE),
                            b, sizeof b, kBroadcastSlot);
                    }
                    TO1_LOG("interrogation: slot %d's interrogation was stopped - we went down\n",
                        g_run.slot);
                } else if (!ip) {
                    // The pair ended on our side before its kill frame.
                    g_run.denied = 1; g_target = -1; g_int_hold_frames = 0;
                    TO1_LOG("interrogation: the pair on slot %d ended without a kill - not booked\n",
                        g_run.slot);
                } else if (!CallPressed()) {
                    // Hold-to-continue: letting go stops it.
                    const int sl = g_run.slot;
                    if (ip == 2)
                        TO1_LOG("shiv: kept (interrogation released) - nothing spent\n");
                    g_run.denied = 1; g_target = -1; g_int_hold_frames = 0;
                    TO1_LOG("interrogation: slot %d's interrogation was let go before the kill "
                        "frame - cancelled, no reveal, victim released downed\n", sl);
                } else {
                    // Hold progress in 1/60 s ticks of real move time.
                    const double elapsedMs = net::anim::paired::Ms() - ps.t0Ms;
                    g_int_hold_frames = elapsedMs > 0.0
                        ? static_cast<uint64_t>(elapsedMs * 60.0 / 1000.0) : 1;
                    const float pg = static_cast<float>(g_int_hold_frames)
                        / (g_int_total_s * 60.0f);
                    (void)pg;
                    // World prompt "Interrogating" + hold ring: no native widget
                    // seam -> documented gap.
                    // kill frame passed with us alive and up: victim dead.
                    const double killAtMs = ps.t0Ms
                        + (ps.killS > 0.0f ? ps.killS * 1000.0 : g_int_total_s * 1000.0);
                    if (net::anim::paired::Ms() >= killAtMs + 100.0) {  // ext +6 t60 ticks
                        g_run.booked = 1; g_target = -1; g_int_hold_frames = 0;
                        SendWire(static_cast<uint8_t>(g_run.slot),
                            static_cast<uint8_t>(core::WireState::kDone));
                        Event(1, static_cast<uint8_t>(g_run.slot));
                        TO1_LOG("interrogation: slot %d interrogated\n", g_run.slot);
                    }
                }
            }
        }

        if (engine::local_player::Health() <= 0.0f || downed::IsDown()) {
            ReleaseHold();
            return;
        }

        // Lockbox hold: steal at the enemy lockbox once revealed.
        float lb[3];
        {
            static int seen_st = -1;
            if (g_int.st[team] != seen_st) { g_lb_hold_frames = 0; g_lb_hold_last = 0; seen_st = g_int.st[team]; }
        }
        if (!g_int.rev[team] || g_int.st[team] >= 3
            || !core::LockboxPos(g_int, enemy, [](int m, int t) -> const core::Lockbox& {
                return data::Table(m, t); }, lb)) {
            ReleaseHold();
            if (g_int.st[team] >= 3) g_lb_hold_frames = 0;
            return;
        }

        float mp[3] = { 0, 0, 0 };
        if (!LocalPos(mp)) return;

        const bool held = CallPressed();
        const float dx = lb[0] - mp[0], dy = lb[1] - mp[1], dz = lb[2] - mp[2];
        if (dx * dx + dz * dz > core::kLbRange * core::kLbRange || dy < -2.0f || dy > 2.0f) {
            ReleaseHold();
            return;
        }

        // Only one player may unlock a safe at a time: another player's dial
        // ticks in the last 900 ms = it is taken.
        const uint64_t me_s = static_cast<uint64_t>(MySlot());
        const uint64_t nw = ::GetTickCount64();
        if (g_lb_other_ms[enemy] && nw - g_lb_other_ms[enemy] < kHoldRangeMs
            && (!g_lb_holding || g_lb_other_slot[enemy] < me_s)) {
            if (g_lb_holding) ReleaseHold();
            return;
        }

        if (!held) { ReleaseHold(); return; }

        const float hold = g_int.hold > 0.5f ? g_int.hold : 18.0f;
        const bool fresh = !g_lb_holding;
        g_lb_holding = 1; g_lb_rel_t60 = 0;
        // Safe-dial pose: no native spawn/animate/pose seam -> documented gap.

        {
            static uint64_t spin_at = 0;
            if (engine::frame::T60() >= spin_at) {
                spin_at = engine::frame::T60() + 14 + (std::rand() % 26u);
                LbSpinAt(enemy);   // 2013 safe-lock-spin (PCM #ifdef TO1_LB_SPIN); TLOU2 safe evt below
                SafeEvt("sfx-gbl-safe-dial-rotate-tick-normal", enemy);
                uint8_t b[3] = { static_cast<uint8_t>(enemy),
                                 static_cast<uint8_t>(core::WireState::kDialTick), 0 };
                net::session::SendEventRaw(static_cast<uint8_t>(NEVT_INTERROGATE),
                    b, sizeof b, kBroadcastSlot);
            }
            if (fresh) {
                // animate_now(dial-anim): no native animate seam -> inert gap
            }
        }

        if (HoldAdd(&g_lb_hold_frames, &g_lb_hold_last)
            >= static_cast<uint64_t>(hold * 60.0)) {
            const int stage = ++g_int.st[team]; // optimistic; server supersedes
            Event(2, static_cast<uint8_t>(stage));
            net::replication::AwardParts(core::AwardStage(), MySlot(), "Opening lockbox");
            TO1_LOG("interrogation: lockbox stage %d\n", stage);
            if (stage >= 3) {
                // ach_note(85, 1): achievement seam absent -> inert gap
                net::notify::Push(net::notify::NTF_WARN, "Lockbox opened!", 3.0f);
            }
            g_lb_hold_frames = 0; g_lb_hold_last = 0;
            if (stage >= 3) {
                // open-success clip on the body + safe door: no native pose/
                // animate seam -> inert gap
            }
        }
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns()) return;
        if (engine::flag::Present("t2r-no-interrogation.txt")) return;
        if (senderSlot >= kMaxNetPlayers) return;
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return;

        const int me = MySlot();

        core::Wire wire;
        if (!core::ParseWire(data, size, wire)) return;

        // kStart / kDone carry no notification: the pair itself kills on every
        // screen; this message is only news (the 2013 feed line is gone).

        // kDialTick [lockbox team]: someone works that safe's dial -- play the
        // dial sfx at the safe on every screen (PCM blob absent -> inert).
        if (wire.state == core::WireState::kDialTick) {
            if (wire.victim < 2 && Active() && senderSlot != static_cast<uint8_t>(me)) {
                SafeEvt("sfx-gbl-safe-dial-rotate-tick-normal", wire.victim);   // lb_dial_sfx fallback LbSpinAt
                // track one unlocker at a time for the "taken" rule.
                g_lb_other_ms[wire.victim] = ::GetTickCount64();
                g_lb_other_slot[wire.victim] = senderSlot;
            }
            return;
        }
        // kUnlockInterrupted [lockbox team][5][shooter slot]: the shooter
        // earns the 2013 "Unlock Interrupted" (+30).
        if (wire.state == core::WireState::kUnlockInterrupted) {
            if (size >= 3 && wire.killer == static_cast<uint8_t>(me)
                && !Teammate(senderSlot) && Active()) {
                net::replication::AwardParts(core::AwardUnlock(), me, "Unlock Interrupted");
                TO1_LOG("interrogation: interrupted slot %u's unlock (+%d)\n",
                    senderSlot, core::AwardUnlock());
            }
            return;
        }
        // kStopped [victim][3][killer]: the interrogator was downed / killed;
        // `killer` is who did it. +50 for the denier; victim sees the line.
        if (wire.state == core::WireState::kStopped) {
            if (size >= 3 && wire.killer == static_cast<uint8_t>(me)
                && !Teammate(senderSlot) && Active()) {
                net::replication::AwardParts(core::AwardDeny(), me, "Interrogation Denied");
                TO1_LOG("interrogation: stopped slot %u's interrogation (+%d)\n",
                    senderSlot, core::AwardDeny());
            } else if (wire.victim == static_cast<uint8_t>(me) && Active()) {
                net::notify::Push(net::notify::NTF_WARN, "The interrogator was stopped", 2.5f);
            }
            return;
        }
    }

    bool ReadSnapshot(Snapshot& out)
    {
        out = Snapshot{};
        out.ok = g_int.ok;
        out.on = g_int.on; out.map = g_int.map; out.team = g_int.team;
        out.need = g_int.need; out.kpi = g_int.kpi;
        for (int i = 0; i < 2; ++i) {
            out.p[i] = g_int.p[i]; out.rev[i] = g_int.rev[i];
            out.box[i] = g_int.box[i]; out.st[i] = g_int.st[i]; out.h[i] = g_int.h[i];
        }
        out.win = g_int.win; out.ended = g_int.ended; out.sp = g_int.sp;
        out.hold = g_int.hold;
        out.totalSecs = g_int_total_s;
        out.target = g_target;
        out.intHoldFrames = g_int_hold_frames;
        out.lbHoldFrames = g_lb_hold_frames;
        out.lbHolding = g_lb_holding;
        out.endedSent = g_ended_sent != 0;
        out.live = Active();
        return g_int.ok;
    }

    bool LockboxPos(int team, float out[3])
    {
        if (!out) return false;
        if (team >= 0 && team < 2 && g_lb_spawned[team]) {   // native SpawnLockbox
            out[0] = g_lb_spawn_pos[team][0];
            out[1] = g_lb_spawn_pos[team][1];
            out[2] = g_lb_spawn_pos[team][2];
            return true;
        }
        return core::LockboxPos(g_int, team, [](int m, int t) -> const core::Lockbox& {
            return data::Table(m, t); }, out);
    }

    bool LockboxYaw(int team, float& yaw)
    {
        if (team >= 0 && team < 2 && g_lb_spawned[team]) { yaw = g_lb_spawn_yaw[team]; return true; }
        return core::LockboxYaw(g_int, team, [](int m, int t) -> const core::Lockbox& {
            return data::Table(m, t); }, yaw);
    }

    // ---- native seams (ported from interrogation.c; no raw VA) --------------

    int LockboxPhase()
    {
        if (!Active() || g_int.ended || g_int.win >= 0) return 0;
        const int need = g_int.need > 0 ? g_int.need : 5;
        return (g_int.p[0] >= need || g_int.p[1] >= need) ? 1 : 0;
    }

    int PhaseInfo(int team, float target[3], float home[3])
    {
        if (!Active() || g_int.ended || g_int.win >= 0) return 0;
        const int need = g_int.need > 0 ? g_int.need : 5;
        const int t = team & 1;
        const bool mine = g_int.p[t] >= need;
        const bool theirs = g_int.p[t ^ 1] >= need;
        if (mine == theirs) return 0;
        const int att = mine ? t : (t ^ 1);
        if (g_int.st[att] >= 3) return 0;
        if (!LockboxPos(att ^ 1, target) || !LockboxPos(att, home)) return 0;
        return mine ? 1 : 2;
    }

    bool NearLockbox(const float p[3], float r, int team)
    {
        if (!Active() || !p) return false;
        for (int t = 0; t < 2; ++t) {
            float lb[3];
            if (!LockboxPos(t, lb)) continue;
            const float dx = lb[0] - p[0], dz = lb[2] - p[2];
            float rr = r;
            if (team >= 0 && team < 2 && t == (team ^ 1) && g_int.rev[team] && rr < 30.0f)
                rr = 30.0f;   // the enemy safe our team located keeps 30 m
            if (dx * dx + dz * dz < rr * rr) return true;
        }
        return false;
    }

    bool SpawnZoneActive()
    {
        return !engine::flag::Present("t2r-int-zones-off.txt")
            && !g_zone_relax && Active()
            && (g_int.rev[0] || g_int.rev[1]);
    }

    bool SpawnZoneBad(const float p[3], int team)
    {
        if (team < 0 || team > 1 || !p || !SpawnZoneActive()) return false;
        float a[3], b[3];
        if (!LockboxPos(team, a) || !LockboxPos(team ^ 1, b)) return false;
        const float da = (a[0]-p[0])*(a[0]-p[0]) + (a[2]-p[2])*(a[2]-p[2]);
        const float db = (b[0]-p[0])*(b[0]-p[0]) + (b[2]-p[2])*(b[2]-p[2]);
        return db < da;   // spawner lies in the other team's half
    }

    void NoteSpawnZoneRelax(bool relax) { g_zone_relax = relax; }

    bool DefenseBonus(int actorSlot, int victimSlot, const float actorPos[3])
    {
        if (!Active() || actorSlot < 0 || actorSlot >= kMaxNetPlayers) return false;
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return false;
        if (victimSlot >= 0 && victimSlot < kMaxNetPlayers
            && NetPlayers::SlotIsFriendly(actorSlot)
                == NetPlayers::SlotIsFriendly(victimSlot)) return false;   // same team
        const int t = NetPlayers::BySlot(actorSlot).team;
        const int need = g_int.need > 0 ? g_int.need : 5;
        if (t < 0 || t > 1 || !LockboxPhase()) return false;
        if (g_int.p[t] >= need || g_int.p[t ^ 1] < need || g_int.st[t ^ 1] >= 3) return false;
        float lb[3];
        if (!actorPos || !LockboxPos(t, lb)) return false;
        const float dx = actorPos[0]-lb[0], dy = actorPos[1]-lb[1], dz = actorPos[2]-lb[2];
        return dx*dx + dy*dy + dz*dz <= 15.0f * 15.0f;   // NET_STAT_INT_* +100 seam
    }

    float TotalSecs() { return g_int_total_s; }
    void SetTotalSecs(float secs) { g_int_total_s = secs > 0.5f ? secs : 4.6f; }

    void ApplyMatchEnd(int winningTeam)
    {
        g_int.ended = 1;
        g_int.win = winningTeam;
        g_ended_sent = 1;
        net::clan::NoteAward("Interrogation", 1);   // ext ach_note(85,1)
        DC::Call<"match-end">(winningTeam);          // winmm match-end seam
    }

    void SpawnLockbox(int team, const float pos[3], float yaw)
    {
        if (team < 0 || team > 1 || !pos) return;
        // native prop-spawn seam; server normally fills box[] + data::Table.
        g_lb_spawned[team] = true;
        g_lb_spawn_pos[team][0] = pos[0];
        g_lb_spawn_pos[team][1] = pos[1];
        g_lb_spawn_pos[team][2] = pos[2];
        g_lb_spawn_yaw[team] = yaw;
    }

    void OpenLockbox(int team)
    {
        if (team < 0 || team > 1) return;
        g_lb_opened[team] = true;
        if (g_int.st[team] < 3) g_int.st[team] = 3;
    }

    bool LockboxOpened(int team) { return team >= 0 && team < 2 && g_lb_opened[team]; }

    void SetLockboxObject(int team, uint64_t obj) { if (team >= 0 && team < 2) g_lb_obj[team] = obj; }
    uint64_t LockboxObject(int team) { return team >= 0 && team < 2 ? g_lb_obj[team] : 0; }
    void SetLockboxSafe(int team, bool safe) { if (team >= 0 && team < 2) g_lb_safe[team] = safe; }
    bool LockboxSafe(int team) { return team >= 0 && team < 2 && g_lb_safe[team]; }

    void SetInputLocked(bool locked) { g_input_locked = locked; }
    bool InputLocked() { return g_input_locked; }

    void Reset()
    {
        g_int = core::ReplyState{};
        g_req_len = 0;
        g_busy.store(0);
        g_have.store(0);
        std::memset(g_req, 0, sizeof g_req);
        std::memset(g_rep, 0, sizeof g_rep);
        g_tok[0] = 0;
        g_gen = 0; g_ask_gen = 0;
        for (auto& e : g_q) e = QEntry{};
        g_qn = 0; g_seq = 0;
        g_run = Run{};
        g_int_hold_frames = 0; g_int_hold_last = 0;
        g_lb_hold_frames = 0; g_lb_hold_last = 0; g_lb_rel_t60 = 0;
        g_lb_holding = 0;
        g_lb_other_ms[0]=0; g_lb_other_ms[1]=0; g_lb_other_slot[0]=0; g_lb_other_slot[1]=0;
        g_target = -1; g_victim_at = 0;
        g_live_frame = 0;
        g_tries = 0; g_fail = 0; g_ended_sent = 0;
        g_inn = News{};
    }

} // namespace net::interrogation
