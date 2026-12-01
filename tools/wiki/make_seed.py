"""Writes tools/wiki/seed-wiki.json: the wiki's starting pages (front page + three example pages).
Copy the result to <db dir>/wiki.json on the server only when the wiki file does not exist yet; admins edit from there on.
Every number here comes from the game sources (tools/ext/t2r-ext.c on rel202, tools/clan.py); unknown values stay {TODO}."""
import json
import os
import time

T = '{TODO}'
NOW = int(time.time())


def bar(n):
    return '{bar: %d}' % n


def rows(*kv):
    return [{'k': k, 'v': v} for k, v in kv]


def page(slug, title, category, preset, lead, infobox, sections, cats, home=False):
    return {'slug': slug, 'title': title, 'category': category, 'preset': preset, 'lead': lead, 'infobox': infobox,
            'sections': [{'h': h, 'text': t} for h, t in sections], 'cats': cats, 'hidden': False, 'home': home, 'updated': NOW}


PAGES = [
    page('home', 'Twelve Weeks Wiki', 'Start', 'article',
         'The player guide to **Twelve Weeks**: game modes, weapons, survival skills, clans and ranks. Every number on these pages '
         'comes from the game itself. Values nobody has checked yet carry a {TODO} tag.',
         None,
         [('Start here', '- [[supply-raid]]: the team mode with a shared pool of lives\n'
                         '- [[vintage-rifle]]: a weapon page\n'
                         '- [[clans-and-supplies]]: how your clan lives through twelve weeks'),
          ('Game modes', '[icons: assets/wiki/maps/houses.jpg = Supply Raid, assets/wiki/maps/school.jpg = Interrogation]\n\n'
                         '[[supply-raid]] and [[interrogation]].')],
         [], home=True),
    page('supply-raid', 'Supply Raid', 'Game modes', 'mode',
         'Supply Raid is the long-form team mode. Each side shares one pool of lives, so every death costs the whole team, '
         'and a careful squad can outlast a faster one.',
         {'title': 'Supply Raid', 'gold': False, 'image': 'assets/wiki/maps/houses.jpg', 'caption': 'Team deathmatch with a shared pool of lives',
          'bands': [{'name': '', 'rows': rows(('Type', 'Team'), ('Teams', '2 × up to 4'), ('Lives', '20 per team'), ('Respawn', T),
                                              ('Time limit', T), ('Win', 'Enemy pool and players gone, or more lives left at time end'),
                                              ('Clan days', 'Counts'))}]},
         [('How a match plays', "Two teams of up to four start on opposite sides of the map. Every death takes one life from your "
                                "team's pool. While lives remain, a downed and finished player comes back after a short wait.\n\n"
                                "| Value | Ours |\n| Team lives | 20 |\n| Respawn wait | " + T + " |\n| Low-lives warning | " + T + " |\n\n"
                                "### Sudden death\nWhen a team's pool reaches zero, its remaining players fight on without respawns. "
                                "{TODO: radar reveal and last-player bonus}"),
          ('Winning and losing', 'Empty the enemy pool and down the last enemy players to win. If the clock runs out, the team with '
                                 'more lives left takes the match. Wins and losses feed your [[clans-and-supplies|clan]] days.'),
          ('Tips', '- **Revive first.** A revive saves a life from the pool; a bleed-out spends one.\n'
                   '- **Stay together.** Lone players feed the enemy pool lead.'),
          ('Changes from 2013', '- ' + T)],
         ['Game modes', 'Team modes']),
    page('vintage-rifle', 'Vintage Rifle', 'Weapons', 'weapon',
         'The **Vintage Rifle** is a large firearm made for Twelve Weeks. It is an old bolt-action rifle with iron sights: '
         'two rounds in the magazine, heavy hits, and a damage drop past 15 metres.',
         {'title': 'Vintage Rifle', 'gold': True, 'image': 'assets/wiki/weapons/vintage-rifle-large.png', 'caption': '',
          'bands': [{'name': 'General information',
                     'rows': rows(('Slot', 'Large firearm'), ('Loadout points', '2'), ('Starting ammo', '6 {small: (2 loaded + 4)}'),
                                  ('Reserve cap', '12'),
                                  ('Ammo', 'Rifle rounds {small: (shared with the Hunting Rifle, Frontier Rifle, Military Sniper)}'),
                                  ('Silencer', 'None'), ('Sights', 'Iron sights'))},
                    {'name': 'Statistics', 'rows': rows(('Fire rate', bar(2)), ('Reload speed', bar(4)), ('Damage', bar(8)), ('Accuracy', bar(6)))}]},
         [('Overview', 'GEAR UP text: *"An old bolt-action rifle with iron sights. Quick bolt, small magazine. Close to mid range: '
                       'two body shots to down up close, three at long range."*\n\n'
                       'It costs **2 loadout points**, the same as the [[frontier-rifle|Frontier Rifle]]. Each shot needs a bolt pull, '
                       'and the base magazine holds only two rounds. It has no scope and no silenced version.'),
          ('Damage and range', 'Full damage out to 15 m. Past that, damage falls to 70 % at 25 m and 52 % from 35 m. '
                               'Armour is taken off first, then the range drop applies.\n\n'
                               '| Distance | Body | Head | Body shots to down |\n| 0 - 15 m | 66 | 92 | 2 |\n'
                               '| 25 m | 46 | 64 | 3 |\n| 35 m and more | 34 | 48 | 3 |\n\n'
                               'Two body shots down an unarmoured player out to about 23 m. It never takes more than three.'),
          ('Upgrades', '| Level | Magazine | Bolt cycle | Reload | Parts |\n| Base | 2 | 0.95 s | x1.0 | - |\n'
                       '| I | 3 | 0.85 s | x1.1 | 300 |\n| II | 4 | 0.75 s | x1.2 | 600 |'),
          ('Tips', '- **Fight inside 15 m.** That is where two hits down a player.\n'
                   '- **Count your two rounds.** Before level I, a miss and a hit empty the magazine.\n'
                   '- **Share the ammo boxes.** It takes rifle rounds, the same pickups as the Hunting Rifle and Frontier Rifle.'),
          ('Similar weapons', '| Weapon | LP | Note |\n'
                              '| {icon: assets/wiki/weapons/frontier-hd.png} [[frontier-rifle|Frontier Rifle]] | 2 | Lever action, 64 body, no headshot bonus |\n'
                              '| {icon: assets/wiki/weapons/remington-bolt-scp.png} [[hunting-rifle|Hunting Rifle]] | 2 | Bolt action, 64 body, 110 head |'),
          ('Behind the scenes', '- 2013 Factions had no Vintage Rifle. Its numbers are our own.\n'
                                '- The model is a bolt rifle that only enemies carry in the TLOU Part II story. '
                                'The gunshot is the Part I hunting rifle.')],
         ['Weapons', 'Large firearms', 'Twelve Weeks originals']),
    page('clans-and-supplies', 'Clans and supplies', 'Progression', 'progression',
         '> Seattle has been under the boot of the outbreak for years. Food, medicine and ammunition are worth more than anything else, '
         'and every group in the city wants the same scraps. You lead a small clan. Keep it fed, keep it healthy, and keep it alive '
         'for twelve weeks.',
         {'title': 'Clan', 'gold': True, 'image': 'assets/wiki/factions/clan-wlf.jpg', 'caption': 'A WLF clan',
          'bands': [{'name': 'General information',
                     'rows': rows(('Run length', '12 weeks {small: (84 days)}'), ('One day', 'One match'), ('Start size', '5 survivors'),
                                  ('Factions', 'WLF, Seraphites'), ('1 supply', '50 parts'),
                                  ('Need per day', '5 + 0.8 × survivors {small: (rounded up)}'), ('Events', 'Every 5 days'),
                                  ('Boosters', 'One per 5 survivors'))}]},
         [('Your clan', '[img: assets/wiki/scenes/wlf-hq.jpg | Strength in numbers. | left]\n'
                        'Pick the **WLF** or the **Seraphites** when you start. Every match you finish counts as **one day**.\n\n'
                        'At the start of each match the game tells you how many supplies your clan needs that day. Bring back more '
                        'than that and the extra feeds the sick and hungry and draws new survivors in. Bring back less and survivors '
                        'get hungry, then sick, then die.\n\n'
                        '[icons: assets/wiki/clan/survivor-happy.png = Healthy, assets/wiki/clan/survivor-hungry.png = Hungry, '
                        'assets/wiki/clan/survivor-sick.png = Sick, assets/wiki/clan/survivor-dead.png = Dead]\n\n'
                        'A clan that lives through day 83 has won its run. Each finished run is one [[ranks|rank]] up.'),
          ('Supplies', 'Supplies are counted from the parts you earn in a match: **50 parts = 1 supply**. Downing or executing an '
                       'enemy also drops a bag for you worth 1 supply.\n\n'
                       '| Survivors | Supplies needed per day |\n| 5 | 9 |\n| 10 | 13 |\n| 25 | 25 |\n| 50 | 45 |\n| 100 | 85 |\n\n'
                       '### Match-end parts\n| Mode | Win | Loss | Survived |\n| Supply Raid | 500 | 250 | 100 |\n'
                       '| Interrogation | 400 | 260 | ' + T + ' |'),
          ('Events and missions', 'Every five days something happens to your clan. A mission runs for three matches; how far you get '
                                  'decides the result.\n\n### Growth events\nFriendly Group, Rescued Hostages and Rescue Allies. '
                                  'A full mission adds 10 % to the clan; lower tiers add 7.5 % or 5 %, and a failed one adds nobody.\n\n'
                                  '### Attacks\n| Days | Mission failed | Tier 1 | Tier 2 | Tier 3 |\n'
                                  '| 15, 30 | -60 % | -40 % | -20 % | -10 % |\n| 35, 50, 65, 75, 80 | -100 % | -60 % | -40 % | -20 % |'),
          ('Boosters', 'Every 5 survivors your clan grows to gives you a one-use booster for a match.\n\n'
                       '- **Starting Ammo Multiplier**\n- **Cheaper Ammo**\n- **Cheaper Armor**\n'
                       '- **Cheaper Purchased Weapons**: purchased weapons cost 25 % fewer parts for the whole match.\n'
                       '- **Increased Part Earnings**')],
         ['Progression', 'Clans', 'Supplies']),
]

if __name__ == '__main__':
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'seed-wiki.json')
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        json.dump({'public': False, 'pages': PAGES}, f, indent=2, ensure_ascii=False)
        f.write('\n')
    print(out, len(PAGES), 'pages')
