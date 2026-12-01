// Twelve Weeks wiki reader. Pages come from /api/wiki (only while the wiki is public) or, for web admins and wiki
// translators, from /api/admin/wiki through wiki-admin.js, which reuses Wiki.render* for its live preview.
// Page text markup (also shown in the editor's help):
//   blank line = new paragraph   ### Sub heading   - list item   > quote   | a | b | table rows (first row = header)
//   [img: assets/wiki/x.png | caption | left/right/center]   [icons: assets/wiki/a.png = Label, assets/wiki/b.png = Label]
//   **bold**  *italic*  [[page-address]]  [[page-address|text]]  {TODO}  {TODO: what is missing}
//   {icon: assets/wiki/x.png}  {bar: 7}  {small: grey text}
// Languages: the file's "langs" = [{code, name, ui}]; page.tr[code] holds a translation (text only, lined up with the
// English sections / infobox rows by position; an empty field shows the English text). ?lang=pl picks one, the choice
// is remembered in this browser. English is the base and always there.
const Wiki = (() => {
  const CAT_ORDER = ['Start', 'Game modes', 'Weapons', 'Survival skills', 'Maps', 'Progression'];
  // interface words; a language's "ui" map replaces them (key "cat:Weapons" = a sidebar group's name)
  const EN = {
    wiki: 'Wiki', search: 'Search the wiki', nomatch: 'No pages match.', contents: 'Contents', categories: 'Categories:',
    updated: 'Last updated', other: 'Other', category: 'Category', page: 'page', pages: 'pages', nopages: 'No pages yet.',
    catempty: 'No pages in this category yet.', notfound: 'Not found', nopage: 'There is no page here yet.',
    closed: 'The wiki is not open yet. Check back soon.', language: 'Language',
    untranslated: 'This page is not translated yet. You are reading the English page.',
    behind: 'The English page changed after this translation. Some parts may be out of date.',
    english: 'Read in English',
  };
  const UI_KEYS = Object.keys(EN);
  const S = { raw: [], pages: [], langs: [], lang: 'en', admin: false, translator: [], publicOn: false };
  const qs = new URLSearchParams(location.search);
  const embedQ = qs.get('embed') === '1' ? '&embed=1' : '';

  const pathOk = (p) => typeof p === 'string' && /^assets\/[A-Za-z0-9_\-./]+$/.test(p) && !p.includes('..');
  const slugOk = (s) => /^[a-z0-9-]{1,60}$/.test(s || '');
  const langQ = () => (S.lang !== 'en' ? '&lang=' + S.lang : '');
  const href = (q) => 'wiki.html?' + q + langQ() + embedQ;
  const pageHref = (slug) => href('p=' + encodeURIComponent(slug));
  const catHref = (c) => href('c=' + encodeURIComponent(c));
  const bySlug = (slug) => S.pages.find((p) => p.slug === slug);
  const rawBySlug = (slug) => S.raw.find((p) => p.slug === slug);
  const homePage = () => S.pages.find((p) => p.home) || bySlug('home');
  const langOf = (code) => S.langs.find((l) => l.code === code);
  const t = (k) => { const l = langOf(S.lang); return (l && l.ui && l.ui[k]) || EN[k] || k; };
  const tc = (c) => { const l = langOf(S.lang); return (l && l.ui && l.ui['cat:' + c]) || c; };
  const date = (ts) => {
    if (!ts) return '';
    try { return new Date(ts * 1000).toLocaleDateString(S.lang === 'en' ? 'en-GB' : S.lang, { day: 'numeric', month: 'long', year: 'numeric' }); } catch (e) { return new Date(ts * 1000).toDateString(); }
  };
  const anchor = (s) => String(s).toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '') || 'section';
  const store = (k, v) => { try { if (v == null) localStorage.removeItem(k); else localStorage.setItem(k, v); } catch (e) { /* private window */ } };
  const stored = (k) => { try { return localStorage.getItem(k); } catch (e) { return null; } };

  // ---- languages
  const pick = (a, b) => (typeof a === 'string' && a.trim() ? a : b);
  // the page as shown in language `lang`: English page + the translation's non-empty text on top, by position
  function localize(p, lang) {
    const tr = lang !== 'en' && p.tr && p.tr[lang];
    if (!tr) return Object.assign({}, p, { _lang: 'en', _missing: lang !== 'en', _behind: false });
    const out = Object.assign({}, p, { _lang: lang, _missing: false, _behind: (p.updated || 0) > (tr.base || 0) });
    out.title = pick(tr.title, p.title);
    out.lead = pick(tr.lead, p.lead);
    out.sections = (p.sections || []).map((s, i) => { const x = (tr.sections || [])[i] || {}; return { h: pick(x.h, s.h), text: pick(x.text, s.text) }; });
    if (p.infobox) {
      const ti = tr.infobox || {};
      out.infobox = Object.assign({}, p.infobox, {
        title: pick(ti.title, p.infobox.title), caption: pick(ti.caption, p.infobox.caption),
        bands: (p.infobox.bands || []).map((b, bi) => {
          const tb = (ti.bands || [])[bi] || {};
          return { name: pick(tb.name, b.name), rows: (b.rows || []).map((r, ri) => { const x = (tb.rows || [])[ri] || {}; return { k: pick(x.k, r.k), v: pick(x.v, r.v) }; }) };
        }),
      });
    }
    return out;
  }
  function rebuild() {
    if (S.lang !== 'en' && !langOf(S.lang)) S.lang = 'en';
    document.documentElement.lang = S.lang;
    S.pages = S.raw.map((p) => localize(p, S.lang));
  }
  // what language to show: ?lang=, then the one picked before in this browser, then the browser's own language
  function chooseLang() {
    const want = [qs.get('lang'), stored('wiki-lang'), ...(navigator.languages || [navigator.language || ''])]
      .filter(Boolean).map((x) => String(x).toLowerCase());
    for (const w of want) {
      if (w === 'en' || w.startsWith('en-')) return 'en';
      if (langOf(w)) return w;
      const base = w.split('-')[0];
      if (langOf(base)) return base;
    }
    return 'en';
  }
  function setData(d) {
    S.raw = d.pages || [];
    S.langs = (d.langs || []).filter((l) => l && l.code && l.name);
    if (!S.langChosen) { S.lang = chooseLang(); S.langChosen = true; }
    rebuild();
  }
  function setLang(code) {
    S.lang = code === 'en' || langOf(code) ? code : 'en';
    store('wiki-lang', S.lang);
    const u = new URL(location.href);
    if (S.lang === 'en') u.searchParams.delete('lang'); else u.searchParams.set('lang', S.lang);
    history.replaceState(null, '', u);
    rebuild();
    show();
    if (Wiki.afterShow) Wiki.afterShow();
  }

  function bars(n) {
    const v = Math.max(0, Math.min(10, parseInt(n, 10) || 0));
    let h = '<span class="bars" title="' + v + ' / 10">';
    for (let i = 0; i < 10; i++) h += i < v ? '<i class="on"></i>' : '<i></i>';
    return h + '</span>';
  }

  // inline markup on already-escaped text
  function inline(raw) {
    let x = esc(raw);
    x = x.replace(/\{TODO(?::\s*([^}]*))?\}/g, (m, note) => '<span class="todo"' + (note ? ' title="' + note + '"' : '') + '>TODO</span>');
    x = x.replace(/\{bar:\s*(\d+)\s*\}/g, (m, n) => bars(n));
    x = x.replace(/\{small:\s*([^}]*)\}/g, '<small>$1</small>');
    x = x.replace(/\{icon:\s*([^}\s]+)\s*\}/g, (m, p) => pathOk(p) ? '<img class="ic" src="' + p + '" alt="">' : m);
    x = x.replace(/\[\[([a-z0-9-]{1,60})(?:\|([^\]]+))?\]\]/g, (m, slug, label) => {
      const pg = bySlug(slug);
      return '<a class="wl' + (pg ? '' : ' missing') + '" href="' + pageHref(slug) + '">' + (label || (pg ? esc(pg.title) : slug)) + '</a>';
    });
    x = x.replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>').replace(/(^|[^*])\*([^*\s][^*]*)\*/g, '$1<i>$2</i>');
    return x;
  }

  function cells(line) {
    let s = line.trim();
    if (s.startsWith('|')) s = s.slice(1);
    if (s.endsWith('|')) s = s.slice(0, -1);
    // a '|' inside [[page|text]] belongs to the link, not to the table
    const out = [];
    let cur = '';
    let depth = 0;
    for (let i = 0; i < s.length; i++) {
      if (s.startsWith('[[', i) && s.indexOf(']]', i + 2) > 0) { depth++; cur += '[['; i++; continue; }
      if (depth && s.startsWith(']]', i)) { depth--; cur += ']]'; i++; continue; }
      if (s[i] === '|' && !depth) { out.push(cur.trim()); cur = ''; continue; }
      cur += s[i];
    }
    out.push(cur.trim());
    return out;
  }

  // block markup: paragraphs, ### headings, - lists, > quotes, | tables |, [img: ...], [icons: ...]
  function blocks(text) {
    const lines = String(text || '').replace(/\r/g, '').split('\n');
    let out = '', para = [], list = [], table = [], quote = [];
    const flush = () => {
      if (para.length) { out += '<p>' + para.map(inline).join('<br>') + '</p>'; para = []; }
      if (list.length) { out += '<ul>' + list.map((l) => '<li>' + inline(l) + '</li>').join('') + '</ul>'; list = []; }
      if (quote.length) { out += '<blockquote>' + quote.map(inline).join('<br>') + '</blockquote>'; quote = []; }
      if (table.length) {
        const rows = table.filter((r) => !/^\|?\s*:?-{2,}/.test(r.trim()));
        out += '<table class="wtable">' + rows.map((r, i) => '<tr>' + cells(r).map((c) => (i ? '<td>' : '<th>') + inline(c) + (i ? '</td>' : '</th>')).join('') + '</tr>').join('') + '</table>';
        table = [];
      }
    };
    for (const ln of lines) {
      const tl = ln.trim();
      let m;
      if (!tl) { flush(); continue; }
      if (tl.startsWith('|')) { if (!table.length) flush(); table.push(tl); continue; }
      if (table.length) flush();
      if ((m = tl.match(/^###\s+(.*)$/))) { flush(); out += '<h3>' + inline(m[1]) + '</h3>'; continue; }
      if ((m = tl.match(/^[-*]\s+(.*)$/))) { if (para.length || quote.length) flush(); list.push(m[1]); continue; }
      if ((m = tl.match(/^>\s?(.*)$/))) { if (para.length || list.length) flush(); quote.push(m[1]); continue; }
      if ((m = tl.match(/^\[img:\s*([^|\]]+?)\s*(?:\|\s*([^|\]]*?)\s*)?(?:\|\s*(left|right|center)\s*)?\]$/i))) {
        flush();
        if (pathOk(m[1])) {
          const side = (m[3] || 'left').toLowerCase();
          out += '<figure class="wfig' + (side === 'right' ? ' r' : side === 'center' ? ' c' : '') + '"><img src="' + m[1] + '" alt="">' + (m[2] ? '<figcaption>' + inline(m[2]) + '</figcaption>' : '') + '</figure>';
        }
        continue;
      }
      if ((m = tl.match(/^\[icons:\s*(.+)\]$/i))) {
        flush();
        out += '<div class="icons">' + m[1].split(',').map((x) => {
          const [p, label] = x.split('=').map((y) => (y || '').trim());
          return pathOk(p) ? '<div><img src="' + p + '" alt="">' + inline(label || '') + '</div>' : '';
        }).join('') + '</div>';
        continue;
      }
      if (list.length || quote.length) flush();
      para.push(tl);
    }
    flush();
    return out;
  }

  function infobox(b) {
    if (!b) return '';
    let h = '<aside class="infobox">';
    if (b.title) h += '<div class="ihead' + (b.gold ? ' gold' : '') + '">' + esc(b.title) + '</div>';
    if (pathOk(b.image)) h += '<img class="pic' + (/\.png$/i.test(b.image) ? ' icon' : '') + '" src="' + b.image + '" alt="">';
    if (b.caption) h += '<div class="cap">' + inline(b.caption) + '</div>';
    for (const band of b.bands || []) {
      if (band.name) h += '<div class="band">' + esc(band.name) + '</div>';
      const rows = (band.rows || []).filter((r) => r.k || r.v);
      if (rows.length) h += '<table>' + rows.map((r) => '<tr><th>' + esc(r.k) + '</th><td>' + inline(r.v) + '</td></tr>').join('') + '</table>';
    }
    return h + '</aside>';
  }

  // the language note under the title: not translated yet / the English page changed since
  function langNote(p) {
    if (S.lang === 'en' || !S.langs.length) return '';
    if (p._missing) return '<p class="wlangnote">' + esc(t('untranslated')) + '</p>';
    if (p._behind) return '<p class="wlangnote">' + esc(t('behind')) + ' <a href="#" data-lang="en">' + esc(t('english')) + '</a></p>';
    return '';
  }

  function renderPage(p) {
    const secs = (p.sections || []).filter((s) => s.h || s.text);
    const used = {};
    const ids = secs.map((s) => { let a = anchor(s.h); while (used[a]) a += '-2'; used[a] = 1; return a; });
    let h = '<p class="crumb"><a href="' + href('') + '">' + esc(t('wiki')) + '</a>' + (p.category ? ' / <a href="' + catHref(p.category) + '">' + esc(tc(p.category)) + '</a>' : '') + '</p>';
    h += '<h1 class="title">' + esc(p.title || 'Untitled') + '</h1>';
    h += '<p class="updated">' + (p.updated ? esc(t('updated')) + ' ' + date(p.updated) : 'Not saved yet') + (p.category ? ' &middot; ' + esc(tc(p.category)) : '') + (p.hidden ? ' &middot; <span class="todo">HIDDEN PAGE</span>' : '') + '</p>';
    h += langNote(p);
    h += infobox(p.infobox);
    if (p.lead) h += '<div class="lead">' + blocks(p.lead) + '</div>';
    const named = secs.filter((s) => s.h);
    if (named.length >= 3) {
      h += '<nav class="toc"><b>' + esc(t('contents')) + '</b><ol>' + secs.map((s, i) => s.h ? '<li><a href="#' + ids[i] + '">' + esc(s.h) + '</a></li>' : '').join('') + '</ol></nav>';
    }
    secs.forEach((s, i) => {
      h += '<section class="wsec">' + (s.h ? '<h2 id="' + ids[i] + '">' + esc(s.h) + '</h2>' : '') + blocks(s.text) + '</section>';
    });
    if ((p.cats || []).length) h += '<div class="cats">' + esc(t('categories')) + ' ' + p.cats.map((c) => '<a href="' + catHref(c) + '">' + esc(tc(c)) + '</a>').join('') + '</div>';
    else h += '<div class="clear"></div>';
    return h;
  }

  function catsSorted() {
    const set = new Set();
    S.pages.forEach((p) => p.category && set.add(p.category));
    return [...set].sort((a, b) => {
      const ia = CAT_ORDER.indexOf(a), ib = CAT_ORDER.indexOf(b);
      return (ia < 0 ? 99 : ia) - (ib < 0 ? 99 : ib) || a.localeCompare(b);
    });
  }

  function langPicker() {
    if (!S.langs.length) return '';
    const opts = [{ code: 'en', name: 'English' }, ...S.langs];
    return '<label class="wlang"><span>' + esc(t('language')) + '</span><select id="wlang">' +
      opts.map((l) => '<option value="' + esc(l.code) + '"' + (l.code === S.lang ? ' selected' : '') + '>' + esc(l.name) + '</option>').join('') + '</select></label>';
  }

  function renderSide(cur) {
    const home = homePage();
    let h = '<a class="wbrand" href="' + href('') + '">' + esc(t('wiki')) + '</a>' + langPicker();
    h += '<div class="wsearch-box"><input class="wsearch" id="wsearch" type="search" placeholder="' + esc(t('search')) + '" autocomplete="off"><div class="wresults" id="wresults" hidden></div></div><nav>';
    if (home) h += '<a href="' + href('') + '"' + (cur === home.slug ? ' class="on"' : '') + '>' + esc(home.title) + '</a>';
    for (const c of catsSorted()) {
      const list = S.pages.filter((p) => p.category === c && p !== home).sort((a, b) => a.title.localeCompare(b.title));
      if (!list.length) continue;
      h += '<h4>' + esc(tc(c)) + '</h4>' + list.map((p) => '<a href="' + pageHref(p.slug) + '" class="' + (p.slug === cur ? 'on' : '') + (p.hidden ? ' draft' : '') + (p._missing ? ' untr' : '') + '">' + esc(p.title) + '</a>').join('');
    }
    const loose = S.pages.filter((p) => !p.category && p !== home);
    if (loose.length) h += '<h4>' + esc(t('other')) + '</h4>' + loose.map((p) => '<a href="' + pageHref(p.slug) + '"' + (p.slug === cur ? ' class="on"' : '') + '>' + esc(p.title) + '</a>').join('');
    h += '</nav>';
    const side = document.getElementById('wside');
    side.innerHTML = h;
    const sel = side.querySelector('#wlang');
    if (sel) sel.onchange = () => setLang(sel.value);
    bindSearch();
  }

  function plain(p) {
    return [p.title, p.lead, p.category, ...(p.cats || []), ...(p.sections || []).map((s) => s.h + ' ' + s.text),
      ...((p.infobox && p.infobox.bands) || []).flatMap((b) => (b.rows || []).map((r) => r.k + ' ' + r.v))].join(' ').toLowerCase();
  }

  function bindSearch() {
    const inp = document.getElementById('wsearch'), box = document.getElementById('wresults');
    let sel = -1;
    const run = () => {
      const q = inp.value.trim().toLowerCase();
      if (!q) { box.hidden = true; return; }
      const words = q.split(/\s+/);
      const hits = S.pages.map((p) => {
        const ti = p.title.toLowerCase(), body = plain(p);
        if (!words.every((w) => body.includes(w))) return null;
        return { p, score: (ti === q ? 100 : 0) + (ti.startsWith(q) ? 50 : 0) + (ti.includes(q) ? 20 : 0) };
      }).filter(Boolean).sort((a, b) => b.score - a.score || a.p.title.localeCompare(b.p.title)).slice(0, 12);
      sel = -1;
      box.innerHTML = hits.length ? hits.map((x) => '<a href="' + pageHref(x.p.slug) + '">' + esc(x.p.title) + '<small>' + esc(x.p.category ? tc(x.p.category) : '') + '</small></a>').join('') : '<p>' + esc(t('nomatch')) + '</p>';
      box.hidden = false;
    };
    inp.addEventListener('input', run);
    inp.addEventListener('keydown', (e) => {
      const links = [...box.querySelectorAll('a')];
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        e.preventDefault();
        if (!links.length) return;
        sel = (sel + (e.key === 'ArrowDown' ? 1 : -1) + links.length) % links.length;
        links.forEach((a, i) => a.classList.toggle('sel', i === sel));
      } else if (e.key === 'Enter' && links.length) {
        location.href = links[Math.max(sel, 0)].href;
      } else if (e.key === 'Escape') { box.hidden = true; }
    });
    document.addEventListener('click', (e) => { if (!e.target.closest('.wsearch-box')) box.hidden = true; });
  }

  function renderCategory(c) {
    const list = S.pages.filter((p) => p.category === c || (p.cats || []).includes(c)).sort((a, b) => a.title.localeCompare(b.title));
    return '<p class="crumb"><a href="' + href('') + '">' + esc(t('wiki')) + '</a></p><h1 class="title">' + esc(tc(c)) + '</h1><p class="updated">' + esc(t('category')) + ' &middot; ' + list.length + ' ' + esc(list.length === 1 ? t('page') : t('pages')) + '</p>' +
      (list.length ? '<ul class="wlist">' + list.map((p) => '<li><a class="wl" href="' + pageHref(p.slug) + '">' + esc(p.title) + '</a></li>').join('') + '</ul>' : '<p class="wempty">' + esc(t('catempty')) + '</p>');
  }

  function renderAll() {
    const list = [...S.pages].sort((a, b) => a.title.localeCompare(b.title));
    return '<h1 class="title">' + esc(t('wiki')) + '</h1><p class="updated">' + list.length + ' ' + esc(t('pages')) + '</p><ul class="wlist">' + list.map((p) => '<li><a class="wl" href="' + pageHref(p.slug) + '">' + esc(p.title) + '</a> <small>' + esc(p.category ? tc(p.category) : '') + '</small></li>').join('') + '</ul>';
  }

  // what the address asks for: {kind: 'page'|'cat'|'missing'|'all', page?, slug?, cat?}
  function current() {
    const q = new URLSearchParams(location.search);
    const p = q.get('p'), c = q.get('c');
    if (c) return { kind: 'cat', cat: c };
    if (p) { const pg = bySlug(p); return pg ? { kind: 'page', page: pg } : { kind: 'missing', slug: slugOk(p) ? p : '' }; }
    const home = homePage();
    return home ? { kind: 'page', page: home } : { kind: 'all' };
  }

  function show() {
    const cur = current();
    renderSide(cur.page ? cur.page.slug : '');
    const main = document.getElementById('wmain');
    const tail = ' - Twelve Weeks ' + t('wiki');
    if (cur.kind === 'page') { main.innerHTML = renderPage(cur.page); document.title = cur.page.title + tail; }
    else if (cur.kind === 'cat') { main.innerHTML = renderCategory(cur.cat); document.title = tc(cur.cat) + tail; }
    else if (cur.kind === 'missing') main.innerHTML = '<p class="crumb"><a href="' + href('') + '">' + esc(t('wiki')) + '</a></p><h1 class="title">' + esc(cur.slug || t('notfound')) + '</h1><p class="wempty">' + esc(t('nopage')) + '</p>';
    else main.innerHTML = S.pages.length ? renderAll() : '<h1 class="title">' + esc(t('wiki')) + '</h1><p class="wempty">' + esc(t('nopages')) + '</p>';
    main.querySelectorAll('a[data-lang]').forEach((a) => a.onclick = (e) => { e.preventDefault(); setLang(a.dataset.lang); });
    if (location.hash) { const el = document.getElementById(location.hash.slice(1)); if (el) el.scrollIntoView(); }
    return cur;
  }

  function closed(msg) {
    document.getElementById('wside').innerHTML = '<span class="wbrand">' + esc(t('wiki')) + '</span>';
    document.getElementById('wmain').innerHTML = '<h1 class="title">' + esc(t('wiki')) + '</h1><p class="wempty">' + esc(msg) + '</p>';
  }

  async function start() {
    let me = {};
    try { me = await api('/api/me'); } catch (e) { me = {}; }
    S.translator = Array.isArray(me.translator) ? me.translator : [];
    if (me.admin || S.translator.length) {
      S.admin = !!me.admin;
      const sc = document.createElement('script');
      sc.src = 'wiki-admin.js';
      sc.onerror = () => closed('Could not load the wiki editor.');
      document.body.append(sc);
      return;
    }
    try {
      const d = await api('/api/wiki');
      setData(d);
      S.publicOn = true;
      show();
    } catch (e) {
      closed(t('closed'));
    }
  }

  return { S, EN, UI_KEYS, start, show, setData, setLang, rebuild, localize, renderPage, blocks, inline, current, pageHref, href, slugOk, pathOk, bySlug, rawBySlug, catsSorted, langOf, t, tc, afterShow: null };
})();
Wiki.start();
