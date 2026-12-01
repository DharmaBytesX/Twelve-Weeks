/**
 * @file Language registry - single source of truth for the launcher's languages.
 */
'use strict';

// Every text language of the game (the mod's list: tools/loc/langs.py). daemonByte = the language byte on the wire (index in WIRE below,
// the same table as tools/loc/langs.py WIRE, tools/daemon.py LANG_WIRE and tools/daemon-rs/src/d/sess.rs LANG_WIRE; append only,
// tools/tests/test_lang_wire.py keeps the copies in step). pluralRule = the plural forms of a {n|..} template (i18n-core.js pluralRules,
// the same ids as tools/loc/langs.py PLURAL_FORMS). table = the launcher ships src/i18n/<code>.json for it (main/locale.js also finds any
// <code>.json / game-<code>.json added later: src/i18n is scanned at start, and the language picker lists what it found).
const WIRE = ['en', 'pl', 'es', 'fr', 'it', 'de', 'da', 'pt', 'nl', 'ja', 'ko', 'fi', 'no', 'sv', 'zh-Hant', 'zh-Hans', 'th', 'ru', 'es-419', 'pt-BR', 'el', 'cs', 'tr', 'hr', 'hu'];

const L = (code, name, pluralRule, extra) =>
  Object.assign({ code, name, flag: null, pluralRule, daemonByte: WIRE.indexOf(code), hasTickerPool: false, rtl: false, table: false }, extra || {});

const LANGUAGES = [
  L('en', 'English', 'en', { flag: 'gb', hasTickerPool: true, table: true }),
  L('pl', 'Polski', 'pl', { flag: 'pl', hasTickerPool: true, table: true }),
  L('es', 'Español', 'en', { flag: 'es', table: true }),
  L('fr', 'Français', 'fr'),
  L('it', 'Italiano', 'en'),
  L('de', 'Deutsch', 'en'),
  L('da', 'Dansk', 'en'),
  L('pt', 'Português', 'en'),
  L('nl', 'Nederlands', 'en'),
  L('ja', '日本語', 'none'),
  L('ko', '한국어', 'none'),
  L('fi', 'Suomi', 'en'),
  L('no', 'Norsk', 'en'),
  L('sv', 'Svenska', 'en'),
  L('zh-Hant', '繁體中文', 'none'),
  L('zh-Hans', '简体中文', 'none'),
  L('th', 'ไทย', 'none'),
  L('ru', 'Русский', 'ru'),
  L('es-419', 'Español (Latinoamérica)', 'en'),
  L('pt-BR', 'Português (Brasil)', 'fr'),
  L('el', 'Ελληνικά', 'en'),
  L('cs', 'Čeština', 'cs'),
  L('tr', 'Türkçe', 'en'),
  L('hr', 'Hrvatski', 'ru'),
  L('hu', 'Magyar', 'en'),
];

const LANG_MAP = Object.fromEntries(LANGUAGES.map((l) => [l.code, l]));
// the languages with a launcher table in the repository (the picker adds any other table found at start, main/locale.js)
const SUPPORTED_LANGS = LANGUAGES.filter((l) => l.table).map((l) => l.code);
const DAEMON_LANG_BYTES = Object.fromEntries(LANGUAGES.filter((l) => l.daemonByte >= 0).map((l) => [l.code, l.daemonByte]));

/**
 * A language code or locale ('pl', 'pl-PL', 'pt_BR', 'zh-TW', 'es-MX') -> the registry's code, or '' when the game has no such language.
 * @param {string} code
 * @returns {string}
 */
function canonical(code) {
  const s = String(code || '')
    .trim()
    .toLowerCase()
    .replace(/_/g, '-');
  if (!s) return '';
  for (const l of LANGUAGES) if (l.code.toLowerCase() === s) return l.code;
  const [base, reg] = s.split('-', 2);
  if (reg) {
    if (base === 'zh') return ['hant', 'tw', 'hk', 'mo'].includes(reg) ? 'zh-Hant' : 'zh-Hans';
    if (base === 'pt') return reg === 'br' ? 'pt-BR' : 'pt';
    if (base === 'es') return reg === 'es' ? 'es' : 'es-419';
  }
  if (base === 'nb' || base === 'nn') return 'no';
  return LANG_MAP[base] ? base : '';
}

function getLanguage(code) {
  return LANG_MAP[canonical(code)] || LANG_MAP.en;
}

function isSupported(code) {
  return !!LANG_MAP[code];
}

/**
 * The language to use for a locale: its registry code when one of `available` (default: the shipped tables), else the language it falls
 * back to (es-419 <-> es, pt-BR <-> pt), else English.
 * @param {string} code
 * @param {string[]} [available]
 * @returns {string}
 */
function normalizeLanguage(code, available) {
  const av = available || SUPPORTED_LANGS;
  const c = canonical(code);
  if (c && av.includes(c)) return c;
  const alt = { 'es-419': 'es', es: 'es-419', 'pt-BR': 'pt', pt: 'pt-BR', 'zh-Hant': 'zh-Hans', 'zh-Hans': 'zh-Hant' }[c];
  return alt && av.includes(alt) ? alt : 'en';
}

const api = { LANGUAGES, LANG_MAP, SUPPORTED_LANGS, DAEMON_LANG_BYTES, WIRE, canonical, getLanguage, isSupported, normalizeLanguage };
if (typeof module !== 'undefined' && module.exports) {
  module.exports = api;
} else if (typeof window !== 'undefined') {
  window.I18N_LANGS = api;
}
