"""Material id index for the level editor (resources/material-paks.tsv).

A level pak can store the "MATERIAL MISSING" placeholder (shared/utilities/rainbow) for a submesh and keep the real
material's StringId64 (FNV-1a 64 of "path:default") at submesh +0xB0. The game finds that material in another loaded pak.
The editor resolves the ids it cannot find in the open map's paks with this table: id -> up to 4 level paks (smallest first) that
name the material, so it can read that pak's materials.

  python material_index.py <level pak dir> <out tsv>
Lines: <id hex16>\t<pak file name>\t<material name>"""
import os
import re
import sys

PAT = re.compile(rb'([a-z0-9_./-]{3,200}:default),[0-9a-f]{8}-[0-9a-f]{4}-')


def fnv(s):
    h = 0xcbf29ce484222325
    for b in s:
        h = ((h ^ b) * 0x100000001b3) & 0xFFFFFFFFFFFFFFFF
    return h


def main():
    src, out = sys.argv[1], sys.argv[2]
    paks = [f for f in os.listdir(src) if f.endswith('.pak') and not f.endswith('-phys.pak')]
    paks.sort(key=lambda f: os.path.getsize(os.path.join(src, f)))
    best = {}
    for i, f in enumerate(paks):
        d = open(os.path.join(src, f), 'rb').read()
        for m in PAT.finditer(d):
            name = m.group(1)
            h = fnv(name)
            e = best.setdefault(h, ([], name.decode()))
            if len(e[0]) < 4 and f not in e[0]:
                e[0].append(f)
        if i % 50 == 0:
            print(i, len(paks), f, len(best), flush=True)
    with open(out, 'w', encoding='utf8', newline='\n') as o:
        for h, (fs, n) in sorted(best.items(), key=lambda kv: kv[1][1]):
            o.write('%016x\t%s\t%s\n' % (h, ','.join(fs), n))
    print('materials', len(best))




def add_archives(tsv, game, tools_dir):
    """Appends <psarc>\t<path in psarc> to each line (pak68/<pak> in world-*.psarc / sp-common.psarc), so the editor can read a pak
    from the game install when the repo level cache is not there.  python material_index.py --archives <tsv> <game dir> <repo tools dir>"""
    import glob
    sys.path.insert(0, tools_dir)
    import dsar_list
    main_dir = os.path.join(game, 'build', 'pc', 'main')
    arcs = sorted(glob.glob(os.path.join(main_dir, 'world-*.psarc'))) + [os.path.join(main_dir, 'sp-common.psarc')]
    where = {}
    for a in arcs:
        if not os.path.exists(a):
            continue
        d, ent, bs, bsz = dsar_list.open_files(a)
        for p in ent:
            if p.startswith('pak68/') and p.endswith('.pak'):
                where.setdefault(p[6:], (os.path.basename(a), p))
    lines = open(tsv, encoding='utf8').read().splitlines()
    out, miss = [], 0
    for ln in lines:
        c = ln.split('\t')[:3]
        ws = [where.get(p) for p in c[1].split(',')]
        miss += all(w is None for w in ws)
        out.append('\t'.join(c + [','.join(w[0] if w else '' for w in ws), ','.join(w[1] if w else '' for w in ws)]))
    open(tsv, 'w', encoding='utf8', newline='\n').write('\n'.join(out) + '\n')
    print('archive paths added; materials whose pak is not in the archives:', miss)


def scan_archives(tsv, game, tools_dir, src=''):
    """Adds the materials of level paks that only exist inside the game archives (about 15 minutes, reads only).
    python material_index.py --scan <tsv> <game dir> <repo tools dir> [level pak dir already indexed]"""
    import glob
    sys.path.insert(0, tools_dir)
    import dsar_list
    main_dir = os.path.join(game, 'build', 'pc', 'main')
    have = {int(ln.split('\t')[0], 16) for ln in open(tsv, encoding='utf8') if ln.strip()}
    done = set(os.listdir(src)) if src else set()
    skip = re.compile(r'-phys\.pak$|-ingame\.pak$|-audio\.pak$|-script\.pak$|-col\.pak$|^part-')
    found = {}
    for a in [os.path.join(main_dir, 'common.psarc')] + sorted(glob.glob(os.path.join(main_dir, 'world-*.psarc'))) + [os.path.join(main_dir, 'sp-common.psarc')]:
        if not os.path.exists(a):
            continue
        d, ent, bs, bsz = dsar_list.open_files(a)
        for p in list(ent):
            b = os.path.basename(p)
            if not p.startswith('pak68/') or not p.endswith('.pak') or b in done or skip.search(b):
                continue
            done.add(b)
            x = dsar_list.extract(d, ent, bs, bsz, p)
            for name in set(PAT.findall(x)):
                if fnv(name) not in have:
                    found.setdefault(name.decode(), []).append((len(x), os.path.basename(a), p))
        print(os.path.basename(a), len(found), flush=True)
    with open(tsv, 'a', encoding='utf8', newline='\n') as o:
        for n, w in sorted(found.items()):
            w = sorted(w)[:4]
            o.write('\t'.join(('%016x' % fnv(n.encode()), ','.join(os.path.basename(x[2]) for x in w), n, ','.join(x[1] for x in w), ','.join(x[2] for x in w))) + '\n')
    print('materials added', len(found))


if __name__ == '__main__':
    if sys.argv[1] == '--scan':
        scan_archives(*sys.argv[2:6])
    elif sys.argv[1] == '--archives':
        add_archives(sys.argv[2], sys.argv[3], sys.argv[4])
    else:
        main()
