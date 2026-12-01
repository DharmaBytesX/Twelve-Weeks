"""Weapons overview, in-match store and armour, crafting and throwables. Live build 203."""

W = "assets/wiki/weapons/"


def _ico(pic, slug, name):
    ico = "{icon: %s%s} " % (W, pic) if pic else ""
    return ico + ("[[%s]]" % slug if slug else name)


_LARGE = [  # pic, slug, name, LP, silencer, body/head damage, mag, start ammo, upgrade parts
    ("vepr.png", "variable-rifle", "Variable Rifle", "2", "yes", "32 / 64", "10", "10", "300 / 700"),
    ("remington-bolt-scp.png", "hunting-rifle", "Hunting Rifle", "2", "yes", "64 / 110", "{TODO}", "{TODO}", "300 / 600"),
    ("bow.png", "bow", "Bow", "3", "no", "55 / 110", "1", "7", "300 / 600"),
    ("mpx5-nocan-hd.png", "full-auto-rifle", "Full-Auto Rifle", "2", "yes", "20 / 52", "12", "12", "300 / 600"),
    ("m14-hd.png", "semi-auto-rifle", "Semi-Auto Rifle", "2", "yes", "34 / 68", "8", "8", "400 / 600"),
    ("tac-shotgun-hd.png", "tactical-shotgun", "Tactical Shotgun", "3", "yes", "pellets, 2 shots up close", "3", "6", "400 / 800"),
    ("frontier-hd.png", "frontier-rifle", "Frontier Rifle", "2", "yes", "66 / 92", "4", "8", "300 / 600"),
    ("burst-rifle-hd.png", "burst-rifle", "Burst Rifle", "2", "yes", "20 / 60", "9", "15", "300 / 600"),
    ("vintage-rifle-hd.png", "vintage-rifle", "Vintage Rifle", "2", "no", "66 / 92 {small: (less past 15 m)}", "2", "6", "300 / 600"),
]
_SMALL = [
    ("colt-hd.png", "9mm-pistol", "9mm Pistol", "0", "yes", "20 / 60", "7", "10", "250 / 500"),
    ("revolver-brl.png", "revolver", "Revolver", "0", "no", "34 / 68", "6", "7", "300 / 500"),
    ("snubby-hd.png", "snubby", "Snubby", "0", "no", "25 / 34 {small: (full to 8 m)}", "5", "7", "300 / 500"),
    ("glock.png", "burst-pistol", "Burst Pistol", "1", "yes", "22 / 44", "9", "9", "300 / 500"),
    ("cz75-hd.png", "enforcer", "Enforcer", "1", "yes", "25 / 50", "7", "8", "300 / 500"),
    ("shorty-hd.png", "shorty", "Shorty", "1", "no", "2 shots up close", "2", "5", "300 / 500"),
]
_BUY = [  # pic, slug, name, LP, price, start ammo, ammo pack
    ("pump-shotgun.png", "pump-shotgun", "Pump Shotgun", "4", "400", "{TODO}", "2 for 400"),
    ("hunting-pistol.png", "hunting-pistol", "Hunting Pistol", "3", "{TODO}", "{TODO}", "{TODO}"),
    ("specter.png", "", "Specter", "3", "350", "15", "14 for 420"),
    ("crossbow.png", "", "Crossbow", "3", "350", "4 bolts", "4 for 380"),
    ("el-diablo-hd.png", "", "El Diablo", "3", "270", "3", "3 for 450"),
    ("machete-hd.png", "machete", "Machete", "3", "550", "-", "-"),
    ("milsniper-hd.png", "military-sniper", "Military Sniper", "3", "440", "4", "4 for 320"),
    ("double-barrel-hd.png", "", "Double Barrel", "1", "240", "4", "4 for 280"),
    ("assault-rifle.png", "", "Assault Rifle", "3", "350", "10", "10 for 420"),
    ("flamethrower.png", "", "Flamethrower", "2", "240", "30", "30 for 360"),
    ("dragon-buckshot-hd.png", "", "Dragon's Buckshot", "2", "300", "4", "4 for 340"),
    ("", "", "Combat Rifle", "3", "450", "{TODO}", "6 for 300"),
]


def _table(rows, kind):
    if kind == "buy":
        head = "| Weapon | LP | Price | Starting ammo | Ammo pack |"
        body = ["| %s | %s | %s | %s | %s |" % (_ico(p, s, n), lp, pr, st, am) for p, s, n, lp, pr, st, am in rows]
    else:
        head = "| Weapon | LP | Silencer | Damage body / head | Magazine | Starting ammo | Upgrades I / II |"
        body = ["| %s | %s | %s | %s | %s | %s | %s |" % (_ico(p, s, n), lp, sv, dm, mg, st, up)
                for p, s, n, lp, sv, dm, mg, st, up in rows]
    return "\n".join([head] + body)


WEAPONS = {
    "slug": "weapons",
    "title": "Weapons",
    "category": "Weapons",
    "preset": "article",
    "lead": (
        "Every loadout carries a **large firearm**, a **small firearm** and a **purchasable** you buy during the "
        "match. Guns, skills and the silencer share one budget of **13 loadout points** (LP). Every player has "
        "100 health; damage below is per hit."
    ),
    "infobox": None,
    "sections": [
        {"h": "Large firearms", "text": _table(_LARGE, "gun") + (
            "\n\n{small: The [[tactical-shotgun|Tactical Shotgun]] is limited to one per team. A suppressed large gun costs +2 LP.}")},
        {"h": "Small firearms", "text": _table(_SMALL, "gun") + (
            "\n\n{small: A suppressed small gun costs +1 LP. Snubby: three headshots to down.}")},
        {"h": "Purchasables", "text": (
            "Pick one in your loadout, then buy it with parts in the match. Once bought it comes back on every "
            "respawn. Purchasables cannot be upgraded or silenced. Each ammo buy for the same gun costs 40 parts "
            "more than the last (up to four steps).\n\n" + _table(_BUY, "buy") + "\n\n"
            "- **Specter**: silenced full-auto. **Crossbow**: bolts stick and bleed the target, bolts in scenery can "
            "be picked up. **El Diablo**: scoped revolver, its own ammo. **Military Sniper**: a headshot downs and "
            "executes. **Flamethrower**: short stream that kills outright. **Dragon's Buckshot**: a double barrel "
            "with fire shells.\n"
            "- **Combat Rifle**: a semi-automatic rifle, three body shots to down.\n"
            "- A purchasable's magazine and spare ammo carry over between lives."
        )},
        {"h": "Upgrades", "text": (
            "Every loadout gun has two upgrade levels, bought in the match from the store. They improve reload "
            "speed, rate of fire, magazine size, starting ammo, accuracy and recoil (the bow: draw speed, reload, "
            "starting ammo, accuracy). Upgrades last for the match. See [[store-and-armor]]."
        )},
        {"h": "Ammo", "text": (
            "Guns that share an ammo type share one pool:\n\n"
            "| Ammo | Guns |\n"
            "| Pistol | 9mm, Burst Pistol, Enforcer |\n"
            "| Revolver | Revolver, Snubby |\n"
            "| Rifle | Variable Rifle, Semi-Auto Rifle, Burst Rifle |\n"
            "| Heavy rifle | Hunting Rifle, Frontier Rifle, Vintage Rifle, Military Sniper |\n"
            "| Full-auto | Full-Auto Rifle |\n"
            "| Assault Rifle | Assault Rifle |\n"
            "| Shotgun | Tactical Shotgun, Pump Shotgun |\n"
            "| Short shells | Shorty, Double Barrel, Dragon's Buckshot |\n"
            "| Arrows | Bow |\n\n"
            "You spawn with a loaded magazine plus a reserve. Supply boxes top up your guns; how much depends on "
            "how the match is going for you. The [[survival-skills|Scavenger]], [[survival-skills|Lucky Break]], "
            "[[survival-skills|Gunslinger]] and [[survival-skills|Second Chance]] skills add more."
        )},
        {"h": "Melee weapons", "text": "Fists, found melee weapons and the machete: see [[brawl]]."},
    ],
    "cats": ["Weapons"],
    "hidden": False,
    "home": False,
}

STORE = {
    "slug": "store-and-armor",
    "title": "Store and armor",
    "category": "Weapons",
    "preset": "article",
    "lead": (
        "Parts you earn in a match are spent in the in-match store: ammo, upgrades, your purchasable and armor. "
        "Spending never lowers what your clan gets at the end of the match."
    ),
    "infobox": {
        "title": "Store",
        "gold": False,
        "image": "assets/wiki/supplies/parts.png",
        "caption": "Parts",
        "bands": [{"name": "", "rows": [
            {"k": "Currency", "v": "Parts"},
            {"k": "Kept", "v": "Between lives, not between matches"},
            {"k": "Armor", "v": "450, 500, 575, then +75"},
            {"k": "Vest", "v": "50 points"},
            {"k": "Helmet", "v": "100 points"},
        ]}],
    },
    "sections": [
        {"h": "What you can buy", "text": (
            "The store has a branch for each gun slot: **ammo** and **upgrades** for your large and small firearm, "
            "the **purchasable** itself and then its ammo, plus **armor**. Armor, the purchasable and upgrades stay "
            "with you when you die.\n\n"
            "| Gun | Ammo pack | Upgrade I / II |\n"
            "| Hunting Rifle | 3 for 240 | 300 / 600 |\n"
            "| Bow | 3 arrows for 195 | 300 / 600 |\n"
            "| Full-Auto Rifle | 5 for 200 | 300 / 600 |\n"
            "| Semi-Auto Rifle | 4 for 220 | 400 / 600 |\n"
            "| Burst Rifle | 3 for 120 | 300 / 600 |\n"
            "| Enforcer | 5 for 160 | 300 / 500 |\n"
            "| Shorty | 1 for 75 | 300 / 500 |\n\n"
            "{small: Ammo prices of the other loadout guns: {TODO}.} Purchasable prices: [[weapons]]."
        )},
        {"h": "Armor", "text": (
            "- **Vest**: 50 points, takes body hits from guns.\n"
            "- **Helmet**: 100 points, takes headshots.\n\n"
            "Each piece takes the whole hit until its points run out, then breaks. Leg hits and melee go around it. "
            "The first armor costs **450**, then 500, then 575, and 75 more for each buy after that. Prices reset "
            "every match."
        )},
        {"h": "Cheaper prices", "text": (
            "| Source | Discount |\n"
            "| Booster: Cheaper Ammo | ammo 25 % off for the match |\n"
            "| Booster: Cheaper Armor | armor 25 % off |\n"
            "| Booster: Cheaper Purchased Weapons | purchasables 25 % off |\n"
            "| Second Chance II | armor 25 % off after two deaths without a down |\n\n"
            "Boosters: [[missions-and-events]]."
        )},
        {"h": "Earning parts", "text": (
            "| Action | Supply Raid | Interrogation |\n"
            "| Downed Enemy | 100 | 50 |\n"
            "| Execution | 50 | 30 |\n"
            "| Assist | 50 | 30 |\n"
            "| Special Execution | 75 | 75 |\n"
            "| Shiv kill | 75 | 75 |\n"
            "| Revive | 100 | 100 |\n"
            "| Gift {small: (a crafted item to a teammate)} | 100 | 100 |\n"
            "| Craft an item | 30 | 30 |\n"
            "| Heal Teammate | 10 a second {small: (20 with First-Aid III)} | same |\n"
            "| Marked Enemy | 15 | 15 |\n"
            "| Marked Target Killed | 25 | 25 |\n"
            "| Rapid Kill, Kill While Hurt, Retaliation, Team Revenge | 50 each | 50 each |\n"
            "| Streak Stopped {small: (target had 6+ downs)} | 200 | 200 |\n"
            "| Molotov or Nail Bomb Kill | 25 | 25 |\n"
            "| Multi-Kill {small: (explosion)} | 50 | 50 |\n\n"
            "On top: **Comeback Bonus** +25 % while your team is 3+ lives behind (+50 % at 6+), **Attack Bonus** "
            "+10 % during a clan attack, **Booster Bonus** +10 % with Increased Part Earnings. "
            "[[survival-skills|Collector]] adds 10 / 20 %.\n\n"
            "Match-end parts: [[supply-raid]], [[interrogation]]. 50 parts = 1 supply for your clan: [[clans-and-supplies]]."
        )},
    ],
    "cats": ["Weapons", "Supplies"],
    "hidden": False,
    "home": False,
}

CRAFTING = {
    "slug": "crafting",
    "title": "Crafting",
    "category": "Weapons",
    "preset": "article",
    "lead": (
        "Ingredients from supply boxes turn into health kits, bombs and shivs from the backpack craft menu. "
        "Every crafted item pays 30 parts."
    ),
    "infobox": {
        "title": "Crafting",
        "gold": False,
        "image": "assets/wiki/supplies/molotov.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Recipes", "v": "6"},
            {"k": "Parts per craft", "v": "30"},
            {"k": "Health kits carried", "v": "3 {small: (4 with Fortitude II)}"},
        ]}],
    },
    "sections": [
        {"h": "Ingredients", "text": (
            "[icons: assets/wiki/supplies/alcohol.png = Alcohol, assets/wiki/supplies/rag.png = Rag, assets/wiki/supplies/canister.png = Canister, "
            "assets/wiki/supplies/explosive.png = Explosive, assets/wiki/supplies/binding.png = Binding, assets/wiki/loot/blade.png = Blade]\n\n"
            "Supply boxes give up to three ingredients per opening. Your first three boxes of a match, before your "
            "first death, give a fixed starter set."
        )},
        {"h": "Recipes", "text": (
            "| Item | Ingredients |\n"
            "| {icon: assets/wiki/loot/first-aid.png} Health Kit | alcohol + rag |\n"
            "| {icon: assets/wiki/supplies/molotov.png} Molotov | alcohol + rag |\n"
            "| {icon: assets/wiki/supplies/pipebomb.png} Nail bomb | explosive + canister + alcohol |\n"
            "| Smoke bomb | explosive + canister |\n"
            "| {icon: assets/wiki/supplies/shiv.png} Shiv | binding + blade |\n"
            "| Melee upgrade | {TODO} |\n\n"
            "{small: Craft time is the game's own (about 3 s). Crafter makes it faster.}"
        )},
        {"h": "Throwables", "text": (
            "| Item | Effect |\n"
            "| **Nail bomb** | 1.5 s fuse; kills within 2 m, heavy damage to 3.5 m, some to 5 m; needs a clear line from the blast |\n"
            "| **Molotov** | bursts on impact; kills a standing player within 1.6 m, burns 20 health a second, flames last about 14 s |\n"
            "| **Smoke bomb** | 1.5 s fuse; no damage, stuns players within 4.25 m; a stunned enemy can be shivved from the front |\n"
            "| **Placed bomb** | a trap that goes off when an enemy comes near; kills within 3 m |\n\n"
            "Your own smoke stuns you too, unless you have [[survival-skills|Bomb Expert]] III. "
            "[[survival-skills|Explosion Expert]] makes blasts bigger. Only you or an enemy can set off your placed "
            "bomb by shooting it."
        )},
        {"h": "Health kits", "text": (
            "A health kit heals you to full and you can move while using it. Carry up to 3 (4 with Fortitude II). "
            "Second Chance gives you a free kit when you have none and drop below 50 % health."
        )},
        {"h": "Shivs", "text": "Who can be shivved and when: [[brawl|BRAWL]], section Shivs."},
        {"h": "Skills", "text": (
            "- [[survival-skills|Crafter]]: craft faster; II/III send a gift box to the nearest teammate every 3 / 2 crafts.\n"
            "- [[survival-skills|Brawler]]: melee upgrades in half the time.\n"
            "- [[survival-skills|Executioner]]: extra shiv uses per crafted shiv.\n"
            "- [[survival-skills|First-Aid Training]]: use health kits faster, heal teammates.\n"
            "- [[survival-skills|Lucky Break]]: more ingredients per box."
        )},
    ],
    "cats": ["Weapons", "Supplies"],
    "hidden": False,
    "home": False,
}

PAGES = [WEAPONS, STORE, CRAFTING]

# Admin weapon drafts: only {TODO} / {bar: 0} values get filled; written values stay.
# slug -> {row key: value}
DRAFT_FILL = {
    "frontier-rifle": {"Starting ammo": "8 {small: (4 loaded + 4)}", "Magazine": "4", "Ammo": "Heavy rifle"},
    "snubby": {"Starting ammo": "7 {small: (5 loaded + 2)}", "Magazine": "5", "Ammo": "Revolver"},
    "revolver": {"Magazine": "6", "Ammo": "Revolver"},
    "9mm-pistol": {"Starting ammo": "10 {small: (7 loaded + 3)}", "Magazine": "7", "Ammo": "Pistol"},
    "burst-pistol": {"Starting ammo": "9 {small: (9 loaded)}", "Magazine": "9", "Ammo": "Pistol"},
    "enforcer": {"Magazine": "7", "Ammo": "Pistol"},
    "shorty": {"Starting ammo": "5 {small: (2 loaded + 3)}", "Magazine": "2", "Ammo": "Short shells"},
    "variable-rifle": {"Starting ammo": "10 {small: (10 loaded)}", "Magazine": "10", "Ammo": "Rifle"},
    "hunting-rifle": {"Ammo": "Heavy rifle"},
    "full-auto-rifle": {"Starting ammo": "12 {small: (12 loaded)}", "Magazine": "12", "Ammo": "Full-auto"},
    "semi-auto-rifle": {"Starting ammo": "8 {small: (8 loaded)}", "Magazine": "8", "Ammo": "Rifle"},
    "burst-rifle": {"Starting ammo": "15 {small: (9 loaded + 6)}", "Magazine": "9", "Ammo": "Rifle",
                    "Fire rate": "{bar: 7}", "Reload speed": "{bar: 6}", "Damage": "{bar: 4}", "Accuracy": "{bar: 4}"},
    "military-sniper": {"Loadout points": "3", "Starting ammo": "4 {small: (loaded, no reserve)}", "Magazine": "5",
                        "Ammo": "Heavy rifle", "Fire rate": "{bar: 3}", "Reload speed": "{bar: 3}", "Damage": "{bar: 9}",
                        "Accuracy": "{bar: 10}"},
    "tactical-shotgun": {"Starting ammo": "6 {small: (3 loaded + 3)}", "Ammo": "Shotgun",
                         "Fire rate": "{bar: 2}", "Reload speed": "{bar: 4}", "Damage": "{bar: 8}", "Accuracy": "{bar: 6}"},
    "pump-shotgun": {"Ammo": "Shotgun"},
}
