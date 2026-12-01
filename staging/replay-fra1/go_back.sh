#!/bin/bash
# Roll back go.sh: the previous t2r-files binary returns, the pull job stops being installed.
# The cron line (if it was added) has to be removed by hand: crontab -e, delete the replay_pull.py line.
# Stored recordings and match logs under update-data/replays and update-data/matchlogs are left alone (the sweep of the job is gone with it).
set -e
cd "$HOME/t2r-live"
[ -f bin/t2r-files.bak-replay ] || { echo "bin/t2r-files.bak-replay is missing, stop"; exit 1; }
mv -f bin/t2r-files bin/t2r-files.replay-build
cp -p bin/t2r-files.bak-replay bin/t2r-files
sudo systemctl restart t2r-files
sleep 3
systemctl is-active t2r-files
mv -f replay/replay_pull.py replay/replay_pull.py.off 2>/dev/null || true
echo "rolled back; remove the cron line by hand if it was added"
