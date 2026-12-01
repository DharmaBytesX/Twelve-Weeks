"""Round 2 (11-30, user: "fill up the site, base it off of factions fandom wiki"): one page per weapon, skill, map,
item, faction and mechanic, like the 2013 Factions wiki's layout, with our own words and live build 203 numbers."""
from data_1130 import SKILLS

W = "assets/wiki/weapons/"

# ---------------------------------------------------------------- weapons (loadout guns: drafts exist, purchasables new)
# slug: dict(body, head, down (body hits), up=(I, II) parts, mag, slot, lp, desc, tips, bts, falloff)
GUNS = {
    "variable-rifle": dict(slot="Large", lp=2, body=32, head=64, down=4, up=(300, 700),
                           desc="A semi-automatic rifle with a variable scope: press jump while aiming to change the zoom. "
                                "Four body shots or two headshots down a full-health enemy.",
                           tips=["Use the second zoom level for long lanes; drop back to the first up close."],
                           bts=["Shares rifle ammo with the Semi-Auto Rifle and the Burst Rifle."]),
    "hunting-rifle": dict(slot="Large", lp=2, body=64, head=110, down=2, up=(300, 600),
                          desc="A scoped bolt-action rifle. Two body shots down, a headshot kills outright.",
                          tips=["Upgrades speed up the reload, not the bolt: plan your second shot.",
                                "Sharpshooter steadies the scope."],
                          bts=["Shares heavy rifle ammo with the Frontier Rifle, Vintage Rifle and Military Sniper."]),
    "full-auto-rifle": dict(slot="Large", lp=2, body=20, head=52, down=5, up=(300, 600),
                            desc="The all-round automatic rifle: five body shots or two headshots to down.",
                            tips=["Burst at range, hold the trigger up close.",
                                  "The suppressed version (+2 LP) keeps you off the enemy radar when you fire."],
                            bts=["Shares ammo with no other gun."]),
    "semi-auto-rifle": dict(slot="Large", lp=2, body=34, head=68, down=3, up=(400, 600),
                            desc="An accurate semi-automatic rifle: three body shots to down.",
                            tips=["Pace your shots: accuracy is its strength."],
                            bts=["Its first upgrade costs 400 parts, more than most guns.",
                                 "Shares rifle ammo with the Variable Rifle and the Burst Rifle."]),
    "tactical-shotgun": dict(slot="Large", lp=3, body=None, head=None, down=2, up=(400, 800),
                             desc="A pump shotgun for the large slot. Two shots down up close. Only one player per team "
                                  "can carry it.",
                             tips=["Stay close: pellets lose their bite with range."],
                             bts=["Limited to one per team by the server: if two players pick it at once, one is moved to another class before the first spawn."]),
    "frontier-rifle": dict(slot="Large", lp=2, body=66, head=92, down=2, up=(300, 600),
                           desc="A lever-action rifle: slow cycling, very accurate, full damage at any range. Two body shots to down.",
                           tips=["Make the first shot count: the lever is slow."],
                           bts=["Shares ammo with the Hunting Rifle."]),
    "burst-rifle": dict(slot="Large", lp=2, body=20, head=60, down=5, up=(300, 600),
                        desc="Fires three-round bursts. One burst with a headshot in it can down.",
                        tips=["Aim for the head: two headshots down."],
                        bts=["Shares rifle ammo with the Variable Rifle and the Semi-Auto Rifle."]),
    "vintage-rifle": dict(slot="Large", lp=2, body=66, head=92, down=2, up=(300, 600),
                          desc="An old bolt-action rifle: two body shots down, but damage falls off past 15 m.",
                          tips=["Keep it inside 15 m for full damage."],
                          bts=["Shares ammo with the Hunting Rifle."]),
    "bow": dict(slot="Large", lp=3, body=55, head=110, down=2, up=(300, 600), desc="", tips=[], bts=[]),
    "9mm-pistol": dict(slot="Small", lp=0, body=20, head=60, down=5, up=(250, 500),
                       desc="The free sidearm: fast draw, five body shots or two headshots to down.",
                       tips=["Free at 0 LP, so the rest of your points go to skills.",
                             "Gunslinger adds 50 % starting ammo (I) or doubles it (II)."],
                       bts=["The cheapest upgrades of any gun: 250 and 500 parts."]),
    "revolver": dict(slot="Small", lp=0, body=34, head=68, down=3, up=(300, 500),
                     desc="A free six-shooter that hits hard: three body shots to down.",
                     tips=["Three hits down: finish wounded enemies with it."],
                     bts=["Shares revolver ammo with the Snubby."]),
    "snubby": dict(slot="Small", lp=0, body=25, head=34, down=4, up=(300, 500),
                   desc="A short revolver, quicker than the Revolver but weak past 8 m. Four body shots or three "
                        "headshots inside 8 m.",
                   tips=["Close range only: damage falls off past 8 m."],
                   bts=["Shares revolver ammo with the Revolver."]),
    "burst-pistol": dict(slot="Small", lp=1, body=22, head=44, down=5, up=(300, 500),
                         desc="A pistol that fires bursts.",
                         tips=["Fire bursts at the head."], bts=[]),
    "enforcer": dict(slot="Small", lp=1, body=25, head=50, down=4, up=(300, 500),
                     desc="An accurate semi-automatic pistol: four body shots to down.",
                     tips=["Can be silenced for +1 LP."], bts=[]),
    "shorty": dict(slot="Small", lp=1, body=None, head=None, down=2, up=(300, 500),
                   desc="A sawn-off shotgun for the small slot. Downs in two shots up close.",
                   tips=["Two shells, then reload: pick your moment."],
                   bts=["Shares short shells with the Double Barrel and Dragon's Buckshot."]),
    "military-sniper": dict(slot="Purchasable", lp=3, body=55, head=110, down=2, up=None,
                            desc="A bought bolt-action sniper. Two body shots down; a headshot downs **and** executes.",
                            tips=["Buy it when you have 440 parts and a long sight line."],
                            bts=["Comes loaded with 4 rounds and no reserve; more cost 320 parts for 4."]),
    "pump-shotgun": dict(slot="Purchasable", lp=4, body=None, head=None, down=None, up=None,
                         desc="The bought pump shotgun, the most expensive purchasable at 4 LP and 400 parts.",
                         tips=["Damage falls off with range."], bts=[]),
}

PURCH = [  # slug, title, pic, lp, price, start, pack, mag, body, head, bars(rof,rel,dmg,acc), lead, sections
    ("specter", "Specter", "specter.png", 3, 350, "15", "14 for 420", "20", 17, 52, (10, 6, 2, 4),
     "The Specter is a bought, silenced full-auto rifle with the fastest fire rate in the game.",
     [("Overview", "A silenced automatic that fires every 0.10 s. Each hit is light (17 body, 52 head), so it "
                   "wins by volume, not by single shots. Being silenced, it does not light you up on the enemy radar."),
      ("Tips", "- Buy it early and keep it: it comes back on every respawn.\n- Ammo goes fast. Each ammo buy costs 40 parts more than the last.")]),
    ("crossbow", "Crossbow", "crossbow.png", 3, 350, "4 bolts", "4 for 380", "1", 55, 110, (2, 3, 8, 7),
     "The Crossbow is a bought, silent weapon whose bolts stick in the target and keep it bleeding.",
     [("Overview", "Each hit lodges a bolt that bleeds the target 1 health every 0.58 s. A bolt never knocks a player "
                   "down by itself; the bleeding and your next shot do. Bolts that hit the scenery can be picked up again."),
      ("Tips", "- Hit, then hunt: a bleeding enemy has to heal or go down.\n- Pick up your missed bolts.")]),
    ("el-diablo", "El Diablo", "el-diablo-hd.png", 3, 270, "3", "3 for 450", "6", 65, 110, (2, 4, 9, 9),
     "El Diablo is a bought, scoped revolver: two body shots or one headshot to down.",
     [("Overview", "A heavy revolver with a scope and its own ammo. One shot a second. Cheap to buy at 270 parts, "
                   "but ammo costs 450 for 3."),
      ("Behind the scenes", "- The ammo price was raised from the 2013 value of 315 to 450.")]),
    ("double-barrel", "Double Barrel", "double-barrel-hd.png", 1, 240, "4", "4 for 280", "2", None, None, (2, 3, 10, 2),
     "The Double Barrel is the cheapest purchasable: 1 LP and 240 parts for two shells that down up close.",
     [("Overview", "Two shells, two shots to down at close range, 0.9 s between shots."),
      ("Tips", "- Costs only 1 LP: a good fit for skill-heavy loadouts.")]),
    ("assault-rifle", "Assault Rifle", "assault-rifle.png", 3, 350, "10", "10 for 420", "20", 20, 60, (9, 6, 3, 5),
     "The Assault Rifle is a bought automatic rifle: five body shots to down, a shot every 0.125 s.",
     [("Overview", "Spawns with 10 rounds in a 20-round magazine and no reserve. Supply boxes give it no ammo, so buy "
                   "ammo in the store."),
      ("Behind the scenes", "- It has its own ammo, shared with no other gun.")]),
    ("flamethrower", "Flamethrower", "flamethrower.png", 2, 240, "30", "30 for 360", "100 tank", None, None, (10, 4, 10, 1),
     "The Flamethrower is a bought short-range weapon. Its stream reaches about 6 m and kills outright instead of downing.",
     [("Overview", "Fuel comes in a tank of up to 100. The flame never downs: a player caught in it dies."),
      ("Tips", "- Corners and doorways. Out in the open you are an easy target past 6 m.")]),
    ("dragons-buckshot", "Dragon's Buckshot", "dragon-buckshot-hd.png", 2, 300, "4", "4 for 340", "2", None, None, (2, 3, 10, 2),
     "Dragon's Buckshot is a bought double barrel with fire shells: every hit sets the target alight.",
     [("Overview", "Works like the Double Barrel, but each hit burns. A Twelve Weeks weapon with no 2013 original.")]),
    ("combat-rifle", "Combat Rifle", "", 3, 450, "{TODO}", "6 for 300", "13", 34, 68, (6, 5, 5, 7),
     "The Combat Rifle is a bought semi-automatic rifle: three body shots or two headshots to down.",
     [("Overview", "A semi-automatic rifle, one shot every 0.33 s, with a 13-round magazine. Supply boxes give it no "
                   "ammo, so buy ammo in the store. A Twelve Weeks weapon with no 2013 original.")]),
]

# ---------------------------------------------------------------- skills
SKILL_SLUG = {s["name"]: s["name"].lower().replace("'", "").replace(" ", "-") for s in SKILLS}
SKILL_NOTES = {
    "Pistol Auto-Zoom": "Narrows your view while aiming a pistol, over one second.",
    "Explosion Expert": "Applies to the bombs you throw or place: blast rings 1.2 / 1.4 times bigger, Molotovs 1.1 / 1.2.",
    "Reviver": "Revive time is 5 s without the skill.",
    "Brawler": "See [[brawl]] for melee hits and upgrades.",
    "Covert Training": "Your starting shiv: see [[shiv]].",
    "Strategist": "The radar shows enemies within 8 m. Level III respawns you 3 s early right next to the safest living ally, "
                  "2 to 7 m away (the host's spawn point when no ally is safe).",
    "Hawk-Eyed": "Marks last 5 s, 8 s with this skill. Level III marks enemies within 3 m of your target. Marked "
                 "enemies glow for every player in Twelve Weeks.",
    "Crafter": "The gift box goes straight to your nearest teammate as a crafting ingredient.",
    "First-Aid Training": "Healing a teammate pays 10 parts a second (20 with level III).",
    "Sharpshooter": "Damage wobble x0.8 / 0.65 / 0.45, scope sway x0.75 / 0.625 / 0.5.",
    "Marathon Runner": "Sprint lasts 7 s; then you run until the meter is back to 30 %. This skill drains it 15 / 30 % "
                       "slower and refills it 15 / 30 % faster.",
    "Collector": "The extra parts also count toward your clan's supplies, with their own COLLECTOR row on the "
                 "match end page.",
    "Executioner": "A shiv kill pays 75 parts; this skill doubles it. Interrogations pay x1.5 (II) or x2 (III). Each "
                   "crafted shiv gets 1 or 2 extra uses.",
    "Damage Marker": "A mark pays 15 parts; level II pays 30.",
    "Bomb Expert": "Fuses: smoke 1.5 s down to 1.0 / 0.8 / 0.6 s; nail bombs 1.5 s down to 0.9 / 0.7 s (II, III). "
                   "Your own smoke stuns you unless you have level III.",
    "Scavenger": "Nothing drops on the ground: when you down or execute an enemy, the ammo (and at III a crafting item) "
                 "goes straight into your pack.",
    "Awareness": "Enemy nametags only show for enemies you can see.",
    "Fortitude": "Normally you carry 3 health kits; level II carries 4.",
    "Agility": "Crouch walk x1.15 / x1.19, walk x1.09, climb x1.35. Level II makes your running silent to others.",
    "Second Chance": "Stacks twice: two pairs of deaths without a down or execution.",
    "Lethal Efficiency": "Neck-snap takes 1.6 s at level I and 0.8 s at level II.",
    "Counter Fighter": "Counter window 600 to 850 ms. Level II also arms the counter after a late dodge (more than 200 ms "
                       "before contact) and cuts the counter cooldown from 2.2 to 1.5 s.",
    "Iron Grip": "Pin escape window up to 495 ms; pull-out counter window 400 to 600 ms.",
    "Blade Discipline": "The level II hatchet has 3 uses. A blade down kills.",
    "Heavy Hands": "Level II: a blunt finisher kills like a blade.",
    "Steady Stance": "Removes the 300 ms melee block after your blow is parried.",
    "Boxer's Footwork": "Dodge cooldown x0.9 / 0.85 / 0.8, including the refill of the second charge.",
}
OWN_SKILLS = {"Counter Fighter", "Iron Grip", "Blade Discipline", "Heavy Hands", "Steady Stance", "Boxer's Footwork"}
ROMAN = ["I", "II", "III"]

CLASSES = [
    ("COMMANDO", ["Marathon Runner", "Reviver", "Awareness", "Fortitude"]),
    ("MARKSMAN", ["Sharpshooter", "Hawk-Eyed", "Strategist", "Sharp Ears"]),
    ("SHADOW", ["Covert Training", "Sharp Ears", "Agility"]),
    ("SUPPORT", ["Reviver", "First-Aid Training", "Crafter", "Second Chance"]),
    ("RECON", ["Hawk-Eyed", "Strategist", "Marathon Runner"]),
    ("BARRAGE", ["Bomb Expert", "Explosion Expert", "Crafter", "Fortitude"]),
    ("SALVO", ["Gunslinger", "Sharpshooter", "Fortitude"]),
    ("SUPPRESSION", ["Covert Training", "Agility", "Sharp Ears", "Strategist"]),
]


def skill_page(s):
    name = s["name"]
    cost = [int(c) for c in s["cost"]]
    lv = [t.replace("|gen:flashlight|", "the mark key (T)") for t in s["lv"]]
    rows = "\n".join("| %s | %d | %s |" % (ROMAN[i], cost[i], lv[i]) for i in range(len(lv)))
    classes = [c for c, sk in CLASSES if name in sk]
    secs = [{"h": "Levels", "text": "| Level | LP | Effect |\n" + rows}]
    if name in SKILL_NOTES:
        secs.append({"h": "Numbers", "text": SKILL_NOTES[name]})
    if classes:
        secs.append({"h": "Ready classes with it", "text": ", ".join(classes) + ". See [[loadouts]]."})
    if name == "Jack Of All Trades":
        secs.append({"h": "Value", "text": "Level I holds 8 LP of skills for 5 LP; level II holds 16 LP for 10 LP."})
    secs.append({"h": "Origin", "text": (
        "A Twelve Weeks skill made for [[brawl|BRAWL]] melee; it was not in the 2013 game." if name in OWN_SKILLS
        else "A 2013 Factions skill, with its 2013 wording and numbers.")})
    title = "Jack of All Trades" if name == "Jack Of All Trades" else name
    return {
        "slug": SKILL_SLUG[name], "title": title, "category": "Skills", "preset": "skill",
        "lead": "**%s** is a survival skill with %d levels. %s" % (title, len(lv), lv[0]),
        "infobox": {"title": title, "gold": False, "image": "assets/wiki/" + s["icon"], "caption": "",
                    "bands": [{"name": "Skill", "rows": [
                        {"k": "Levels", "v": str(len(lv))},
                        {"k": "LP per level", "v": " / ".join(str(c) for c in cost)},
                        {"k": "Origin", "v": "Twelve Weeks" if name in OWN_SKILLS else "2013 Factions"},
                    ]}]},
        "sections": secs, "cats": ["Skills", "Survival skills"], "hidden": False, "home": False,
    }


# ---------------------------------------------------------------- maps
MAPS = [  # slug, title, pic, place, from (own words), vote weight 2?
    ("forest", "Forest", "forest", "Seattle", "A Twelve Weeks original set in the woods outside Seattle.", False),
    ("shipyard", "Shipyard", "shipyard", "Seattle", "A Twelve Weeks original among the cranes and hulls of a Seattle shipyard.", False),
    ("resort", "Resort", "resort", "Santa Barbara", "A Twelve Weeks original at a Santa Barbara resort.", False),
    ("seraphite-camp", "Seraphite Camp", "seraphite-camp", "Seattle", "A Twelve Weeks original in a Seraphite settlement.", False),
    ("houses", "Houses", "houses", "Seattle", "A Twelve Weeks original among Seattle houses.", False),
    ("hospital", "Hospital", "hospital", "Seattle", "The hospital street from Ellie's third day in Seattle.", False),
    ("train-station", "Train Station", "train-station", "Santa Barbara", "The Santa Barbara streets before the resort.", True),
    ("hillside", "Hillside", "wilds-houses", "Santa Barbara", "Houses on an overgrown hillside in the Santa Barbara wilds.", True),
    ("capitol-hill-shops", "Capitol Hill Shops", "capitol-shops", "Seattle", "The shopping plaza from Ellie's first day in Seattle.", True),
    ("convention-center", "Convention Center", "into-the-city", "Seattle", "The east wall of the convention center, Ellie's third day.", True),
    ("overpass", "Overpass", "overpass", "Seattle", "The highway overpass from Abby's third day in Seattle.", True),
    ("supermarket", "Supermarket", "jackson-market", "Jackson", "The snowed-in supermarket from the Jackson patrol.", True),
    ("bookstore", "Bookstore", "p1-bookstore-shot", "Pittsburgh", "The checkpoint bookstore from The Last of Us Part I.", False),
    ("plaza", "Plaza", "p1-plaza", "Pittsburgh", "The Financial Plaza from The Last of Us Part I.", True),
]


def map_page(m):
    slug, title, pic, place, src, w2 = m
    secs = [{"h": "Overview", "text": src + "\n\n{TODO: layout, routes and hot spots}"},
            {"h": "In the vote", "text": (
                "In the live map pool. A map without lockbox spots plays Interrogation as Supply Raid {TODO: lockbox spots on this map}. " + ("It counts **twice** in the map vote draw." if w2 else
                                                      "It counts once in the map vote draw.") + " See [[maps]].")}]
    if slug == "bookstore":
        secs.append({"h": "Part I map", "text": (
            "A Part I map: it needs The Last of Us Part I set up in the launcher. One vote option is a Part I map only "
            "when everyone in the match has Part I and has MAPS set to ALWAYS. See [[install]].")})
    if slug == "forest":
        secs.append({"h": "Unlocks", "text": "The WLF women's FIELD JACKET unlocks with 10 wins on Forest. See [[customization]]."})
    if slug == "plaza":
        secs = [{"h": "Overview", "text": src + " It has the full building detail, team intros in the west side street, "
                                              "supply boxes and interrogation lockboxes.\n\n{TODO: layout, routes and hot spots}"},
                {"h": "In the vote", "text": (
                    "Plaza came with build 186 but is **not in the map pool** right now, so it is not offered in "
                    "the vote. When it is in the pool it counts **twice** in the map vote draw. See [[maps]].")},
                {"h": "Part I map", "text": (
                    "Like the [[bookstore|Bookstore]], it needs The Last of Us Part I set up in the launcher. "
                    "See [[install]].")}]
    secs.append({"h": "Tips", "text": "- {TODO}"})
    return {"slug": slug, "title": title, "category": "Maps", "preset": "map",
            "lead": "**%s** is a map in Twelve Weeks, set in %s." % (title, place),
            "infobox": {"title": title, "gold": False, "image": "assets/wiki/maps/%s.jpg" % pic, "caption": "",
                        "bands": [{"name": "Map", "rows": [
                            {"k": "Place", "v": place},
                            {"k": "Modes", "v": "Supply Raid, Interrogation" if slug == "plaza"
                             else "Supply Raid{small: , Interrogation {TODO}}"},
                            {"k": "Players", "v": "Up to 8"},
                            {"k": "Vote weight", "v": "2" if w2 else "1"},
                            {"k": "In map pool", "v": "No {small: (not offered now)}" if slug == "plaza" else "Yes"},
                            {"k": "Needs", "v": "The Last of Us Part I" if slug in ("bookstore", "plaza") else "-"},
                        ]}]},
            "sections": secs, "cats": ["Maps"], "hidden": False, "home": False}


# ---------------------------------------------------------------- items, factions, currencies, mechanics
def art(slug, title, cat, image, lead, rows, sections, cats=None, preset="article"):
    return {"slug": slug, "title": title, "category": cat, "preset": preset, "lead": lead,
            "infobox": {"title": title, "gold": False, "image": image, "caption": "",
                        "bands": [{"name": "", "rows": [{"k": k, "v": v} for k, v in rows]}]} if rows is not None else None,
            "sections": [{"h": h, "text": t} for h, t in sections], "cats": cats or [cat], "hidden": False, "home": False}


ITEMS = [
    art("molotov", "Molotov", "Crafting", "assets/wiki/supplies/molotov.png",
        "The Molotov is a crafted fire bomb that bursts on impact.",
        [("Recipe", "Alcohol + rag"), ("Kill radius", "1.6 m"), ("Burn", "20 health a second"), ("Flames", "About 14 s"),
         ("Kill award", "25 parts")],
        [("Effect", "Bursts where it lands. A standing player within 1.6 m dies outright (no down); others nearby take "
                    "half their health within 3 m and a quarter within 4.5 m, and catch fire. The fire on the ground "
                    "burns for about 14 s."),
         ("Skills", "[[explosion-expert|Explosion Expert]] makes the fire 10 / 20 % wider."),
         ("Missions and achievements", "Down with Molotovs clan mission; FIRE IN THE HOLE achievement (50 downs).")], ["Crafting", "Throwables"]),
    art("nail-bomb", "Nail bomb", "Crafting", "assets/wiki/supplies/pipebomb.png",
        "The nail bomb is a crafted timed bomb that throws nails in every direction.",
        [("Recipe", "Explosive + canister + alcohol"), ("Fuse", "1.5 s"), ("Kill radius", "2 m"), ("Kill award", "25 parts")],
        [("Effect", "Goes off 1.5 s after it lands. Kills within 2 m, heavy damage (x0.6) to 3.5 m, light damage "
                    "(x0.25) to 5 m, and makes players flinch up to 8 m. Only players with a clear line to the blast are hit."),
         ("Skills", "[[bomb-expert|Bomb Expert]] shortens the fuse to 0.9 / 0.7 s; [[explosion-expert|Explosion Expert]] "
                    "makes the blast 20 / 40 % bigger."),
         ("Missions and achievements", "Down with Nail Bombs mission; PIPE DOWN (50 downs).")], ["Crafting", "Throwables"]),
    art("smoke-bomb", "Smoke bomb", "Crafting", "assets/wiki/supplies/explosive.png",
        "The smoke bomb stuns everyone near it, which opens them up to a front shiv.",
        [("Recipe", "Explosive + canister"), ("Fuse", "1.5 s"), ("Stun radius", "4.25 m"), ("Damage", "None")],
        [("Effect", "Goes off 1.5 s after it lands and stuns players within 4.25 m who can see it. A stunned enemy can be "
                    "shivved from the front. The cloud spreads about 3.3 m from where it went off."),
         ("Careful", "Your own smoke stuns you too, unless you have [[bomb-expert|Bomb Expert]] III."),
         ("Skills", "[[bomb-expert|Bomb Expert]]: fuse 1.0 / 0.8 / 0.6 s.")], ["Crafting", "Throwables"]),
    art("placed-bomb", "Placed bomb", "Crafting", "assets/wiki/supplies/pipebomb.png",
        "A placed bomb is a trap: it goes off when an enemy comes near.",
        [("Kill radius", "3 m"), ("Damage to", "6 m")],
        [("Effect", "Kills within 3 m, heavy damage (x0.6) to 4.5 m, light (x0.2) to 6 m, flinch to 9 m. Only you or an "
                    "enemy can set it off by shooting it; teammates cannot.")], ["Crafting", "Throwables"]),
    art("health-kit", "Health kit", "Crafting", "assets/wiki/loot/first-aid.png",
        "The health kit heals you to full health.",
        [("Recipe", "Alcohol + rag"), ("Heals", "To full"), ("Carry", "3 {small: (4 with Fortitude II)}")],
        [("Use", "You can move while healing. [[first-aid-training|First-Aid Training]] uses it 75 % faster."),
         ("Free kits", "[[second-chance|Second Chance]] gives one when you have none and drop under 50 % health. "
                       "[[fortitude|Fortitude]] II spawns you with one. A clan with spare medicine stock gives you a free kit "
                       "while you carry fewer than 2 ([[missions-and-events]]).")], ["Crafting"]),
    art("shiv", "Shiv", "Crafting", "assets/wiki/supplies/shiv.png",
        "The shiv kills a standing enemy outright, from behind or when they are stunned.",
        [("Recipe", "Binding + blade"), ("Reach", "2.5 m behind, 2 m stunned"), ("Award", "75 parts")],
        [("Rules", "Full rules: [[brawl]], section Shivs. The shiv is used up only when the kill completes."),
         ("Skills", "[[covert-training|Covert Training]] spawns you with one. [[executioner|Executioner]] doubles the "
                    "parts and adds 1 or 2 extra uses per shiv."),
         ("Achievements", "SHIV HAPPENS: 75 shiv kills.")], ["Crafting", "Melee"]),
    art("armor", "Armor", "Weapons", "assets/wiki/loot/vest.png",
        "Armor is bought in the match store: a vest for the body and a helmet for headshots.",
        [("Vest", "50 points"), ("Helmet", "100 points"), ("Price", "450, 500, 575, then +75")],
        [("How it works", "Each piece takes the whole hit until its points run out, then breaks. The vest takes body hits "
                          "from guns; the helmet takes headshots. Leg hits and melee go around it."),
         ("Cheaper armor", "Cheaper Armor booster: 25 % off. [[second-chance|Second Chance]] II: 25 % off after two deaths "
                           "without a down. Prices reset every match."),
         ("See also", "[[store-and-armor]]")], ["Weapons", "Store"]),
    art("supply-box", "Supply box", "Game modes", "assets/wiki/supplies/materials.png",
        "Supply boxes sit around every map. Open one for ammo, crafting items, health and sometimes a melee weapon.",
        [("Ingredients", "Up to 3 per opening"), ("Radar", "Chest icon")],
        [("What is inside", "- Crafting ingredients (up to three).\n- Health: a kit when you are at half health or less, "
                            "or food that heals 20 up to 90 %.\n- Ammo topped up for your guns: how much depends on how "
                            "the match is going for you.\n- A melee weapon now and then.\n- When your team is losing, "
                            "a comeback item; a losing player also gets 100 parts."),
         ("Finding them", "Boxes show on the radar as a chest. A box on another floor is greyed with an arrow."),
         ("Skills", "[[lucky-break|Lucky Break]] gives more ammo and ingredients per box.")], ["Game modes"]),
    art("parts", "Parts", "Progression", "assets/wiki/supplies/parts.png",
        "Parts are what you earn for everything you do in a match. Spend them in the store; at the end of the match "
        "they turn into supplies for your clan.",
        [("Kept", "Between lives in a match"), ("1 supply", "50 parts")],
        [("Earning", "Every action and its parts: [[store-and-armor]], section Earning parts."),
         ("Spending", "Ammo, upgrades, purchasables and armor: [[store-and-armor]]. Spending does not lower your "
                      "clan's supplies."),
         ("At match end", "Match Won, Match Lost and Last One Standing pay extra parts. Then every 50 parts become one "
                          "supply: [[clans-and-supplies]].")], ["Progression", "Supplies"]),
    art("supplies", "Supplies", "Progression", "assets/wiki/supplies/food.png",
        "Supplies keep your clan alive. Each match brings some home; each day your clan needs a set amount.",
        [("From parts", "50 parts = 1"), ("Bottles", "1 each"), ("Need", "5 + 0.8 x survivors")],
        [("Where they come from", "Parts at match end (50 = 1) and supply bottles from enemies you down or execute (1 "
                                  "each). In Interrogation a player killed in the lockbox phase drops a bag worth 2."),
         ("Kinds", "[icons: assets/wiki/supplies/food.png = Food, assets/wiki/supplies/water.png = Water, "
                   "assets/wiki/supplies/medicine.png = Medicine, assets/wiki/supplies/ammo.png = Ammo, "
                   "assets/wiki/supplies/materials.png = Materials]\n\nThe clan page splits your supplies into food, "
                   "water, medicine, ammo and materials. Spare stock of a kind gives clan perks "
                   "([[missions-and-events]])."),
         ("See also", "[[clans-and-supplies]]")], ["Progression", "Supplies"]),
    art("wlf", "WLF", "Factions", "assets/wiki/factions/fac-wlf.png",
        "The Washington Liberation Front, the WLF, is one of the two sides you can lead a clan for. They take the "
        "place the Fireflies had in 2013.",
        [("Colour", "White"), ("Rivals", "Seraphites (\"Scars\")"), ("Leader", "Isaac"), ("12-week achievement", "WOLF PACK")],
        [("Your clan", "Pick the WLF on CHOOSE YOUR SIDE. The side changes the story, the art, the journal voice and the "
                       "outfits, not the rules. See [[clans-and-supplies]]."),
         ("Outfits", "WLF outfits and how to unlock them: [[customization]]. WOLF PACK unlocks the M-65 jacket."),
         ("Art", "[img: assets/wiki/factions/clan-wlf.jpg | A WLF clan. | center]")], ["Factions"]),
    art("seraphites", "Seraphites", "Factions", "assets/wiki/factions/fac-sera.png",
        "The Seraphites are one of the two sides you can lead a clan for. They take the place the Hunters had in 2013.",
        [("Colour", "Red"), ("Rivals", "WLF (\"Wolves\")"), ("Leader", "The Prophet"),
         ("12-week achievement", "THE PROPHET PROVIDES")],
        [("Your clan", "Pick the Seraphites on CHOOSE YOUR SIDE. The side changes the story, the art, the journal voice "
                       "and the outfits, not the rules. See [[clans-and-supplies]]."),
         ("Outfits", "Seraphite outfits and how to unlock them: [[customization]]. THE PROPHET PROVIDES unlocks the "
                     "Elder's hooded coat."),
         ("Art", "[img: assets/wiki/factions/clan-sera.jpg | A Seraphite clan. | center]")], ["Factions"]),
    art("marking-and-radar", "Marking and radar", "Combat", "assets/wiki/skills/hawk.png",
        "Mark enemies for your team, and read the radar for enemies who give themselves away.",
        [("Mark key", "T"), ("Mark lasts", "5 s {small: (8 s with Hawk-Eyed)}"), ("Radar range", "30 m")],
        [("Marking", "Aim at an enemy and press **T**. Marked enemies glow for every player on your team and show on the "
                     "radar. A mark pays 15 parts, at most once every 10 s per target."),
         ("Radar", "Enemies show on your radar while they are marked, when they fire an unsilenced shot, or when they "
                   "sprint. Blips farther than 30 m sit on the edge. Sprinting enemies show only inside 30 m. Supply boxes show as a chest."),
         ("Skills", "- [[hawk-eyed|Hawk-Eyed]]: longer marks, group marks.\n- [[strategist|Strategist]]: know when you "
                    "are marked; II shows enemies within 8 m.\n- [[covert-training|Covert Training]] III: you cannot be "
                    "marked.\n- [[damage-marker|Damage Marker]]: any damage marks.\n- Silenced guns keep you off the radar.")],
        ["Combat"]),
    art("movement-and-health", "Movement and health", "Combat", "assets/wiki/supplies/healthbar.png",
        "Everyone has 100 health and a limited sprint, like in the 2013 game.",
        [("Health", "100"), ("Sprint", "7 s"), ("Health kits", "3")],
        [("Health", "Every player has **100 health**. A lethal hit downs you ([[downs-and-revives]]). Heal with a "
                    "[[health-kit]], food from supply boxes (+20, up to 90 %), or a teammate with First-Aid Training."),
         ("Sprint", "Sprint lasts **7 s**, then you run until the meter is back to 30 %. "
                    "[[marathon-runner|Marathon Runner]] makes it last longer and refill faster."),
         ("Staying quiet", "[[agility|Agility]] makes you faster crouched and, at level II, silent while running. "
                           "[[covert-training|Covert Training]] hides you from listen mode while crouch walking."),
         ("Armor", "[[armor]]")], ["Combat"]),
]


def purch_page(p):
    slug, title, pic, lp, price, start, pack, mag, body, head, bars, lead, secs = p
    rows = [{"k": "Slot", "v": "Purchasable"}, {"k": "Loadout points", "v": str(lp)}, {"k": "Price", "v": "%d parts" % price},
            {"k": "Starting ammo", "v": start}, {"k": "Magazine", "v": mag}, {"k": "Ammo pack", "v": pack}]
    stat = [{"k": k, "v": "{bar: %d}" % b} for k, b in zip(("Fire rate", "Reload speed", "Damage", "Accuracy"), bars)]
    sections = [{"h": h, "text": t} for h, t in secs]
    dmg = ("| Body | Head |\n| %d | %d |" % (body, head)) if body else "{TODO: per-shot damage}"
    sections.insert(1, {"h": "Damage", "text": dmg})
    sections.append({"h": "Buying", "text": (
        "Pick it in your loadout, then buy it in the match store. Once bought it comes back on every respawn. It cannot be "
        "upgraded or silenced. Each ammo buy costs 40 parts more than the last (up to four steps). The Cheaper Purchased "
        "Weapons booster takes 25 % off the price. See [[store-and-armor]].")})
    return {"slug": slug, "title": title, "category": "Weapons", "preset": "weapon", "lead": lead,
            "infobox": {"title": title, "gold": True, "image": W + pic if pic else "", "caption": "",
                        "bands": [{"name": "General information", "rows": rows}, {"name": "Statistics", "rows": stat}]},
            "sections": sections, "cats": ["Weapons", "Purchasables"], "hidden": False, "home": False}


PAGES = ([skill_page(s) for s in SKILLS] + [map_page(m) for m in MAPS] + ITEMS + [purch_page(p) for p in PURCH])


# ---------------------------------------------------------------- admin drafts: fill sections that are still template
# per level: (magazine, seconds between shots, reload speed x, extra starting ammo per level); None = not known
UPG = {
    "variable-rifle": ((10, 12, 15), (0.30, 0.265, 0.243), (1, 1.25, 1.5), 3),
    "hunting-rifle": (None, None, (1, 1, 1.33), 1),
    "bow": (None, None, (1, 1.5, 1.75), 1),
    "full-auto-rifle": ((12, 15, 18), (0.214, 0.205, 0.201), (1, 1.25, 1.5), 4),
    "semi-auto-rifle": ((8, 11, 14), (0.40, 0.35, 0.325), (1, 1.25, 1.5), 3),
    "tactical-shotgun": ((3, 3, 4), (1.0, 0.95, 0.9), (1, 1.2, 1.2), 1),
    "frontier-rifle": ((4, 5, 6), (1.29, 1.16, 1.03), (1, 1.1, 1.2), 1),
    "burst-rifle": ((9, 12, 15), None, (1, 1.25, 1.5), 3),
    "vintage-rifle": ((2, 3, 4), (1.15, 1.05, 0.95), (1, 1.1, 1.2), 1),
    "9mm-pistol": ((7, 9, 11), None, (1, 1.5, 2.0), 3),
    "revolver": ((6, 7, 8), (0.50, 0.45, 0.40), (1, 1.33, 1.66), 2),
    "snubby": ((5, 6, 7), (0.28, 0.26, 0.24), (1, 1.2, 1.5), 2),
    "burst-pistol": ((9, 9, 12), None, (1, 1.2, 1.8), 3),
    "enforcer": ((7, 9, 11), (0.30, 0.26, 0.24), (1, 1.2, 1.8), 3),
    "shorty": ((2, 2, 2), (1.05, 0.95, 0.80), (1, 1.2, 1.5), 1),
}


def upg_text(slug, lv):
    mag, rof, rel, extra = UPG[slug]
    out = []
    if mag and mag[lv] != mag[lv - 1]:
        out.append("magazine %d" % mag[lv])
    if rof and rof[lv] != rof[lv - 1]:
        out.append("%g s between shots" % rof[lv])
    if rel[lv] != rel[lv - 1]:
        out.append("reload %d %% faster" % round((rel[lv] - 1) * 100))
    out.append("+%d starting ammo" % (extra * lv))
    return ", ".join(out)


def _fill_rows(text, fill):
    """Fills {TODO} cells of a table, row by row: fill(row index, header, old cells) -> new cells or None (drop row)."""
    lines = text.split("\n")
    head = None
    out = []
    n = 0
    for ln in lines:
        if not ln.lstrip().startswith("|"):
            out.append(ln)
            continue
        cells = [c.strip() for c in ln.strip().strip("|").split("|")]
        if head is None:
            head = cells
            out.append(ln)
            continue
        if any("{TODO" in c for c in cells):
            cells = fill(n, head, cells)
            if cells is None:
                continue
            ln = "| " + " | ".join(cells) + " |"
        n += 1
        out.append(ln)
    return "\n".join(out)


def draft_sections(slug, sections, titles):
    g = GUNS.get(slug)
    if not g:
        return sections
    out = []
    same = [s for s, x in GUNS.items() if x["slot"] == g["slot"] and s != slug and s in titles]
    for s in sections:
        h, t = s["h"], s["text"]
        tmpl = "{TODO}" in t
        if h == "Damage and range" and tmpl and g["down"]:
            def dmg(n, head, c):
                if n > 0 and all("{TODO" in x for x in c):
                    return None  # an all-empty extra row: the range note below says it
                want = {"Distance": "Base", "Body": str(g["body"] or "{TODO}"), "Head": str(g["head"] or "{TODO}"),
                        "Body shots to down": str(g["down"])}
                return [want.get(k, x) if "{TODO" in x and n == 0 else x for k, x in zip(head, c)]
            t = _fill_rows(t, dmg)
            note = {"snubby": "Full damage to 8 m, then x0.60 at 14 m, x0.45 at 20 m, x0.35 at 30 m.",
                    "vintage-rifle": "Damage falls off past 15 m.",
                    "tactical-shotgun": "Pellets lose damage with range.",
                    "shorty": "Pellets lose damage with range."}.get(slug)
            if note and note not in t:  # a re-run must not add it twice
                t += "\n\n" + note
        elif h == "Damage and range" and tmpl and slug == "pump-shotgun":
            t = "Falls off with range. {TODO: per-shot damage}"
        elif h == "Upgrades" and tmpl:
            if g["up"] and slug in UPG:
                def up(n, head, c):
                    lv = {"I": 1, "II": 2}.get(c[0])
                    if not lv:
                        return c
                    want = {"Change": upg_text(slug, lv), "Parts": str(g["up"][lv - 1])}
                    return [want.get(k, x) if "{TODO" in x else x for k, x in zip(head, c)]
                t = _fill_rows(t, up)
                if "last for the match" not in t:
                    t += "\n\nUpgrades are bought in the match store and last for the match."
            elif not g["up"]:
                t = "Purchasables cannot be upgraded."
        elif h == "Overview" and "How it plays, in your own words." in t and g["desc"]:
            t = t.replace("How it plays, in your own words.", g["desc"])
        elif h == "Tips" and t.strip() == "- {TODO}" and g["tips"]:
            t = "\n".join("- " + x for x in g["tips"])
        elif h == "Behind the scenes" and t.strip() == "- {TODO}" and g["bts"]:
            t = "\n".join("- " + x for x in g["bts"])
        elif h == "Similar weapons" and t.strip() == ("| Weapon | LP | Note |\n| {icon: assets/wiki/weapons/frontier-hd.png} "
                                                       "[[frontier-rifle]] | {TODO} | {TODO} |") and same:
            t = "| Weapon | LP | Body shots to down |\n" + "\n".join(
                "| [[%s]] | %d | %s |" % (x, GUNS[x]["lp"], GUNS[x]["down"] or "{TODO}") for x in same)
        out.append({"h": h, "text": t})
    return out
