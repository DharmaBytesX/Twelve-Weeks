import js from '@eslint/js';
import globals from 'globals';
import { defineConfig } from 'eslint/config';

const appGlobals = {
  $: 'readonly',
  $$: 'readonly',
  cfg: 'writable',
  state: 'writable',
  status: 'writable',
  busy: 'writable',
  gs: 'writable',
  curView: 'writable',
  fmtBytes: 'readonly',
  fmtEta: 'readonly',
  esc: 'readonly',
  Notice: 'readonly',
  Alert: 'readonly',
  Notices: 'readonly',
  denied: 'readonly',
  toast: 'readonly',
  logline: 'readonly',
  showView: 'readonly',
  restorePresence: 'readonly',
  applyLook: 'readonly',
  startGrain: 'readonly',
  applyRest: 'readonly',
  save: 'readonly',
  set: 'readonly',
  updateName: 'readonly',
  renderState: 'readonly',
  renderStatus: 'readonly',
  loadClanSummary: 'readonly',
  sp: 'writable',
  setSp: 'readonly',
  loadSpStatus: 'readonly',
  steamDown: 'writable',
  renderSteam: 'readonly',
  pollSteam: 'readonly',
  renderButtons: 'readonly',
  showProgress: 'readonly',
  hideProgress: 'readonly',
  refresh: 'readonly',
  lupBusy: 'writable',
  autoLauncherUpdate: 'readonly',
  doUpdate: 'readonly',
  gotoSettings: 'readonly',
  doPlay: 'readonly',
  gameMsg: 'readonly',
  bindSettings: 'readonly',
  fillThumbs: 'readonly',
  fillSettings: 'readonly',
  loadConfig: 'readonly',
  syncLoadout: 'readonly',
  STR: 'writable',
  initLang: 'readonly',
  setLang: 'readonly',
  newsOk: 'writable',
  newsBusy: 'writable',
  newsSig: 'writable',
  newsOpen: 'writable',
  NEWS_SECS: 'readonly',
  newsL: 'readonly',
  newsTag: 'readonly',
  newsItem: 'readonly',
  loadNews: 'readonly',
  markNewsSeen: 'readonly',
  loadAbout: 'readonly',
  Report: 'readonly',
};

// globals the renderer scripts publish to each other (classic scripts loaded by src/index.html, in that order)
const rendererGlobals = {
  f2: 'readonly',
  Snd: 'readonly',
  Mus: 'readonly',
  Loadout: 'readonly',
  Feed: 'readonly',
  Clan: 'readonly',
  PlayState: 'readonly',
  T: 'readonly',
  I18N: 'readonly',
  L10N: 'readonly',
  Scenes: 'readonly',
  TICKER: 'readonly',
  TICKER_PL: 'readonly',
  tickerFill: 'readonly',
  Notice: 'readonly',
};

export default defineConfig([
  // our own test layout (dense one-liners) is not linted or reformatted
  { ignores: ['node_modules/**', 'dist/**', 'test/**'] },
  {
    files: ['**/*.{js,mjs,cjs}'],
    plugins: {
      js,
    },
    extends: ['js/recommended'],
    languageOptions: {
      globals: {
        ...globals.browser,
        ...globals.node,
      },
    },
    rules: {
      'no-empty': 'off',
      'no-unused-vars': 'off',
      'no-useless-assignment': 'off',
    },
  },
  {
    files: ['src/**/*.js'],
    languageOptions: {
      globals: rendererGlobals,
    },
  },
  {
    files: ['src/app.js', 'src/app/**/*.js'],
    languageOptions: {
      globals: appGlobals,
    },
  },
  {
    files: ['src/loadout.js', 'src/loadout-model.js', 'src/loadout-view.js'],
    languageOptions: {
      globals: {
        GAMEDATA: 'readonly',
        Loadout: 'readonly',
        LoadoutModel: 'readonly',
        LoadoutView: 'readonly',
        T: 'readonly',
        L10N: 'readonly',
        Snd: 'readonly',
        denied: 'readonly',
      },
    },
  },
  {
    files: ['dev/shot-api.js'],
    languageOptions: {
      globals: {
        f2show: 'readonly',
        Notices: 'readonly',
        I18N: 'readonly',
        T: 'readonly',
      },
    },
  },
  {
    files: ['**/*.js'],
    languageOptions: {
      sourceType: 'commonjs',
    },
  },
]);
