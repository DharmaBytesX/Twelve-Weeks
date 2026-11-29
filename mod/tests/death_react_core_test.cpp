// Standalone pure-rule tests for net/match/death-react-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/match
//     mod/tests/death_react_core_test.cpp -o /tmp/opencode/death_react_core_test
//     && /tmp/opencode/death_react_core_test

#include "death-react-core.hpp"

#include <cassert>
#include <cmath>
#include <cstring>

using namespace net::match::death_react::core;

namespace {

    void TestConstants()
    {
        assert(DR_DOWNED == 1 && DR_SNIPER == 2 && DR_FLAME == 3);
        assert(DR_WC_NONE == 0 && DR_WC_BULLET == 1 && DR_WC_SHOTGUN == 2);
        assert(DR_WC_ARROW == 3 && DR_WC_SNIPER == 4 && DR_WC_FLAME == 5);
        assert(DR_WC_MOLO == 6);
        assert(kFamilyNpc == 0 && kFamilyEllie == 1);
        assert(kKindCount == 3 && kDirCount == 4 && kMsgLen == 5);
        assert(kDedupeMs == 6000);
        assert(kBlend == 0.12f && kReleaseBefore == 0.10f && kReleaseMinSec == 0.10f);
        assert(kPreHoldFrames == 12 && kMaxReapplies == 8 && kReapplyMs == 250);
        assert(kHoldEndFrames == 90 && kReapplyBlend == 0.05f);
        assert(kMinClipSec == 0.2f && kReapplyPhase == 0.001f);
        assert(kReapplyAfterSec == 0.15f && kReapplyEndMarginSec == 0.25f);
        assert(kFailAfterClipSec == 1.5f);
        assert(std::strcmp(DirName(0), "front") == 0);
        assert(std::strcmp(DirName(3), "right") == 0);
        assert(DirName(-1) == nullptr && DirName(4) == nullptr);
        assert(std::strcmp(KindName(DR_FLAME), "flame") == 0);
        assert(std::strcmp(WeaponClassName(DR_WC_MOLO), "molotov") == 0);
        assert(std::strcmp(WeaponClassName(DR_WC_NONE), "none") == 0);
    }

    void TestWeaponClasses()
    {
        assert(ClassifyWeapon(0, false, false) == DR_WC_NONE);
        assert(ClassifyWeapon(~0ULL, false, false) == DR_WC_NONE);
        assert(ClassifyWeapon(Hash("bare-hands"), false, false) == DR_WC_NONE);

        assert(ClassifyWeapon(Hash("rifle-vepr"), false, false) == DR_WC_BULLET);
        assert(ClassifyWeapon(HashSupp("rifle-vepr"), false, false) == DR_WC_BULLET);
        assert(ClassifyWeapon(Hash("pistol-glock"), false, false) == DR_WC_BULLET);
        assert(ClassifyWeapon(HashSupp("rifle-frontier"), false, false) == DR_WC_BULLET);

        assert(ClassifyWeapon(Hash("shotgun-remington-pump"), false, false) == DR_WC_SHOTGUN);
        assert(ClassifyWeapon(Hash("shotgun-shorty"), false, false) == DR_WC_SHOTGUN);
        assert(ClassifyWeapon(HashSupp("shotgun-tactical"), false, false) == DR_WC_SHOTGUN);
        assert(ClassifyWeapon(Hash("shotgun-dragon"), false, false) == DR_WC_SHOTGUN);
        assert(BaseWeapon(Hash("shotgun-dragon")) == Hash("shotgun-baserri-over-under"));

        assert(ClassifyWeapon(Hash("bow-ellie"), false, false) == DR_WC_ARROW);
        assert(ClassifyWeapon(Hash("crossbow"), false, false) == DR_WC_ARROW);

        assert(ClassifyWeapon(Hash("rifle-milsniper"), false, false) == DR_WC_SNIPER);
        assert(ClassifyWeapon(kSniper, false, false) == DR_WC_SNIPER);

        assert(ClassifyWeapon(Hash("flamethrower"), false, false) == DR_WC_FLAME);
        assert(ClassifyWeapon(Hash("anything"), true, false) == DR_WC_FLAME);
        assert(ClassifyWeapon(Hash("anything"), true, true) == DR_WC_FLAME);

        assert(ClassifyWeapon(kMolotov, false, false) == DR_WC_MOLO);
        assert(ClassifyWeapon(Hash("anything"), false, true) == DR_WC_MOLO);

        // ext G[]: every listed gun normalizes to a non-none class.
        const uint64_t guns[] = {
            Hash("rifle-vepr"), Hash("rifle-remington-bolt"), Hash("rifle-mpx5"),
            Hash("rifle-m14-semi"), Hash("rifle-burst"), Hash("shotgun-remington-pump"),
            Hash("shotgun-baserri-over-under"), Hash("shotgun-tactical"),
            Hash("bow-ellie"), Hash("crossbow"), Hash("pistol-beretta"),
            Hash("pistol-glock"), Hash("pistol-revolver-taurus"),
            Hash("pistol-cz75-enforcer"), Hash("rifle-galil"), Hash("pistol-xcaliber"),
            Hash("pistol-el-diablo"), Hash("shotgun-shorty"), Hash("rifle-frontier"),
            Hash("rifle-milsniper"), Hash("pistol-snubby"),
            Hash("rifle-assault-firefly-ellie-player"), Hash("bow-explosive"),
            Hash("flamethrower"), Hash("rifle-vintage"), Hash("t2r-launcher"),
        };
        for (uint64_t w : guns) {
            assert(BaseWeaponIsGun(w));
            assert(ClassifyWeapon(w, false, false) != DR_WC_NONE);
            assert(ClassifyWeapon(HashSupp("rifle-vepr"), false, false) == DR_WC_BULLET);
        }
        assert(!BaseWeaponIsGun(Hash("not-a-registered-gun")));
        assert(BaseWeapon(HashSupp("rifle-vepr")) == Hash("rifle-vepr"));
        assert(HashSupp("rifle-vepr") != Hash("rifle-vepr"));
    }

    void TestDirection()
    {
        float body[16] = {};
        float attacker[16] = {};
        body[7] = 1.0f;                    // identity: forward +z
        attacker[2] = 10.0f;
        assert(DirectionFrom(body, attacker) == 0);
        attacker[2] = -10.0f;
        assert(DirectionFrom(body, attacker) == 1);
        attacker[2] = 0.0f;
        attacker[0] = 10.0f;
        assert(DirectionFrom(body, attacker) == 2);   // their left
        attacker[0] = -10.0f;
        assert(DirectionFrom(body, attacker) == 3);   // their right

        // Face +x (yaw 90 degrees): fx = sin(yaw), fz = cos(yaw).
        constexpr float kHalf = 0.70710678f;
        body[5] = kHalf;
        body[7] = kHalf;
        attacker[0] = 10.0f; attacker[2] = 0.0f;
        assert(DirectionFrom(body, attacker) == 0);
        attacker[0] = 0.0f; attacker[2] = 10.0f;
        assert(DirectionFrom(body, attacker) == 3);   // -z is their right
        attacker[0] = 0.0f; attacker[2] = -10.0f;
        assert(DirectionFrom(body, attacker) == 2);   // +z is their left

        // 45 degrees: the four quadrants and the forward diagonal boundary.
        const float q = std::sin(22.5f * 3.14159265f / 180.0f);
        const float w = std::cos(22.5f * 3.14159265f / 180.0f);
        body[5] = q; body[7] = w;
        const float fx = 2.0f * w * q;
        const float fz = 1.0f - 2.0f * q * q;
        attacker[0] = fx * 10.0f; attacker[2] = fz * 10.0f;
        assert(DirectionFrom(body, attacker) == 0);
        attacker[0] = -fx * 10.0f; attacker[2] = -fz * 10.0f;
        assert(DirectionFrom(body, attacker) == 1);
        attacker[0] = fz * 10.0f; attacker[2] = -fx * 10.0f;
        assert(DirectionFrom(body, attacker) == 2);
        attacker[0] = -fz * 10.0f; attacker[2] = fx * 10.0f;
        assert(DirectionFrom(body, attacker) == 3);
        attacker[0] = (fx + fz) * 10.0f; attacker[2] = (fz - fx) * 10.0f;
        assert(DirectionFrom(body, attacker) == 0);

        assert(DirectionFrom(nullptr, attacker) == 0);
        assert(DirectionFrom(body, nullptr) == 0);
        body[4] = std::nanf("");
        assert(DirectionFrom(body, attacker) == 0);
        body[4] = 0.0f;
        attacker[0] = std::nanf("");
        assert(DirectionFrom(body, attacker) == 0);
    }

    void TestGates()
    {
        // Downed: any real shot (sniper included), never bare hands or flame.
        for (uint8_t wc = DR_WC_BULLET; wc <= DR_WC_MOLO; ++wc) {
            if (wc == DR_WC_FLAME) continue;
            assert(TriggerAllowed(DR_DOWNED, wc, true, false, true, false));
        }
        assert(!TriggerAllowed(DR_DOWNED, DR_WC_NONE, true, false, true, false));
        assert(!TriggerAllowed(DR_DOWNED, DR_WC_FLAME, true, false, true, false));
        assert(!TriggerAllowed(DR_DOWNED, DR_WC_BULLET, true, false, false, false));
        assert(!TriggerAllowed(DR_DOWNED, DR_WC_BULLET, false, false, true, false));
        assert(!TriggerAllowed(DR_DOWNED, DR_WC_BULLET, true, true, true, false));

        // Standing sniper kill: only the sniper class.
        assert(TriggerAllowed(DR_SNIPER, DR_WC_SNIPER, true, false, true, false));
        assert(!TriggerAllowed(DR_SNIPER, DR_WC_BULLET, true, false, true, false));
        assert(!TriggerAllowed(DR_SNIPER, DR_WC_SNIPER, true, false, false, false));
        assert(!TriggerAllowed(DR_SNIPER, DR_WC_SNIPER, false, false, true, false));
        assert(!TriggerAllowed(DR_SNIPER, DR_WC_SNIPER, true, true, true, false));

        // Burn: molotov is on by default, flamethrower follows the opt-in,
        // t2r-no-burn-death.txt suppresses both, prone molotov is suppressed.
        assert(TriggerAllowed(DR_FLAME, DR_WC_MOLO, true, false, false, false));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_FLAME, true, false, false, false));
        assert(TriggerAllowed(DR_FLAME, DR_WC_FLAME, true, false, true, false));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_MOLO, true, false, true, true));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_FLAME, true, false, true, true));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_BULLET, true, false, true, false));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_MOLO, false, false, false, false));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_MOLO, true, true, false, false));
        assert(!TriggerAllowed(DR_FLAME, DR_WC_MOLO, true, false, false, false, true));
        assert(TriggerAllowed(DR_FLAME, DR_WC_FLAME, true, false, true, false, true));
        assert(TriggerAllowed(DR_DOWNED, DR_WC_MOLO, true, false, true, false, true));
        assert(!TriggerAllowed(0, DR_WC_BULLET, true, false, true, false));
        assert(!TriggerAllowed(4, DR_WC_BULLET, true, false, true, false));
    }

    void TestClipTable()
    {
        static const char* const expected[2][3][4] = {
            {
                { "npc-m-death-ground-lt", "npc-m-death-ground-rt",
                  "npc-m-death-ground-lt", "npc-m-death-ground-rt" },
                { "npc-m-death-explosion-fw-a", "npc-m-death-explosion-bw-a",
                  "npc-m-death-explosion-lt-a", "npc-m-death-explosion-rt-a" },
                { "npc-bow-cover-low-l-hunker-idle", "npc-bow-cover-stand-r-hunker-idle",
                  "npc-bow-cover-low-r-hunker-idle", "npc-bow-cover-stand-l-hunker-idle" },
            },
            {
                { "ellie-death-prone-left", "ellie-death-prone-right",
                  "ellie-death-prone-left", "ellie-death-prone-right" },
                { "ellie-death-idle-explosion-fw", "ellie-death-idle-explosion-bw",
                  "ellie-death-idle-explosion-90l", "ellie-death-idle-explosion-90r" },
                { "ellie-death-fire-fw", "ellie-death-fire-bw",
                  "ellie-death-fire-90l", "ellie-death-fire-90r" },
            },
        };
        for (int fam = 0; fam < 2; ++fam) {
            for (int kind = DR_DOWNED; kind <= DR_FLAME; ++kind) {
                for (int dir = 0; dir < kDirCount; ++dir) {
                    assert(std::strcmp(ClipName(fam, kind, dir),
                                       expected[fam][kind - DR_DOWNED][dir]) == 0);
                }
            }
        }
        assert(ClipName(-1, DR_DOWNED, 0) == nullptr);
        assert(ClipName(2, DR_DOWNED, 0) == nullptr);
        assert(ClipName(0, 0, 0) == nullptr);
        assert(ClipName(0, 4, 0) == nullptr);
        assert(ClipName(0, DR_DOWNED, -1) == nullptr);
        assert(ClipName(0, DR_DOWNED, 4) == nullptr);

        static const char* const prone[4] = {
            "ellie-death-fire-fw-prone", "ellie-death-fire-bw-prone",
            "ellie-death-fire-fw-prone", "ellie-death-fire-90r-prone",
        };
        for (int dir = 0; dir < kDirCount; ++dir)
            assert(std::strcmp(FlameProneClip(dir), prone[dir]) == 0);
        assert(FlameProneClip(-1) == nullptr && FlameProneClip(4) == nullptr);
    }

    struct Len {
        const char* loaded = nullptr;
        float duration = 1.0f;
        float operator()(const char* name) const
        {
            return loaded && std::strcmp(name, loaded) == 0 ? duration : 0.0f;
        }
    };

    void TestPickClip()
    {
        float dur = 0.0f;
        int fam = -1;
        const char* npc = ClipName(kFamilyNpc, DR_SNIPER, 1);

        assert(std::strcmp(PickClip(kFamilyNpc, DR_SNIPER, 1, false,
                                    Len{npc, 1.0f}, &dur, &fam), npc) == 0);
        assert(dur == 1.0f && fam == kFamilyNpc);

        const char* ellie = ClipName(kFamilyEllie, DR_SNIPER, 1);
        dur = 0.0f; fam = -1;
        assert(std::strcmp(PickClip(kFamilyNpc, DR_SNIPER, 1, false,
                                    Len{ellie, 0.5f}, &dur, &fam), ellie) == 0);
        assert(dur == 0.5f && fam == kFamilyEllie);

        dur = 0.0f; fam = -1;
        assert(std::strcmp(PickClip(kFamilyEllie, DR_SNIPER, 1, false,
                                    Len{ellie, 0.4f}, &dur, &fam), ellie) == 0);
        assert(dur == 0.4f && fam == kFamilyEllie);

        assert(PickClip(kFamilyNpc, DR_SNIPER, 1, false,
                        Len{npc, kMinClipSec}) == nullptr);     // strict > gate
        assert(PickClip(kFamilyNpc, DR_SNIPER, 1, false,
                        Len{nullptr, 1.0f}) == nullptr);
        assert(PickClip(kFamilyNpc, 0, 0, false, Len{npc, 1.0f}) == nullptr);
        assert(PickClip(kFamilyNpc, DR_DOWNED, 4, false, Len{npc, 1.0f}) == nullptr);

        // Prone flame: Ellie prone row first, then the NPC ground clip.
        dur = 0.0f; fam = -1;
        const char* prone2 = FlameProneClip(2);
        assert(std::strcmp(PickClip(kFamilyNpc, DR_FLAME, 2, true,
                                    Len{prone2, 2.0f}, &dur, &fam), prone2) == 0);
        assert(dur == 2.0f && fam == kFamilyEllie);

        const char* ground2 = ClipName(kFamilyNpc, DR_DOWNED, 2);
        dur = 0.0f; fam = -1;
        assert(std::strcmp(PickClip(kFamilyNpc, DR_FLAME, 2, true,
                                    Len{ground2, 3.0f}, &dur, &fam), ground2) == 0);
        assert(dur == 3.0f && fam == kFamilyNpc);
        assert(PickClip(kFamilyNpc, DR_FLAME, 2, true,
                        Len{nullptr, 1.0f}) == nullptr);
    }

    void TestWireAndDedupe()
    {
        uint8_t wire[kMsgLen] = {};
        Announcement a{DR_FLAME, 2, DR_WC_MOLO, 7, 1};
        BuildAnnouncement(wire, a);
        assert(wire[0] == DR_FLAME && wire[1] == 2 && wire[2] == DR_WC_MOLO);
        assert(wire[3] == 7 && wire[4] == 1);

        Announcement decoded{};
        assert(DecodeAnnouncement(wire, sizeof wire, decoded));
        assert(decoded.kind == a.kind && decoded.dir == a.dir && decoded.wc == a.wc);
        assert(decoded.epoch == a.epoch && decoded.prone == a.prone);

        assert(DecodeAnnouncement(wire, 4, decoded) && decoded.prone == 0);
        assert(!DecodeAnnouncement(wire, 3, decoded));
        assert(!DecodeAnnouncement(nullptr, sizeof wire, decoded));
        Announcement bad = a; bad.kind = 0;
        BuildAnnouncement(wire, bad);
        assert(!DecodeAnnouncement(wire, sizeof wire, decoded));
        bad = a; bad.kind = 4;
        BuildAnnouncement(wire, bad);
        assert(!DecodeAnnouncement(wire, sizeof wire, decoded));
        bad = a; bad.dir = 4;
        BuildAnnouncement(wire, bad);
        assert(!DecodeAnnouncement(wire, sizeof wire, decoded));

        BuildAnnouncement(wire, a);
        Received prev{};
        assert(ShouldAccept(prev, a, 1000));
        NoteAccepted(prev, a, 1000);
        assert(prev.ms == 1000 && prev.msg.epoch == 7 && prev.msg.prone == 1);
        assert(!ShouldAccept(prev, a, 1000 + kDedupeMs - 1));
        assert(ShouldAccept(prev, a, 1000 + kDedupeMs));
        assert(ShouldAccept(prev, a, 999));             // clock rollback
        Announcement other = a; other.epoch = 8;
        assert(ShouldAccept(prev, other, 2000));
        other = a; other.kind = DR_DOWNED;
        assert(ShouldAccept(prev, other, 2000));
        bad = a; bad.dir = 9;
        assert(!ShouldAccept(prev, bad, 9000));

        prev = Received{};
        assert(ShouldAcceptWire(prev, wire, sizeof wire, 5000));
        NoteAccepted(prev, a, 5000);
        assert(!ShouldAcceptWire(prev, wire, sizeof wire, 5000 + kDedupeMs - 1));
        assert(ShouldAcceptWire(prev, wire, sizeof wire, 5000 + kDedupeMs));
        assert(!ShouldAcceptWire(prev, wire, 3, 11000));
        NoteAccepted(prev, a, 0);
        assert(prev.ms == 1);
    }

    void TestTimingHelpers()
    {
        assert(ToT60(0.0f) == 0 && ToT60(-1.0f) == 0);
        assert(ToT60(0.25f) == 15 && ToT60(1.0f) == 60);
        assert(ReleaseSeconds(1.0f) == 1.0f - kReleaseBefore);
        assert(ReleaseSeconds(0.5f) == 0.5f - kReleaseBefore);
        assert(ReleaseSeconds(0.2f) == kReleaseMinSec);
        assert(ReleaseSeconds(0.11f) == kReleaseMinSec);
        assert(ReapplyPhase(0.0, 2.0f) == 0.0f);
        assert(ReapplyPhase(1.0, 2.0f) == 0.5f);
        assert(ReapplyPhase(2.0, 2.0f) == 1.0f);
        assert(ReapplyPhase(1.0, 0.0f) == 0.0f);

        constexpr float dur = 2.0f;
        assert(ReapplyDue(0.0f, 0.5, dur, 0, 1000, 0));
        assert(ReapplyDue(0.0f, 0.5, dur, 7, 1000, 750));
        assert(!ReapplyDue(0.001f, 0.5, dur, 0, 1000, 0));
        assert(!ReapplyDue(0.0f, 0.5, dur, 0, 1000, 751));
        assert(!ReapplyDue(0.0f, kReapplyAfterSec, dur, 0, 1000, 0));
        assert(!ReapplyDue(0.0f, 0.5, 0.25f, 0, 1000, 0));
        assert(!ReapplyDue(0.0f, dur - kReapplyEndMarginSec, dur, 0, 1000, 0));
        assert(!ReapplyDue(0.0f, 0.5, dur, kMaxReapplies, 1000, 0));
    }

} // namespace

int main()
{
    TestConstants();
    TestWeaponClasses();
    TestDirection();
    TestGates();
    TestClipTable();
    TestPickClip();
    TestWireAndDedupe();
    TestTimingHelpers();
    return 0;
}
