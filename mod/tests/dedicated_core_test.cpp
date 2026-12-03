// Standalone harness for the pure dedicated core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/dedicated_core_test.cpp -o /tmp/dedicated_core_test && /tmp/dedicated_core_test
//
// Covers IPv4/region lookup, the carrier-State gate, the 0xC4/0xC5 capability
// report, the ping median, and both spawn-report frames.

#include "dedicated-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::match::dedicated::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void IpTests()
    {
        uint32_t ip = 0;
        Check(ParseIpv4("203.0.113.7", ip), "dotted quad parses");
        Check(ip == (203u | 0u << 8 | 113u << 16 | 7u << 24), "ext byte order");
        Check(FirstOctet(ip) == 203, "first octet");

        Check(!ParseIpv4("1.2.3", ip), "three octets rejected");
        Check(!ParseIpv4("1.2.3.256", ip), "octet > 255 rejected");
        Check(!ParseIpv4("relay.example", ip), "hostname rejected");

        Region regs[2] = {
            {203u | 0u << 8 | 113u << 16 | 7u << 24, 7777, 42},
            {198u | 51u << 8 | 100u << 16 | 9u << 24, 8000, 80},
        };
        Check(RegionIndex("203.0.113.7", 7777, regs, 2) == 0, "region 0 found");
        Check(RegionIndex("198.51.100.9", 8000, regs, 2) == 1, "region 1 found");
        Check(RegionIndex("198.51.100.9", 9999, regs, 2) == -1, "port mismatch");
        Check(RegionIndex("127.0.0.1", 7777, regs, 2) == -1, "loopback is player-hosted");
        Check(RegionIndex("192.0.2.1", 7777, regs, 2) == -1, "unlisted is player-hosted");
    }

    void CarrierTests()
    {
        CarrierGate g;
        Check(IsCarrierMarker(0.0f, kMarkerY, 0.0f), "marker body recognized");
        Check(!IsCarrierMarker(0.0f, -9999.0f, 0.0f), "near marker is not the marker");

        Check(g.ShouldDrop(3, 0.0f, kMarkerY, 0.0f, 5), "marker drops");
        Check(g.MarkerDrops() == 1, "marker count");

        Check(!g.ShouldDrop(3, 1.0f, 2.0f, 3.0f, 10), "real body passes");
        g.NoteAccepted(3, 10);
        Check(!g.ShouldDrop(3, 2.0f, 2.0f, 3.0f, 11), "newer sequence passes");
        g.NoteAccepted(3, 11);
        Check(g.ShouldDrop(3, 4.0f, 5.0f, 6.0f, 11), "repeated sequence drops");
        Check(g.RepeatDrops() == 1, "repeat count");
        Check(!g.ShouldDrop(2, 4.0f, 5.0f, 6.0f, 11), "other slot unaffected");

        g.Reset();
        Check(!g.ShouldDrop(3, 4.0f, 5.0f, 6.0f, 11), "reset forgets accepted sequences");
        Check(g.MarkerDrops() == 0 && g.RepeatDrops() == 0, "reset clears counters");
    }

    void CapsTests()
    {
        char token[64];
        std::memset(token, 'a', sizeof token);

        Region regs[2] = {
            {203u | 0u << 8 | 113u << 16 | 7u << 24, 7777, 42},
            {198u | 51u << 8 | 100u << 16 | 9u << 24, 8000, kNoAnswer},
        };
        uint8_t frame[128];
        const int n = BuildCapsFrame(token, true, regs, 2, static_cast<int>(Pref::Europe), frame, sizeof frame);
        Check(n == 70 + 3 * 2, "caps frame length");
        Check(frame[0] == n - 2 && frame[1] == 0, "caps length prefix");
        Check(frame[2] == kDedOpCaps, "caps opcode");
        Check(std::memcmp(frame + 3, token, 64) == 0, "caps token");
        Check(frame[3 + 64] == 1, "caps can-play bit");
        Check(frame[3 + 65] == 2, "caps region count");
        Check(frame[3 + 66] == 0 && frame[3 + 69] == 1, "caps region indices");
        uint16_t ms = 0;
        std::memcpy(&ms, frame + 3 + 67, 2);
        Check(ms == 42, "caps first rtt");
        Check(frame[3 + 66 + 3 * 2] == 2, "caps preference byte");

        Check(BuildCapsFrame(token, false, nullptr, 0, 99, frame, sizeof frame) == 70, "empty caps frame");
        Check(frame[3 + 64] == 0, "caps off can-play bit");
        Check(frame[3 + 66] == 0, "out-of-range preference clamps to ANY");

        // Build a 0xC5 reply: two regions, EU preference is not part of the reply.
        uint8_t rep[64];
        std::memset(rep, 0, sizeof rep);
        const char* ip0 = "203.0.113.7";
        const char* ip1 = "198.51.100.9";
        int at = 4;
        rep[2] = kDedOpCapsReply;
        rep[3] = 2;
        for (int i = 0; i < 2; ++i) {
            const char* s = i == 0 ? ip0 : ip1;
            const int il = static_cast<int>(std::strlen(s));
            rep[at++] = static_cast<uint8_t>(il);
            std::memcpy(rep + at, s, static_cast<size_t>(il));
            at += il;
            const uint16_t port = i == 0 ? 7777 : 8000;
            std::memcpy(rep + at, &port, 2);
            at += 2;
        }
        rep[0] = static_cast<uint8_t>((at - 2) & 0xFF);
        rep[1] = static_cast<uint8_t>(((at - 2) >> 8) & 0xFF);

        Region parsed[kMaxRegions];
        const int got = ParseCapsReply(rep, at, parsed, kMaxRegions, regs, 2);
        Check(got == 2, "caps reply parses two regions");
        Check(parsed[0].ip == regs[0].ip && parsed[0].port == 7777, "caps reply region 0");
        Check(parsed[0].ms == 42, "caps reply keeps a known rtt");
        Check(parsed[1].ms == kNoAnswer, "caps reply marks an unseen rtt");
        Check(ParseCapsReply(rep, at, parsed, kMaxRegions) == 2, "caps reply without previous rtts");
        Check(parsed[0].ms == kNoAnswer, "no previous -> no answer");

        rep[2] = 0x99;
        Check(ParseCapsReply(rep, at, parsed, kMaxRegions) == -1, "foreign opcode rejected");

        const int samples[3] = {90, 30, 60};
        Check(MedianMs(samples, 3) == 60, "median of three");
        const int two[2] = {90, 30};
        Check(MedianMs(two, 2) == 90, "median of two takes upper");
        Check(MedianMs(nullptr, 0) == kNoAnswer, "no samples -> no answer");
    }

    void SpawnTests()
    {
        SpawnRow rows[10];
        for (int i = 0; i < 10; ++i) {
            rows[i].pos[0] = static_cast<float>(i + 1);
            rows[i].pos[1] = 10.0f + i;
            rows[i].pos[2] = -static_cast<float>(i);
            rows[i].fwd[0] = 1.0f;
            rows[i].fwd[1] = 0.0f;
        }
        uint8_t frame[5 + 9 * 20];
        const int n = BuildSpawnTableChunk(4, rows, 10, 1, frame, sizeof frame);
        Check(n == 5 + 9 * 20, "spawn chunk with nine rows");
        Check(frame[0] == 1 && frame[1] == 4 && frame[2] == 10 && frame[3] == 1 && frame[4] == 9,
              "spawn chunk header");
        float x = 0.0f;
        std::memcpy(&x, frame + 5, 4);
        Check(x == 1.0f, "spawn chunk first x");

        const int rest = BuildSpawnTableChunk(4, rows, 10, 10, frame, sizeof frame);
        Check(rest == 5 + 20, "spawn chunk remainder");
        Check(frame[3] == 10 && frame[4] == 1, "spawn chunk remainder header");
        Check(BuildSpawnTableChunk(4, rows, 10, 11, frame, sizeof frame) == 0, "spawn chunk first out of range");

        uint8_t seen[kSpawnBits]{}, pred[kSpawnBits]{}, blocked[kSpawnBits]{}, bad[kSpawnBits]{};
        SetSpawnBit(seen, 1);
        SetSpawnBit(seen, 9);
        SetSpawnBit(pred, 8);
        SetSpawnBit(blocked, 192);
        SetSpawnBit(bad, 2);
        Check(GetSpawnBit(seen, 1) && GetSpawnBit(seen, 9) && !GetSpawnBit(seen, 2), "seen bits");
        Check(GetSpawnBit(pred, 8) && !GetSpawnBit(pred, 7), "pred bits");
        Check(GetSpawnBit(blocked, 192), "blocked last valid bit");
        Check(!GetSpawnBit(blocked, 193), "bit beyond wire limit ignored");

        uint8_t rep[3 + 4 * kSpawnBits];
        const int m = BuildVisibilityReport(10, 3, seen, pred, blocked, bad, rep, sizeof rep);
        Check(m == 3 + 4 * 2, "visibility report length for ten spawners");
        Check(rep[0] == 2 && rep[1] == 10 && rep[2] == 3, "visibility report header");
        Check(rep[3] == 0x01, "seen bitmap first byte");
        Check(rep[3 + 2] == 0x80, "pred bitmap second byte (spawner 8)");
        Check(rep[3 + 4] == 0, "blocked bitmap is empty for the first eight");
        Check(rep[3 + 6] == 0x02, "bad bitmap spawner 2");
        Check(BuildVisibilityReport(0, 0, seen, pred, blocked, bad, rep, sizeof rep) == 0,
              "empty visibility report refused");
    }

} // namespace

int main()
{
    IpTests();
    CarrierTests();
    CapsTests();
    SpawnTests();
    if (fails) {
        std::printf("%d failure(s)\n", fails);
        return 1;
    }
    std::printf("all dedicated core tests passed\n");
    return 0;
}
