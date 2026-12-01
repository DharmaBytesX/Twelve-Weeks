"""BRAWL: the melee system. Facts = live build 203."""

PAGE = {
    "slug": "brawl",
    "title": "BRAWL (melee)",
    "category": "Combat",
    "preset": "article",
    "lead": (
        "**BRAWL** is how Twelve Weeks fights up close. The story game's melee was rebuilt so that it works with "
        "a real person on both ends: swing, dodge, counter, pin and finish, with weapons from bats and pipes to "
        "machetes and hatchets that break as you use them. Both players see the same fight, and the loser can "
        "see why they lost."
    ),
    "infobox": {
        "title": "BRAWL",
        "gold": True,
        "image": "assets/wiki/scenes/stadium-market.jpg",
        "caption": "Close the gap and settle it by hand.",
        "bands": [
            {"name": "Controls (keyboard default)", "rows": [
                {"k": "Melee", "v": "F"},
                {"k": "Dodge", "v": "Alt"},
                {"k": "Execute / shiv / escape", "v": "E {small: (pad: triangle / Y)}"},
            ]},
            {"name": "Timings", "rows": [
                {"k": "Windup", "v": "280 ms {small: press to contact}"},
                {"k": "Dodge reaction", "v": "about 240 ms"},
                {"k": "Dodge safety", "v": "260 ms"},
                {"k": "Dodge charges", "v": "2, refill 1.5 s"},
                {"k": "Counter window", "v": "600 ms, 40 damage"},
                {"k": "Clash", "v": "both swing within 276 ms"},
                {"k": "Parry cooldown", "v": "4 s"},
            ]},
            {"name": "Hits to down", "rows": [
                {"k": "Fists", "v": "6"},
                {"k": "One-hand blunt", "v": "5"},
                {"k": "One-hand blade", "v": "4"},
                {"k": "Two-hand blunt", "v": "4"},
                {"k": "Machete", "v": "3"},
            ]},
        ],
    },
    "sections": [
        {"h": "The idea", "text": (
            "Most multiplayer melee is two players mashing the same button. BRAWL is built the other way round:\n\n"
            "- **Readable from both sides.** Every swing has a wind-up you can see. When you lose a fight you can "
            "tell what beat you: a clean dodge, a clash at the right moment, a parry.\n"
            "- **One outcome on both screens.** A blow that landed for you landed for them too.\n"
            "- **Story-game feel.** The moves, hit reactions, finishers and camera come from the story game's "
            "melee, played as synced pairs between the two players.\n"
            "- **Fluid, not gated.** A press during a swing is kept and fires next; nothing is thrown away to slow "
            "you down. Timing wins fights, not button speed.\n"
            "- **Every hit counts.** Weapons break, health is 100, and a blade down is final."
        )},
        {"h": "Starting a fight", "text": (
            "Swing at a standing enemy inside 2.4 m and roughly in front of you, and both of you lock into a "
            "**duel**: the camera moves in to the story game's melee framing and you square up. A sprinting attack "
            "brakes into the fight; openers can start from 3 to 5 m away.\n\n"
            "- A third player who hits, grabs or shoots either fighter breaks the duel for both.\n"
            "- The duel ends when nobody lands a blow for 2.5 s, or when you are more than 3 m apart."
        )},
        {"h": "Swings and combos", "text": (
            "Every light swing takes **280 ms** from the press to the contact. Landing blows chain: the next press "
            "is taken from 330 ms after a hit lands, and an earlier press waits in a one-slot queue (the latest "
            "press wins).\n\n"
            "- Chains run up to four blows, plus extra strikes as blows five and six.\n"
            "- After the fourth blow there is a one-second gap. One press in its last 270 ms is kept and fires when "
            "the gap ends.\n"
            "- A landed blow staggers the victim: no aiming, shooting, reloading or throwing for about 550 ms "
            "(fists) or 700 ms (weapons), up to 1.4 s in a chain. After that they are safe from a new stagger for "
            "900 ms, so nobody gets stun-locked.\n"
            "- An unarmed fighter who downs an armed one can **disarm** them and take the weapon. The machete "
            "cannot be taken."
        )},
        {"h": "Dodge", "text": (
            "[img: assets/wiki/skills/footwork.png | Boxer's Footwork makes the dodge ready sooner. | right]\n"
            "Press **dodge** while an enemy swing is coming. The direction comes from your movement keys or stick: "
            "left, right, forward, or back (no input = back). The game picks the clear side if a wall is in the way.\n\n"
            "| Rule | Value |\n"
            "| Press at least | 40 ms before the blow shows on your screen |\n"
            "| Time to react | about 240 ms with a light swing |\n"
            "| Untouchable after the press | 260 ms |\n"
            "| Charges | 2 in a row |\n"
            "| Refill | 1.5 s after your last dodge and the last hit you took |\n"
            "| Getting hit | drops you to 1 charge |\n\n"
            "### What a dodge earns\n"
            "The attacker whiffs and cannot swing again for 800 ms. If your dodge really dropped the blow, press "
            "**melee within 600 ms** for the **counter**: the story game's connected counter for your weapon. It "
            "does **40 damage**, always lands, and cannot be escaped. A counter that would kill downs instead.\n\n"
            "### What a bad dodge costs\n"
            "- **Too early** (no swing about to land, enemy in reach): a slow heavy dodge with **no** safety time, "
            "550 ms with no melee or guns, and the full cooldown.\n"
            "- **Mashing**: a press with no swing coming locks the dodge for 350 ms, and every new press renews it. "
            "One early press alone is never punished.\n"
            "- **Too late** (the blow already on its way, window missed): nothing happens, no dodge and no cooldown.\n\n"
            "The dodge moves your character with the clip's own motion, so there is no snap at the end."
        )},
        {"h": "Clash and parry", "text": (
            "### Clash\n"
            "When both fighters swing within **276 ms** of each other, the blows meet. Nobody takes damage and "
            "nobody gets the upper hand. The same pair cannot clash again for 2 s.\n\n"
            "### Parry\n"
            "Press **melee** in the last moments of the attacker's swing (about 133 to 300 ms before contact), in "
            "reach and facing them. The blow is shoved off, you take no damage, and **you** get the initiative: "
            "the attacker's next swing is held back 300 ms longer. Parry works with bare fists. After a parry you "
            "wait 4 s before you can parry again.\n\n"
            "The [[survival-skills|Steady Stance]] skill takes away the attacker's 300 ms penalty."
        )},
        {"h": "Downs, kills and bleeding out", "text": (
            "Everyone has **100 health**. The blow that would kill **downs** the victim instead, unless it is a blade.\n\n"
            "| Weapon | Damage per hit | Hits to down | Durability |\n"
            "| Fists | 17 | 6 | never breaks |\n"
            "| One-hand blunt {small: crowbar, pipe wrench, hammer, club} | 20 | 5 | 10 hits |\n"
            "| One-hand blade {small: hatchet, tomahawk} | 25 | 4 | 4 hits |\n"
            "| Two-hand blunt {small: two-by-four, bat, lead pipe} | 25 | 4 | 5 hits |\n"
            "| [[machete]] | 34 | 3 | never breaks |\n\n"
            "- **Blades kill.** A blade down bleeds out at once: no revive, no execution needed. In Interrogation a "
            "blade down stays revivable.\n"
            "- **Fists and blunt weapons down.** The victim can be revived by a teammate or executed by you.\n"
            "- Bleed-out is 15 s on the first down of a life, shorter on the second and third.\n"
            "- Hitting a downed player does normal damage and costs no durability, but it is not an execution.\n"
            "- A crafted **melee upgrade** takes one hit off its class (never below 2). The machete cannot be upgraded."
        )},
        {"h": "Weapons and durability", "text": (
            "[icons: assets/wiki/ui/fist-hd.png = Fists, assets/wiki/loot/crowbar.png = Crowbar, assets/wiki/loot/hammer.png = Hammer, "
            "assets/wiki/loot/pipe.png = Lead pipe, assets/wiki/loot/hatchet.png = Hatchet, assets/wiki/weapons/machete-hd.png = Machete]\n\n"
            "Melee weapons come from **supply boxes**: crowbars, hatchets, tomahawks, two-by-fours, baseball bats, "
            "lead pipes, pipe wrenches, hammers and clubs. Each connecting blow costs one point, shown as dashes on "
            "the HUD; at zero the weapon breaks and you drop it. Parry, clash and counter blows never wear a weapon.\n\n"
            "- A hatchet or tomahawk lasts **4 hits: one kill's worth**. The killing blow breaks it.\n"
            "- The [[machete]] is the only melee weapon you buy. It never breaks, downs in 3 hits, and comes back on "
            "every respawn once bought.\n"
            "- The fireman's axe is out of the game."
        )},
        {"h": "Pins and wall takedowns", "text": (
            "Hit someone with a wall or low cover behind them and you push them into it: a **pin**. A pin is up to "
            "five blows. Before each blow the victim gets an **ESCAPE** prompt.\n\n"
            "- Press **E** (triangle / Y) when the prompt shows. The window is short (about 290 ms) and a press "
            "before the prompt burns that chance, so do not mash.\n"
            "- An escape throws the attacker off and lands a sure **20 damage** counter. The same attacker cannot pin "
            "you again for 8 s.\n"
            "- A missed prompt is a normal hit. The blow that downs you ends in a wall finisher.\n"
            "- If the attacker's weapon breaks mid-pin, the pin goes on with bare hands.\n\n"
            "### Takedowns\n"
            "The blow that downs a player picks a finisher that fits the place: against a wall, a ledge, low cover, "
            "or open ground.\n\n"
            "### Pull-out\n"
            "A prone player (also one under a vehicle) can be grabbed by the ankles from behind within 2.5 m: press "
            "melee. The victim gets a **400 ms** ESCAPE window to counter; otherwise they are downed."
        )},
        {"h": "Shivs", "text": (
            "[img: assets/wiki/supplies/shiv.png | A crafted shiv. | right]\n"
            "A shiv kills a **standing** enemy outright, no down. You need a crafted shiv in your pack and one of:\n\n"
            "- the enemy is **stunned** (smoke bomb): any side, within 2 m;\n"
            "- you are **behind** them, within 2.5 m.\n\n"
            "Rules:\n"
            "- No shiv on an enemy who hit you in the last 3 s (unless they are stunned).\n"
            "- You need a clear path and line of sight. Not while you are downed, prone or in another move.\n"
            "- The shiv is used up only when the kill completes. A cancelled press costs nothing.\n"
            "- A shiv kill pays 75 parts; [[survival-skills|Executioner]] doubles it. In Interrogation a standing "
            "shiv becomes the shiv interrogation.\n"
            "- A shiv cut short after the first stab (you are downed, hit or stunned) leaves the victim downed."
        )},
        {"h": "Executions", "text": (
            "Walk up to a **downed** enemy and press **E**. The move depends on what you hold: gun, fists, pipe, "
            "machete and more, with several variants each. Executions need no ammo, keep their own cameras from the "
            "2013 game, and pay a **Special Execution** award.\n\n"
            "- [[survival-skills|Lethal Efficiency]] swaps in a fast (I) or fastest (II) neck-snap.\n"
            "- While a standing enemy is in melee reach, E belongs to the fight, not to the execution.\n"
            "- After a finisher you can move again as soon as your arms come back."
        )},
        {"h": "What beats what", "text": (
            "| You do | Against | Result |\n"
            "| Dodge in the window | a swing | they whiff, 800 ms locked; you can counter for 40 |\n"
            "| Swing | a swing within 276 ms | clash, no damage |\n"
            "| Parry | a swing near contact | no damage, you get the initiative |\n"
            "| Dodge too early | nothing coming | slow dodge, no safety, 550 ms locked |\n"
            "| Counter | anything | always lands |\n"
            "| ESCAPE at the prompt | a pin | free, plus a 20 damage counter |\n"
            "| Shoot or hit | someone else's duel | breaks the duel |"
        )},
        {"h": "Melee skills", "text": (
            "| Skill | LP | What it does |\n"
            "| {icon: assets/wiki/skills/brawler.png} Brawler | 2 / 3 | +10 health per melee hit; craft melee upgrades in half the time; II: one more hit |\n"
            "| {icon: assets/wiki/skills/counter.png} Counter Fighter | 2 / 3 | counter window 600 to 850 ms; II: also after a late dodge, counter ready sooner (2.2 to 1.5 s) |\n"
            "| {icon: assets/wiki/skills/footwork.png} Boxer's Footwork | 2 / 4 / 6 | dodge ready 10 / 15 / 20 % sooner |\n"
            "| {icon: assets/wiki/skills/grip.png} Iron Grip | 2 / 3 | 50 % more time to escape pins and pull-outs; II: first one per life escaped for you |\n"
            "| {icon: assets/wiki/skills/steady.png} Steady Stance | 1 / 2 | no penalty when your blow is parried; II: takedowns do not wear your weapon |\n"
            "| {icon: assets/wiki/skills/blade.png} Blade Discipline | 1 / 3 | hatchets and tomahawks last 1 hit longer; II: spawn with a hatchet |\n"
            "| {icon: assets/wiki/skills/heavy.png} Heavy Hands | 2 / 6 | your fist and blunt downs bleed out 30 % faster; II: blunt finishers kill |\n"
            "| {icon: assets/wiki/skills/lethal.png} Lethal Efficiency | 2 / 3 | faster neck-snap execution |\n"
            "| {icon: assets/wiki/skills/executioner.png} Executioner | 1 / 3 / 4 | more parts for shivs and special executions, extra shiv uses |\n\n"
            "Full list: [[survival-skills]]."
        )},
        {"h": "Tips", "text": (
            "- **Do not mash dodge.** One press as the swing winds up. An early press gives a slow dodge with no protection.\n"
            "- **Counter at once.** After a clean dodge you have 600 ms, and the counter cannot be stopped.\n"
            "- **Count your charges.** Two dodges, then a cooldown; a hit takes one away.\n"
            "- **Back to the wall is bad.** Fight in the open, or watch for ESCAPE and press only when it shows.\n"
            "- **Blades end it.** A hatchet down is a kill, but it is gone after one kill's worth of hits.\n"
            "- **Smoke, then shiv.** A stunned enemy can be shivved from the front.\n"
            "- **Do not walk into a 2v1.** Any shot from a third player ends the duel."
        )},
    ],
    "cats": ["Combat", "Melee"],
    "hidden": False,
    "home": False,
}
