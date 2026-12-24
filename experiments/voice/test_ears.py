import asyncio
import ctypes
import struct
import sys
import threading
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent.parent/"correction"))
import ears as E  # noqa: E402
from link import Link  # noqa: E402
from names import choose, written  # noqa: E402
from others import Others  # noqa: E402
from wake import addressed  # noqa: E402

B, CALL = E.BLOCK, E.Call


class Loud:
    """A detector by loudness, with the timing of the real one."""

    def __init__(self, gap=E.GAP_S):
        self.gap, self.n, self.on, self.start, self.quiet, self.run = gap, 0, False, 0, 0, 0
        self.short = Loud(E.DRAFT_S) if gap == E.GAP_S else None

    def step(self, block):
        if self.short:
            return *self._step(block), self.short._step(block)[1]
        return self._step(block)

    def _step(self, block):
        self.n += 1
        ended = []
        if np.abs(block).max() > 0.01:
            self.run, self.quiet = self.run+1, 0
            if not self.on and self.run*B >= E.NEED_S*E.RATE:
                self.on, self.start = True, (self.n-self.run)*B
        else:
            self.quiet, self.run = self.quiet+1, 0
            if self.on and self.quiet*B >= self.gap*E.RATE:
                self.on = False
                ended = [(self.start, (self.n-self.quiet)*B-self.start)]
        return self.on, ended


class EarsTest(unittest.TestCase):
    def setUp(self):
        self.events, self.heard, self.gate = [], [], threading.Event()
        self.gate.set()
        self.reply = lambda sound, names: "好"

        def recognize(sound, names):
            self.heard.append((len(sound)/E.RATE, names))
            text = self.reply(sound, names)
            self.gate.wait(5)
            return text
        self.ears = E.Ears(Loud, recognize, self.events.append)

    def sound(self, seconds, level=0.1):
        for _ in range(round(seconds*E.RATE/B)):
            self.ears.feed(np.full(B, level, np.float32))

    def quiet(self, seconds):
        self.sound(seconds, 0)

    def wait(self, n):
        end = time.monotonic()+3
        while len(self.events) < n and time.monotonic() < end:
            time.sleep(0.01)
        time.sleep(0.05)
        return [e["type"] for e in self.events if e["type"] != "draft"]

    def drafts(self):
        return [e["text"] for e in self.events if e["type"] == "draft"]

    def test_one_sentence(self):
        self.quiet(1); self.sound(0.5); self.quiet(1)
        self.assertEqual(self.wait(2), ["onset", "words"])
        self.assertAlmostEqual(self.heard[0][0], 0.5+2*E.PAD_S, delta=0.1)

    def test_click_is_no_voice(self):
        self.quiet(1); self.sound(0.1); self.quiet(1)
        self.assertEqual(self.wait(1), [])

    def test_recognized_once_from_the_short_pause_and_handed_over_after_the_long_one(self):
        self.quiet(1); self.sound(0.5); self.quiet(0.4); self.wait(2)
        self.assertEqual(self.events, [dict(type="onset"), dict(type="draft", text="好")])
        self.quiet(0.4)
        self.assertEqual(self.wait(3), ["onset", "words"])
        self.assertEqual(len(self.heard), 1)

    def test_going_on_after_a_short_pause_is_the_same_speech(self):
        self.reply = lambda sound, names: str(round(len(sound)/E.RATE-2*E.PAD_S))
        self.quiet(1); self.sound(1); self.quiet(0.4); self.wait(2)
        self.sound(1.6); self.quiet(0.4); self.wait(3); self.quiet(0.4)
        self.assertEqual(self.wait(4), ["onset", "words"])
        self.assertEqual((self.drafts(), self.events[-1]["text"]), (["1", "3"], "3"))

    def test_slow_recognition_of_a_draft_is_waited_for(self):
        self.gate.clear()
        self.quiet(1); self.sound(0.5); self.quiet(1)
        self.assertEqual(self.wait(1), ["onset"])
        self.gate.set()
        self.assertEqual(self.wait(3), ["onset", "words"])
        self.assertEqual(len(self.heard), 1)

    def test_drafts_that_came_too_late_are_skipped(self):
        self.gate.clear()
        self.quiet(1)
        for _ in range(4):
            self.sound(1); self.quiet(0.4)
        self.quiet(0.4); self.gate.set()
        self.assertEqual(self.wait(3), ["onset", "words"])
        self.assertLessEqual(len(self.heard), 2)

    def test_going_on_before_the_words_came_makes_one(self):
        self.gate.clear()
        self.quiet(1); self.sound(1); self.quiet(0.8); self.sound(1); self.quiet(1)
        self.gate.set()
        self.assertEqual(self.wait(3), ["onset", "onset", "words"])
        self.assertAlmostEqual(self.heard[-1][0], 2.8+2*E.PAD_S, delta=0.1)

    def test_talk_after_a_longer_pause_leaves_the_part_before_as_it_is(self):
        self.gate.clear()
        self.quiet(1); self.sound(3); self.quiet(2); self.sound(1); self.quiet(0.2)
        self.gate.set(); time.sleep(0.1)   # the first part gets done while the second is being said
        self.quiet(1); self.wait(3)
        self.assertEqual(self.events[-1], dict(type="words", text="好好"))
        self.assertEqual([round(s) for s, _ in self.heard], [4, 2])   # each once

    def test_going_on_after_the_words_came_makes_two(self):
        self.quiet(1); self.sound(1); self.quiet(0.8); self.wait(2)
        self.sound(1); self.quiet(1)
        self.assertEqual(self.wait(4), ["onset", "words"]*2)
        self.assertAlmostEqual(self.heard[-1][0], 1+2*E.PAD_S, delta=0.1)

    def test_long_talk_is_recognized_in_parts(self):
        self.gate.clear()
        self.quiet(1); self.sound(12); self.quiet(0.8); self.sound(12); self.quiet(1)
        self.gate.set()
        self.wait(3)
        self.assertEqual(self.events[-1], dict(type="words", text="好好"))

    def test_names_only_for_longer_speech(self):
        self.ears.names = ["Sheet2"]
        self.quiet(1); self.sound(0.5); self.quiet(1); self.wait(2)
        self.sound(2); self.quiet(1); self.wait(4)
        self.assertEqual([n for _, n in self.heard], [[], ["Sheet2"]])

    def test_list_of_names_written_out_is_not_believed(self):
        self.ears.names = ["Sheet2"]
        self.reply = lambda sound, names: "Sheet2"*20 if names else "停一下"
        self.quiet(1); self.sound(1.2); self.quiet(1); self.wait(2)
        self.assertEqual(self.events[-1], dict(type="words", text="停一下"))

    def test_no_words_loud_or_faint(self):
        self.reply = lambda sound, names: ""
        self.quiet(1); self.sound(0.5); self.quiet(1); self.wait(2)
        self.sound(0.5, 0.012); self.quiet(1)
        self.assertEqual(self.wait(4), ["onset", "unclear", "onset", "nothing"])

    def test_mute_drops_what_was_being_said(self):
        self.gate.clear()
        self.quiet(1); self.sound(0.5); self.quiet(1)
        self.ears.mute(True); self.gate.set()
        self.sound(1)
        self.assertEqual(self.wait(3), ["onset", "nothing"])
        self.ears.mute(False); self.quiet(1); self.sound(0.5); self.quiet(1)
        self.assertEqual(self.wait(4), ["onset", "nothing", "onset", "words"])

    def test_recognizer_failure_is_told(self):
        def fail(sound, names):
            raise RuntimeError
        self.reply = fail
        self.quiet(1); self.sound(0.5); self.quiet(1)
        self.assertEqual(self.wait(2), ["onset", "error"])
        self.reply = lambda sound, names: "好"
        self.sound(0.5); self.quiet(1)
        self.assertEqual(self.wait(4)[2:], ["onset", "words"])

    def test_fit(self):
        self.assertEqual(E.fit(["a,b", "x", "x", "", "y"*300, "z"]), ["a b", "x", "z"])


class MicrophoneTest(unittest.TestCase):
    def setUp(self):
        self.events, self.streams, self.heard = [], [], []
        test = self

        class Stream:
            def __init__(self, put):
                self.put, self.open = put, True
                test.streams.append(self)

            def close(self):
                self.open = False
        self.broken = False

        def source(put):
            if self.broken:
                raise OSError("x")
            return Stream(put)

        def recognize(sound, names):
            self.heard.append((len(sound)/E.RATE, names))
            return "好"
        self.mic = E.Microphone(source, Loud, recognize, self.events.append)
        threading.Thread(target=self.mic.run, daemon=True).start()
        self.addCleanup(self.mic.inbox.put, None)

    def order(self, **m):
        self.mic.inbox.put(m)
        time.sleep(0.05)

    def sound(self, seconds, level=0.1):
        for _ in range(round(seconds*E.RATE/B)):
            self.mic.inbox.put(np.full(B, level, np.float32))
        time.sleep(0.1)

    def kinds(self):
        return [e["type"] for e in self.events if e["type"] != "level"]

    def test_made_ready_without_opening_it(self):
        ready = []
        self.mic.recognize.warm = ready.append
        self.order(names=["A1"], warm=True)
        self.assertEqual((ready, self.streams), ([["A1"]], []))

    def test_it_is_open_only_while_needed(self):
        self.order(names=["A1"])
        self.assertEqual(self.streams, [])
        self.order(talk=True); self.sound(1.5)
        self.assertTrue(self.streams[0].open)
        self.order(talk=False)
        self.assertEqual(self.kinds(), [])   # the last sound is still on its way
        self.sound(0.3, 0)
        self.assertEqual((self.kinds(), self.streams[0].open), (["text"], False))
        self.assertAlmostEqual(self.heard[0][0], 1.75, delta=0.1)
        self.assertEqual(self.heard[0][1], ["A1"])
        levels = [e["level"] for e in self.events if e["type"] == "level"]
        self.assertTrue(12 <= len(levels) <= 17 and 0.5 < levels[0] < 1, levels)

    def test_thrown_away(self):
        self.order(talk=True); self.sound(1); self.order(talk=False, cancel=True)
        self.assertEqual((self.kinds(), self.heard, self.streams[0].open), ([], [], False))

    def test_from_the_moment_the_key_went_down(self):
        self.order(near=True); self.sound(0.2, 0); self.sound(0.2)
        self.order(talk=True); self.sound(0.3); self.order(talk=False); self.sound(0.3, 0)
        self.assertEqual((self.kinds(), "cut" in self.events[-1], self.streams[0].open), (["text"], False, False))
        self.assertAlmostEqual(self.heard[0][0], 0.95, delta=0.1)

    def test_while_listening_also_from_just_before_the_key(self):
        self.order(listen=True); self.sound(0.5, 0); self.sound(0.15)   # the key goes down in the middle of the first word
        self.order(near=True); self.sound(0.2); self.order(talk=True); self.sound(0.3); self.order(talk=False); self.sound(0.3, 0)
        self.assertEqual((self.events[-1]["type"], "cut" in self.events[-1]), ("text", False))
        self.assertAlmostEqual(self.heard[-1][0], 1.05, delta=0.1)
        # nor is the sound of the key itself taken for a word that began before
        self.sound(1, 0); self.order(near=True); self.sound(0.04); self.sound(0.4, 0)
        self.order(talk=True); self.sound(0.3); self.order(talk=False); self.sound(0.3, 0)
        self.assertEqual((self.events[-1]["type"], "cut" in self.events[-1]), ("text", False))

    def test_the_key_was_meant_for_something_else(self):
        self.order(near=True); self.sound(0.3); self.order(near=False)
        self.assertEqual((self.kinds(), self.heard, self.streams[0].open), ([], [], False))
        self.order(near=True); self.sound(2.2)   # nothing followed
        self.assertFalse(self.streams[1].open)

    def test_listening_goes_on_until_it_is_a_talk(self):
        self.order(listen=True); self.sound(0.5, 0)
        self.order(near=True); self.sound(0.3); self.order(near=False); self.sound(1, 0)
        self.assertEqual([k for k in self.kinds() if k != "draft"], ["ready", "onset", "words"])
        self.assertEqual(len(self.streams), 1)

    def test_talk_that_began_before_the_recording_is_told(self):
        self.order(talk=True); self.sound(0.5); self.order(talk=False); self.sound(0.3, 0)
        self.assertEqual(self.events[-1], dict(type="text", text="好", cut=True))
        self.order(listen=True); self.sound(0.5); self.sound(1, 0); self.sound(0.5); self.sound(1, 0)
        self.assertEqual([e.get("cut") for e in self.events if e["type"] == "words"], [True, None])

    def test_what_is_held_is_not_heard_twice(self):
        self.order(listen=True); self.sound(0.5, 0); self.sound(0.3)
        self.order(talk=True); self.sound(1); self.order(talk=False); self.sound(0.3, 0)
        self.assertEqual(self.kinds(), ["ready", "onset", "nothing", "text"])
        self.sound(1, 0); self.sound(0.5); self.sound(1, 0)
        self.assertEqual([k for k in self.kinds()[4:] if k != "draft"], ["onset", "words"])   # sound comes in too fast here to say whether there is a draft
        self.assertEqual((len(self.streams), self.streams[0].open), (1, True))
        self.order(listen=False)
        self.assertFalse(self.streams[0].open)

    def test_what_is_said_to_another_program_is_left_out(self):
        test, other = self, [None]

        class Beside:
            look = staticmethod(lambda at: other[0])
            allow = staticmethod(lambda: other.__setitem__(0, None))
        self.mic.inbox.put(None)
        self.mic = E.Microphone(self.mic.source, Loud, self.mic.recognize, test.events.append, Beside)
        threading.Thread(target=self.mic.run, daemon=True).start()
        self.order(listen=True); self.sound(0.5, 0); self.sound(0.3)
        other[0] = "微信输入法"
        self.sound(0.5); self.sound(1, 0)
        self.assertEqual(self.events, [dict(type="ready"), dict(type="onset"), dict(type="others", app="微信输入法"), dict(type="nothing")])
        self.order(talk=True); self.sound(0.5, 0); self.sound(0.5); self.order(talk=False); self.sound(0.5, 0)   # to us, beyond doubt
        self.assertEqual(self.events[-1], dict(type="text", text="好"))
        self.order(anyway=True); self.sound(0.5, 0); self.sound(0.5); self.sound(1, 0)
        self.assertEqual([k for k in self.kinds()[5:] if k != "draft"], ["others", "onset", "words"])
        other[0] = "会议"
        self.sound(0.2, 0); self.order(listen=False); self.order(listen=True); self.sound(0.2, 0)
        self.assertEqual(self.kinds()[-3:], ["others", "ready", "others"])

    def test_failure_and_again(self):
        self.broken = True
        self.order(listen=True); self.order(talk=True)
        self.assertEqual(self.kinds(), ["error", "error"])
        self.broken = False
        self.order(listen=True)
        self.assertEqual(self.kinds()[2:], ["ready"])
        time.sleep(2.2)   # no sound comes
        self.assertEqual((self.kinds()[3:], self.streams[0].open), (["error"], False))

    def test_long_ones_are_cut_where_it_is_quiet(self):
        x = np.full(45*E.RATE, 0.1, np.float32)
        x[15*E.RATE:15*E.RATE+E.RATE//5] = 0
        got = E.parts(x)
        self.assertEqual(sum(map(len, got)), len(x))
        self.assertTrue(all(len(p) <= E.JOIN_S*E.RATE for p in got))
        self.assertAlmostEqual(len(got[0])/E.RATE, 15.1, delta=0.11)


class CleanedTest(unittest.TestCase):
    """The microphone opened as for a call, with devices in place of the ones of Windows."""

    def setUp(self):
        self.calls, self.plain, self.blocks = [], [], []
        self.fails = None   # where a call microphone fails: "open", "start" or "read"
        self.silent = False
        test = self

        class Call:
            def __init__(self):
                self.default, self.closed, self.n = True, False, 0
                self.fail("open")
                test.calls.append(self)

            def fail(self, at):
                if test.fails == at:
                    raise OSError(at)

            def start(self):
                self.fail("start")

            def read(self):
                self.fail("read")
                n, self.n = self.n, self.n if test.silent else self.n+200
                return np.arange(n, self.n, dtype=np.float32)

            def current(self):
                return self.default

            def close(self):
                self.closed = True

        class Plain:
            def __init__(self, put):
                self.closed = False
                test.plain.append(self)

            def close(self):
                self.closed = True
        for name, fake in (("Call", Call), ("plain", Plain), ("LOOK_S", 0.1)):
            patch = mock.patch.object(E, name, fake)
            patch.start()
            self.addCleanup(patch.stop)

    def open(self):
        stream = E.microphone(self.blocks.append)
        self.addCleanup(stream.close)
        return stream

    def wait(self, done):
        end = time.monotonic()+3
        while not done() and time.monotonic() < end:
            time.sleep(0.01)
        self.assertTrue(done())

    def test_the_same_blocks_as_ever_until_it_is_closed(self):
        stream = self.open()
        self.wait(lambda: len(self.blocks) >= 3)
        stream.close()
        n = len(self.blocks)
        self.assertEqual({(b.dtype, b.shape) for b in self.blocks}, {(np.dtype(np.float32), (B,))})
        np.testing.assert_array_equal(np.concatenate(self.blocks), np.arange(n*B))
        time.sleep(0.05)
        self.assertEqual((len(self.blocks), self.calls[0].closed, self.plain), (n, True, []))

    def test_opened_as_before_where_windows_does_not_offer_it(self):
        self.fails = "open"
        self.assertIs(self.open(), self.plain[0])
        self.fails = "start"
        self.assertIs(self.open(), self.plain[1])
        self.assertTrue(self.calls[0].closed)

    def test_goes_on_with_the_new_default(self):
        stream = self.open()
        self.wait(lambda: self.blocks)
        self.calls[0].default = False   # a headset was plugged in
        self.wait(lambda: len(self.calls) == 2)
        self.assertTrue(self.calls[0].closed)
        n = len(self.blocks)
        self.wait(lambda: len(self.blocks) > n)
        self.fails, self.calls[1].default = "open", False   # and one that is only to be had as before
        self.wait(lambda: self.plain)
        stream.close()
        self.assertTrue(self.calls[1].closed and self.plain[0].closed)

    def test_goes_on_as_before_when_no_sound_comes(self):
        self.silent = True
        stream = self.open()
        self.wait(lambda: self.plain)
        self.fails = "read"   # nor when it breaks at once: that would go round and round
        self.open()
        self.wait(lambda: len(self.plain) == 2)
        stream.close()
        self.assertEqual((len(self.calls), all(c.closed for c in self.calls), self.plain[0].closed), (2, True, True))

    def test_no_microphone_left(self):
        stream = self.open()
        self.wait(lambda: self.blocks)
        with mock.patch.object(E, "plain", side_effect=OSError):
            self.fails = "open"
            self.calls[0].default = False
            self.wait(lambda: self.calls[0].closed)
            time.sleep(0.05)
            stream.close()   # no sound comes any more, which Microphone tells

    def test_what_windows_says_it_does_to_the_sound(self):
        other = E.guid("6F64ADBF-8211-11E2-8C70-2C27D7F001FA").raw

        def offered(*effects):
            data = b"".join(i+struct.pack("<Ii", 0, on) for i, on in effects)

            def call(n, at, count):
                self.assertEqual(n, 5)
                at._obj.value, count._obj.value = E.ole.CoTaskMemAlloc(len(data)+1), len(effects)
                ctypes.memmove(at._obj.value, data, len(data))
                return 0
            return E.cancels(SimpleNamespace(call=call))
        E.ole.CoTaskMemAlloc.restype = ctypes.c_void_p
        self.assertEqual([offered(), offered((other, 1)), offered((other, 1), (E.ECHO.raw, 1)), offered((E.ECHO.raw, 0))], [False, False, True, False])

    def test_the_packets_of_windows(self):
        packets = [(np.arange(3, dtype=np.float32), 0), (np.ones(2, np.float32), 2)]   # 2: silent, whatever is in it
        given = []

        def call(n, *args):
            if n == 3:
                at, count, flags, *_ = args
                x, flags._obj.value = packets[0]
                at._obj.value, count._obj.value = x.ctypes.data, len(x)
            else:
                given.append((n, *args))
                packets.pop(0)
            return 0
        mic = object.__new__(CALL)
        mic.sound = SimpleNamespace(call=call, number=lambda n: len(packets))
        np.testing.assert_array_equal(mic.read(), [0, 1, 2, 0, 0])
        self.assertEqual((given, len(mic.read())), ([(4, 3), (4, 2)], 0))
        mic.sound = SimpleNamespace(call=lambda *args: -2004287484, number=lambda n: 1)   # it was unplugged
        self.assertRaises(OSError, mic.read)


class OthersTest(unittest.TestCase):
    def looks(self, *steps):
        """steps: (who records, how many tenths of a second), or "allow". The names told of, one after the other."""
        now, n, got = set(), 0, [None]
        others = Others(lambda: now, lambda p: f"P{p}")
        for step in steps:
            if step == "allow":
                others.allow()
                continue
            now = set(step[0])
            for _ in range(step[1]):
                n += 1
                if (name := others.look(n/10)) != got[-1]:
                    got.append(name)
        return got[1:]

    def test_short_ones_do_not_count(self):
        self.assertEqual(self.looks([[1], 2], [[], 1], [[1], 2], [[], 9]), [])
        self.assertEqual(self.looks([[1], 9], [[], 3], [[1], 9], [[], 9]), ["P1", None])   # a short stop does not end it

    def test_allowed_until_it_stops(self):
        self.assertEqual(self.looks([[1], 9], "allow", [[1], 9], [[1, 2], 9], [[1], 9], [[], 9], [[1], 9]), ["P1", None, "P2", None, "P1"])


class QwenTest(unittest.TestCase):
    def setUp(self):
        self.asked, self.gate, self.broken = [], threading.Event(), 0
        self.gate.set()
        self.q = q = E.Qwen(Path("."), Path("."), 4)
        q._start = lambda: q.lists or q.lists.update({1: "", 2: "", 3: ""})
        q._stop = lambda: self.asked.append("stop")

        def send(method, path, body):
            self.gate.wait(5)
            content = [m["content"] for m in body["messages"]]
            self.asked.append((body["id_slot"], content[0], len(content) > 1))
            if self.broken:
                self.broken -= 1
                raise OSError
            return dict(choices=[dict(message=dict(content=" 好 "))])
        q._send = send
        self.sound = np.zeros(1600, np.float32)

    def test_every_list_keeps_its_slot(self):
        for names in ([], ["甲", "乙"], ["丙", "丁"], ["戊", "己"], ["甲", "乙"], ["庚", "辛"], ["丙", "丁"], []):
            self.assertEqual(self.q(self.sound, names), "好")
        self.assertEqual([slot for slot, *_ in self.asked], [0, 1, 2, 3, 1, 2, 3, 0])   # the one not used for longest goes

    def test_a_list_a_little_changed_takes_the_slot_of_the_old_one(self):
        for names in (["保存", "撤消", "A1"], ["丙"], ["保存", "撤消", "B7"]):
            self.q(self.sound, names)
        self.assertEqual([slot for slot, *_ in self.asked], [1, 2, 1])

    def test_names_are_computed_ahead_once_and_after_what_waits(self):
        self.gate.clear()
        t = [threading.Thread(target=self.q, args=(self.sound, [])) for _ in range(2)]
        t[0].start(); time.sleep(0.05); t[1].start(); time.sleep(0.05)
        self.q.warm(["旧"]); self.q.warm(["甲"]); time.sleep(0.05)
        self.gate.set(); time.sleep(0.1)
        self.assertEqual(self.asked, [(0, "", True)]*2+[(1, "甲", False)])
        self.q.warm(["甲"]); time.sleep(0.05)
        self.assertEqual(len(self.asked), 3)

    def test_started_anew_once_when_it_fails(self):
        self.broken = 1
        self.assertEqual((self.q(self.sound, []), self.asked.count("stop")), ("好", 1))
        self.broken = 2
        with self.assertRaises(OSError):
            self.q(self.sound, [])
        self.assertEqual(self.q(self.sound, []), "好")   # not stuck


class NamesTest(unittest.TestCase):
    def setUp(self):
        self.window = SimpleNamespace(name="*销售.xlsx - Excel", type="窗口", ctype=50032, value="", parent=None)

    def nodes(self, *rows):
        return [self.window]+[SimpleNamespace(name=n, type=t, ctype=c, value=v, parent=self.window) for n, t, c, v in rows]

    def test_buttons_first_then_what_changes(self):
        got = choose(self.nodes(("A1", "", 50029, "姓名"), ("B1", "", 50029, ""), ("C1", "", 50029, "x"), ("D1", "", 50029, "x"), ("E1", "", 50029, "x"),
                                ("Ribbon", "窗格", 50033, ""), ("就绪", "文本", 50020, ""), ("王珞珈", "列表项", 50007, ""), ("Sheet2", "工作表标签", 0, ""),
                                ("保存(S)", "按钮", 50000, ""), ("查找...", "按钮", 50000, ""), ("Sheet2", "按钮", 50000, ""), ("长"*21, "按钮", 50000, "")))
        self.assertEqual(got, ["保存", "查找", "销售.xlsx", "Excel", "Sheet2", "王珞珈", "A1", "C1", "D1"])

    def test_content_is_not_crowded_out(self):
        got = choose(self.nodes(*((f"按钮{i}", "按钮", 50000, "") for i in range(50)), ("报告", "列表项", 50007, ""), ("A1", "", 50029, "x")))
        self.assertEqual((len(got), got[0], got[-4:]), (32, "按钮0", ["销售.xlsx", "Excel", "报告", "A1"]))
        english = [("Save", "按钮", 50000, "")]*2+[(f"Button {i}", "按钮", 50000, "") for i in range(50)]
        self.assertIn("王珞珈", choose(self.nodes(*english, *((f"王珞珈{'' if not i else chr(0x4e00+i)}", "列表项", 50007, "") for i in range(20)))))

    def test_the_users_words_come_first_and_leave_room(self):
        words = {"*": ["周会"], "weixin": [f"联系人{i}" for i in range(30)], "excel": ["老报表"]}
        during, idle = written(words, "weixin", True), written(words, "excel", False)
        self.assertEqual((len(during), during[:2]), (20, ["周会", "联系人0"]))
        self.assertEqual((len(idle), idle[:3]), (32, ["周会", "老报表", "联系人0"]))
        got = choose(self.nodes(*((f"按钮{i}", "按钮", 50000, "") for i in range(50)), ("周会", "列表项", 50007, "")), during)
        self.assertEqual((got[:20], len(got), got[-2:]), (during, 32, ["销售.xlsx", "Excel"]))

    def test_nothing_of_the_status_bar(self):
        bar = SimpleNamespace(name="", type="状态栏", ctype=50017, value="", parent=self.window)
        button = SimpleNamespace(name="缩放 104%", type="按钮", ctype=50000, value="", parent=bar)
        self.assertEqual(choose([self.window, bar, button]), ["销售.xlsx", "Excel"])


class LinkTest(unittest.TestCase):
    def test_goes_to_the_task_or_starts_one(self):
        class S:
            status, did = None, []
            hear = lambda s: s.did.append("hear")
            misheard = lambda s: s.did.append("misheard")
            say = lambda s, t, voice: s.did.append((t, voice))
        started = []
        k = Link(started.append)
        k.on(dict(type="onset")); k.on(dict(type="words", text="开始"))
        self.assertEqual(started, ["开始"])
        k.session = S()
        for e in ("onset", "nothing", "onset", "draft", "unclear"):
            k.on(dict(type=e))
        self.assertEqual(k.session.did, ["hear", "misheard", "hear"])   # unclear: stays stopped
        k.resume(); k.on(dict(type="words", text="改"))
        self.assertEqual(k.session.did[3:], ["misheard", ("改", True)])
        k.session.status = "done"
        k.on(dict(type="words", text="再来"))
        self.assertEqual(started, ["开始", "再来"])

    def test_without_a_task_the_words_are_judged_first(self):
        async def go():
            asked, started, shown, answers = [], [], [], [True, False, None]

            async def judge(texts):
                asked.append(texts)
                await asyncio.sleep(0.02)
                return answers.pop(0)
            k = Link(started.append, lambda e: shown.append(e["type"]), judge)
            k.on(dict(type="onset")); k.on(dict(type="words", text="帮我把"))
            await asyncio.sleep(0)
            self.assertEqual(asked, [["帮我把"]])
            k.on(dict(type="onset")); await asyncio.sleep(0.05)   # goes on talking: no answer is waited for
            self.assertEqual(started, [])
            k.on(dict(type="draft", text="第")); k.on(dict(type="words", text="第二行删掉")); await asyncio.sleep(0.05)
            self.assertEqual((asked[-1], started), (["帮我把", "第二行删掉"], ["帮我把第二行删掉"]))
            k.on(dict(type="words", text="吃饭了")); await asyncio.sleep(0.05)
            k.on(dict(type="onset")); k.on(dict(type="nothing")); await asyncio.sleep(0.05)
            self.assertEqual((len(started), shown[-3:], len(asked)), (1, ["ignored", "onset", "nothing"], 3))
            k.on(dict(type="words", text="关掉")); k.on(dict(type="onset")); k.on(dict(type="nothing"))
            await asyncio.sleep(0.05)
            self.assertEqual((len(started), shown[-1]), (1, "unjudged"))
        asyncio.run(go())


class WakeTest(unittest.TestCase):
    def ask(self, *replies, **more):
        seen = []

        def call(reply):
            async def f(msgs):
                seen.append(msgs)
                if reply is None:
                    raise OSError
                return reply
            return f
        return asyncio.run(addressed([call(r) for r in replies], ["喂"], **more)), seen

    def test_the_next_model_is_asked_when_one_fails_or_talks_nonsense(self):
        self.assertEqual([self.ask(*r)[0] for r in (("是。",), ("否",), (None, "是"), ("好的", "否"), (None, ""), ())],
                         [True, False, True, False, None, None])

    def test_the_last_task_goes_along(self):
        self.assertIn("「删掉」，助手最后说「好了」", self.ask("是", last=("删掉", "好了"))[1][0][1]["content"])


if __name__ == "__main__":
    unittest.main()
