"""Chat and voice, rules and reports, install and launcher, known issues. Live build 203."""

CHAT = {
    "slug": "chat-and-voice",
    "title": "Chat and voice",
    "category": "Community",
    "preset": "article",
    "lead": "Text chat works in matches and in the menus, and voice chat in matches and lobbies.",
    "infobox": {
        "title": "Chat",
        "gold": False,
        "image": "assets/wiki/ui/info.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Open / send", "v": "Enter"},
            {"k": "Close", "v": "Esc"},
            {"k": "Switch channel", "v": "Tab"},
            {"k": "Match channels", "v": "MATCH, TEAM, PARTY"},
            {"k": "Menu channels", "v": "PARTY, LOBBY"},
            {"k": "Voice", "v": "Push to talk (V) or open mic, 3D"},
        ]}],
    },
    "sections": [
        {"h": "Text chat in a match", "text": (
            "Press **Enter** to type, **Enter** to send, **Esc** to close, **Tab** to switch channel. Ctrl+V pastes. "
            "While you type, the game gets no keys: your character stands still.\n\n"
            "- **MATCH**: everyone in the match.\n"
            "- **TEAM**: your team only.\n"
            "- **PARTY**: your party, in or out of the match.\n\n"
            "The box shows the picked channel: five lines while typing, the newest three when idle, fading 8 s after "
            "the last line. On a controller you cannot type in a match; the FRIENDS page has quick replies. "
            "**T** is still the mark key."
        )},
        {"h": "Chat in the menus", "text": (
            "The FIND MATCH page has a chat panel with **PARTY** and **LOBBY** tabs. LOBBY reaches everyone you are "
            "searching with. Friends can message each other from the FRIENDS page (P)."
        )},
        {"h": "Turning chat off", "text": "OPTIONS > MULTIPLAYER > DISABLE CHAT."},
        {"h": "Filter and mutes", "text": (
            "- Slurs are replaced with stars in every chat line you see, including look-alike spellings. Normal swearing "
            "is not filtered.\n"
            "- Admins can mute a player for a time or for good. A muted player cannot send party, lobby or friend messages.\n"
            "- Match, team, party and lobby chat is kept for 14 days so admins can check reports. Friend messages are "
            "never stored.\n\n"
            "- A muted player sees YOU ARE MUTED with the time left when they press Enter.\n"
            "- Scroll back with the arrow keys, page keys or the mouse wheel. Lobby chat stays open during the "
            "countdown.\n\n"
            "Rules: [[rules]]."
        )},
        {"h": "Voice chat", "text": (
            "Voice in matches is always played **in 3D** from the speaker's position:\n\n"
            "- Push to talk on **V** by default (rebind in OPTIONS); an open mic mode exists.\n"
            "- Teammates fade with distance. Enemies are heard too when close, up to 60 m.\n"
            "- When a character dies their voice cuts; a downed player can still talk.\n"
            "- Mute single players; volume in OPTIONS > AUDIO.\n"
            "- Mic spam (music, constant noise) gets timed voice bans: 10 minutes, 1 hour, 24 hours.\n"
            "- Lip sync, and voice in the lobby before a match."
        )},
    ],
    "cats": ["Community"],
    "hidden": False,
    "home": False,
}

RULES = {
    "slug": "rules",
    "title": "Rules and reports",
    "category": "Community",
    "preset": "article",
    "lead": "Play fair and treat people decently. Here is what gets you muted or banned, and how to report someone.",
    "infobox": None,
    "sections": [
        {"h": "Not allowed", "text": (
            "- **Cheating**: trainers, memory editors, infinite ammo, god mode, aimbots, wallhacks, speed or teleport hacks.\n"
            "- **Cheat tools** and **ReShade**.\n"
            "- **Ban evasion**: a ban follows you, not your account name. A new account does not clear it.\n"
            "- **Slurs and racism**: strikes lead to longer and longer mutes (24 hours, 7 days, 30 days) and a staff "
            "review of a ban.\n"
            "- **Mic spam** in voice chat: timed voice bans.\n"
            "- **Griefing** your own team."
        )},
        {"h": "Bans", "text": (
            "Bans can be timed (from an hour up to 30 days) or permanent. A banned player sees the reason and when the "
            "ban ends. Nobody is banned automatically from a player report: a person reviews it."
        )},
        {"h": "Modified game files", "text": (
            "An install that differs from the official build is refused at login. Edited game archives or extra mod "
            "files make matchmaking fail. Fix: verify the game files in Steam, remove other mods, then press PLAY in the "
            "launcher. See [[install]]."
        )},
        {"h": "Reporting a player", "text": (
            "**In a match**: open the ESC menu and press the warning icon left of the player's speaker icon "
            "(pad: Y).\n\n"
            "**From the launcher**: open **REPORT A BUG > PLAYER REPORT**:\n\n"
            "1. Pick the player from your last three matches.\n"
            "2. Pick a reason: Aimbot, Wallhack, Speed or teleport hack, Griefing, Something else.\n"
            "3. Add details if you like (up to 500 characters) and send.\n\n"
            "You get a report code (R-xxxx). The server keeps a short recording of that match (positions, shots and hits, "
            "nothing personal) for the reviewer. False reports make your later reports count less."
        )},
        {"h": "Reporting a bug", "text": (
            "**REPORT A BUG > BUG REPORT**: describe what happened and when, add up to 5 screenshots and 2 clips, and "
            "send. The launcher shows every file it will send, and never sends passwords or keys. Quote the report "
            "code on Discord. For hard bugs turn on SETTINGS > GAME > DEBUG MODE, make it happen again, then report."
        )},
    ],
    "cats": ["Community"],
    "hidden": False,
    "home": False,
}

INSTALL = {
    "slug": "install",
    "title": "Install and launcher",
    "category": "Guides",
    "preset": "article",
    "lead": (
        "Twelve Weeks is free. You need your own PC copy of The Last of Us Part II Remastered on Steam and the "
        "Twelve Weeks launcher, which installs and starts everything."
    ),
    "infobox": {
        "title": "Requirements",
        "gold": False,
        "image": "assets/wiki/ui/info.png",
        "caption": "",
        "bands": [{"name": "", "rows": [
            {"k": "Game", "v": "The Last of Us Part II Remastered, Steam"},
            {"k": "Game build", "v": "Current Steam build"},
            {"k": "Systems", "v": "Windows, Linux, Steam Deck"},
            {"k": "Free space", "v": "About 1 GB on the game drive"},
            {"k": "Epic Games", "v": "Not supported"},
            {"k": "CPU without AVX2", "v": "Not supported yet"},
        ]}],
    },
    "sections": [
        {"h": "Install", "text": (
            "1. Download the launcher from the website (Windows exe or Linux AppImage).\n"
            "2. Run it. On first start it installs itself and adds Start menu and desktop shortcuts.\n"
            "3. Start **Steam** and keep it running.\n"
            "4. Press **PLAY**. The launcher finds your game folder, puts the mod files in, checks the server and your "
            "game version, and starts the game into the Twelve Weeks menu.\n\n"
            "When an update is out the button says **UPDATE**. Updates after the first install are a few MB."
        )},
        {"h": "Always start from the launcher", "text": (
            "If you start the game from Steam, the Steam helper is missing: the menu shows SERVER UNAVAILABLE and "
            "FIND MATCH refuses, with a red START FROM THE LAUNCHER line and a notice. Close the game and press "
            "PLAY in the launcher."
        )},
        {"h": "The launcher", "text": (
            "| Tab | What it does |\n"
            "| PLAY | server, Steam and client status, your name, latest news |\n"
            "| CLAN | your clan, survivors, journal |\n"
            "| FRIENDS | friends and messages |\n"
            "| LOADOUT | edit your loadouts |\n"
            "| NEWS | patch notes |\n"
            "| REPORT A BUG | bug and player reports |\n"
            "| SETTINGS | game folder, name, debug mode, language, display, MAPS, files |\n\n"
            "Your player name is taken from the launcher, else the game, else Steam (15 characters). Your unlocks "
            "are kept per Steam account, so a rename keeps them."
        )},
        {"h": "Part I maps", "text": (
            "With your own copy of **The Last of Us Part I** installed, open SETTINGS > MAPS, set where Part I is, and "
            "import. The maps are converted on your PC. If the import says to update the mod first: press PLAY once, "
            "quit the game, then import again. See [[maps]]."
        )},
        {"h": "Linux and Steam Deck", "text": (
            "1. Start The Last of Us Part II once from Steam to its menu, then close it.\n"
            "2. Make the AppImage executable and run it (Steam Deck: desktop mode).\n"
            "3. Press UPDATE, then PLAY.\n\n"
            "No Steam launch option is needed; the launcher sets everything up and starts the game through Steam. "
            "Flatpak Steam works. Linux support is still new: report problems."
        )},
        {"h": "Problems", "text": (
            "| Problem | Fix |\n"
            "| \"build differs\" | Steam > game > Properties > Installed Files > Verify integrity. Do not use a modified exe. |\n"
            "| Antivirus removed files | restore them, add the game folder and the launcher folder to exclusions, press PLAY |\n"
            "| Broken install | SETTINGS > FILES > VERIFY FILES, or REPAIR INSTALL |\n"
            "| Game folder read-only | move it out of Program Files or make it writable |\n"
            "| \"Start Steam first\" | open Steam, then PLAY |\n"
            "| Cannot reach the server | update the launcher; some antivirus and internet providers block our domain. "
            "Turn off the provider's \"safe web\" filter or use another DNS, or ask on Discord |\n"
            "| Crash at launch with \"Failed to Close CommandList\" (AMD) | reset the shader cache in AMD Adrenalin and "
            "install the newest driver |\n"
            "| \"Run as administrator\" ticked on the game | untick it |\n\n"
            "Logs: SETTINGS > FILES > OPEN LOGS. Reporting: [[rules]]."
        )},
        {"h": "Connection", "text": (
            "The launcher and game only connect out; you do not need to open router ports. Matches run on dedicated "
            "servers; when none suits the lobby, a player hosts through Steam, so keep Steam open. Some networks "
            "(for example in Russia) block the connection; a fix is in the works."
        )},
    ],
    "cats": ["Guides"],
    "hidden": False,
    "home": False,
}

KNOWN = {
    "slug": "known-issues",
    "title": "Known issues",
    "category": "Guides",
    "preset": "article",
    "lead": "Problems we know about, and what to do meanwhile.",
    "infobox": None,
    "sections": [
        {"h": "Matches and servers", "text": (
            "| Issue | Meanwhile | Fix |\n"
            "| A server restart ends running matches | requeue | server fix in the works |\n"
            "| Host drops or lag in a player-hosted match | requeue | more dedicated servers |\n"
            "| Long searches far from other players | wait, or play at busy hours | open |"
        )},
        {"h": "Gameplay", "text": (
            "| Issue | Fix |\n"
            "| Helmet visor option hidden (it crashed) | later |"
        )},
        {"h": "Menus and controls", "text": (
            "| Issue | Meanwhile | Fix |\n"
            "| A pad press kicks you out of the controller bind screen | bind with the keyboard | open |"
        )},
        {"h": "Chat", "text": (
            "| Issue | Fix |\n"
            "| A muted player's match chat can still reach others | in the works |\n"
            "| Match chat with slurs is shown as stars, but still sent | in the works |"
        )},
        {"h": "Crashes", "text": (
            "A few rare crashes are still open (after respawning, after looting a supply box). If you crash, send a bug "
            "report from the launcher with the crash dump box ticked: every report helps. AMD launch crash: see "
            "[[install]]."
        )},
    ],
    "cats": ["Guides"],
    "hidden": False,
    "home": False,
}

PAGES = [CHAT, RULES, INSTALL, KNOWN]
