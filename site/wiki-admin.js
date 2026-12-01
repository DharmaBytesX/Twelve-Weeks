// Wiki editor for web admins (web-admins.txt) and wiki translators (wiki-translators.txt: Steam id + languages).
// Loaded by wiki.js only when /api/me says admin or translator.
// Data: GET /api/admin/wiki (all pages + hidden ones, public flag, langs, csrf, role, my_langs, picture list).
// Writes: POST /api/admin/wiki {action: save | delete | public | lang | lang_delete | translate}. The server validates
// (translators: translate + lang for their own languages only), backs up and writes atomically.
(() => {
  const W = Wiki, S = W.S;
  let CSRF = '', ASSETS = [], editing = null, dirty = false, editOld = '';
  let ROLE = 'admin', MINE = [], trEdit = null;   // trEdit = {slug, lang, tr} while translating
  const isAdmin = () => ROLE === 'admin';
  const mayTr = (code) => isAdmin() || MINE.includes(code);
  const T = '{TODO}';
  const row = (k, v) => ({ k, v: v == null ? T : v });

  // ---- presets: what a new page starts with. Values stay {TODO} until someone checks them in the game data.
  const PRESETS = {
    weapon: {
      label: 'Weapon', hint: 'Gun or melee weapon: gold infobox, stat bars, damage and upgrade tables.',
      page: () => ({
        category: 'Weapons', cats: ['Weapons'],
        lead: 'The **NAME** is a ' + T + ' in Twelve Weeks.',
        infobox: { title: '', gold: true, image: '', caption: '', bands: [
          { name: 'General information', rows: [row('Slot'), row('Loadout points'), row('Starting ammo'), row('Magazine'), row('Ammo'), row('Silencer')] },
          { name: 'Statistics', rows: [row('Fire rate', '{bar: 0}'), row('Reload speed', '{bar: 0}'), row('Damage', '{bar: 0}'), row('Accuracy', '{bar: 0}')] },
        ] },
        sections: [
          { h: 'Overview', text: 'GEAR UP text: *"' + T + '"*\n\nHow it plays, in your own words.' },
          { h: 'Damage and range', text: '| Distance | Body | Head | Body shots to down |\n| ' + T + ' | ' + T + ' | ' + T + ' | ' + T + ' |' },
          { h: 'Upgrades', text: '| Level | Change | Parts |\n| Base | - | - |\n| I | ' + T + ' | ' + T + ' |\n| II | ' + T + ' | ' + T + ' |' },
          { h: 'Tips', text: '- ' + T },
          { h: 'Similar weapons', text: '| Weapon | LP | Note |\n| {icon: assets/wiki/weapons/frontier-hd.png} [[frontier-rifle|Frontier Rifle]] | ' + T + ' | ' + T + ' |' },
          { h: 'Behind the scenes', text: '- ' + T },
        ],
      }),
    },
    mode: {
      label: 'Game mode', hint: 'Supply Raid, Interrogation and future modes.',
      page: () => ({
        category: 'Game modes', cats: ['Game modes'],
        lead: '**NAME** is a team mode where ' + T + '.',
        infobox: { title: '', gold: false, image: '', caption: '', bands: [{ name: '', rows: [row('Type'), row('Teams'), row('Lives'), row('Respawn'), row('Time limit'), row('Win')] }] },
        sections: [
          { h: 'How a match plays', text: T }, { h: 'Winning and losing', text: T },
          { h: 'Tips', text: '- ' + T }, { h: 'Changes from 2013', text: '- ' + T },
        ],
      }),
    },
    skill: {
      label: 'Survival skill', hint: 'One skill: icon, cost per level, what each level does.',
      page: () => ({
        category: 'Survival skills', cats: ['Survival skills'],
        lead: '**NAME** is a survival skill that ' + T + '.',
        infobox: { title: '', gold: true, image: '', caption: '', bands: [{ name: 'General information', rows: [row('Levels'), row('Loadout points'), row('Used by classes')] }] },
        sections: [
          { h: 'Levels', text: '| Level | LP | Effect |\n| I | ' + T + ' | ' + T + ' |\n| II | ' + T + ' | ' + T + ' |' },
          { h: 'Tips', text: '- ' + T }, { h: 'Works well with', text: '- [[skill-address|Skill name]]' },
        ],
      }),
    },
    map: {
      label: 'Map', hint: 'A map: picture, modes, layout, callouts.',
      page: () => ({
        category: 'Maps', cats: ['Maps'],
        lead: '**NAME** is a map set in ' + T + '.',
        infobox: { title: '', gold: false, image: '', caption: '', bands: [{ name: '', rows: [row('Modes'), row('Setting'), row('Size'), row('Based on')] }] },
        sections: [
          { h: 'Layout', text: T }, { h: 'Supply boxes and items', text: T },
          { h: 'Tips', text: '- ' + T }, { h: 'Behind the scenes', text: '- ' + T },
        ],
      }),
    },
    progression: {
      label: 'Clan / progression', hint: 'Clans, supplies, ranks, boosters, missions.',
      page: () => ({
        category: 'Progression', cats: ['Progression'],
        lead: T,
        infobox: { title: '', gold: true, image: '', caption: '', bands: [{ name: 'General information', rows: [row('What'), row('Where in game')] }] },
        sections: [{ h: 'How it works', text: T }, { h: 'Numbers', text: '| What | Value |\n| ' + T + ' | ' + T + ' |' }, { h: 'Tips', text: '- ' + T }],
      }),
    },
    article: {
      label: 'Plain article', hint: 'Text only, no infobox: guides, controls, FAQ.',
      page: () => ({ category: 'Start', cats: [], lead: T, infobox: null, sections: [{ h: 'Overview', text: T }] }),
    },
  };

  const clone = (o) => JSON.parse(JSON.stringify(o));
  const slugify = (s) => String(s || '').toLowerCase().normalize('NFKD').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 60);

  async function post(body) {
    const r = await fetch('/api/admin/wiki', { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-CSRF': CSRF }, body: JSON.stringify(body) });
    const j = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(j.error || 'HTTP ' + r.status);
    if (j.pages) W.setData({ pages: j.pages, langs: j.langs || S.langs });
    if (typeof j.public === 'boolean') S.publicOn = j.public;
    return j;
  }

  function modal(html, bind) {
    const m = document.createElement('div');
    m.className = 'wmodal';
    m.innerHTML = '<div>' + html + '</div>';
    m.addEventListener('click', (e) => { if (e.target === m || e.target.closest('[data-close]')) m.remove(); });
    document.body.append(m);
    if (bind) bind(m);
    return m;
  }
  const confirmBox = (title, text, yes, bad) => new Promise((res) => {
    const m = modal('<h3>' + esc(title) + '</h3><p style="color:var(--dim)">' + text + '</p><div style="display:flex;gap:8px;justify-content:flex-end"><button class="wbtn" data-close>Cancel</button><button class="wbtn ' + (bad ? 'bad' : 'pri') + '" id="wyes">' + esc(yes) + '</button></div>');
    m.querySelector('#wyes').onclick = () => { m.remove(); res(true); };
    m.addEventListener('click', (e) => { if (e.target === m || e.target.closest('[data-close]')) res(false); });
  });

  // ---- admin strip above the page
  function bar() {
    const cur = W.current();
    const old = document.querySelector('.wadmin');
    if (old) old.remove();
    const b = document.createElement('div');
    b.className = 'wadmin';
    const lang = S.lang, L = W.langOf(lang);
    const trBtn = cur.kind === 'page' && lang !== 'en' && mayTr(lang)
      ? '<button class="wbtn' + (isAdmin() ? '' : ' pri') + '" id="wa-tr">Translate this page (' + esc(L ? L.name : lang) + ')</button>' : '';
    const trHint = cur.kind === 'page' && lang === 'en' && !isAdmin() ? '<span class="state">Pick your language in the sidebar to translate this page.</span>' : '';
    if (isAdmin()) {
      b.innerHTML = '<span class="lbl">Wiki admin</span><button class="wbtn pri" id="wa-new">New page</button>' +
        (cur.kind === 'page' ? '<button class="wbtn" id="wa-edit">Edit' + (lang !== 'en' ? ' English page' : ' this page') + '</button>' + trBtn + '<button class="wbtn bad" id="wa-del">Delete</button>' : '') +
        (cur.kind === 'missing' && cur.slug ? '<button class="wbtn" id="wa-create">Create this page</button>' : '') +
        '<button class="wbtn sm" id="wa-langs">Languages</button>' +
        '<span class="state">' + S.pages.length + ' pages &middot; ' + trStat(lang) + (S.publicOn ? '<b style="color:#9bd08a">OPEN to players</b>' : '<b style="color:var(--accent)">HIDDEN from players</b>') + '</span>' +
        '<button class="wbtn sm" id="wa-pub">' + (S.publicOn ? 'Hide from players' : 'Open to players') + '</button>';
    } else {
      b.innerHTML = '<span class="lbl">Translator</span>' + trBtn + trHint + '<button class="wbtn sm" id="wa-langs">Language settings</button>' +
        '<span class="state">' + trStat(lang) + 'Your languages: ' + MINE.map((c) => esc((W.langOf(c) || { name: c }).name)).join(', ') + ' &middot; ' + (S.publicOn ? 'wiki OPEN to players' : 'wiki HIDDEN from players') + '</span>';
    }
    const main = document.getElementById('wmain');
    main.prepend(b);
    b.querySelector('#wa-langs').onclick = langsBox;
    const tb = b.querySelector('#wa-tr'); if (tb) tb.onclick = () => openTranslator(cur.page.slug, lang);
    if (!isAdmin()) return;
    b.querySelector('#wa-new').onclick = () => pickPreset('');
    const e = b.querySelector('#wa-edit'); if (e) e.onclick = () => openEditor(clone(W.rawBySlug(cur.page.slug)), cur.page.slug);
    const c = b.querySelector('#wa-create'); if (c) c.onclick = () => pickPreset(cur.slug);
    const d = b.querySelector('#wa-del');
    if (d) d.onclick = async () => {
      if (!(await confirmBox('Delete page', 'Delete <b>' + esc(cur.page.title) + '</b>? A backup of the wiki file is kept on the server.', 'Delete', true))) return;
      try { await post({ action: 'delete', slug: cur.page.slug }); go(''); } catch (err) { alert(err.message); }
    };
    b.querySelector('#wa-pub').onclick = async () => {
      const on = !S.publicOn;
      const ok = await confirmBox(on ? 'Open the wiki' : 'Hide the wiki', on ? 'Players will be able to read every page that is not marked hidden at twelve-weeks.com/wiki.html. The site menu has no link to it yet.' : 'Players will see "The wiki is not open yet" again.', on ? 'Open to players' : 'Hide', !on);
      if (!ok) return;
      try { await post({ action: 'public', value: on }); refresh(); } catch (err) { alert(err.message); }
    };
  }

  // "PL 3 / 16 translated, 1 behind · " for the bar
  function trStat(lang) {
    if (lang === 'en' || !W.langOf(lang)) return '';
    const done = S.pages.filter((p) => !p._missing).length, behind = S.pages.filter((p) => p._behind).length;
    return '<b>' + esc(W.langOf(lang).name) + '</b> ' + done + ' / ' + S.pages.length + ' translated' + (behind ? ', <b style="color:var(--accent)">' + behind + ' behind the English</b>' : '') + ' &middot; ';
  }

  // ---- languages box: add / remove a language (admins), its name and interface words (admins + its translators)
  function langsBox() {
    const list = S.langs.filter((l) => mayTr(l.code));
    const missing = isAdmin() ? [] : MINE.filter((c) => !W.langOf(c));
    let h = '<h3>Languages</h3><p class="help" style="color:var(--dim);margin:0 0 8px">English is the base. Each language gets its own page translations; a page that is not translated shows the English text with a note. Translators are set on the server in <code>wiki-translators.txt</code> (Steam id + language codes).</p>';
    h += list.length ? list.map((l) => {
      const n = S.raw.filter((p) => p.tr && p.tr[l.code]).length;
      return '<div class="item"><b>' + esc(l.name) + '</b> <code>' + esc(l.code) + '</code> <small style="color:var(--dim)">' + n + ' / ' + S.raw.length + ' pages</small><div class="tools"><button class="wbtn sm" data-lui="' + esc(l.code) + '">Name + interface words</button>' + (isAdmin() ? '<button class="wbtn sm bad" data-ldel="' + esc(l.code) + '">Remove</button>' : '') + '</div></div>';
    }).join('') : '<p class="wempty">No languages yet.</p>';
    if (isAdmin()) h += '<fieldset><legend>Add a language</legend><div class="row2"><div><label>Code (pl, de, pt-br)</label><input type="text" id="wl-code" maxlength="8" placeholder="pl"></div><div><label>Name in that language</label><input type="text" id="wl-name" maxlength="40" placeholder="Polski"></div></div><p class="err" id="wl-err" hidden></p><button class="wbtn pri" id="wl-add">Add</button></fieldset>';
    missing.forEach((c) => { h += '<p><button class="wbtn pri" data-lnew="' + esc(c) + '">Set up ' + esc(c) + '</button></p>'; });
    h += '<div style="text-align:right"><button class="wbtn" data-close>Close</button></div>';
    modal(h, (m) => {
      m.querySelectorAll('[data-lui]').forEach((x) => x.onclick = () => { m.remove(); uiBox(W.langOf(x.dataset.lui)); });
      m.querySelectorAll('[data-lnew]').forEach((x) => x.onclick = () => { m.remove(); uiBox({ code: x.dataset.lnew, name: '', ui: {} }); });
      m.querySelectorAll('[data-ldel]').forEach((x) => x.onclick = async () => {
        const l = W.langOf(x.dataset.ldel);
        if (!(await confirmBox('Remove language', 'Remove <b>' + esc(l.name) + '</b> from the language list? Readers can no longer pick it. Its page translations stay in the wiki file (adding the language again brings them back).', 'Remove', true))) return;
        try { await post({ action: 'lang_delete', code: l.code }); m.remove(); refresh(); } catch (err) { alert(err.message); }
      });
      const add = m.querySelector('#wl-add');
      if (add) add.onclick = async () => {
        const code = m.querySelector('#wl-code').value.trim().toLowerCase(), name = m.querySelector('#wl-name').value.trim();
        try { await post({ action: 'lang', lang: { code, name, ui: {} } }); m.remove(); refresh(); langsBox(); } catch (err) { const e = m.querySelector('#wl-err'); e.textContent = err.message; e.hidden = false; }
      };
    });
  }

  // a language's name and its interface words (sidebar groups included); empty = the English word
  function uiBox(l) {
    const keys = [...W.UI_KEYS.map((k) => [k, W.EN[k]]), ...W.catsSorted().map((c) => ['cat:' + c, c])];
    const ui = l.ui || {};
    let h = '<h3>' + esc(l.name || l.code) + ' <code>' + esc(l.code) + '</code></h3><label>Language name (in that language)</label><input type="text" id="wu-name" maxlength="40" value="' + val(l.name) + '">' +
      '<p class="help" style="color:var(--dim)">Words around the pages. Empty = English. Sidebar groups are the lines with a <b>Group</b> tag.</p><div class="wui">' +
      keys.map(([k, en]) => '<label>' + (k.startsWith('cat:') ? '<span class="todo" style="background:#3a3320;color:var(--accent)">Group</span> ' : '') + esc(en) + '</label><input type="text" data-uk="' + val(k) + '" value="' + val(ui[k] || '') + '" placeholder="' + val(en) + '">').join('') +
      '</div><p class="err" id="wu-err" hidden></p><div style="display:flex;gap:8px;justify-content:flex-end"><button class="wbtn" data-close>Cancel</button><button class="wbtn pri" id="wu-save">Save</button></div>';
    modal(h, (m) => {
      m.querySelector('#wu-save').onclick = async () => {
        const out = {};
        m.querySelectorAll('[data-uk]').forEach((x) => { if (x.value.trim()) out[x.dataset.uk] = x.value.trim(); });
        try { await post({ action: 'lang', lang: { code: l.code, name: m.querySelector('#wu-name').value.trim(), ui: out } }); m.remove(); refresh(); }
        catch (err) { const e = m.querySelector('#wu-err'); e.textContent = err.message; e.hidden = false; }
      };
    });
  }

  // ---- translation drawer: the English text above each field, the translation below; empty field = English shows
  function openTranslator(slug, lang) {
    const base = W.rawBySlug(slug);
    if (!base) return;
    const old = (base.tr && base.tr[lang]) || {};
    const ib = base.infobox, ti = old.infobox || {};
    trEdit = {
      slug, lang, exists: !!(base.tr && base.tr[lang]),
      tr: {
        title: old.title || '', lead: old.lead || '',
        infobox: ib ? { title: ti.title || '', caption: ti.caption || '', bands: (ib.bands || []).map((bd, bi) => { const tb = (ti.bands || [])[bi] || {}; return { name: tb.name || '', rows: (bd.rows || []).map((r, ri) => { const x = (tb.rows || [])[ri] || {}; return { k: x.k || '', v: x.v || '' }; }) }; }) } : null,
        sections: (base.sections || []).map((s, i) => { const x = (old.sections || [])[i] || {}; return { h: x.h || '', text: x.text || '' }; }),
      },
    };
    dirty = false;
    document.body.classList.add('wediting');
    let ed = document.querySelector('.wed');
    if (!ed) { ed = document.createElement('div'); ed.className = 'wed'; document.body.append(ed); }
    drawTranslator();
    trPreview();
  }

  function drawTranslator() {
    const base = W.rawBySlug(trEdit.slug), tr = trEdit.tr, L = W.langOf(trEdit.lang);
    const ed = document.querySelector('.wed');
    const orig = (s) => '<div class="orig">' + (String(s || '').trim() ? esc(s) : '<i>(empty)</i>') + '</div>';
    const fld = (path, en, v, rows) => '<div class="trf">' + orig(en) + (rows
      ? '<textarea data-tp="' + path + '" rows="' + rows + '">' + val(v) + '</textarea>'
      : '<input type="text" data-tp="' + path + '" value="' + val(v) + '">') + '<button class="wbtn sm" data-cp="' + path + '" title="Copy the English text into the field">Copy English</button></div>';
    let h = '<header><b>Translate: ' + esc(L ? L.name : trEdit.lang) + '</b><button class="wbtn" id="wt-cancel">Cancel</button>' + (trEdit.exists ? '<button class="wbtn bad" id="wt-del">Remove</button>' : '') + '<button class="wbtn pri" id="wt-save">Save</button></header><div class="body"><p class="err" id="wt-err" hidden></p>';
    h += '<p class="help" style="color:var(--dim)">Grey = the English page. Write the ' + esc(L ? L.name : trEdit.lang) + ' text under it. An empty field shows the English text. Keep the markup (<code>**bold**</code>, <code>[[links]]</code>, <code>{bar: 7}</code>, <code>| tables |</code>, pictures) as it is, and translate only the words. Do not change numbers. <button class="wbtn sm" id="wt-fill">Copy English into every empty field</button></p>';
    h += '<fieldset><legend>Page</legend><label>Title</label>' + fld('title', base.title, tr.title) + '<label>Intro</label>' + fld('lead', base.lead, tr.lead, 3) + '</fieldset>';
    if (base.infobox && tr.infobox) {
      h += '<fieldset><legend>Infobox</legend><label>Box title</label>' + fld('ib.title', base.infobox.title, tr.infobox.title) + '<label>Caption</label>' + fld('ib.caption', base.infobox.caption, tr.infobox.caption);
      (base.infobox.bands || []).forEach((bd, bi) => {
        h += '<div class="item">' + (bd.name ? '<label>Band title</label>' + fld('b' + bi + '.name', bd.name, tr.infobox.bands[bi].name) : '');
        (bd.rows || []).forEach((r, ri) => {
          h += '<div class="row2"><div><label>Label</label>' + fld('b' + bi + '.' + ri + '.k', r.k, tr.infobox.bands[bi].rows[ri].k) + '</div><div><label>Value</label>' + fld('b' + bi + '.' + ri + '.v', r.v, tr.infobox.bands[bi].rows[ri].v) + '</div></div>';
        });
        h += '</div>';
      });
      h += '</fieldset>';
    }
    h += '<fieldset><legend>Sections</legend>';
    (base.sections || []).forEach((s, i) => {
      h += '<div class="item"><label>Heading</label>' + fld('s' + i + '.h', s.h, tr.sections[i].h) + '<label>Text</label>' + fld('s' + i + '.text', s.text, tr.sections[i].text, Math.min(14, Math.max(4, String(s.text || '').split('\n').length + 1))) + '</div>';
    });
    h += '</fieldset></div>';
    ed.innerHTML = h;
    // path -> [object, key, English text]
    const at = (path) => {
      let m;
      if (path === 'title' || path === 'lead') return [tr, path, base[path]];
      if ((m = path.match(/^ib\.(title|caption)$/))) return [tr.infobox, m[1], base.infobox[m[1]]];
      if ((m = path.match(/^b(\d+)\.name$/))) return [tr.infobox.bands[+m[1]], 'name', base.infobox.bands[+m[1]].name];
      if ((m = path.match(/^b(\d+)\.(\d+)\.([kv])$/))) return [tr.infobox.bands[+m[1]].rows[+m[2]], m[3], base.infobox.bands[+m[1]].rows[+m[2]][m[3]]];
      if ((m = path.match(/^s(\d+)\.(h|text)$/))) return [tr.sections[+m[1]], m[2], base.sections[+m[1]][m[2]]];
      return [null];
    };
    ed.querySelectorAll('[data-tp]').forEach((el) => el.oninput = () => { const [o, k] = at(el.dataset.tp); if (o) { o[k] = el.value; dirty = true; trPreview(); } });
    ed.querySelectorAll('[data-cp]').forEach((el) => el.onclick = () => {
      const [o, k, en] = at(el.dataset.cp);
      if (!o) return;
      o[k] = en || ''; dirty = true;
      const f = ed.querySelector('[data-tp="' + el.dataset.cp + '"]'); if (f) { f.value = o[k]; f.focus(); }
      trPreview();
    });
    ed.querySelector('#wt-fill').onclick = () => {
      ed.querySelectorAll('[data-tp]').forEach((f) => { const [o, k, en] = at(f.dataset.tp); if (o && !String(o[k] || '').trim() && en) { o[k] = en; f.value = en; } });
      dirty = true; trPreview();
    };
    ed.querySelector('#wt-cancel').onclick = async () => { if (!dirty || await confirmBox('Discard changes', 'Close without saving the translation?', 'Discard', true)) closeEditor(); };
    ed.querySelector('#wt-save').onclick = saveTranslation;
    const del = ed.querySelector('#wt-del');
    if (del) del.onclick = async () => {
      if (!(await confirmBox('Remove translation', 'Remove the ' + esc(L ? L.name : trEdit.lang) + ' translation of this page? Readers will see the English page. A backup of the wiki file is kept on the server.', 'Remove', true))) return;
      try { await post({ action: 'translate', slug: trEdit.slug, lang: trEdit.lang, tr: null }); dirty = false; closeEditor(); } catch (err) { alert(err.message); }
    };
  }

  function trPreview() {
    const base = W.rawBySlug(trEdit.slug);
    const draft = Object.assign({}, base, { tr: Object.assign({}, base.tr || {}, { [trEdit.lang]: Object.assign({}, trEdit.tr, { base: base.updated }) }) });
    const main = document.getElementById('wmain');
    main.innerHTML = W.renderPage(W.localize(draft, trEdit.lang));
    const n = document.createElement('div');
    n.className = 'wadmin';
    n.innerHTML = '<span class="lbl">Preview</span><span class="state">' + (dirty ? 'Unsaved changes' : 'No changes yet') + '</span>';
    main.prepend(n);
  }

  async function saveTranslation() {
    const err = document.getElementById('wt-err'), btn = document.getElementById('wt-save');
    btn.disabled = true;
    try {
      await post({ action: 'translate', slug: trEdit.slug, lang: trEdit.lang, tr: trEdit.tr });
      dirty = false;
      closeEditor();
    } catch (e) { err.textContent = e.message; err.hidden = false; err.scrollIntoView({ block: 'nearest' }); btn.disabled = false; }
  }

  function go(slug) {
    const u = new URL(location.href);
    u.searchParams.delete('c');
    if (slug) u.searchParams.set('p', slug); else u.searchParams.delete('p');
    history.replaceState(null, '', u);
    location.reload();
  }

  function refresh() { W.show(); bar(); }

  function pickPreset(slug) {
    modal('<h3>New page</h3><p style="color:var(--dim);margin:0">Pick what kind of page. You can change everything after.</p><div class="opts">' +
      Object.entries(PRESETS).map(([k, p]) => '<button class="wbtn" data-p="' + k + '">' + esc(p.label) + '<small>' + esc(p.hint) + '</small></button>').join('') +
      '</div><div style="text-align:right"><button class="wbtn" data-close>Cancel</button></div>', (m) => {
      m.querySelectorAll('[data-p]').forEach((btn) => btn.onclick = () => {
        m.remove();
        const pg = Object.assign({ slug, title: '', preset: btn.dataset.p, hidden: true, home: false }, PRESETS[btn.dataset.p].page());
        openEditor(pg, '');
      });
    });
  }

  // ---- picture picker over site/assets/wiki
  function pickImage(cb) {
    const m = document.createElement('div');
    m.className = 'wpick';
    m.innerHTML = '<header><b style="font:400 20px var(--head);color:#fff">PICTURES</b><input id="wpq" placeholder="Filter (weapons, skill, supply, maps...)"><button class="wbtn" id="wpx">Close</button></header><div class="grid" id="wpg"></div>';
    document.body.append(m);
    const grid = m.querySelector('#wpg');
    const draw = () => {
      const q = m.querySelector('#wpq').value.trim().toLowerCase();
      const list = ASSETS.filter((a) => !q || a.toLowerCase().includes(q));
      grid.innerHTML = list.length ? list.map((a) => '<button data-a="' + esc(a) + '"><img src="' + esc(a) + '" loading="lazy" alt="">' + esc(a.replace('assets/wiki/', '')) + '</button>').join('') : '<p style="color:var(--faint)">No pictures. New ones go into site/assets/wiki on the server.</p>';
    };
    draw();
    m.querySelector('#wpq').oninput = draw;
    m.querySelector('#wpq').focus();
    m.querySelector('#wpx').onclick = () => m.remove();
    grid.onclick = (e) => { const b = e.target.closest('[data-a]'); if (b) { m.remove(); cb(b.dataset.a); } };
  }

  // ---- editor drawer
  function openEditor(page, oldSlug) {
    editing = page; editOld = oldSlug; dirty = false;
    document.body.classList.add('wediting');
    let ed = document.querySelector('.wed');
    if (!ed) { ed = document.createElement('div'); ed.className = 'wed'; document.body.append(ed); }
    drawEditor();
    preview();
  }

  function closeEditor() {
    editing = null; trEdit = null; dirty = false;
    const ed = document.querySelector('.wed'); if (ed) ed.remove();
    document.body.classList.remove('wediting');
    refresh();
  }

  const val = (s) => esc(s == null ? '' : s);
  function drawEditor() {
    const p = editing, ed = document.querySelector('.wed');
    const ib = p.infobox;
    const cats = W.catsSorted();
    let h = '<header><b>' + (editOld ? 'Edit page' : 'New page') + '</b><button class="wbtn" id="we-cancel">Cancel</button><button class="wbtn pri" id="we-save">Save</button></header><div class="body"><p class="err" id="we-err" hidden></p>';
    h += '<fieldset><legend>Page</legend><label>Title</label><input type="text" data-f="title" value="' + val(p.title) + '" maxlength="80" placeholder="Vintage Rifle">' +
      '<div class="row2"><div><label>Address (wiki.html?p=...)</label><input type="text" data-f="slug" value="' + val(p.slug) + '" maxlength="60" placeholder="vintage-rifle"></div>' +
      '<div><label>Sidebar group</label><input type="text" data-f="category" list="we-cats" value="' + val(p.category) + '" maxlength="40"><datalist id="we-cats">' + cats.map((c) => '<option value="' + val(c) + '">').join('') + '</datalist></div></div>' +
      '<label>Categories (comma separated, shown at the bottom)</label><input type="text" data-f="cats" value="' + val((p.cats || []).join(', ')) + '">' +
      '<label class="chk"><input type="checkbox" data-f="hidden"' + (p.hidden ? ' checked' : '') + '> Hidden page (only admins see it, even after the wiki opens)</label>' +
      '<label class="chk"><input type="checkbox" data-f="home"' + (p.home ? ' checked' : '') + '> Wiki front page</label>' +
      '<label>Intro (first paragraph, above the contents box)</label><textarea data-f="lead" rows="3">' + val(p.lead) + '</textarea></fieldset>';
    h += '<fieldset><legend>Infobox</legend><label class="chk"><input type="checkbox" id="we-ibon"' + (ib ? ' checked' : '') + '> Show an infobox on the right</label>';
    if (ib) {
      h += '<div class="row2"><div><label>Box title</label><input type="text" data-i="title" value="' + val(ib.title) + '" placeholder="(page title)"></div><div><label class="chk" style="margin-top:26px"><input type="checkbox" data-i="gold"' + (ib.gold ? ' checked' : '') + '> Gold title bar</label></div></div>' +
        '<label>Picture</label><div class="pickrow">' + (W.pathOk(ib.image) ? '<img src="' + val(ib.image) + '" alt="">' : '') + '<input type="text" data-i="image" value="' + val(ib.image) + '" placeholder="assets/wiki/..."><button class="wbtn sm" id="we-pic">Pick</button></div>' +
        '<label>Caption under the picture</label><input type="text" data-i="caption" value="' + val(ib.caption) + '">';
      (ib.bands || []).forEach((bd, bi) => {
        h += '<div class="item"><div class="tools"><button class="wbtn sm" data-bup="' + bi + '">&uarr;</button><button class="wbtn sm bad" data-bdel="' + bi + '">Remove band</button></div>' +
          '<label>Band title (gold strip; empty = none)</label><input type="text" data-band="' + bi + '" value="' + val(bd.name) + '">' +
          '<label>Rows: label / value</label>' + (bd.rows || []).map((r, ri) => '<div class="kv"><input type="text" data-rk="' + bi + ':' + ri + '" value="' + val(r.k) + '"><input type="text" data-rv="' + bi + ':' + ri + '" value="' + val(r.v) + '"><button class="wbtn sm bad" data-rdel="' + bi + ':' + ri + '">&times;</button></div>').join('') +
          '<button class="wbtn sm" data-radd="' + bi + '">+ row</button> <button class="wbtn sm" data-rbar="' + bi + '">+ stat bar row</button></div>';
      });
      h += '<button class="wbtn sm" id="we-band">+ band</button>';
    }
    h += '</fieldset><fieldset><legend>Sections</legend>';
    (p.sections || []).forEach((s, i) => {
      h += '<div class="item"><div class="tools"><button class="wbtn sm" data-sup="' + i + '">&uarr;</button><button class="wbtn sm" data-sdn="' + i + '">&darr;</button><button class="wbtn sm bad" data-sdel="' + i + '">Remove</button></div>' +
        '<label>Heading</label><input type="text" data-sh="' + i + '" value="' + val(s.h) + '">' +
        '<label>Text</label><textarea data-st="' + i + '" rows="6">' + val(s.text) + '</textarea>' +
        '<div style="display:flex;gap:4px;flex-wrap:wrap;margin-top:4px"><button class="wbtn sm" data-ins="img:' + i + '">+ picture</button><button class="wbtn sm" data-ins="icon:' + i + '">+ icon</button><button class="wbtn sm" data-ins="link:' + i + '">+ link</button><button class="wbtn sm" data-ins="table:' + i + '">+ table</button><button class="wbtn sm" data-ins="todo:' + i + '">+ TODO</button></div></div>';
    });
    h += '<button class="wbtn sm" id="we-sec">+ section</button></fieldset>';
    h += '<fieldset><legend>How to write</legend><div class="help">' +
      'Blank line = new paragraph. <code>### Sub heading</code> <code>- list item</code> <code>&gt; quote</code><br>' +
      'Table: lines like <code>| Level | Parts |</code>, the first line is the header.<br>' +
      '<code>**bold**</code> <code>*italic*</code> <code>[[page-address]]</code> <code>[[page-address|text]]</code><br>' +
      '<code>{TODO}</code> marks a value nobody checked yet. Numbers must come from the game data, never guesses.<br>' +
      '<code>{icon: assets/wiki/...}</code> small picture in text, <code>{bar: 7}</code> stat bar (0-10), <code>{small: note}</code><br>' +
      '<code>[img: assets/wiki/... | caption | left]</code> picture on its own line (left / right / center)<br>' +
      '<code>[icons: assets/wiki/a.png = Parts, assets/wiki/b.png = Food]</code> row of icon tiles<br>' +
      'Pictures come from the server folder site/assets/wiki (the PICK button lists them).</div></fieldset></div>';
    ed.innerHTML = h;
    bindEditor(ed);
  }

  function setDirty() { dirty = true; preview(); }

  function preview() {
    const main = document.getElementById('wmain');
    const p = editing;
    main.innerHTML = W.renderPage(Object.assign({}, p, { title: p.title || 'Untitled', infobox: p.infobox ? Object.assign({}, p.infobox, { title: p.infobox.title || p.title }) : null, updated: 0 }));
    const n = document.createElement('div');
    n.className = 'wadmin';
    n.innerHTML = '<span class="lbl">Preview</span><span class="state">' + (dirty ? 'Unsaved changes' : 'No changes yet') + '</span>';
    main.prepend(n);
  }

  function insertAt(ta, text) {
    const s = ta.selectionStart || 0, e = ta.selectionEnd || 0;
    ta.value = ta.value.slice(0, s) + text + ta.value.slice(e);
    ta.selectionStart = ta.selectionEnd = s + text.length;
    ta.dispatchEvent(new Event('input'));
    ta.focus();
  }

  function bindEditor(ed) {
    const p = editing;
    ed.querySelector('#we-cancel').onclick = async () => { if (!dirty || await confirmBox('Discard changes', 'Close the editor without saving?', 'Discard', true)) closeEditor(); };
    ed.querySelector('#we-save').onclick = save;
    ed.querySelectorAll('[data-f]').forEach((el) => el.addEventListener(el.type === 'checkbox' ? 'change' : 'input', () => {
      const f = el.dataset.f;
      if (el.type === 'checkbox') p[f] = el.checked;
      else if (f === 'cats') p.cats = el.value.split(',').map((x) => x.trim()).filter(Boolean);
      else p[f] = el.value;
      if (f === 'title' && !editOld && (!p.slug || p.slug === slugify(p._lastTitle || ''))) {
        p.slug = slugify(el.value); const sl = ed.querySelector('[data-f="slug"]'); if (sl) sl.value = p.slug;
      }
      if (f === 'title') p._lastTitle = el.value;
      setDirty();
    }));
    const ibon = ed.querySelector('#we-ibon');
    ibon.onchange = () => { p.infobox = ibon.checked ? { title: '', gold: false, image: '', caption: '', bands: [{ name: '', rows: [row('', '')] }] } : null; setDirty(); drawEditor(); };
    if (!p.infobox) return bindSections(ed);
    const ib = p.infobox;
    ed.querySelectorAll('[data-i]').forEach((el) => el.addEventListener(el.type === 'checkbox' ? 'change' : 'input', () => { ib[el.dataset.i] = el.type === 'checkbox' ? el.checked : el.value; setDirty(); }));
    ed.querySelector('#we-pic').onclick = () => pickImage((a) => { ib.image = a; setDirty(); drawEditor(); });
    ed.querySelectorAll('[data-band]').forEach((el) => el.oninput = () => { ib.bands[+el.dataset.band].name = el.value; setDirty(); });
    const rk = (s) => s.split(':').map(Number);
    ed.querySelectorAll('[data-rk]').forEach((el) => el.oninput = () => { const [b, r] = rk(el.dataset.rk); ib.bands[b].rows[r].k = el.value; setDirty(); });
    ed.querySelectorAll('[data-rv]').forEach((el) => el.oninput = () => { const [b, r] = rk(el.dataset.rv); ib.bands[b].rows[r].v = el.value; setDirty(); });
    ed.querySelectorAll('[data-rdel]').forEach((el) => el.onclick = () => { const [b, r] = rk(el.dataset.rdel); ib.bands[b].rows.splice(r, 1); setDirty(); drawEditor(); });
    ed.querySelectorAll('[data-radd]').forEach((el) => el.onclick = () => { ib.bands[+el.dataset.radd].rows.push(row('', '')); setDirty(); drawEditor(); });
    ed.querySelectorAll('[data-rbar]').forEach((el) => el.onclick = () => { ib.bands[+el.dataset.rbar].rows.push(row('', '{bar: 0}')); setDirty(); drawEditor(); });
    ed.querySelectorAll('[data-bdel]').forEach((el) => el.onclick = () => { ib.bands.splice(+el.dataset.bdel, 1); setDirty(); drawEditor(); });
    ed.querySelectorAll('[data-bup]').forEach((el) => el.onclick = () => { const i = +el.dataset.bup; if (i > 0) { [ib.bands[i - 1], ib.bands[i]] = [ib.bands[i], ib.bands[i - 1]]; setDirty(); drawEditor(); } });
    ed.querySelector('#we-band').onclick = () => { ib.bands.push({ name: 'New band', rows: [row('', '')] }); setDirty(); drawEditor(); };
    bindSections(ed);
  }

  function bindSections(ed) {
    const p = editing;
    p.sections = p.sections || [];
    ed.querySelectorAll('[data-sh]').forEach((el) => el.oninput = () => { p.sections[+el.dataset.sh].h = el.value; setDirty(); });
    ed.querySelectorAll('[data-st]').forEach((el) => el.oninput = () => { p.sections[+el.dataset.st].text = el.value; setDirty(); });
    const move = (i, d) => { const j = i + d; if (j < 0 || j >= p.sections.length) return; [p.sections[i], p.sections[j]] = [p.sections[j], p.sections[i]]; setDirty(); drawEditor(); };
    ed.querySelectorAll('[data-sup]').forEach((el) => el.onclick = () => move(+el.dataset.sup, -1));
    ed.querySelectorAll('[data-sdn]').forEach((el) => el.onclick = () => move(+el.dataset.sdn, 1));
    ed.querySelectorAll('[data-sdel]').forEach((el) => el.onclick = async () => {
      const i = +el.dataset.sdel;
      if ((p.sections[i].text || '').trim() && !(await confirmBox('Remove section', 'Remove "' + esc(p.sections[i].h || 'untitled') + '" and its text?', 'Remove', true))) return;
      p.sections.splice(i, 1); setDirty(); drawEditor();
    });
    ed.querySelector('#we-sec').onclick = () => { p.sections.push({ h: 'New section', text: '' }); setDirty(); drawEditor(); };
    ed.querySelectorAll('[data-ins]').forEach((el) => el.onclick = () => {
      const [kind, i] = el.dataset.ins.split(':');
      const ta = ed.querySelector('[data-st="' + i + '"]');
      if (kind === 'img') pickImage((a) => insertAt(ta, '\n[img: ' + a + ' | caption | right]\n'));
      else if (kind === 'icon') pickImage((a) => insertAt(ta, '{icon: ' + a + '}'));
      else if (kind === 'link') {
        modal('<h3>Link to a page</h3><div class="opts" style="max-height:50vh;overflow:auto">' + [...S.pages].sort((a, b) => a.title.localeCompare(b.title)).map((pg) => '<button class="wbtn" data-l="' + val(pg.slug) + '">' + val(pg.title) + '<small>' + val(pg.slug) + '</small></button>').join('') +
          '</div><p class="help" style="color:var(--faint)">A link to a page that does not exist yet shows red: <code>[[new-address|Text]]</code></p><div style="text-align:right"><button class="wbtn" data-close>Cancel</button></div>', (m) => {
          m.querySelectorAll('[data-l]').forEach((b) => b.onclick = () => { m.remove(); insertAt(ta, '[[' + b.dataset.l + ']]'); });
        });
      } else if (kind === 'table') insertAt(ta, '\n| Column | Column |\n| ' + T + ' | ' + T + ' |\n');
      else if (kind === 'todo') insertAt(ta, T);
    });
  }

  async function save() {
    const p = editing, err = document.getElementById('we-err');
    const page = clone(p);
    delete page._lastTitle; delete page.updated; delete page.tr;   // translations are kept by the server
    if (page.infobox && !page.infobox.title) page.infobox.title = page.title;
    const fail = (m) => { err.textContent = m; err.hidden = false; err.scrollIntoView({ block: 'nearest' }); };
    if (!page.title.trim()) return fail('The page needs a title.');
    if (!W.slugOk(page.slug)) return fail('Address: 1-60 characters, only a-z, 0-9 and -.');
    if (page.infobox && page.infobox.image && !W.pathOk(page.infobox.image)) return fail('The infobox picture must be a file under assets/ (use PICK).');
    const btn = document.getElementById('we-save');
    btn.disabled = true;
    try {
      await post({ action: 'save', old: editOld, page });
      dirty = false;
      const u = new URL(location.href); u.searchParams.delete('c'); u.searchParams.set('p', page.slug); history.replaceState(null, '', u);
      editing = null;
      document.querySelector('.wed').remove();
      document.body.classList.remove('wediting');
      location.reload();
    } catch (e) { fail(e.message); btn.disabled = false; }
  }

  window.addEventListener('beforeunload', (e) => { if (dirty) { e.preventDefault(); e.returnValue = ''; } });

  (async () => {
    try {
      const d = await api('/api/admin/wiki');
      CSRF = d.csrf; ASSETS = d.assets || []; S.publicOn = !!d.public;
      ROLE = d.role === 'translator' ? 'translator' : 'admin';
      MINE = Array.isArray(d.my_langs) ? d.my_langs : [];
      W.setData(d);
      // a translator lands on their own language the first time
      if (ROLE === 'translator' && S.lang === 'en' && !new URLSearchParams(location.search).get('lang') && MINE.length && W.langOf(MINE[0])) W.setLang(MINE[0]);
      W.afterShow = bar;
      refresh();
    } catch (e) {
      document.getElementById('wmain').innerHTML = '<h1 class="title">Wiki</h1><p class="wempty">Could not load the wiki: ' + esc(e.message) + '</p>';
    }
  })();
})();
