# Lines to add to erase.sh (the script is not in this repository). Variables as in erase.sh: STEAM = steam id (may be empty), NAME = player name,
# DATA = the update host data folder (update-data). Removes that player's uploaded match logs and their entries in the recordings' json.
# The recordings themselves stay (other players are in them).
python3 - "$DATA" "$STEAM" "$NAME" <<'PY'
import glob, json, os, sys
data, steam, name = sys.argv[1], sys.argv[2].strip(), sys.argv[3].strip().casefold()
gone = set()
for jp in glob.glob(os.path.join(data, "matchlogs", "*", "*.json")):
    try:
        j = json.load(open(jp, encoding="utf-8"))
    except (OSError, ValueError):
        continue
    if (steam and j.get("steam") == steam) or (name and str(j.get("name", "")).casefold() == name):
        gone.add("matchlogs/%s/%s" % (os.path.basename(os.path.dirname(jp)), os.path.basename(jp)[:-5] + ".log.br"))
        for f in (jp, jp[:-5] + ".log.br"):
            try:
                os.remove(f)
            except OSError:
                pass
for jp in glob.glob(os.path.join(data, "replays", "*", "*.json")):
    try:
        j = json.load(open(jp, encoding="utf-8"))
    except (OSError, ValueError):
        continue
    if not isinstance(j, dict):
        continue
    keep = [x for x in j.get("logs", []) if x.get("file") not in gone and str(x.get("name", "")).casefold() != name]
    if len(keep) != len(j.get("logs", [])):
        j["logs"] = keep
        json.dump(j, open(jp, "w", encoding="utf-8"), ensure_ascii=False)
print("match logs removed:", len(gone))
PY
