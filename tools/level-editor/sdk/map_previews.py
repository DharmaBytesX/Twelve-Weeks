"""Pictures of the MP maps for the editor's Open Map window.

  python sdk/map_previews.py <mp-maps.json> <out folder> <picture folder>...

For each map the first <folder>/map-pvp-<key>.png or <folder>/<key>.jpg found is written as <out>/<key>.jpg, 640 px wide.
"""
import json
import os
import sys

from PIL import Image

SAME = {"hospital-ellie": "hospital"}   # maps that use another map's picture name


def main(maps, out, folders):
    os.makedirs(out, exist_ok=True)
    for m in json.load(open(maps, encoding="utf-8"))["maps"]:
        key = m["key"]
        name = SAME.get(key, key)
        src = next((p for f in folders for p in (os.path.join(f, f"map-pvp-{name}.png"), os.path.join(f, name + ".jpg")) if os.path.exists(p)), None)
        if src is None:
            print("no picture:", key)
            continue
        im = Image.open(src).convert("RGB")
        im.resize((640, round(640 * im.height / im.width)), Image.LANCZOS).save(os.path.join(out, key + ".jpg"), quality=86)


if __name__ == "__main__":
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2], sys.argv[3:])
