"""Survival skills, loadouts, ranks and leaderboard, achievements, customization."""
from data_1130 import SKILLS, ACH, CZ

ROMAN = ["I", "II", "III"]
MELEE_OWN = {"Counter Fighter", "Iron Grip", "Blade Discipline", "Heavy Hands", "Steady Stance", "Boxer's Footwork"}


def _skill_block(s):
    cost = " / ".join(s["cost"])
    lines = ["### {icon: assets/wiki/%s} %s" % (s["icon"], s["name"]), "{small: LP per level: %s}" % cost]
    for i, t in enumerate(s["lv"]):
        t = t.replace("|gen:flashlight|", "the mark key (T)")
        lines.append("- **%s**: %s" % (ROMAN[i], t))
    return "\n".join(lines)


def _skills_sections():
    first = [s for s in SKILLS if s["name"] not in MELEE_OWN]
    own = [s for s in SKILLS if s["name"] in MELEE_OWN]
    return [
        {"h": "2013 skills", "text": "\n\n".join(_skill_block(s) for s in first)},
        {"h": "Melee skills", "text": (
            "Made for [[brawl|BRAWL]], not in the 2013 game.\n\n" + "\n\n".join(_skill_block(s) for s in own))},
    ]


SKILLS_PAGE = {
    "slug": "survival-skills",
    "title": "Survival skills",
    "category": "Skills",
    "preset": "skill",
    "lead": (
        "Survival skills fill the four skill rows of a loadout. Each level costs loadout points (LP) from the same "
        "13 LP budget as your guns. Every skill and every level can be picked from the start: nothing is locked."
    ),
    "infobox": {
        "title": "Survival skills",
        "gold": False,
        "image": "assets/wiki/skills/jack.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Skill rows", "v": "4"},
            {"k": "Budget", "v": "13 LP {small: (shared with guns)}"},
            {"k": "Skills", "v": str(len(SKILLS))},
            {"k": "Unlocks", "v": "None needed"},
        ]}],
    },
    "sections": [
        {"h": "How skills work", "text": (
            "Pick up to four skills per loadout, each at the level you can pay for. A loadout change in a match takes "
            "effect at your next spawn. Most skills are the 2013 Factions skills with their 2013 numbers; the melee "
            "skills are new. **Jack of All Trades** bundles several level I skills for less than they cost alone."
        )},
    ] + _skills_sections(),
    "cats": ["Skills", "Loadouts"],
    "hidden": False,
    "home": False,
}

_CLASSES = [
    ("COMMANDO", "Full-Auto Rifle", "Shorty", "Pump Shotgun", "Marathon Runner I, Reviver II, Awareness I, Fortitude I"),
    ("MARKSMAN", "Hunting Rifle", "Revolver", "Military Sniper", "Sharpshooter II, Hawk-Eyed I, Strategist I, Sharp Ears I"),
    ("SHADOW", "Bow", "9mm", "Crossbow", "Covert Training II, Sharp Ears I, Agility I"),
    ("SUPPORT", "Semi-Auto Rifle", "9mm", "Double Barrel", "Reviver II, First-Aid Training II, Crafter I, Second Chance I"),
    ("RECON", "Frontier Rifle", "Enforcer", "Specter", "Hawk-Eyed I, Strategist II, Marathon Runner I"),
    ("BARRAGE", "Variable Rifle", "Shorty", "Assault Rifle", "Bomb Expert II, Explosion Expert I, Crafter I, Fortitude I"),
    ("SALVO", "Burst Rifle", "Burst Pistol", "El Diablo", "Gunslinger II, Sharpshooter I, Fortitude I"),
    ("SUPPRESSION", "Full-Auto Rifle (suppressed)", "9mm (suppressed)", "none", "Covert Training II, Agility I, Sharp Ears I, Strategist I"),
]

LOADOUTS = {
    "slug": "loadouts",
    "title": "Loadouts",
    "category": "Skills",
    "preset": "article",
    "lead": (
        "A loadout is one large firearm, one small firearm, one purchasable and four survival skills, all paid "
        "from **13 loadout points**. Build your own or start from one of eight ready classes."
    ),
    "infobox": {
        "title": "Loadout",
        "gold": False,
        "image": "assets/wiki/weapons/frontier-hd.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Budget", "v": "13 LP"},
            {"k": "Slots", "v": "Large, small, purchasable"},
            {"k": "Skill rows", "v": "4"},
            {"k": "Custom loadouts", "v": "6 {small: (up to 12 with CREATE LOADOUT)}"},
            {"k": "Ready classes", "v": "8"},
        ]}],
    },
    "sections": [
        {"h": "Rules", "text": (
            "- Guns, skills and silencers share the 13 LP. A loadout over 13 cannot be saved.\n"
            "- A silencer costs +2 LP on a large gun and +1 LP on a small gun. Bow, Revolver, Snubby, Shorty, "
            "Vintage Rifle and purchasables cannot be silenced.\n"
            "- One [[tactical-shotgun|Tactical Shotgun]] per team. If two players pick it at the same moment, one is "
            "moved to a class without it before the first spawn.\n"
            "- Change your loadout during a match and it takes effect at your next spawn.\n"
            "- You can also edit loadouts in the launcher's LOADOUT tab.\n\n"
            "Gun costs: [[weapons]]. Skill costs: [[survival-skills]]."
        )},
        {"h": "Ready classes", "text": (
            "Each class costs exactly 13 LP. The names come from the 2013 game; the kits are our own.\n\n"
            "| Class | Large | Small | Purchasable | Skills |\n"
            + "\n".join("| **%s** | %s | %s | %s | %s |" % c for c in _CLASSES)
        )},
    ],
    "cats": ["Skills", "Loadouts"],
    "hidden": False,
    "home": False,
}

RANKS = {
    "slug": "ranks",
    "title": "Ranks and leaderboard",
    "category": "Progression",
    "preset": "progression",
    "lead": (
        "There are no XP levels in Twelve Weeks. Your rank is the chalk badge next to your name: it shows how many "
        "clans you brought through twelve weeks and how many weeks you have survived in total."
    ),
    "infobox": {
        "title": "Rank",
        "gold": True,
        "image": "assets/wiki/factions/fac-wlf.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Symbol", "v": "Clans that survived 12 weeks {small: (10 symbols)}"},
            {"k": "Number", "v": "Weeks survived in total {small: (up to 999)}"},
            {"k": "Leaderboard", "v": "Top 10 by rating"},
        ]}],
    },
    "sections": [
        {"h": "Your badge", "text": (
            "- The **symbol** counts the clans you led to the end of a 12-week run, one of ten chalk symbols.\n"
            "- The **number** is every clan day you have survived, divided by seven: your total weeks. It never "
            "goes down, and it carries over when you start a new clan.\n"
            "- A clan that wins books its 84th day too, so a full run is 12 weeks.\n\n"
            "Clan days: [[clans-and-supplies]]."
        )},
        {"h": "Rank on the end page", "text": (
            "When a clan wins, the end page rubs out your old rank and chalks in the new one. In the CUSTOMIZE "
            "challenges, rank means 1 + clans survived, so a new player is rank 1."
        )},
        {"h": "Leaderboard", "text": (
            "MULTIPLAYER > LEADERBOARDS shows the **top 10** players with wins, losses, ratio and rating. It is ranked "
            "by a team **rating**, not by wins:\n\n"
            "- Everyone starts at 1000. A win against a stronger team moves you more than a win against a weaker one.\n"
            "- New accounts move faster for their first 20 rated matches.\n"
            "- Players with few matches are shown a bit lower until their rating settles.\n"
            "- Draws are not losses. Players who leave a match are not rated. Private matches do not count."
        )},
    ],
    "cats": ["Progression"],
    "hidden": False,
    "home": False,
}

_GROUP = [("melee", "Melee"), ("weapon", "Weapons"), ("skill", "Skill"), ("stats", "Stats"), ("clan", "Clan"), ("secret", "Secret")]


def _ach_text(g):
    rows = [a for a in ACH if a["group"] == g]
    return "| Achievement | How |\n" + "\n".join(
        "| **%s** | %s |" % (a["name"], "{small: hidden until unlocked}" if a["hidden"] else a["cond"]) for a in rows)


ACHIEVEMENTS = {
    "slug": "achievements",
    "title": "Achievements",
    "category": "Progression",
    "preset": "article",
    "lead": (
        "%d achievements track what you do across matches and clans. The server decides every unlock. Five of "
        "them also unlock a piece of clothing." % len(ACH)
    ),
    "infobox": None,
    "sections": [
        {"h": "Rewards", "text": (
            "| Achievement | Unlocks |\n"
            "| HAMMER TIME | Abby's gas mask {small: (story masks are not offered yet)} |\n"
            "| THE PROPHET PROVIDES | Elder's hooded coat (Seraphites) |\n"
            "| ROBIN HOOD | Islander long coat (Seraphites) |\n"
            "| WOLF PACK | M-65 jacket (WLF) |\n"
            "| SAFECRACKER | Tortured (Seraphites) |\n\n"
            "No achievement pays parts. A single match adds at most 60 to any counter. These items show the "
            "achievement's progress bar in CUSTOMIZE."
        )},
    ] + [{"h": t, "text": _ach_text(g)} for g, t in _GROUP],
    "cats": ["Progression"],
    "hidden": False,
    "home": False,
}

_HIDE_ITEMS = ("DINA'S GAS MASK", "ELLIE'S GAS MASK", "ABBY'S GAS MASK", "LEV'S GAS MASK", "BONG MASK")


def _cz_text(fac):
    out = []
    for g in CZ:
        if g["fac"] != fac or g["cat"] == "SEX":
            continue
        items = [(n, h) for n, h in g["items"] if not n.startswith("KELLIE") and n not in _HIDE_ITEMS
                 and not h.startswith("KELLIE")]
        if not items:
            continue
        out.append("### %s %s" % (g["sex"].title(), g["cat"].title()))
        out.append("| Item | Unlock |")
        for n, h in items:
            note = ""
            if "tier" in h:
                h = h.split(" (tier")[0]
                note = " {small: not wearable in a match yet}"
            out.append("| %s | %s%s |" % (n.title(), "free" if h == "free" else h.capitalize(), note))
        out.append("")
    return "\n".join(out).strip()


CUSTOMIZE = {
    "slug": "customization",
    "title": "Customization",
    "category": "Progression",
    "preset": "article",
    "lead": (
        "MULTIPLAYER > CUSTOMIZE dresses your character: headwear, torso, lower, backpack, face, melee style and "
        "mask, separately for the WLF and the Seraphites. Each item has its own challenge."
    ),
    "infobox": {
        "title": "Customize",
        "gold": False,
        "image": "assets/wiki/factions/clan-sera.jpg",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Factions", "v": "WLF, Seraphites"},
            {"k": "Unlock by", "v": "Challenges per item"},
            {"k": "Progress", "v": "Per faction"},
        ]}],
    },
    "sections": [
        {"h": "How unlocks work", "text": (
            "- Every category has a free default. Other items unlock with a challenge: downs with a certain gun, "
            "executions, revives, marks, wins, weeks survived, clan size, rank and more.\n"
            "- Progress counts for the side you played the match as. A Seraphite match does not count toward WLF items.\n"
            "- Five items come from [[achievements]].\n"
            "- Unlocks are kept per Steam account, so a rename keeps them.\n"
            "- **UNLOCKED ONLY** (U, pad L3) hides the items you have not unlocked yet."
        )},
        {"h": "WLF", "text": _cz_text("WLF")},
        {"h": "Seraphites", "text": _cz_text("SERAPHITES")},
    ],
    "cats": ["Progression"],
    "hidden": False,
    "home": False,
}

PAGES = [SKILLS_PAGE, LOADOUTS, RANKS, ACHIEVEMENTS, CUSTOMIZE]
