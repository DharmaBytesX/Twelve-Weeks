# Twelve Weeks wiki

A player wiki served by the website (t2r-web) at `twelve-weeks.com/wiki.html`. It starts **hidden**: players get
"The wiki is not open yet". Web admins see and edit every page, either on the website (logged in with Steam) or
from the admin site's **WIKI** tab.

## Pieces

| Piece | Where | What |
|---|---|---|
| Reader | `site/wiki.html`, `site/wiki.js`, `site/wiki.css` | Sidebar by group, search, infobox, contents box, categories, "Last updated". Not linked from the site menu. `noindex`. |
| Editor | `site/wiki-admin.js` | Loaded only when `/api/me` says admin. New page from a preset, edit, delete, picture picker, live preview, open/hide the wiki. |
| Pictures | `site/assets/wiki/` | weapons, skills, supplies, loot, maps, scenes, factions, clan, ui (from the launcher's own icon set). |
| Server | `tools/web-rs` (GitHub repo, branch `wiki-web-1127`) `src/wiki.rs` | `GET /api/wiki`, `GET/POST /api/admin/wiki`. |
| Admin site | `tools/admin_site/static` (branch `wiki-admin-1127`) | WIKI tab = the website's wiki page in a frame (like PATCH NOTES). |
| Start pages | `tools/wiki/seed-wiki.json` (`make_seed.py`) | Front page, Supply Raid, Vintage Rifle, Clans and supplies. |

## Server API (t2r-web)

- Pages live in one file: `--wiki PATH`, default `<db dir>/wiki.json` = `{"public": false, "pages": [...]}`. A missing file = an empty, hidden wiki.
- `GET /api/wiki`: `404 {"error": "the wiki is not open yet"}` while `public` is false. When public: every page not marked hidden, `Cache-Control: public, max-age=60`.
- `GET /api/admin/wiki` (Steam id in `web-admins.txt`): all pages, `public`, `csrf`, and the picture list under `site/assets/wiki`. `no-store`.
- `POST /api/admin/wiki` (same origin + `X-CSRF` checks as the news editor), JSON body:
  - `{"action": "save", "old": "<old address or empty>", "page": {...}}`
  - `{"action": "delete", "slug": "..."}`
  - `{"action": "public", "value": true | false}`
- Every write: validated (address `a-z0-9-`, lengths, pictures only `assets/...` without `..`), a copy to `<db dir>/wiki-backups/` (last 50 kept), then an atomic write. Each change is logged in `web-admin.log` with the admin's Steam id.

## Page format

```json
{"slug": "vintage-rifle", "title": "Vintage Rifle", "category": "Weapons", "preset": "weapon",
 "lead": "intro text", "hidden": false, "home": false, "cats": ["Weapons"],
 "infobox": {"title": "...", "gold": true, "image": "assets/wiki/weapons/...", "caption": "...",
             "bands": [{"name": "General information", "rows": [{"k": "Slot", "v": "Large firearm"}]}]},
 "sections": [{"h": "Overview", "text": "markup"}], "updated": 1795700000}
```

Text markup (the editor shows the same list):

- Blank line = new paragraph. `### Sub heading`, `- list item`, `> quote`.
- Tables: lines like `| Level | Parts |`; the first line is the header.
- `**bold**`, `*italic*`, `[[page-address]]`, `[[page-address|text]]` (links to missing pages show red).
- `{TODO}` or `{TODO: what is missing}` for values nobody checked yet. Numbers come from the game data, never guesses.
- `{icon: assets/wiki/...}` small picture in a line, `{bar: 7}` 10-step stat bar, `{small: grey note}`.
- `[img: assets/wiki/... | caption | left/right/center]` picture on its own line.
- `[icons: assets/wiki/a.png = Label, assets/wiki/b.png = Label]` row of icon tiles.

Presets in the editor: Weapon, Game mode, Survival skill, Map, Clan / progression, Plain article.
New pages start as **hidden pages**: untick "Hidden page" when a page is ready.

## Languages and translators

- `wiki.json` gets `"langs": [{"code": "pl", "name": "Polski", "ui": {"search": "Szukaj", "cat:Weapons": "Bronie"}}]`.
  English is the base and never a language entry. `ui` replaces the reader's words (keys = `EN` in `wiki.js`,
  `cat:<group>` = a sidebar group); an empty word shows the English one.
- A translation lives in the page: `page.tr.pl = {title, lead, infobox: {title, caption, bands: [{name, rows: [{k, v}]}]},
  sections: [{h, text}], updated, base}`. Text only: pictures, gold bars, address, groups and flags come from the
  English page. Sections, bands and rows line up with the English ones **by position**; an empty field shows the
  English text. `base` = the English page's `updated` at the time; a newer English page shows readers
  "The English page changed after this translation" with a link to the English page.
- Readers: a Language picker in the sidebar (only when a language exists), `?lang=pl` in links, the choice kept in the
  browser, first visit follows the browser's language. Untranslated pages show the English text with a note.
- Translators: `<db dir>/wiki-translators.txt`, one line per person: `<steam id> <lang> [<lang>...]  # name`
  (re-read on change, no restart). They log in with Steam on the website, open the wiki and get a
  **Translate this page** button and **Language settings** (their language's name and interface words). They can
  read hidden pages and the closed wiki, but cannot edit English pages, delete, add other languages or open the wiki.
  Web admins can do everything, including adding / removing languages (**Languages** button).
- API: `POST /api/admin/wiki` new actions `{"action": "lang", "lang": {code, name, ui}}`, `{"action": "lang_delete", "code"}`
  (admins), `{"action": "translate", "slug", "lang", "tr": {...} | null}`. Saving an English page keeps its
  translations (also on a new address). `/api/me` returns `"translator": ["pl"]`.

## Deploy plan (not done; needs the user's go)

On fra1 nothing runs extra: no build, no test there. The binary is built on Windows with
`cargo zigbuild --release --locked --target x86_64-unknown-linux-musl` (Linux, static).

1. Back up the live `bin/t2r-web`, put the new one in its place.
2. Copy `wiki.html`, `wiki.js`, `wiki.css`, `wiki-admin.js` and the `assets/wiki/` folder into the folder the t2r-web unit passes as `--site`. No existing site file changes.
3. Copy `seed-wiki.json` to `<db dir>/wiki.json` **only if that file does not exist**.
4. Restart only `t2r-web`. Check: `curl -s localhost:7020/api/wiki` = 404 "not open yet"; `/wiki.html` = 200.
5. Admin site: `admin.js` + `index.html` from `wiki-admin-1127` (script tags `?v=1127w`). Static files only.
6. Admins who will edit: their Steam ids in the website's `web-admins.txt` (same list as the website news editor).

Cloudflare: `wiki.html`, `wiki.js`, `wiki.css` are `no-cache` with `?v=` stamps from the file time (t2r-web rewrites them),
`assets/wiki/*` are `max-age=86400`, the admin API is `no-store`, `/api/wiki` is `max-age=60` once public.
A replaced picture keeps its old copy in Cloudflare for up to a day: give a changed picture a new file name.

Rollback: the old `bin/t2r-web` back + restart. The new site files can stay (no menu link), or be removed.

Opening the wiki to players later: the "Open to players" button in the editor, then a WIKI link in `site/common.js` (menu) and
`sitemap.xml`, and removing `noindex` from `wiki.html`.

## Content fill

`pages_1130/` writes the player pages from the game data of build 201 (values checked in the client, server and
launcher sources; anything not proven is a `{TODO}`; changes that are only in build 202 are marked "coming in 202").

- One file per group: `home.py`, `modes.py` (Supply Raid, Interrogation, downs and revives, maps, finding a match),
  `brawl.py` (melee), `weapons.py` (weapons, store and armor, crafting), `progression.py` (survival skills, loadouts,
  ranks and leaderboard, achievements, customization; tables in `data_1130.py`), `clans.py` (clans and supplies,
  missions, events, boosters, perks), `community.py` (chat and voice, rules and reports, install, known issues).
- `fill.py <live wiki.json> <out wiki.json>` saves every page through the real `wiki.rs` (the Windows `wikitest`
  harness), exactly like the editor: same validation, translations kept. The admins' weapon drafts only get their
  `{TODO}` / `{bar: 0}` infobox values filled. Table rows get `[[slug|Title]]` turned into `[[slug]]`, because the
  reader splits table cells on `|` before it reads links.
- Round 2 (11-30, page layout after the 2013 Factions fan wiki, own words): `items.py` adds a page per skill (32),
  per map (13), per bought weapon (7), per item (molotov, nail/smoke/placed bomb, health kit, shiv, armor, supply box,
  parts, supplies), the two factions and two mechanics pages (marking and radar, movement and health). `fill.py` then
  fills the admins' weapon drafts only where a section is still the template (`{TODO}` cells: damage, upgrade rows
  with magazine / shot time / reload / starting ammo, similar weapons, tips) and links the hub pages (first table
  cell, `[icons:]` labels, skill headings) to the new pages.
- `content/wiki-1130.json` = the file installed on fra1 12-01 00:38 CET (108 pages, build 203 wording: no "coming in 202" notes, 202 numbers as the live ones, Combat Rifle page; still hidden).
  is `data/wiki-backups/wiki-20261130-033934-000.json` and `staging/wiki-before-fandom-1130.json` on fra1; the first
  fill (02:40, 40 pages) was `wiki-20261130-024026-000.json` / `staging/wiki-before-fill-1130.json`.
