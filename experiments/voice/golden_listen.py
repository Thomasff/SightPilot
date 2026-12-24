"""What Python makes of recorded voice, for the C# core to be checked against (app/src/AgentTests): what the voice detector finds
at each block, and the events of the whole ears.py while a recording plays in place of the microphone. Reads WAV files only: no
microphone, nothing to be heard, no llama-server (a stand-in tells which samples it was given). Needs the voices of synth.ps1 in
.lab/runs/voice/tts and the model of the detector. Run it again whenever Silero or main() in ears.py, or sherpa-onnx, changes.
.lab/env/voice/Scripts/python.exe golden_listen.py [seed] [folder] [recording ...]
With recordings, named as they are from .lab/runs/voice, only these are used, each as it is."""
import hashlib
import json
from pathlib import Path
import random
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
import threading
import time
import wave

import numpy as np

import ears as E
from bench import load

VOICE = Path(__file__).resolve().parents[2]/".lab/runs/voice"
MODELS = "E:/Develop/models"


def made(parts):
    """["wav", name, gain, noise, seed], or a part as in golden_ears.py"""
    from golden_ears import sound
    out = []
    for p in parts:
        if p[0] == "wav":
            x = load(VOICE/p[1])*np.float32(p[2])
            out.append(x+sound([["noise", len(x), p[3], p[4]]]) if p[3] else x)
        else:
            out.append(sound([p]))
    return np.concatenate(out)


def found(x):
    """[number of the block, talking, ended, paused] wherever something changed or was found"""
    vad, out, was = E.Silero(MODELS+"/k2-fsa/silero_vad.onnx"), [], False
    for i in range(len(x)//E.BLOCK):
        on, ended, paused = vad.step(x[i*E.BLOCK:(i+1)*E.BLOCK])
        if on != was or ended or paused:
            out.append([i, on, ended, paused])
        was = on
    return out


def heard(q):
    """The events of ears.py. "how": "wav" as --wav, "mic" as --mic, "serve" as --serve with the orders."""
    x = made(q["parts"])
    with tempfile.TemporaryDirectory() as d:
        f = Path(d)/"x.wav"
        with wave.open(str(f), "wb") as w:
            w.setparams((1, 2, E.RATE, 0, "NONE", ""))
            w.writeframes((np.clip(x, -1, 1)*32767).astype(np.int16).tobytes())
        how = dict(wav=["--wav", f], mic=["--mic", "--play", f], serve=["--serve", "--play", f])[q["how"]]
        p = subprocess.Popen([sys.executable, __file__, "--child", "--models", MODELS, "--llama", ".", *map(str, how)], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        lines = []
        reader = threading.Thread(target=lambda: lines.extend(p.stdout))
        reader.start()
        p.stdin.write("".join(json.dumps(o, ensure_ascii=False)+"\n" for o in q["orders"]).encode())
        p.stdin.flush()
        if q["how"] != "wav":
            while not lines:
                time.sleep(0.01)
            time.sleep(len(x)/E.RATE+1)
            p.stdin.close()
        assert p.wait() == 0
        reader.join()
    return [json.loads(line) for line in lines]


def child():
    import others

    class Told:
        def __init__(self, models, llama, threads):
            pass

        def warm(self, names=()):
            pass

        def __call__(self, sound, names):
            return hashlib.sha256(sound.tobytes()).hexdigest()[:6]+str(len(names))
    E.Qwen = Told
    others.Recording = lambda: lambda: set()
    sys.argv.remove("--child")
    E.main()


def silence(r, most):
    n = r.randint(0, int(most*E.RATE))
    return ["noise", n, r.choice([0.0003, 0.001, 0.004]), r.randint(0, 9999)] if r.random() < 0.6 else ["flat", n, 0]


def silero_cases(r, names):
    for name in names:
        yield [["flat", 8000+r.randint(0, 511), 0], ["wav", name, 1, 0, 0], ["flat", 16000, 0]]
    for _ in range(60):
        parts = [silence(r, 1)]
        for _ in range(r.randint(1, 5)):
            parts += [["wav", r.choice(names), r.choice([1, 1, 1.6, 0.4, 0.1, 0.03]), r.choice([0, 0, 0.002, 0.02, 0.1]), r.randint(0, 9999)], silence(r, r.choice([0.3, 0.7, 2]))]
            if r.random() < 0.2:
                parts.append(r.choice([["noise", 6000, 0.3, 1], ["click", 9000, 0.9, 2500], ["wave", 9000, 0.3, 900]]))
        yield parts+[["flat", 16000, 0]]
    for _ in range(4):   # longer than JOIN_S, with next to no pause
        yield [["wav", r.choice(names), 1, 0.01, k] for k in range(14)]+[["flat", 16000, 0]]


def listen_cases(r, names):
    for how in ["wav", "wav", "mic", "mic", "serve", "serve", "serve", "serve"]:
        parts = [["flat", r.randint(0, 9000), 0]]
        for _ in range(r.randint(2, 3)):
            parts += [["wav", r.choice(names), 1, 0, 0], ["flat", r.randint(2000, 26000), 0]]
        orders = [dict(names=r.sample(["保存", "撤消", "A1", "王珞珈", "a,b"], r.randint(1, 5)))]+([dict(listen=True)] if how == "serve" else [])
        yield dict(how=how, orders=orders if how != "wav" else [], parts=parts+[["flat", 16000, 0]])


def main():
    seed = int(sys.argv[1]) if len(sys.argv) > 1 else 1
    from golden_ears import save   # takes the folder from the same place
    if len(sys.argv) > 3:
        whole = [[["wav", name, 1, 0, 0], ["flat", 16000, 0]] for name in sys.argv[3:]]
        silero, listen = whole, [dict(how="mic", orders=[], parts=p) for p in whole]
    else:
        names = sorted("tts/"+f.name for f in (VOICE/"tts").glob("*.wav"))
        silero, listen = silero_cases(random.Random(f"silero {seed}"), names), list(listen_cases(random.Random(f"listen {seed}"), names))
    save("silero", ([p, found(made(p))] for p in silero))
    with ThreadPoolExecutor(8) as pool:
        save("listen", zip(listen, pool.map(heard, listen)))


if __name__ == "__main__":
    child() if "--child" in sys.argv else main()
