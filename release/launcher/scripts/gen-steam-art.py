"""Builds the Steam library art of the ADD TO STEAM button into assets/steam/ (run from release/launcher).
Source: logos/backgroundnotext.png (scene, no text) and logos/text.png (white TWELVE WEEKS on transparent).
cover.jpg 1200x1800 (portrait, house kept in frame, the logo stacked TWELVE over WEEKS near the bottom), wide.jpg 1840x860, hero.jpg 3840x1240, logo.png = text trimmed to its alpha box."""
import os, sys
from PIL import Image, ImageFilter
SRC = sys.argv[1] if len(sys.argv) > 1 else "./logos"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "assets", "steam")
os.makedirs(OUT, exist_ok=True)
bg = Image.open(os.path.join(SRC, "backgroundnotext.png")).convert("RGB")
W, H = bg.size
def crop(w, h, cx=0.5, cy=0.5):
    """largest w:h box of the scene centred on (cx, cy) (fractions), resized to w x h"""
    r = w / h
    cw, ch = (W, int(W / r)) if W / H < r else (int(H * r), H)
    x = min(max(int(cx * W - cw / 2), 0), W - cw)
    y = min(max(int(cy * H - ch / 2), 0), H - ch)
    return bg.crop((x, y, x + cw, y + ch)).resize((w, h), Image.LANCZOS)
def save(im, name):
    im.save(os.path.join(OUT, name), optimize=True)
CX = float(os.environ.get("CX", 0.5))
t = Image.open(os.path.join(SRC, "text.png")).convert("RGBA")
t = t.crop(t.getchannel("A").getbbox())


def stacked(width):
    """the logo split at its word gap (the widest fully transparent column run) into TWELVE over WEEKS, centred, TWELVE = width wide"""
    a = t.getchannel("A").load()
    tw, th = t.size
    clear = [all(a[x, y] < 20 for y in range(0, th, 2)) for x in range(tw)]
    best, x = (0, 0), 0
    while x < tw:
        if clear[x]:
            s = x
            while x < tw and clear[x]:
                x += 1
            best = max(best, (x - s, s))
        x += 1
    g0 = best[1]
    words = [t.crop((0, 0, g0, th)), t.crop((g0 + best[0], 0, tw, th))]
    words = [w.crop(w.getchannel("A").getbbox()) for w in words]
    k = width / words[0].width
    words = [w.resize((round(w.width * k), round(w.height * k)), Image.LANCZOS) for w in words]
    gap = round(words[0].height * 0.16)
    W2 = max(w.width for w in words)
    blk = Image.new("RGBA", (W2, words[0].height + gap + words[1].height), (0, 0, 0, 0))
    blk.alpha_composite(words[0], ((W2 - words[0].width) // 2, 0))
    blk.alpha_composite(words[1], ((W2 - words[1].width) // 2, words[0].height + gap))
    return blk


def cover_text(im):
    """cover: the stacked logo near the bottom (7 % margin) on a soft dark band, with a soft shadow"""
    cw, ch = im.size
    blk = stacked(round(cw * 0.80))
    x, y = (cw - blk.width) // 2, ch - round(ch * 0.07) - blk.height
    band = Image.new("L", (1, ch), 0)
    for yy in range(ch):
        d = 0 if y <= yy <= y + blk.height else min(abs(yy - y), abs(yy - y - blk.height))
        band.putpixel((0, yy), int(150 * max(0.0, 1 - d / 220)))
    im = Image.composite(Image.new("RGB", im.size, (0, 0, 0)), im, band.resize(im.size)).convert("RGBA")
    sh = Image.new("RGBA", blk.size, (0, 0, 0, 0))
    sh.putalpha(blk.getchannel("A").point(lambda v: int(v * 0.75)))
    im.alpha_composite(sh.filter(ImageFilter.GaussianBlur(14)), (x + 6, y + 10))
    im.alpha_composite(blk, (x, y))
    return im.convert("RGB")


for n, (w, h) in {"cover": (1200, 1800), "wide": (1840, 860), "hero": (3840, 1240)}.items():
    im = crop(w, h, 0.64 if n == "cover" else CX)
    if n == "cover":
        im = cover_text(im)
    im.save(os.path.join(OUT, n + ".jpg"), quality=88, optimize=True, progressive=True)
save(t, "logo.png")
for f in sorted(os.listdir(OUT)):
    print(f, Image.open(os.path.join(OUT, f)).size, os.path.getsize(os.path.join(OUT, f)) // 1024, "KB")
