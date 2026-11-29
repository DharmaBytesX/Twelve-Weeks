// Native port of tools/ext/clanperk.c: the clan surplus that helps a struggling
// player. The daemon's 0xE1 tail is parsed by clanperk-core.hpp into
// net::clan::State::perks; this owner supplies the engine seams (inventory,
// ammo, widgets via clancard, stinger) and books each use on the report state.
//
// Not ported (no native producer / asset in this tree):
//   - the sprint meter itself: NoteExhausted() is public for a future owner;
//   - the private perkvoice.pcm / perkvoice.h, so the member voice line is
//     skipped, exactly as ext cp_voice_tick skips an unreadable wave;
//   - the gear-up lsPerk row: GearUpLine() returns the text for a future owner.

#include "clanperk.hpp"
#include "clancard.hpp"

#include "log.hpp"          // TO1_LOG / SID / AUDIO must precede engine/script.hpp
#include "boot.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "engine/locale.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "gameplay/loadout/purchase.hpp"
#include "gameplay/loadout/weapons.hpp"
#include "net/base/net-common.hpp"
#include "net/match/downed-state.hpp"
#include "net/match/match.hpp"
#include "net/match/match-liveness.hpp"
#include "net/match/net-player.hpp"
#include "net/online/clan-state.hpp"
#include "net/online/net-session.hpp"
#include "net/ui/net-gui2.hpp"
#include "net/ui/notify.hpp"

#include <windows.h>

#include <cstdio>
#include <cstring>

namespace net::clan::perk {

    namespace {

        using namespace core;

        // ext t2r-ext.c's ING_* / the Fortitude II starting kit SID.
        constexpr uint64_t kKit    = 0xa4311670996f650aULL;
        constexpr uint64_t kRag    = 0x89f6d11960ff6cc1ULL;
        constexpr uint64_t kAlcohol= 0xca07f03594c3d15dULL;
        constexpr uint64_t kDcFail = static_cast<uint64_t>(-1);

        struct Runtime {
            int spawns = 0, bad = 0, armed = 1;
            uint64_t lastSpawnMs = 0, grantMs = 0;
            uint64_t voiceMs = 0, voiceAt = 0;
            int  voicePerk = -1, voiceLog = 0;
            bool voiceFemale = false;
            char gear[220]{};
        } g;

        bool Enabled() { return engine::flag::Absent("t2r-no-clan-perks.txt"); }
        bool VoiceEnabled() { return engine::flag::Absent("t2r-no-clan-perk-voice.txt"); }

        uint64_t Qty(uint64_t sid)
        {
            // ~0 means "this inventory item is not readable" (an older build or a
            // missing definition); callers must not mistake it for a huge stack.
            return DC::Call_V2<"player-inventory-get-item-quantity">(sid);
        }

        void Add(uint64_t sid, uint64_t n)
        {
            DC::Call_V2<"player-inventory-add-item-quantity">(sid, n, 0);
        }

        // ext cp_team_gap(): LobbyObj -> the game's two reinforcement-count
        // functions (exe+0x4C120 / +0x4C150), 0 when either answer is unusable.
        int TeamGap()
        {
            uint8_t* lo = engine::lobby::Object();
            if (!lo)
                return 0;
            static auto allies  = GameFn<int(__fastcall*)(uint8_t*)>(0x4C120);
            static auto enemies = GameFn<int(__fastcall*)(uint8_t*)>(0x4C150);
            const int al = allies(lo), en = enemies(lo);
            if (al < 0 || al >= 250 || en < 0 || en >= 250)
                return 0;
            return en - al;
        }

        void Announce(const core::Perk& p, int i)
        {
            static const int kKind[kN] = {
                net::notify::NTF_HEAL, net::notify::NTF_CRAFT, net::notify::NTF_CRAFT,
                net::notify::NTF_MOVE, net::notify::NTF_HEAL
            };
            const uint64_t now = GetTickCount64();
            char text[160];
            core::CardText(text, sizeof text, p.name, p.cat, p.female,
                           engine::locale::IsPolish());

            card::core::Card cc;
            cc.kind = card::core::kPerk;
            cc.expr = card::core::kHappy;
            cc.look = p.look;
            cc.female = p.female;
            cc.role = p.role;
            cc.icon = p.cat;
            cc.secs = 4.2f;
            std::snprintf(cc.name, sizeof cc.name, "%s", p.name);
            std::snprintf(cc.pic, sizeof cc.pic, "%s", p.pic);
            std::snprintf(cc.line, sizeof cc.line, "%s", text);

            const bool spawnMoment = g.lastSpawnMs && now - g.lastSpawnMs < 6000;
            const int r = card::Show(cc, spawnMoment);
            if (r == 2) {
                TO1_LOG("[PERK] \"%s\" - not at a spawn, no pop (perk %d)\n", text, i);
                return;
            }
            if (r == 1) {
                TO1_LOG("[PERK] card queued \"%s\" (perk %d, head %d, role %d)\n",
                        text, i, p.look, p.role);
                return;                     // stinger + voice start with the slide-in
            }
            // r == 0: no widget in this GUI pak, use the styled toast. The ext's
            // legacy msg_hook plain line has no native producer in this port.
            if (i >= 0 && i < kN)
                net::notify::Push(kKind[i], text, 4.2f);
            CardStarted(i, p.female != 0);
            TO1_LOG("[PERK] toast \"%s\" (perk %d, head %d, role %d)\n",
                    text, i, p.look, p.role);
        }

        void Use(const core::Perk& p, int i, const char* what)
        {
            net::clan::NotePerkUse(p.cat);
            TO1_LOG("[PERK] use %s #%d of %d - %s\n", what,
                    net::clan::PerkUse(p.cat), p.cap, p.name);
            Announce(p, i);
        }

        void GiveMedkit(const core::Perk& p)
        {
            const uint64_t have = Qty(kKit);
            if (have == kDcFail)
                return;
            Add(kKit, 1);
            if (Qty(kKit) > have)
                Use(p, kMedkit, "medkit");
            else
                TO1_LOG("[PERK] medkit add did not take (carrying %llu)\n",
                        static_cast<unsigned long long>(Qty(kKit)));
        }

        void GiveParts(const core::Perk& p)
        {
            const uint64_t r0 = Qty(kRag), a0 = Qty(kAlcohol);
            Add(kRag, 4);
            Add(kAlcohol, 4);
            if (Qty(kRag) > r0 || Qty(kAlcohol) > a0)
                Use(p, kParts, "crafting set (rag + alcohol)");
            else
                TO1_LOG("[PERK] crafting set add did not take\n");
        }

        void GiveClip(const core::Perk& p, StringId64 gun, int have, int extra)
        {
            DC::Call<"set-total-ammo">(gun, static_cast<uint64_t>(have + extra));
            TO1_LOG("[PERK] clip reserve %d -> %d\n", have,
                    static_cast<int>(DC::Call<"get-total-ammo">(gun)));
            Use(p, kClip, "spare clip");
        }

    } // namespace

    void Tick(uint64_t)
    {
        if (g.voicePerk < 0 || !g.voiceAt || GetTickCount64() < g.voiceAt)
            return;
        const int i = g.voicePerk;
        g.voicePerk = -1;
        g.voiceAt = 0;
        const uint64_t now = GetTickCount64();
        // The private perkvoice.pcm waves are not in this tree. Keep the ext's
        // 20 s gate and its skip reasons, but emit no PCM when the wave is absent.
        if (!VoiceEnabled() || net::match::downed::IsDown()
            || !core::VoiceDue(now, g.voiceMs)) {
            if (g.voiceLog++ < 6)
                TO1_LOG("[PERK] voice line skipped (%s)\n",
                        !VoiceEnabled() ? "switch"
                        : net::match::downed::IsDown() ? "downed" : "20 s gap");
            return;
        }
        if (!net::clan::HaveState() || net::clan::Get().fac < 1
            || net::clan::Get().fac > 2)
            return;
        TO1_LOG("[PERK] voice line for perk %d (%s) inert: perkvoice.pcm absent\n",
                i, g.voiceFemale ? "woman" : "man");
        g.voiceMs = now;                    // one attempt per 20 s, like the ext
    }

    void OnSpawn()
    {
        const uint64_t now = GetTickCount64();
        if (!net::match::liveness::Live())
            return;
        if (g.lastSpawnMs && now - g.lastSpawnMs < 3000) {
            TO1_LOG("[PERK] same life (a mid-match loadout respawn) - not counted again\n");
            return;
        }
        g.lastSpawnMs = now;
        const int n = ++g.spawns;
        if (!Enabled())
            return;
        const core::State& s = net::clan::Perks();
        if (!s.n)
            return;
        const int gap = TeamGap();
        const int why = core::Struggling(g.bad, gap, s.streak, n);
        if (!why)
            return;
        if (!core::GrantDue(g.armed, now, g.grantMs))
            return;

        unsigned ok = 0;
        const uint64_t kit = Qty(kKit);
        if (kit != kDcFail && kit < 2)
            ok |= 1u << kMedkit;

        StringId64 gun = 0;
        int mag = 0, have = 0, extra = 0;
        gun = net::gui2::PrimaryWeaponSid();
        if (gun) {
            mag = net::gui2::PrimaryWeaponStartingAmmo();
            const uint64_t cur = DC::Call<"get-total-ammo">(gun);
            if (cur != kDcFail && cur < 0x7fffffffu)
                have = static_cast<int>(cur);
            extra = core::ClipExtra(mag, have, gameplay::purchase::ReserveCap(gun));
            if (extra > 0)
                ok |= 1u << kClip;
        }
        ok |= 1u << kParts;

        int used[kN];
        for (int i = 0; i < kN; ++i)
            used[i] = net::clan::PerkUse(i + 1);
        const int pick = core::PickItem(s, used, ok);
        if (pick < 0)
            return;
        g.armed = 0;
        g.grantMs = now;
        TO1_LOG("[PERK] HELP ARRIVES (reason %d) - perk %d from %s\n", why, pick,
                s.p[pick].name);
        if (pick == kMedkit)
            GiveMedkit(s.p[pick]);
        else if (pick == kParts)
            GiveParts(s.p[pick]);
        else
            GiveClip(s.p[pick], gun, have, extra);
    }

    void NoteDown(uint8_t downer, uint8_t victim)
    {
        const int me = net::session::MySlot();
        if (me >= 0 && static_cast<int>(victim) == me) {
            if (g.bad < 99)
                ++g.bad;
            return;
        }
        if (me >= 0 && static_cast<int>(downer) == me
            && victim < static_cast<uint8_t>(kMaxNetPlayers)
            && !NetPlayers::SlotIsFriendly(victim)) {
            g.bad = 0;
            g.armed = 1;
        }
    }

    void NoteExhausted()
    {
        if (!net::match::liveness::Live() || !Enabled())
            return;
        const core::Perk& p = net::clan::Perks().p[kStamina];
        if (!p.cat || net::clan::PerkUse(p.cat) >= p.cap)
            return;
        Use(p, kStamina, "sprint recovery");
    }

    float BleedMultiplier()
    {
        if (!net::match::liveness::Live() || !Enabled())
            return 1.0f;
        const core::Perk& p = net::clan::Perks().p[kBleed];
        if (!p.cat || net::clan::PerkUse(p.cat) >= p.cap)
            return 1.0f;
        Use(p, kBleed, "bleed-out time x1.25");
        return core::kBleedMul;
    }

    void CardStarted(int perk, bool female)
    {
        if (perk < 0 || perk >= kN)
            return;
        AUDIO::PLAY_SOUND(SID("sfx-hud-rl-challenge-new-unlock"));
        g.voicePerk = perk;
        g.voiceFemale = female;
        g.voiceAt = GetTickCount64() + 500;
    }

    const char* GearUpLine()
    {
        g.gear[0] = 0;
        if (!Enabled() || !net::clan::HaveState())
            return g.gear;
        const core::State& s = net::clan::Perks();
        if (!s.n)
            return g.gear;
        char sum[170];
        core::Summary(sum, sizeof sum, s, engine::locale::IsPolish());
        std::snprintf(g.gear, sizeof g.gear, "%s %s",
                      engine::locale::IsPolish() ? "TWOJ KLAN WYSLAL:" : "YOUR CLAN SENT:",
                      sum);
        return g.gear;
    }

    void Reset()
    {
        g = Runtime{};
    }

} // namespace net::clan::perk
