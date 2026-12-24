"""For real-core.test.mjs: the program itself (experiments\\host\\host.py), with a stand-in desktop and a scripted model. The
first task clicks A and then takes the whole process down in the middle of the next click; one that goes on says so."""
import asyncio
import os
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[3]/"experiments"/"host"))
import test_jobs as B  # noqa: E402
from test_host import H, click, slow  # noqa: E402


class Ex(B.JobEx):
    async def act(self, a, words):
        if a["target"] == "崩":
            os._exit(9)
        return await super().act(a, words)


class Desk(B.Desk):
    async def open(self, ui, target, setup, model):
        return Ex(ui)


class Model:
    url = name = "x"

    async def ask(self, messages, think, sink=None, purpose=None):
        await asyncio.sleep(0.3)
        told = str(messages[1:])
        if "【接着做】" in told:
            return dict(raw=slow(None, dict(text="从断的地方接着做完了"), plan=()))
        return dict(raw=slow(click("崩" if "已点击" in told else "A")))


H.Mic.serve = lambda mic: setattr(mic, "serving", asyncio.Future())   # never the real microphone
H.Desktop, H.connector = Desk, lambda: lambda setup, note: Model()
asyncio.run(H.main())
os._exit(0)
