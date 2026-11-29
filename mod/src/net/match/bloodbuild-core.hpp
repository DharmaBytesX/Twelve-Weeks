#pragma once

// Pure rules for net/match/bloodbuild.cpp, transcribed from tools/ext/bloodbuild.c
// and the bb_melee_kind() rule in tools/ext/t2r-ext.c. No engine header, Windows,
// executable address, clock, file IO, logging or global state lives here: the
// native owner keeps the bodies, queue, sidecar checks, hooks and effect calls.
// Tests: mod/tests/bloodbuild_core_test.cpp.

#include <cmath>
#include <cstddef>
#include <cstdint>

namespace net::match::bloodbuild::core {

    // ext BB_WJ / BB_WW: the bm-knife-wound-cloth joints in zone order, with
    // their selection weights (the head is rarer than the torso).
    inline constexpr int kWoundZones = 6;
    inline constexpr int kWoundMax = 6;                 // ext BB_WOUND_MAX
    inline constexpr const char* const kZoneJoint[kWoundZones] = {
        "headb", "spineb", "spinec", "spined", "l_clavicle", "l_deltoid_helper"
    };
    inline constexpr uint8_t kZoneWeight[kWoundZones] = { 2, 3, 3, 3, 2, 2 };

    inline constexpr uint32_t kHashMul = 2654435761u;   // ext's seed multipliers
    inline constexpr uint32_t kSeedStep = 40503u;       // per-wound zone seed step
    inline constexpr float kHitDropBig = 35.0f;        // two wounds at / above this drop
    inline constexpr float kHitDropSmall = 6.0f;       // one wound at / above this drop
    inline constexpr float kBloodPerDamage = 0.5f;     // b->blood += drop * 0.5f
    inline constexpr double kWoundDelayBaseMs = 250.0;
    inline constexpr double kWoundDelayStepMs = 90.0;

    inline constexpr float kBloodCap = 100.0f;
    inline constexpr float kBodyThreshold = 45.0f;     // ext escalation thresholds
    inline constexpr float kFaceThreshold = 75.0f;     // mouth and hand
    inline constexpr double kBodyDelayMs = 120.0;
    inline constexpr double kMouthDelayMs = 300.0;
    inline constexpr double kHandDelayMs = 500.0;
    inline constexpr float kDownBlood = 12.0f;
    inline constexpr float kNearbyBlood = 8.0f;
    inline constexpr float kNearbyRadiusM = 5.0f;
    inline constexpr double kNearbyBodyDelayMs = 200.0;

    inline constexpr float kCrawlStepM = 2.0f;         // one dirt / mud step per 2 m dragged
    inline constexpr float kCrawlDirtPerStep = 12.5f;
    inline constexpr float kCrawlBloodPerStep = 4.0f;
    inline constexpr float kDirtCap = 100.0f;
    inline constexpr int kMudCap = 8;
    inline constexpr float kSpeedEma = 0.12f;
    inline constexpr float kTeleportSpeed = 8.0f;     // m/s: a net snap is not crawl
    inline constexpr float kCrawlSpeedGate = 0.35f;   // EMA speed needed to count metres

    inline constexpr float kPairVictimLethalBlood = 40.0f;
    inline constexpr float kPairVictimNonLethalBlood = 14.0f;
    inline constexpr float kPairAttackerBlood = 22.0f;
    inline constexpr float kThroatBlood = 12.0f;
    inline constexpr double kPairBodyDelayMs = 80.0;   // victim, lethal
    inline constexpr double kPairMouthDelayMs = 160.0; // victim, lethal
    inline constexpr double kPairAttackerBodyDelayMs = 100.0;
    inline constexpr double kPairAttackerHandDelayMs = 200.0;
    inline constexpr float kKillFrameMinS = 0.2f;
    inline constexpr float kKillFrameMaxS = 3.5f;
    inline constexpr double kKillFrameCapMs = 3500.0;
    inline constexpr double kKillFrameDefaultMs = 1200.0;
    inline constexpr double kAbortWindowMs = 60.0;

    inline constexpr float kInterrogateSlam1Blood = 3.0f;  // second = 0 (ground slam)
    inline constexpr float kInterrogateSlam2Blood = 25.0f; // any nonzero second (smash)
    inline constexpr float kGxbWoundBlood = 12.0f;
    inline constexpr double kGxbWoundDelayMs = 30.0;
    inline constexpr uint32_t kPoolVariants = 8;           // blood-pool-01..08

    // ext bb_hash / bb_zone.
    constexpr uint32_t Hash(uint32_t x) noexcept
    {
        x ^= x >> 16;
        x *= 0x7feb352dU;
        x ^= x >> 15;
        x *= 0x846ca68bU;
        x ^= x >> 16;
        return x;
    }

    constexpr int PickZone(uint32_t seed) noexcept
    {
        int total = 0;
        for (int k = 0; k < kWoundZones; k++)
            total += kZoneWeight[k];
        int r = static_cast<int>(Hash(seed) % static_cast<uint32_t>(total));
        for (int k = 0; k < kWoundZones; k++) {
            if (r < kZoneWeight[k])
                return k;
            r -= kZoneWeight[k];
        }
        return 1;                       // unreachable with the pinned weights
    }

    // FNV-1a 64, the same hash the mod's SID() / the ext's fnv64() use. Only
    // needed for the pure weapon-SID tables below.
    constexpr uint64_t Fnv1a64(const char* s) noexcept
    {
        uint64_t h = 0xcbf29ce484222325ULL;
        if (s)
            while (*s)
                h = (h ^ static_cast<unsigned char>(*s++)) * 0x100000001b3ULL;
        return h;
    }

    constexpr uint32_t HitZoneSeed(float hpAfter, int i) noexcept
    {
        return static_cast<uint32_t>(hpAfter * 16.0f) * kHashMul
            + static_cast<uint32_t>(i) * kSeedStep;
    }

    constexpr int HitWoundCount(float drop, int woundsAlready = 0) noexcept
    {
        const int n = drop >= kHitDropBig ? 2 : drop >= kHitDropSmall ? 1 : 0;
        const int room = kWoundMax - woundsAlready;
        return n < room ? (n > 0 ? n : 0) : (room > 0 ? room : 0);
    }

    constexpr double HitWoundDelay(int i) noexcept
    {
        return kWoundDelayBaseMs + kWoundDelayStepMs * i;
    }

    // ext BbEscalate: clamp first, then the one-shot mask flags. `body/mouth/
    // hand` are the flags already set on the body; the result flags mean
    // "newly due": the owner sets the flag and queues exactly once per flag.
    struct Escalation {
        float blood;
        bool body, mouth, hand;
    };

    inline Escalation Escalate(float blood, bool body, bool mouth, bool hand) noexcept
    {
        if (blood > kBloodCap)
            blood = kBloodCap;
        return { blood,
                 !body && blood >= kBodyThreshold,
                 !mouth && blood >= kFaceThreshold,
                 !hand && blood >= kFaceThreshold };
    }

    // The ext tests `d2 > 5*5` and continues on true, so a NaN delta is NOT
    // rejected. Keep that comparison shape here.
    constexpr bool NearbyHit(float dx, float dz) noexcept
    {
        return !(dx * dx + dz * dz > kNearbyRadiusM * kNearbyRadiusM);
    }

    struct CrawlStep {
        float speed;
        float crawlM;
    };

    // Speed EMA with the ext's teleport cutoff, then the (gated) metre count.
    inline CrawlStep StepCrawl(float speed, float crawlM, float dx, float dz,
                               float frameMs, bool downed) noexcept
    {
        const float dist = std::sqrt(dx * dx + dz * dz);
        float v = dist * 1000.0f / frameMs;
        if (v > kTeleportSpeed)
            v = 0.0f;
        speed += (v - speed) * kSpeedEma;
        if (downed && speed > kCrawlSpeedGate)
            crawlM += dist;
        return { speed, crawlM };
    }

    constexpr bool CrawlDue(float crawlM) noexcept { return crawlM >= kCrawlStepM; }
    inline float CrawlDirt(float dirt) noexcept
    {
        dirt += kCrawlDirtPerStep;
        return dirt > kDirtCap ? kDirtCap : dirt;
    }
    constexpr float CrawlBlood(float blood) noexcept { return blood + kCrawlBloodPerStep; }
    constexpr bool MudAllowed(int mud) noexcept { return mud < kMudCap; }

    struct PairAmounts {
        float victimBlood;
        float attackerBlood;
    };

    constexpr PairAmounts PairAmountsFor(bool lethal) noexcept
    {
        return { lethal ? kPairVictimLethalBlood : kPairVictimNonLethalBlood,
                 lethal ? kPairAttackerBlood : 0.0f };
    }

    constexpr uint32_t PairZoneSeed(uint32_t uid) noexcept { return uid * kHashMul + 7u; }

    inline double KillFrameDelayMs(float killS) noexcept
    {
        return killS > kKillFrameMinS
            ? (killS > kKillFrameMaxS ? kKillFrameCapMs
                                      : static_cast<double>(killS) * 1000.0)
            : kKillFrameDefaultMs;
    }

    constexpr bool AbortDue(double due, double now) noexcept
    {
        return due > now + kAbortWindowMs;
    }

    constexpr float InterrogateBlood(int second) noexcept
    {
        return second ? kInterrogateSlam2Blood : kInterrogateSlam1Blood;
    }

    constexpr double DueTime(double now, double delayMs) noexcept { return now + delayMs; }

    inline unsigned PoolVariant(uint64_t frame, unsigned pick) noexcept
    {
        return 1u + Hash(static_cast<uint32_t>(frame * kHashMul) + pick) % kPoolVariants;
    }

    // ---- ext bb_melee_kind(w, dmg) -------------------------------------------------------
    // -1 = not a melee blow (no note), 0 = blunt / fists, 1 = blade (keeps SP's
    // knife cuts). The SID tables are ext MELEE_TAB, CLONED_BASE / base_weapon's
    // dragon alias, base_weapon_is_gun's G[] and knife_weapon_id.
    inline constexpr int kMeleeNotBlow = -1;
    inline constexpr int kMeleeBlunt = 0;
    inline constexpr int kMeleeBlade = 1;

    inline constexpr uint64_t kBombExplosionSid = 0xa1130a6d7634cb3aULL;
    inline constexpr uint64_t kMolotovSid = 0x2a3164cb4a1c95d9ULL;
    inline constexpr uint64_t kPipeBombSid = 0xcf576d288d014eacULL;

    enum MeleeClass : int {
        kNotMelee = -1, kFist = 0, k1HBlunt = 1, k1HBlade = 2, k2HBlunt = 3, kMachete = 4
    };

    struct MeleeRow {
        uint64_t sid;
        int      cls;
    };

    inline constexpr MeleeRow kMeleeRows[] = {
        { Fnv1a64("crowbar"), k1HBlunt },
        { Fnv1a64("short-pipe"), k1HBlunt },
        { Fnv1a64("pipe-wrench"), k1HBlunt },
        { Fnv1a64("hammer-modern"), k1HBlunt },
        { Fnv1a64("hammer-scar"), k1HBlunt },
        { Fnv1a64("club-1h-police"), k1HBlunt },
        { Fnv1a64("club-1h-scar"), k1HBlunt },
        { Fnv1a64("tomahawk"), k1HBlade },
        { Fnv1a64("hatchet-modern"), k1HBlade },
        { Fnv1a64("hatchet"), k1HBlade },
        { Fnv1a64("two-by-four"), k2HBlunt },
        { Fnv1a64("baseball-bat"), k2HBlunt },
        { Fnv1a64("lead-pipe"), k2HBlunt },
        { Fnv1a64("fireman-axe"), k2HBlunt },
        { Fnv1a64("machete"), kMachete },
        { Fnv1a64("machete-scar"), kMachete },
    };

    constexpr int MeleeClassOf(uint64_t sid) noexcept
    {
        for (const MeleeRow& r : kMeleeRows)
            if (r.sid == sid)
                return r.cls;
        return kNotMelee;
    }

    struct CloneRow {
        uint64_t clone, base;
    };

    inline constexpr CloneRow kClones[] = {
        { Fnv1a64("rifle-vepr-supp"), Fnv1a64("rifle-vepr") },
        { Fnv1a64("rifle-remington-bolt-supp"), Fnv1a64("rifle-remington-bolt") },
        { Fnv1a64("pistol-beretta-supp"), Fnv1a64("pistol-beretta") },
        { Fnv1a64("pistol-glock-supp"), Fnv1a64("pistol-glock") },
        { Fnv1a64("rifle-mpx5-supp"), Fnv1a64("rifle-mpx5") },
        { Fnv1a64("rifle-m14-semi-supp"), Fnv1a64("rifle-m14-semi") },
        { Fnv1a64("pistol-cz75-enforcer-supp"), Fnv1a64("pistol-cz75-enforcer") },
        { Fnv1a64("shotgun-tactical-supp"), Fnv1a64("shotgun-tactical") },
        { Fnv1a64("rifle-burst-supp"), Fnv1a64("rifle-burst") },
        { Fnv1a64("rifle-frontier-supp"), Fnv1a64("rifle-frontier") },
    };

    constexpr uint64_t BaseWeapon(uint64_t sid) noexcept
    {
        for (const CloneRow& r : kClones)
            if (r.clone == sid)
                return r.base;
        if (sid == Fnv1a64("shotgun-dragon"))
            return Fnv1a64("shotgun-baserri-over-under");
        return sid;
    }

    inline constexpr uint64_t kGunSids[] = {
        Fnv1a64("rifle-vepr"), Fnv1a64("rifle-remington-bolt"), Fnv1a64("rifle-mpx5"),
        Fnv1a64("rifle-m14-semi"), Fnv1a64("rifle-burst"), Fnv1a64("shotgun-remington-pump"),
        Fnv1a64("shotgun-baserri-over-under"), Fnv1a64("shotgun-tactical"), Fnv1a64("bow-ellie"),
        Fnv1a64("crossbow"), Fnv1a64("pistol-beretta"), Fnv1a64("pistol-glock"),
        Fnv1a64("pistol-revolver-taurus"), Fnv1a64("pistol-cz75-enforcer"), Fnv1a64("rifle-galil"),
        Fnv1a64("pistol-xcaliber"), Fnv1a64("pistol-el-diablo"), Fnv1a64("shotgun-shorty"),
        Fnv1a64("rifle-frontier"), Fnv1a64("rifle-milsniper"), Fnv1a64("pistol-snubby"),
        Fnv1a64("rifle-assault-firefly-ellie-player"), Fnv1a64("bow-explosive"),
        Fnv1a64("flamethrower"), Fnv1a64("rifle-vintage"), Fnv1a64("t2r-launcher")
    };

    constexpr bool IsGun(uint64_t sid) noexcept
    {
        for (uint64_t g : kGunSids)
            if (g == sid)
                return true;
        return false;
    }

    constexpr bool IsKnife(uint64_t sid) noexcept
    {
        return sid && (sid == Fnv1a64("dagger-scar-lev-player")
                    || sid == Fnv1a64("knife-survival-mel-player"));
    }

    constexpr int MeleeKind(uint64_t weapon, float damage) noexcept
    {
        if (!weapon || weapon == ~0ULL || !(damage > 0.0f) || damage > 40.0f)
            return kMeleeNotBlow;
        int c = MeleeClassOf(weapon);
        if (c == kNotMelee)
            c = MeleeClassOf(BaseWeapon(weapon));
        if (c != kNotMelee)
            return (c == k1HBlade || c == kMachete) ? kMeleeBlade : kMeleeBlunt;
        if (IsGun(BaseWeapon(weapon)) || IsKnife(weapon)
            || weapon == kBombExplosionSid || weapon == kMolotovSid || weapon == kPipeBombSid)
            return kMeleeNotBlow;
        return kMeleeBlunt;             // the fists (abby-unarmed and the NPC fist ids)
    }

    // ---- gun-execution gore (tools/ext/t2r-ext.c exec_gore) ---------------------
    // The class comes from the HELD WEAPON, never from the pair. The numeric aim
    // values are this port's encoding (the ext's gunexec_aim.h is private); the
    // owner maps its shot data into them once. Zone 0 = headb, 3 = spined, the
    // two blood-mask wound rows ext's gxb_wound uses.
    enum GoreAim : uint8_t { kAimHead = 0, kAimTorso = 1, kAimKnee = 2 };

    inline constexpr uint16_t kGxArrow = 0x8000;   // ext GXS_ARROW (a scheduled arrow, not a gun shot)
    inline constexpr int kGxMaxShots = 6;
    inline constexpr int kWoundHead = 0;
    inline constexpr int kWoundSpine = 3;
    inline constexpr double kGxPoolDelayMs = 1400.0;

    // ext exec_gore's weapon -> class table, on the BASE weapon (the clone /
    // Dragon's Buckshot normalisation above). 1 = pistol, 2 = rifle, 4 = shotgun,
    // 8 = heavy; 0 = unlisted (the caller's pair class is the fallback).
    constexpr int GoreClass(uint64_t weapon) noexcept
    {
        const uint64_t w = BaseWeapon(weapon);
        if (!w)
            return 0;
        if (w == Fnv1a64("pistol-beretta") || w == Fnv1a64("pistol-glock")
            || w == Fnv1a64("pistol-cz75-enforcer") || w == Fnv1a64("pistol-snubby")
            || w == Fnv1a64("rifle-mpx5")
            || w == Fnv1a64("rifle-assault-firefly-ellie-player"))
            return 1;
        if (w == Fnv1a64("rifle-vepr") || w == Fnv1a64("rifle-m14-semi")
            || w == Fnv1a64("rifle-burst") || w == Fnv1a64("rifle-galil")
            || w == Fnv1a64("pistol-revolver-taurus") || w == Fnv1a64("rifle-frontier"))
            return 2;
        if (w == Fnv1a64("rifle-remington-bolt") || w == Fnv1a64("rifle-milsniper")
            || w == Fnv1a64("rifle-vintage") || w == Fnv1a64("pistol-el-diablo")
            || w == Fnv1a64("pistol-xcaliber") || w == Fnv1a64("rifle-mini-14")
            || w == Fnv1a64("rifle-tommy"))
            return 8;
        if (w == Fnv1a64("shotgun-remington-pump") || w == Fnv1a64("shotgun-baserri-over-under")
            || w == Fnv1a64("shotgun-tactical") || w == Fnv1a64("shotgun-shorty"))
            return 4;
        return 0;
    }

    // ext: a knee is a gore region only for a shotgun class; a knee on a
    // non-shotgun move degrades to a head shot. A leg shot whose region could not
    // be picked is skipped entirely (no wound mask either).
    constexpr bool GoreKnee(int goreClass, bool kneeRegion) noexcept
    {
        return kneeRegion && goreClass == 4;
    }

    // The wound row for this shot: -1 = no mask (a knee shot), otherwise the
    // head or torso zone gxb_wound passes to bloodbuild.
    constexpr int GoreZone(GoreAim aim, bool knee) noexcept
    {
        if (knee)
            return -1;
        return aim == kAimTorso ? kWoundSpine : kWoundHead;
    }

    // ext's last-shot scan: no later non-arrow shot remains in the schedule.
    inline bool IsLastGoreShot(const uint16_t* shots, int nshot, int shotI) noexcept
    {
        if (!shots || shotI < 0 || nshot <= 0 || shotI >= nshot)
            return false;
        for (int q = shotI + 1; q < nshot && q < kGxMaxShots; ++q)
            if (!(shots[q] & kGxArrow))
                return false;
        return true;
    }

    // A wound is stamped only for a known victim slot and a non-knee shot; the
    // pool is queued once, for the last shot, under the victim's body. ext keeps
    // both on the attacker's screen even when the real projectile hit landed
    // (only the stand-in bursts / splatter / thump are dropped there).
    constexpr bool GoreWanted(int who, int zone) noexcept { return who >= 0 && zone >= 0; }
    constexpr bool GorePoolWanted(int who, bool last) noexcept { return who >= 0 && last; }

}   // namespace net::match::bloodbuild::core
