# replay-fra1: match-log upload + replay pull job (staged, not deployed)

Parts
- `tools/files-rs`: `POST /matchlog` (new `src/matchlog.rs`, wired in `main.rs`). Same switch as `/report` (`--reports`; empty = off).
  Stores `<data>/matchlogs/<UTC day>/<id>.log.br` + `<id>.json`. Body is kept as received (brotli, max 8 MB), not decompressed.
  Headers: `X-T2R-Log-Name` (required, `t2r-match-*.log`), `X-T2R-Log-Size`, optional `X-T2R-Name` (percent-encoded), `X-T2R-Steam`,
  `X-T2R-Version`, `X-T2R-Launcher`. 30 per client IP per hour (429), the address is not stored. 400 / 413 bad input (the launcher gives up),
  429 / 5xx retry later. Reply `{"ok":true,"id":"HHMMSS-xxxxxxxx"}`.
- `tools/update_server/replay_pull.py` (+ `test_replay_pull.py`): the pull job. Pulls finished recordings from every region box, stores them
  xz-compressed with the info json, matchd lines and daemon lines, links uploaded match logs to recordings, sweeps old days
  (7 days; `replays/keep/` 60 days; logs of a kept match stay as long as the match). `--dry-run` changes nothing.
- `erase-snippet.sh`: the data-removal lines for erase.sh (that script is not in this repository).

## Deploy (needs the user's go)

1. Build t2r-files (static musl, see `tools/files-rs/README.md`) and matchd-replay (`tools/matchd-rs`, branch with the recorder, same
   `--features` as the live matchd, e.g. `slots9`). Put matchd-replay at the path named in the config.
2. Stage in `~/t2r-live/staging/replay-fra1/`: `t2r-files`, `t2r-files.md5`, `replay_pull.py`, `daemon_lines.py`, and `replay-pull.json`
   (copy `replay-pull.example.json`, fill in the boxes). Each box needs: matchd started with `T2R_MATCHD_REC_DIR=<rec_dir>`, its control
   port reachable from the update host, a secret file on the update host, and an ssh key for the copy/delete commands.
   On the update host: `apt install xz-utils brotli`.
3. `bash ~/t2r-live/staging/replay-fra1/go.sh` (backs up the binary, installs, restarts t2r-files, installs the job, runs a dry run).
4. Add the cron line it prints (every 5 minutes). Rollback: `go_back.sh`.

## Notes
- matchd answers `rec_list` as `{"ev":"rec_list","on":..,"files":[{"file","bytes"}]}` (full paths; keep/ files sit in a `keep` folder). The job
  reads that shape (and the older `live/done/keep` design shape).
- The job opens its own control link and sends `{"auth":..}` then `{"op":"rec_list"}`. matchd drains its queued outbox to a NEW link when
  it connects: if the daemon link is down at that moment, those queued lines go to the pull job instead of the daemon. A read-only auth
  mode in matchd would remove that risk.
- A recording kept by the daemon (`rec_keep`) after the job already stored it is not moved to keep/ by the job (the box copy is gone).
- Match log linking needs the player name (`X-T2R-Name`) to be in the recording roster. Without the `brotli` CLI logs are stored, not linked.
