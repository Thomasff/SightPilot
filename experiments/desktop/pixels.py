"""Pixel comparison and local text recognition for windows read mostly through pictures (see office.DeskEx).

Where a window has no useful accessibility tree, its pixels stand in for the view: settle waits until frames stop
changing, and the action result says where the picture changed and what text is there. This tells where, never
whether it is right; the model looks when it needs to. Thresholds checked on Excel and PowerPoint (vision README).
"""
import base64
import io
import json
import subprocess
import threading
from pathlib import Path

from PIL import ImageChops

NOISE = 20       # per-pixel gray difference below this is noise (subpixel text, compression, shading)
STILL_PX = 64    # changed pixels between two frames still counted as still: a blinking caret is about 2x20
CELL = 16        # changed pixels are grouped on a grid of this many pixels to find regions
GAP = 2          # changed cells this many cells apart belong to one region: the words of one text block
REGIONS = 3      # regions told, the largest first; the rest are only counted
ROOT = Path(__file__).resolve().parents[2]
OCR_PYTHON = ROOT/".lab/env/rapidocr/Scripts/python.exe"
OCR_SERVER = ROOT/"experiments/ocr/ocr_server.py"


def gray(img):
    return img.convert("L")


def mask(a, b):
    """Changed pixels between two gray frames of the same size, as a 0/255 image; None when the sizes differ."""
    if a.size != b.size:
        return None
    return ImageChops.difference(a, b).point(lambda v: 255 if v >= NOISE else 0)


def count(m):
    return m.histogram()[255]


def regions(m):
    """Boxes [l, t, r, b] around groups of changed grid cells (GAP cells apart at most) with their changed pixels,
    most first."""
    w, h = m.size
    cols, rows = -(-w//CELL), -(-h//CELL)
    grid = m.reduce(CELL) if w >= CELL and h >= CELL else m   # mean per cell: nonzero means some change
    if grid.size != (cols, rows):
        grid = grid.resize((cols, rows))
    px = grid.load()
    seen, out = set(), []
    for y in range(rows):
        for x in range(cols):
            if px[x, y] == 0 or (x, y) in seen:
                continue
            stack, cells = [(x, y)], []
            seen.add((x, y))
            while stack:
                cx, cy = stack.pop()
                cells.append((cx, cy))
                for nx in range(cx-GAP, cx+GAP+1):
                    for ny in range(cy-GAP, cy+GAP+1):
                        if 0 <= nx < cols and 0 <= ny < rows and (nx, ny) not in seen and px[nx, ny]:
                            seen.add((nx, ny))
                            stack.append((nx, ny))
            box = [min(c[0] for c in cells)*CELL, min(c[1] for c in cells)*CELL,
                   min(w, (max(c[0] for c in cells)+1)*CELL), min(h, (max(c[1] for c in cells)+1)*CELL)]
            out.append((box, count(m.crop(box))))
    out.sort(key=lambda r: -r[1])
    return out

ANSWER_S = 60   # for one answer of the OCR process: the desktop thread may be waiting for it, and with it every task from then on


class Reader:
    """The OCR child process (experiments/ocr/ocr_server.py), started on first use. Calls are serialised. If the
    environment is missing or the process fails, it says so once and reads nothing from then on."""

    def __init__(self):
        self.p, self.lock, self.broken, self.warming = None, threading.Lock(), None, False

    def _start(self):
        if not OCR_PYTHON.exists():
            raise OSError(f"missing {OCR_PYTHON}")
        self.p = subprocess.Popen([str(OCR_PYTHON), str(OCR_SERVER)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  stderr=subprocess.DEVNULL, encoding="ascii", creationflags=subprocess.CREATE_NO_WINDOW)
        if not json.loads(self._line() or "{}").get("ready"):
            raise OSError("ocr server did not start")

    def _line(self):
        """Its next line. A process that takes too long is ended; its output ends with it, and so does the wait."""
        limit = threading.Timer(ANSWER_S, self.p.kill)
        limit.start()
        try:
            return self.p.stdout.readline()
        finally:
            limit.cancel()

    def warm(self):
        """Start the process in the background so the first click does not wait for the models to load."""
        if self.warming:
            return
        self.warming = True
        threading.Thread(target=self.read, args=(None,), daemon=True).start()

    def read(self, img):
        """Lines of text in a PIL image: [{"text", "box", "score"}], boxes in its pixels. [] when unavailable."""
        with self.lock:
            if self.broken:
                return []
            try:
                if self.p is None:
                    self._start()
                if img is None:
                    return []
                buf = io.BytesIO()
                img.save(buf, "PNG")
                self.p.stdin.write(json.dumps({"png": base64.b64encode(buf.getvalue()).decode("ascii")}) + "\n")
                self.p.stdin.flush()
                reply = json.loads(self._line() or '{"error": "ocr server ended"}')
            except (OSError, ValueError) as err:
                self.broken = str(err)
                return []
            return reply.get("lines", [])

    def close(self):
        """For good: it reads nothing from then on."""
        with self.lock:
            self.broken = self.broken or "closed"
            if self.p is not None:
                try:
                    self.p.stdin.close()
                    self.p.wait(5)
                except (OSError, subprocess.TimeoutExpired):
                    self.p.kill()
