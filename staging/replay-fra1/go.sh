#!/bin/bash
# Deploy the match-log upload (POST /matchlog in t2r-files) and the replay pull job on the update host.
# Staged in ~/t2r-live/staging/replay-fra1/ next to: t2r-files (the new static build), t2r-files.md5, replay_pull.py, daemon_lines.py,
# replay-pull.json (the real config, written by hand from replay-pull.example.json: box addresses, secret files, paths).
# Run ONLY with the user's go. Rollback: bash ~/t2r-live/staging/replay-fra1/go_back.sh
# What it does: backs up bin/t2r-files, installs the new one, restarts t2r-files, copies the pull job to ~/t2r-live/replay/ and
# prints the cron line (it does NOT edit the crontab: add the line by hand after the dry run looks right).
set -e
cd "$HOME/t2r-live"
S=staging/replay-fra1
for f in t2r-files t2r-files.md5 replay_pull.py daemon_lines.py replay-pull.json; do
  [ -f "$S/$f" ] || { echo "$S/$f is missing, stop"; exit 1; }
done
[ "$(md5sum $S/t2r-files | cut -d' ' -f1)" = "$(cat $S/t2r-files.md5)" ] || { echo "staged t2r-files md5 wrong, stop"; exit 1; }
command -v xz >/dev/null || { echo "xz not installed (apt install xz-utils), stop"; exit 1; }
command -v brotli >/dev/null || echo "WARNING: brotli not installed (apt install brotli): match logs are stored but not linked to matches"
python3 -c "import json,sys; json.load(open('$S/replay-pull.json'))" || { echo "replay-pull.json is not valid JSON, stop"; exit 1; }
cp -p bin/t2r-files bin/t2r-files.bak-replay
install -m 755 $S/t2r-files bin/t2r-files.new
mv -f bin/t2r-files.new bin/t2r-files
mkdir -p replay
install -m 644 $S/replay_pull.py $S/daemon_lines.py replay/
install -m 600 $S/replay-pull.json replay/replay-pull.json
sudo systemctl restart t2r-files
sleep 3
systemctl is-active t2r-files
curl -s -o /dev/null -w "manifest %{http_code}\n" http://127.0.0.1:7002/manifest.json
# a bad log name must be refused with 400 (no data stored)
curl -s -w " -> %{http_code}\n" -X POST -H 'X-T2R-Log-Name: x.log' --data-binary x http://127.0.0.1:7002/matchlog
echo "dry run of the pull job:"
python3 replay/replay_pull.py replay/replay-pull.json --dry-run
echo
echo "Add to the crontab of the user that owns update-data (crontab -e), after the dry run looks right:"
echo "*/5 * * * * cd $HOME/t2r-live/replay && /usr/bin/python3 replay_pull.py replay-pull.json >> replay-pull.log 2>&1"
