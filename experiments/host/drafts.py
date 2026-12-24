"""What the user will be asked or told, read from a reply still being written, so that they can read along."""
import json
import re
import time

EVERY_S = 0.05   # between two looks at the text so far
# Quotes inside a string are escaped, so this is never found in one.
START = re.compile(r'"do"\s*:\s*"(write|edit|run)"')
# The last string may be unfinished, but not in the middle of an escape.
FIELD = re.compile(r'\s*,\s*"(\w+)"\s*:\s*"((?:[^"\\]|\\(?:u[0-9a-fA-F]{4}|[^u]))*)("?)')


def written(raw):
    """The first file or command action in the text of a reply so far, with the string fields that follow its "do", the
    last perhaps unfinished; None while there is none. A path or folder is left out until it is whole."""
    m = START.search(raw)
    if not m:
        return None
    a, at = dict(do=m[1]), m.end()
    while f := FIELD.match(raw, at):
        try:
            text = json.loads(f'"{f[2]}"', strict=False)
        except ValueError:
            break
        if f[3] or f[1] not in ("path", "cwd"):
            a[f[1]] = text.encode("utf-16", "surrogatepass").decode("utf-16", "ignore")   # half an emoji
        at = f.end()
        if not f[3]:
            break
    return a


SAID = re.compile(r'"mark"\s*:\s*(?=[{"])|"do"\s*:\s*"mark"(?=\s*,)')
NAME = re.compile(r'[\s,{]*"(\w+)"\s*:\s*')
TEXT = re.compile(r'"((?:[^"\\]|\\(?:u[0-9a-fA-F]{4}|[^u]))*)')


def said(raw):
    """What a reply so far tells the user: its "text", perhaps unfinished, with the fields before it, which say where it
    goes; None while there is none."""
    m = SAID.search(raw)
    if not m:
        return None
    a, at = {}, m.end()
    if raw[at] != '"':   # else words alone
        while (n := NAME.match(raw, at)) and n[1] != "text":
            try:
                a[n[1]], at = json.JSONDecoder(strict=False).raw_decode(raw, n.end())
            except ValueError:
                return None
            if at == len(raw):   # a number may go on
                return None
        if not n:
            return None
        at = n.end()
    text = TEXT.match(raw, at)
    try:
        a["text"] = json.loads(f'"{text[1]}"', strict=False).encode("utf-16", "surrogatepass").decode("utf-16", "ignore") if text else ""
    except ValueError:
        return None
    return a if a["text"].strip() else None


class Sink(list):
    """Stands in for the list the core collects a streamed reply in; hear(text so far) now and then."""

    def __init__(self, sink, hear):
        super().__init__()
        self.sink, self.hear, self.next = sink, hear, 0

    def append(self, piece):
        super().append(piece)
        if self.sink is not None:
            self.sink.append(piece)
        if piece and time.monotonic() >= self.next:
            self.next = time.monotonic()+EVERY_S
            self.hear("".join(self))
