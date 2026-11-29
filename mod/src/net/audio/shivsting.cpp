// ported from tools/ext/shiv_sting.c

#include "shivsting.hpp"

#include "alertsting.hpp"
#include "music-hold.hpp"
#include "shivsting-core.hpp"
#include "shivsting-pcm.hpp"

#include "gameplay/stun-lock.hpp"
#include "engine/flag.hpp"
#include "engine/pcm.hpp"

#include "net/game/player-status.hpp"

#include "log.hpp"

#include <windows.h>

#include <cstdint>
#include <random>

namespace net::audio::shivsting {

    namespace {

        struct State {
            engine::pcm::Voice a, b;
            int      cue  = 0;
            uint64_t t0   = 0;
            uint64_t last = 0;
        };
        State g_shs;   // shock sting
        State g_shd;   // struggle drums

        bool Live(const State& s)
        {
            return engine::pcm::Live(s.a) || engine::pcm::Live(s.b);
        }

        void Forget(State& s)
        {
            engine::pcm::Invalidate(s.a);
            engine::pcm::Invalidate(s.b);
            s.a = {};
            s.b = {};
        }

        uint32_t Rand()
        {
            static std::mt19937 rng{ std::random_device{}() };
            return rng();
        }

        int Pick(int k, int& prev)
        {
            return core::Pick(k, Rand(), Rand(), prev);
        }

        void DrumTick()
        {
            if (g_shd.a.slot < 0 && g_shd.b.slot < 0)
                return;
            const core::CueTickDecision d = core::CueTick(Live(g_shd),
                                                          net::player_status::MatchLive());
            if (d.forget) {
                Forget(g_shd);
                return;
            }
            if (d.cut)
                ShivMusicCut(d.fadeMs, "match left the playing state");
        }

        void StingTick()
        {
            if (g_shs.a.slot < 0 && g_shs.b.slot < 0)
                return;
            const core::CueTickDecision d = core::CueTick(Live(g_shs),
                                                          net::player_status::MatchLive());
            if (d.forget) {
                Forget(g_shs);
                return;
            }
            if (d.cut)
                Cut(d.fadeMs, "match left the playing state");
        }

    }

    void ShivMusicStart(const char* name)
    {
        if (engine::flag::Present(core::kNoMusicFlag))
            return;
        const uint64_t now = GetTickCount64();
        const core::MusicStartDecision d = core::MusicStart(
            now, g_shd.last, net::player_status::MatchLive(), Live(g_shd),
            engine::pcm::MusicUserVolume());
        if (d.deduped)
            return;
        if (d.notInPlay) {
            TO1_LOG("[SHIVSTING] %s - music skipped, not in a running match\n",
                    name ? name : "?");
            return;
        }
        g_shd.last = now;

        // The ext cuts the combat music with the game's rogue-player-death playlist and holds it
        // cut through the death screen. music_hold::Play is a sink; the hold state is native,
        // and music_hold_bridge is the single DC adapter.
        const uint64_t previous = music_hold::Current();
        music_hold::Play(core::kMusicPlaylist, "shiv victim: combat music out");
        music_hold::Hold(d.holdUntil);       // g_msHoldUntil == g_msResumeAt
        music_hold::NowatchUntil(d.holdUntil);

        TO1_LOG("[SHIVSTING] %s - combat music cut (was %llx), held %llu ms\n",
                name ? name : "?", static_cast<unsigned long long>(previous),
                static_cast<unsigned long long>(core::kDrumHoldMs));
        if (d.noVolume)
            return;

        if (!pcm::kHaveDrums) {
            TO1_LOG("[SHIVSTING] %s - drums data not built (TO1_SHIV_STING_PCM / private data off)\n",
                    name ? name : "?");
            return;
        }
        if (d.cutOld)
            ShivMusicCut(0, "new move");
        Forget(g_shd);
        static int prev = -1;
        const int pick = Pick(pcm::DrumK(), prev);
        if (pcm::PlayDrums(pick, d.gain, g_shd.a, g_shd.b)) {
            g_shd.cue = pick;
            g_shd.t0 = now;
            TO1_LOG("[SHIVSTING] %s - drums playing (%.2f s, gain %.2f)\n",
                    name ? name : "?",
                    pcm::DrumFrames(pick) / static_cast<double>(pcm::DrumRate()),
                    static_cast<double>(d.gain));
        } else {
            TO1_LOG("[SHIVSTING] %s - drums NOT played (voices busy / mixer off)\n",
                    name ? name : "?");
        }
    }

    void Start(const char* name)
    {
        if (engine::flag::Present(core::kNoStingFlag))
            return;
        const uint64_t now = GetTickCount64();
        // The stealth-notification alert is prominent only for a back shiv on a victim that was
        // NOT stunned (ext: !(g_stun_until && g_t60 < g_stun_until)). Ask the stun lock only for
        // that name, exactly like the ext's short-circuit.
        const bool back = core::Contains(name, core::kAlertNeedle);
        const bool stunned = back && gameplay::stun_lock::Active(now);
        const core::StingStartDecision d = core::StingStart(
            now, g_shs.last, net::player_status::MatchLive(), name, stunned,
            Live(g_shs), engine::pcm::MusicUserVolume());
        if (d.deduped) {
            TO1_LOG("[SHIVSTING] %s ignored - the same move already stung %llu ms ago\n",
                    name ? name : "?", static_cast<unsigned long long>(now - g_shs.last));
            return;
        }
        if (d.notInPlay) {
            TO1_LOG("[SHIVSTING] %s skipped - not in a running match\n", name ? name : "?");
            return;
        }
        g_shs.last = now;

        if (back) {
            if (!stunned)
                net::audio::alertsting::Play(1.0f, "back shiv victim (not stunned)");
            else
                TO1_LOG("[ALERTSTING] back shiv on a stunned victim - none\n");
        }
        // The ext cuts our stun lock the moment the shiv half begins.
        if (d.cutStun)
            gameplay::stun_lock::Cut(now);

        if (!pcm::kHaveSting) {
            TO1_LOG("[SHIVSTING] %s - data not built (TO1_SHIV_STING_PCM / private data off)\n",
                    name ? name : "?");
            return;
        }
        if (d.noVolume) {
            TO1_LOG("[SHIVSTING] %s skipped (options music volume 0)\n", name ? name : "?");
            return;
        }
        if (d.cutOld)
            Cut(0, "new sting");
        Forget(g_shs);

        static int prev = -1;
        const int cue = Pick(pcm::StingK(), prev);
        if (pcm::PlaySting(cue, d.gain, g_shs.a, g_shs.b)) {
            g_shs.cue = cue;
            g_shs.t0 = now;
            TO1_LOG("[SHIVSTING] %s - playing cue %s (%.2f s, gain %.2f)\n",
                    name ? name : "?", pcm::StingName(cue),
                    pcm::StingFrames(cue) / static_cast<double>(pcm::StingRate(cue)),
                    static_cast<double>(d.gain));
        } else {
            TO1_LOG("[SHIVSTING] %s - NOT played (voices busy / mixer off)\n",
                    name ? name : "?");
        }
    }

    void Cut(int fadeMs, const char* why)
    {
        // ext ShivstingCut ducks the drums under the death sting with at least SHD_FADE_MS.
        ShivMusicCut(core::DrumFadeMs(fadeMs), why);
        const bool live = Live(g_shs);
        engine::pcm::Cut(g_shs.a, fadeMs);
        engine::pcm::Cut(g_shs.b, fadeMs);
        if (live)
            TO1_LOG("[SHIVSTING] cut (%s) %llu ms in\n", why ? why : "?",
                    static_cast<unsigned long long>(GetTickCount64() - g_shs.t0));
    }

    void ShivMusicCut(int fadeMs, const char* why)
    {
        const bool live = Live(g_shd);
        engine::pcm::Cut(g_shd.a, fadeMs);
        engine::pcm::Cut(g_shd.b, fadeMs);
        if (live)
            TO1_LOG("[SHIVSTING] drums faded %d ms (%s) %llu ms in\n", fadeMs,
                    why ? why : "?", static_cast<unsigned long long>(GetTickCount64() - g_shd.t0));
        Forget(g_shd);
    }

    int RemainingMs()
    {
        if (!pcm::kHaveSting || !Live(g_shs))
            return 0;
        return core::RemainingMs(GetTickCount64(), g_shs.t0,
                                 pcm::StingFrames(g_shs.cue), pcm::StingRate(g_shs.cue));
    }

    void Tick()
    {
        DrumTick();
        StingTick();
    }

    void Reset()
    {
        Forget(g_shs);
        Forget(g_shd);
        g_shs = {};
        g_shd = {};
    }

} // namespace net::audio::shivsting
