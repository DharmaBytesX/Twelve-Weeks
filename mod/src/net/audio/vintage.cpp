// ported from tools/ext/vintage.c (Vintage Rifle gunshot). All shot / peer rules live
// in vintage-core.hpp; the engine audio, file, sidecar and replicated-peer seams stay
// here. No new network message, no ext edit, no sidecar writes and no raw detours.

#include "vintage.hpp"

#include "vintage-core.hpp"
#include "vintage-data.hpp"
#include "vintage-pcm.hpp"

#include "boot.hpp"
#include "engine/backpack-prop.hpp"
#include "engine/exe_side.hpp"
#include "engine/pcm.hpp"
#include "engine/ptr.hpp"
#include "log.hpp"
#include "engine/script.hpp"

#include "net/game/player-status.hpp"
#include "net/match/net-player.hpp"
#include "net/protocol/net-protocol.hpp"

#include "sid/sid.hpp"

#include <windows.h>

#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <vector>

namespace net::audio::vintage {

    namespace {

        namespace core = net::audio::vintage::core;

        constexpr StringId64 kVintageSid = SID("rifle-vintage");
        constexpr char kNoPcm[]  = "t2r-no-vintage-p1.txt";
        constexpr char kGains[]  = "t2r-vintage-p1.txt";
        constexpr char kPcmRel[] = "t2r-maps\\part1\\p1-vintage.pcm";
        constexpr uint64_t kSidecarMs = 2000;
        constexpr int kLogCap = 40;

        uint64_t Now() noexcept { return GetTickCount64(); }

        int g_logged = 0;

        bool LogCapped() noexcept
        {
            return g_logged < kLogCap ? (++g_logged, true) : false;
        }

        struct Sidecar {
            const char* name;
            uint64_t    at = 0;
            bool        present = false;
        };

        // The ext's fa_poll presence cache: one file-system check per ~2 s per sidecar.
        bool CachedExists(Sidecar& s) noexcept
        {
            const uint64_t now = Now();
            if (s.at == 0 || now - s.at >= kSidecarMs) {
                s.at = now;
                s.present = engine::exe_side::Exists(s.name);
            }
            return s.present;
        }

        Sidecar g_noPcm{kNoPcm};
        Sidecar g_gains{kGains};

        struct PcmState {
            std::vector<uint8_t> bytes;         // owns the whole file; voices borrow its samples
            core::PcmView        view{};
            int                  state = 0;     // 0 untried, 1 loaded, -1 absent / bad / opted out
        };

        PcmState g_pcm;
        float         g_gainOwn  = core::kDefaultGainOwn;
        float         g_gainOther = core::kDefaultGainOther;
        core::OwnState  g_own;
        core::PeerState g_peers;

        void ReadGains() noexcept
        {
            if (!CachedExists(g_gains))
                return;
            FILE* f = engine::exe_side::Open(kGains, "r");
            if (!f)
                return;
            float own = 0.0f, other = 0.0f;
            if (std::fscanf(f, "%f %f", &own, &other) == 2
                && core::GainValid(own) && core::GainValid(other)) {
                g_gainOwn = own;
                g_gainOther = other;
            }
            std::fclose(f);
        }

        // vp_load(): exactly one attempt. Every failure path leaves state -1, so the
        // stock TLOU2 shot event is used for the rest of the session.
        void Load() noexcept
        {
            if (g_pcm.state != 0)
                return;
            g_pcm.state = -1;
            if (CachedExists(g_noPcm)) {
                if (LogCapped())
                    TO1_LOG("[VINTAGE] %s - the hunting rifle's own shot\n", kNoPcm);
                return;
            }
            ReadGains();

            char path[MAX_PATH];
            if (!engine::exe_side::FullPath(kPcmRel, path, MAX_PATH)) {
                if (LogCapped())
                    TO1_LOG("[VINTAGE] no path for %s - the hunting rifle's own shot\n", kPcmRel);
                return;
            }
            FILE* f = std::fopen(path, "rb");
            if (!f) {
                if (LogCapped())
                    TO1_LOG("[VINTAGE] no %s (Part I pack not downloaded) - the hunting rifle's own shot\n",
                            path);
                return;
            }
            std::fseek(f, 0, SEEK_END);
            const long sz = std::ftell(f);
            std::fseek(f, 0, SEEK_SET);
            if (sz <= 0 || static_cast<size_t>(sz) >= core::kPcmMaxBytes) {
                std::fclose(f);
                if (LogCapped())
                    TO1_LOG("[VINTAGE] %s unreadable (%ld bytes) - the hunting rifle's own shot\n",
                            path, sz);
                return;
            }
            std::vector<uint8_t> bytes(static_cast<size_t>(sz));
            if (std::fread(bytes.data(), 1, bytes.size(), f) != bytes.size()) {
                std::fclose(f);
                if (LogCapped())
                    TO1_LOG("[VINTAGE] %s unreadable (%ld bytes) - the hunting rifle's own shot\n",
                            path, sz);
                return;
            }
            std::fclose(f);

            core::PcmView view;
            if (core::ParsePcm(bytes.data(), bytes.size(), view) != core::PcmStatus::Ok) {
                if (LogCapped())
                    TO1_LOG("[VINTAGE] %s is not a version 1 Vintage sound file - the hunting rifle's own shot\n",
                            path);
                return;
            }
            g_pcm.bytes.swap(bytes);
            g_pcm.view = view;
            g_pcm.state = 1;
            if (LogCapped())
                TO1_LOG("[VINTAGE] Part I hunting rifle gunshot loaded from %s (%u waves, %u Hz, %.1f s; gains own %.2f other %.2f)\n",
                        path, view.count, view.rate,
                        static_cast<double>(view.sampleFrames) / view.rate,
                        static_cast<double>(g_gainOwn), static_cast<double>(g_gainOther));
        }

        const engine::pcm::Sample* Wave(int w, int& n) noexcept
        {
            n = 0;
            if (g_pcm.state != 1 || w < 0 || w >= core::kWaveCount || g_pcm.bytes.empty())
                return nullptr;
            n = static_cast<int>(g_pcm.view.length[w]);
            if (n < 2)
                return nullptr;
            const size_t base = static_cast<size_t>(g_pcm.view.offset[w]) * 2u;
            const size_t len = static_cast<size_t>(n) * sizeof(engine::pcm::Sample);
            if (base > g_pcm.bytes.size() || len > g_pcm.bytes.size() - base)
                return nullptr;
            const engine::pcm::Sample* src =
                reinterpret_cast<const engine::pcm::Sample*>(g_pcm.bytes.data() + base);
            if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(src), len))
                return nullptr;
            return src;
        }

        // vp_stock_shot(): the hunting rifle's own TLOU2 shot event (its bank is loaded:
        // it is a stock gun), used whenever the Part I wave was not loaded.
        bool StockShot(uint64_t ent, bool own) noexcept
        {
            const uint64_t r = DC::Call<"play-sound-at-joint">(
                SID(own ? "sfx-rifle-remington-bolt-player" : "sfx-rifle-remington-bolt-npc"),
                ent, SID("root"), 0ull, 0ull);
            return r != ~0ULL;
        }

        void Shot(bool own, uint64_t ent, int slot) noexcept
        {
            (void)slot;             // only read by the capped debug log below
            bool played = false;
            const char* how = "Part I";
            if (g_pcm.state == 1) {
                int n = 0;
                const engine::pcm::Sample* src = Wave(own ? core::kWaveOwn : core::kWaveOther, n);
                const int rate = static_cast<int>(g_pcm.view.rate);
                if (src && rate > 0) {
                    const float gain = own ? g_gainOwn : g_gainOther;
                    const engine::pcm::Voice v = own
                        // ext vp_play(wave own, positional = 0): a 2D voice. SID("player")
                        // is the joint entity for the fallback below, not a mixer argument.
                        ? engine::pcm::Play(src, n, gain, gain, rate)
                        : engine::pcm::PlayAtEntityRange(src, n, gain, rate, ent,
                                                         core::kShotNearM, core::kShotFarM);
                    played = engine::pcm::Live(v);
                }
            } else {
                played = StockShot(ent, own);
                how = "hunting rifle event";
            }
            if (LogCapped())
                TO1_LOG("[VINTAGE] shot %s (slot %d) -> %s %s\n",
                        own ? "ours" : "puppet", slot, how, played ? "played" : "FAILED");
            (void)played;           // release builds compile TO1_LOG out
            (void)how;
        }

        void OwnTick() noexcept
        {
            const uint64_t wid = engine::backpack_prop::CurrentWeapon();
            int clip = -1;
            if (wid && wid != ~0ULL) {
                const uint64_t r = DC::Call<"get-player-weapon-ammo-in-clip">(wid);
                if (r != ~0ULL && static_cast<uint32_t>(r) <= 500u)
                    clip = static_cast<int>(static_cast<uint32_t>(r));
            }
            if (core::SampleOwn(g_own, wid, clip, kVintageSid).fire)
                Shot(true, SID("player"), -1);
        }

        static_assert(kMaxNetPlayers <= core::kCorePeers,
                      "Vintage peer edge table must cover every net slot");

        void PeerTick() noexcept
        {
            for (int slot = 0; slot < kMaxNetPlayers; ++slot) {
                const NetPlayer& p = NetPlayers::BySlot(slot);
                core::PeerSample s;
                s.present  = p.active && !p.isLocal;
                s.spawned  = p.spawned;
                s.dead     = p.dead;
                s.hasState = p.hasState;
                s.isFiring = p.State().isFiring;
                s.weaponId = p.State().weaponId;
                s.handle   = p.npcSid;
                s.deadHere = net::player_status::PuppetDeadHere(slot);
                const core::PeerShot shot = core::SamplePeer(g_peers, slot, s, kVintageSid);
                if (shot.fire && shot.handle)
                    Shot(false, shot.handle, slot);
            }
        }

    } // namespace

    bool Enabled() noexcept
    {
#if TO1_VINTAGE_BUILT
        return !boot::ExtLoaded() && net::player_status::MatchLive();
#else
        (void)0;
        return false;
#endif
    }

    void Tick()
    {
        if (!Enabled())
            return;
        Load();
        OwnTick();
        PeerTick();
    }

    void Reset() noexcept
    {
        g_own = {};
        g_peers = {};
        g_logged = 0;
    }

} // namespace net::audio::vintage
