#pragma once

// Pure rules of tools/ext/dedicated.c: the dedicated-match latch inputs, the
// matchd carrier-State gate, the spawner report wire (op 1 / op 2), and the
// region capability report (daemon 0xC4 / 0xC5). No engine, socket, clock or
// sidecar of its own; the owner in dedicated.cpp supplies those.
// Tests: mod/tests/dedicated_core_test.cpp.

#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::dedicated::core {

    // Pinned to the ext's exact wire bytes (dedicated.c / protocol.h).
    constexpr uint8_t kMsgSrvspn      = 0xA1;   // client -> matchd spawn report
    constexpr uint8_t kDedOpCaps      = 0xC4;   // client -> daemon capability + region report
    constexpr uint8_t kDedOpCapsReply = 0xC5;   // daemon -> client region list
    constexpr int     kMaxRegions     = 8;      // DED_MAX_REGIONS
    constexpr int     kSpawnWire      = 192;    // DED_SPN_WIRE (pair-shoot SPN_MAX)
    constexpr int     kSpawnBits      = (kSpawnWire + 7) / 8;
    constexpr float   kMarkerY        = -10000.0f; // matchd carrier State position (0, -10000, 0)
    constexpr int     kPeerCapacity   = 16;     // sequence memory, wider than any wire slot count

    // REGION PREFERENCE (ext g_region_pref2): 0 ANY, 1 NORTH AMERICA, 2 EUROPE, 3 ASIA-PACIFIC.
    enum class Pref : uint8_t {
        Any          = 0,
        NorthAmerica = 1,
        Europe       = 2,
        AsiaPacific  = 3,
    };

    // A daemon region endpoint. `ip` uses the ext's byte order b0 | b1 << 8 | b2 << 16 | b3 << 24
    // (little-endian dotted quad). `ms` 0xFFFF = never answered.
    struct Region {
        uint32_t ip   = 0;
        uint16_t port = 0;
        uint16_t ms   = 0xFFFF;
    };

    constexpr uint16_t kNoAnswer = 0xFFFF;

    // Dotted IPv4 -> ext byte order. false = not four octets or an octet > 255.
    inline bool ParseIpv4(const char* text, uint32_t& out) noexcept
    {
        out = 0;
        if (!text) return false;
        unsigned b0 = 0, b1 = 0, b2 = 0, b3 = 0;
        if (std::sscanf(text, "%u.%u.%u.%u", &b0, &b1, &b2, &b3) != 4) return false;
        if (b0 > 255 || b1 > 255 || b2 > 255 || b3 > 255) return false;
        out = b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
        return true;
    }

    // First byte of an ext-order address (the dotted quad's first octet).
    inline unsigned FirstOctet(uint32_t ip) noexcept { return ip & 0xFFu; }

    // ext ded_region_of: the region whose endpoint is this relay, -1 for a player-hosted
    // address (unlisted, loopback, or unparsable).
    inline int RegionIndex(const char* ipText, uint16_t port, const Region* regions, int count) noexcept
    {
        uint32_t ip = 0;
        if (!ParseIpv4(ipText, ip)) return -1;
        if (FirstOctet(ip) == 127) return -1;              // local Steam helper: always player-hosted
        const int n = count < kMaxRegions ? count : kMaxRegions;
        for (int i = 0; i < n; ++i)
            if (regions[i].ip == ip && regions[i].port == port) return i;
        return -1;
    }

    // ext ded_skip_state's marker half: matchd's carrier State body.
    inline bool IsCarrierMarker(float x, float y, float z) noexcept
    {
        return y == kMarkerY && x == 0.0f && z == 0.0f;
    }

    // Per-slot sequence memory for the carrier gate. The ext kept this in g_ded_seq /
    // g_ded_seq_ok and reset it whenever the latch decided a new session.
    class CarrierGate {
    public:
        // true = drop this State body before the puppet/row/team path sees it. A marker body
        // is always dropped; a body whose sequence the slot already accepted is a repeated
        // matchd carrier (its event block is still read by the owner).
        bool ShouldDrop(uint8_t slot, float x, float y, float z, uint32_t seq) noexcept
        {
            if (IsCarrierMarker(x, y, z)) {
                ++markers_;
                return true;
            }
            if (slot < kPeerCapacity && seqOk_[slot] && seq == seq_[slot]) {
                ++repeats_;
                return true;
            }
            return false;
        }

        // The state path accepted this slot's body and sequence.
        void NoteAccepted(uint8_t slot, uint32_t seq) noexcept
        {
            if (slot < kPeerCapacity) {
                seq_[slot]   = seq;
                seqOk_[slot] = 1;
            }
        }

        void Reset() noexcept
        {
            markers_ = 0;
            repeats_ = 0;
            for (int i = 0; i < kPeerCapacity; ++i) {
                seq_[i]   = 0;
                seqOk_[i] = 0;
            }
        }

        int MarkerDrops() const noexcept { return markers_; }
        int RepeatDrops() const noexcept { return repeats_; }

    private:
        uint32_t seq_[kPeerCapacity]{};
        uint8_t  seqOk_[kPeerCapacity]{};
        int      markers_ = 0;
        int      repeats_ = 0;
    };

    // ---- daemon capability report (0xC4) ------------------------------------
    //
    // [u16 len][u8 0xC4][64B token][u8 canPlay][u8 n][n x (u8 index, u16 ms)][u8 pref]
    // `len` is the body length after the u16, so total bytes = 70 + 3 n.
    inline int BuildCapsFrame(const char* token64, bool canPlay, const Region* regions, int count,
                              int pref, uint8_t* out, int cap) noexcept
    {
        if (!token64 || !out) return 0;
        int n = count;
        if (n < 0) n = 0;
        if (n > kMaxRegions) n = kMaxRegions;
        const int total = 70 + 3 * n;
        if (cap < total) return 0;

        const int body = total - 2;                        // everything after the u16 length
        out[0] = static_cast<uint8_t>(body & 0xFF);
        out[1] = static_cast<uint8_t>((body >> 8) & 0xFF);
        out[2] = kDedOpCaps;
        std::memcpy(out + 3, token64, 64);
        out[3 + 64] = canPlay ? 1 : 0;                     // bit0: this client can play a dedicated match
        out[3 + 65] = static_cast<uint8_t>(n);
        for (int i = 0; i < n; ++i) {
            out[3 + 66 + 3 * i] = static_cast<uint8_t>(i);
            std::memcpy(out + 3 + 67 + 3 * i, &regions[i].ms, 2);
        }
        const int p = pref >= 0 && pref <= 3 ? pref : 0;
        out[3 + 66 + 3 * n] = static_cast<uint8_t>(p);
        return total;
    }

    // 0xC5 reply: [u16 len][u8 0xC5][u8 k][k x (u8 iplen, ip bytes, u16 port)].
    // `count` receives the parsed endpoints (ms kept only when the same ip:port is still in
    // `previous`, exactly the ext's ded_caps_rpc merge). Returns -1 on a malformed frame.
    inline int ParseCapsReply(const uint8_t* rep, int got, Region* out, int cap,
                              const Region* previous = nullptr, int previousCount = 0) noexcept
    {
        if (!rep || !out || cap <= 0) return -1;
        if (got < 4) return -1;
        const int len = rep[0] | (rep[1] << 8);
        if (len < 2 || got < len + 2) return -1;
        if (rep[2] != kDedOpCapsReply) return -1;

        const int k = rep[3];
        int at = 4;
        int n = 0;
        for (int i = 0; i < k && n < kMaxRegions && n < cap; ++i) {
            if (at >= len + 2) break;
            const int il = rep[at];
            if (il < 7 || il > 15 || at + 1 + il + 2 > len + 2) break;
            char ip[16];
            std::memcpy(ip, rep + at + 1, static_cast<size_t>(il));
            ip[il] = 0;
            uint16_t port = 0;
            std::memcpy(&port, rep + at + 1 + il, 2);
            at += 1 + il + 2;

            uint32_t addr = 0;
            if (!ParseIpv4(ip, addr)) continue;

            Region r;
            r.ip   = addr;
            r.port = port;
            r.ms   = kNoAnswer;
            for (int p = 0; previous && p < previousCount && p < kMaxRegions; ++p) {
                if (previous[p].ip == addr && previous[p].port == port) {
                    r.ms = previous[p].ms;
                    break;
                }
            }
            out[n++] = r;
        }
        return n;
    }

    // Sort three samples ascending and return the middle one (ext median of up to 3 pings).
    // `count` 0 returns kNoAnswer.
    inline uint16_t MedianMs(const int* ms, int count) noexcept
    {
        if (!ms || count <= 0) return kNoAnswer;
        int v[3] = {ms[0], count > 1 ? ms[1] : ms[0], count > 2 ? ms[2] : ms[0]};
        for (int i = 0; i < count; ++i)
            for (int j = i + 1; j < count; ++j)
                if (v[j] < v[i]) { const int t = v[i]; v[i] = v[j]; v[j] = t; }
        const int mid = v[count / 2];
        return static_cast<uint16_t>(mid > 0xFFFE ? 0xFFFE : mid);
    }

    // ---- spawn reports (MSG_SRVSPN 0xA1) ------------------------------------
    struct SpawnRow {
        float pos[3];   // x, y, z
        float fwd[2];   // forward x, z
    };

    // bit c - 1 in a spawner bitmap
    inline void SetSpawnBit(uint8_t* map, int c) noexcept
    {
        if (!map || c < 1 || c > kSpawnWire) return;
        map[(c - 1) >> 3] |= static_cast<uint8_t>(1u << ((c - 1) & 7));
    }

    inline bool GetSpawnBit(const uint8_t* map, int c) noexcept
    {
        if (!map || c < 1 || c > kSpawnWire) return false;
        return ((map[(c - 1) >> 3] >> ((c - 1) & 7)) & 1u) != 0;
    }

    // op 1 chunk: [1][map][n][first][k][k x (f32 x, y, z, fwd x, fwd z)]
    // `first` is 1-based; at most 9 rows per chunk (ext loop). Returns 0 on bad input.
    inline int BuildSpawnTableChunk(uint8_t map, const SpawnRow* rows, int n, int first,
                                    uint8_t* out, int cap) noexcept
    {
        if (!rows || !out || n < 1 || first < 1 || first > n) return 0;
        int k = n - first + 1;
        if (k > 9) k = 9;
        const int total = 5 + 20 * k;
        if (cap < total) return 0;
        out[0] = 1;
        out[1] = map;
        out[2] = static_cast<uint8_t>(n > 255 ? 255 : n);
        out[3] = static_cast<uint8_t>(first);
        out[4] = static_cast<uint8_t>(k);
        for (int i = 0; i < k; ++i) {
            const SpawnRow& r = rows[first - 1 + i];
            std::memcpy(out + 5 + 20 * i, r.pos, 12);
            std::memcpy(out + 5 + 20 * i + 12, r.fwd, 8);
        }
        return total;
    }

    // op 2 cycle report: [2][n][Strategist] + 4 bitmaps of (n + 7) / 8 bytes:
    // seen, pred, blocked (mine / lockbox), bad (rays from our eye only). Returns 0 on bad input.
    inline int BuildVisibilityReport(int n, uint8_t strategist,
                                     const uint8_t* seen, const uint8_t* pred,
                                     const uint8_t* blocked, const uint8_t* bad,
                                     uint8_t* out, int cap) noexcept
    {
        if (!out || n < 1 || n > kSpawnWire) return 0;
        const int nb = (n + 7) / 8;
        const int total = 3 + 4 * nb;
        if (cap < total) return 0;
        out[0] = 2;
        out[1] = static_cast<uint8_t>(n);
        out[2] = strategist;
        std::memcpy(out + 3, seen, static_cast<size_t>(nb));
        std::memcpy(out + 3 + nb, pred, static_cast<size_t>(nb));
        std::memcpy(out + 3 + 2 * nb, blocked, static_cast<size_t>(nb));
        std::memcpy(out + 3 + 3 * nb, bad, static_cast<size_t>(nb));
        return total;
    }

} // namespace net::match::dedicated::core
