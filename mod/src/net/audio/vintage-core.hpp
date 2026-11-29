#pragma once

#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

// Pure rules for tools/ext/vintage.c (Part I hunting-rifle gunshot) and the
// generated bolt carrier in tools/ext/t2r-ext.c. No engine, DC, file, clock or
// PCM calls live here; the native owner supplies bytes, weapon ids, clips and
// peer state. tests/vintage_core_test.cpp exercises these rules standalone.

namespace net::audio::vintage::core {

    inline constexpr int      kWaveOwn      = 0;
    inline constexpr int      kWaveOther    = 1;
    inline constexpr int      kWaveCount    = 2;
    inline constexpr float    kDefaultGainOwn    = 1.0f;
    inline constexpr float    kDefaultGainOther  = 1.2f;
    inline constexpr float    kGainMin      = 0.0f;
    inline constexpr float    kGainMax      = 4.0f;
    inline constexpr float    kShotNearM    = 15.0f;
    inline constexpr float    kShotFarM     = 150.0f;
    inline constexpr uint32_t kPcmVersion   = 1u;
    inline constexpr uint32_t kPcmRateMin   = 8000u;
    inline constexpr uint32_t kPcmRateMax   = 96000u;
    inline constexpr uint32_t kPcmWaveMax   = 63u;      // ext: n >= 2 && n < 64
    inline constexpr uint32_t kPcmHeaderBytes = 20u;
    inline constexpr size_t   kPcmMaxBytes  = 8u * 1024u * 1024u;
    inline constexpr uint8_t  kPcmMagic[kPcmHeaderBytes - 12u] = {
        'T', '2', 'R', 'V', 'P', 'C', 'M', '1'
    };
    inline constexpr int      kBoltPoolEntries = 64;
    inline constexpr int      kBoltLevels      = 3;
    inline constexpr float    kBoltCycles[kBoltLevels] = { 0.95f, 0.85f, 0.75f };
    inline constexpr float    kBoltCycleOverrideMin = 0.2f;
    inline constexpr int      kCorePeers      = 8;      // upper bound; owner uses kMaxNetPlayers

    inline uint32_t Le32(const uint8_t* p) noexcept
    {
        uint32_t v = 0;
        std::memcpy(&v, p, sizeof v);
        return v;
    }

    struct PcmView {
        uint32_t rate = 0;
        uint32_t count = 0;
        uint32_t offset[kWaveCount] = {};
        uint32_t length[kWaveCount] = {};
        uint32_t sampleFrames = 0;
    };

    enum class PcmStatus : uint8_t { Invalid, Ok };

    // ext vp_load(): T2RVPCM1, version 1, 8..96 kHz, 2..63 waves, a small file,
    // and both requested waves wholly inside the sample payload. Unaligned
    // fields are read by memcpy, never by a cast.
    inline PcmStatus ParsePcm(const uint8_t* bytes, size_t size, PcmView& out) noexcept
    {
        out = PcmView{};
        if (!bytes || size <= kPcmHeaderBytes + 8u * kWaveCount
            || size >= kPcmMaxBytes)
            return PcmStatus::Invalid;
        if (std::memcmp(bytes, kPcmMagic, sizeof kPcmMagic) != 0)
            return PcmStatus::Invalid;
        const uint32_t version = Le32(bytes + 8);
        const uint32_t rate = Le32(bytes + 12);
        const uint32_t count = Le32(bytes + 16);
        if (version != kPcmVersion || rate < kPcmRateMin || rate > kPcmRateMax
            || count < static_cast<uint32_t>(kWaveCount) || count > kPcmWaveMax)
            return PcmStatus::Invalid;
        const uint32_t data = kPcmHeaderBytes + 8u * count;
        if (data >= size)
            return PcmStatus::Invalid;
        const uint32_t frames = static_cast<uint32_t>((size - data) / 2u);
        for (int i = 0; i < kWaveCount; ++i) {
            const uint32_t off = Le32(bytes + kPcmHeaderBytes + 8u * i);
            const uint32_t len = Le32(bytes + kPcmHeaderBytes + 8u * i + 4u);
            if (len == 0 || off > frames || len > frames - off)
                return PcmStatus::Invalid;
            out.offset[i] = off;
            out.length[i] = len;
        }
        out.rate = rate;
        out.count = count;
        out.sampleFrames = frames;
        return PcmStatus::Ok;
    }

    inline bool GainValid(float gain) noexcept
    {
        return std::isfinite(gain) && gain >= kGainMin && gain <= kGainMax;
    }

    struct OwnState {
        uint64_t weapon = 0;
        int      clip = -1;
    };

    struct OwnShot { bool fire = false; };

    // A shot is a clip DECREASE while the same Vintage weapon is held. Other
    // weapons clear the remembered clip; reloads / increases never fire.
    inline OwnShot SampleOwn(OwnState& s, uint64_t weapon, int clip,
                             uint64_t vintageSid) noexcept
    {
        OwnShot out;
        if (weapon == vintageSid) {
            if (s.weapon == vintageSid && s.clip >= 0 && clip >= 0 && clip < s.clip)
                out.fire = true;
            s.clip = clip;
        } else {
            s.clip = -1;
        }
        s.weapon = weapon;
        return out;
    }

    struct PeerSample {
        bool     present = false;
        bool     spawned = false;
        bool     dead = false;
        bool     hasState = false;
        uint8_t  isFiring = 0;
        uint64_t weaponId = 0;
        uint64_t handle = 0;
        bool     deadHere = false;
    };

    struct PeerState {
        std::array<uint8_t, kCorePeers> was{};
    };

    struct PeerShot {
        bool     fire = false;
        int      slot = -1;
        uint64_t handle = 0;
    };

    // ext vintage_tick(): only a RISING firing byte with the Vintage weapon in
    // hand, never for a body that is dead here. `was` is updated even when the
    // other gates suppress the shot, so holding fire cannot retrigger.
    inline PeerShot SamplePeer(PeerState& s, int slot, const PeerSample& p,
                               uint64_t vintageSid) noexcept
    {
        PeerShot out;
        if (slot < 0 || slot >= kCorePeers)
            return out;
        const bool firing = p.present && p.spawned && !p.dead && p.hasState
            && p.isFiring != 0;
        if (firing && !s.was[slot] && p.weaponId == vintageSid && !p.deadHere
            && p.handle != 0) {
            out.fire = true;
            out.slot = slot;
            out.handle = p.handle;
        }
        s.was[slot] = firing ? 1 : 0;
        return out;
    }

    inline bool BoltAnswerAllowed(int level, int rows, bool hasCarrier,
                                  bool hasRequest, bool requestFlag18,
                                  bool ownOverlayState) noexcept
    {
        return rows > 0 && level >= 1 && level < kBoltLevels
            && hasCarrier && hasRequest && !requestFlag18 && ownOverlayState;
    }

    inline int BoltRowFor(const uint64_t* carrier, int rows,
                          uint64_t clipSid) noexcept
    {
        if (!carrier || rows <= 0)
            return -1;
        for (int r = 0; r < rows && r < kBoltPoolEntries; ++r)
            if (carrier[r * kBoltLevels] == clipSid)
                return r;
        return -1;
    }

    inline uint64_t BoltClipFor(const uint64_t* carrier, int rows,
                                int row, int level) noexcept
    {
        if (!carrier || rows <= 0 || row < 0 || row >= rows
            || row >= kBoltPoolEntries || level < 0 || level >= kBoltLevels)
            return 0;
        return carrier[row * kBoltLevels + level];
    }

    inline float BoltCycleFor(int level, const float cycles[kBoltLevels]) noexcept
    {
        if (level < 0 || level >= kBoltLevels)
            return kBoltCycles[0];
        if (!cycles)
            return kBoltCycles[level];
        for (int i = 0; i < kBoltLevels; ++i)
            if (!(cycles[i] > kBoltCycleOverrideMin))
                return kBoltCycles[level];
        return cycles[level];
    }

} // namespace net::audio::vintage::core
