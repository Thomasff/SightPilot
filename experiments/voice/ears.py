"""The microphone: listening all the time (when someone starts talking, when they are done, what they said) and what is
said while the user holds to talk. See README.md.

Runs as a process of its own, one JSON object a line. The recognizer is a llama-server it starts at the first need (about
1.3 GB) and that ends with it. link.py and host/mic.py are the other end. The microphone is open only while it listens or the user holds.
  out  {"type":"ready"}    listening
       {"type":"onset"}    someone started talking; may come again before the words do
       {"type":"draft","text":...}   what was said up to a short pause, only to be shown; words or another draft follow
       {"type":"words","text":...}   what was said, all of it since the first onset. "cut":true if it began before the
                                     recording did: 不同意 without its first sound is 同意
       {"type":"nothing"}  no words after all
       {"type":"unclear"}  clearly a voice, but nothing could be made out
       {"type":"level","level":...}  while held: how loud it is, 0 to 1
       {"type":"text","text":...}    what was said while held, "cut" as above; empty if nothing could be made out
       {"type":"error","text":...}   the microphone or the recognizer failed; nothing is held any more, and the
                                     microphone is closed until the next order
       {"type":"others","app":...}   while listening: another program records and is what the user talks to, so it is left
                                     out as with "mute"; null once that is over. See others.py
  in   {"listen":true}     start or stop listening
       {"mute":true}       leave out what is said now, with the microphone open; what was being said is dropped
       {"anyway":true}     listen although others record, for as long as these do
       {"near":true}       the user may be about to: what is said from now on is kept for the talk that follows, or
                           dropped with {"near":false}. With the microphone open, also from just before
       {"talk":true}       the user holds to talk; {"talk":false} lets go, with "cancel":true to throw it away
       {"names":[...]}     names on screen now, to help with spelling

  python ears.py --models DIR --llama DIR --serve [--play FILE] | --mic | --wav FILE
    --serve waits for orders, --mic listens at once; --play is a recording in place of the microphone
    --wav listens to a recording at its own speed and ends with it
"""
import argparse
import base64
from collections import deque
import ctypes
from ctypes import wintypes
import http.client
import io
import json
import os
import queue
import socket
import struct
import subprocess
import sys
import threading
import time
import wave
from pathlib import Path

import numpy as np

from names import fit
from others import ALL, CAPTURE, ENUMERATOR, I_ENUMERATOR, Com, guid, ole

RATE = 16000
BLOCK = 512           # what the voice detector takes at a time, 32 ms
NEED_S = 0.15         # voice this long is someone talking; 0.2 missed a short 停
GAP_S = 0.6           # silence this long ends what is said; more of it may follow (see _start)
DRAFT_S = 0.3         # silence this long already starts recognizing; what comes out is only shown until GAP_S is over
PAD_S = 0.3           # of the recording kept on both sides: a bare 停 cut close came back empty
PLAIN_S = 1.0         # shorter speech goes without names: with them the recognizer may write out the list instead
JOIN_GAP_S = 1.5      # speech after a longer pause is recognized by itself, so what came before need not be done again
JOIN_S = 20           # speech is recognized in parts no longer than this (a slot of the recognizer has 1024 tokens for all)
SAME_S = 0.1          # the two detectors may differ by this much about where the same speech starts and ends
CLEAR_DB = -35        # louder speech without a word is asked about. A guess: coughs are as loud as words
CUT_S = 0.1           # speech this close to the start of a recording may have begun before it
CUT_DB = 20           # nor did a talk begin in quiet if its start is no fainter than this below its loudest part
BEFORE_S = 0.3        # with the microphone open anyway a talk has this much from before the key: many speak as they press it
NEAR_S = 2            # a talk that did not follow by then does not come any more
TAIL_S = 0.25         # recorded on after the user lets go: the last sound is still on its way
LEVEL_BLOCKS = 3      # one level for this many blocks, 0.1 s
LOOK_BLOCKS = 3       # and one look at who else records
FAINT_DB, FULL_DB = -50, -15   # shown as 0 and 1
CHARS_PER_S = 12      # nobody talks faster: a longer text is not what was said
POLL_S = 0.01         # how often new sound is asked for
LOOK_S = 1            # and whether the microphone is still the default one, and any sound came


class Ears:
    """feed() takes blocks of samples from one thread; emit(event) is called from that thread or the recognizing one,
    one event at a time and in order. detector() -> an object with step(block) -> (talking, ended, paused):
    ended and paused are [(start, length), ...] in samples since it was made, the pieces followed by GAP_S and by DRAFT_S
    of silence. recognize(samples, names) -> text."""

    def __init__(self, detector, recognize, emit):
        self.detector, self.recognize, self.emit = detector, recognize, emit
        self.lock = threading.Lock()
        self.jobs = queue.SimpleQueue()
        self.names, self.muted = [], False
        self._reset()
        self.turn = 0       # bumped by every onset: what is recognized for an earlier one is dropped
        threading.Thread(target=self._work, daemon=True).start()

    def _reset(self):
        self.vad = self.detector()
        self.blocks, self.first, self.n = [], 0, 0   # recent sound, the number of its first block, blocks so far
        self.talking = False
        self.pieces = []    # dict(start, end, text once recognized) of what was said and not handed over yet
        self.begun = self.draft = None   # where the speech that has not ended yet started; its last piece up to a pause

    def mute(self, on):
        with self.lock:
            if on == self.muted:
                return
            self.muted = on
            waiting = self.talking or self.pieces
            self.turn += 1
            self._reset()
            if waiting:
                self.emit(dict(type="nothing"))

    def feed(self, block):
        with self.lock:
            if self.muted:
                return
            self.blocks.append(block)
            self.n += 1
            talking, ended, paused = self.vad.step(block)
            if talking and not self.talking:
                self.turn += 1
                self.emit(dict(type="onset"))
            for start, length in ended:
                self.pieces = self._with(start, start+length)
                piece, d = self.pieces[-1], self.draft
                if d and all(abs(d[k]-piece[k]) <= SAME_S*RATE for k in ("start", "end")):
                    self.pieces[-1] = d   # recognized since the pause, or about to be
                self.begun = self.draft = None
            done = self.talking and not talking
            self.talking = talking
            if done and self.pieces:
                self._ask(self.pieces, False)
            for start, length in paused if talking else ():
                if self.begun is None:
                    self.begun = max(start, self.pieces[-1]["end"] if self.pieces else 0)
                pieces = self._with(self.begun, start+length)
                self.draft = pieces[-1]
                self._ask(pieces, True)
            if not talking and not self.pieces:
                keep = int(2*RATE/BLOCK)
                self.first += max(0, len(self.blocks)-keep)
                self.blocks = self.blocks[-keep:]
                if self.n > 3600*RATE/BLOCK:   # the detector counts samples in 32 bits
                    self._reset()

    def _with(self, start, end):
        """The pieces with this speech added. Words that follow before the ones ahead were handed over belong to them.
        After a short pause they are recognized again as one, since half a sentence is easily misheard."""
        last = self.pieces[-1] if self.pieces else None
        if last and start-last["end"] <= JOIN_GAP_S*RATE and end-last["start"] <= JOIN_S*RATE:
            return self.pieces[:-1]+[dict(start=last["start"], end=end, text=None)]
        return self.pieces+[dict(start=start, end=end, text=None)]

    def _ask(self, pieces, draft):
        self.jobs.put((self.turn, [(p, *self._cut(p["start"], p["end"])) for p in pieces], list(self.names), draft))

    def _cut(self, start, end):
        """(samples with PAD_S around, seconds and loudness of the speech itself)"""
        def part(a, b):
            a, b = max(a, self.first*BLOCK), min(b, self.n*BLOCK)
            i = a//BLOCK
            x = np.concatenate(self.blocks[i-self.first:(b+BLOCK-1)//BLOCK-self.first])
            return x[a-i*BLOCK:b-i*BLOCK]
        speech, pad = part(start, end), int(PAD_S*RATE)
        return part(start-pad, end+pad), len(speech)/RATE, 10*np.log10(np.mean(speech**2)+1e-9)

    def _work(self):
        while True:
            turn, parts, names, draft = self.jobs.get()
            if draft and not self.jobs.empty():
                continue   # what follows it covers this too
            try:
                for piece, sound, seconds, _ in parts:
                    if turn != self.turn:
                        break
                    if piece["text"] is None:
                        piece["text"] = self._text(sound, seconds, names)
                else:
                    self._done(turn, parts, draft)
            except Exception as err:
                if draft:
                    continue   # tried again with the words
                self._over(turn, dict(type="error", text=f"识别失败：{type(err).__name__}"))

    def _done(self, turn, parts, draft):
        text = "".join(p["text"] for p, *_ in parts)
        if draft:
            with self.lock:
                if text and turn == self.turn:
                    self.emit(dict(type="draft", text=text))
            return
        loud = max(db for *_, db in parts) > CLEAR_DB
        cut = parts[0][0]["start"] < CUT_S*RATE
        self._over(turn, dict(type="words", text=text, **(dict(cut=True) if cut else {})) if text else dict(type="unclear" if loud else "nothing"))

    def _over(self, turn, event):
        with self.lock:
            if turn == self.turn:   # else the user went on talking, or it was muted
                self.pieces = []
                self.emit(event)

    def _text(self, sound, seconds, names):
        return spell(self.recognize, sound, seconds, names)


def spell(recognize, sound, seconds, names):
    """seconds: how long the speech in it is."""
    text = recognize(sound, names if seconds >= PLAIN_S else [])
    if names and len(text) > 5+CHARS_PER_S*seconds:
        text = recognize(sound, [])
    return text


def parts(sound):
    """Pieces no longer than JOIN_S, cut where it is quietest."""
    step, out = RATE//10, []
    while len(sound) > JOIN_S*RATE:
        last = [sound[i:i+step] for i in range(JOIN_S*RATE//2, JOIN_S*RATE-step+1, step)]
        cut = JOIN_S*RATE//2 + step*int(np.argmin([np.mean(x**2) for x in last])) + step//2
        out.append(sound[:cut])
        sound = sound[cut:]
    return out+[sound]


class Microphone:
    """Both uses of it. Orders and sound come through one queue, so everything happens in order on the thread in run().
    source(put) -> an open stream that gives put() blocks of samples, with close(). detector, recognize, emit: see Ears.
    others() -> an others.Others, made on the thread in run()."""

    def __init__(self, source, detector, recognize, emit, others=None):
        self.source, self.detector, self.recognize, self.emit = source, detector, recognize, emit
        self.inbox = queue.SimpleQueue()
        self.stream = self.ears = None
        self.listening = self.told = self.muted = False
        self.held = self.left = None    # blocks recorded since the user holds; how many more after they let go
        self.near = None                # blocks recorded since the user may be about to hold
        self.recent = deque(maxlen=round(BEFORE_S*RATE/BLOCK))   # the newest blocks
        self.names = []
        self.others, self.other = others, None   # the name of the program that records beside us
        self.n = 0                      # blocks while listening

    def run(self):
        """Until None comes: the other end is gone, do not stay on the microphone."""
        self.others = self.others and self.others()
        while True:
            try:
                m = self.inbox.get(timeout=2 if self.stream else None)
            except queue.Empty:
                self._fail("麦克风没有声音传来，可能被拔掉了")
                continue
            if m is None:
                break
            if isinstance(m, dict):
                self._order(m)
            elif self.stream:
                self._sound(m)
        if self.stream:
            self.stream.close()

    def _order(self, m):
        self.names = fit(m["names"]) if "names" in m else self.names
        self.muted = bool(m.get("mute", self.muted))
        self.listening = bool(m.get("listen", self.listening))
        if m.get("anyway") and self.others:
            self.others.allow()
            self._look()
        if m.get("warm") and hasattr(self.recognize, "warm"):   # it is about to be needed for the first time
            self.recognize.warm(self.names)
        if "near" in m:
            self.near = list(self.recent) if m["near"] else None
        if m.get("talk"):
            self.held, self.near, self.left = self.near or list(self.recent), None, None
        elif "talk" in m and self.held is not None:
            if m.get("cancel"):
                self.held = None
            else:
                self.left = round(TAIL_S*RATE/BLOCK)
        self._settle()

    def _settle(self):
        need = self.listening or self.held is not None or self.near is not None
        if self.listening and not self.told:
            self.other = None
        if need and hasattr(self.recognize, "warm"):
            self.recognize.warm(self.names)
        if self.listening and not self.ears:
            self.ears = Ears(self.detector, self.recognize, self.emit)
        if self.ears:
            self.ears.names = self.names
            self.ears.mute(self.muted or not self.listening or self.held is not None or self.other is not None)
        if need and not self.stream:
            try:
                self.stream = self.source(self.inbox.put)
            except Exception as err:
                return self._fail(f"打不开麦克风：{err}")
        elif not need and self.stream:
            self.stream.close()
            self.stream = None
            self.recent.clear()
        if self.listening and not self.told:
            self.emit(dict(type="ready"))
        self.told = self.listening

    def _fail(self, text):
        if self.stream:
            self.stream.close()
        self.stream = self.held = self.near = None
        self.recent.clear()
        self.listening = self.told = False
        if self.ears:
            self.ears.mute(True)
        self.emit(dict(type="error", text=text))

    def _look(self):
        other = self.others.look(self.n*BLOCK/RATE)
        if other != self.other:
            self.other = other
            self.emit(dict(type="others", app=other))
            self._settle()

    def _sound(self, block):
        self.recent.append(block)
        if self.listening and self.others:
            self.n += 1
            if self.n % LOOK_BLOCKS == 0:
                self._look()
        if self.near is not None:
            self.near.append(block)
            if len(self.near)*BLOCK > NEAR_S*RATE:
                self.near = None
                self._settle()
        if self.held is None:
            if self.ears:
                self.ears.feed(block)
            return
        self.held.append(block)
        if self.left is None:
            if len(self.held) % LEVEL_BLOCKS == 0:
                db = 10*np.log10(np.mean(np.concatenate(self.held[-LEVEL_BLOCKS:])**2)+1e-9)
                self.emit(dict(type="level", level=round(float(np.clip((db-FAINT_DB)/(FULL_DB-FAINT_DB), 0, 1)), 2)))
            return
        self.left -= 1
        if self.left <= 0:
            sound, self.held = np.concatenate(self.held), None
            self.recent.clear()   # it is not to come in twice
            threading.Thread(target=self._write, args=(sound, self.names), daemon=True).start()
            self._settle()

    def _write(self, sound, names):
        try:
            text = "".join(spell(self.recognize, x, len(x)/RATE, names) for x in parts(sound))
            self.emit(dict(type="text", text=text, **(dict(cut=True) if text and self._cut(sound) else {})))
        except Exception as err:
            self.emit(dict(type="error", text=f"识别失败：{type(err).__name__}"))

    def _cut(self, sound):
        """Whether someone was already talking as the recording began. By loudness: the voice detector mostly misses it."""
        n = int(CUT_S*RATE)
        db = [10*np.log10(np.mean(sound[i:i+n]**2)+1e-9) for i in range(0, len(sound)-n+1, n)]
        return bool(db) and db[0] > max(db)-CUT_DB


class Silero:
    def __init__(self, path):
        import sherpa_onnx
        self.vads = []
        for gap in (GAP_S, DRAFT_S):
            cfg = sherpa_onnx.VadModelConfig()
            cfg.silero_vad = sherpa_onnx.SileroVadModelConfig(
                model=str(path), min_speech_duration=NEED_S, min_silence_duration=gap, max_speech_duration=JOIN_S)
            cfg.sample_rate = RATE
            self.vads.append(sherpa_onnx.VoiceActivityDetector(cfg, buffer_size_in_seconds=2*JOIN_S))

    def step(self, block):
        out = []
        for vad in self.vads:
            vad.accept_waveform(block)
            out.append([])
            while not vad.empty():
                out[-1].append((vad.front.start, len(vad.front.samples)))
                vad.pop()
        return self.vads[0].is_speech_detected(), *out


class Qwen:
    """Qwen3-ASR in a llama-server of our own, on the CPU. Started at the first need, which takes a few seconds, and again
    if it ended; warm() does that ahead, and computes the names ahead. Computing the names takes longer than the sound of
    a short sentence, so a slot of the server keeps them: slot 0 is for no names, each of the others for one list."""
    SLOTS = 4
    START_S, ANSWER_S = 60, 20

    def __init__(self, models, llama, threads):
        d = models/"ggml-org/Qwen3-ASR-0.6B-GGUF"
        self.command = [llama/"llama-server.exe", "-m", d/"Qwen3-ASR-0.6B-Q8_0.gguf", "-mm", d/"mmproj-Qwen3-ASR-0.6B-Q8_0.gguf",
                        "-dev", "none", "-ngl", "0", "-t", threads, "-np", self.SLOTS, "-c", 1024*self.SLOTS, "-cram", "0",
                        "--no-ui", "--host", "127.0.0.1", "--port"]
        self.server = self.port = None
        self.lists = {}         # slot: the names in it, the least recently used first
        self.timings = {}       # what the server says of the last request
        self.free = threading.Condition()
        self.busy, self.asked = False, 0   # someone uses the server; sounds waiting for it or in it
        self.ahead = None       # names to compute when nobody uses it
        self.worker = None

    def warm(self, names=()):
        with self.free:
            self.ahead = list(names)
            if not self.worker:
                self.worker = threading.Thread(target=self._warm, daemon=True)
                self.worker.start()
            self.free.notify_all()

    def _warm(self):
        while True:
            with self.free:
                self.free.wait_for(lambda: self.ahead is not None and not self.busy and not self.asked)
                names, self.ahead, self.busy = ",".join(self.ahead), None, True
            try:
                self._start()
                if names and names not in self.lists.values():
                    self._ask(names)
            except (OSError, http.client.HTTPException) as err:
                print("recognizer:", err, file=sys.stderr, flush=True)   # told when there is something to recognize
            finally:
                self._done()

    def _done(self):
        with self.free:
            self.busy = False
            self.free.notify_all()

    def __call__(self, sound, names):
        with self.free:   # both uses of the microphone share it
            self.asked += 1
            self.free.wait_for(lambda: not self.busy)
            self.busy = True
            self.asked -= 1
        try:
            for last in (False, True):
                try:
                    self._start()
                    return self._ask(",".join(names), sound)
                except (OSError, http.client.HTTPException):
                    self._stop()
                    if last:
                        raise
        finally:
            self._done()

    def _start(self):
        if self.server and self.server.poll() is None:
            return
        end_together()
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            self.port = s.getsockname()[1]
        self.server = subprocess.Popen([*map(str, self.command), str(self.port)], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                       stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
        self.lists = {slot: "" for slot in range(1, self.SLOTS)}
        end = time.monotonic()+self.START_S
        while True:
            try:
                self._send("GET", "/health")
                break
            except (OSError, http.client.HTTPException):
                if self.server.poll() is not None or time.monotonic() > end:
                    self._stop()
                    raise OSError("llama-server did not start")
                time.sleep(0.1)
        self._ask("", np.zeros(RATE, np.float32))   # the first one is slow

    def _stop(self):
        if self.server:
            self.server.kill()
            self.server.wait()
        self.server = None

    def _slot(self, names):
        if not names:
            return 0
        slot = next((s for s, had in self.lists.items() if had == names), None)
        if slot is None:   # the same window a little changed, or else the list not used for longest
            same = {s: len(os.path.commonprefix([had, names])) for s, had in self.lists.items()}
            slot = max(same, key=same.get)
            if same[slot] < len(names)/2:
                slot = next(iter(self.lists))
        self.lists.pop(slot)
        self.lists[slot] = names
        return slot

    def _ask(self, names, sound=None):
        """The text; without sound the names are only computed."""
        messages = [dict(role="system", content=names)]
        if sound is not None:
            f = io.BytesIO()
            with wave.open(f, "wb") as w:
                w.setparams((1, 2, RATE, 0, "NONE", ""))
                w.writeframes((np.clip(sound, -1, 1)*32767).astype(np.int16).tobytes())
            data = base64.b64encode(f.getvalue()).decode()
            messages.append(dict(role="user", content=[dict(type="input_audio", input_audio=dict(data=data, format="wav"))]))
        r = self._send("POST", "/v1/chat/completions", dict(messages=messages, temperature=0, max_tokens=1 if sound is None else 256,
                                                             cache_prompt=True, id_slot=self._slot(names)))
        self.timings = r.get("timings", {})
        return (r["choices"][0]["message"]["content"] or "").strip()

    def _send(self, method, path, body=None):
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=self.ANSWER_S)   # no proxy, unlike urllib
        try:
            c.request(method, path, body and json.dumps(body), {"Content-Type": "application/json"})
            r = c.getresponse()
            data = r.read()
            if r.status != 200:
                raise OSError(f"llama-server: {r.status}")
            return json.loads(data)
        finally:
            c.close()


_job = None


def end_together():
    """What this process starts from now on ends with it, however it ends."""
    global _job
    if _job:
        return

    class Limits(ctypes.Structure):   # JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        _fields_ = [("times", ctypes.c_int64*2), ("flags", wintypes.DWORD), ("sizes", ctypes.c_size_t*2), ("active", wintypes.DWORD),
                    ("affinity", ctypes.c_size_t), ("classes", wintypes.DWORD*2), ("io", ctypes.c_uint64*6), ("memory", ctypes.c_size_t*4)]
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.CreateJobObjectW.restype = k.GetCurrentProcess.restype = wintypes.HANDLE
    k.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
    k.SetInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
    k.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
    job, limits = k.CreateJobObjectW(None, None), Limits(flags=0x2000)   # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not (job and k.SetInformationJobObject(job, 9, ctypes.byref(limits), ctypes.sizeof(limits))
            and k.AssignProcessToJobObject(job, k.GetCurrentProcess())):
        raise ctypes.WinError(ctypes.get_last_error())
    _job = job   # never closed: Windows does it when this process is gone


def microphone(put):
    """The default microphone, without what this computer plays itself where Windows can take that out."""
    try:
        return Cleaned(put)
    except Exception as err:
        print("no echo cancellation:", err, file=sys.stderr, flush=True)
        return plain(put)


def plain(put):
    import sounddevice
    # The first device of MME is no device but whatever Windows has as the default now, also after a headset was plugged in.
    api = sounddevice.query_hostapis(0)
    stream = sounddevice.InputStream(device=api["devices"][0] if api["name"] == "MME" and api["devices"] else None, samplerate=RATE,
                                     channels=1, dtype="float32", blocksize=BLOCK, callback=lambda data, *_: put(data[:, 0].copy()))
    try:
        stream.start()
    except Exception:
        stream.close()
        raise
    return stream


I_CLIENT, I_SOUND = guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")
I_EFFECTS, I_DUCKING = guid("4460B3AE-4B44-4527-8676-7548A8ACD260"), guid("C789D381-A28C-4168-B28F-D3A837924DC3")
ECHO = guid("6F64ADBE-8211-11E2-8C70-2C27D7F001FA")   # AUDIO_EFFECT_TYPE_ACOUSTIC_ECHO_CANCELLATION


def done(com, n, *args):
    """Like Com.call(), but an error is raised."""
    if (error := com.call(n, *args)) < 0:
        raise OSError(f"COM {error & 0xffffffff:08x}")


def cancels(effects):
    """Whether the echo is among what Windows takes out of this stream now."""
    at, n = ctypes.c_void_p(), wintypes.UINT()
    done(effects, 5, ctypes.byref(at), ctypes.byref(n))
    found = ctypes.string_at(at.value, 24*n.value) if n.value else b""   # AUDIO_EFFECT: which, can it be switched, is it on
    ole.CoTaskMemFree(at)
    return any(which == ECHO.raw and on for which, _, on in struct.iter_unpack("<16sIi", found))


class Call:
    """The default microphone opened as for a call: only then does Windows take out what this computer plays, whatever
    program plays it. OSError if it does not do so here. Everything on one thread."""

    def __init__(self):
        ole.CoInitializeEx(None, 0)
        at = ctypes.c_void_p()
        ole.CoCreateInstance(ENUMERATOR, None, ALL, I_ENUMERATOR, ctypes.byref(at))
        self.devices = Com(at.value)
        device = self._default()
        self.id, self.client = self._id(device), device.get(3, I_CLIENT, ALL, None)
        done(self.client, 16, struct.pack("<IIii", 16, 0, 3, 0))   # AudioCategory_Communications
        # Windows converts it to float, mono, at our rate; it keeps up to a second for us.
        done(self.client, 3, 0, 0x88000000, 10_000_000, 0, struct.pack("<HHIIHHH", 3, 1, RATE, 4*RATE, 4, 32, 0), None)
        if not cancels(self.client.get(14, I_EFFECTS)):
            raise OSError("not offered for this microphone")
        done(self.client.get(14, I_DUCKING), 3, 1)   # a call turns down everything else that plays; this one is not to
        self.sound = self.client.get(14, I_SOUND)

    def _default(self):
        return self.devices.get(4, CAPTURE, 0)   # what the user chose for everything, not the one for calls

    def _id(self, device):
        at = device.number(5, out=ctypes.c_void_p)
        try:
            return ctypes.wstring_at(at)
        finally:
            ole.CoTaskMemFree(ctypes.c_void_p(at))

    def current(self):
        return self._id(self._default()) == self.id

    def start(self):
        done(self.client, 10)

    def read(self):
        """What was recorded since. OSError once the microphone is gone."""
        out = [np.zeros(0, np.float32)]
        while self.sound.number(5):
            at, n, flags = ctypes.c_void_p(), wintypes.UINT(), wintypes.DWORD()
            done(self.sound, 3, ctypes.byref(at), ctypes.byref(n), ctypes.byref(flags), None, None)
            silent = flags.value & 2 or not n.value
            out.append(np.zeros(n.value, np.float32) if silent else np.frombuffer(ctypes.string_at(at.value, 4*n.value), np.float32))
            done(self.sound, 4, n.value)
        return np.concatenate(out)

    def close(self):
        self.client.call(11)


class Cleaned:
    """The stream of a Call. When another microphone has become the default one, or this one is gone or gives no sound, it goes
    on with what is opened then: a Call stays with its microphone."""

    def __init__(self, put):
        self.put, self.over, self.next = put, threading.Event(), None
        opened = queue.SimpleQueue()
        self.thread = threading.Thread(target=self._run, args=(opened.put,), daemon=True)
        self.thread.start()
        if err := opened.get():
            raise err

    def _run(self, opened):
        mic = None
        try:
            mic = Call()
            mic.start()
        except Exception as err:
            if mic:
                mic.close()
            return opened(err)
        opened(None)
        rest, heard, looked = np.zeros(0, np.float32), False, time.monotonic()
        try:
            while not self.over.wait(POLL_S):
                rest = np.concatenate([rest, mic.read()])
                while len(rest) >= BLOCK:
                    self.put(rest[:BLOCK].copy())
                    rest, heard = rest[BLOCK:], True
                if time.monotonic()-looked >= LOOK_S:
                    if not heard or not mic.current():
                        break
                    looked = time.monotonic()
        except Exception as err:   # it was unplugged, mostly
            print("microphone lost:", err, file=sys.stderr, flush=True)
        mic.close()
        if not self.over.is_set():
            try:
                self.next = (microphone if heard else plain)(self.put)
            except Exception as err:   # no sound comes then, and Microphone tells
                print("no microphone:", err, file=sys.stderr, flush=True)

    def close(self):
        self.over.set()
        self.thread.join()   # nothing is put after this
        if self.next:
            self.next.close()


class Player:
    """A recording in place of the microphone: played from its start whenever it is opened, then silence."""

    def __init__(self, path, put):
        from bench import load
        self.x, self.put, self.over = load(path), put, threading.Event()
        threading.Thread(target=self._play, daemon=True).start()

    def _play(self):
        start, i = time.perf_counter(), 0
        while not self.over.wait(max(0, start+(i+BLOCK)/RATE-time.perf_counter())):
            block = self.x[i:i+BLOCK]
            self.put(np.pad(block, (0, BLOCK-len(block))))
            i += BLOCK

    def close(self):
        self.over.set()


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--models", type=Path, required=True)
    p.add_argument("--llama", type=Path, required=True, help="folder of llama-server.exe")
    p.add_argument("--threads", type=int, default=4)
    src = p.add_mutually_exclusive_group(required=True)
    src.add_argument("--serve", action="store_true")
    src.add_argument("--mic", action="store_true")
    src.add_argument("--wav", type=Path)
    p.add_argument("--play", type=Path)
    a = p.parse_args()
    out, sys.stdout = sys.stdout, sys.stderr   # nothing else may write between the events
    out.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    lock = threading.Lock()

    def emit(e):
        with lock:
            print(json.dumps(e, ensure_ascii=False), file=out, flush=True)
    recognize = Qwen(a.models, a.llama, a.threads)

    def orders(take, end=lambda: None):
        for line in sys.stdin:
            take(json.loads(line))
        end()

    def detector():
        return Silero(a.models/"k2-fsa/silero_vad.onnx")
    if a.wav:
        from bench import load
        recognize.warm()
        ears = Ears(detector, recognize, emit)
        recognize(np.zeros(RATE, np.float32), [])

        def take(m):
            ears.names = fit(m["names"]) if "names" in m else ears.names
        threading.Thread(target=orders, args=(take,), daemon=True).start()
        x = np.concatenate([load(a.wav), np.zeros(2*RATE, np.float32)])
        emit(dict(type="ready"))
        start = time.perf_counter()
        for i in range(0, len(x)-BLOCK, BLOCK):
            time.sleep(max(0, start+(i+BLOCK)/RATE-time.perf_counter()))
            ears.feed(x[i:i+BLOCK])
        time.sleep(3)   # the last words
        return
    if not a.play:
        import sounddevice  # noqa: F401   takes half a second, which the user would be talking into
    from others import Others, Recording, name
    mic = Microphone((lambda put: Player(a.play, put)) if a.play else microphone, detector, recognize, emit, lambda: Others(Recording(), name))
    threading.Thread(target=orders, args=(mic.inbox.put, lambda: mic.inbox.put(None)), daemon=True).start()
    if a.mic:
        mic.inbox.put(dict(listen=True))
    mic.run()


if __name__ == "__main__":
    main()
