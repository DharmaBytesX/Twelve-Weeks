"""Clans and supplies (update of the start page), missions, events, boosters and perks."""

CLANS = {
    "slug": "clans-and-supplies",
    "title": "Clans and supplies",
    "category": "Progression",
    "preset": "progression",
    "lead": (
        "> Seattle has been under the boot of the outbreak for years. Food, medicine and ammunition are worth more "
        "than anything else, and every group in the city wants the same scraps. You lead a small clan. Keep it fed, "
        "keep it healthy, and keep it alive for twelve weeks."
    ),
    "infobox": {
        "title": "Clan",
        "gold": True,
        "image": "assets/wiki/factions/clan-wlf.jpg",
        "caption": "A WLF clan",
        "bands": [{"name": "General information", "rows": [
            {"k": "Run length", "v": "12 weeks {small: (won after day 83)}"},
            {"k": "One day", "v": "One match"},
            {"k": "Start size", "v": "5 survivors"},
            {"k": "Factions", "v": "WLF, Seraphites"},
            {"k": "1 supply", "v": "50 parts"},
            {"k": "Need per day", "v": "5 + 0.8 x survivors {small: (rounded up)}"},
            {"k": "Events", "v": "Every 5 days"},
            {"k": "Biggest clan", "v": "512"},
        ]}],
    },
    "sections": [
        {"h": "Your clan", "text": (
            "[img: assets/wiki/scenes/wlf-hq.jpg | Strength in numbers. | left]\n"
            "Pick the **WLF** or the **Seraphites** on CHOOSE YOUR SIDE. You can only pick again when your clan has "
            "died or won. The side changes the story, art and voices, not the rules.\n\n"
            "Every match you finish counts as **one day**. At the start of each match the game tells you how many "
            "supplies your clan needs that day. Bring back more than that and the extra feeds the sick and hungry "
            "and draws new survivors in. Bring back less and survivors get hungry, then sick, then die.\n\n"
            "[icons: assets/wiki/clan/survivor-happy.png = Healthy, assets/wiki/clan/survivor-hungry.png = Hungry, "
            "assets/wiki/clan/survivor-sick.png = Sick, assets/wiki/clan/survivor-dead.png = Dead]\n\n"
            "A clan that lives through day 83 has won its run. See [[ranks]]."
        )},
        {"h": "Supplies", "text": (
            "Supplies come from two places:\n\n"
            "- **Parts**: everything you earn in a match, **50 parts = 1 supply**. Spending parts in the store does not "
            "lower this.\n"
            "- **Supply bottles**: every enemy you down or execute leaves a satchel worth 1 supply for you at the body. "
            "Pick it up with the interact button ([[survival-skills|Scavenger]] II picks it up for you).\n\n"
            "| Survivors | Supplies needed per day |\n"
            "| 5 | 9 |\n"
            "| 10 | 13 |\n"
            "| 20 | 21 |\n"
            "| 25 | 25 |\n"
            "| 50 | 45 |\n"
            "| 100 | 85 |\n\n"
            "### Match-end parts\n"
            "| Mode | Win | Loss | Last One Standing |\n"
            "| [[supply-raid]] | 1250 | 750 | 500 |\n"
            "| [[interrogation]] | 1000 | 650 | 200 |\n\n"
            "{small: The 2013 values.}\n\n"
            "Per-action parts: [[store-and-armor]]."
        )},
        {"h": "Good days and bad days", "text": (
            "### Short of supplies\n"
            "- Three quarters of the shortfall turns healthy survivors hungry.\n"
            "- Some survivors fall sick (about 0.3 per missing supply).\n"
            "- Some of the sick die (about one in five each bad day).\n\n"
            "### More than enough\n"
            "- Hungry and sick survivors recover.\n"
            "- New survivors join (about one per ten spare supplies).\n"
            "- Nobody dies on a good day.\n\n"
            "### Days that do not count\n"
            "- A match you leave early counts as a day with **0 supplies**.\n"
            "- A match where you did nothing (no parts, no bottle) still applies the shortfall, but the day counter does not move.\n"
            "- If you were kicked, the match was abandoned, or the host dropped, the shortfall is forgiven.\n"
            "- A late join into a lopsided or half-finished match is protected: it cannot cost your clan anything."
        )},
        {"h": "The clan page", "text": (
            "[img: assets/wiki/supplies/journal.png | The journal. | right]\n"
            "Open **CLAN** in the multiplayer menu (or the launcher's CLAN tab):\n\n"
            "- **OVERVIEW**: survivors, supplies, camp mood.\n"
            "- **SURVIVORS**: every member has a name, a role (scavenger, medic, cook, guard, mechanic, scout and "
            "more), a mood, and an illness when sick.\n"
            "- **RAIDS**: your matches.\n"
            "- **JOURNAL**: one entry per day, written from what really happened, kept for the whole run.\n\n"
            "The names and stories only describe the numbers: whoever the journal says is sick really is."
        )},
        {"h": "Events and missions", "text": (
            "Every five days something happens to your clan: survivors to take in, or an attack. The mission you play "
            "over the next three matches decides how it turns out. See [[missions-and-events]]."
        )},
        {"h": "When it ends", "text": (
            "- **Clan dead**: when the last survivor is gone, the end page shows THE LAST OF THEM and the week the clan fell.\n"
            "- **Clan won**: after day 83, THEY MADE IT and your new rank.\n\n"
            "Either way you pick a side again and start over with 5 survivors. Weeks survived, clans won and clans lost "
            "carry over to your [[ranks|rank]]."
        )},
    ],
    "cats": ["Progression", "Clans", "Supplies"],
    "hidden": False,
    "home": False,
}

_EVENTS = [
    ("Week 1, day 6", "Growth"), ("Week 2, day 4", "Growth"), ("Week 3, day 2", "**Attack** (early)"),
    ("Week 3, day 7", "Growth"), ("Week 4, day 5", "Growth"), ("Week 5, day 3", "**Attack** (early, infected horde)"),
    ("Week 6, day 1", "**Attack**"), ("Week 6, day 6", "Growth"), ("Week 7, day 4", "Growth (spoiled supplies)"),
    ("Week 8, day 2", "**Attack**"), ("Week 8, day 7", "Growth"), ("Week 9, day 5", "Growth"),
    ("Week 10, day 3", "**Attack** (infected horde)"), ("Week 11, day 1", "Growth (spoiled supplies)"),
    ("Week 11, day 6", "**Attack**"), ("Week 12, day 4", "**Attack**"),
]

_MISSIONS = [
    ("Down Enemies", "3 / 6 / 9"), ("Executions", "2 / 4 / 7"), ("Revives", "2 / 4 / 6"), ("Headshots", "2 / 4 / 6"),
    ("Mark Enemies", "7 / 14 / 21"), ("Heal Teammates", "5 / 10 / 15"), ("Special Executions", "2 / 4 / 6"),
    ("Down with Molotovs", "2 / 4 / 6"), ("Down with Nail Bombs", "2 / 4 / 6"), ("Give Crafting Items", "2 / 4 / 6"),
    ("Down with Melee", "3 / 6 / 9"), ("Shiv Executions", "1 / 2 / 3"), ("Downs from 30 m+", "2 / 4 / 6"),
    ("Downs with one gun {small: (9mm, Revolver, Shorty, Hunting Rifle, Semi-Auto, Burst Rifle, Bow)}", "3 / 6 / 9"),
]

MISSIONS = {
    "slug": "missions-and-events",
    "title": "Missions, events and boosters",
    "category": "Progression",
    "preset": "progression",
    "lead": (
        "Every five days your clan faces an event. Pick a mission, and how far you get in the next three matches "
        "decides how many survivors join, or how many die."
    ),
    "infobox": {
        "title": "Clan events",
        "gold": False,
        "image": "assets/wiki/scenes/island-fire.jpg",
        "caption": "They came at the barricade in force.",
        "bands": [{"name": "", "rows": [
            {"k": "Every", "v": "5 days"},
            {"k": "Lasts", "v": "3 matches"},
            {"k": "Tiers", "v": "0 to 3"},
            {"k": "Boosters", "v": "5 kinds"},
            {"k": "Perks", "v": "5, from spare supplies"},
        ]}],
    },
    "sections": [
        {"h": "Events", "text": (
            "| Starts | Event |\n" + "\n".join("| %s | %s |" % e for e in _EVENTS) + "\n\n"
            "### Growth events\n"
            "Friendly survivors, rescued allies, outbreaks and spoiled supplies. A finished mission adds survivors:\n\n"
            "| Tier | 0 | 1 | 2 | 3 |\n"
            "| New survivors | none | +5 % | +7 % | +10 % |\n\n"
            "### Attacks\n"
            "| Days | Tier 0 | Tier 1 | Tier 2 | Tier 3 |\n"
            "| Weeks 3 and 5 | -60 % | -40 % | -20 % | -10 % |\n"
            "| Week 6 onward | **whole clan** | -60 % | -40 % | -20 % |\n\n"
            "An attack strikes after that day's supplies; the sick die first. From week 6 on, an attack with no tier "
            "kills the whole clan. During the three matches of an attack every award pays 10 % more."
        )},
        {"h": "Missions", "text": (
            "Choose a mission on the clan page. Inside an event it runs for the event's matches; outside an event it "
            "is practice and pays nothing. Missions 1 to 6 are always offered, plus a few random ones. If you never "
            "pick, the server gives you **Down Enemies** so a closed menu cannot wipe your clan.\n\n"
            "| Mission | Tier 1 / 2 / 3, first time |\n" + "\n".join("| %s | %s |" % m for m in _MISSIONS) + "\n\n"
            "Goals rise each time you finish the same mission (up to eight steps), and a mission finished five times "
            "is greyed out. Goals do not grow with your clan. There are also execution missions for one gun."
        )},
        {"h": "Boosters", "text": (
            "One-use boosters are picked before a match and used up when it starts. You get them from mission tiers "
            "(1 for tier 1 or 2, 2 for tier 3 on a first run, more later) and each time your clan first reaches a new "
            "multiple of 5 survivors (10, 15, 20, ...). The menu shows +n NEXT ONE-USE BOOSTER.\n\n"
            "| Booster | Effect for the match |\n"
            "| Starting Ammo Multiplier | spawn with 25 % more ammo |\n"
            "| Cheaper Ammo | ammo 25 % off |\n"
            "| Cheaper Armor | armor 25 % off |\n"
            "| Cheaper Purchased Weapons | purchasables 25 % off |\n"
            "| Increased Part Earnings | +10 % parts on everything except healing and gifts |\n\n"
            "Two firearm upgrade boosters are not available yet. A late join after 70 % of the match keeps its booster."
        )},
        {"h": "Clan perks", "text": (
            "[img: assets/wiki/clan/survivor-perk.png | A survivor helps out. | right]\n"
            "When your camp has **spare** supplies of a kind, your survivors help you in the match. The card names "
            "who: TYLER PROVIDED YOU WITH A MEDKIT.\n\n"
            "| Spare | Perk | Per match |\n"
            "| Medicine | a free health kit | 2 |\n"
            "| Ammo | one more reserve clip | 3 |\n"
            "| Materials | a free rag and alcohol | 2 |\n"
            "| Food | faster sprint recovery | whole match |\n"
            "| Water | bleed out 25 % slower | 2 |\n\n"
            "The item perks arrive when you are struggling: two deaths in a row without a down, your team far behind, "
            "or your clan on a losing streak. At most one every 90 s. A shortage has no penalty: the perk is simply missing."
        )},
    ],
    "cats": ["Progression", "Clans"],
    "hidden": False,
    "home": False,
}

PAGES = [CLANS, MISSIONS]
