#pragma once

// Pure rules for the ported directional death reaction (tools/ext/deathreact.c,
// tools/re/death_react_tables.py). No engine headers, no Windows, no IO, no hooks:
// the native owner in death-react.cpp supplies locators, clip lengths, frames,
// wall time, slots and the wire. Tests: mod/tests/death_react_core_test.cpp.
//
// The ext's opcode is 0x72 (MSG_DEATHREACT). It is NOT added to net-protocol.hpp
// here; the native owner pins kMsgDeathReact locally and sends it with
// SendEventRaw(0x72, ..., kBroadcastSlot).

#include <cstddef>
#include <cstdint>
#include <math.h>

namespace net::match::death_react::core {

    // ext DR_DOWNED / DR_SNIPER / DR_FLAME. Wire byte 0.
    enum Kind : uint8_t {
        DR_DOWNED = 1,     // shot while downed (gun / bow / crossbow, not a melee finisher)
        DR_SNIPER = 2,     // standing player one-shot by the Military Sniper
        DR_FLAME = 3,      // flamethrower / molotov burn death, standing or prone
    };

    // ext DR_WC_*. Wire byte 2.
    enum WeaponClass : uint8_t {
        DR_WC_NONE = 0,
        DR_WC_BULLET = 1,
        DR_WC_SHOTGUN = 2,
        DR_WC_ARROW = 3,
        DR_WC_SNIPER = 4,
        DR_WC_FLAME = 5,
        DR_WC_MOLO = 6,
    };

    inline constexpr int kFamilyNpc = 0;       // anim-npc-m family (tried first by ext)
    inline constexpr int kFamilyEllie = 1;     // anim-ellie-player family
    inline constexpr int kKindCount = 3;
    inline constexpr int kDirCount = 4;        // 0 front, 1 behind, 2 left, 3 right
    inline constexpr uint8_t kMsgLen = 5;      // [kind][dir][wc][epoch][prone]
    inline constexpr uint64_t kDedupeMs = 6000;

    // ext DR_BLEND / DR_RELEASE_BEFORE / DR_PRE_HOLD and the keep/reap rule.
    inline constexpr float kBlend = 0.12f;
    inline constexpr float kReleaseBefore = 0.10f;
    inline constexpr float kReleaseMinSec = 0.10f;
    inline constexpr uint64_t kPreHoldFrames = 12;
    inline constexpr int kMaxReapplies = 8;
    inline constexpr uint64_t kReapplyMs = 250;
    inline constexpr uint64_t kHoldEndFrames = 90;
    inline constexpr float kReapplyBlend = 0.05f;
    inline constexpr float kMinClipSec = 0.2f;       // ext anim_len gate
    inline constexpr float kReapplyPhase = 0.001f;   // a dropped layer reads 0.000
    inline constexpr float kReapplyAfterSec = 0.15f;
    inline constexpr float kReapplyEndMarginSec = 0.25f;
    inline constexpr float kFailAfterClipSec = 1.5f;

    // ---- weapon class (ext dr_wclass) -----------------------------------------

    constexpr uint64_t kFnvOffset = 0xCBF29CE484222325ULL;
    constexpr uint64_t kFnvPrime = 0x100000001B3ULL;

    constexpr uint64_t Hash(const char* s) noexcept
    {
        uint64_t h = kFnvOffset;
        if (s)
            while (*s)
                h = kFnvPrime * (h ^ static_cast<unsigned char>(*s++));
        return h;
    }

    // fnv64("<name>-supp"): the ext's CLONED_BASE[] suffix.
    constexpr uint64_t HashSupp(const char* base) noexcept
    {
        uint64_t h = kFnvOffset;
        if (base)
            while (*base)
                h = kFnvPrime * (h ^ static_cast<unsigned char>(*base++));
        const char suffix[] = "-supp";
        for (const char* p = suffix; *p; ++p)
            h = kFnvPrime * (h ^ static_cast<unsigned char>(*p));
        return h;
    }

    inline constexpr uint64_t kMolotov = 0x2a3164cb4a1c95d9ULL;
    inline constexpr uint64_t kFlamethrower = Hash("flamethrower");
    inline constexpr uint64_t kSniper = Hash("rifle-milsniper");

    // ext base_weapon(): silent clones and Dragon's Buckshot normalize here.
    constexpr uint64_t BaseWeapon(uint64_t w) noexcept
    {
        constexpr uint64_t clones[] = {
            HashSupp("rifle-vepr"), HashSupp("rifle-remington-bolt"),
            HashSupp("pistol-beretta"), HashSupp("pistol-glock"),
            HashSupp("rifle-mpx5"), HashSupp("rifle-m14-semi"),
            HashSupp("pistol-cz75-enforcer"), HashSupp("shotgun-tactical"),
            HashSupp("rifle-burst"), HashSupp("rifle-frontier"),
        };
        constexpr uint64_t bases[] = {
            Hash("rifle-vepr"), Hash("rifle-remington-bolt"),
            Hash("pistol-beretta"), Hash("pistol-glock"),
            Hash("rifle-mpx5"), Hash("rifle-m14-semi"),
            Hash("pistol-cz75-enforcer"), Hash("shotgun-tactical"),
            Hash("rifle-burst"), Hash("rifle-frontier"),
        };
        for (std::size_t i = 0; i < sizeof(clones) / sizeof(clones[0]); ++i)
            if (w == clones[i]) return bases[i];
        if (w == Hash("shotgun-dragon"))
            return Hash("shotgun-baserri-over-under");
        return w;
    }

    // ext base_weapon_is_gun()'s G[] verbatim, including the macro ids.
    constexpr bool BaseWeaponIsGun(uint64_t w) noexcept
    {
        constexpr uint64_t guns[] = {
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
        const uint64_t b = BaseWeapon(w);
        for (uint64_t g : guns)
            if (g == b) return true;
        return false;
    }

    // `flameGun` is the engine's flame_is_gun(w); `molotov` is its throwable test.
    // The known flamethrower / molotov ids are also recognized so a caller that
    // has not run those engine probes still classifies the two burn weapons.
    inline uint8_t ClassifyWeapon(uint64_t weapon, bool flameGun,
                                  bool molotov) noexcept
    {
        if (!weapon || weapon == ~0ULL) return DR_WC_NONE;
        if (flameGun) return DR_WC_FLAME;
        if (molotov || weapon == kMolotov) return DR_WC_MOLO;
        const uint64_t b = BaseWeapon(weapon);
        if (b == kFlamethrower) return DR_WC_FLAME;
        if (b == kMolotov) return DR_WC_MOLO;
        if (b == kSniper) return DR_WC_SNIPER;
        if (b == Hash("bow-ellie") || b == Hash("crossbow")) return DR_WC_ARROW;
        if (b == Hash("shotgun-remington-pump")
            || b == Hash("shotgun-baserri-over-under")
            || b == Hash("shotgun-tactical") || b == Hash("shotgun-shorty"))
            return DR_WC_SHOTGUN;
        return BaseWeaponIsGun(b) ? DR_WC_BULLET : DR_WC_NONE;
    }

    inline const char* WeaponClassName(uint8_t wc) noexcept
    {
        switch (wc) {
        case DR_WC_BULLET: return "bullet";
        case DR_WC_SHOTGUN: return "shotgun";
        case DR_WC_ARROW: return "bow/crossbow";
        case DR_WC_SNIPER: return "sniper";
        case DR_WC_FLAME: return "flamethrower";
        case DR_WC_MOLO: return "molotov";
        default: return "none";
        }
    }

    inline const char* KindName(int kind) noexcept
    {
        return kind == DR_FLAME ? "flame"
             : kind == DR_DOWNED ? "downed"
             : kind == DR_SNIPER ? "sniper" : "none";
    }

    inline const char* DirName(int dir) noexcept
    {
        static const char* const names[4] = { "front", "behind", "left", "right" };
        return dir >= 0 && dir < kDirCount ? names[dir] : nullptr;
    }

    // ---- direction (ext dir_around, victim's facing) --------------------------
    // loc = [pos xyz][quat xyzw] as the ext's 16-float character locator.
    inline int DirectionFrom(const float bodyLocator[16],
                             const float attacker[16]) noexcept
    {
        if (!bodyLocator || !attacker) return 0;
        const float qx = bodyLocator[4], qy = bodyLocator[5];
        const float qz = bodyLocator[6], qw = bodyLocator[7];
        const float fx = 2.0f * (qx * qz + qw * qy);
        const float fz = 1.0f - 2.0f * (qx * qx + qy * qy);
        const float dx = attacker[0] - bodyLocator[0];
        const float dz = attacker[2] - bodyLocator[2];
        if (!isfinite(fx) || !isfinite(fz) || !isfinite(dx) || !isfinite(dz))
            return 0;                       // no direction: burn as if from the front
        const float fwd = fx * dx + fz * dz;
        const float side = fz * dx - fx * dz;   // side > 0: their left
        const float s = fabsf(side);
        if (fwd >= s) return 0;
        if (-fwd >= s) return 1;
        return side > 0.0f ? 2 : 3;
    }

    // ---- gate (ext dr_own_begin_i / dr_puppet_begin_i) ------------------------
    // live = match substate 6, busy = an active reaction / paired move.
    // optedIn = t2r-death-react.txt present (molotov bypasses it, as in the ext).
    // burnOptedOut = t2r-no-burn-death.txt present.
    inline bool TriggerAllowed(int kind, uint8_t wc, bool live, bool busy,
                               bool optedIn, bool burnOptedOut) noexcept
    {
        if (!live || busy) return false;
        switch (kind) {
        case DR_DOWNED:
            // any shot, including the sniper, but not a bare hand or the flame gun.
            return optedIn && wc != DR_WC_NONE && wc != DR_WC_FLAME;
        case DR_SNIPER:
            return optedIn && wc == DR_WC_SNIPER;
        case DR_FLAME:
            if (burnOptedOut) return false;
            if (wc == DR_WC_MOLO) return true;    // molotov burn is on by default
            return optedIn && wc == DR_WC_FLAME;
        default:
            return false;
        }
    }

    // The ext additionally refuses a molotov burn on a DOWNED puppet (it keeps
    // today's lying death); callers that know the victim is prone use this form.
    inline bool TriggerAllowed(int kind, uint8_t wc, bool live, bool busy,
                               bool optedIn, bool burnOptedOut,
                               bool prone) noexcept
    {
        if (prone && kind == DR_FLAME && wc == DR_WC_MOLO) return false;
        return TriggerAllowed(kind, wc, live, busy, optedIn, burnOptedOut);
    }

    // ---- clip tables (full ext DR_CLIPS[2][3][4] + DR_FLAME_PRONE) ------------
    inline constexpr const char* const kClips[2][kKindCount][kDirCount] = {
        {   // family 0: npc-m (anim-npc-m.pak / the molotov carrier paks)
            {
                "npc-m-death-ground-lt", "npc-m-death-ground-rt",
                "npc-m-death-ground-lt", "npc-m-death-ground-rt",
            },
            {
                "npc-m-death-explosion-fw-a", "npc-m-death-explosion-bw-a",
                "npc-m-death-explosion-lt-a", "npc-m-death-explosion-rt-a",
            },
            {
                "npc-bow-cover-low-l-hunker-idle", "npc-bow-cover-stand-r-hunker-idle",
                "npc-bow-cover-low-r-hunker-idle", "npc-bow-cover-stand-l-hunker-idle",
            },
        },
        {   // family 1: Ellie (anim-ellie-player-movement[-combat].pak)
            {
                "ellie-death-prone-left", "ellie-death-prone-right",
                "ellie-death-prone-left", "ellie-death-prone-right",
            },
            {
                "ellie-death-idle-explosion-fw", "ellie-death-idle-explosion-bw",
                "ellie-death-idle-explosion-90l", "ellie-death-idle-explosion-90r",
            },
            {
                "ellie-death-fire-fw", "ellie-death-fire-bw",
                "ellie-death-fire-90l", "ellie-death-fire-90r",
            },
        },
    };

    // downed body burned by a flame: Ellie's prone fire death first (the 90l
    // side uses the fw row), then the plain NPC ground death.
    inline constexpr const char* const kFlameProne[kDirCount] = {
        "ellie-death-fire-fw-prone", "ellie-death-fire-bw-prone",
        "ellie-death-fire-fw-prone", "ellie-death-fire-90r-prone",
    };

    inline const char* ClipName(int family, int kind, int dir) noexcept
    {
        if (family < 0 || family > 1 || kind < DR_DOWNED || kind > DR_FLAME
            || dir < 0 || dir >= kDirCount)
            return nullptr;
        return kClips[family][kind - DR_DOWNED][dir];
    }

    inline const char* FlameProneClip(int dir) noexcept
    {
        return dir >= 0 && dir < kDirCount ? kFlameProne[dir] : nullptr;
    }

    // ext dr_pick: first loaded clip wins (get-animation-duration > 0.2 s).
    // `family` is the PREFERRED family (the ext ordinarily tries NPC first);
    // the other family is the fallback. A prone flame kill tries the Ellie
    // prone row first, then the NPC downed ground clip. `len` is a caller
    // callback (get-animation-duration on the chosen body). Returns nullptr
    // when neither candidate is loaded; durOut / familyOut are optional.
    template <class LenFn>
    const char* PickClip(int family, int kind, int dir, bool prone, LenFn len,
                         float* durOut = nullptr, int* familyOut = nullptr)
    {
        if (kind < DR_DOWNED || kind > DR_FLAME || dir < 0 || dir >= kDirCount)
            return nullptr;
        const int row = kind - DR_DOWNED;
        const char* cand[2];
        int fam[2];
        if (kind == DR_FLAME && prone) {
            cand[0] = kFlameProne[dir]; cand[1] = kClips[0][DR_DOWNED - DR_DOWNED][dir];
            fam[0] = kFamilyEllie;      fam[1] = kFamilyNpc;
        } else if (family == kFamilyEllie) {
            cand[0] = kClips[1][row][dir]; cand[1] = kClips[0][row][dir];
            fam[0] = kFamilyEllie;      fam[1] = kFamilyNpc;
        } else {
            cand[0] = kClips[0][row][dir]; cand[1] = kClips[1][row][dir];
            fam[0] = kFamilyNpc;        fam[1] = kFamilyEllie;
        }
        for (int i = 0; i < 2; ++i) {
            const float d = len(cand[i]);
            if (d > kMinClipSec) {
                if (durOut) *durOut = d;
                if (familyOut) *familyOut = fam[i];
                return cand[i];
            }
        }
        return nullptr;
    }

    // ---- announcement / dedupe (ext dr_recv) ---------------------------------
    struct Announcement {
        uint8_t kind = 0;   // byte 0, DR_*
        uint8_t dir = 0;    // byte 1, 0..3
        uint8_t wc = 0;     // byte 2, DR_WC_*
        uint8_t epoch = 0;  // byte 3, wraps on the victim's 3x resend
        uint8_t prone = 0;  // byte 4; legacy len 4 reads 0
    };

    // One peer's last accepted message plus the local receive stamp.
    struct Received {
        Announcement msg{};
        uint64_t ms = 0;
    };

    inline void BuildAnnouncement(uint8_t out[kMsgLen],
                                  const Announcement& a) noexcept
    {
        if (!out) return;
        out[0] = a.kind;
        out[1] = a.dir;
        out[2] = a.wc;
        out[3] = a.epoch;
        out[4] = a.prone;
    }

    inline bool DecodeAnnouncement(const uint8_t* data, uint8_t len,
                                   Announcement& out) noexcept
    {
        if (!data || len < 4) return false;      // legacy short message is refused
        out.kind = data[0];
        out.dir = data[1];
        out.wc = data[2];
        out.epoch = data[3];
        out.prone = len >= 5 ? data[4] : 0;
        return out.kind >= DR_DOWNED && out.kind <= DR_FLAME && out.dir < kDirCount;
    }

    // The ext trusts the sender's kind/epoch/wc bytes; the only validation at
    // receive is kind 1..3 and dir <= 3. A repeat of the same kind+epoch inside
    // 6 s is the victim's 3x resend and is dropped.
    inline bool ShouldAccept(const Received& prev, const Announcement& in,
                             uint64_t nowMs) noexcept
    {
        if (in.kind < DR_DOWNED || in.kind > DR_FLAME || in.dir >= kDirCount)
            return false;
        if (prev.ms && nowMs >= prev.ms && nowMs - prev.ms < kDedupeMs
            && prev.msg.epoch == in.epoch && prev.msg.kind == in.kind)
            return false;
        return true;
    }

    inline bool ShouldAcceptWire(const Received& prev, const uint8_t* data,
                                 uint8_t len, uint64_t nowMs) noexcept
    {
        Announcement in{};
        return DecodeAnnouncement(data, len, in) && ShouldAccept(prev, in, nowMs);
    }

    inline void NoteAccepted(Received& prev, const Announcement& in,
                             uint64_t nowMs) noexcept
    {
        prev.msg = in;
        prev.ms = nowMs ? nowMs : 1;
    }

    // ---- timing helpers (ext g_t60 / g_frame rules) --------------------------
    inline uint64_t ToT60(float seconds) noexcept
    {
        return static_cast<uint64_t>(seconds > 0.0f ? seconds * 60.0f : 0.0f);
    }

    // ext: rel = dur - 0.10, then floored at 0.10 s.
    inline float ReleaseSeconds(float dur) noexcept
    {
        const float rel = dur - kReleaseBefore;
        return rel > kReleaseMinSec ? rel : kReleaseMinSec;
    }

    // ext: phase 0.000 (a dropped layer), >0.15 s in, >0.25 s before the end,
    // at most 8 tries, no closer together than 250 ms.
    inline bool ReapplyDue(float phase, double elapsedSec, float dur,
                           int alreadyReapplied, uint64_t nowMs,
                           uint64_t lastMs) noexcept
    {
        if (!(phase < kReapplyPhase) || !(elapsedSec > kReapplyAfterSec)
            || !(dur > kReapplyEndMarginSec)
            || !(elapsedSec < static_cast<double>(dur) - kReapplyEndMarginSec)
            || alreadyReapplied >= kMaxReapplies)
            return false;
        return !lastMs || (nowMs >= lastMs && nowMs - lastMs >= kReapplyMs);
    }

    inline float ReapplyPhase(double elapsedSec, float dur) noexcept
    {
        return dur > 0.0f ? static_cast<float>(elapsedSec / static_cast<double>(dur)) : 0.0f;
    }

} // namespace net::match::death_react::core
