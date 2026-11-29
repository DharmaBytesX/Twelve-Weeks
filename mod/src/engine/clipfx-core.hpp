#pragma once

// Pure rules for the native owner of tools/ext/clipfx.c. No engine, Windows,
// file IO, clock or hook lives here: the owner in clipfx.cpp supplies all of
// those and uses the values and decisions below. Tests:
// mod/tests/clipfx_core_test.cpp.

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace engine::clipfx::core {

    // ---- exe sid values (ported verbatim from tools/ext/clipfx.c) ------------

    inline constexpr uint64_t kType         = 0xc0d9313c7f55b23eULL; // part-effect anim event
    inline constexpr uint64_t kName         = 0xc4bcadba8e631b86ULL; // event pair key "name"
    inline constexpr uint64_t kJoint        = 0x52e7fc8056bc65d7ULL; // event pair key "joint"
    inline constexpr uint64_t kActor        = 0xdcccc5391c47d4daULL; // "actor"
    inline constexpr uint64_t kPlayer       = 0x4580fab03b7eb9c0ULL; // "player"
    inline constexpr uint64_t kVoiceEffect  = 0x36b7cf45b65a6305ULL;
    inline constexpr uint64_t kScreenBlood  = 0x4b1e84fb0b3138b4ULL; // screen-blood-splatter (own screen only)
    inline constexpr uint64_t kRibbonStream = 0xb9d9c3db6fb35cf7ULL; // blood-ribbon-stream-eff

    // EffectControl::FireEffect type SIDs (SASFX_SOUND / SASFX_GLOW / SASFX_GUP).
    inline constexpr uint64_t kSfxTypes[3] = {
        0xe46e61567f7193feULL, 0x1415b308f53e0accULL, 0x07cf0d54e310e1b1ULL
    };
    // The six clip events that name the sidearm draw / put-away foley.
    inline constexpr uint64_t kSidearmSids[6] = {
        0x1c868031f39f0db2ULL, // sfx-gear-pistol-unholster-canvas
        0x93fcd5a6ee3d67a5ULL, // sfx-gear-pistol-holster-canvas
        0x3468ca48dcde7940ULL, // gear-lower-pistol-leg-unholster
        0xa159eb78c51d3e31ULL, // gear-lower-pistol-leg-holster
        0x1e3a41d7311e70e2ULL, // gear-upper-pistol-unholster
        0x10b18d989a75115fULL  // gear-upper-pistol-holster
    };

    // ---- caps and timings from the ext ---------------------------------------

    inline constexpr uint32_t kPairCap     = 64;   // cfxe_entry_name / safe-joint scan cap
    inline constexpr uint32_t kRingCap     = 64;   // g_cfxe_ring[64]
    inline constexpr uint32_t kQueueCap    = 16;   // g_sasq[16]
    inline constexpr uint32_t kDiagCap     = 32;   // g_sfxd[32]
    inline constexpr uint32_t kSuffixNames = 18;   // sfxw_init: 2 x (1 canvas + 3 lower + 5 upper)
    inline constexpr uint32_t kReplaySlots = 8;
    inline constexpr uint32_t kSelfCache   = 32;
    inline constexpr uint64_t kSidecarMs   = 2000;
    inline constexpr double   kLagMs       = 70.0;  // CFXE_LAG_MS
    inline constexpr double   kLateMs      = 400.0; // a start older than 400 + 70 ms is dropped
    inline constexpr double   kLateTotalMs = kLagMs + kLateMs;
    inline constexpr uint64_t kDedupeT60   = 12;    // one sound per event / body in 12 ticks
    inline constexpr float    kFiniteLimit = 1e6f;

    // The clip's effect event, 24 bytes, laid out exactly as the engine reads it.
    struct Entry {
        uint64_t type;
        float    frame;
        uint32_t n;
        const uint64_t (*pairs)[2];
    };
    static_assert(sizeof(Entry) == 24, "anim effect event entry is 24 bytes");

    // ---- event pairs ----------------------------------------------------------

    // First match only, scanning at most kPairCap pairs. false = key absent.
    inline bool Pair(const Entry* e, uint64_t key, uint64_t& value) noexcept
    {
        if (!e || !e->pairs)
            return false;
        const uint32_t n = e->n < kPairCap ? e->n : kPairCap;
        for (uint32_t i = 0; i < n; ++i)
            if (e->pairs[i][0] == key) {
                value = e->pairs[i][1];
                return true;
            }
        return false;
    }

    inline uint64_t EntryName(const Entry* e) noexcept
    {
        uint64_t value = 0;
        return Pair(e, kName, value) ? value : 0;
    }

    // The SP "actor player" pair: right in SP, wrong on an MP puppet unless the
    // pair is removed (see WithoutPair).
    inline bool HasActorPlayer(const Entry* e) noexcept
    {
        uint64_t value = 0;
        return Pair(e, kActor, value) && value == kPlayer;
    }

    // Build the persistent self-variant: every ACTOR pair removed, all other
    // pairs kept in order. Returns the copied count, 0 when the source cannot be
    // copied into `out` (which must hold kPairCap pairs).
    inline uint32_t WithoutPair(const Entry* e, uint64_t key,
                                uint64_t (*out)[2]) noexcept
    {
        if (!e || !out || !e->pairs || e->n > kPairCap)
            return 0;
        uint32_t n = 0;
        for (uint32_t i = 0; i < e->n; ++i)
            if (e->pairs[i][0] != key) {
                out[n][0] = e->pairs[i][0];
                out[n][1] = e->pairs[i][1];
                ++n;
            }
        return n;
    }

    inline Entry WithPairs(const Entry& src, const uint64_t (*pairs)[2],
                           uint32_t n) noexcept
    {
        Entry e = src;
        e.n = n > kPairCap ? kPairCap : n;
        e.pairs = pairs;
        return e;
    }

    // ---- joint fallback -------------------------------------------------------

    inline bool PositionFinite(const float p[3]) noexcept
    {
        if (!p)
            return false;
        for (int i = 0; i < 3; ++i)
            if (!std::isfinite(p[i]) || std::fabs(p[i]) >= kFiniteLimit)
                return false;
        return true;
    }

    enum class JointChoice : uint8_t { Keep, Replace, Skip };

    // ext CfxeSafeJoint: the event's own joint when it reads finite; otherwise
    // the first finite anatomical fallback; otherwise skip the event.
    inline JointChoice ChooseJoint(bool currentFinite,
                                   bool replacementFinite) noexcept
    {
        if (currentFinite)
            return JointChoice::Keep;
        return replacementFinite ? JointChoice::Replace : JointChoice::Skip;
    }

    // ---- engine watch verdict -------------------------------------------------

    enum class Verdict : uint8_t { Wait, Silent, Engine, Late };

    // -1 unknown, 0 engine silent, 1 engine dispatches the clip itself. The
    // verdict is reached after kLagMs; a start older than 400 + 70 ms is late.
    inline Verdict Decide(int verdict, double elapsedMs, bool sameEffect,
                          bool anyEffect) noexcept
    {
        if (elapsedMs > kLateTotalMs)
            return Verdict::Late;
        if (verdict > 0)
            return Verdict::Engine;
        if (verdict < 0 && elapsedMs < kLagMs)
            return Verdict::Wait;
        if (verdict > 0 || (verdict < 0 && (sameEffect || anyEffect)))
            return Verdict::Engine;
        return Verdict::Silent;
    }

    struct RingEntry {
        uint64_t        name = 0;
        const uint8_t*  obj = nullptr;
        uint64_t        t60 = 0;
    };

    inline uint32_t RingIndex(uint64_t seq) noexcept
    {
        return static_cast<uint32_t>(seq & (kRingCap - 1));
    }

    // ext CfxeEngineHad / CfxeEngineAny: a recorded engine part-effect on this
    // body at or after `since`. requireName selects same-effect vs any-effect.
    inline bool HadSince(const RingEntry* ring, uint64_t name,
                         const uint8_t* obj, uint64_t since,
                         bool requireName) noexcept
    {
        if (!ring)
            return false;
        for (uint32_t i = 0; i < kRingCap; ++i)
            if (ring[i].t60 >= since && ring[i].obj == obj && ring[i].name
                && (!requireName || ring[i].name == name))
                return true;
        return false;
    }

    // ---- sidearm sound rules --------------------------------------------------

    // Six sound SIDs, valid under any of the three effect type SIDs; -1 other.
    inline int SasfxKind(uint64_t type, uint64_t name) noexcept
    {
        bool typed = false;
        for (uint64_t t : kSfxTypes)
            if (type == t) { typed = true; break; }
        if (!typed)
            return -1;
        for (int k = 0; k < 6; ++k)
            if (kSidearmSids[k] == name)
                return k;
        return -1;
    }

    // ext sfxd_cull_why (AudioManager::IsSfxParamsCulled codes).
    inline const char* CullReason(uint32_t code) noexcept
    {
        switch (code) {
        case 1:  return "out of range (distance m / max range + 3 m)";
        case 2:  return "out of vertical range (height m / range m)";
        case 3:  return "too quiet (level dB / the category's stem-LOD threshold dB)";
        case 5:  return "audio off";
        case 8:  return "no sfx-info / params";
        case 0xb: return "owner object gone";
        default: return "other";
        }
    }

    inline bool SuffixAllowed(const char* s, bool upper) noexcept
    {
        static const char* const lo[] = { "-military", "-jeans", "-leather" };
        static const char* const up[] = { "-cotton", "-wind", "-skin", "-parka" };
        const char* const* table = upper ? up : lo;
        const int n = upper ? 4 : 3;
        for (int i = 0; s && i < n; ++i)
            if (!std::strcmp(s, table[i]))
                return true;
        return false;
    }

    // The bank has gear-upper-pistol-*-parka but no *-leather for a PLAYER
    // body (only sfx-npc-gear-upper-pistol-*-leather): Seraphite leather -> the
    // heavy-coat rustle. Any other missing suffix -> the first bank suffix.
    inline const char* SuffixFor(const char* s, bool upper) noexcept
    {
        if (upper && s && !std::strcmp(s, "-leather"))
            return "-parka";
        if (SuffixAllowed(s, upper))
            return s;
        return upper ? "-cotton" : "-military";
    }

    inline const char* SidearmBase(int kind) noexcept
    {
        static const char* const names[6] = {
            "sfx-gear-pistol-unholster-canvas", "sfx-gear-pistol-holster-canvas",
            "gear-lower-pistol-leg-unholster", "gear-lower-pistol-leg-holster",
            "gear-upper-pistol-unholster", "gear-upper-pistol-holster"
        };
        return kind >= 0 && kind < 6 ? names[kind] : nullptr;
    }

    // FireEffect builds "sfx-%s%s" from the gear name + the worn suffix. The
    // canvas pair has its own full name (kind 0/1), so only kinds 2..5 append.
    inline void MakeSidearmName(char* out, std::size_t cap, int kind,
                                const char* suffix) noexcept
    {
        if (!out || !cap) {
            return;
        }
        const char* base = SidearmBase(kind);
        if (!base) {
            out[0] = 0;
            return;
        }
        std::size_t n = 0;
        const bool prefix = kind >= 2;
        if (prefix) {
            static const char p[] = "sfx-";
            for (std::size_t i = 0; i < sizeof p - 1 && n + 1 < cap; ++i)
                out[n++] = p[i];
        }
        for (const char* p = base; *p && n + 1 < cap; ++p)
            out[n++] = *p;
        if (prefix && suffix)
            for (const char* p = suffix; *p && n + 1 < cap; ++p)
                out[n++] = *p;
        out[n] = 0;
    }

    struct ReplayLast {
        const uint8_t* obj = nullptr;
        int            kind = -1;
        uint64_t       t60 = 0;
    };

    // ext clipfx_sidearm_tick's opt-in replay: no replay when the switch is off
    // or the engine already built this puppet's process; one sound per event /
    // body in kDedupeT60 ticks; oldest slot wins. Returns true and records the
    // event when the replay should be sent.
    inline bool ShouldReplay(ReplayLast* last, bool replayOn, bool own,
                             uint64_t handle, uint32_t id, int kind,
                             const uint8_t* obj, uint64_t nowT60) noexcept
    {
        if (!last || !replayOn || kind < 0 || kind >= 6 || !obj)
            return false;
        if (!own && (handle || id))
            return false;
        int slot = 0;
        for (int i = 0; i < 8; ++i) {
            if (last[i].obj == obj && last[i].kind == kind
                && nowT60 >= last[i].t60 && nowT60 - last[i].t60 < kDedupeT60)
                return false;
            if (last[i].t60 < last[slot].t60)
                slot = i;
        }
        last[slot].obj = obj;
        last[slot].kind = kind;
        last[slot].t60 = nowT60;
        return true;
    }

    // ---- SfxProcess joint fallback (tools/ext/clipfx.c) ------------------------
    // An SP clip event names a joint MP's skeleton lacks. FireEffect's spawn cull
    // already falls back to the owner, but the per-frame position update
    // (exe+0x1ddc230) only debug-prints on a failed joint lookup: its position
    // stays FLT_MAX and the process is ended on its first frame. The ext patches
    // the failed-lookup branch to mode 1 with the position from the owner's
    // locator. Those offsets and the pure decision live here; the owner supplies
    // the bytes and the mid-hook (safetyhook::create_mid, no raw detour).

    inline constexpr uint32_t kSjfModeOwner = 1;    // position from the owner's locator
    inline constexpr uint32_t kSjfModeJoint = 3;    // SfxProcess attached by joint name
    inline constexpr uintptr_t kSjfSiteRva = 0x1ddc747;
    inline constexpr uintptr_t kSjfLocatorRva = 0x1ddc779;
    inline constexpr uintptr_t kSjfModeOffset = 0x1c0;
    inline constexpr uintptr_t kSjfOwnerHandleOffset = 0x198;
    inline constexpr uintptr_t kSjfOwnerObjectOffset = 0x8;
    inline constexpr uintptr_t kSjfPosOffset = 0x100;

    // The ext's decision: a failed joint lookup (r15b == 0) on a live process,
    // with an owner handle that resolves to an object, in a build whose bytes
    // match, unless the sidecar opted out. Already-mode-1 processes are left
    // alone (the engine handles those itself).
    inline bool ShouldJointFallback(uint32_t mode, bool jointFound,
                                    bool ownerValid, bool buildOk,
                                    bool optedOut) noexcept
    {
        return buildOk && !optedOut && !jointFound && ownerValid
            && mode != kSjfModeOwner;
    }

} // namespace engine::clipfx::core
