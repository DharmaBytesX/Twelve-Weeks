// Standalone harness for the pure GEAR UP rules:
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/ui
//       mod/tests/gearup13_core_test.cpp -o /tmp/gearup13_core_test
//       && /tmp/gearup13_core_test
//
// Covers the list-position mapping, option build / equality / focus / scroll,
// the 13 LP and denied-equip rules, and the loadout-name code-point rules.

#include "gearup13-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::ui::gearup13::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

} // namespace

int main()
{
    // ---- positions ------------------------------------------------------------
    Check(SlotOfIndex(0) == 0 && SlotOfIndex(5) == 5 && SlotOfIndex(6) == -1,
          "the six shipped customs keep their loadout indexes");
    Check(ClassOfIndex(6) == 0 && ClassOfIndex(13) == 7 && SlotOfIndex(kFirstExtra) == kCustom,
          "the eight classes and the first created custom sit where the ext puts them");
    Check(IndexOfSlot(11) == kFirstExtra + 5 && SlotOfIndex(IndexOfSlot(11)) == 11,
          "created custom slots round-trip through loadout indexes");
    Check(PosIndex(0, 6) == 0 && PosIndex(5, 6) == 5 && PosIndex(6, 6) == -1
          && PosIndex(7, 6) == 6 && PosIndex(14, 6) == 13 && PosIndex(15, 6) == -1,
          "positions map customs, CREATE LOADOUT and classes in order");
    Check(IndexPos(kFirstExtra, 6) == 6 && IndexPos(13, 6) == 14,
          "loadout indexes map back to list positions (a created slot keeps its row)");
    Check(PosRow(6, 6) == 0 && PosRow(7, 6) == 1 && PosCol(7, 6) == 0
          && RcPos(1, 2, 6) == 9 && RowLen(0, 9) == 10,
          "row / column geometry matches the two list blocks");
    Check(WidPos(6, 0, 6) == 6 && WidPos(7, 0, 6) == 7 && WidPos(6, 2, 6) == -1,
          "the visible window maps only live rows");
    int coff = 9, cloff = 3;
    ScrollTo(2, coff, cloff, 9);
    Check(coff == 2 && cloff == 0, "scrolling keeps the focused custom in the window");
    ScrollTo(9, coff, cloff, 9);
    Check(coff == 3, "the custom window stops with CREATE LOADOUT visible");
    Check(ScrollWindow(5, 40, 8) == 0 && ScrollWindow(5, 40, -3) == 8
          && ScrollWindow(34, 40, -3) == 31,
          "the option window clamps to both ends");

    // ---- options, equality, focus ---------------------------------------------
    OptionSources src;
    src.base[0] = 3; src.base[1] = 2; src.purch = 2; src.large = true;
    const int supp[3] = { -1, 4, -1 };
    src.supp = supp;
    Option opts[kMaxOptions];
    const int n = BuildOptions(GS_LARGE, src, opts, kMaxOptions);
    Check(n == 4 && opts[0].kind == GO_NONE && opts[1].kind == GO_GUN
          && opts[2].sj == 4,
          "a large-slot option list is NONE plus one row per base gun and its variant");
    Check(BuildOptions(GS_SMALL, src, opts, kMaxOptions) == 2,
          "the secondary has no NONE row");
    const int nsk = BuildOptions(GS_SK2, src, opts, kMaxOptions);
    Check(nsk == kSkillCount && opts[0].kind == GO_NONE && opts[1].row == 1,
          "the skill list is NONE plus skills 1..SK_COUNT-1");
    Check(BuildOptions(GS_PURCH, src, opts, kMaxOptions) == 3,
          "the purchasable list is NONE plus the live table count");

    BuildOptions(GS_LARGE, src, opts, kMaxOptions);
    Loadout l;
    l.w[0] = 4;                                 // the suppressed variant of row 1
    const int levels[kSkillCount] = {}, inSlot[4] = { -1, -1, -1, -1 };
    Check(OptionEqual(GS_LARGE, opts[2], l, levels, inSlot, true)
          && OptionVariant(GS_LARGE, opts[2], l) == 1
          && OptionRowNow(GS_LARGE, opts[2], l) == 4,
          "either variant counts as the equipped gun, the details use the held one");
    l.w[0] = kEmptyRow;
    Check(OptionEqual(GS_LARGE, opts[0], l, levels, inSlot, true),
          "NONE matches the empty row");
    l.w[0] = 99;
    Check(OptionEqual(GS_LARGE, opts[0], l, levels, inSlot, false),
          "NONE also matches a stale index past the table");

    l.w[0] = 1;
    int opt = 0, off = 0;
    FocusOption(EquippedIndex(GS_LARGE, l, opts, 4, levels, inSlot, true), 4, opt, off);
    Check(opt == 2 && off == 0, "the equipped option becomes the focus");
    FocusOption(38, 40, opt, off);
    Check(opt == 38 && off == 30, "the window follows a focus past its bottom");
    FocusOption(0, 40, opt, off);
    Check(opt == 0 && off == 0, "the window follows a focus back to the top");

    // ---- skills, LP and denied equips -----------------------------------------
    SkillDef defs[kSkillCount] = {};
    defs[5] = SkillDef{ 3, { 2, 4, 5 }, 7 };    // COVERT TRAINING
    defs[19] = SkillDef{ 2, { 1, 3 }, 3 };      // FORTITUDE
    Check(SkillId(SkillValue(5, 2)) == 5 && SkillLevel(SkillValue(5, 2)) == 2
          && SkillNorm(42) == 0,
          "SK_V encodes the id and level, an unsourced legacy bit does not survive sk_norm");
    Check(SkillNorm(0x001) == SkillValue(8, 1) && SkillNorm(0x002) == SkillValue(11, 2)
          && SkillNorm(0x008) == SkillValue(21, 1) && SkillNorm(0x200) == SkillValue(13, 1),
          "ext sk_norm maps each winmm legacy bit to its closest 2013 skill");
    Loadout e;
    Check(SkillSpend(e, 0, defs) == 0, "an empty loadout spends nothing");
    e.k[0] = SkillValue(5, 2);
    e.s4 = SkillValue(19, 1);
    Check(SkillSpend(e, e.s4, defs) == 5, "the fourth skill adds to the 13 LP budget");
    Check(SkillDeny(5, 2, defs[5], -1, 1, 0, SkillValue(5, 2), 5) == Deny::None,
          "an available skill in a free slot is allowed");
    Check(SkillDeny(5, 3, defs[19], -1, 1, 0, SkillValue(5, 3), 4) == Deny::Invalid,
          "a level past the skill's own table is refused");
    Check(SkillDeny(19, 2, defs[19], 0, -1, 0, SkillValue(19, 2), 3) == Deny::Duplicate,
          "a skill already in another slot is refused");
    Check(SkillDeny(5, 1, defs[19], -1, 1, 0, SkillValue(5, 1), 14) == Deny::Budget,
          "a loadout over 13 LP is refused");
    Check(GunDeny(0, 3, 6, 13) == Deny::None && GunDeny(0, 3, 6, 14) == Deny::Budget
          && GunDeny(0, 7, 6, 4) == Deny::Invalid
          && GunDeny(1, kEmptyRow, 6, 0) == Deny::None,
          "gun picks check the table and the budget, NONE is always a legal row");
    char b[64];
    CostText(b, sizeof b, 0);   Check(!std::strcmp(b, "FREE"), "0 LP reads FREE");
    CostText(b, sizeof b, 4);   Check(!std::strcmp(b, "4 LP"), "a priced row reads n LP");
    LpText(b, sizeof b, -2);    Check(!std::strcmp(b, "0 | 13"), "an overspent LP bar clamps to zero");
    Check(!std::strcmp(SlotHead(GS_PURCH), "PURCHASABLE")
          && !std::strcmp(SlotNoneName(GS_SK3), "NOTHING")
          && !std::strcmp(Roman(2), "II"),
          "the fixed 2013 slot labels and roman levels are stable");

    // ---- names ----------------------------------------------------------------
    char nm[kNameBytes + 2];
    Check(NameClean("  zażółć  gęślą  jaźń  ", nm, sizeof nm, -1) == 17
          && !std::strcmp(nm, "ZAŻÓŁĆ GĘŚLĄ JAŹŃ"),
          "Polish letters upper-case and spaces collapse and trim");
    Check(NameClean("CUSTOM LOADOUT 3", nm, sizeof nm, 2) == 0 && nm[0] == 0,
          "an untouched default label is stored as an empty name");
    Check(NameClean("a<b\"c\\d", nm, sizeof nm, -1) == 4 && !std::strcmp(nm, "ABCD"),
          "the four forbidden characters are dropped");
    Check(NameClean("AAAAAAAAAAAAAAAAAAAAAAAA", nm, sizeof nm, -1) == 20,
          "a name stops at 20 letters");
    Check(NameClean("ĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄĄ", nm, sizeof nm, -1) == 19
          && std::strlen(nm) == static_cast<size_t>(kNameBytes),
          "two-byte letters stop at the 38-byte limit");

    NameEdit ne;
    Check(NameInsert(ne, 'a') && ne.cp[0] == 'A' && ne.n == 1,
          "typing upper-cases the inserted letter");
    Check(!NameInsert(ne, '<') && ne.n == 1, "a forbidden code point is refused");
    ne.sel = true;
    NameUnselect(ne, true);
    Check(ne.n == 0, "typing over the selected default clears it");
    NameInsert(ne, 'A'); NameInsert(ne, 'B');
    ne.cur = 1;
    NameDelete(ne, true);
    NameUtf8(nm, sizeof nm, ne, 0, ne.n);
    Check(!std::strcmp(nm, "B"), "backspace deletes the letter before the cursor");
    const uint32_t pad[3] = { 'A', 'B', 'C' };
    ne.cur = ne.n;
    NamePadLetter(ne, 1, pad, 3);
    NamePadLetter(ne, 1, pad, 3);
    NameUtf8(nm, sizeof nm, ne, 0, ne.n);
    Check(!std::strcmp(nm, "BB"), "the pad walks an existing letter and appends a new one at the end");
    ne.sel = true;
    NameText(nm, sizeof nm, ne, 0);
    Check(std::strstr(nm, "#8C8C8C") && std::strstr(nm, "_"),
          "a selected default is grey with a blinking cursor");

    // ---- launcher rev supersession ---------------------------------------------
    Check(LauncherFileRev("{\"format\":1,\"rev\":1700000000123,\"launcher_rev\":99,\"custom\":[]}")
              == 1700000000123
          && AppliedLauncherRev("{\"format\":1,\"rev\":1700000000123,\"launcher_rev\":99}")
              == 99,
          "the launcher rev and the last applied rev are read from their own root keys");
    Check(LauncherFileRev("{\"launcher_rev\":42,\"rev\":7}") == 7,
          "the applied key never masquerades as the launcher file rev");
    Check(AppliedLauncherRev("{\"format\":1,\"rev\":5,\"launcher_rev\" :  128,\"active\":{")
              == 128,
          "a spaced rev is read, including from a file cut mid-object");
    Check(LauncherFileRev("{\"rev\":\"9\"}") == 0 && AppliedLauncherRev("{\"rev\":9}") == 0
          && AppliedLauncherRev("{\"launcher_rev\":-4}") == 0,
          "a non-numeric, missing or negative rev is no rev");
    Check(!SupersedeLauncher(99, 99) && !SupersedeLauncher(100, 99)
          && SupersedeLauncher(99, 100),
          "only a newer launcher file supersedes a saved game edit");

    // ---- launcher JSON reader --------------------------------------------------
    char js[] = "{\"format\":1,\"rev\":1700000000123,\"launcher_rev\":7,"
                "\"active\":{\"kind\":\"custom\",\"i\":2},"
                "\"custom\":[{\"name\":\"A\"},{\"lp\":13}]}";
    JsonDoc doc;
    Check(doc.Parse(js, std::strlen(js)) && doc.Type(doc.Root()) == JsonType::Object
          && LauncherFileRev(doc) == 1700000000123 && AppliedLauncherRev(doc) == 7,
          "the bounded reader accepts the launcher file shape at the root");
    Check(doc.Type(doc.Get(doc.Get(doc.Root(), "active"), "i")) == JsonType::Number
          && JsonInt(doc, doc.Get(doc.Get(doc.Root(), "active"), "i")) == 2
          && doc.Type(doc.At(doc.Get(doc.Root(), "custom"), 1)) == JsonType::Object,
          "object keys and array indexes both resolve through the parsed nodes");
    char rootArray[] = "[]";
    char cut[] = "{\"format\":1,\"rev\":5,\"custom\":[";
    Check(!doc.Parse(rootArray, std::strlen(rootArray))
          && !doc.Parse(cut, std::strlen(cut)),
          "a non-object root and a cut file are refused");
    char deep[128];
    { char* p = deep; *p++ = '{'; for (int i = 0; i < 10; ++i) { std::memcpy(p, "\"a\":{", 5); p += 5; }
      *p++ = '}'; for (int i = 0; i < 10; ++i) *p++ = '}'; *p = 0; }
    Check(!doc.Parse(deep, std::strlen(deep)), "nesting past depth 8 is refused");
    char many[4096];
    { size_t o = 0; o += static_cast<size_t>(std::snprintf(many + o, sizeof many - o, "{"));
      for (int i = 0; i < 700; ++i)
          o += static_cast<size_t>(std::snprintf(many + o, sizeof many - o, "\"k%d\":%d,", i, i));
      std::snprintf(many + o, sizeof many - o, "\"last\":1}"); }
    Check(!doc.Parse(many, std::strlen(many)), "more than 640 JSON nodes are refused");

    // ---- launcher export -------------------------------------------------------
    SkillDef launcherDefs[kSkillCount] = {};
    launcherDefs[9] = SkillDef{ 3, { 2, 4, 6 }, 7 };     // CRAFTER
    launcherDefs[19] = SkillDef{ 2, { 1, 3 }, 3 };       // FORTITUDE
    LauncherExportRow lrows[2] = {};
    lrows[0].small.id = "pistol-beretta-supp";
    lrows[0].large.id = "rifle-vepr";
    lrows[0].purch.id = "t2r-launcher";
    lrows[0].skill[0] = SkillValue(9, 2);
    lrows[0].lp = 8;
    lrows[0].name = "ZA\xC5\xBB\xC3\x93\xC5\x81\xC4\x86";
    lrows[1].small.id = "bad\"id";
    lrows[1].skill[0] = SkillValue(19, 9);              // past the skill's table
    lrows[1].name = "SAFE";
    char body[kLauncherBodyMax];
    size_t nbody = BuildLauncherBody(body, sizeof body, lrows, 2, { true, 1 }, launcherDefs);
    Check(nbody < sizeof body, "the exporter fits its bounded body");
    body[nbody] = 0;
    Check(std::strstr(body, "\"active\":{\"kind\":\"custom\",\"i\":1}") != nullptr
          && std::strstr(body, "{\"id\":\"pistol-beretta\",\"supp\":1}") != nullptr
          && std::strstr(body, "{\"id\":\"t2r-launcher\",\"supp\":0}") != nullptr,
          "the active pick, suppressed split and launcher id keep ext spelling");
    Check(std::strstr(body, "{\"id\":\"SK_CRAFTER\",\"lv\":2}") != nullptr
          && std::strstr(body, "\"small\":null,\"large\":null,\"purch\":null,"
                               "\"skills\":[null,null,null,null]") != nullptr,
          "skills use enum tokens; unsafe ids and invalid levels become null");
    char full[kLauncherFileCap];
    const size_t nfull = BuildLauncherFile(full, sizeof full, 1700000000123LL, 42, body);
    Check(nfull < sizeof full && full[nfull - 1] == '\n'
          && std::strstr(full, "\"format\":1,\"rev\":1700000000123,\"launcher_rev\":42,") != nullptr,
          "the whole file keeps the header, applied rev and trailing newline");
    JsonDoc fdoc;
    Check(fdoc.Parse(full, nfull) && LauncherFileRev(fdoc) == 1700000000123LL
          && AppliedLauncherRev(fdoc) == 42
          && fdoc.Text(fdoc.Get(fdoc.At(fdoc.Get(fdoc.Root(), "custom"), 0), "name"))
                 == lrows[0].name,
          "the exported file reads back through the same bounded reader");

    // ---- launcher import decisions ---------------------------------------------
    char wjs[] = "{\"a\":null,\"b\":\"rifle-vepr\","
                 "\"c\":{\"id\":\"pistol-beretta\",\"supp\":true},"
                 "\"d\":\"\",\"e\":{\"id\":\"t2r-launcher\"}}";
    Check(doc.Parse(wjs, std::strlen(wjs)), "the weapon pick fixture parses");
    const int wa = doc.Get(doc.Root(), "a"), wb = doc.Get(doc.Root(), "b");
    const int wc = doc.Get(doc.Root(), "c"), wd = doc.Get(doc.Root(), "d");
    const int we = doc.Get(doc.Root(), "e");
    Check(LauncherWeaponPickFromJson(doc, wa, false).choice == LauncherWeaponChoice::Keep
          && LauncherWeaponPickFromJson(doc, wa, true).choice == LauncherWeaponChoice::None,
          "a null weapon keeps a slot unless the slot allows NONE");
    Check(!std::strcmp(LauncherWeaponPickFromJson(doc, wb, true).spec, "rifle-vepr")
          && !std::strcmp(LauncherWeaponPickFromJson(doc, wc, true).spec,
                          "pistol-beretta-supp"),
          "plain ids and object ids with supp resolve to a live-table spec");
    Check(LauncherWeaponPickFromJson(doc, wd, true).choice == LauncherWeaponChoice::Keep
          && LauncherIsNotForSale(LauncherWeaponPickFromJson(doc, we, true)),
          "empty ids keep the slot and the launcher id is never purchasable");

    char sjs[] = "{\"s\":[{\"id\":\"SK_CRAFTER\",\"lv\":2},"
                 "{\"id\":\"SK_CRAFTER\",\"lv\":1},"
                 "{\"id\":\"SK_FORT\",\"lv\":9},null]}";
    Check(doc.Parse(sjs, std::strlen(sjs)), "the skill pick fixture parses");
    const int sa = doc.Get(doc.Root(), "s");
    uint32_t used = 0;
    const LauncherSkillPick s0 = LauncherSkillPickFromJson(
        doc, doc.At(sa, 0), used, launcherDefs);
    const LauncherSkillPick s1 = LauncherSkillPickFromJson(
        doc, doc.At(sa, 1), used, launcherDefs);
    const LauncherSkillPick s2 = LauncherSkillPickFromJson(
        doc, doc.At(sa, 2), used, launcherDefs);
    const LauncherSkillPick s3 = LauncherSkillPickFromJson(
        doc, doc.At(sa, 3), used, launcherDefs);
    Check(s0.choice == LauncherSkillChoice::Value && s0.id == 9 && s0.lv == 2
          && s1.choice == LauncherSkillChoice::Clear && s2.choice == LauncherSkillChoice::Keep
          && s3.choice == LauncherSkillChoice::Clear,
          "skills accept real levels, clear duplicates and nulls, and keep unknown levels");

    char ajs[] = "{\"active\":{\"kind\":\"custom\",\"i\":2}}";
    Check(doc.Parse(ajs, std::strlen(ajs)), "the active fixture parses");
    const LauncherActivePick ap = LauncherActiveFromJson(doc, 3, 8);
    Check(ap.valid && ap.custom && ap.index == 2, "an in-range custom active pick applies");
    Check(!LauncherActiveFromJson(doc, 1, 8).valid,
          "an out-of-range custom pick is refused");
    char ajsClass[] = "{\"active\":{\"kind\":\"class\",\"i\":5}}";
    Check(doc.Parse(ajsClass, std::strlen(ajsClass)), "the class active fixture parses");
    const LauncherActivePick cls = LauncherActiveFromJson(doc, 2, 8);
    Check(cls.valid && !cls.custom && cls.index == 5,
          "an in-range class pick is accepted");
    Check(!LauncherGateOpen(true, true, false, false)
          && LauncherGateOpen(false, true, true, true)
          && !LauncherGateOpen(false, false, true, false)
          && !LauncherGateOpen(false, false, false, true)
          && LauncherGateOpen(false, false, false, false),
          "the launcher waits for a free page, then applies in a match or a clean menu");
    LauncherStamp stamp;
    Check(LauncherStampChanged(stamp, 10, 20), "an unseen file stamp is new");
    LauncherNoteStamp(stamp, 10, 20);
    Check(!LauncherStampChanged(stamp, 10, 20)
          && LauncherStampChanged(stamp, 11, 20)
          && LauncherStampChanged(stamp, 10, 21),
          "same time and size suppress a re-read; either change reopens the file");

    // ---- detail panel helpers --------------------------------------------------
    Check(Est("AB cd", 10.0f) > 32.39f && Est("AB cd", 10.0f) < 32.41f,
          "the ext's fit estimate ignores nothing but tags and UTF-8 continuations");
    Check(Est("<font color=\"#F0F0F0\">AB</font>", 10.0f) > 15.99f
          && Est("<font color=\"#F0F0F0\">AB</font>", 10.0f) < 16.01f,
          "colour tags are not measured");
    char fit[64];
    Check(!std::strcmp(FitText(fit, sizeof fit, "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
          "ABCDEFGHIJKLMNOPQRSTUVWXYZ", 100.0f, 20.0f), "ABCDEFG..."),
          "an overlong untranslated line is cut at the 0.6-scale budget");
    Check(!std::strcmp(FitText(fit, sizeof fit, "ZABLOKOWANE", "ZABLOKOWANE",
          5000.0f, 20.0f), "ZABLOKOWANE"),
          "a line that fits keeps its source spelling for the engine to translate");
    Check(!std::strcmp(FitText(fit, sizeof fit, "ĄĄĄĄĄĄĄĄĄĄĄĄ", "ĄĄĄĄĄĄĄĄĄĄĄĄ",
          60.0f, 20.0f), "ĄĄĄ..."),
          "a cut never leaves half a UTF-8 letter behind the ellipsis");
    Check(DescScale("one\ntwo", 100.0f, 10.0f, 30.0f) > 0.88f
          && DescScale("one\ntwo", 100.0f, 10.0f, 30.0f) < 0.89f
          && DescScale("one\ntwo", 100.0f, 10.0f, 900.0f) == 1.0f,
          "multi-line descriptions are scaled into their panel and never enlarged");
    int stats[4] = {};
    Check(GunStatsFor("rifle-vepr", stats) && stats[0] == 6 && stats[1] == 5
          && stats[2] == 5 && stats[3] == 7 && !GunStatsFor("no-such-gun", stats),
          "the reduced 2013 stat table is exact and fails closed");
    Check(!std::strcmp(AmmoIcon("bow-explosive"), "hud/weapons/ammo/ammo-arrow-explosive_small.png")
          && !std::strcmp(AmmoIcon("shotgun-pump"), "hud/weapons/ammo/ammo-shotgun_small.png")
          && !std::strcmp(AmmoIcon("pistol-glock"), "hud/weapons/ammo/ammo-pistol-light.png")
          && !std::strcmp(AmmoIcon(nullptr), "hud/weapons/ammo/ammo-rifle-light.png"),
          "ammo icons follow the ext's id-substring order");

    std::printf("gearup13-core: %s\n", fails ? "FAILED" : "all tests passed");
    return fails ? 1 : 0;
}
