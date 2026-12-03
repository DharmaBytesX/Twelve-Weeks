/**
 * @file The player's own mods: off while Twelve Weeks is used, back by themselves afterwards.
 *
 * PLAY sets other mods aside (lib/game/quarantine.js). When the launcher closes, a game folder with such mods goes back to single player (the
 * SWITCH TO SP moves + the set-aside files), so the game started from Steam is the player's own modded game. The next launcher start switches
 * back to multiplayer. Only for players who have other mods; everyone else is never switched. SWITCH TO SP / MP by hand wins: sp_auto is only
 * set by the switch made here.
 */
'use strict';

const game = require('../lib/game');
const quarantine = require('../lib/game/quarantine');

const blocked = (config) =>
  !!(process.env.F2_SHOT || process.env.F2_NO_GAME) ||
  config.writesBlocked() ||
  !game.isGameDir(config.values.game_dir);

/**
 * Launcher start: undo the switch made when the launcher was closed.
 * @param {{ config: object, log: Function }} options
 * @returns {Promise<boolean>} true when multiplayer is back
 */
async function resume({ config, log }) {
  if (!config.values.sp_auto || blocked(config)) return false;
  try {
    await game.spEnable(config.values.game_dir);
    config.values.sp_mode = false;
    config.values.sp_auto = false;
    config.save();
    log('Own mods: back to multiplayer (they were on while the launcher was closed).');
    return true;
  } catch (e) {
    log(`Own mods: multiplayer could not be switched on (${e.message}). SWITCH TO MP does it.`);
    return false;
  }
}

/**
 * Launcher closes: give the player's own mods back for single player.
 * @param {{ config: object, mode: object, jobs: object, log: Function }} options
 * @returns {Promise<boolean>} true when the folder was switched
 */
async function handBack({ config, mode, jobs, log }) {
  try {
    if (blocked(config) || jobs.isBusy || mode.current()) return false;
    const dir = config.values.game_dir;
    if (!quarantine.hasOwnMods(dir)) return false;
    const r = await game.spDisable(dir, { helperWaitMs: 4000 }); // refuses while the game runs: the mods then stay set aside
    config.values.sp_mode = true;
    config.values.sp_auto = true;
    config.save();
    const back = quarantine.restoreMoved(dir, log);
    log(`Own mods: on again for single player (${r.moved} Twelve Weeks entries parked, ${back.length} file(s) put back).`);
    return true;
  } catch (e) {
    log(`Own mods: not switched back on (${e.message})`);
    return false;
  }
}

module.exports = { resume, handBack };
