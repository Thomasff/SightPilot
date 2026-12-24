"""The scripted user's hands for takeover trials: real input without desk.OURS, so the hooks take it as the user's.

An item's "hands": {"after_actions": k, "phase": "call" | "act", "do": [[verb, arg], ...], "go": true}
verbs: click (a name in the latest view, e.g. "D1"), key (a combination, e.g. "shift", "right", "esc"), type (text,
"\\n" for Enter). The steps start CALL_DELAY_S into the first model call after k successful actions (phase call), or
as action k+1 starts (phase act), STEP_S apart. go: press the product's continue button GO_S after the last step.
"""
import asyncio
import threading
import time

import desk
import view as V

STEP_S, GO_S, CALL_DELAY_S, TYPE_S = 0.3, 2.5, 0.15, 0.05


class UserHands:
    def __init__(self, spec, ex):
        self.spec, self.ex, self.session = spec, ex, None
        self.acted, self.fired = 0, False
        self.first = None    # monotonic time of the first input, for hands.Hands.ours
        self.started = None  # the same on the session clock (ms)
        self.error = None

    def hook(self, kind, e):
        if self.fired:
            return
        if kind == "acted" and e["ok"]:
            self.acted += 1
        k, phase = self.spec.get("after_actions", 0), self.spec["phase"]
        if (phase == "call" and kind == "call" and self.acted >= k) or (phase == "act" and kind == "act" and self.acted == k):
            self.fired = True
            loop = asyncio.get_running_loop()
            threading.Thread(target=self._play, args=(loop, CALL_DELAY_S if phase == "call" else 0.05), daemon=True).start()

    def _play(self, loop, wait):
        time.sleep(wait)
        try:
            for i, (verb, arg) in enumerate(self.spec["do"]):
                if i:
                    time.sleep(STEP_S)
                getattr(self, verb)(arg)
        except Exception as err:   # recorded with the trial; the session goes on either way
            self.error = f"{type(err).__name__}: {err}"
        if self.spec.get("go"):
            time.sleep(GO_S)
            loop.call_soon_threadsafe(self.session.go_on)

    def _mark(self):
        if self.first is None:
            self.first, self.started = time.monotonic(), self.session.ms()

    def click(self, name):
        n, why = V.find(self.ex.nodes, name)
        if n is None or not n.rect:
            raise ValueError(why or "no position")
        l, t, r, b = n.rect
        self._mark()
        desk.click_point((l+r)//2, (t+b)//2, extra=0)

    def key(self, combo):
        vks = [desk.VK[p] if p in desk.VK else desk.user32.VkKeyScanW(ord(p)) & 0xff for p in desk.canon(combo).split("+")]
        self._mark()
        desk.send([desk._kb(v, 0, desk.ext(v), 0) for v in vks] + [desk._kb(v, 0, desk.ext(v) | 2, 0) for v in reversed(vks)])

    def type(self, text):
        for ch in text:
            self._mark()
            if ch == "\n":
                self.key("enter")
            else:
                desk.send([desk._kb(0, ord(ch), 4, 0), desk._kb(0, ord(ch), 4 | 2, 0)])
            time.sleep(TYPE_S)
