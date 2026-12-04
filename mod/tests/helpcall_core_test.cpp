// Standalone harness for the pure helpcall core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/helpcall
//       mod/tests/helpcall_core_test.cpp -o /tmp/helpcall_core_test && /tmp/helpcall_core_test
//
// Covers the wire parse, distance, nearest-teammate, and notice text.

#include "helpcall-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::helpcall::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void WireTests()
    {
        uint8_t ping[] = {kPing, 3};
        Wire w;
        Check(ParseWire(ping, sizeof ping, w) && w.kind == kPing && w.slot == 3,
              "ping wire parses");

        uint8_t help[] = {kHelp, 7};
        Check(ParseWire(help, sizeof help, w) && w.kind == kHelp && w.slot == 7,
              "help wire parses");

        uint8_t bad[] = {9, 3};
        Check(!ParseWire(bad, sizeof bad, w), "unknown kind is rejected");
        Check(!ParseWire(ping, 1, w), "a 1-byte body is rejected");
        Check(!ParseWire(nullptr, 2, w), "a null body is rejected");
    }

    void DistTests()
    {
        const float a[3] = {0.0f, 0.0f, 0.0f};
        const float b[3] = {3.0f, 0.0f, 4.0f};   // x/z distance 5
        Check(Dist(a, b) == 5.0f, "x/z distance (3D)");
        const float up[3] = {0.0f, 12.0f, 0.0f};
        Check(Dist(a, up) == 12.0f, "y distance counts (3D)");
        Check(Dist(a, a) == 0.0f, "same point is zero");
        Check(Dist(nullptr, b) < 0.0f, "null input is negative");
    }

    void ClosestTests()
    {
        int nearer = -77;
        // we are 10 m away, pinger is 20 m away, no one else closer -> we are closest
        Check(Closest(10.0f, 20.0f, 1, 0, nullptr, &nearer) == 1 && nearer == 1,
              "we are closest, nearer than the pinger");

        // pinger is closer than us, but no other standing teammate is closer ->
        // we are still the closest standing teammate; nearerThanPinger = 0
        nearer = 77;
        Check(Closest(20.0f, 10.0f, 1, 0, nullptr, &nearer) == 1 && nearer == 0,
              "the pinger is closer but no other teammate is nearer");

        // another teammate at 5 m is closer than our 10 m
        const float others[] = {5.0f};
        Check(Closest(10.0f, 100.0f, 0, 1, others, nullptr) == 0,
              "another standing teammate is closer");

        // nobody closer -> we are closest even with a far pinger
        const float others2[] = {15.0f};
        Check(Closest(10.0f, 100.0f, 1, 1, others2, nullptr) == 1,
              "everyone else is farther");

        // our position unknown -> -1
        Check(Closest(-1.0f, 10.0f, 1, 0, nullptr, nullptr) == -1,
              "unknown position is -1");
    }

    void NoticeTests()
    {
        char buf[96];
        NoticeText(buf, sizeof buf, "Alyssa", 12, 1, true);
        Check(std::strcmp(buf, "Alyssa is calling for help - 12 m - you're closest") == 0,
              "help call, closest, with distance");

        NoticeText(buf, sizeof buf, "Alyssa", 12, 0, true);
        Check(std::strcmp(buf, "Alyssa is calling for help - 12 m") == 0,
              "help call, not closest, with distance");

        NoticeText(buf, sizeof buf, "Alyssa", -1, 1, true);
        Check(std::strcmp(buf, "Alyssa is calling for help - you're closest") == 0,
              "help call, closest, no distance");

        NoticeText(buf, sizeof buf, "Alyssa", -1, 0, true);
        Check(std::strcmp(buf, "Alyssa is calling for help") == 0,
              "help call, not closest, no distance");

        NoticeText(buf, sizeof buf, "Alyssa", 12, 1, false);
        Check(std::strcmp(buf, "Alyssa needs a revive - 12 m - you're closest") == 0,
              "ping, closest, with distance");

        NoticeText(buf, sizeof buf, "Alyssa", 12, 0, false);
        Check(std::strcmp(buf, "Alyssa needs a revive - 12 m") == 0,
              "ping, not closest, with distance");

        buf[0] = 0;
        NoticeText(buf, sizeof buf, nullptr, 12, 1, true);
        Check(buf[0] == 0, "null name writes nothing");
    }

    void ConstantTests()
    {
        Check(kMarkMs == 6000 && kHelpCdMs == 9000 && kPingCdMs == 2500 &&
              kFirstMs == 1200, "cooldown constants match the ext");
        Check(kRange == 150.0f, "ping range matches the ext");
        Check(kSpamGateMs == 1500, "receive spam gate matches the ext");
    }

} // namespace

int main()
{
    WireTests();
    DistTests();
    ClosestTests();
    NoticeTests();
    ConstantTests();
    // build-202 hc_beat: two quick beats then rest, 0..1.
    Check(net::helpcall::core::Beat(0.04f) > 0.99f, "hc_beat first peak");
    Check(net::helpcall::core::Beat(0.20f) > 0.70f, "hc_beat second peak");
    Check(net::helpcall::core::Beat(0.5f) < 0.01f, "hc_beat rest");
    std::printf("%s\n", fails ? "HELPCALL_CORE_TEST_FAIL" : "HELPCALL_CORE_TEST_OK");
    return fails ? 1 : 0;
}
