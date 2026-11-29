// Standalone C++17 tests for net/match/joelmm-core.hpp (pure Joel MM rules).
// No engine / process / file dependency.

#include "joelmm-core.hpp"

#include <cstdio>

namespace core = net::match::joelmm::core;

static int g_fail = 0;

static void check(bool ok, const char* what)
{
    if (!ok) {
        std::printf("FAIL: %s\n", what);
        ++g_fail;
    }
}

static void TestInitResolvesBothSides()
{
    core::State s;
    check(s.stock[0] == 0 && s.joel[0] == 0, "state starts empty");
    core::Init(s);
    for (int i = 0; i < core::kN; ++i) {
        check(s.stock[i] != 0 && s.joel[i] != 0, "both sides resolved");
        check(s.stock[i] != s.joel[i], "stock and joel sids differ");
    }
    check(s.stock[0] == ::ToStringId64(core::kPairs[0].stock), "stock sid matches name");
    check(s.joel[0] == ::ToStringId64(core::kPairs[0].joel), "joel sid matches name");
}

static void TestFind()
{
    core::State s;
    core::Init(s);
    for (int i = 0; i < core::kN; ++i) {
        check(core::Find(s, s.stock[i]) == i, "find stock row");
        check(core::Find(s, s.joel[i]) == i, "find joel row");
    }
    check(core::Find(s, 0) == -1, "zero name not found");
    check(core::Find(s, 0x6c8560e6f65267ecULL) == -1, "type sid is not a name sid");
}

static void TestSlotValid()
{
    core::State s;
    core::Init(s);
    check(core::SlotValid(s, 0, s.stock[0], core::kType), "stock slot valid");
    check(core::SlotValid(s, 0, s.joel[0], core::kType), "joel slot valid");
    check(!core::SlotValid(s, 1, s.stock[0], core::kType), "wrong row rejected");
    check(!core::SlotValid(s, 0, s.stock[0], 0x1234), "wrong type rejected");
    check(!core::SlotValid(s, -1, s.stock[0], core::kType), "negative row rejected");
    check(!core::SlotValid(s, core::kN, s.stock[0], core::kType), "out of range row rejected");
}

static void TestDesiredAndWanted()
{
    core::State s;
    core::Init(s);
    check(core::Desired(s, 0, true) == s.joel[0], "joel desired");
    check(core::Desired(s, 0, false) == s.stock[0], "stock desired");
    check(core::Desired(s, -1, true) == 0, "bad row desired is zero");

    check(core::Wanted(false, false), "male life wants joel");
    check(!core::Wanted(true, false), "female life wants stock");
    check(!core::Wanted(false, true), "opt-out wants stock");
    check(!core::Wanted(true, true), "female + opt-out wants stock");
}

static void TestLayoutConstants()
{
    check(core::kN == 9, "nine sets");
    check(core::kSlots == 16, "sixteen cached slots");
    check(core::kNameOffset == 0x6f8 && core::kTypeOffset == 0x700, "record offsets");
    check(core::kNameOffset + 8 == core::kTypeOffset, "name qword precedes type qword");
    check(core::kRecordBytes >= core::kTypeOffset + 8, "record holds the type qword");
}

int main()
{
    TestInitResolvesBothSides();
    TestFind();
    TestSlotValid();
    TestDesiredAndWanted();
    TestLayoutConstants();

    if (g_fail) {
        std::printf("joelmm_core_test: %d failure(s)\n", g_fail);
        return 1;
    }
    std::printf("joelmm_core_test: all checks passed\n");
    return 0;
}
