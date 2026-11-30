/**
 * @file Renderer ban screen : a banned player gets the startup/update overlay with YOU ARE BANNED and nothing else to touch.
 *
 * The verdict lives in the main process (lib/ban.js: update server answer, stored locally, Play and updates refused there); this file only
 * shows it. Global `banState` is read by doPlay (play.js), the Discord button (ui.js), the launcher-update overlay (data.js) and the end of
 * startup (app.js). The Discord button is hidden by CSS (ban.css, body.banned) whatever happens to the overlay.
 * The ban covers Twelve Weeks only: the screen keeps one button, SWITCH TO SP (the same switch as the bottom bar) and then
 * PLAY SINGLEPLAYER, so a banned player can still play The Last of Us Part II without the mod.
 */
'use strict';

let banState = { banned: false, reason: '' };

/**
 * The text of the ban error (the Play toast).
 * @returns {string}
 */
function banText() {
  return (
    T('You are banned from Twelve Weeks. No appeals are being taken in at this time.') +
    (banState.reason ? ' ' + T('Reason: {r}', { r: banState.reason }) : '')
  );
}

// a banned player touches nothing: every key is swallowed while the screen is up
document.addEventListener(
  'keydown',
  (e) => {
    if (!banState.banned) return;
    e.preventDefault();
    e.stopImmediatePropagation();
  },
  true,
);

/**
 * Show or lift the ban screen to match the verdict.
 * @param {{banned: boolean, reason?: string}} v
 * @returns {void}
 */
function applyBan(v) {
  const banned = !!(v && v.banned),
    reason = banned ? String((v && v.reason) || '') : '',
    ov = $('loading'),
    title = ov.querySelector('.ld-title'),
    sub = ov.querySelector('.ld-sub');
  if (banned === banState.banned && reason === banState.reason) return;
  banState = { banned, reason };
  document.body.classList.toggle('banned', banned);
  ov.classList.toggle('ld-ban', banned);
  let why = ov.querySelector('.ld-reason');
  if (banned) {
    if (typeof lupBusy !== 'undefined' && lupBusy) title.classList.remove('ld-lup');
    title.textContent = T('YOU ARE BANNED');
    sub.textContent = T('No appeals are being taken in at this time.');
    if (!why) {
      why = document.createElement('div');
      why.className = 'ld-reason';
      ov.appendChild(why);
    }
    why.textContent = reason ? T('Reason: {r}', { r: reason }) : '';
    banSpBox(ov);
    ov.classList.remove('gone');
    if (document.activeElement && document.activeElement.blur) document.activeElement.blur();
    f2.log('ban: this player is banned, ban screen up');
  } else {
    if (why) why.remove();
    const box = ov.querySelector('.ld-sp');
    if (box) box.remove();
    title.textContent = T('LOADING');
    sub.textContent = T('Please wait.');
    ov.classList.add('gone');
    f2.log('ban: no ban, ban screen down');
  }
}

/**
 * The single-player way out under the ban text: a note and one button (SWITCH TO SP, then PLAY SINGLEPLAYER).
 * @param {HTMLElement} ov the #loading overlay
 * @returns {void}
 */
function banSpBox(ov) {
  let box = ov.querySelector('.ld-sp');
  if (!box) {
    box = document.createElement('div');
    box.className = 'ld-sp';
    const note = document.createElement('div');
    note.className = 'ld-sp-note';
    const btn = document.createElement('button');
    btn.className = 'btn ld-sp-btn';
    btn.type = 'button';
    btn.dataset.snd = 'click';
    btn.onclick = () => {
      if (btn.disabled) return;
      if (!sp) $('mi-switch').onclick(); // the bottom bar's switch: same checks, toasts and logs
      else doPlay();
    };
    box.append(note, btn);
    ov.appendChild(box);
  }
  box.querySelector('.ld-sp-note').textContent = T(
    'The ban is for Twelve Weeks only. You can still play The Last of Us Part II single player.',
  );
  renderBanSp();
}

/**
 * Label and state of the ban screen's single-player button; called from renderButtons (data.js) on every state change.
 * @param {{label: string, disabled: boolean}} [view] the PLAY button's view when called from renderButtons
 * @returns {void}
 */
function renderBanSp(view) {
  const btn = document.querySelector('#loading .ld-sp-btn');
  if (!btn) return;
  if (!sp) {
    const blocked = !!busy || gs.s === 'starting' || gs.s === 'running';
    btn.textContent = T(blocked ? 'PLEASE WAIT' : 'SWITCH TO SP');
    btn.disabled = blocked;
    return;
  }
  const v = view || playButtonView({ busy, gameState: gs.s, steamDown, gameOk: state && state.gameOk, sp });
  btn.textContent = T(v.label);
  btn.disabled = v.disabled;
}

/**
 * Show the stored/fresh verdict now and keep following it (the main process re-checks at start and every 10 minutes).
 * @returns {void}
 */
function startBanWatch() {
  const poll = async () => {
    try {
      const r = await f2.ban();
      if (r && r.ok) applyBan(r);
    } catch (_) {
      /* next poll */
    }
  };
  poll();
  setInterval(poll, 4000);
}
