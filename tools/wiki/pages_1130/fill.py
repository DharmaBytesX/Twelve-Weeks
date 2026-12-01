"""Merges the 11-30 pages into a copy of the live wiki.json through the real wiki.rs (wikitest harness).

python fill.py <live wiki.json> <out wiki.json>
Every page goes through action "save" exactly like the editor (validation, translations kept).
Admin weapon drafts: only {TODO} / {bar: 0} row values are filled (weapons.DRAFT_FILL)."""
import copy, json, os, shutil, subprocess, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import brawl, clans, community, home, items, modes, progression, weapons  # noqa: E402

EXE = os.environ.get('WIKITEST_EXE', 'wikitest')
src, out = sys.argv[1], sys.argv[2]
shutil.copy(src, out)
body = out + '.body.json'


def run(*args):
    r = subprocess.run([EXE, out] + list(args), capture_output=True, text=True, encoding='utf-8')
    try:
        return json.loads(r.stdout)
    except ValueError:
        sys.exit('harness: %r %r' % (r.stdout[:500], r.stderr[:500]))


def save(page, old):
    json.dump({'action': 'save', 'old': old, 'page': page}, open(body, 'w', encoding='utf-8'), ensure_ascii=False)
    r = run('apply', 'admin', body)
    ok = r.get('status', 200) == 200 and 'error' not in r
    print(('OK   ' if ok else 'FAIL ') + page['slug'], '' if ok else r)
    return ok


live = {p['slug']: p for p in run('admin')['pages']}
pages = home.PAGES + modes.PAGES + [brawl.PAGE] + weapons.PAGES + progression.PAGES + clans.PAGES + community.PAGES + items.PAGES
fails = 0
for p in pages:
    fails += not save(p, p['slug'] if p['slug'] in live else '')

for slug, fill in weapons.DRAFT_FILL.items():
    p = copy.deepcopy(live[slug])
    p.pop('tr', None)
    p.pop('updated', None)
    n = 0
    for b in (p.get('infobox') or {}).get('bands', []):
        for r in b['rows']:
            if r['k'] in fill and r['v'].strip() in ('{TODO}', '{bar: 0}', ''):
                r['v'] = fill[r['k']]
                n += 1
    if n:
        fails += not save(p, slug)
    print('     %s: %d values filled' % (slug, n))
# admin drafts: sections still holding the template ({TODO} tables) get the real numbers (items.draft_sections)
cur = {p['slug']: p for p in run('admin')['pages']}
for slug in items.GUNS:
    if slug not in cur:
        continue
    p = copy.deepcopy(cur[slug])
    p.pop('tr', None)
    p.pop('updated', None)
    new = items.draft_sections(slug, p['sections'], cur)
    changed = [a['h'] for a, b in zip(p['sections'], new) if a['text'] != b['text']]
    if changed:
        p['sections'] = new
        fails += not save(p, slug)
    print('     %s: sections filled %s' % (slug, changed))
# wiki.js splits table cells on '|' before links: [[slug|Label]] in a table row breaks. In table rows,
# [[slug|Label]] -> [[slug]] when Label is that page's title (the reader then shows the title anyway).
import re  # noqa: E402
cur = {p['slug']: p for p in run('admin')['pages']}
titles = {s: p['title'].lower() for s, p in cur.items()}


def _fix(text):
    def row(line):
        if not line.lstrip().startswith('|'):
            return line
        return re.sub(r'\[\[([a-z0-9-]+)\|([^\]]+)\]\]',
                      lambda m: '[[%s]]' % m.group(1) if titles.get(m.group(1)) == m.group(2).strip().lower() else m.group(0), line)
    return '\n'.join(row(x) for x in text.split('\n'))


for slug, p in cur.items():
    q = copy.deepcopy(p)
    q.pop('tr', None)
    q.pop('updated', None)
    for s in q['sections']:
        s['text'] = _fix(s['text'])
    if q['sections'] != p['sections']:
        fails += not save(q, slug)
        print('     %s: table links fixed' % slug)
# build 203: the admin weapon drafts still held build 201 numbers - swap them for the live ones.
# Upgrade rows with "s between shots" are rebuilt from items.UPG; the rest are exact text swaps. Safe to re-run.
FIX203 = {
    'frontier-rifle': [
        ('A lever-action rifle. Heavy hits, slow cycling. Two body shots to down.\n\n'
         'A lever-action rifle: heavy hits, slow cycling. Two body shots to down.',
         'A lever-action rifle: slow cycling, very accurate, full damage at any range. Two body shots to down.'),
        ('- Coming in 202: slower cycling, but full damage at any range.\n', ''),
    ],
    'full-auto-rifle': [
        ('- Coming in 202: a slightly faster rate of fire.\n- In the live build the bought Assault Rifle shares its ammo.',
         '- Shares ammo with no other gun.'),
    ],
    'vintage-rifle': [
        ('| Base | 2 | 0.95 s |', '| Base | 2 | 1.15 s |'),
        ('| I | 3 | 0.85 s |', '| I | 3 | 1.05 s |'),
        ('| II | 4 | 0.75 s |', '| II | 4 | 0.95 s |'),
    ],
    'snubby': [
        ('| 5-15 | 25 | 50 | 4 |', '| 5-15 | 25 | 34 | 4 |'),
    ],
}
BARS203 = {'vintage-rifle': {'Fire rate': '{bar: 1}', 'Accuracy': '{bar: 5}'}, 'snubby': {'Fire rate': '{bar: 6}'}}
UPROW = re.compile(r'^\| (I|II) \| ([^|]*s between shots[^|]*) \| (\d+) \|$')
cur = {p['slug']: p for p in run('admin')['pages']}
for slug in set(FIX203) | set(BARS203) | set(items.UPG):
    if slug not in cur:
        continue
    p = copy.deepcopy(cur[slug])
    p.pop('tr', None)
    p.pop('updated', None)
    for sec in p['sections']:
        for a, b in FIX203.get(slug, []):
            sec['text'] = sec['text'].replace(a, b)
        if sec['h'] == 'Upgrades' and slug in items.UPG:
            sec['text'] = '\n'.join(
                UPROW.sub(lambda m: '| %s | %s | %s |' % (m.group(1), items.upg_text(slug, {'I': 1, 'II': 2}[m.group(1)]),
                                                          m.group(3)), ln) for ln in sec['text'].split('\n'))
    for band in (p.get('infobox') or {}).get('bands', []):
        for r in band['rows']:
            if r['k'] in BARS203.get(slug, {}):
                r['v'] = BARS203[slug][r['k']]
    if p['sections'] != cur[slug]['sections'] or p.get('infobox') != cur[slug].get('infobox'):
        fails += not save(p, slug)
        print('     %s: build 203 numbers' % slug)


# hub pages: link names to the per-item pages (first table cell, [icons:] labels, ### skill headings, skill links)
NEWT = {p['title'].lower(): p['slug'] for p in items.PAGES}
NEWT.update({'nail bomb': 'nail-bomb', 'smoke bomb': 'smoke-bomb', 'placed bomb': 'placed-bomb', 'health kit': 'health-kit',
             'bookstore (part i)': 'bookstore'})
SK = {p['title'].lower(): p['slug'] for p in items.PAGES if p['category'] == 'Skills'}
CELL = re.compile(r'^(\{icon: [^}]+\}\s*)?(?:\*\*)?([^\[\]|*{}]+?)(?:\*\*)?$')


def hub(slug, text):
    def cell0(line):
        if not line.lstrip().startswith('|'):
            return line
        parts = line.split('|')
        m = CELL.match(parts[1].strip())
        if m and NEWT.get(m.group(2).strip().lower()) not in (None, slug):
            parts[1] = ' %s[[%s|%s]] ' % (m.group(1) or '', NEWT[m.group(2).strip().lower()], m.group(2).strip())
        return '|'.join(parts)

    def icons(m):
        out = []
        for x in m.group(1).split(','):
            pth, _, lab = x.partition('=')
            t = NEWT.get(lab.strip().lower())
            out.append('%s= [[%s|%s]]' % (pth, t, lab.strip()) if t and t != slug and '[[' not in lab else x)
        return '[icons:' + ','.join(out) + ']'

    def head(m):
        name = m.group(2).strip()
        return m.group(1) + ('[[%s|%s]]' % (SK[name.lower()], name) if name.lower() in SK else m.group(2))

    lines = []
    for ln in text.split('\n'):
        ln = cell0(ln)
        ln = re.sub(r'^\[icons:(.+)\]$', icons, ln)
        ln = re.sub(r'^(###\s+(?:\{icon: [^}]+\}\s*)?)([^\[{]+)$', head, ln)
        lines.append(ln)
    text = '\n'.join(lines)
    return re.sub(r'\[\[survival-skills\|([^\]]+)\]\]',
                  lambda m: '[[%s|%s]]' % (SK[m.group(1).lower()], m.group(1)) if m.group(1).lower() in SK else m.group(0),
                  text)


HUBS = ['weapons', 'maps', 'crafting', 'store-and-armor', 'survival-skills', 'downs-and-revives', 'loadouts', 'brawl',
        'clans-and-supplies', 'missions-and-events', 'supply-raid', 'interrogation']
cur = {p['slug']: p for p in run('admin')['pages']}
for slug in HUBS:
    p = copy.deepcopy(cur[slug])
    p.pop('tr', None)
    p.pop('updated', None)
    for s in p['sections']:
        s['text'] = hub(slug, s['text'])
    if p['sections'] != cur[slug]['sections']:
        fails += not save(p, slug)
        print('     %s: hub links added' % slug)
os.remove(body)
a = run('admin')
print('pages', len(a['pages']), 'public', a.get('public'), 'langs', [l['code'] for l in a.get('langs', [])], 'fails', fails)
sys.exit(1 if fails else 0)
