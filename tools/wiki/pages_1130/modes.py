"""Game modes, downs and revives, maps, finding a match. Live build 203 + live server."""

SUPPLY_RAID = {
    "slug": "supply-raid",
    "title": "Supply Raid",
    "category": "Game modes",
    "preset": "mode",
    "lead": (
        "Supply Raid is the long-form team mode. Each side shares one pool of lives, so every death costs the "
        "whole team, and a careful squad can outlast a faster one."
    ),
    "infobox": {
        "title": "Supply Raid",
        "gold": False,
        "image": "assets/wiki/maps/houses.jpg",
        "caption": "Team deathmatch with a shared pool of lives",
        "bands": [{"name": "", "rows": [
            {"k": "Type", "v": "Team"},
            {"k": "Teams", "v": "4 v 4 {small: (starts with 4 players)}"},
            {"k": "Lives", "v": "20 per team"},
            {"k": "Respawn", "v": "5 to 15 s, in waves"},
            {"k": "Time limit", "v": "{TODO}"},
            {"k": "Win", "v": "Enemy pool empty and no enemy standing, or more lives left at time end"},
            {"k": "Clan days", "v": "Counts"},
        ]}],
    },
    "sections": [
        {"h": "How a match plays", "text": (
            "Two teams of up to four start on opposite sides of the map. Every death takes one life from your "
            "team's pool of **20**. While lives remain, a dead player comes back in the next respawn wave.\n\n"
            "| Value | Twelve Weeks |\n"
            "| Team lives | 20 |\n"
            "| Respawn wait | 5 to 15 s {small: (waves every 10 s of match clock, at least 5 s)} |\n"
            "| Bleed-out when downed | 15 s |\n"
            "| Revive | hold E for 5 s, back with 40 health |\n\n"
            "Supply boxes around the map hold ammo, crafting items, health and melee weapons. They show on the radar "
            "as a chest; boxes on another floor are greyed with an arrow. See [[downs-and-revives]] and [[crafting]]."
        )},
        {"h": "Overtime", "text": (
            "If the clock runs out while a team has **0 lives** left, the round does not end: it goes into "
            "**OVERTIME** with no time cap until one team is wiped out. The HUD shows OVERTIME in place of the clock. "
            "With lives left on both sides, the clock ends the match."
        )},
        {"h": "Winning and losing", "text": (
            "Empty the enemy pool and put down every enemy still standing to win. A downed player still counts as "
            "alive, so one revive can keep a team in the match. If the clock runs out with lives on both sides, the "
            "team with more lives left wins; equal lives is a draw.\n\n"
            "| Match end | Parts |\n"
            "| Win | 1250 |\n"
            "| Loss | 750 |\n"
            "| Last One Standing {small: (last player alive on the team)} | 500 |\n\n"
            "Every finished match is a day for your [[clans-and-supplies|clan]]."
        )},
        {"h": "Tips", "text": (
            "- **Revive first.** A revive saves a life from the pool; a bleed-out spends one.\n"
            "- **Stay together.** Lone players feed the enemy pool lead.\n"
            "- **Watch the counter.** A team at 0 lives cannot respawn: finish them before they find a revive.\n"
            "- **Comeback Bonus.** While your team is 3 or more lives behind, every award pays 25 % more (50 % at 6 behind)."
        )},
        {"h": "Changes from 2013", "text": (
            "- Overtime when the clock ends on a team with no lives.\n"
            "- Wave respawns on a shared clock.\n"
            "- Comeback Bonus for the trailing team.\n"
            "- [[brawl|BRAWL]] melee and the story game's movement."
        )},
    ],
    "cats": ["Game modes", "Team modes"],
    "hidden": False,
    "home": False,
}

INTERROGATION = {
    "slug": "interrogation",
    "title": "Interrogation",
    "category": "Game modes",
    "preset": "mode",
    "lead": (
        "Interrogation is the objective mode. Down enemies and interrogate them to learn where their lockbox is "
        "hidden, then break it open before they open yours."
    ),
    "infobox": {
        "title": "Interrogation",
        "gold": False,
        "image": "assets/wiki/maps/seraphite-camp.jpg",
        "caption": "Find their lockbox, defend your own",
        "bands": [{"name": "", "rows": [
            {"k": "Type", "v": "Team objective"},
            {"k": "Teams", "v": "4 v 4"},
            {"k": "Intel needed", "v": "5 interrogations"},
            {"k": "Lockbox", "v": "3 stages, 18 s each"},
            {"k": "Respawns", "v": "Always on"},
            {"k": "Win", "v": "Open the enemy lockbox"},
            {"k": "Clan days", "v": "Counts"},
        ]}],
    },
    "sections": [
        {"h": "How a match plays", "text": (
            "### 1. Interrogate\n"
            "Down an enemy, walk up and press **E**. In this mode the execution on a downed enemy **is** the "
            "interrogation: your character shakes the victim for about 4.6 s, then the victim dies. Each one is "
            "**1 intel** for your team. Downing or killing the interrogator mid-hold cancels it. A shiv on a standing "
            "enemy plays a quick shiv interrogation (about 2.5 s).\n\n"
            "### 2. Find the lockbox\n"
            "With **5 intel** your team learns where the enemy lockbox is, about 20 s later. Your own lockbox is "
            "always marked YOUR LOCKBOX; theirs shows as ENEMY LOCKBOX once found. Each map has a few spots per team "
            "and the server picks one.\n\n"
            "### 3. Break it open\n"
            "Hold **E** at the enemy lockbox through **three stages**. The team that finishes stage three wins at once.\n\n"
            "- One stage takes 18 s. After 12 minutes of match time the unlock speeds up by 12 % every 90 s, up to four times.\n"
            "- More players on the box do not speed it up.\n"
            "- Let go of E and the stage drains back, but never below the start of that stage. Finished stages stay "
            "with your team."
        )},
        {"h": "Respawns and downs", "text": (
            "Respawns never run out: when a team falls below 5 lives, both teams get 10 more. Bleed-out is 15 s, like "
            "Supply Raid (2013 had 7 s). A blade down in this mode stays revivable, so it can still be interrogated. "
            "See [[downs-and-revives]]."
        )},
        {"h": "When the clock runs out", "text": (
            "Progress decides, not kills: the team with more lockbox stages wins; then more interrogations (counted up "
            "to 5); equal is a draw."
        )},
        {"h": "Parts", "text": (
            "| Action | Parts |\n"
            "| Downed Enemy | 50 |\n"
            "| Execution / Assist | 30 |\n"
            "| Interrogation | 75 |\n"
            "| Opening a lockbox stage | 250 |\n"
            "| Denying an interrogation | 50 |\n"
            "| Stopping an unlocker | 30 |\n"
            "| Lockbox Defense {small: (near your own box)} | 100 |\n"
            "| Revive | 100 |\n\n"
            "### Match end\n"
            "| Result | Parts |\n"
            "| Win | 1000 |\n"
            "| Loss | 650 |\n"
            "| Last One Standing | 200 |\n"
            "| Winning team bonus | 1000 when the box is opened; 600 or 300 for a lead of 3 or 2 {TODO: lead in what} |\n\n"

            "During the lockbox phase a killed player drops a bag worth 2 supplies that anyone can take."
        )},
        {"h": "Tips", "text": (
            "- **Deny.** Down the interrogator and the intel is lost.\n"
            "- **Guard your box.** Fighting near your own lockbox pays Lockbox Defense.\n"
            "- **Do not stack the box.** One unlocker is as fast as four; the rest should cover."
        )},
    ],
    "cats": ["Game modes", "Team modes"],
    "hidden": False,
    "home": False,
}

DOWNS = {
    "slug": "downs-and-revives",
    "title": "Downs and revives",
    "category": "Combat",
    "preset": "article",
    "lead": "Nobody dies from the first lethal hit. You go down, and the fight over your body decides the rest.",
    "infobox": {
        "title": "Downed",
        "gold": False,
        "image": "assets/wiki/skills/reviver.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Health", "v": "100"},
            {"k": "Bleed-out", "v": "15 s"},
            {"k": "Revive", "v": "Hold E 5 s within about 2 m"},
            {"k": "Revived with", "v": "40 health"},
            {"k": "Reviver gets", "v": "100 parts"},
        ]}],
    },
    "sections": [
        {"h": "Going down", "text": (
            "A hit that would kill you **downs** you instead. Downed, you crawl slowly and cannot aim, fire, fight or "
            "use items. You bleed out after **15 s**. Each revive in the same life cuts that by a quarter of the base, "
            "to at most half: 15, then 11.25, then 7.5 s.\n\n"
            "Exceptions: a blade melee down, a molotov, or a shiv kills outright. See [[brawl]]."
        )},
        {"h": "Executions", "text": (
            "An enemy can finish you with a strong hit or by pressing **E** next to you for an execution. In "
            "[[interrogation]] that execution is the interrogation."
        )},
        {"h": "Reviving", "text": (
            "Stand within about 2 m of a downed teammate and hold **E** for **5 s**. Several revivers add up; letting "
            "go loses the progress. The revived player stands up with **40 health** and you earn **100 parts**.\n\n"
            "| Skill | Effect |\n"
            "| Reviver | revive 30 / 45 / 55 % faster, more health; II and III pay more parts |\n"
            "| Fortitude | bleed out 25 / 50 % slower, crawl faster |\n"
            "| Heavy Hands | enemies you down with fists or blunt weapons bleed out 30 % faster |\n\n"
            "A crouched or prone reviver leaves the revived player crouched."
        )},
    ],
    "cats": ["Combat"],
    "hidden": False,
    "home": False,
}

_MAPS = [
    ("Forest", "Seattle", "forest", "Twelve Weeks original"),
    ("Shipyard", "Seattle", "shipyard", "Twelve Weeks original"),
    ("Resort", "Santa Barbara", "resort", "Twelve Weeks original"),
    ("Seraphite Camp", "Seattle", "seraphite-camp", "Twelve Weeks original"),
    ("Houses", "Seattle", "houses", "Twelve Weeks original"),
    ("Hospital", "Seattle", "hospital", "hospital street, Seattle day 3"),
    ("Train Station", "Santa Barbara", "train-station", "the streets before the resort"),
    ("Hillside", "Santa Barbara", "wilds-houses", "hillside houses in the wilds"),
    ("Capitol Hill Shops", "Seattle", "capitol-shops", "the plaza on Seattle day 1"),
    ("Convention Center", "Seattle", "into-the-city", "the convention center's east wall"),
    ("Overpass", "Seattle", "overpass", "the highway overpass on Seattle day 3"),
    ("Supermarket", "Jackson", "jackson-market", "the snowy supermarket on patrol"),
    ("Bookstore", "Pittsburgh", "p1-bookstore-shot", "Part I: the checkpoint bookstore (needs Part I)"),
]

MAPS = {
    "slug": "maps",
    "title": "Maps",
    "category": "Maps",
    "preset": "article",
    "lead": (
        "Twelve Weeks plays on streets, camps and buildings cut from the story game, plus maps of our own. Before "
        "each match the lobby votes on three maps from the pool."
    ),
    "infobox": None,
    "sections": [
        {"h": "Map pool", "text": (
            "[icons: " + ", ".join("assets/wiki/maps/%s.jpg = %s" % (p, n) for n, _, p, _ in _MAPS) + "]\n\n"
            "| Map | Place | From |\n"
            + "\n".join("| %s | %s | %s |" % (n, pl, src) for n, pl, _, src in _MAPS)
            + "\n\n{small: The pool as of late November. Maps can be added or taken out between matches.}"
        )},
        {"h": "Map vote", "text": (
            "When a lobby forms, everyone gets **three maps** to vote on for **15 s**. Some maps count twice in the "
            "draw (Train Station, Hillside, Capitol Hill Shops, Convention Center, Overpass, Supermarket), and the "
            "last maps played are kept out of the next vote."
        )},
        {"h": "Part I maps", "text": (
            "Part I maps come from **your own copy of The Last of Us Part I**: the launcher converts them on your PC "
            "(SETTINGS > MAPS, set where Part I is installed, then import). A Part I map shows up in a vote only when "
            "everyone in the lobby has it. With MAPS set to ALWAYS you are matched with other Part I owners first, "
            "and with everybody after 120 s alone. See [[install]].\n\n"
            "[icons: assets/wiki/maps/p1-bookstore-shot.jpg = [[bookstore|Bookstore]], assets/wiki/maps/p1-plaza.jpg = [[plaza|Plaza]]]\n\n"
            "The [[plaza|Plaza]] (the Financial Plaza from Part I) came with build 186 but is not in the live map pool right now."
        )},
    ],
    "cats": ["Maps"],
    "hidden": False,
    "home": False,
}

MATCHMAKING = {
    "slug": "finding-a-match",
    "title": "Finding a match",
    "category": "Game modes",
    "preset": "article",
    "lead": "How FIND MATCH puts players together: modes, lobbies, parties, regions, ping and joining a match in progress.",
    "infobox": {
        "title": "Matchmaking",
        "gold": False,
        "image": "assets/wiki/ui/person-hd.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Match size", "v": "Up to 8 (4 v 4)"},
            {"k": "Fewest to start", "v": "4"},
            {"k": "Join in progress", "v": "Under 60 % done"},
            {"k": "Ping to join", "v": "175 ms or less"},
            {"k": "Ping removal", "v": "Over 190 ms for 60 s"},
            {"k": "Idle", "v": "Warning at 60 s, out at 90 s"},
            {"k": "Regions", "v": "EU, NA, APAC, SA, ME-AF"},
        ]}],
    },
    "sections": [
        {"h": "Modes in FIND MATCH", "text": (
            "- **[[supply-raid|SUPPLY RAID]]** and **[[interrogation|INTERROGATION]]**: each row shows how many are "
            "searching.\n"
            "- **QUICK MATCH**: any mode, the first match that fits.\n"
            "- PRIVATE MATCH is locked for now.\n\n"
            "In a party the leader picks the mode and the others mark ready."
        )},
        {"h": "From search to match", "text": (
            "1. Search. The page counts players found and time waited.\n"
            "2. A lobby forms. The game aims for a full 4 v 4; after quiet time it starts with fewer, down to **4 players**.\n"
            "3. Map vote, three maps for 15 s ([[maps]]).\n"
            "4. Loadout and booster pick, then loading.\n"
            "5. After the match: scoreboard, then your clan day pages.\n\n"
            "The lobby stays together after a match. It searches again when everyone is back, 30 s after the first "
            "player searched, or 90 s after the end. A rematch with the same players goes first."
        )},
        {"h": "Teams and parties", "text": (
            "Teams are balanced by skill. Party members always play on the same side. A party searches together: "
            "every member must be searching, and the lobby does not start while a searching party member is missing "
            "from it. A party of four is one full team."
        )},
        {"h": "Joining a match in progress", "text": (
            "A searching player can be put into a running match of the same mode when it is **less than 60 % done** "
            "(clock, lives used, or the Interrogation lead) and has at least 90 s left. The short-handed team gets "
            "players first. Going back into your own match is always allowed.\n\n"
            "Joining late is fair on your clan: a late join after the match is half done, or into a team with half "
            "the enemy's lives or fewer, cannot cost your clan anything. A join past 70 % keeps your booster."
        )},
        {"h": "Regions and ping", "text": (
            "Players are grouped by region: **EU**, **NA**, **APAC**, **SA** and **ME-AF**. This is a priority, not "
            "a wall: when many search, the biggest region goes first, and anyone who has waited 90 s keeps their place.\n\n"
            "- Matches are formed so that everyone's ping to the host stays within the limit; joining needs **175 ms** or less.\n"
            "- A player above **190 ms** for a full minute in a match goes back to the menu, without a penalty.\n"
            "- Players far from everyone else (for example southern Africa) can wait a long time with no message.\n\n"
            "OPTIONS > MULTIPLAYER > **REGION PREFERENCE** picks the dedicated server region you prefer."
        )},
        {"h": "Idle players", "text": (
            "After **60 s** with no input while alive you get a warning (YOU ARE INACTIVE), and at **90 s** you are "
            "sent to the menu. That counts as leaving early."
        )},
        {"h": "Hosting", "text": (
            "Matches run on **dedicated servers** in Europe, North America (New York, San Francisco) and "
            "Asia-Pacific (Singapore). When no server suits the lobby, one player hosts as before: the server picks "
            "the host with the best ping for everyone, can move the host during the match when another player would "
            "be clearly better, and hands the match over when the host leaves."
        )},
    ],
    "cats": ["Game modes", "Guides"],
    "hidden": False,
    "home": False,
}

PAGES = [SUPPLY_RAID, INTERROGATION, DOWNS, MAPS, MATCHMAKING]
