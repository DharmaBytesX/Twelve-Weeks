"""Builds tools/wiki/dist/twelve-weeks-wiki-<tag>.zip: everything the wiki needs on the server and for the admins.

  README.md                 what goes where, the page markup, the deploy plan
  site/                     wiki.html, wiki.js, wiki.css, wiki-admin.js, assets/wiki/** (every picture the editor can pick)
  data/wiki.json            the start pages (only for a server that has no wiki.json yet)
  bin/t2r-web               the website server with the wiki API (Linux build, optional: --bin)
  admin_site/static/        admin.js + index.html with the WIKI tab (optional: --admin DIR)

Run from the repo root: python tools/wiki/make_pack.py [--tag 1127] [--bin PATH] [--admin DIR]"""
import argparse
import os
import zipfile

ap = argparse.ArgumentParser()
ap.add_argument('--tag', default='1127')
ap.add_argument('--bin', default='')
ap.add_argument('--admin', default='')
a = ap.parse_args()

root = 'twelve-weeks-wiki-%s/' % a.tag
out = os.path.join('tools', 'wiki', 'dist', 'twelve-weeks-wiki-%s.zip' % a.tag)
os.makedirs(os.path.dirname(out), exist_ok=True)
n = 0
with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
    z.write('tools/wiki/README.md', root + 'README.md')
    for f in ('wiki.html', 'wiki.js', 'wiki.css', 'wiki-admin.js'):
        z.write('site/' + f, root + 'site/' + f)
    for dp, _, fs in os.walk(os.path.join('site', 'assets', 'wiki')):
        for f in sorted(fs):
            p = os.path.join(dp, f)
            z.write(p, root + p.replace(os.sep, '/'))
            n += 1
    z.write('tools/wiki/seed-wiki.json', root + 'data/wiki.json')
    if a.bin:
        z.write(a.bin, root + 'bin/t2r-web')
    if a.admin:
        for f in ('admin.js', 'index.html'):
            z.write(os.path.join(a.admin, f), root + 'admin_site/static/' + f)
print(out, n, 'pictures', os.path.getsize(out) // 1024, 'KB')
