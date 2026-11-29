// ported from tools/ext/immersion.c (SP breath / effort + health screen, stun blur,
// end duck, heartbeat / tinnitus / blast muffle). All rules live in
// immersion-core.hpp / immersion-feel-core.hpp; the engine / audio / net / file
// seams stay here. The near-miss row stays in near-miss.cpp.

#include "immersion.hpp"

#include "immersion-pcm.hpp"

#include "boot.hpp"
#include "crossbow-hud.hpp"
#include "gameplay/stun-lock.hpp"
#include "log.hpp"               // script.hpp's template diagnostics use TO1_LOG
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "engine/local-player.hpp"
#include "engine/object.hpp"
#include "engine/pcm.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "net/game/player-status.hpp"
#include "net/match/net-player.hpp"

#include <windows.h>

#include <cmath>
#include <cstdint>

namespace net::audio::immersion {

    namespace {

        namespace core = net::audio::immersion::core;
        namespace feel = net::audio::immersion::feel;
        namespace sink = net::audio::immersion::pcm;

        core::State      g_breath;
        feel::ScreenState g_screen;
        feel::HeartState  g_heart;
        feel::TinnitusState g_tinnitus;
        feel::MuffleState g_muffle;

        uint64_t s_ownThrowMs = 0;
        uint64_t s_stunStartMs = 0;
        uint64_t s_lastBlastMs = 0;
        int      s_logN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }

        bool LogCap(int cap) noexcept
        {
            return s_logN < cap ? (++s_logN, true) : false;
        }

        // ext's imm_say: local only, say(SID("player"), FNV64(event), 2, 0). The
        // engine answers ~0ULL when the line is refused or the bank is missing;
        // the core's first-accepted / fallback memory consumes only a real answer.
        struct SaySink final : core::Sink {
            bool TrySay(const char* event) noexcept override
            {
                if (!event)
                    return false;
                const uint64_t r = DC::Call<"say">(SID("player"), SID(event), 2, 0);
                return r != ~uint64_t{0};
            }
        } g_saySink;

        // override-render-settings(sid, 0, 0, 0, prio, 0, 1, 0, strength).
        // The call is per-frame; not calling it is an immediate hard clear.
        void ApplyLayer(uint64_t sid, int prio, float strength) noexcept
        {
            if (!(strength > 0.01f))
                return;
            const float v = strength > 1.0f ? 1.0f : strength;
            DC::Call<"override-render-settings">(sid, 0.0f, 0.0f, 0,
                                                 static_cast<uint64_t>(prio),
                                                 0, 1, 0, v);
        }

        void ApplyHealthScreen(const feel::ScreenResult& r) noexcept
        {
            ApplyLayer(SID("*zgame-player-peek-mode*"), 999, r.dark);
            ApplyLayer(SID("*zgame-mp-player-health-02-low*"), 1000, r.low);
            ApplyLayer(SID("*zgame-mp-player-pain-kill*"), 1001, r.pain);
        }

        // ext's imm_rs_call for the stun's two depth-of-field presets.
        void ApplyStunBlur(float env) noexcept
        {
            ApplyLayer(SID("*zgame-player-approach-mortal-state*"), 32766, env);
            ApplyLayer(SID("*zgame-player-damage-punch*"), 32767, 0.6f * env);
        }

        // ext's end-of-match duck: from 0.4 s after winmm's end tick while the
        // end hold runs. The engine drops the per-frame override when calls stop.
        void ApplyEndDuck(uint64_t now) noexcept
        {
            if (!engine::lobby::InMatch() || !engine::lobby::MatchOver()
                || engine::flag::Present("t2r-no-end-duck.txt", 180))
                return;
            uint8_t* lc = engine::lobby::RawObject();
            if (!lc || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(lc) + 0x2ca8, 8))
                return;
            const uint64_t endMs = *reinterpret_cast<const uint64_t*>(lc + 0x2ca8);
            if (endMs == 0 || now < endMs)
                return;
            if (!feel::EndDuckActive(now - endMs))
                return;
            const uint64_t r = DC::Call<"set-per-frame-mixer-override">(
                SID("mix-rl-post-match-ducking"));
            if (LogCap(4))
                TO1_LOG("[IMMERSION] end-of-match duck -> %llx\n",
                        static_cast<unsigned long long>(r));
        }

        bool IsFemale() noexcept
        {
            const NetPlayer* p = NetPlayers::Local();
            const char* look = p ? p->LookOrDefault() : nullptr;
            return look && std::strstr(look, "female") != nullptr;
        }

        bool SprintOn() noexcept
        {
            // The ext used own ground speed because `player-sprinting?` is not a
            // native; this build does have it (melee.cpp uses the same call).
            const uint64_t r = DC::Call<"player-is-sprinting?">(1ull);
            if (r != ~uint64_t{0} && (r & 0xffull))
                return true;
            const NetPlayer* p = NetPlayers::Local();
            return p && p->IsSprinting();
        }

        bool HiddenOn() noexcept
        {
            const uint64_t c = DC::Call<"player-is-crouched?">(uint64_t{0});
            if (c != ~uint64_t{0} && (c & 0xffull))
                return true;
            const uint64_t p = DC::Call<"player-is-prone?">(uint64_t{0});
            return p != ~uint64_t{0} && (p & 0xffull) != 0;
        }

        // Distance from our eye to a blast, in metres. The ext measured from
        // uc4_my_loc() + 0.9 m of eye height; our locator is the same body.
        bool BlastDistance(const float pos[3], float& out) noexcept
        {
            float w[8] = {};
            if (!pos || !engine::object::LocalPlayerWorld(w)
                || !std::isfinite(w[0] + w[1] + w[2]))
                return false;
            const float dx = pos[0] - w[0];
            const float dy = pos[1] - (w[1] + 0.9f);
            const float dz = pos[2] - w[2];
            const float d2 = dx * dx + dy * dy + dz * dz;
            if (!std::isfinite(d2))
                return false;
            out = std::sqrt(d2);
            return true;
        }

        void NoteHeartbeat(uint64_t now, const feel::HeartCue& cue) noexcept
        {
            if (!cue.play)
                return;
            engine::pcm::Voice v;
            const bool ok = sink::PlayHeart(cue.gain, v);
            if (LogCap(12))
                TO1_LOG("[IMMERSION] heartbeat gain %.2f iv %.2f -> %s\n",
                        static_cast<double>(cue.gain),
                        static_cast<double>(cue.intervalSec),
                        !sink::kHave ? "data not built (TO1_SP_HUD_PCM off)"
                                     : ok ? "playing" : "mixer full");
            (void)now;
            (void)ok;
        }

        void NoteTinnitus(uint64_t now) noexcept
        {
            const float offer = feel::TinnitusOffer(g_tinnitus, now, 2.5f);
            if (!(offer > 0.0f))
                return;
            engine::pcm::Voice v;
            const bool ok = sink::PlayTinnitus(feel::kTinnitusPlayGain * offer, v);
            // ext only arms the 4 s cooldown when the mixer accepted the voice.
            if (ok)
                feel::TinnitusPlayed(g_tinnitus, now);
            if (LogCap(12))
                TO1_LOG("[IMMERSION] tinnitus -> %s\n",
                        !sink::kHave ? "data not built (TO1_SP_HUD_PCM off)"
                                     : ok ? "playing" : "mixer full");
        }

    } // namespace

    void NoteThrow(uint64_t nowMs) noexcept
    {
        s_ownThrowMs = nowMs;
    }

    void NoteBlast(int kind, const float pos[3]) noexcept
    {
        if (ExtOwns())
            return;
        float dist = 0.0f;
        if (!BlastDistance(pos, dist) || engine::local_player::Health() <= 0.0f)
            return;
        s_lastBlastMs = ::GetTickCount64();

        // Molotov: camera shake only. No native gsh_add sink is ported, so the
        // amplitude is computed by the pure core and logged, never written to a
        // camera the mod does not own.
        const float shake = feel::BlastShake(dist, kind == 2);
        if (shake > 0.0f && engine::flag::Absent("t2r-no-cam-shake.txt", 180)
            && LogCap(20))
            TO1_LOG("[IMMERSION] blast shake %.2f deg at %.1f m (no native camera sink)\n",
                    static_cast<double>(shake), static_cast<double>(dist));
        if (kind == 2)
            return;

        if (dist <= feel::kTinnitusFarM && engine::flag::Absent("t2r-no-blast-muffle.txt", 180)) {
            feel::MuffleBlast(g_muffle, s_lastBlastMs);
            if (LogCap(20))
                TO1_LOG("[IMMERSION] blast muffle at %.1f m, world ducked for %u ms\n",
                        static_cast<double>(dist),
                        static_cast<unsigned>(feel::kMuffleOnMs));
        }
        if (engine::flag::Absent("t2r-no-tinnitus.txt", 180))
            NoteTinnitus(s_lastBlastMs);
    }

    void Tick(uint64_t now)
    {
        if (ExtOwns())
            return;

        const bool inMatch = engine::lobby::InMatch();
        ApplyEndDuck(now);

        const bool downed = net::player_status::LocalDowned()
                         || net::player_status::LocalDownState() == 1;
        const bool dead = !net::player_status::LocalAlive()
                       || net::player_status::LocalDownState() == 2;
        const bool paired = net::player_status::LocalInPairedMove();
        const bool stunned = gameplay::stun_lock::Active(now);
        const bool live = inMatch && !downed && !dead && !paired && !stunned;

        // ---- health screen (always stepped so the fade-out / hard-clear are exact)
        feel::ScreenInput si;
        si.dt = static_cast<float>(engine::frame::DeltaMs()) * 0.001f;
        si.live = live;
        si.inMatch = inMatch;
        si.optOut = engine::flag::Present("t2r-no-health-screen.txt", 180);
        si.downed = downed;
        si.dead = dead;
        si.crossbow = net::audio::crossbow_hud::Active();
        si.hp = engine::local_player::Health();
        si.maxHp = 100.0f;
        ApplyHealthScreen(feel::StepScreen(g_screen, si));

        // ---- stun blur: rising edge starts the 3.5 s envelope; no call clears it.
        const uint64_t until = gameplay::stun_lock::Until();
        if (stunned && until > gameplay::stun_lock::kTotalMs) {
            const uint64_t start = until - gameplay::stun_lock::kTotalMs;
            if (s_stunStartMs != start)
                s_stunStartMs = start;
        } else {
            s_stunStartMs = 0;
        }
        if (s_stunStartMs != 0 && inMatch && !downed && !dead && !paired
            && engine::flag::Absent("t2r-no-stun-blur.txt", 180)) {
            const float elapsed = static_cast<float>(now - s_stunStartMs) * 0.001f;
            const float env = feel::StunBlur(elapsed, gameplay::stun_lock::kStunSeconds);
            ApplyStunBlur(env);
        }

        // ---- stunned / blast world muffle: set-per-frame snapshot inside the window.
        const bool muffleWindow = feel::MuffleActive(g_muffle, now) || stunned;
        if (muffleWindow && live
            && engine::flag::Absent("t2r-no-blast-muffle.txt", 180)) {
            const uint64_t r = DC::Call<"set-per-frame-mixer-override">(
                SID("mix-tut-slowdown"));
            (void)r;
        }

        // ---- heartbeat: driven by the same low-health latch the wounded breath uses.
        const float mx = si.maxHp > 10.0f ? si.maxHp : 100.0f;
        const bool lowHp = live && si.hp > 0.0f && si.hp <= mx * 0.30f;
        NoteHeartbeat(now, feel::StepHeart(g_heart, now, si.hp, mx, lowHp,
                                           engine::flag::Absent("t2r-no-heartbeat.txt", 180)));

        // ---- breath / effort voice at the ext's 100 ms poll.
        core::Inputs in;
        in.nowMs = now;
        in.live = live;
        in.sprinting = SprintOn();
        in.hp = si.hp;
        in.maxHp = mx;
        float w[8] = {};
        if (engine::object::LocalPlayerWorld(w)
            && std::isfinite(w[0] + w[2])) {
            in.havePos = true;
            in.x = w[0];
            in.z = w[2];
        }
        in.hidden = HiddenOn();
        in.ownThrowMs = s_ownThrowMs;
        in.female = IsFemale();
        in.enabled[core::kSprint] = engine::flag::Absent(core::kSwitch[core::kSprint], 180);
        in.enabled[core::kWound]  = engine::flag::Absent(core::kSwitch[core::kWound], 180);
        in.enabled[core::kHeal]   = engine::flag::Absent(core::kSwitch[core::kHeal], 180);
        in.enabled[core::kStealth] = engine::flag::Absent(core::kSwitch[core::kStealth], 180);
        in.enabled[core::kThrow]  = engine::flag::Absent(core::kSwitch[core::kThrow], 180);
        in.enabled[core::kHeart]  = engine::flag::Absent(core::kSwitch[core::kHeart], 180);
        if (core::Poll(g_breath, in, g_saySink) && LogCap(24))
            TO1_LOG("[IMMERSION] effort voice played\n");
    }

    void Reset()
    {
        core::Reset(g_breath);
        g_screen = feel::ScreenState{};
        g_heart = feel::HeartState{};
        g_tinnitus = feel::TinnitusState{};
        g_muffle = feel::MuffleState{};
        s_ownThrowMs = 0;
        s_stunStartMs = 0;
        s_lastBlastMs = 0;
    }

} // namespace net::audio::immersion
