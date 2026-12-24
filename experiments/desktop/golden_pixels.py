"""What Python and PIL make of made-up pictures, for the C# core to be checked against (app/src/AgentTests, PixelsTest). Run it
again whenever pixels.py or Pillow changes.
python golden_pixels.py [seed] [folder]"""
import array
import base64
import hashlib
import json
import random
import sys
from pathlib import Path

from PIL import Image

import pixels as P

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
EDGES = [1, 2, 3, 7, 8, 14, 15, 16, 17, 31, 32, 33, 47, 48, 49, 63, 64, 65, 127, 128, 129, 160, 200, 255, 256, 257]


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p) + "\n")
    print(name, len(pairs))


def picture(o):
    """o: width, height, a few bytes repeated all over it (base64), and boxes filled with one value on top."""
    w, h, tile, boxes = o
    tile = base64.b64decode(tile)
    img = Image.frombytes("L", (w, h), (tile*(w*h//len(tile)+1))[:w*h])
    for l, t, r, b, v in boxes:
        img.paste(v, (l, t, r, b))
    return img


def brief(img):
    raw = img.tobytes()
    return [*img.size, base64.b64encode(raw).decode() if len(raw) <= 48 else hashlib.md5(raw).hexdigest()]


def tried(ask):
    try:
        return ask()
    except ValueError as err:
        return {"error": str(err)}


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def tile(values=None):
        n = r.choice([1, 1, 3, 17, 61, 97])
        return base64.b64encode(bytes(r.choice(values) if values else r.randrange(256) for _ in range(n))).decode()

    def side(narrow=0.0):
        return r.randint(1, 15) if r.random() < narrow else r.choice([r.choice(EDGES), r.randint(1, 700)])

    def boxes(w, h, most, value):
        out = []
        for _ in range(r.randint(0, most)):
            l, t = r.randrange(w), r.randrange(h)
            out.append([l, t, min(w, l+r.choice([1, 2, 5, 20, 90, 400])), min(h, t+r.choice([1, 2, 5, 20, 90, 400])), value()])
        return out

    gray = []
    for _ in range(400):
        w, h, more, raw = side(), r.randint(1, 9), r.choice([0, 0, 4, 12]), tile()
        gray.append([[w, h, 4*w+more, raw], None])
    for q, a in ((g[0], g) for g in gray):
        w, h, stride, raw = q
        raw = base64.b64decode(raw)
        a[1] = brief(P.gray(Image.frombuffer("RGB", (w, h), (raw*(stride*h//len(raw)+1))[:stride*h], "raw", "BGRX", stride, 1)))
    every = array.array("I", range(1 << 24)).tobytes()   # each color once
    gray.append([None, brief(P.gray(Image.frombuffer("RGB", (4096, 4096), every, "raw", "BGRX", 0, 1)))])
    save("pixels_gray", gray)

    diff = []
    for i in range(1200):
        narrow = 0.4 if i % 4 == 0 else 0
        w, h = (r.choice([1366, 1920, 2559, 3840]), r.choice([768, 1080, 1439, 2160])) if i % 100 == 99 else (side(narrow), side(narrow))
        if narrow and r.random() < 0.3:
            w, h = h, w
        base = tile()
        a = [w, h, base, boxes(w, h, 3, lambda: r.randrange(256))]
        b = [w, h, base if r.random() < 0.9 else tile(), a[3]+boxes(w, h, 12, lambda: r.choice([0, 255, r.randrange(256), 19, 20, 21]))]
        if r.random() < 0.03:
            b = [w+1, h, *b[2:]]
        m = P.mask(picture(a), picture(b))
        diff.append([[a, b], None if m is None else [brief(m), P.count(m), P.regions(m)]])
    save("pixels_diff", diff)

    # Pictures that are no masks, too: any value counts, and each place gets its share.
    parts = []
    for i in range(900):
        w, h = (side(0.8), side(0.8)) if i % 3 == 0 else (side(), side())
        o = [w, h, tile(r.choice([None, [0, 255], [0, 0, 0, 0, 1, 255], [0, 0, 0, 1, 2]])) if r.random() < 0.7 else "AA==", boxes(w, h, 6, lambda: r.choice([0, 1, 254, 255]))]
        img = picture(o)
        l, t = r.randint(-20, w+5), r.randint(-20, h+5)
        box = [l, t, l+r.randint(-1 if r.random() < 0.1 else 0, w+20), t+r.randint(-1 if r.random() < 0.1 else 0, h+20)]
        size = [r.randint(1, 40), r.randint(1, 40)] if r.random() < 0.7 else [-(-w//16), -(-h//16)]
        parts.append([[o, box, size], [brief(img.reduce(P.CELL)), P.count(img), P.regions(img), tried(lambda: brief(img.crop(box))), brief(img.resize(size))]])
    save("pixels_parts", parts)
    save("pixels_empty", [[[w, h], tried(lambda: P.regions(Image.new("L", (w, h), 255)))] for w in (0, 1, 5, 16, 40) for h in (0, 1, 5, 16, 40) if not w*h])


if __name__ == "__main__":
    main()
