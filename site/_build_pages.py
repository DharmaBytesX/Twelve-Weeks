"""Writes the sub pages of the site from one shared head/shell (run: python site/_build_pages.py). Edit the page bodies here."""
import os

HERE = os.path.dirname(os.path.abspath(__file__))
HEAD = """<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{title}</title>
<meta name="description" content="{desc}">
<meta name="theme-color" content="#c3a566">
<meta property="og:type" content="website">
<meta property="og:site_name" content="Twelve Weeks">
<meta property="og:title" content="{title}">
<meta property="og:description" content="{desc}">
<meta property="og:url" content="{url}">
<meta property="og:image" content="https://twelve-weeks.com/assets/og.jpg">
<meta property="og:image:width" content="1200">
<meta property="og:image:height" content="630">
<meta property="og:image:alt" content="Twelve Weeks">
<meta name="twitter:card" content="summary_large_image">
<meta name="twitter:image" content="https://twelve-weeks.com/assets/og.jpg">
<link rel="icon" href="assets/icon-12.png"><link rel="apple-touch-icon" href="assets/apple-touch-icon.png">
<link rel="preconnect" href="https://fonts.googleapis.com">
<link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
<link href="https://fonts.googleapis.com/css2?family=Anton&family=Archivo+Narrow:wght@400;500;600;700&display=swap" rel="stylesheet">
<link rel="stylesheet" href="style.css">
</head>
<body data-page="{page}">
<main class="page">
{body}
</main>
<script src="common.js"></script>
<script>
{script}
</script>
</body>
</html>
"""

PAGES = {}

PAGES["news.html"] = dict(
    title="News - Twelve Weeks", desc="Every Twelve Weeks update, patch notes and fixes.", page="news",
    body="""<h1 class="title">News</h1>
<p class="sub">Every update and hotfix, the same notes the launcher shows.</p>
<div class="tabs" id="tabs"><button data-t="all">All</button><button data-t="big">Big updates</button><button data-t="small">Patches and hotfixes</button></div>
<div id="news-list" class="news"><p class="empty">Loading news...</p></div>""",
    script="""let ITEMS = [], CUR = 'all';
function show(t) {
  CUR = t;
  history.replaceState(null, '', t === 'all' ? location.pathname : '?t=' + t);
  document.querySelectorAll('#tabs button').forEach((b) => b.classList.toggle('on', b.dataset.t === t));
  const list = ITEMS.filter((n) => t === 'all' || (t === 'big') === (newsType(n) === 'big'));
  document.getElementById('news-list').innerHTML = list.length ? list.map((n, i) => newsCard(n, i === 0)).join('') : '<p class="empty">Nothing here yet.</p>';
  if (typeof NewsAdmin !== 'undefined') NewsAdmin.decorate();
}
document.getElementById('tabs').addEventListener('click', (e) => { const b = e.target.closest('button'); if (b) show(b.dataset.t); });
api('/api/news').then((items) => {
  ITEMS = items;
  const t0 = new URLSearchParams(location.search).get('t');
  show(['big', 'small'].includes(t0) ? t0 : 'all');
  // admins (Steam session on the allowlist) get the news editor: Edit / Delete / New on the cards
  api('/api/me').then((me) => {
    if (!me.admin) return;
    const sc = document.createElement('script');
    sc.src = 'news-admin.js';
    sc.onload = () => NewsAdmin.start({ setItems: (it) => { ITEMS = it; }, show, cur: () => CUR });
    document.head.append(sc);
  }).catch(() => {});
}).catch(() => { document.getElementById('news-list').innerHTML = '<p class="empty">News could not be loaded right now.</p>'; });""")

PAGES["leaderboards.html"] = dict(
    title="Leaderboards - Twelve Weeks", desc="Global Twelve Weeks leaderboards: Elo rating, K/D and wins.", page="leaderboards",
    body="""<h1 class="title">Leaderboards</h1>
<p class="sub">Top 50 survivors across every match on the official server.</p>
<div class="tabs" id="tabs"><button data-by="elo">Elo</button><button data-by="kd">K/D</button><button data-by="wins">Wins</button></div>
<p class="note" id="note"></p>
<div class="wide"><table class="lb"><thead><tr><th>#</th><th>Player</th><th>Elo</th><th>K/D</th><th>Wins</th><th class="opt">Losses</th><th>Win rate</th><th class="opt">Matches</th></tr></thead><tbody id="rows"><tr><td colspan="8" class="empty">Loading...</td></tr></tbody></table></div>""",
    script="""const COL = { elo: 2, kd: 3, wins: 4 };
const fac = (f) => f ? `<span class="fac ${f === 'WLF' ? 'wlf' : 'sera'}">${f === 'WLF' ? 'WLF' : 'SERA'}</span>` : '';
const td = (v, cls) => `<td${cls ? ` class="${cls}"` : ''}>${v}</td>`;
async function show(by) {
  history.replaceState(null, '', '?by=' + by);
  document.querySelectorAll('#tabs button').forEach((b) => b.classList.toggle('on', b.dataset.by === by));
  const rows = document.getElementById('rows');
  try {
    const d = await api('/api/leaderboard?by=' + by);
    const kdOn = d.statsTracked !== false;          // an older live daemon books no kills: no K/D tab or column until it does
    document.querySelector('#tabs [data-by="kd"]').hidden = !kdOn;
    document.querySelectorAll('table.lb th')[3].hidden = !kdOn;
    if (!kdOn && by === 'kd') return show('elo');
    document.getElementById('note').textContent = by === 'kd' ? `Kills per death, counted from 12 November 2026. Players with at least ${d.minMatches} tracked matches.` : by === 'elo' ? `Team Elo: beating a stronger team gains more, and a rating from few matches counts for less until more matches back it up. Players with at least ${d.minMatches} matches.` : '';
    const c = (i, v, opt) => td(v, [opt ? 'opt' : '', COL[by] === i ? 'sort' : ''].filter(Boolean).join(' '));
    rows.innerHTML = d.rows.length ? d.rows.map((p) => '<tr>' + td(p.rank, 'rank') +
      td(`<a href="/player.html?id=${esc(p.id)}">${esc(p.name)}</a>${fac(p.faction)}`) +
      c(2, p.elo) + (kdOn ? c(3, p.kd.toFixed(2)) : '') + c(4, p.wins) + c(5, p.losses, 1) + c(6, p.winRate + '%') + c(7, p.matches, 1) + '</tr>').join('')
      : '<tr><td colspan="8" class="empty">Nobody on this board yet.</td></tr>';
  } catch (e) { rows.innerHTML = '<tr><td colspan="8" class="empty">Leaderboards could not be loaded right now.</td></tr>'; }
}
document.getElementById('tabs').addEventListener('click', (e) => { const b = e.target.closest('button'); if (b) show(b.dataset.by); });
const by0 = new URLSearchParams(location.search).get('by');
show(['elo', 'kd', 'wins'].includes(by0) ? by0 : 'elo');""")

PAGES["players.html"] = dict(
    title="Players - Twelve Weeks", desc="Look up any Twelve Weeks player: stats, faction and clan.", page="players",
    body="""<h1 class="title">Player lookup</h1>
<p class="sub">Search by in-game name to see stats and clan progress.</p>
<form class="search" id="f" autocomplete="off"><input id="q" type="search" placeholder="Player name" aria-label="Player name" maxlength="32"><button class="btn main" type="submit">Search</button></form>
<div class="results" id="res"></div>""",
    script="""const res = document.getElementById('res'), q = document.getElementById('q');
let t = 0;
async function run() {
  const s = q.value.trim();
  history.replaceState(null, '', s ? '?q=' + encodeURIComponent(s) : location.pathname);
  if (s.length < 2) { res.innerHTML = '<p class="empty">Type at least 2 letters.</p>'; return; }
  try {
    const hits = await api('/api/players?q=' + encodeURIComponent(s));
    res.innerHTML = hits.length ? hits.map((p) => `<a class="prow" href="/player.html?id=${esc(p.id)}"><b>${esc(p.name)}</b><span>${p.wins} wins / ${p.matches} matches / ${p.winRate}% win rate</span><span>${p.faction ? esc(p.faction) : 'No clan yet'}</span><span>Last seen ${esc(p.lastSeen)}</span></a>`).join('') : '<p class="empty">No player with that name.</p>';
  } catch (e) { res.innerHTML = '<p class="empty">Search is not available right now.</p>'; }
}
q.addEventListener('input', () => { clearTimeout(t); t = setTimeout(run, 250); });
document.getElementById('f').addEventListener('submit', (e) => { e.preventDefault(); run(); });
q.value = new URLSearchParams(location.search).get('q') || '';
if (q.value) run(); else q.focus();""")

PAGES["player.html"] = dict(
    title="Player - Twelve Weeks", desc="Twelve Weeks player profile: rank, stats, favourite weapon and clan.", page="me",
    body="""<div id="p"><p class="empty">Loading...</p></div>""",
    script="""const id = new URLSearchParams(location.search).get('id') || '';
const stat = (v, k) => `<div class="stat"><div class="v">${v}</div><div class="k">${k}</div></div>`;
const kv = (k, v) => `<div><div class="k">${k}</div><div class="v">${v}</div></div>`;
const facKey = (f) => f === 'WLF' ? 'wlf' : f === 'SERAPHITES' ? 'sera' : '';
const facName = (f) => f === 'WLF' ? 'WLF' : f === 'SERAPHITES' ? 'Seraphites' : '';
function clanHtml(c, fac) {
  const fk = facKey(fac);
  const head = (t) => `<h2>${fk ? `<i class="fi ${fk}"></i>` : ''}${t}</h2>`;
  if (!c || !c.hasClan) return `<div class="clan ${fk}"><div class="bgimg"></div>${head('No clan yet')}<p class="cl">This survivor has not started a twelve-week run.</p></div>`;
  const st = { alive: 'Alive', dead: 'Fallen', won: 'Survived all twelve weeks' }[c.status] || c.status;
  const n = Math.max(1, c.size);
  const pct = Math.min(100, Math.round(100 * c.daysDone / (c.daysTotal || 83)));
  let h = `<div class="clan ${fk}"><div class="bgimg"></div>${head(esc(c.factionName || facName(fac) || 'Clan'))}<p class="cl">${st}${c.status === 'alive' ? ` / week ${c.week} of ${c.weeks}, day ${c.dayOfWeek}` : ''}</p>`;
  h += `<div class="legend"><span><b>${c.size}</b> survivors</span><span><b>${c.healthy}</b> healthy</span><span><b>${c.hungry}</b> hungry</span><span><b>${c.sick}</b> sick</span></div>`;
  h += `<div class="bar2"><i class="h" style="width:${100 * c.healthy / n}%"></i><i class="u" style="width:${100 * c.hungry / n}%"></i><i class="s" style="width:${100 * c.sick / n}%"></i></div>`;
  h += '<div class="cgrid">';
  h += kv('Run progress', `${c.daysDone} / ${c.daysTotal} days<div class="progress"><i style="width:${pct}%"></i></div>`);
  h += kv('Largest clan', c.maxSize) + kv('Weeks survived (all runs)', c.weeksTotal) + kv('Runs won / lost', `${c.runsWon} / ${c.runsLost}`);
  if (c.mission) h += kv('Mission', `${esc(c.mission.name)} (${c.mission.daysLeft} day${c.mission.daysLeft === 1 ? '' : 's'} left)`);
  if (c.event) h += kv('Event', `${esc(c.event.name)}, day ${c.event.dayOfEvent} of ${c.event.length}`);
  return h + '</div></div>';
}
const RANKN = ['Fresh', 'Rookie', 'Scrapper', 'Survivor', 'Blooded', 'Seasoned', 'Veteran', 'Hunter', 'Hardened', 'Ghost'];
(id ? api('/api/player?id=' + encodeURIComponent(id)) : Promise.reject(new Error('no id'))).then((p) => {
  document.title = p.name + ' - Twelve Weeks';
  const fk = facKey(p.faction), r = p.rank, c = p.career || {};
  const lp = r.alive ? Math.max(0, Math.min(100, Math.round(100 * r.day / Math.max(1, r.runDays)))) : 0;
  let h = `<div class="pro"><div class="face ${fk}"><img src="${esc(p.portrait)}" alt="" onerror="this.style.visibility='hidden'"><div class="tier">${esc(r.title)}</div></div><div>`;
  h += `<h1 class="title">${esc(p.name)}</h1><div class="chips"><span class="chip rank">Rank <b>${r.level}</b> / ${r.max}</span><span class="chip rank">Weeks <b>${r.weeks}</b></span><span class="chip rank">Elo <b>${p.elo}</b></span>`;
  if (fk) h += `<span class="chip ${fk}"><i class="fi ${fk}"></i>${facName(p.faction)}</span>`;
  h += `<span class="chip">${esc(r.title)}</span></div>`;
  const left = r.alive ? `Run day ${r.day} / ${r.runDays}` : 'No run in progress';
  const right = r.next == null ? 'Top rank' : `Rank ${r.next} at the end of ${r.alive ? 'this' : 'a'} run`;
  h += `<div class="lvl"><div class="row"><span>${left}</span><span>${right}</span></div><div class="progress"><i style="width:${lp}%"></i></div><div class="xphint">Same rank as in the game: every finished 12-week run is one rank up. ${r.runs} run${r.runs === 1 ? '' : 's'} finished, ${r.weeks} week${r.weeks === 1 ? '' : 's'} survived in total.</div></div>`;
  h += `<div class="meta2">Last seen ${esc(p.lastSeen || 'never')}${p.steamProfile ? ` / <a href="${esc(p.steamProfile)}" target="_blank" rel="noopener">Steam profile</a>` : ''}</div></div></div>`;
  h += '<h3 class="sec2">Record</h3><div class="stats">' + stat(p.matches, 'Matches') + stat(p.wins, 'Wins') + stat(p.losses, 'Losses') + stat(p.winRate + '%', 'Win rate') + stat(p.weeks, 'Weeks survived') + '</div>';
  if (p.statsTracked === false) h += '<h3 class="sec2">Combat</h3><p class="note2">Kills, K/D, headshots and favourite weapon start counting with the next game update.</p>';
  else {
  h += '<h3 class="sec2">Combat</h3><div class="stats sm">' + stat(c.kills || 0, 'Kills') + stat(c.kd != null ? c.kd.toFixed(2) : '0.00', 'K/D') + stat(c.downs || 0, 'Times downed') +
    stat(c.headshots || 0, 'Headshots') + stat(c.execs || 0, 'Executions') + stat(c.revives || 0, 'Revives') + stat(c.streak || 0, 'Best streak') + '</div>';
  if ((c.tracked || 0) < p.matches) h += `<p class="note2">Combat stats count from 12 November 2026 (${c.tracked || 0} of ${p.matches} matches).</p>`;
  const w = p.favWeapon;
  h += '<h3 class="sec2">Favourite weapon</h3>' + (w ? `<div class="fav"><div class="ic"><img src="/assets/weapons/${esc(w.key)}.png" alt=""></div><div><div class="v">${esc(w.name)}</div><div class="k">Most downs in ${w.matches} match${w.matches === 1 ? '' : 'es'}</div></div></div>`
    : '<div class="fav"><div><div class="v">Not yet known</div><div class="k">Shows up after a few matches.</div></div></div>');
  }
  h += '<h3 class="sec2">Clan</h3>' + clanHtml(p.clan, p.faction);
  document.getElementById('p').innerHTML = h;
}).catch(() => {
  document.getElementById('p').innerHTML = '<h1 class="title">Not found</h1><p class="sub">No player with this id. If you just logged in, play a match first and your stats will show up here.</p><a class="btn ghost" href="/players.html">Search players</a>';
});""")

PAGES["404.html"] = dict(
    title="Not found - Twelve Weeks", desc="", page="",
    body="""<h1 class="title">Lost in the woods</h1><p class="sub">This page does not exist.</p><a class="btn main" href="/">Back home</a>""",
    script="")

for name, d in PAGES.items():
    with open(os.path.join(HERE, name), "w", encoding="utf-8", newline="\n") as fh:
        out = HEAD.replace("{url}", "https://twelve-weeks.com/" + name)
        for k in ("title", "desc", "page", "body", "script"):
            out = out.replace("{" + k + "}", d[k])
        fh.write(out)
print("wrote", ", ".join(PAGES))
