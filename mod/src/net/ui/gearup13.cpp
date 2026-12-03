// Native owner for tools/ext/gearup13.c. Everything that is a pure rule (list
// positions, option construction / equality, LP and UTF-8 name rules) lives in
// gearup13-core.hpp; this file supplies the page stack, the widget tree, the
// shared input seams, the 2013 skill / weapon data and the guarded lobby writes.
// It yields while t2r-ext.dll is installed: an ext-pushed page is adopted and
// never pushed twice.

#include "gearup13.hpp"
#include "gearup13-core.hpp"

#include "boot.hpp"
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "engine/locale.hpp"
#include "engine/menu-input.hpp"
#include "engine/ptr.hpp"
#include "engine/widget.hpp"
#include "engine/window.hpp"
#include "gameplay/loadout/weapons.hpp"
#include "log.hpp"             // TO1_LOG must be visible before engine/script.hpp
#include "engine/script.hpp"
#include "engine/text-input.hpp"
#include "net/match/match-liveness.hpp"
#include "net/social/clanperk.hpp"
#include "net/gunlimit/gunlimit.hpp"
#include "net/gunlimit/gunlimit-core.hpp"
#include "net/ui/denynote.hpp"
#include "net/ui/notify.hpp"
#include "net/ui/nrui.hpp"
#include "net/ui/postmatch-screens.hpp"
#include "sid/sid.hpp"

#include <windows.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <string_view>
#include <vector>

namespace net::ui::gearup13 {
namespace {

using namespace core;
namespace nrcore = net::ui::nrui::core;
namespace glcore = net::gunlimit::core;

// ---------------------------------------------------------------------------
// 2013 skill data (tools/ext/skills.c). The table is data, not a rule: the
// spend / availability / encoding rules stay in gearup13-core.hpp.
// ---------------------------------------------------------------------------
struct SkillInfo {
    const char* name;
    const char* slug;
    uint8_t     nlv;
    uint8_t     cost[3];
    uint8_t     avail;
    const char* desc[3];
};

static const SkillInfo kSkills[kSkillCount] = {
    {},
    { "PISTOL AUTO-ZOOM", "zoom", 2, {1, 2}, 3, {"Zoom in while aiming a 9mm, Revolver, Enforcer or Burst Pistol.", "Zoom in further while aiming a 9mm, Revolver, Enforcer or Burst Pistol."} },
    { "EXPLOSION EXPERT", "explosion", 2, {1, 3}, 3, {"The radius of your explosives is 20% bigger. The radius of your Molotovs is 10% bigger.", "The radius of your explosives is 40% bigger. The radius of your Molotovs is 20% bigger."} },
    { "REVIVER", "reviver", 3, {1, 3, 4}, 7, {"Revive fallen teammates 30% faster and with 20% more health.", "Revive fallen teammates 45% faster and with 25% more health. Get 25% more Parts from revives.", "Revive fallen teammates 55% faster and with 30% more health. Get 50% more Parts from revives."} },
    { "BRAWLER", "brawler", 2, {2, 3}, 3, {"Craft modded weapons in half the time and gain 10 health back with each melee hit.", "Craft modded weapons in half the time, they have an additional hit, and gain 10 health back with each melee hit."} },
    { "COVERT TRAINING", "covert", 3, {2, 4, 5}, 7, {"Start with a shiv when you spawn.", "You won't show up in the enemy's listen mode when crouch walking, and start with a shiv when you spawn.", "You can't be marked, won't show up in the enemy's listen mode when crouch walking, and start with a shiv when you spawn."} },
    { "SHARP EARS", "ears", 3, {1, 2, 3}, 7, {"The listen mode meter regenerates 15% faster and you can listen for 20% longer.", "The listen mode meter regenerates 30% faster and you can listen for 20% longer.", "Move quickly while in listen mode. The meter regenerates 35% faster and you can listen for 30% longer."} },
    { "STRATEGIST", "strategist", 3, {1, 4, 5}, 7, {"Know when you've been marked.", "Know when you've been marked and see nearby enemies on the radar.", "Know when you've been marked, see nearby enemies on the radar, and respawn on an ally several seconds early."} },
    { "HAWK-EYED", "hawk", 3, {2, 3, 4}, 7, {"Your marks last 3 seconds longer. Aim at an enemy and press |gen:flashlight| to mark.", "Your marks last 3 seconds longer and marked enemies glow.", "Your marks last 3 seconds longer, marked enemies glow, and enemies close to your target are marked too."} },
    { "CRAFTER", "crafter", 3, {2, 4, 6}, 7, {"Craft items 75% faster.", "Craft items 75% faster. Every 3 items you craft give you a gift box for an ally.", "Craft items 75% faster. Every 2 items you craft give you a gift box for an ally."} },
    { "FIRST-AID TRAINING", "firstaid", 3, {2, 4, 6}, 7, {"Use health kits 75% faster.", "Use health kits 75% faster. Hold E next to an injured teammate to heal them 10 health every second.", "Use health kits 75% faster. Hold E next to an injured teammate to heal them 20 health every second."} },
    { "SHARPSHOOTER", "sharpshooter", 3, {2, 4, 5}, 7, {"Scope sway is reduced by 25% and damage wobble by 20%.", "Scope sway is reduced by 37% and damage wobble by 35%. Get 15 health back for each headshot.", "Scope sway is reduced by 50% and damage wobble by 65%. Get 25 health back for each headshot."} },
    { "MARATHON RUNNER", "marathon", 2, {1, 3}, 3, {"Sprint for 15% longer and sprint regenerates 15% faster.", "Sprint for 30% longer and sprint regenerates 30% faster."} },
    { "COLLECTOR", "collector", 2, {3, 5}, 3, {"Increase the number of Parts you earn by 10%.", "Increase the number of Parts you earn by 20%. (Not Parts from healing teammates.)"} },
    { "EXECUTIONER", "executioner", 3, {1, 3, 4}, 7, {"Earn double the Parts for shiv kills.", "Earn 50% more Parts for special executions, double the Parts for shiv kills, and get 1 extra shiv use every time you craft a shiv.", "Earn double the Parts for special executions and shiv kills, and get 2 extra shiv uses every time you craft a shiv."} },
    { "DAMAGE MARKER", "damage-marker", 2, {2, 4}, 3, {"Any damage you deal marks the target.", "Earn double the Parts for marking, and any damage you deal marks the target."} },
    { "GUNSLINGER", "gunslinger", 2, {2, 4}, 3, {"Pistol ammo is increased by 50% at spawn.", "Pistol ammo is doubled at spawn."} },
    { "BOMB EXPERT", "bomb", 3, {2, 3, 5}, 7, {"Smoke bombs have a very short fuse.", "Placed bombs, thrown smoke bombs and bombs have an even shorter fuse.", "You are immune to the stun of your own smoke bombs. Placed bombs, smoke bombs and bombs have a very short fuse."} },
    { "SCAVENGER", "scavenger", 3, {2, 4, 5}, 7, {"Enemies drop 50% more ammo.", "Automatically pick up ammo and supplies from kills, and enemies drop double the ammo.", "Enemies sometimes drop a crafting item, automatically pick up ammo and supplies from kills, and enemies drop double the ammo."} },
    { "AWARENESS", "awareness", 2, {1, 3}, 3, {"Enemy nametags remain on screen for 5 seconds when you take damage.", "Enemy nametags appear at twice the normal distance and remain on screen for 10 seconds when you take damage."} },
    { "FORTITUDE", "fortitude", 2, {1, 3}, 3, {"Bleed out time is increased by 25%, you crawl a little faster while downed, and earn 25 Parts after healing more than half your health.", "Start with a health kit and carry up to 4. Bleed out time +50%, more downed health, much faster downed crawling, 50 Parts after healing more than half your health."} },
    { "AGILITY", "agility", 2, {2, 4}, 3, {"Crouch walk very quickly.", "You are nearly impossible to hear while moving. Walk, climb and crouch walk very quickly."} },
    { "LONE WOLF", "lone-wolf", 2, {2, 3}, 3, {"Away from your partners (or with them downed): Agility II, Sharpshooter II, and 30 bonus Parts when you down or execute a foe.", "Away from your partners (or with them downed): Agility II, Sharpshooter II, Sharp Ears III, and 60 bonus Parts when you down or execute a foe."} },
    { "SECOND CHANCE", "second-chance", 2, {1, 2}, 3, {"Receive a health kit when you have none and are below 50% health. Get 25% more ammo after dying twice without a down or execution (stacks twice).", "Receive a health kit when you have none and are below 50% health. Get 50% more ammo and 25% cheaper armor after dying twice without a down or execution (stacks twice)."} },
    { "JACK OF ALL TRADES", "jack", 2, {5, 10}, 3, {"Contains Brawler I, Covert Training I, Sharp Ears I, Strategist I and Crafter I (8 LP).", "Contains Explosion Expert I, Reviver I, Brawler I, Covert Training I, Sharp Ears I, Strategist I, Crafter I, First-Aid Training I, Scavenger I and Second Chance I (16 LP)."} },
    { "LUCKY BREAK", "lucky", 3, {2, 3, 4}, 7, {"Upon opening a supply box, receive 50% extra pistol ammo.", "Upon opening a supply box, receive 50% extra pistol ammo, 25% extra long gun ammo and at least 2 crafting ingredients.", "Upon opening a supply box, receive 50% extra pistol ammo, 25% extra long gun ammo and at least 3 crafting ingredients."} },
    { "LETHAL EFFICIENCY", "lethal", 2, {2, 3}, 3, {"Do a faster, low-to-the-ground neck-snap that replaces special executions.", "Do an even faster, low-to-the-ground neck-snap that replaces special executions."} },
    { "COUNTER FIGHTER", "counter", 2, {2, 3}, 3, {"Your counter attack after a dodge can be started 40% longer.", "Your counter attack after a dodge can be started 40% longer, also after a late dodge, and it is ready again sooner."} },
    { "IRON GRIP", "grip", 2, {2, 3}, 3, {"You have 50% more time to break out of a pin or a pull-out.", "You have 50% more time to break out of a pin or a pull-out. Once per life the first pin or pull-out on you is broken for you."} },
    { "BLADE DISCIPLINE", "blade", 2, {1, 3}, 3, {"Your hatchets and tomahawks last 1 hit longer.", "Your hatchets and tomahawks last 1 hit longer. You start with a hatchet when you spawn without a melee weapon."} },
    { "HEAVY HANDS", "heavy", 2, {2, 6}, 3, {"Enemies you down with fists or a blunt weapon bleed out 30% faster.", "Enemies you down with fists or a blunt weapon bleed out 30% faster. A blunt weapon finisher kills outright."} },
    { "STEADY STANCE", "steady", 2, {1, 2}, 3, {"You recover at once when your blow is parried: the parrier's head start is gone.", "You recover at once when your blow is parried. Contextual weapon takedowns do not wear your weapon."} },
    { "BOXER'S FOOTWORK", "footwork", 3, {2, 4, 6}, 7, {"Your dodge is ready again 10% sooner.", "Your dodge is ready again 15% sooner.", "Your dodge is ready again 20% sooner."} },
};

static SkillDef g_defs[kSkillCount];
static const char* SkillIcon(int id) noexcept
{
    const SkillInfo& s = kSkills[id > 0 && id < kSkillCount ? id : 0];
    static char path[kSkillCount][96];
    static bool built = false;
    if (!built) {
        built = true;
        for (int i = 1; i < kSkillCount; ++i)
            std::snprintf(path[i], sizeof path[i], "streaming/t2r/icons/skill-%s.png", kSkills[i].slug);
    }
    (void)s;
    return path[id > 0 && id < kSkillCount ? id : 0];
}

static void InitDefs()
{
    static bool done = false;
    if (done) return;
    done = true;
    for (int i = 1; i < kSkillCount; ++i) {
        g_defs[i].nlv = kSkills[i].nlv;
        g_defs[i].avail = kSkills[i].avail;
        for (int k = 0; k < 3; ++k) g_defs[i].cost[k] = kSkills[i].cost[k];
    }
}

// Do not call this SkillId: that shadows core::SkillId(value) and silently
// turns every skill decode into an enum cast.
enum SkillKey {
    SK_ZOOM = 1, SK_EXPLO, SK_REVIVER, SK_BRAWLER, SK_COVERT, SK_EARS, SK_STRAT,
    SK_HAWK, SK_CRAFTER, SK_FAT, SK_SHARP, SK_MARATHON, SK_COLLECTOR, SK_EXEC,
    SK_DMGMARK, SK_GUNSLINGER, SK_BOMB, SK_SCAV, SK_AWARE, SK_FORT, SK_AGILITY,
    SK_LONEWOLF, SK_SECOND, SK_JACK, SK_LUCKY, SK_LETHAL, SK_RIPOSTE, SK_GRIP,
    SK_BLADE, SK_HEAVY, SK_STEADY, SK_FOOTWORK,
};

static constexpr uintptr_t kPreferredBase = 0x180000000ULL;
static const char* const GU_EMPTY_ICON = "hud/weapon-cross/empty-slot.svg";
static const char* const GU_NONE_ICON = "streaming/t2r/icons/blocked.png";

// ---------------------------------------------------------------------------
// Live weapon tables, with a static fallback. The ext read these tables for
// names, icons, LP and suppressed variants. Native reads are VirtualQuery
// checked; a game update that moves them just loses the extra rows.
// ---------------------------------------------------------------------------
struct RowInfo {
    const char* name = "";
    const char* icon = GU_EMPTY_ICON;
    const char* sid  = "";
    const char* desc = "";
    int         lp   = 0;
    uint32_t    start = 0;
    uint32_t    buy = 0;
    uint32_t    ammoCost = 0;
    uint32_t    ammoAmount = 0;
    bool        live = false;
};

// ext VMA() addresses are relative to the winmm image, not the game exe (the
// ext lives in winmm and resolves its own module). This module is the winmm
// proxy, so use our own image base the same way the ext used its caller's.
// When this build has no such tables the readability checks fail closed and
// Row() falls back to the static weapon table.
static uintptr_t VmBase() noexcept
{
    HMODULE self = nullptr;
    if (::GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS
        | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&VmBase), &self) && self)
        return reinterpret_cast<uintptr_t>(self);
    if (HMODULE w = ::GetModuleHandleW(L"winmm.dll"))
        return reinterpret_cast<uintptr_t>(w);
    return reinterpret_cast<uintptr_t>(::GetModuleHandleW(nullptr));
}
static uintptr_t Va(uintptr_t vma) noexcept { return VmBase() + (vma - kPreferredBase); }
static uintptr_t TableVa(int ws) noexcept
{
    return Va(ws == 0 ? 0x1800A0DB0ULL : ws == 1 ? 0x1800A0E90ULL : 0x1800A0F40ULL);
}
static size_t RowStride(int ws) noexcept { return ws == 2 ? 0x40 : 0x38; }
static gameplay::weapons::Slot StaticSlot(int ws) noexcept
{
    return ws == 0 ? gameplay::weapons::Slot::Primary
        : ws == 1 ? gameplay::weapons::Slot::Secondary
        : gameplay::weapons::Slot::Purchasable;
}

static int StaticCount(int ws) noexcept { return gameplay::weapons::Count(StaticSlot(ws)); }

static bool TableCounts(uint32_t out[3]) noexcept
{
    const uintptr_t p = Va(0x1800A0DA4ULL);
    if (!engine::ptr::Readable(p, 12)) return false;
    const uint32_t* c = reinterpret_cast<const uint32_t*>(p);
    if (c[0] > 64 || c[1] > 64 || c[2] > 64) return false;
    for (int i = 0; i < 3; ++i) out[i] = c[i];
    return true;
}
static int Count(int ws) noexcept
{
    uint32_t c[3] = {};
    return TableCounts(c) ? static_cast<int>(c[ws]) : StaticCount(ws);
}

static const char* SafeStr(const void* p) noexcept
{
    if (!p) return nullptr;
    return engine::ptr::Readable(reinterpret_cast<uintptr_t>(p), 1)
        ? static_cast<const char*>(p) : nullptr;
}

static int ClampedLp(int v) noexcept { return v >= 0 && v <= kLpTotal ? v : kLpTotal + 1; }

static RowInfo Row(int ws, uint32_t row) noexcept
{
    const uintptr_t t = TableVa(ws);
    const size_t stride = RowStride(ws);
    if (row < static_cast<uint32_t>(Count(ws)) && engine::ptr::Readable(t + row * stride, stride)) {
        const uint8_t* r = reinterpret_cast<const uint8_t*>(t + row * stride);
        const char* name = SafeStr(*reinterpret_cast<void* const*>(r + 0x00));
        const char* icon = SafeStr(*reinterpret_cast<void* const*>(r + 0x08));
        const char* sid  = SafeStr(*reinterpret_cast<void* const*>(r + 0x10));
        if (name || sid) {
            RowInfo v;
            v.name = name ? name : "";
            v.icon = icon ? icon : GU_EMPTY_ICON;
            v.sid = sid ? sid : "";
            v.lp = ClampedLp(*reinterpret_cast<const int*>(r + 0x18));
            v.desc = ws == 2 ? SafeStr(*reinterpret_cast<void* const*>(r + 0x30))
                : SafeStr(*reinterpret_cast<void* const*>(r + 0x28));
            if (!v.desc) v.desc = "";
            if (ws == 2) {
                v.start = *reinterpret_cast<const uint32_t*>(r + 0x1c);
                v.buy = *reinterpret_cast<const uint32_t*>(r + 0x20);
                v.ammoCost = *reinterpret_cast<const uint32_t*>(r + 0x24);
                v.ammoAmount = *reinterpret_cast<const uint32_t*>(r + 0x28);
            }
            v.live = true;
            return v;
        }
    }
    RowInfo v;
    if (static_cast<int>(row) >= StaticCount(ws)) return v;
    const gameplay::weapons::View w = gameplay::weapons::Get(StaticSlot(ws), static_cast<int>(row));
    v.name = w.name;
    v.icon = w.icon;
    v.sid = w.sid;
    v.desc = w.desc;
    v.lp = static_cast<int>(w.lpCost);
    v.start = w.startingAmmoAmount;
    v.buy = w.buyCost;
    v.ammoCost = w.ammoCost;
    v.ammoAmount = w.ammoAmount;
    return v;
}

static bool HasRow(int ws, uint32_t row) noexcept
{
    if (row == kEmptyRow) return true;
    // A reduced live table still leaves the static rows selectable (Row() falls
    // back to them); do not invalidate a saved loadout just because it has no
    // live record this build.
    return row < static_cast<uint32_t>(Count(ws))
        || row < static_cast<uint32_t>(StaticCount(ws));
}

static int FindRowSid(int ws, const char* sid) noexcept
{
    if (!sid || !*sid) return -1;
    const int n = Count(ws);
    for (int i = 0; i < n; ++i) {
        const RowInfo r = Row(ws, static_cast<uint32_t>(i));
        if (r.sid && (!std::strcmp(r.sid, sid) || !std::strcmp(r.sid, sid + 4))) return i;
    }
    return -1;
}
static int FindRowSidLoose(int ws, const char* sid) noexcept
{
    if (!sid || !*sid) return -1;
    const int a = FindRowSid(ws, sid);
    if (a >= 0) return a;
    const char* dash = std::strstr(sid, "-supp");
    if (dash) {
        std::string base(sid, static_cast<size_t>(dash - sid));
        return FindRowSid(ws, base.c_str());
    }
    return -1;
}

static int SuppRow(int ws, int row) noexcept
{
    if (row < 0) return -1;
    const RowInfo base = Row(ws, static_cast<uint32_t>(row));
    if (!base.sid || !*base.sid) return -1;
    char want[96];
    std::snprintf(want, sizeof want, "%s-supp", base.sid);
    const int n = Count(ws);
    for (int i = row + 1; i < n; ++i) {
        const RowInfo r = Row(ws, static_cast<uint32_t>(i));
        if (r.sid && !std::strcmp(r.sid, want)) return i;
    }
    return -1;
}

static OptionSources Sources(int slot) noexcept
{
    OptionSources s;
    s.base[0] = std::min(Count(0), 40);
    s.base[1] = std::min(Count(1), 40);
    s.purch = std::min(Count(2), 40);
    s.large = Count(0) > 0 && engine::ptr::Readable(TableVa(0), 0x20);
    s.skillCount = kSkillCount;
    static int supp[2][40];
    static bool built = false;
    if (!built) {
        built = true;
        for (int ws = 0; ws < 2; ++ws)
            for (int i = 0; i < 40; ++i) supp[ws][i] = -1;
    }
    for (int ws = 0; ws < 2; ++ws)
        for (int i = 0; i < s.base[ws]; ++i)
            supp[ws][i] = SuppRow(ws, i);
    s.supp = (slot == GS_SMALL || slot == GS_LARGE) ? supp[SlotWeapon(slot)] : nullptr;
    return s;
}

// ---------------------------------------------------------------------------
// Saved custom loadouts, names and the fourth skill file.
// ---------------------------------------------------------------------------
struct Store {
    bool loaded = false, namesLoaded = false, skillsLoaded = false;
    Loadout custom[kCustomMax];
    uint64_t s4[kCustomMax] = {};
    char     names[kCustomMax][kNameBytes + 2] = {};
    int      n = kCustom;
    int      active = 0;
    // ext t2r-loadout.txt header: the table base counts the file was saved
    // with, and whether the El Diablo / Frontier rows were present. Kept as
    // read so a native rewrite does not make the ext remap another build's
    // suppressed or purchasable rows.
    uint32_t hdrBase[2] = {};
    int      hdrDiablo = 0, hdrFrontier = 0;
};
static Store g_store;

static void DefaultCustom(Loadout& l) noexcept
{
    l = Loadout{};
    l.w[0] = kEmptyRow; l.w[1] = 0; l.w[2] = kEmptyRow;
}

struct ClassDef {
    const char* name;
    const char* desc;
    const char* w[3];
    Loadout     lo;
    uint64_t    s4;
};
static const ClassDef kClasses[kClassCount] = {
    { "COMMANDO", "Front line fighter. Chews through enemies at close range with a full-auto rifle, a shorty and a pump shotgun, revives fast and bleeds out slower.",
      { "rifle-mpx5", "shotgun-shorty", "shotgun-remington-pump" },
      { {0, 0, 0}, {SkillValue(SK_MARATHON, 1), SkillValue(SK_REVIVER, 2), SkillValue(SK_AWARE, 1)} }, SkillValue(SK_FORT, 1) },
    { "MARKSMAN", "Picks targets from afar. A hunting rifle, a Military Sniper in the back pocket, a steady aim, sharp ears and an eye for marking.",
      { "rifle-remington-bolt", "pistol-revolver-taurus", "rifle-milsniper" },
      { {0, 0, 0}, {SkillValue(SK_SHARP, 2), SkillValue(SK_HAWK, 1), SkillValue(SK_STRAT, 1)} }, SkillValue(SK_EARS, 1) },
    { "SHADOW", "Moves unheard and kills silently. A bow and a crossbow, a 9mm and a shiv, invisible to listen mode while crouched.",
      { "bow-ellie", "pistol-beretta", "crossbow" },
      { {0, 0, 0}, {SkillValue(SK_COVERT, 2), SkillValue(SK_EARS, 1), SkillValue(SK_AGILITY, 1)} }, 0 },
    { "SUPPORT", "Keeps the group alive. A semi-auto rifle for cover fire, a double barrel for trouble, fast health kits, quick revives and quick crafting.",
      { "rifle-m14-semi", "pistol-beretta", "shotgun-baserri-over-under" },
      { {0, 0, 0}, {SkillValue(SK_REVIVER, 2), SkillValue(SK_FAT, 2), SkillValue(SK_CRAFTER, 1)} }, SkillValue(SK_SECOND, 1) },
    { "RECON", "Scouts ahead and calls the targets. A lever-action rifle, an Enforcer and a silenced Specter, marks that last, radar and a fast step.",
      { "rifle-frontier", "pistol-cz75-enforcer", "rifle-galil" },
      { {0, 0, 0}, {SkillValue(SK_HAWK, 1), SkillValue(SK_STRAT, 2), SkillValue(SK_MARATHON, 1)} }, 0 },
    { "BARRAGE", "Wins with firepower and bombs. A Variable Rifle, a Shorty and an Assault Rifle, with bigger blasts, bombs that go off sooner and faster crafting.",
      { "rifle-vepr", "shotgun-shorty", "rifle-assault-firefly-ellie-player" },
      { {0, 0, 0}, {SkillValue(SK_BOMB, 2), SkillValue(SK_EXPLO, 1), SkillValue(SK_CRAFTER, 1)} }, SkillValue(SK_FORT, 1) },
    { "SALVO", "Volleys of fire. A Burst Rifle and a Burst Pistol with a scoped El Diablo for the pick-off, a steady aim and plenty of pistol ammo.",
      { "rifle-burst", "pistol-glock", "pistol-el-diablo" },
      { {0, 0, 0}, {SkillValue(SK_GUNSLINGER, 2), SkillValue(SK_SHARP, 1), SkillValue(SK_FORT, 1)} }, 0 },
    { "SUPPRESSION", "Silenced firepower. A suppressed Full-Auto Rifle and a suppressed 9mm: shoot without lighting up the enemy radar, hidden from listen mode while crouched.",
      { "rifle-mpx5-supp", "pistol-beretta-supp", nullptr },
      { {0, 0, 0}, {SkillValue(SK_COVERT, 2), SkillValue(SK_AGILITY, 1), SkillValue(SK_EARS, 1)} }, SkillValue(SK_STRAT, 1) },
};

static Loadout g_classResolved[kClassCount];
static bool    g_classBuilt = false;

static void ResolveClasses()
{
    if (g_classBuilt) return;
    g_classBuilt = true;
    for (int c = 0; c < kClassCount; ++c) {
        g_classResolved[c] = kClasses[c].lo;
        for (int s = 0; s < 3; ++s) {
            const int row = FindRowSidLoose(s, kClasses[c].w[s]);
            g_classResolved[c].w[s] = row >= 0 ? static_cast<uint32_t>(row) : (s == 1 ? 0u : kEmptyRow);
        }
    }
}

static uint64_t g_s4Current = 0;      // the fourth skill is kept outside winmm's lobby object
static int      g_level[kSkillCount] = {};

static int SkillCost(int id, int lv) noexcept
{
    return id > 0 && id < kSkillCount && lv >= 1 && lv <= g_defs[id].nlv ? g_defs[id].cost[lv - 1] : 0;
}
static bool SkillUnlocked(int id, int lv) noexcept
{
    return id > 0 && id < kSkillCount && lv >= 1 && lv <= g_defs[id].nlv
        && (g_defs[id].avail & (1u << (lv - 1))) != 0;
}
static const char* SkillDescription(int id, int lv) noexcept
{
    if (id <= 0 || id >= kSkillCount || lv < 1 || lv > 3) return "";
    // The ext writes the engine's glyph tag into the 2013 description; the
    // locale table keeps the English source untouched for that one line.
    return kSkills[id].desc[lv - 1] ? kSkills[id].desc[lv - 1] : "";
}
static void DefaultLevels()
{
    for (int id = 1; id < kSkillCount; ++id) {
        g_level[id] = 1;
        for (int lv = 1; lv <= g_defs[id].nlv; ++lv)
            if (g_defs[id].avail & (1u << (lv - 1))) { g_level[id] = lv; break; }
    }
}

static int LoadoutCost(const Loadout& l) noexcept
{
    int cost = 0;
    for (int ws = 0; ws < 3; ++ws)
        if (l.w[ws] != kEmptyRow && l.w[ws] < static_cast<uint32_t>(Count(ws)))
            cost += ClampedLp(Row(ws, l.w[ws]).lp);
    cost += SkillSpend(l, l.s4, g_defs);
    return cost;
}
static bool ValidLoadout(const Loadout& l) noexcept
{
    for (int ws = 0; ws < 3; ++ws)
        if (!HasRow(ws, l.w[ws])) return false;
    for (int k = 0; k < 3; ++k) {
        const uint64_t v = SkillNorm(l.k[k]);
        const int id = SkillId(v), lv = SkillLevel(v);
        if (id && !SkillUnlocked(id, lv)) return false;
    }
    const uint64_t s4v = SkillNorm(l.s4);
    const int s4 = SkillId(s4v), s4lv = SkillLevel(s4v);
    if (s4 && !SkillUnlocked(s4, s4lv)) return false;
    return LoadoutCost(l) <= kLpTotal;
}

static void NamesLoad()
{
    if (g_store.namesLoaded) return;
    g_store.namesLoaded = true;
    FILE* f = engine::exe_side::Open("t2r-loadout-names.txt", "rb");
    if (!f) return;
    char line[256];
    for (int i = 0; i < kCustomMax && fgets(line, sizeof line, f); ++i) {
        for (char* c = line; *c; ++c) if (*c == '\r' || *c == '\n') { *c = 0; break; }
        NameClean(line, g_store.names[i], sizeof g_store.names[i], i);
    }
    fclose(f);
}
static void NamesSave()
{
    FILE* f = engine::exe_side::Open("t2r-loadout-names.txt", "wb");
    if (!f) return;
    for (int i = 0; i < kCustomMax; ++i) {
        fputs(g_store.names[i], f);
        fputc('\n', f);
    }
    fclose(f);
    engine::exe_side::Forget("t2r-loadout-names.txt");
}
static bool SetName(int slot, const char* name, const char* why)
{
    if (slot < 0 || slot >= kCustomMax) return false;
    NamesLoad();
    char clean[kNameBytes + 2] = {};
    NameClean(name, clean, sizeof clean, slot);
    if (!std::strcmp(clean, g_store.names[slot])) return false;
    TO1_LOG("gearup13: custom %d '%s' -> '%s' (%s)\n", slot + 1,
        g_store.names[slot][0] ? g_store.names[slot] : "(default)",
        clean[0] ? clean : "(default)", why);
    std::snprintf(g_store.names[slot], sizeof g_store.names[slot], "%s", clean);
    NamesSave();
    return true;
}
static const char* LoadoutNameText(int idx, char* out, size_t cap)
{
    const int slot = SlotOfIndex(idx);
    if (slot >= 0) {
        NamesLoad();
        if (g_store.names[slot][0]) std::snprintf(out, cap, "%s", g_store.names[slot]);
        else std::snprintf(out, cap, "CUSTOM LOADOUT %d", slot + 1);
    } else {
        const int c = ClassOfIndex(idx);
        std::snprintf(out, cap, "%s", kClasses[c >= 0 && c < kClassCount ? c : 0].name);
    }
    return out;
}

static void SkillsLoad()
{
    if (g_store.skillsLoaded) return;
    g_store.skillsLoaded = true;
    FILE* f = engine::exe_side::Open("t2r-skills.txt", "rb");
    if (!f) return;
    char tag[16] = {};
    if (fscanf(f, "%15s", tag) != 1 || std::strcmp(tag, "T2RSK1")) { fclose(f); return; }
    for (int i = 0; i < kCustomMax; ++i) {
        unsigned long long v = 0;
        if (fscanf(f, "%llx", &v) != 1) break;
        g_store.s4[i] = SkillNorm(static_cast<uint64_t>(v));
    }
    fclose(f);
}
static void SkillsSave()
{
    FILE* f = engine::exe_side::Open("t2r-skills.txt", "wb");
    if (!f) return;
    fprintf(f, "T2RSK1\n");
    for (int i = 0; i < kCustomMax; ++i)
        fprintf(f, "%llx\n", static_cast<unsigned long long>(g_store.s4[i]));
    fclose(f);
    engine::exe_side::Forget("t2r-skills.txt");
}
static void StoreLoad()
{
    InitDefs();
    ResolveClasses();
    DefaultLevels();
    if (g_store.loaded) return;
    g_store.loaded = true;
    for (int i = 0; i < kCustomMax; ++i) DefaultCustom(g_store.custom[i]);
    g_store.n = kCustom;
    g_store.active = 0;

    FILE* f = engine::exe_side::Open("t2r-loadout.txt", "rb");
    if (!f) return;
    char tag[16] = {};
    int act = 0;
    if (fscanf(f, "%15s %d", tag, &act) != 2) { fclose(f); return; }
    int ver = 0;
    if (std::sscanf(tag, "T2RLO%d", &ver) != 1 || ver < 1 || ver > 8) { fclose(f); return; }
    // The ext writes the base row counts and row presences so another build can
    // remap suppressed / purchasable rows. We cannot reconstruct base counts
    // without the private table descriptor: keep what the file says and write
    // it back unchanged instead of stamping our static counts over it.
    g_store.hdrBase[0] = static_cast<uint32_t>(Count(0));
    g_store.hdrBase[1] = static_cast<uint32_t>(Count(1));
    g_store.hdrDiablo = ver <= 2 ? 1 : 0;
    g_store.hdrFrontier = g_store.hdrBase[0] == 9 ? 1 : 0;
    if (ver >= 4) {
        unsigned b0 = 0, b1 = 0;
        if (fscanf(f, "%u %u", &b0, &b1) != 2 || b0 > 16 || b1 > 16) { fclose(f); return; }
        g_store.hdrBase[0] = b0; g_store.hdrBase[1] = b1;
    }
    if (ver >= 5 && fscanf(f, "%d", &g_store.hdrDiablo) != 1) g_store.hdrDiablo = 0;
    if (ver >= 7 && fscanf(f, "%d", &g_store.hdrFrontier) != 1) g_store.hdrFrontier = 0;
    const int nload = ver >= 2 ? kCustomMax : 1;
    if (ver < 2) act = 0;
    for (int i = 0; i < nload; ++i) {
        if (i == kCustom) {
            char mt[8] = {};
            int more = 0, moreActive = 0;
            if (fscanf(f, "%7s %d %d", mt, &more, &moreActive) != 3 || std::strcmp(mt, "MORE")) break;
            g_store.n = std::clamp(more, kCustom, kCustomMax);
            act = moreActive;
        }
        Loadout l;
        unsigned long long k0 = 0, k1 = 0, k2 = 0;
        if (fscanf(f, "%u %u %u %llx %llx %llx", &l.w[0], &l.w[1], &l.w[2], &k0, &k1, &k2) != 6) break;
        l.k[0] = SkillNorm(k0);
        l.k[1] = SkillNorm(k1);
        l.k[2] = SkillNorm(k2);
        if (l.w[1] == kEmptyRow) l.w[1] = 0;   // a secondary is mandatory
        if (ValidLoadout(l)) g_store.custom[i] = l;
    }
    fclose(f);
    SkillsLoad();
    if (SlotOfIndex(act) >= 0 || ClassOfIndex(act) >= 0) g_store.active = act;
    const int curSlot = SlotOfIndex(g_store.active);
    g_s4Current = curSlot >= 0 ? g_store.s4[curSlot]
        : (ClassOfIndex(g_store.active) >= 0 ? kClasses[ClassOfIndex(g_store.active)].s4 : 0);
}
static void StoreSave()
{
    FILE* f = engine::exe_side::Open("t2r-loadout.txt", "wb");
    if (!f) return;
    fprintf(f, "T2RLO8 %d %u %u %d %d\n",
        g_store.active < kFirstExtra ? g_store.active : 0,
        g_store.hdrBase[0], g_store.hdrBase[1], g_store.hdrDiablo, g_store.hdrFrontier);
    for (int i = 0; i < g_store.n; ++i) {
        if (i == kCustom) fprintf(f, "MORE %d %d\n", g_store.n, g_store.active);
        fprintf(f, "%u %u %u %llx %llx %llx\n", g_store.custom[i].w[0], g_store.custom[i].w[1],
            g_store.custom[i].w[2], static_cast<unsigned long long>(g_store.custom[i].k[0]),
            static_cast<unsigned long long>(g_store.custom[i].k[1]),
            static_cast<unsigned long long>(g_store.custom[i].k[2]));
    }
    fclose(f);
    engine::exe_side::Forget("t2r-loadout.txt");
    SkillsSave();
}

static const Loadout& SavedLoadout(int idx, uint64_t& s4)
{
    StoreLoad();
    const int slot = SlotOfIndex(idx);
    if (slot >= 0) { s4 = g_store.s4[slot]; return g_store.custom[slot]; }
    const int c = ClassOfIndex(idx);
    s4 = kClasses[c >= 0 && c < kClassCount ? c : 0].s4;
    return g_classResolved[c >= 0 && c < kClassCount ? c : 0];
}
static Loadout Current() noexcept;

// gu_list_lo: while the player edits the active custom, the list preview shows
// the live lobby loadout (g_lo[] catches up twice a second in the ext).
static const Loadout& ListLoadout(int idx, Loadout& tmp, uint64_t& s4)
{
    if (idx == g_store.active && SlotOfIndex(idx) >= 0
        && postmatch::Lo() != postmatch::LoState::Match && !net::match::liveness::Live()) {
        tmp = Current();
        s4 = tmp.s4;
        return tmp;
    }
    return SavedLoadout(idx, s4);
}
static Loadout Current() noexcept
{
    Loadout l;
    DefaultCustom(l);
    uint8_t* o = engine::lobby::RawObject();
    if (o && engine::ptr::Readable(reinterpret_cast<uintptr_t>(o) + 0x2c58, 0x30)) {
        std::memcpy(l.w, o + 0x2c58, 12);
        std::memcpy(l.k, o + 0x2c78, 24);
    }
    l.s4 = g_s4Current;
    return l;
}
static bool WriteLobby(const Loadout& l, bool forced) noexcept
{
    if (!forced && !ValidLoadout(l)) return false;
    uint8_t* o = engine::lobby::RawObject();
    if (!o || !engine::ptr::Writable(reinterpret_cast<uintptr_t>(o) + 0x2c58, 0x30)) return false;
    std::memcpy(o + 0x2c58, l.w, 12);
    std::memcpy(o + 0x2c78, l.k, 24);
    *reinterpret_cast<uint64_t*>(o + 0x2c70) = l.k[0] | l.k[1] | l.k[2];
    g_s4Current = l.s4;
    const int slot = SlotOfIndex(g_store.active);
    if (slot >= 0) { g_store.s4[slot] = l.s4; SkillsSave(); }
    return true;
}

// A mid-match change must not touch the current life: the snapshot is restored
// every frame until the spawn consumes the pending pick (the ext's lo_snap_*).
struct Snapshot { bool ok = false; uint8_t w[12] = {}, k[24] = {}; uint64_t mask = 0; };
static Snapshot g_snap;
static int g_pending = 0;   // loadout index + 1, 0 = none

static void SnapTake()
{
    g_snap = Snapshot{};
    uint8_t* o = engine::lobby::RawObject();
    if (!o || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(o) + 0x2c58, 0x30)) return;
    std::memcpy(g_snap.w, o + 0x2c58, 12);
    std::memcpy(g_snap.k, o + 0x2c78, 24);
    g_snap.mask = *reinterpret_cast<uint64_t*>(o + 0x2c70);
    g_snap.ok = true;
}
static void SnapTick()
{
    if (g_pending && !engine::lobby::InMatch()) {
        const int idx = g_pending - 1;
        uint64_t s4 = 0;
        const Loadout& l = SavedLoadout(idx, s4);
        Loadout copy = l; copy.s4 = s4;
        WriteLobby(copy, true);
        TO1_LOG("gearup13: pending change %d applied after the match\n", idx);
        g_pending = 0;
        g_snap.ok = false;
        postmatch::NoteLoadoutApplied();
        return;
    }
    if (!g_snap.ok || !g_pending) return;
    uint8_t* o = engine::lobby::RawObject();
    if (!o || !engine::ptr::Writable(reinterpret_cast<uintptr_t>(o) + 0x2c58, 0x30)) return;
    if (std::memcmp(g_snap.w, o + 0x2c58, 12) || std::memcmp(g_snap.k, o + 0x2c78, 24)
        || g_snap.mask != *reinterpret_cast<uint64_t*>(o + 0x2c70)) {
        std::memcpy(o + 0x2c58, g_snap.w, 12);
        std::memcpy(o + 0x2c78, g_snap.k, 24);
        *reinterpret_cast<uint64_t*>(o + 0x2c70) = g_snap.mask;
    }
}

static void NameEnd(bool save, const char* why);
static void SelectLoadout(int idx, bool edit);

// ---------------------------------------------------------------------------
// Page state. One page, two views (the ext's G.view 0 = list, 1 = edit).
// ---------------------------------------------------------------------------
struct State {
    bool up = false, nativePushed = false, widgets = false, dirty = true, closing = false;
    int  view = 0, col = 0, lst = 0, slot = GS_LARGE, opt = 0, off = 0;
    int  coff = 0, cloff = 0, wcol = 0, backFrame = 0;
    int  pv = -1, pvWant = 0, pvIgn = -1, pvLastHov = -1, pvLastLst = -1, pvLastWant = -1;
    int  pvPhase = 0;
    float pvAlpha = 1.0f;
    uint64_t repushUntil = 0, closeAt = 0, enterMs = 0, viewT0 = 0, pageT0 = 0;
    uint64_t pvChg = 0, pvT0 = 0;
    bool hSel = true, hUp = true, hDown = true, hLeft = true, hRight = true;
    bool hBack = true, hAct = true, hEsc = true, hR = true, hNext = true, hE = true;
    uint64_t nUp = ~0ULL, nDown = ~0ULL, nPadUp = ~0ULL, nPadDown = ~0ULL;
    int  hovLst = -1, hovSlot = -1, hovOpt = -1, hovLvl = -1, hovTg = -1;
    int  promptAct = -1, clickFrame = -10000;
    bool nameOn = false, nameOwner = false;
    int  nameMode = 0, nameSlot = -1;
    NameEdit ne;
} g;

static Option  g_opts[kMaxOptions];
static int     g_nopt = 0;
static int     g_inSlot[4] = { 0, 0, 0, 0 };
static int     g_promptAct[8] = {};
static int     g_promptN = 0;
static uint64_t g_lastDeny = 0;
static float    g_pageFade = 0.0f;

struct Fader { uint64_t key = 0; uint64_t seen = 0; float v = 0.0f; uint64_t last = 0; };
static std::vector<Fader> g_faders;

static bool NativeOn() noexcept
{
    return !boot::ExtLoaded() && engine::flag::Absent("t2r-no-gearup13.txt");
}

// ---------------------------------------------------------------------------
// loadjson.c: the launcher's two loadout files. This owner runs whenever the
// ext is absent, even if t2r-no-gearup13.txt turned the GEAR UP page off;
// only the loaded ext suppresses it. All rules (file shape, rev supersession,
// weapon / skill picks, gate, stamp) live in gearup13-core.hpp.
// ---------------------------------------------------------------------------
static constexpr char kLjGameFile[]      = "t2r-loadout.json";
static constexpr char kLjLauncherFile[]  = "t2r-loadout-launcher.json";

static bool   g_ljLoaded = false;
static int64_t g_ljApplied = 0;
static uint64_t g_ljTickAt = 0;
static bool   g_ljFirst = true;
static LauncherStamp g_ljSeen;
static std::string g_ljLast;
static volatile LONG g_ljWrBusy = 0;

static bool LauncherOn() noexcept { return !boot::ExtLoaded(); }

static int64_t LjNowMs() noexcept
{
    FILETIME ft;
    ::GetSystemTimeAsFileTime(&ft);
    ULARGE_INTEGER u;
    u.LowPart = ft.dwLowDateTime;
    u.HighPart = ft.dwHighDateTime;
    return static_cast<int64_t>(u.QuadPart / 10000ULL) - 11644473600000LL;
}

// Whole file (<= cap-1 bytes) -> NUL-terminated buf. The read goes through the
// exe-side path but bypasses its presence cache: the launcher may have just
// replaced the file, and a cached "absent" would silently drop a real edit.
static bool LjRead(const char* name, char* buf, size_t cap, size_t& out) noexcept
{
    if (!buf || cap < 2) return false;
    engine::exe_side::Forget(name);
    FILE* f = engine::exe_side::Open(name, "rb");
    if (!f) return false;
    const size_t n = std::fread(buf, 1, cap - 1, f);
    const bool big = std::fgetc(f) != EOF;
    std::fclose(f);
    if (big) return false;
    buf[n] = 0;
    out = n;
    return true;
}

static void LjStateLoad()
{
    if (g_ljLoaded) return;
    g_ljLoaded = true;
    char buf[kLauncherFileMax + 1];
    size_t n = 0;
    if (!LjRead(kLjGameFile, buf, kLauncherFileMax, n)) return;
    // JsonNumberAfterKey also reads the raw key from a PT80 file cut after
    // "custom":[ -- that file does not parse, but its applied rev still counts.
    g_ljApplied = AppliedLauncherRev(std::string_view(buf, n));
}

// loadjson.c lj_user_edit: an edit made here makes any not-yet-applied launcher
// file older than the game. Its rev counts as applied so it cannot overwrite
// the newer in-game edit; the next export publishes that rev to the launcher.
static void UserEdit()
{
    if (!LauncherOn()) return;            // the loaded ext owns its own rev state
    LjStateLoad();
    char buf[kLauncherFileMax + 1];
    size_t n = 0;
    if (!LjRead(kLjLauncherFile, buf, kLauncherFileMax, n)) return;
    const int64_t rev = LauncherFileRev(std::string_view(buf, n));
    if (!SupersedeLauncher(g_ljApplied, rev)) return;
    g_ljApplied = rev;
    TO1_LOG("gearup13: in-game edit after launcher rev %lld - the launcher file is dropped\n",
        static_cast<long long>(rev));
}

struct LjWrite {
    char   path[MAX_PATH];
    char   tmp[MAX_PATH + 8];
    char*  txt;
    size_t len;
    int    cls, idx;
};

static DWORD WINAPI LjWriteWorker(LPVOID u)
{
    LjWrite* w = static_cast<LjWrite*>(u);
    FILE* f = w->txt ? std::fopen(w->tmp, "wb") : nullptr;
    bool ok = false;
    if (f) {
        const size_t n = std::fwrite(w->txt, 1, w->len, f);
        std::fclose(f);
        ok = n == w->len && ::MoveFileExA(w->tmp, w->path,
            MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH);
        if (!ok) ::DeleteFileA(w->tmp);
    }
    if (ok) {
        engine::exe_side::Forget(kLjGameFile);
        TO1_LOG("gearup13: t2r-loadout.json written (%d custom loadouts, active %s %d)\n",
            g_store.n, w->cls ? "class" : "custom", w->idx + 1);
    }
    if (w->txt) std::free(w->txt);
    std::free(w);
    ::InterlockedExchange(&g_ljWrBusy, 0);
    return 0;
}

static void LjExport(bool force)
{
    if (!LauncherOn()) return;
    char body[kLauncherBodyMax];
    LauncherExportRow rows[kCustomMax] = {};
    StoreLoad();
    for (int i = 0; i < g_store.n && i < kCustomMax; ++i) {
        Loadout l = g_store.custom[i];
        l.s4 = g_store.s4[i];
        rows[i].small.id = l.w[1] == kEmptyRow ? nullptr : Row(1, l.w[1]).sid;
        rows[i].large.id = l.w[0] == kEmptyRow ? nullptr : Row(0, l.w[0]).sid;
        rows[i].purch.id = l.w[2] == kEmptyRow ? nullptr : Row(2, l.w[2]).sid;
        for (int j = 0; j < 4; ++j) rows[i].skill[j] = j < 3 ? l.k[j] : l.s4;
        rows[i].lp = LoadoutCost(l);
        rows[i].name = g_store.names[i];
    }
    LauncherActiveRef active;
    const int slot = SlotOfIndex(g_store.active);
    active.custom = slot >= 0;
    active.index = active.custom ? slot
        : std::clamp(ClassOfIndex(g_store.active), 0, kClassCount - 1);
    const size_t nbody = BuildLauncherBody(body, sizeof body, rows, g_store.n, active, g_defs);
    if (nbody >= sizeof body) return;     // oversized body writes nothing
    body[nbody] = 0;
    if (!force && g_ljLast == body) return;
    if (::InterlockedCompareExchange(&g_ljWrBusy, 1, 0)) {
        g_ljLast.clear();                 // a write is in flight: the next tick retries
        return;
    }
    g_ljLast.assign(body, nbody);
    char full[kLauncherFileCap];
    const size_t nfull = BuildLauncherFile(full, sizeof full, LjNowMs(), g_ljApplied, body);
    if (nfull >= sizeof full) {
        ::InterlockedExchange(&g_ljWrBusy, 0);
        g_ljLast.clear();
        return;
    }
    LjWrite* w = static_cast<LjWrite*>(std::calloc(1, sizeof *w));
    if (w) w->txt = static_cast<char*>(std::malloc(nfull + 1));
    if (!w || !w->txt) {
        if (w) std::free(w);
        ::InterlockedExchange(&g_ljWrBusy, 0);
        g_ljLast.clear();
        return;
    }
    std::memcpy(w->txt, full, nfull + 1);
    w->len = nfull;
    w->cls = !active.custom;
    w->idx = active.index;
    if (!engine::exe_side::FullPath(kLjGameFile, w->path, static_cast<int>(sizeof w->path))
        || std::snprintf(w->tmp, sizeof w->tmp, "%s.tmp", w->path) >= static_cast<int>(sizeof w->tmp)) {
        std::free(w->txt);
        std::free(w);
        ::InterlockedExchange(&g_ljWrBusy, 0);
        g_ljLast.clear();
        return;
    }
    const HANDLE th = ::CreateThread(nullptr, 0, LjWriteWorker, w, 0, nullptr);
    if (th) ::CloseHandle(th);
    else {
        std::free(w->txt);
        std::free(w);
        ::InterlockedExchange(&g_ljWrBusy, 0);
        g_ljLast.clear();
    }
}

// Resolve a launcher id against the live table (with the static fallback) and
// keep the old row for an unknown id. The Launcher itself is never for sale.
static int LjRow(int ws, const LauncherWeaponPick& pick) noexcept
{
    if (pick.choice == LauncherWeaponChoice::None) return static_cast<int>(kEmptyRow);
    if (pick.choice != LauncherWeaponChoice::Spec) return -1;
    if (ws == 2 && LauncherIsNotForSale(pick)) return static_cast<int>(kEmptyRow);
    const int n = std::max(Count(ws), StaticCount(ws));
    for (int i = 0; i < n; ++i) {
        const RowInfo r = Row(ws, static_cast<uint32_t>(i));
        if (r.sid && *r.sid && !std::strcmp(r.sid, pick.spec)) return i;
    }
    return -1;
}

static bool LjImport()
{
    char path[MAX_PATH];
    if (!engine::exe_side::FullPath(kLjLauncherFile, path, static_cast<int>(sizeof path)))
        return false;
    WIN32_FILE_ATTRIBUTE_DATA a;
    if (!::GetFileAttributesExA(path, GetFileExInfoStandard, &a)) return false;
    const uint64_t stamp = (static_cast<uint64_t>(a.ftLastWriteTime.dwHighDateTime) << 32)
        | static_cast<uint32_t>(a.ftLastWriteTime.dwLowDateTime);
    if (!LauncherStampChanged(g_ljSeen, stamp, a.nFileSizeLow)) return false;
    const bool inMatch = net::match::liveness::Live();
    if (!LauncherGateOpen(g.up, inMatch, g_pending != 0, g_snap.ok)) return false;
    LauncherNoteStamp(g_ljSeen, stamp, a.nFileSizeLow);

    StoreLoad();
    LjStateLoad();
    char buf[kLauncherFileMax + 1];
    size_t n = 0;
    if (!LjRead(kLjLauncherFile, buf, kLauncherFileMax, n)) {
        TO1_LOG("gearup13: t2r-loadout-launcher.json unreadable (or over 16 KB)\n");
        return false;
    }
    static JsonDoc doc;
    if (!doc.Parse(buf, n)) {
        TO1_LOG("gearup13: t2r-loadout-launcher.json is not a loadout file, ignored\n");
        return false;
    }
    const int rv = doc.Get(doc.Root(), "rev"), cu = doc.Get(doc.Root(), "custom");
    if (doc.Type(rv) != JsonType::Number || doc.Type(cu) != JsonType::Array) {
        TO1_LOG("gearup13: t2r-loadout-launcher.json is not a loadout file, ignored\n");
        return false;
    }
    const int64_t rev = JsonInt(doc, rv);
    if (!SupersedeLauncher(g_ljApplied, rev)) return false;

    int fixed = 0;
    const int hadN = g_store.n;
    for (int i = 0; i < kCustomMax; ++i) {
        const int row = doc.At(cu, i);
        if (i >= g_store.n) {
            if (doc.Type(row) != JsonType::Object) break;
            DefaultCustom(g_store.custom[i]);
            g_store.s4[i] = 0;
            SetName(i, "", "launcher create");
            g_store.n = i + 1;
            TO1_LOG("gearup13: custom %d created by the launcher\n", i + 1);
        }
        if (doc.Type(row) != JsonType::Object) {
            ++fixed;
            continue;
        }
        const Loadout old = g_store.custom[i];
        const uint64_t old4 = g_store.s4[i];
        Loadout next = old;
        uint64_t s4 = old4;
        uint64_t skill[4] = { old.k[0], old.k[1], old.k[2], old4 };

        // The name is applied before validity and is never rolled back: an
        // over-13-LP row keeps its old weapons and skills but keeps its name.
        const std::string_view name = doc.Text(doc.Get(row, "name"));
        if (!name.empty()) {
            char clean[sizeof g_store.names[i]];
            std::snprintf(clean, sizeof clean, "%.*s",
                static_cast<int>(std::min(name.size(), sizeof clean - 1)), name.data());
            SetName(i, clean, "launcher");
        }
        const int pickSmall = LjRow(1, LauncherWeaponPickFromJson(
            doc, doc.Get(row, "small"), false));
        const int pickLarge = LjRow(0, LauncherWeaponPickFromJson(
            doc, doc.Get(row, "large"), true));
        const int pickPurch = LjRow(2, LauncherWeaponPickFromJson(
            doc, doc.Get(row, "purch"), true));
        if (pickSmall >= 0) next.w[1] = static_cast<uint32_t>(pickSmall);
        if (pickLarge >= 0) next.w[0] = static_cast<uint32_t>(pickLarge);
        if (pickPurch >= 0) next.w[2] = static_cast<uint32_t>(pickPurch);

        uint32_t used = 0;
        const int skills = doc.Get(row, "skills");
        for (int j = 0; j < 4; ++j) {
            const LauncherSkillPick p = LauncherSkillPickFromJson(
                doc, doc.At(skills, j), used, g_defs);
            if (p.choice == LauncherSkillChoice::Clear) skill[j] = 0;
            else if (p.choice == LauncherSkillChoice::Value) skill[j] = SkillValue(p.id, p.lv);
        }
        for (int j = 0; j < 3; ++j) next.k[j] = skill[j];
        s4 = skill[3];
        next.s4 = s4;
        if (!ValidLoadout(next)) {
            TO1_LOG("gearup13: launcher custom %d is %d LP or invalid, kept as it was\n",
                i + 1, LoadoutCost(next));
            g_store.custom[i] = old;
            g_store.s4[i] = old4;
            ++fixed;
        } else {
            g_store.custom[i] = next;
            g_store.s4[i] = s4;
        }
    }

    g_ljApplied = rev;
    const LauncherActivePick pick = LauncherActiveFromJson(doc, g_store.n, kClassCount);
    if (pick.valid) {
        const int want = pick.custom ? IndexOfSlot(pick.index) : kCustom + pick.index;
        if (net::gunlimit::PickRefused(want)) {
            // the daemon refused this pick: keep the current loadout; PickRefused
            // already raised the buzz + notice.
            TO1_LOG("gearup13: launcher pick %d refused by the gun limit\n", want);
        } else {
            g_store.active = want;
        }
    } else ++fixed;
    StoreSave();
    if (inMatch) {
        g_pending = g_store.active + 1;
        SnapTake();
        net::notify::Push(net::notify::NTF_LOADOUT,
            "Loadout updated - applies on your next life", 2.5f);
    } else {
        uint64_t s4 = 0;
        const Loadout& saved = SavedLoadout(g_store.active, s4);
        Loadout copy = saved;
        copy.s4 = s4;
        WriteLobby(copy, false);
    }
    LjExport(true);
    TO1_LOG("gearup13: launcher rev %lld applied (%d custom loadouts, %d created, "
        "%d slots fixed)%s\n", static_cast<long long>(rev), g_store.n, g_store.n - hadN,
        fixed, inMatch ? " mid-match - pending to the next spawn" : "");
    return true;
}

static void LjTick(uint64_t now)
{
    if (!LauncherOn()) return;
    if (g_ljTickAt && now - g_ljTickAt < 500) return;
    g_ljTickAt = now;
    const bool force = g_ljFirst;
    g_ljFirst = false;
    if (!LjImport()) LjExport(force);
}

static uint64_t Frame() noexcept { return engine::frame::Count(); }
static void Sfx(const char* name) { AUDIO::PLAY_SOUND(SID(name)); }
static uint64_t PageId() noexcept { return engine::widget::PageId("gearup13"); }
static uint64_t StockId(const char* page) noexcept { return engine::widget::PageId(page); }
static bool IsStockLoadoutPage(uint64_t top) noexcept
{
    return top == StockId("loadout-menu") || top == StockId("picker-skill")
        || top == StockId("picker-primary") || top == StockId("picker-secondary")
        || top == StockId("picker-purchase");
}
static bool OnStack() noexcept
{
    return MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, static_cast<StringId64>(PageId()));
}
static void PushPage()
{
    if (OnStack()) return;
    MENU2::PUSH_PAGE(MenuStack::hudMenuStack, "to1/gearup13");
    g.nativePushed = true;
}
static void PopPage()
{
    if (!OnStack()) return;
    DC::Call<"menu2-pop-page">(MenuStack::hudMenuStack, 0);
}
static uint64_t W(const char* rel) noexcept { return engine::widget::Page(rel); }
static void Vis(const char* rel, bool on) { engine::widget::Visible(W(rel), on); }
static void Alpha(const char* rel, float a) { engine::widget::Alpha(W(rel), a); }
static void Img(const char* rel, const char* path) { if (path) engine::widget::SetImage(W(rel), path); }
static void Txt(const char* rel, const char* text) { engine::widget::SetText(W(rel), text ? text : ""); }
static void Bar(const char* rel, float x0, float x1, float y, float frac)
{
    const uint64_t w = W(rel);
    engine::widget::Visible(w, nrcore::BarVisible(frac));
    if (!nrcore::BarVisible(frac)) return;
    engine::widget::Pivot(w, x0, y);
    engine::widget::Scale(w, nrcore::BarScale(x0, x1, frac), 1.0f);
}

// gu_fit: the translated text decides the scale and the "..." budget, but an
// unmodified write stays in English so the engine's own settext hook can
// translate it. opNm / slNm bypass the dedup like the ext's ui_text_raw.
static void Fit(const char* rel, const char* text, float box, float pt, bool grey = false)
{
    if (!text) text = "";
    const char* tr = engine::locale::Tr(text);
    const float est = core::Est(tr, pt);
    const float sc = core::FitScale(est, box);
    char fit[384], buf[420];
    const char* final = core::FitText(fit, sizeof fit, text, tr, box, pt);
    if (grey && *final && !std::strchr(final, '<'))
        std::snprintf(buf, sizeof buf, "<font color=\"#8C8C8C\">%s</font>", final);
    else
        std::snprintf(buf, sizeof buf, "%s", final);
    const uint64_t w = W(rel);
    if (!w) return;
    engine::widget::Scale(w, sc, sc);
    if (std::strstr(rel, "opNm") || std::strstr(rel, "slNm"))
        GUI2::SET_WIDGET_TEXT(w, buf);
    else
        engine::widget::SetText(w, buf);
}
static void FitGrey(const char* rel, const char* text, float box, float pt)
{
    Fit(rel, text, box, pt, true);
}
static void Desc(const char* rel, const char* text, float box, float pt, float avail)
{
    const char* tr = engine::locale::Tr(text ? text : "");
    const float sc = core::DescScale(tr, box, pt, avail);
    char wrapped[700];
    engine::widget::Wrap(text ? text : "", wrapped, sizeof wrapped, box, pt / 32.0f, 6);
    const uint64_t w = W(rel);
    if (w) engine::widget::Scale(w, sc, sc);
    Txt(rel, wrapped);
}
static std::vector<std::string> g_faderPaths;

static void FadeTick(uint64_t now)
{
    for (size_t i = 0; i < g_faders.size();) {
        Fader& f = g_faders[i];
        if (now - f.seen > 200) {
            g_faders.erase(g_faders.begin() + static_cast<long>(i));
            if (i < g_faderPaths.size()) g_faderPaths.erase(g_faderPaths.begin() + static_cast<long>(i));
            continue;
        }
        ++i;
    }
}

// Keep the paths for the fader table without changing the frame key.
static void FadePath(const char* path, bool on, uint64_t now)
{
    uint64_t key = 1469598103934665603ULL;
    for (const unsigned char* p = reinterpret_cast<const unsigned char*>(path); *p; ++p) {
        key ^= *p; key *= 1099511628211ULL;
    }
    for (size_t i = 0; i < g_faders.size(); ++i) {
        if (g_faders[i].key != key) continue;
        g_faders[i].seen = now;
        g_faders[i].v = std::clamp(g_faders[i].v + (on ? 0.5f : -0.5f), 0.0f, 1.0f);
        return;
    }
    g_faders.push_back(Fader{ key, now, on ? 1.0f : 0.0f, now });
    g_faderPaths.push_back(path);
}
static void DrawFades(uint64_t now)
{
    const float dt = std::min(50.0f, static_cast<float>(now - (g_faders.empty() ? now : g_faders.front().last)));
    for (size_t i = 0; i < g_faders.size() && i < g_faderPaths.size(); ++i) {
        Fader& f = g_faders[i];
        const float k = 1.0f - std::exp(-dt / 45.0f);
        const float target = f.v;
        f.last = now;
        float q = std::round(target * 24.0f);
        if (q < 0.0f) q = 0.0f;
        if (q > 24.0f) q = 24.0f;
        (void)k;
        const uint64_t w = W(g_faderPaths[i].c_str());
        if (!w) continue;
        engine::widget::Visible(w, q > 0.0f);
        engine::widget::Alpha(w, q / 24.0f * FadeMax(g_faderPaths[i].c_str()));
    }
}

static void Deny(const char* msg)
{
    const uint64_t now = ::GetTickCount64();
    if (now - g_lastDeny >= 300) {
        g_lastDeny = now;
        Sfx("sfx-menu-error");
    }
    if (!net::denynote::Show(msg, 3.0f))
        net::notify::Push(net::notify::NTF_WARN, msg, 3.0f);
}
static void DenyLp(const char* name, int cost, int left)
{
    char b[256];
    std::snprintf(b, sizeof b, "Not enough Loadout Points! %s costs %d, you have %d left.", name, cost, left);
    Deny(b);
}

// ---------------------------------------------------------------------------
// Hover / click navigation.
// ---------------------------------------------------------------------------
static bool Hover(const char* rel)
{
    if (net::ui::nrui::HoverDisabled()) return false;
    return engine::widget::MouseOver(W(rel), true);
}
static void ScanHovers()
{
    g.hovLst = g.hovSlot = g.hovOpt = g.hovLvl = g.hovTg = -1;
    g.promptAct = -1;
    const int p = net::ui::nrui::PromptHover();
    if (p >= 0 && p < g_promptN) g.promptAct = g_promptAct[p];
    if (net::ui::nrui::HoverDisabled()) return;

    if (g.view == 0) {
        for (int w = 0; w < kVisibleRows + kClassCount; ++w) {
            char b[96];
            std::snprintf(b, sizeof b, "anim-group.lst.lsRow%d.lsHit%d", w, w);
            if (Hover(b)) { g.hovLst = core::WidPos(w, g.coff, g_store.n); g.promptAct = -1; break; }
        }
        return;
    }
    if (g.col == 0) {
        for (int s = 0; s < kSlots; ++s) {
            char b[96];
            std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slHit%d", s, s);
            if (Hover(b)) { g.hovSlot = s; g.promptAct = -1; break; }
        }
        return;
    }
    for (int k = 0; k < kOptRows; ++k) {
        char b[96];
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opHit%d", k, k);
        if (Hover(b)) { g.hovOpt = g.off + k; g.promptAct = -1; break; }
    }
    if (g.hovOpt < 0) {
        for (int k = 0; k < 3; ++k) {
            char b[96];
            std::snprintf(b, sizeof b, "anim-group.ed.dt.dtLv.lvHit%d", k);
            if (Hover(b)) { g.hovLvl = k; g.promptAct = -1; break; }
        }
    }
    if (g.hovOpt < 0 && g.hovLvl < 0) {
        for (int k = 0; k < 2; ++k) {
            char b[96];
            std::snprintf(b, sizeof b, "anim-group.ed.dt.dtTg.tgB%d.tgHit%d", k, k);
            if (Hover(b)) { g.hovTg = k; g.promptAct = -1; break; }
        }
    }
}

// ---------------------------------------------------------------------------
// List preview tween. The ext ignores hover for the right-hand panel: a focus
// / click change swaps the shown loadout after a 60 ms delay, fading out over
// 80 ms and in over 150 ms. Hover only lights the row under the cursor.
// ---------------------------------------------------------------------------
static void PreviewLeaves(float a)
{
    static const char* const kLeaves[] = {
        "lgIc0", "lgIc1", "lgIc2", "lgNm0", "lgNm1", "lgNm2",
        "lskIc0", "lskIc1", "lskIc2", "lskIc3", "lskNm0", "lskNm1", "lskNm2", "lskNm3",
        "lsName", "lsDesc", "lsCur", "lsLP", "lsPerk",
    };
    char p[96];
    for (const char* leaf : kLeaves) {
        std::snprintf(p, sizeof p, "anim-group.lst.%s", leaf);
        Alpha(p, a);
    }
}
static void PreviewReset()
{
    if (g.view == 0 && (g.pvPhase || g.pvAlpha != 1.0f)) PreviewLeaves(1.0f);
    g.pv = -1;
    g.pvWant = g.lst;
    g.pvIgn = g.pvLastHov = g.pvLastLst = g.pvLastWant = -1;
    g.pvPhase = 0;
    g.pvAlpha = 1.0f;
}
static void PreviewTick(uint64_t now)
{
    if (g.view != 0) { PreviewReset(); return; }
    // gu13_tick: hover previews a row once, but a keyboard change to the focus
    // blacklists that row until the pointer moves again. Without this, parking
    // the cursor on a row would keep overriding arrow-key navigation.
    const int hv = g.hovLst;
    if (g.pvLastLst != g.lst) {
        g.pvLastLst = g.lst;
        if (g.pvLastWant >= 0) g.pvIgn = hv;
    }
    if (hv != g.pvLastHov) {
        g.pvLastHov = hv;
        if (hv != g.pvIgn) g.pvIgn = -2;
    }
    const int want = hv >= 0 && hv != g.pvIgn && g.pvIgn == -2 ? hv : g.lst;
    if (want != g.pvLastWant) {
        g.pvChg = g.pvIgn == -2 ? now : now - 60;
        g.pvLastWant = want;
    }
    g.pvWant = want;
    if (g.pv < 0) g.pv = g.pvWant;
    float a = -1.0f;
    if (g.pvPhase == 0 && g.pvWant != g.pv && now - g.pvChg >= 60) {
        g.pvPhase = 1;
        g.pvT0 = now;
    }
    if (g.pvPhase == 1) {
        const float t = static_cast<float>(now - g.pvT0) / 80.0f;
        a = g.pvAlpha * (1.0f - core::Ease(t));
        if (t >= 1.0f) {
            g.pv = g.pvWant;
            g.pvPhase = 2;
            g.pvT0 = now;
            a = 0.0f;
        }
    } else if (g.pvPhase == 2) {
        const float t = core::Ease(static_cast<float>(now - g.pvT0) / 150.0f);
        a = t;
        if (g.pvWant != g.pv && now - g.pvChg >= 60) {
            g.pvPhase = 1;
            g.pvT0 = now;
            g.pvAlpha = a;
            a = g.pvAlpha;
        } else if (t >= 1.0f) {
            g.pvPhase = 0;
            a = 1.0f;
        }
    }
    if (a >= 0.0f) {
        if (g.pvPhase != 1) g.pvAlpha = a;
        PreviewLeaves(a);
    }
}

// ---------------------------------------------------------------------------
// Options.
// ---------------------------------------------------------------------------
static void ResetLevelsFor(int slot)
{
    const Loadout cur = Current();
    for (int i = 0; i < 4; ++i) g_inSlot[i] = SkillId(SlotSkill(cur, i, g_s4Current));
    for (int id = 1; id < kSkillCount; ++id) {
        g_level[id] = 1;
        int foundSlot = -1;
        for (int k = 0; k < 4; ++k) if (g_inSlot[k] == id) foundSlot = k;
        if (foundSlot >= 0) {
            const int lv = SkillLevel(SlotSkill(cur, foundSlot, g_s4Current));
            if (lv >= 1 && lv <= g_defs[id].nlv) g_level[id] = lv;
        } else {
            for (int lv = 1; lv <= g_defs[id].nlv; ++lv)
                if (SkillUnlocked(id, lv)) { g_level[id] = lv; break; }
        }
    }
}
static void RebuildOptions()
{
    g_nopt = BuildOptions(g.slot, Sources(g.slot), g_opts, kMaxOptions);
    const Loadout cur = Current();
    ResetLevelsFor(g.slot);
    const int eq = EquippedIndex(g.slot, cur, g_opts, g_nopt, g_level, g_inSlot, true, g_s4Current);
    g.opt = eq;
    g.off = 0;
    FocusOption(eq, g_nopt, g.opt, g.off);
    g.dirty = true;
}

struct OptView {
    char   name[160] = {};
    char   icon[160] = {};
    char   cost[64] = {};
    char   desc[512] = {};
    bool   eq = false, dim = false, locked = false, haveVariant = false;
    int    variant = 0;
    uint32_t rowNow = 0;
};
static int OtherSkillSlot(int id, int slot) noexcept
{
    for (int k = 0; k < 4; ++k)
        if (k != slot && g_inSlot[k] == id) return k;
    return -1;
}
static OptView ViewOption(const Option& o, const Loadout& cur)
{
    OptView v;
    v.rowNow = OptionRowNow(g.slot, o, cur);
    v.eq = EquippedIndex(g.slot, cur, &o, 1, g_level, g_inSlot, true, g_s4Current) == 0;
    if (o.kind == GO_NONE) {
        std::snprintf(v.name, sizeof v.name, "%s", SlotNoneName(g.slot));
        std::snprintf(v.icon, sizeof v.icon, "%s", GU_NONE_ICON);
        std::snprintf(v.cost, sizeof v.cost, "%s", "FREE");
        std::snprintf(v.desc, sizeof v.desc, "%s", IsSkillSlot(g.slot)
            ? "Nothing in this survival skill slot: the points stay for the rest of the loadout."
            : g.slot == GS_PURCH
                ? "No purchasable: you keep your points for the other slots."
                : "Nothing in this slot: the points stay for the rest of the loadout.");
        return v;
    }
    if (o.kind == GO_SKILL) {
        const int id = static_cast<int>(o.row), lv = std::clamp(g_level[id], 1, 3);
        const SkillInfo& s = kSkills[id];
        std::snprintf(v.name, sizeof v.name, "%s %s", s.name, Roman(lv));
        std::snprintf(v.icon, sizeof v.icon, "streaming/t2r/icons/skill-%s.png", s.slug);
        std::snprintf(v.desc, sizeof v.desc, "%s", SkillDescription(id, lv));
        const int other = OtherSkillSlot(id, g.slot - GS_SK1);
        v.locked = !SkillUnlocked(id, lv);
        if (v.locked) std::snprintf(v.cost, sizeof v.cost, "%s", "LOCKED");
        else if (other >= 0) std::snprintf(v.cost, sizeof v.cost, "IN SKILL %d", other + 1);
        else if (v.eq) std::snprintf(v.cost, sizeof v.cost, "%s", "EQUIPPED");
        else CostText(v.cost, sizeof v.cost, SkillCost(id, lv));
        Loadout test = cur;
        const int sk = g.slot - GS_SK1;
        if (sk >= 0 && sk < 4) {
            if (sk == 3) test.s4 = SkillValue(id, lv);
            else test.k[sk] = SkillValue(id, lv);
        }
        v.dim = LoadoutCost(test) > kLpTotal;
        return v;
    }
    const int ws = SlotWeapon(g.slot);
    const RowInfo r = Row(ws, o.row);
    std::snprintf(v.name, sizeof v.name, "%s", r.name && *r.name ? r.name : SlotNoneName(g.slot));
    std::snprintf(v.icon, sizeof v.icon, "%s", r.icon && *r.icon ? r.icon : GU_EMPTY_ICON);
    std::snprintf(v.desc, sizeof v.desc, "%s", "");
    if (o.kind == GO_PURCH) {
        if (r.desc && *r.desc) std::snprintf(v.desc, sizeof v.desc, "%s", r.desc);
        std::snprintf(v.icon, sizeof v.icon, "%s", core::AmmoIcon(r.sid));
    }
    v.haveVariant = o.sj >= 0;
    v.variant = OptionVariant(g.slot, o, cur);
    if (v.eq) std::snprintf(v.cost, sizeof v.cost, "%s", "EQUIPPED");
    else CostText(v.cost, sizeof v.cost, r.lp);
    Loadout test = cur;
    test.w[ws] = v.rowNow;
    v.dim = LoadoutCost(test) > kLpTotal;
    return v;
}

static void Commit()
{
    Loadout cur = Current();
    uint8_t* o = engine::lobby::RawObject();
    if (o && engine::ptr::Writable(reinterpret_cast<uintptr_t>(o) + 0x2c70, 8))
        *reinterpret_cast<uint64_t*>(o + 0x2c70) = cur.k[0] | cur.k[1] | cur.k[2];
    UserEdit();                          // ext gu_commit: this edit supersedes a pending launcher file
    const int slot = SlotOfIndex(g_store.active);
    if (slot >= 0 && ValidLoadout(cur)) {
        g_store.custom[slot] = cur;
        g_store.s4[slot] = cur.s4;
        StoreSave();
        TO1_LOG("gearup13: custom %d saved (%d LP)\n", slot + 1, LoadoutCost(cur));
    }
    g.dirty = true;
}

static void Equip(const Option& o)
{
    StoreLoad();
    Loadout cur = Current();
    if (o.kind == GO_SKILL) {
        const int sk = g.slot - GS_SK1, id = static_cast<int>(o.row), lv = g_level[id];
        if (sk < 0 || sk >= 4) return;
        const SkillDef& def = g_defs[id];
        const int other = OtherSkillSlot(id, sk);
        const uint64_t value = SkillValue(id, lv);
        const uint64_t nowValue = SlotSkill(cur, sk, g_s4Current);
        Loadout test = cur;
        if (sk == 3) test.s4 = value; else test.k[sk] = value;
        const core::Deny d = SkillDeny(id, lv, def, other, sk, nowValue, value, LoadoutCost(test));
        if (d == Deny::Locked) {
            char b[160];
            std::snprintf(b, sizeof b, "%s %s is not available yet.", kSkills[id].name, Roman(lv));
            Deny(b);
            return;
        }
        if (d == Deny::Duplicate) {
            char b[160];
            std::snprintf(b, sizeof b, "%s is already in Survival Skill %d.", kSkills[id].name, other + 1);
            Deny(b);
            return;
        }
        if (d == Deny::Budget) {
            Loadout probe = cur;
            if (sk == 3) probe.s4 = 0; else probe.k[sk] = 0;
            DenyLp(kSkills[id].name, SkillCost(id, lv), std::max(0, kLpTotal - LoadoutCost(probe)));
            return;
        }
        if (d != Deny::None) return;
        if (nowValue == value) { Sfx("sfx-select"); return; }
        if (sk == 3) cur.s4 = value; else cur.k[sk] = value;
        Sfx("sfx-select");
    } else {
        const int ws = SlotWeapon(g.slot);
        const uint32_t want = o.kind == GO_NONE ? kEmptyRow : OptionRowNow(g.slot, o, cur);
        if (cur.w[ws] == want) { Sfx("sfx-select"); return; }
        Loadout test = cur;
        test.w[ws] = want;
        const core::Deny d = GunDeny(ws, want, static_cast<uint32_t>(Count(ws)), LoadoutCost(test));
        if (d == Deny::Budget) {
            const RowInfo r = want == kEmptyRow ? RowInfo{} : Row(ws, want);
            Loadout probe = cur;
            probe.w[ws] = kEmptyRow;
            DenyLp(r.name, r.lp, std::max(0, kLpTotal - LoadoutCost(probe)));
            return;
        }
        if (d != Deny::None) return;
        cur.w[ws] = want;
        Sfx("sfx-select");
    }
    if (!WriteLobby(cur, false)) return;
    Commit();
    RebuildOptions();
}

static void SetVariant(int variant)
{
    if (g.opt < 0 || g.opt >= g_nopt) return;
    const Option& o = g_opts[g.opt];
    if (o.sj < 0) return;
    Loadout cur = Current();
    const uint32_t want = variant ? static_cast<uint32_t>(o.sj) : o.row;
    if (cur.w[SlotWeapon(g.slot)] == want) return;
    Loadout test = cur;
    test.w[SlotWeapon(g.slot)] = want;
    if (LoadoutCost(test) > kLpTotal) {
        const RowInfo r = Row(SlotWeapon(g.slot), want);
        Loadout probe = cur;
        probe.w[SlotWeapon(g.slot)] = kEmptyRow;
        DenyLp(r.name, r.lp, std::max(0, kLpTotal - LoadoutCost(probe)));
        return;
    }
    cur.w[SlotWeapon(g.slot)] = want;
    WriteLobby(cur, false);
    Commit();
    RebuildOptions();
    Sfx("sfx-cycle");
}

static void ResetLoadout()
{
    Loadout l;
    DefaultCustom(l);
    WriteLobby(l, false);
    g_s4Current = 0;
    const int slot = SlotOfIndex(g_store.active);
    if (slot >= 0) { g_store.s4[slot] = 0; SkillsSave(); }
    Commit();
    RebuildOptions();
    Sfx("sfx-cycle");
}

// ---------------------------------------------------------------------------
// Name box (Owner::GearUp; the low-level hook / raw-input seam is shared with
// chat and friends through engine::text-input).
// ---------------------------------------------------------------------------
static void NameDecodeTo(const char* text, NameEdit& e)
{
    e = NameEdit{};
    const uint8_t* p = reinterpret_cast<const uint8_t*>(text ? text : "");
    while (*p && e.n < kNameMax) {
        uint32_t c = 0;
        p = NameDecode(p, &c);
        c = NameUpper(c);
        if (!NameAllowed(c)) continue;
        if (c == ' ' && (!e.n || e.cp[e.n - 1] == ' ')) continue;
        e.cp[e.n++] = c;
    }
    while (e.n && e.cp[e.n - 1] == ' ') --e.n;
    e.cur = e.n;
}
static void NameBegin(int mode, int slot, const char* def)
{
    if (g.nameOn) NameEnd(false, "replaced");
    g.nameMode = mode;
    g.nameSlot = slot;
    NameDecodeTo(def, g.ne);
    g.ne.mode = mode;
    g.ne.slot = slot;
    g.ne.dflt = mode == 1 && g.ne.n > 0;
    g.ne.sel = g.ne.dflt;
    g.nameOn = true;
    g.nameOwner = engine::text_input::Begin(engine::text_input::Owner::GearUp);
    g.hSel = g.hBack = g.hAct = g.hNext = g.hE = true;
    g.hUp = g.hDown = g.hLeft = g.hRight = true;
    g.nUp = g.nDown = g.nPadUp = g.nPadDown = ~0ULL;
    g.clickFrame = static_cast<int>(Frame());
    Sfx("sfx-select");
}
static void NameCreate()
{
    if (g_store.n >= kCustomMax) {
        Deny("You have the most custom loadouts there can be.");
        return;
    }
    if (postmatch::Lo() != postmatch::LoState::List) {
        Deny("New loadouts are made in GEAR UP from the menu.");
        return;
    }
    char def[64];
    std::snprintf(def, sizeof def, "CUSTOM LOADOUT %d", g_store.n + 1);
    const char* tr = engine::locale::Tr(def);
    char clean[kNameBytes + 2] = {};
    NameClean(tr, clean, sizeof clean, -1);
    NameBegin(1, g_store.n, clean);
}
static void NameEnd(bool save, const char* why)
{
    if (!g.nameOn) return;
    char raw[128] = {}, clean[kNameBytes + 2] = {};
    NameUtf8(raw, sizeof raw, g.ne, 0, g.ne.n);
    NameClean(raw, clean, sizeof clean, -1);
    const int mode = g.nameMode, slot = g.nameSlot;
    g.nameOn = false;
    if (g.nameOwner) {
        engine::text_input::End(engine::text_input::Owner::GearUp);
        g.nameOwner = false;
    }
    g.hSel = g.hUp = g.hDown = g.hLeft = g.hRight = true;
    g.hBack = g.hAct = g.hEsc = g.hR = g.hNext = g.hE = true;
    g.nUp = g.nDown = ~0ULL;

    if (save && mode == 1) {
        StoreLoad();
        const int k = g_store.n;
        DefaultCustom(g_store.custom[k]);
        g_store.s4[k] = 0;
        SetName(k, clean, "gear up create");
        ++g_store.n;
        g_store.active = IndexOfSlot(k);
        StoreSave();
        UserEdit();                       // ext gu_create: the new slot supersedes a pending launcher file
        postmatch::NoteLoadoutOpen(net::match::liveness::Live());
        SelectLoadout(g_store.active, true);
    } else if (save && slot >= 0) {
        if (SetName(slot, clean, why)) UserEdit();   // ext gn_end only notifies on a changed name
        Sfx("sfx-select");
    } else if (save) {
        Sfx("sfx-select");
    }
}

static void NameTick(uint64_t now, bool click)
{
    if (!g.nameOn) return;
    // mode 0 is the editor's RENAME (ext gn_tick allows it on the edit view);
    // modes 1 / 2 belong to the list's CREATE / RENAME prompts.
    const bool editRename = g.nameMode == 0;
    const bool modeView = editRename ? g.view == 1 : g.view == 0;
    const bool modeSlot = editRename ? SlotOfIndex(g_store.active) >= 0
        : g.nameSlot >= 0 && g.nameSlot < g_store.n;
    if (!modeView || !modeSlot || postmatch::Lo() != postmatch::LoState::List) {
        NameEnd(false, "page left"); return;
    }

    bool save = false, cancel = false, paste = false;
    engine::text_input::Key key;
    if (g.nameOwner) {
        while (engine::text_input::Next(key)) {
            if (key.vk == VK_RETURN) { save = true; break; }
            if (key.vk == VK_ESCAPE) { cancel = true; break; }
            switch (key.vk) {
            case VK_BACK: NameUnselect(g.ne, true); NameDelete(g.ne, true); break;
            case VK_DELETE: NameUnselect(g.ne, true); NameDelete(g.ne, false); break;
            case VK_LEFT: NameUnselect(g.ne, false); if (g.ne.cur > 0) --g.ne.cur; break;
            case VK_RIGHT: NameUnselect(g.ne, false); if (g.ne.cur < g.ne.n) ++g.ne.cur; break;
            case VK_HOME: NameUnselect(g.ne, false); g.ne.cur = 0; break;
            case VK_END: NameUnselect(g.ne, false); g.ne.cur = g.ne.n; break;
            default:
                if (!engine::window::KeyDown(VK_CONTROL) && key.ch >= 0x20) {
                    NameUnselect(g.ne, true);
                    if (!NameInsert(g.ne, key.ch)) Sfx("sfx-menu-error");
                }
                break;
            }
        }
        if (engine::window::KeyDown(VK_CONTROL) && engine::text_input::Edge('V')) paste = true;
    }
    if (paste) {
        char buf[256];
        if (engine::text_input::Paste(buf, sizeof buf)) {
            const uint8_t* p = reinterpret_cast<const uint8_t*>(buf);
            while (*p) {
                uint32_t c = 0;
                p = NameDecode(p, &c);
                NameUnselect(g.ne, true);
                if (!NameInsert(g.ne, c == '\r' || c == '\n' || c == '\t' ? ' ' : c)) break;
            }
        }
    }

    const bool lateClick = Frame() - static_cast<uint64_t>(g.clickFrame) < 8;
    if (!lateClick) {
        if (engine::menu_input::CommandEdge(SID("menu-select"), g.hSel)
            || engine::menu_input::CommandEdge(SID("menu-next"), g.hNext)) save = true;
        if (engine::menu_input::CommandEdge(SID("menu-back"), g.hBack)) cancel = true;
    }
    if (engine::menu_input::CommandActive(SID("menu-action")) && !g.hAct) {
        g.hAct = true;
        NameUnselect(g.ne, true);
        NameDelete(g.ne, true);
    }
    if (engine::menu_input::CommandActive(SID("menu-action"))) g.hAct = false;

    static const uint32_t kPad[] = {
        'A','B','C','D','E','F','G','H','I','J','K','L','M','N','O','P','Q','R','S','T','U','V','W','X','Y','Z',
        0x104, 0x106, 0x119, 0x114, 0x143, 0x15A, 0x179, 0x17B,
        '0','1','2','3','4','5','6','7','8','9','-','.','\'','!','?','#','&','+'
    };
    const int npad = static_cast<int>(sizeof kPad / sizeof kPad[0]);
    if (engine::menu_input::CommandRepeat(SID("menu-up"), g.hUp, g.nPadUp, now)) {
        NameUnselect(g.ne, false);
        NamePadLetter(g.ne, 1, kPad, npad);
    }
    if (engine::menu_input::CommandRepeat(SID("menu-down"), g.hDown, g.nPadDown, now)) {
        NameUnselect(g.ne, false);
        NamePadLetter(g.ne, -1, kPad, npad);
    }
    if (engine::menu_input::CommandEdge(SID("menu-left"), g.hLeft)) { NameUnselect(g.ne, false); if (g.ne.cur > 0) --g.ne.cur; }
    if (engine::menu_input::CommandEdge(SID("menu-right"), g.hRight)) { NameUnselect(g.ne, false); if (g.ne.cur < g.ne.n) ++g.ne.cur; }

    if (click && !lateClick && g.promptAct > 0) {
        if (g.promptAct == 1) cancel = true;
        else if (g.promptAct == 2) save = true;
        else if (g.promptAct == 3) { NameUnselect(g.ne, true); NameDelete(g.ne, true); }
    }
    if (cancel) { g.repushUntil = Frame() + 10; NameEnd(false, "cancel"); }
    else if (save) NameEnd(true, g.nameMode == 1 ? "create (name box)" : "gear up rename");
}

// ---------------------------------------------------------------------------
// Page transitions and list selection.
// ---------------------------------------------------------------------------
static void SetLoState(postmatch::LoState s)
{
    const postmatch::LoState now = postmatch::Lo();
    if (now == s) return;
    if (s == postmatch::LoState::List && now == postmatch::LoState::None)
        postmatch::NoteLoadoutOpen(false);
    else if (s == postmatch::LoState::Edit && now == postmatch::LoState::List)
        postmatch::NoteLoadoutEdit();
    else if (s == postmatch::LoState::None && now != postmatch::LoState::Match)
        postmatch::NoteLoadoutClose();
}

static void GotoEdit()
{
    g.view = 1;
    g.col = 0;
    g.slot = GS_LARGE;
    g.closing = false;
    g.viewT0 = ::GetTickCount64();
        Vis("anim-group.lst", false);
    Vis("anim-group.ed", true);
    RebuildOptions();
    SetLoState(postmatch::LoState::Edit);
}
static void GotoList()
{
    g.view = 0;
    g.col = 0;
    g.viewT0 = ::GetTickCount64();
    g.lst = IndexPos(g_store.active, g_store.n);
    g.wcol = PosCol(g.lst, g_store.n);
    ScrollTo(g.lst, g.coff, g.cloff, g_store.n);
    Vis("anim-group.lst", true);
    Vis("anim-group.ed", false);
    SetLoState(postmatch::LoState::List);
}
static void EnterPage()
{
    StoreLoad();
    g = State{};
    g.up = true;
    g.widgets = W("anim-group") != 0;
    g.enterMs = g.pageT0 = g.viewT0 = ::GetTickCount64();
    g.lst = IndexPos(g_store.active, g_store.n);
    g.wcol = PosCol(g.lst, g_store.n);
    ScrollTo(g.lst, g.coff, g.cloff, g_store.n);
    Vis("anim-group.lst", true);
    Vis("anim-group.ed", false);
    Vis("anim-group.nb", false);
    Alpha("anim-group", 0.0f);
    g_pageFade = 0.0f;
    for (int k = 0; k < kVisibleRows + kClassCount; ++k) {
        char b[64];
        std::snprintf(b, sizeof b, "anim-group.lst.lsRow%d", k);
        Vis(b, true);
    }
    if (postmatch::Lo() == postmatch::LoState::None && !net::match::liveness::Live())
        postmatch::NoteLoadoutOpen(false);
    if (net::match::liveness::Live()) postmatch::NoteLoadoutOpen(true);
    if (postmatch::Lo() == postmatch::LoState::Match) SnapTake();
}
static void LeavePage()
{
    if (g.nameOn) NameEnd(false, "page left");
    g.up = false;
    g.nativePushed = false;
    g.widgets = false;
    // The pre-match CHOOSE stage is driven by the countdown, not by the page:
    // losing the page (engine back) must not turn it into an ordinary GEAR UP.
    const postmatch::LoState lo = postmatch::Lo();
    if (lo != postmatch::LoState::Match && lo != postmatch::LoState::Choose)
        postmatch::NoteLoadoutClose();
}
static void ClosePage(bool fromList)
{
    if (!g.up) return;
    if (!fromList) { g.repushUntil = Frame() + 10; GotoList(); return; }
    g.closing = true;
    g.closeAt = Frame() + 6;
}

static void SelectLoadout(int idx, bool edit)
{
    StoreLoad();
    if (SlotOfIndex(idx) < 0 && ClassOfIndex(idx) < 0) return;
    // Refuse before touching the saved / active state: a refused pick changes nothing
    // (PickRefused is a no-op unless a live daemon answer makes the limit active).
    if (net::gunlimit::PickRefused(idx)) return;
    uint64_t s4 = 0;
    const Loadout& l = SavedLoadout(idx, s4);
    g_store.active = idx;
    g_s4Current = s4;
    Loadout copy = l; copy.s4 = s4;
    if (net::match::liveness::Live()) {
        g_pending = idx + 1;
        SnapTake();
        WriteLobby(copy, true);
        Sfx("sfx-select");
        char b[64], msg[128];
        LoadoutNameText(idx, b, sizeof b);
        std::snprintf(msg, sizeof msg, "%s equipped - you'll spawn with it next life", b);
        net::notify::Push(net::notify::NTF_LOADOUT, msg, 3.0f);
        TO1_LOG("gearup13: pending mid-match loadout %d\n", idx);
    } else {
        WriteLobby(copy, false);
        Sfx("sfx-select");
    }
    g_store.active = idx;
    StoreSave();
    UserEdit();                           // ext feature_loadout_persist: a page pick supersedes a pending launcher file
    SetLoState(net::match::liveness::Live() ? postmatch::LoState::Match : postmatch::LoState::List);
    if (!net::match::liveness::Live()) {
        // ext gu_list_select: a custom first click equips it and keeps the list;
        // only a second click on the already selected custom opens the editor.
        if (edit && SlotOfIndex(idx) >= 0) GotoEdit();
        else if (ClassOfIndex(idx) >= 0) ClosePage(true);
    }
    g.dirty = true;
}

// ---------------------------------------------------------------------------
// Widget fills.
// ---------------------------------------------------------------------------
static void PromptsList()
{
    nrui::Prompt p[4];
    int act[4] = {};
    const int pos = g.lst;
    const bool custom = SlotOfIndex(PosIndex(pos, g_store.n)) >= 0
        && PosIndex(pos, g_store.n) >= 0 && postmatch::Lo() == postmatch::LoState::List;
    const bool cr = pos == g_store.n;
    const bool canNew = g_store.n < kCustomMax && postmatch::Lo() == postmatch::LoState::List;
    p[0] = { "W A S D", "D-PAD", "MOVE", true };                 act[0] = 0;
    p[1] = { "menu:select", "menu:select", cr ? "CREATE" : custom ? "EDIT" : "EQUIP", cr ? canNew : true }; act[1] = 2;
    p[2] = { "menu:next", "menu:next", "RENAME", custom };       act[2] = 5;
    p[3] = { "menu:back", "menu:back", "BACK", true };           act[3] = 1;
    g_promptN = 4;
    for (int i = 0; i < g_promptN; ++i) g_promptAct[i] = act[i];
    nrui::Prompts(p, g_promptN);
}
static void PromptsEdit()
{
    nrui::Prompt p[6];
    int act[6] = {};
    int n = 0;
    auto put = [&](const char* kb, const char* pad, const char* label, int a) {
        if (n < 6) { p[n] = { kb, pad, label, true }; act[n++] = a; }
    };
    if (g.col == 0) put("D", "RIGHT", "OPTIONS", 0);
    else {
        const Option& o = g_nopt > 0 && g.opt >= 0 && g.opt < g_nopt ? g_opts[g.opt] : g_opts[0];
        if (o.kind == GO_SKILL && g_defs[o.row].nlv > 1) put("A / D", "LEFT / RIGHT", "LEVEL", 0);
        else if (o.kind == GO_GUN && o.sj >= 0) put("A / D", "LEFT / RIGHT", "SUPPRESSOR", 0);
        else put("A", "LEFT", "SLOTS", 0);
    }
    put("W / S", "D-PAD", "MOVE", 0);
    put("menu:next", "menu:next", "RENAME", 5);
    put("R", "menu:action", "RESET LOADOUT", 3);
    put("menu:select", "menu:select", g.col == 0 ? "CHOOSE" : "EQUIP", 2);
    put("menu:back", "menu:back", "BACK", 1);
    g_promptN = n;
    for (int i = 0; i < g_promptN; ++i) g_promptAct[i] = act[i];
    nrui::Prompts(p, g_promptN);
}
static void PromptsName()
{
    nrui::Prompt p[3] = {
        { "BKSP", "menu:action", "DELETE", true },
        { "ENTER", "menu:select", g.nameMode == 1 ? "CREATE" : "SAVE", true },
        { "ESC", "menu:back", "CANCEL", true },
    };
    int act[3] = { 3, 2, 1 };
    g_promptN = 3;
    for (int i = 0; i < 3; ++i) g_promptAct[i] = act[i];
    nrui::Prompts(p, 3);
}

// Drop the <font ...> tags the gunlimit detail prefix carries (ext gu_nofont),
// leaving plain text for the row description.
static void StripTags(const char* in, char* out, size_t cap) noexcept
{
    if (!out || cap == 0) return;
    out[0] = 0;
    if (!in) return;
    size_t o = 0;
    bool tag = false;
    for (const char* p = in; *p && o + 1 < cap; ++p) {
        if (*p == '<') { tag = true; continue; }
        if (tag) { if (*p == '>') tag = false; continue; }
        out[o++] = *p;
    }
    out[o] = 0;
}

static void DrawNameBox(uint64_t now)
{
    Vis("anim-group.nb", g.nameOn);
    if (!g.nameOn) return;
    char b[160];
    core::NameText(b, sizeof b, g.ne, now);
    Txt("anim-group.nb.nbField", b);
    Txt("anim-group.nb.nbHead", "NAME YOUR LOADOUT");
    Txt("anim-group.nb.nbSub", "UP TO 20 LETTERS");
    Txt("anim-group.nb.nbHint", engine::menu_input::PadMode()
        ? "UP / DOWN  LETTER     LEFT / RIGHT  MOVE" : "TYPE A NAME");
    PromptsName();
}

static void DrawList(uint64_t now)
{
    StoreLoad();
    ScrollTo(g.lst, g.coff, g.cloff, g_store.n);
    const bool canNew = g_store.n < kCustomMax && postmatch::Lo() == postmatch::LoState::List;
    for (int w = 0; w < kVisibleRows + kClassCount; ++w) {
        const int pos = core::WidPos(w, g.coff, g_store.n);
        char base[80];
        std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d", w);
        Vis(base, pos >= 0);
        if (pos < 0) continue;
        const int idx = PosIndex(pos, g_store.n);
        const bool cr = pos == g_store.n;
        const bool foc = pos == g.lst;
        const bool blocked = !cr && idx >= 0 && net::gunlimit::RowBlocked(idx);
        char b[96];
        std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d.lsName%d", w, w);
        if (cr) {
            Fit(base, "+ CREATE LOADOUT", 640.0f, 33.0f, !foc);
            char tag[64];
            std::snprintf(tag, sizeof tag, "%d | %d", g_store.n, kCustomMax);
            std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d.lsTag%d", w, w);
            Txt(base, tag);
        } else {
            char nm[64];
            LoadoutNameText(idx, nm, sizeof nm);
            Fit(base, nm, 640.0f, 33.0f, !foc);
            std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d.lsTag%d", w, w);
            std::snprintf(b, sizeof b, "%s", blocked ? "<font color=\"#F0F0F0\">TOO MANY</font>"
                : idx == g_store.active ? "<font color=\"#D9D86A\">EQUIPPED</font>" : "");
            Txt(base, b);
        }
        std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d.ls%dFill", w, w);
        FadePath(base, foc || g.hovLst == pos, now);
        std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d.ls%dFo", w, w);
        FadePath(base, foc, now);
        std::snprintf(base, sizeof base, "anim-group.lst.lsRow%d", w);
        Alpha(base, blocked || (cr && !canNew) ? 0.35f : 1.0f);
    }
    nrui::Section("anim-group.lst.lsSecC", 148.0f, 1180.0f, 300.0f, "CUSTOM LOADOUTS", nullptr, 36.0f);
    nrui::Section("anim-group.lst.lsSecL", 148.0f, 1180.0f, 1060.0f, "CLASSES", nullptr, 36.0f);
    nrui::ScrollV("anim-group.lst.lsSc", 1210.0f, 352.0f, 984.0f, 442.4f, g.coff, kVisibleRows, g_store.n + 1);

    // The right-hand panel shows the tweened preview position, not the cursor.
    const int pvPos = g.pv >= 0 && g.pv < g_store.n + 1 + kClassCount ? g.pv : g.lst;
    const int pvIdx = PosIndex(pvPos, g_store.n);
    const bool pvNew = pvPos == g_store.n;
    Loadout live;
    uint64_t s4 = 0;
    const Loadout* shown = nullptr;
    if (pvNew) {
        static Loadout blank;
        DefaultCustom(blank);
        shown = &blank;
    } else if (pvIdx >= 0) {
        shown = &ListLoadout(pvIdx, live, s4);
    }
    if (shown) {
        static const int kPreviewSlot[3] = { GS_SMALL, GS_LARGE, GS_PURCH };
        for (int k = 0; k < 3; ++k) {
            const int ws = SlotWeapon(kPreviewSlot[k]);
            const RowInfo r = Row(ws, shown->w[ws]);
            const bool none = shown->w[ws] == kEmptyRow;
            char b[80];
            std::snprintf(b, sizeof b, "anim-group.lst.lgIc%d", k);
            Img(b, none ? GU_NONE_ICON : r.icon);
            std::snprintf(b, sizeof b, "anim-group.lst.lgNm%d", k);
            Fit(b, none ? SlotNoneName(kPreviewSlot[k]) : r.name, 820.0f, 42.0f);
        }
        for (int k = 0; k < 4; ++k) {
            const uint64_t v = pvNew ? 0 : SlotSkill(*shown, k, s4);
            const int id = SkillId(v), lv = SkillLevel(v);
            char b[96], nm[96];
            std::snprintf(b, sizeof b, "anim-group.lst.lskIc%d", k);
            Img(b, id > 0 ? SkillIcon(id) : GU_EMPTY_ICON);
            if (id > 0) std::snprintf(nm, sizeof nm, "%s%s", kSkills[id].name,
                kSkills[id].nlv > 1 ? " " : "");
            else nm[0] = 0;
            if (id > 0 && kSkills[id].nlv > 1)
                std::snprintf(nm + std::strlen(nm), sizeof nm - std::strlen(nm), "%s", Roman(lv));
            std::snprintf(b, sizeof b, "anim-group.lst.lskNm%d", k);
            Fit(b, nm, 820.0f, 39.0f);
        }
    }
    char nm[64], desc[512];
    if (pvNew) {
        std::snprintf(nm, sizeof nm, "%s", "CREATE LOADOUT");
        std::snprintf(desc, sizeof desc, "%s", g_store.n >= kCustomMax
            ? "You have the most custom loadouts there can be."
            : postmatch::Lo() != postmatch::LoState::List
                ? "New loadouts are made in GEAR UP from the menu."
                : "Make a new custom loadout. SELECT to name it, then choose its gear.");
    } else if (pvIdx >= 0) {
        LoadoutNameText(pvIdx, nm, sizeof nm);
        const int c = ClassOfIndex(pvIdx);
        std::snprintf(desc, sizeof desc, "%s", c >= 0 ? kClasses[c].desc : "Your own loadout. SELECT to change its gear.");
        if (shown && net::gunlimit::RowBlocked(pvIdx)) {
            // ext gl_detail_prefix: the dimmed row's description starts with the
            // tag-stripped "Too many of <GUN> on team." (gu_nofont).
            const char* gun = glcore::NameOf(net::ui::gearup13::LoadoutLimitMask(pvIdx));
            char pref[128], stripped[128], combined[512];
            std::snprintf(pref, sizeof pref, glcore::DetailPrefix(), gun ? gun : "?");
            StripTags(pref, stripped, sizeof stripped);
            std::snprintf(combined, sizeof combined, "%s%s", stripped, desc);
            std::snprintf(desc, sizeof desc, "%s", combined);
        }
    } else {
        nm[0] = 0; desc[0] = 0;
    }
    Fit("anim-group.lst.lsName", nm, 1000.0f, 60.0f);
    Desc("anim-group.lst.lsDesc", desc, 1000.0f, 36.0f, 560.0f);
    Fit("anim-group.lst.lsPerk", pvIdx == g_store.active ? net::clan::perk::GearUpLine() : "", 1160.0f, 30.0f);
    Txt("anim-group.lst.lsCur", pvIdx == g_store.active ? "THIS IS YOUR CURRENT LOADOUT" : "");
    char lp[32];
    LpText(lp, sizeof lp, shown ? kLpTotal - LoadoutCost(*shown) : kLpTotal);
    Txt("anim-group.lst.lsLP", lp);
    Bar("anim-group.lst.lsLBF", 2700.0f, 3700.0f, 1243.0f,
        shown ? static_cast<float>(kLpTotal - LoadoutCost(*shown)) / kLpTotal : 1.0f);
    PromptsList();
    DrawNameBox(now);
}

static void DrawSlots(uint64_t now)
{
    const Loadout cur = Current();
    for (int s = 0; s < kSlots; ++s) {
        const bool act = g.slot == s;
        char b[96];
        const int ws = SlotWeapon(s);
        const int id = IsSkillSlot(s) ? SkillId(SlotSkill(cur, s - GS_SK1, g_s4Current)) : 0;
        const bool none = IsSkillSlot(s) ? id == 0 : cur.w[ws] == kEmptyRow;
        const RowInfo r = IsSkillSlot(s) ? RowInfo{} : Row(ws, cur.w[ws]);
        char name[128], cost[32];
        if (IsSkillSlot(s)) {
            const int lv = SkillLevel(SlotSkill(cur, s - GS_SK1, g_s4Current));
            std::snprintf(name, sizeof name, "%s%s", id > 0 ? kSkills[id].name : "NOTHING",
                id > 0 && lv > 0 ? " " : "");
            if (id > 0 && lv > 0) std::snprintf(name + std::strlen(name), sizeof name - std::strlen(name), "%s", Roman(lv));
            CostText(cost, sizeof cost, id > 0 ? SkillCost(id, lv) : 0);
        } else {
            std::snprintf(name, sizeof name, "%s", none ? SlotNoneName(s) : r.name);
            CostText(cost, sizeof cost, none ? 0 : r.lp);
        }
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slTh%d.slIc%d", s, s, s);
        Img(b, none ? GU_NONE_ICON : IsSkillSlot(s) ? SkillIcon(id) : r.icon);
        Alpha(b, act ? 1.0f : 0.6f);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slNm%d", s, s);
        Fit(b, name, 480.0f, 45.0f, !act);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slCo%d", s, s);
        Fit(b, cost, 190.0f, 39.0f, !act);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slB%dF", s, s);
        Bar(b, 304.0f, 972.0f, 160.0f, none ? 0.0f
            : static_cast<float>(IsSkillSlot(s) ? SkillCost(id, SkillLevel(SlotSkill(cur, s - GS_SK1, g_s4Current))) : r.lp) / kLpTotal);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slTh%d.sl%dFill", s, s, s);
        FadePath(b, act || g.hovSlot == s, now);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slTh%d.sl%dFo", s, s, s);
        FadePath(b, act, now);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slRuT%d", s, s);
        FadePath(b, act, now);
        std::snprintf(b, sizeof b, "anim-group.ed.sl%d.slRuB%d", s, s);
        FadePath(b, act, now);
    }
}

static void DrawOptions(uint64_t now)
{
    const Loadout cur = Current();
    const char* head = SlotHead(g.slot);
    char sec[96];
    std::snprintf(sec, sizeof sec, "anim-group.ed.edHd");
    nrui::Section(sec, 1272.0f, 2500.0f, 300.0f, head, nullptr, 45.0f);
    for (int k = 0; k < kOptRows; ++k) {
        const int i = g.off + k;
        const bool have = i < g_nopt;
        char row[64];
        std::snprintf(row, sizeof row, "anim-group.ed.op%d", k);
        Vis(row, have);
        if (!have) continue;
        const OptView v = ViewOption(g_opts[i], cur);
        const bool foc = g.col == 1 && g.opt == i;
        char b[96];
        // The cost / state word is fitted first; the EQUIPPED chip takes its
        // translated width instead of the cost text on the equipped row.
        float cw = v.eq ? nrcore::Est(engine::locale::Tr("EQUIPPED"), 30.0f) * 1.06f + 32.0f
            : core::Est(engine::locale::Tr(v.cost), 36.0f);
        if (cw > 250.0f) cw = 250.0f;
        else if (cw < 70.0f) cw = 70.0f;
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opNm%d", k, k);
        Fit(b, v.name, 1184.0f - 236.0f - cw - 30.0f, 42.0f, !foc);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opCo%d", k, k);
        Fit(b, v.eq ? "" : v.cost, 250.0f, 36.0f);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opEq%d", k, k);
        nrui::Chip(b, "EQUIPPED", 0.0f, 1184.0f, 30.0f);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opEq%dBg", k, k);
        Vis(b, v.eq);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opEq%dTx", k, k);
        Vis(b, v.eq);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.opIc%d", k, k);
        Img(b, v.icon);
        Alpha(b, foc ? 1.0f : 0.55f);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.op%dFill", k, k);
        FadePath(b, foc || g.hovOpt == i, now);
        std::snprintf(b, sizeof b, "anim-group.ed.op%d.op%dFo", k, k);
        FadePath(b, foc, now);
        Alpha(row, v.dim ? 0.45f : 1.0f);
    }
    const bool sb = g_nopt > kOptRows;
    Vis("anim-group.ed.opSbT", sb);
    Vis("anim-group.ed.opSbH", sb);
    if (sb) {
        const uint64_t thumb = W("anim-group.ed.opSbH");
        if (thumb) {
            engine::widget::Scale(thumb, 1.0f, static_cast<float>(kOptRows) / static_cast<float>(g_nopt));
            engine::widget::Pivot(thumb, 2526.0f,
                392.0f + (1784.0f - 392.0f) * static_cast<float>(g.off) / static_cast<float>(g_nopt));
        }
    }
}

static void DrawDetails(uint64_t now)
{
    const Loadout cur = Current();
    const Option* op = g.opt >= 0 && g.opt < g_nopt ? &g_opts[g.opt] : nullptr;
    const OptView v = op ? ViewOption(*op, cur) : OptView{};
    char nm[160] = {}, ic[160] = {}, cs[64] = {}, ds[700] = {};
    std::snprintf(ic, sizeof ic, "%s", GU_EMPTY_ICON);
    bool showSt = false, showLv = false, showTg = false, showPu = false;
    int tgv = -1, stat[4] = {};
    char tgCo[2][24] = { {}, {} };
    uint32_t puCost = 0, puAcost = 0, puStart = 0;
    const char* puIc = GU_NONE_ICON, *puAm = nullptr;
    if (!op || op->kind == GO_NONE) {
        std::snprintf(nm, sizeof nm, "%s", v.name);
        std::snprintf(ic, sizeof ic, "%s", v.icon);
        std::snprintf(cs, sizeof cs, "%s", "FREE");
        std::snprintf(ds, sizeof ds, "%s", v.desc);
    } else if (op->kind == GO_SKILL) {
        const int id = static_cast<int>(op->row), lv = std::clamp(g_level[id], 1, 3);
        std::snprintf(nm, sizeof nm, "%s", kSkills[id].name);
        std::snprintf(ic, sizeof ic, "streaming/t2r/icons/skill-%s.png", kSkills[id].slug);
        if (SkillUnlocked(id, lv)) std::snprintf(cs, sizeof cs, "%s  %d LP", Roman(lv), SkillCost(id, lv));
        else std::snprintf(cs, sizeof cs, "%s  LOCKED", Roman(lv));
        showLv = true;
    } else {
        const int ws = SlotWeapon(g.slot);
        const uint32_t er = OptionRowNow(g.slot, *op, cur);
        const RowInfo shown = Row(ws, er), base = Row(ws, op->base);
        std::snprintf(nm, sizeof nm, "%s", shown.name);
        std::snprintf(ic, sizeof ic, "%s", shown.icon);
        if (shown.lp > 0) std::snprintf(cs, sizeof cs, "%d LP", shown.lp);
        else std::snprintf(cs, sizeof cs, "%s", "FREE");
        if (op->kind == GO_GUN) {
            std::snprintf(ds, sizeof ds, "%s", shown.desc);
            std::snprintf(nm, sizeof nm, "%s", shown.name && *shown.name ? shown.name : base.name);
            core::GunStatsFor(base.sid, stat);
            showSt = true;
            if (op->sj >= 0) {
                showTg = true;
                tgv = OptionVariant(g.slot, *op, cur);
                const RowInfo plain = Row(ws, op->row), supp = Row(ws, static_cast<uint32_t>(op->sj));
                if (plain.lp > 0) std::snprintf(tgCo[0], sizeof tgCo[0], "%d LP", plain.lp);
                else std::snprintf(tgCo[0], sizeof tgCo[0], "%s", "FREE");
                if (supp.lp > 0) std::snprintf(tgCo[1], sizeof tgCo[1], "%d LP", supp.lp);
                else std::snprintf(tgCo[1], sizeof tgCo[1], "%s", "FREE");
                if (tgv == 1 && shown.desc && *shown.desc) {
                    char tmp[700];
                    std::snprintf(tmp, sizeof tmp, "%s\nHides shots from appearing on enemy radar.", shown.desc);
                    std::snprintf(ds, sizeof ds, "%s", tmp);
                } else if (tgv == 1) {
                    std::snprintf(ds, sizeof ds, "%s", "Hides shots from appearing on enemy radar.");
                }
            }
        } else {
            const char* d0 = shown.desc ? shown.desc : "";
            std::snprintf(ds, sizeof ds, "%s%sOnce bought it is yours again at every spawn.",
                d0, *d0 ? "\n\n" : "");
            showPu = true;
            puCost = shown.buy;
            puAcost = shown.ammoCost && shown.ammoAmount ? shown.ammoCost : 0;
            puStart = puAcost || shown.start ? shown.start : 0;
            puIc = shown.icon;
            puAm = core::AmmoIcon(shown.sid);
        }
    }
    Img("anim-group.ed.dt.dtIc", ic);
    Fit("anim-group.ed.dt.dtNm", nm, 1040.0f, 63.0f);
    Txt("anim-group.ed.dt.dtCo", cs);
    {
        char chip[96];
        std::snprintf(chip, sizeof chip, "anim-group.ed.dt.dtEq");
        const float x = 2660.0f + nrcore::Est(engine::locale::Tr(cs), 42.0f) * 1.06f + 28.0f;
        nrui::Chip(chip, "EQUIPPED", x, 0.0f, 30.0f);
        std::snprintf(chip, sizeof chip, "anim-group.ed.dt.dtEqBg");
        Vis(chip, v.eq);
        std::snprintf(chip, sizeof chip, "anim-group.ed.dt.dtEqTx");
        Vis(chip, v.eq);
    }
    Desc("anim-group.ed.dt.dtDesc", showLv ? "" : ds, 1040.0f, 39.0f,
        showTg ? 200.0f : showPu ? 420.0f : showSt ? 420.0f : 900.0f);
    Txt("anim-group.ed.dt.dtVar", "");
    Vis("anim-group.ed.dt.dtSt", showSt);
    Vis("anim-group.ed.dt.dtTg", showTg);
    Vis("anim-group.ed.dt.dtPu", showPu);
    if (showPu) {
        char p[128], nb[24];
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtPu.puRow0.puIc0");
        Img(p, puIc);
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtPu.puRow0.puN0");
        std::snprintf(nb, sizeof nb, "%u", puCost);
        Txt(p, nb);
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtPu.puRow0");
        Vis(p, puCost != 0);
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtPu.puRow1");
        Vis(p, puAcost != 0);
        if (puAcost) {
            std::snprintf(p, sizeof p, "anim-group.ed.dt.dtPu.puRow1.puIc1");
            Img(p, puAm);
            std::snprintf(p, sizeof p, "anim-group.ed.dt.dtPu.puRow1.puN1");
            std::snprintf(nb, sizeof nb, "%u", puAcost);
            Txt(p, nb);
        }
        const bool starts = puStart != 0;
        Vis("anim-group.ed.dt.dtPu.puStLb", starts);
        Vis("anim-group.ed.dt.dtPu.puStIc", starts);
        Vis("anim-group.ed.dt.dtPu.puStN", starts);
        if (starts) {
            Txt("anim-group.ed.dt.dtPu.puStLb", "Starts with:");
            Img("anim-group.ed.dt.dtPu.puStIc", puAm);
            std::snprintf(nb, sizeof nb, "%u", puStart);
            Txt("anim-group.ed.dt.dtPu.puStN", nb);
        }
    }
    for (int k = 0; k < 2; ++k) {
        char p[128];
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtTg.tgB%d.tgNm%d", k, k);
        Fit(p, k ? "SUPPRESSED" : "UNSUPPRESSED", 440.0f, 30.0f, !(showTg && tgv == k));
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtTg.tgB%d.tgCo%d", k, k);
        Txt(p, tgCo[k]);
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtTg.tgB%d.tg%dFo", k, k);
        FadePath(p, showTg && tgv == k, now);
        std::snprintf(p, sizeof p, "anim-group.ed.dt.dtTg.tgB%d.tg%dFill", k, k);
        FadePath(p, showTg && (tgv == k || g.hovTg == k), now);
    }
    Vis("anim-group.ed.dt.dtLv", showLv);
    if (showSt) {
        for (int st = 0; st < 4; ++st) {
            char p[128], nb[24];
            std::snprintf(nb, sizeof nb, "%d | 10", stat[st]);
            std::snprintf(p, sizeof p, "anim-group.ed.dt.dtSt.stN%d", st);
            Txt(p, nb);
            std::snprintf(p, sizeof p, "anim-group.ed.dt.dtSt.st%dF", st);
            Bar(p, 2660.0f, 3700.0f, 1352.0f + 128.0f * static_cast<float>(st) + 39.0f,
                static_cast<float>(stat[st]) / 10.0f);
        }
    }
    if (showLv) {
        const int id = static_cast<int>(op->row), sk = g.slot - GS_SK1;
        const int in = OtherSkillSlot(id, sk);
        const uint64_t curv = SlotSkill(cur, sk, g_s4Current);
        for (int k = 0; k < 3; ++k) {
            const bool on = k < g_defs[id].nlv;
            char p[128], hd[96] = {};
            if (on) {
                if (!SkillUnlocked(id, k + 1)) std::snprintf(hd, sizeof hd, "%s  -  LOCKED", Roman(k + 1));
                else if (in == sk && SkillLevel(curv) == k + 1)
                    std::snprintf(hd, sizeof hd, "%s  -  %d LP  -  EQUIPPED", Roman(k + 1), SkillCost(id, k + 1));
                else std::snprintf(hd, sizeof hd, "%s  -  %d LP", Roman(k + 1), SkillCost(id, k + 1));
            }
            const float a = on ? (k + 1 == g_level[id] || g.hovLvl == k ? 1.0f : 0.45f) : 0.0f;
            std::snprintf(p, sizeof p, "anim-group.ed.dt.dtLv.lvHd%d", k);
            Txt(p, hd);
            Alpha(p, a);
            std::snprintf(p, sizeof p, "anim-group.ed.dt.dtLv.lvTx%d", k);
            Txt(p, on ? SkillDescription(id, k + 1) : "");
            Alpha(p, a);
        }
    }
}

static void DrawEdit(uint64_t now)
{
    DrawSlots(now);
    DrawOptions(now);
    DrawDetails(now);
    char lp[32];
    LpText(lp, sizeof lp, kLpTotal - LoadoutCost(Current()));
    Txt("anim-group.ed.lpN", lp);
    Bar("anim-group.ed.lpBF", 2660.0f, 3700.0f, 355.0f,
        static_cast<float>(kLpTotal - LoadoutCost(Current())) / kLpTotal);
    PromptsEdit();
    DrawNameBox(now);
}

// ---------------------------------------------------------------------------
// Input.
// ---------------------------------------------------------------------------
static void EnterSlot(int s)
{
    if (s < 0 || s >= kSlots) return;
    g.slot = s;
    g.col = 0;
    RebuildOptions();
    Sfx("sfx-cycle");
}

static void ListInput(uint64_t now, bool click)
{
    const int n = g_store.n + 1 + kClassCount;
    if (engine::menu_input::CommandRepeat(SID("menu-up"), g.hUp, g.nUp, now)) {
        g.lst = (g.lst + n - 1) % n; g.wcol = PosCol(g.lst, g_store.n); ScrollTo(g.lst, g.coff, g.cloff, g_store.n); Sfx("sfx-cycle");
    }
    if (engine::menu_input::CommandRepeat(SID("menu-down"), g.hDown, g.nDown, now)) {
        g.lst = (g.lst + 1) % n; g.wcol = PosCol(g.lst, g_store.n); ScrollTo(g.lst, g.coff, g.cloff, g_store.n); Sfx("sfx-cycle");
    }
    if (engine::menu_input::CommandEdge(SID("menu-left"), g.hLeft) || engine::menu_input::CommandEdge(SID("menu-right"), g.hRight)) {
        const int row = 1 - PosRow(g.lst, g_store.n);
        const int col = std::clamp(g.wcol, 0, RowLen(row, g_store.n) - 1);
        g.lst = RcPos(row, col, g_store.n);
        ScrollTo(g.lst, g.coff, g.cloff, g_store.n);
        Sfx("sfx-cycle");
    }
    const int wn = engine::menu_input::WheelNotches();
    if (wn && g_store.n + 1 > kVisibleRows) {
        g.coff = ScrollWindow(g.coff, g_store.n + 1, wn, kVisibleRows);
        if (PosRow(g.lst, g_store.n) == 0 && (g.lst < g.coff || g.lst >= g.coff + kVisibleRows))
            g.lst = std::clamp(g.lst, g.coff, g.coff + kVisibleRows - 1);
    }
    if (click && g.hovLst >= 0) {
        g.lst = g.hovLst;
        g.wcol = PosCol(g.lst, g_store.n);
        g.clickFrame = static_cast<int>(Frame());
        click = false;
        if (g.promptAct == 1) { ClosePage(true); return; }
        if (g.promptAct == 2) { SelectLoadout(PosIndex(g.lst, g_store.n), true); return; }
        if (g.promptAct == 5) {
            const int idx = PosIndex(g.lst, g_store.n);
            if (SlotOfIndex(idx) >= 0 && postmatch::Lo() == postmatch::LoState::List) {
                char def[64];
                LoadoutNameText(idx, def, sizeof def);
                NameBegin(2, SlotOfIndex(idx), def);
            }
            return;
        }
        // ext gu13_tick: a row click selects; clicking the already selected
        // custom loadout opens its editor.
        const int idx = PosIndex(g.lst, g_store.n);
        if (g.lst == g_store.n) NameCreate();
        else if (idx >= 0) {
            const bool again = idx == g_store.active && SlotOfIndex(idx) >= 0
                && postmatch::Lo() == postmatch::LoState::List;
            SelectLoadout(idx, again);
        }
        return;
    } else if (click && g.promptAct == 1) { ClosePage(true); return; }
    else if (click && g.promptAct == 2) { SelectLoadout(PosIndex(g.lst, g_store.n), true); return; }
    else if (click && g.promptAct == 5) {
        const int idx = PosIndex(g.lst, g_store.n);
        if (SlotOfIndex(idx) >= 0 && postmatch::Lo() == postmatch::LoState::List) {
            char def[64];
            LoadoutNameText(idx, def, sizeof def);
            NameBegin(2, SlotOfIndex(idx), def);
        }
        return;
    }

    const bool sel = engine::menu_input::CommandEdge(SID("menu-select"), g.hSel);
    if (sel && Frame() - static_cast<uint64_t>(g.clickFrame) >= 8) {
        const int idx = PosIndex(g.lst, g_store.n);
        if (g.lst == g_store.n) NameCreate();
        else if (idx >= 0) {
            const bool again = idx == g_store.active && SlotOfIndex(idx) >= 0;
            SelectLoadout(idx, again);
        }
    }
    if (!sel) {
        const bool next = engine::menu_input::CommandEdge(SID("menu-next"), g.hNext)
            || engine::text_input::Edge('E');
        if (next) {
            const int idx = PosIndex(g.lst, g_store.n);
            if (SlotOfIndex(idx) >= 0 && postmatch::Lo() == postmatch::LoState::List) {
                char def[64];
                LoadoutNameText(idx, def, sizeof def);
                NameBegin(2, SlotOfIndex(idx), def);
            }
        }
    }
}

static void EditInput(uint64_t now, bool click)
{
    const bool rst = engine::menu_input::CommandEdge(SID("menu-action"), g.hAct)
        || engine::window::KeyDown('R') && !g.hR;
    g.hR = engine::window::KeyDown('R');
    if (rst) ResetLoadout();

    // ext gearup13.c: menu-next / E / the RENAME prompt start the name box on
    // the edit view too (only the LO_LIST state may create / rename).
    if (postmatch::Lo() == postmatch::LoState::List && SlotOfIndex(g_store.active) >= 0
        && (engine::menu_input::CommandEdge(SID("menu-next"), g.hNext)
            || engine::text_input::Edge('E') || (click && g.promptAct == 5))) {
        char def[64];
        LoadoutNameText(g_store.active, def, sizeof def);
        NameBegin(0, SlotOfIndex(g_store.active), def);
        g.clickFrame = static_cast<int>(Frame());
        return;
    }

    const int wn = engine::menu_input::WheelNotches();
    if (wn && g_nopt > kOptRows) {
        g.off = ScrollWindow(g.off, g_nopt, wn, kOptRows);
        if (g.opt < g.off || g.opt >= g.off + kOptRows)
            g.opt = std::clamp(g.opt, g.off, g.off + kOptRows - 1);
    }
    if (click) {
        g.clickFrame = static_cast<int>(Frame());
        if (g.promptAct == 1) { ClosePage(false); return; }
        if (g.promptAct == 2) {
            if (g.col == 0) g.col = 1;
            else if (g_nopt > 0 && g.opt >= 0 && g.opt < g_nopt) Equip(g_opts[g.opt]);
            return;
        }
        if (g.promptAct == 3) { ResetLoadout(); return; }
        if (g.hovLvl >= 0 && g.col == 1 && g_nopt > 0 && g.opt >= 0 && g.opt < g_nopt
            && g_opts[g.opt].kind == GO_SKILL) {
            const int id = static_cast<int>(g_opts[g.opt].row);
            const int old = g_level[id];
            g_level[id] = g.hovLvl + 1;
            if (!SkillUnlocked(id, g_level[id]) || g_defs[id].nlv < g_level[id]) {
                Equip(g_opts[g.opt]);
                g_level[id] = old;
            } else Equip(g_opts[g.opt]);
            return;
        }
        if (g.hovTg >= 0 && g.col == 1 && g_nopt > 0 && g.opt >= 0 && g.opt < g_nopt
            && g_opts[g.opt].kind == GO_GUN && g_opts[g.opt].sj >= 0) {
            SetVariant(g.hovTg);
            return;
        }
        if (g.hovOpt >= 0) {
            g.col = 1;
            FocusOption(g.hovOpt, g_nopt, g.opt, g.off);
            if (g_nopt > 0 && g.opt >= 0 && g.opt < g_nopt) Equip(g_opts[g.opt]);
            return;
        }
        if (g.hovSlot >= 0) {
            if (g.hovSlot != g.slot) EnterSlot(g.hovSlot);
            else { g.col = 1; Sfx("sfx-select"); }
            return;
        }
    }

    if (g.col == 0) {
        if (engine::menu_input::CommandRepeat(SID("menu-up"), g.hUp, g.nUp, now))
            EnterSlot((g.slot + kSlots - 1) % kSlots);
        if (engine::menu_input::CommandRepeat(SID("menu-down"), g.hDown, g.nDown, now))
            EnterSlot((g.slot + 1) % kSlots);
        if (engine::menu_input::CommandEdge(SID("menu-right"), g.hRight)
            || engine::menu_input::CommandEdge(SID("menu-select"), g.hSel)
            && Frame() - static_cast<uint64_t>(g.clickFrame) >= 8)
            g.col = 1;
        return;
    }

    if (engine::menu_input::CommandRepeat(SID("menu-up"), g.hUp, g.nUp, now)) {
        FocusOption(g.opt > 0 ? g.opt - 1 : g_nopt - 1, g_nopt, g.opt, g.off); Sfx("sfx-cycle");
    }
    if (engine::menu_input::CommandRepeat(SID("menu-down"), g.hDown, g.nDown, now)) {
        FocusOption(g_nopt > 0 ? (g.opt + 1) % g_nopt : 0, g_nopt, g.opt, g.off); Sfx("sfx-cycle");
    }
    if (g_nopt <= 0) return;
    const Option& o = g_opts[std::clamp(g.opt, 0, g_nopt - 1)];
    if (o.kind == GO_GUN && o.sj >= 0) {
        if (engine::menu_input::CommandEdge(SID("menu-left"), g.hLeft)) { SetVariant(0); return; }
        if (engine::menu_input::CommandEdge(SID("menu-right"), g.hRight)) { SetVariant(1); return; }
    } else if (o.kind == GO_SKILL && g_defs[o.row].nlv > 1) {
        if (engine::menu_input::CommandEdge(SID("menu-left"), g.hLeft)) {
            if (g_level[o.row] > 1) --g_level[o.row];
            else { g.col = 0; return; }
            Equip(o); return;
        }
        if (engine::menu_input::CommandEdge(SID("menu-right"), g.hRight)) {
            if (g_level[o.row] < g_defs[o.row].nlv) ++g_level[o.row];
            Equip(o); return;
        }
    } else if (engine::menu_input::CommandEdge(SID("menu-left"), g.hLeft)) { g.col = 0; return; }
    if (engine::menu_input::CommandEdge(SID("menu-select"), g.hSel)
        && Frame() - static_cast<uint64_t>(g.clickFrame) >= 8)
        Equip(o);
}

static void BackInput()
{
    const bool back = engine::menu_input::CommandEdge(SID("menu-back"), g.hBack)
        || engine::text_input::Edge(VK_ESCAPE);
    if (!back) return;
    if (g.view == 1 && g.col == 1) { g.col = 0; return; }
    if (g.view == 1) { g.repushUntil = Frame() + 10; GotoList(); return; }
    ClosePage(true);
}

// ---------------------------------------------------------------------------
// Page fade / animation.
// ---------------------------------------------------------------------------
static void PageFade(uint64_t now)
{
    const float dt = std::min(50.0f, static_cast<float>(now - g.pageT0));
    g.pageT0 = now;
    if (g_pageFade < 1.0f) {
        const float t = std::clamp(static_cast<float>(now - g.enterMs) / 220.0f, 0.0f, 1.0f);
        g_pageFade = 1.0f - (1.0f - t) * (1.0f - t);
        (void)dt;
        Alpha("anim-group", g_pageFade);
    }
}
static void ViewSlide(uint64_t now)
{
    const float t = std::clamp(static_cast<float>(now - g.viewT0) / 170.0f, 0.0f, 1.0f);
    const float dx = (1.0f - core::Ease(t)) * 14.0f;
    const char* group = g.view == 1 ? "anim-group.ed" : "anim-group.lst";
    const uint64_t w = W(group);
    if (w) engine::widget::Pivot(w, dx, 0.0f);
}

} // namespace

// ---- gunlimit seam definitions (declared in gearup13.hpp; gunlimit.cpp calls them) ----

namespace {

uint32_t LimitMaskOfLoadout(const Loadout& l) noexcept
{
    const std::array<const char*, 3> ids = {
        Row(0, l.w[0]).sid,
        Row(1, l.w[1]).sid,
        Row(2, l.w[2]).sid,
    };
    return glcore::MaskOf(ids.data(), static_cast<int>(ids.size()));
}

Loadout LoadoutAt(int idx, uint64_t& s4) noexcept
{
    StoreLoad();
    Loadout l = SavedLoadout(idx, s4);
    l.s4 = s4;
    return l;
}

} // namespace

uint32_t LoadoutLimitMask(int idx) noexcept
{
    uint64_t s4 = 0;
    return LimitMaskOfLoadout(LoadoutAt(idx, s4));
}

uint32_t IntendedLimitMask() noexcept
{
    if (g_pending) {
        uint64_t s4 = 0;
        return LimitMaskOfLoadout(LoadoutAt(g_pending - 1, s4));
    }
    StoreLoad();
    return LimitMaskOfLoadout(Current());
}

int FirstAllowedLoadout(uint32_t blocked) noexcept
{
    StoreLoad();
    auto allowed = [&](int r) noexcept {
        if (SlotOfIndex(r) < 0 && ClassOfIndex(r) < 0) return false;
        uint64_t s4 = 0;
        const Loadout l = LoadoutAt(r, s4);
        return l.w[0] != kEmptyRow && ValidLoadout(l)
            && (LimitMaskOfLoadout(l) & blocked) == 0;
    };
    // ext gl_fallback order: preset classes first, then custom slots.
    for (int r = kCustom; r < kFirstExtra; ++r)
        if (allowed(r)) return r;
    for (int r = 0; r < kCustom; ++r)
        if (allowed(r)) return r;
    for (int r = kFirstExtra; r < kFirstExtra + (g_store.n - kCustom); ++r)
        if (allowed(r)) return r;
    return -1;
}

void ApplyGunlimitSwitch(int idx) noexcept
{
    if (SlotOfIndex(idx) < 0 && ClassOfIndex(idx) < 0) return;
    uint64_t s4 = 0;
    const Loadout l = LoadoutAt(idx, s4);
    g_store.active = idx;
    g_s4Current = s4;
    Loadout copy = l;
    copy.s4 = s4;
    // ext gl_switch: before the first spawn the lobby object is written at once;
    // once in the game the pick waits for the next life like any mid-match pick.
    if (net::match::liveness::Live() || postmatch::Lo() == postmatch::LoState::Match) {
        g_pending = idx + 1;
        SnapTake();
        TO1_LOG("gearup13: gunlimit switch to loadout %d pending for next life\n", idx);
    } else {
        g_pending = 0;
        WriteLobby(copy, true);
        TO1_LOG("gearup13: gunlimit switch to loadout %d applied now (pre-match)\n", idx);
    }
    StoreSave();
}

const char* LoadoutName(int idx, char* out, size_t cap) noexcept
{
    return LoadoutNameText(idx, out, cap);
}

bool Enabled()
{
    return NativeOn();
}

bool Active()
{
    return g.up && engine::widget::TopPage() == PageId();
}

void OpenMatchChange()
{
    if (!NativeOn() || !net::match::liveness::Live()) return;
    if (postmatch::Lo() == postmatch::LoState::Choose) return;
    if (Active()) return;
    if (g.up) LeavePage();
    // ext feature_match_loadout: snapshot the current life, mark LO_MATCH,
    // then push the same one list page (titled CHANGE LOADOUT).
    if (postmatch::Lo() != postmatch::LoState::Match)
        postmatch::NoteLoadoutClose();
    postmatch::NoteLoadoutOpen(true);
    EnterPage();
    PushPage();
}

void LocalSkillRows(uint8_t id[4], uint8_t lv[4]) noexcept
{
    for (int k = 0; k < 4; ++k) { id[k] = 0; lv[k] = 0; }
    if (!NativeOn()) return;
    StoreLoad();
    const Loadout& l = Current();
    const uint64_t v[4] = { l.k[0], l.k[1], l.k[2], l.s4 };
    for (int k = 0; k < 4; ++k) {
        const uint64_t norm = SkillNorm(v[k]);
        const int sid = SkillId(norm), level = SkillLevel(norm);
        if (sid && SkillUnlocked(sid, level)) {
            id[k] = static_cast<uint8_t>(sid);
            lv[k] = static_cast<uint8_t>(level);
        }
    }
}

int LocalSkillLevel(int id) noexcept
{
    uint8_t ids[4] = {}, levels[4] = {};
    LocalSkillRows(ids, levels);
    for (int k = 0; k < 4; ++k)
        if (ids[k] == id) return levels[k];
    return 0;
}

void Tick(uint64_t now)
{
    LjTick(now);                 // launcher file owner runs even when the page is disabled
    SnapTick();
    if (!NativeOn()) return;

    const uint64_t top = engine::widget::TopPage();
    const uint64_t id = PageId();
    if (top != id) {
        if (g.up) LeavePage();
        if (g.closeAt && Frame() >= g.closeAt) { g.closeAt = 0; PopPage(); }
        if (g.repushUntil && Frame() <= g.repushUntil && (postmatch::Lo() == postmatch::LoState::List
            || postmatch::Lo() == postmatch::LoState::Edit) && !OnStack()) {
            PushPage();
            return;
        }
        // Pre-match CHOOSE LOADOUT owns the list page for the whole countdown.
        // The matchflow page is closed by its own owner before this stage; do
        // not push over it while it is still up.
        if (postmatch::Lo() == postmatch::LoState::Choose) {
            if (top != StockId("matchflow") && !OnStack()) {
                EnterPage();
                PushPage();
            }
            return;
        }
        // The stock loadout / picker flow is replaced by the single 2013 page.
        if (IsStockLoadoutPage(top)) {
            PopPage();
            postmatch::NoteLoadoutOpen(net::match::liveness::Live());
            EnterPage();
            PushPage();
            return;
        }
        return;
    }

    // The countdown ended (or the match was cancelled): ext lo_choose() pops
    // the list so the level start sees the usual page stack.
    if (postmatch::Lo() == postmatch::LoState::Choose) {
        const int phase = engine::lobby::MatchPhase();
        const int code = engine::lobby::FlowCode();
        if (code >= 0 && (phase != 2 || code < 100 || code >= 130)) {
            postmatch::NoteLoadoutClose();
            LeavePage();
            PopPage();
            return;
        }
    }

    if (!g.up) EnterPage();
    g.widgets = W("anim-group") != 0;
    StoreLoad();
    ScanHovers();

    if (g.nameOn) {
        NameTick(now, engine::menu_input::ClickEdge());
    } else {
        const bool click = engine::menu_input::ClickEdge();
        BackInput();
        if (g.view == 0) ListInput(now, click);
        else EditInput(now, click);
    }

    // The engine may pop the page on menu-back; re-push it inside the window.
    if (g.repushUntil && Frame() <= g.repushUntil && !OnStack()) {
        PushPage();
        return;
    }
    if (g.closeAt && Frame() >= g.closeAt) {
        g.closeAt = 0;
        LeavePage();
        PopPage();
        return;
    }
    // CHOOSE / CHANGE LOADOUT are equip-only stages: the editor is never shown.
    if (g.view == 1 && (postmatch::Lo() == postmatch::LoState::Choose
        || (net::match::liveness::Live() && postmatch::Lo() != postmatch::LoState::Match)))
        GotoList();

    PreviewTick(now);
    FadeTick(now);
    if (g.widgets) {
        if (g.view == 0) DrawList(now); else DrawEdit(now);
        DrawFades(now);
        ViewSlide(now);
        PageFade(now);
    }
    char head[96];
    const postmatch::LoState lo = postmatch::Lo();
    if (g.view == 1) {
        LoadoutNameText(g_store.active, head, sizeof head);
    } else if (lo == postmatch::LoState::Choose) {
        const int code = engine::lobby::FlowCode();
        int left = code >= 100 ? code - 100 : (code >= 0 ? code : 0);
        if (left > 99) left = 99;
        std::snprintf(head, sizeof head,
            "CHOOSE LOADOUT - <font color=\x22#F0F0F0\x22>00:%02d</font>", left);
    } else if (lo == postmatch::LoState::Match) {
        std::snprintf(head, sizeof head, "%s", "CHANGE LOADOUT");
    } else {
        std::snprintf(head, sizeof head, "%s", "GEAR UP");
    }
    // ext nr_header("GEAR UP", page): the parent is the breadcrumb, the page
    // text is the state-specific title above.
    nrui::Header("GEAR UP", head);
}

void Reset()
{
    if (g.nameOn) NameEnd(false, "reset");
    g = State{};
    g_faders.clear();
    g_faderPaths.clear();
    g_pageFade = 0.0f;
    g_nopt = 0;
    g_pending = 0;
    g_snap = Snapshot{};
    g_s4Current = 0;
    g_lastDeny = 0;
    g_promptN = 0;
}

} // namespace net::ui::gearup13
