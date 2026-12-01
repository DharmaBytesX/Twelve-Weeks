"""Front page with every group linked."""

HOME = {
    "slug": "home",
    "title": "Twelve Weeks Wiki",
    "category": "Start",
    "preset": "article",
    "lead": (
        "The player guide to **Twelve Weeks**, the Factions-style multiplayer for The Last of Us Part II: game modes, "
        "BRAWL melee, weapons, survival skills, clans and ranks. Every number on these pages comes from the game "
        "itself. Values nobody has checked yet carry a {TODO} tag."
    ),
    "infobox": None,
    "sections": [
        {"h": "Start here", "text": (
            "- [[install]]: what you need and how to start\n"
            "- [[finding-a-match]]: lobbies, parties, regions, ping\n"
            "- [[clans-and-supplies]]: how your clan lives through twelve weeks\n"
            "- [[brawl|BRAWL]]: how melee works\n"
            "- [[known-issues]]: what is still broken and what to do"
        )},
        {"h": "Game modes", "text": (
            "[icons: assets/wiki/maps/houses.jpg = Supply Raid, assets/wiki/maps/seraphite-camp.jpg = Interrogation]\n\n"
            "- [[supply-raid]]: shared pool of 20 lives per team\n"
            "- [[interrogation]]: interrogate, find their lockbox, break it open\n"
            "- [[downs-and-revives]]\n"
            "- [[maps]]: the map pool and the vote, with a page per map\n"
            "- [[supply-box|Supply boxes]]"
        )},
        {"h": "Combat", "text": (
            "[icons: assets/wiki/ui/fist-hd.png = BRAWL, assets/wiki/weapons/frontier-hd.png = Weapons, "
            "assets/wiki/supplies/molotov.png = Crafting, assets/wiki/skills/jack.png = Skills]\n\n"
            "- [[brawl|BRAWL (melee)]]: swings, dodges, counters, pins, shivs, executions\n"
            "- [[weapons]]: every gun, its LP, damage and ammo\n"
            "- [[store-and-armor]]: spending parts in a match, armor, earning parts\n"
            "- [[crafting]]: recipes and throwables\n"
            "- [[survival-skills]] (a page per skill) and [[loadouts]]\n"
            "- [[marking-and-radar]], [[movement-and-health]], [[armor]]"
        )},
        {"h": "Clans and progression", "text": (
            "[icons: assets/wiki/factions/fac-wlf.png = [[wlf|WLF]], assets/wiki/factions/fac-sera.png = [[seraphites|Seraphites]]]\n\n"
            "- [[clans-and-supplies]]: your side is the [[wlf]] or the [[seraphites]]\n"
            "- [[parts]] and [[supplies]]\n"
            "- [[missions-and-events]]: events, missions, boosters, clan perks\n"
            "- [[ranks]]: your badge and the leaderboard\n"
            "- [[achievements]]\n"
            "- [[customization]]: every outfit and how to unlock it"
        )},
        {"h": "Community", "text": (
            "- [[chat-and-voice]]\n"
            "- [[rules]]: what is not allowed, how to report\n"
            "- [[known-issues]]"
        )},
    ],
    "cats": [],
    "hidden": False,
    "home": True,
}

PAGES = [HOME]
