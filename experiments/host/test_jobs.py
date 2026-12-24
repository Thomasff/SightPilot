"""Work in the background through the host: real crew, tools, backup and session; scripted models, stand-in desktop.
All files are made here, in a temporary folder, and nothing is put in the user's recycle bin."""
import asyncio
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

import test_host as T
from test_host import DONE, Desk, Ex, H, X, click, slow
import core
import jobs as J
import live_jobs as L


def hand(plan=(), **agent):
    return json.dumps(dict(json.loads(slow(None, plan=plan)), agent=agent), ensure_ascii=False)


def use(name, **args):
    return dict(content="", tool_calls=[dict(id=f"c{time.monotonic_ns()}", type="function", function=dict(name=name, arguments=json.dumps(args, ensure_ascii=False)))])


class Both(T.Script):
    """job: what the model of the jobs says, texts or messages with tool calls, with a delay if a tuple."""

    def __init__(self, *replies, job=()):
        super().__init__(*replies)
        self.job, self.heard = list(job), []

    async def chat(self, messages, tools, max_tokens=16000, purpose="work"):
        self.heard.append([dict(m) for m in messages])
        got = self.job.pop(0)
        got, delay = got if isinstance(got, tuple) else (got, 0.02)
        await asyncio.sleep(delay)
        got = got() if callable(got) else got
        message = dict(role="assistant", **(dict(content=got) if isinstance(got, str) else got))
        self.note(dict(at=1, input=100, cached=60, output=20, ms=300, firstMs=100))
        return dict(message=message, finish="tool_calls" if message.get("tool_calls") else "stop", ms=1, usage=dict(prompt_tokens=100, completion_tokens=20))


class JobEx(X.Commands, Ex):
    """Hands work over the way the real one does."""
    long_verbs, private, ui_ = {"run"}, (), property(lambda self: self.ui)
    for n in ("mail_since", "mail_urgent", "mail", "agent", "awaited", "at_work", "roster", "wait_agent"):
        locals()[n] = X.LiveEx.__dict__[n]
    del n
    free_verbs = {"wait"}

    def __init__(self, ui):
        super().__init__(ui)
        self.tools, self.crew = ui.tools(), ui.crew()
        self.shell = ui.shell(self.tools)

    def rules_told(self):
        return ""

    async def act(self, a, words):
        if a["do"] == "write":
            try:
                return True, await asyncio.to_thread(self.tools.write, a["path"], a["content"]), False
            except ValueError as err:
                return False, str(err), False
        return await super().act(a, words)

    async def wait_until(self, a, stopped):
        return await self.wait_agent(a, stopped)


class JobTest(T.HostTest):
    for name in [n for n in dir(T.HostTest) if n.startswith("test_")]:
        locals()[name] = None   # those of the base are not run again
    del name

    def setUp(self):
        tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name).resolve()/".SightPilot"
        self.work, self.bin = self.home.parent/"work", []
        for d in (self.home/"memory", self.home/"history", self.work):
            d.mkdir(parents=True)
        self.ini = self.work/"a.ini"
        self.ini.write_text("port=80\n")
        real = J.Backup
        for where, name, value in ((H.Mic, "serve", lambda mic: setattr(mic, "serving", asyncio.Future())),   # never the real microphone
                                   (J, "Backup", lambda folder, days: real(folder, days, recycle=lambda p: (self.bin.append(p), os.remove(p)))),
                                   (J.pythons, "describe", lambda env: "Python：没有"), (core, "ACTIVE_S", 0.0), (core, "MAIL_S", 0.6)):
            p = mock.patch.object(where, name, value)
            p.start()
            self.addCleanup(p.stop)

    def go(self, script, *timed, trusted=True, make=JobEx, **more):
        async def open_(desk, ui, target, s, model):
            desk.ex.append(make(ui))
            return desk.ex[-1]
        with mock.patch.object(Desk, "open", open_):
            h = self.play(script, (0, dict(type="conversation", id="k1", items=[])), (0.01, self.SAY), *timed,
                          setup=dict(home=str(self.home/"memory"), trustedDirs=[str(self.work)] if trusted else [], **more))
        self.addCleanup(h.parser.close)
        return h

    def jobs(self):
        return [[(j["id"], j["state"]) for j in m["jobs"]] for m in self.sent if m["type"] == "jobs"]

    def results(self):
        return [m["item"] for m in self.sent if m["type"] == "item" and m["item"]["kind"] == "result"]

    def answers(self):
        return {m["req"]: m.get("data", m.get("error")) for m in self.sent if m["type"] == "answer"}

    def edit(self, new="port=81"):
        return [use("read", path=str(self.ini)), use("edit", path=str(self.ini), old="port=80", new=new)]

    def test_sent_out_done_and_taken_back(self):
        m = Both(hand(task="端口改成 81", title="改端口"), job=[*self.edit(), "改好了：端口 81"])

        def undo():
            f = self.results()[0]["files"][0]
            self.host.handle(dict(type="file.diff", conversation="k1", id=f["id"], req=1))
            self.host.handle(dict(type="file.restore", conversation="k1", id=f["id"], req=2))
        self.go(m, (2.2, undo), (2.7, lambda: self.seen(self.ini)), (2.8, lambda: self.host.handle(dict(type="file.redo", conversation="k1", id=self.results()[0]["files"][0]["id"], req=3))))
        r = self.results()[0]
        self.assertEqual((r["text"], r["job"], [(f["path"], f["op"]) for f in r["files"]]), ("改好了：端口 81", "改端口", [(str(self.ini), "changed")]))
        self.assertEqual((self.was, self.ini.read_text()), ("port=80\n", "port=81\n"))
        self.assertEqual((self.answers()[2], self.answers()[3]), (dict(state="restored", touched=False), dict(state="changed", touched=False)))
        self.assertTrue(any(d["op"] == "add" and "81" in d["text"] for d in self.answers()[1]))
        self.assertEqual([m["files"][0]["state"] for m in self.sent if m["type"] == "files"], ["restored", "changed"])
        self.assertEqual(self.jobs()[-1], [])
        self.assertEqual([m["title"] for m in self.sent if m["type"] == "toast"], ["后台做完了"])   # not twice
        self.assertIn("「做事」", str(m.heard[0]))
        self.assertTrue((self.home/"history"/"k1"/"agents"/"a1.jsonl").exists())

    def seen(self, path):
        self.was = path.read_text()

    def test_what_follows_is_done_by_the_main_one(self):
        m = Both(hand(plan=("改", "重启"), task="改端口", then="重启软件"), slow(click("重启")), DONE, job=[*self.edit(), "改好了"])
        self.go(m)
        self.assertEqual([x for ex in self.desk.ex for x in ex.clicks], ["重启"])
        self.assertEqual(len(self.desk.ex), 1)   # it waited
        self.assertIn("改好了", str(m.asked[1][-3:]))
        self.assertTrue(any(x["type"] == "status" and x["status"].get("waiting") for x in self.sent))
        self.assertEqual(self.phases(), ["working", "done"])

    def test_what_follows_is_not_lost_when_only_the_plan_tells_of_it(self):
        m = Both(hand(plan=("改", "重启"), task="改端口"), slow(dict(do="wait", agent="a1"), plan=("改", "重启")), slow(click("重启")), DONE,
                 job=[(self.edit()[0], 0.6), self.edit()[1], "改好了"])
        self.go(m)
        self.assertEqual([x for ex in self.desk.ex for x in ex.clicks], ["重启"])
        self.assertIn("没写 then", str(m.asked[1][-3:]))

    def test_a_question_starts_a_task_that_answers_it(self):
        m = Both(hand(task="改端口"), hand(to="a1", tell="81"), slow(None, dict(text="在改"), plan=()),
                 job=[use("tell_main", text="改成几？", wait=True), *self.edit(), "改好了"])
        m.job[0] = (m.job[0], 0.6)
        self.go(m, (2.2, lambda: None))
        self.assertEqual(self.ini.read_text(), "port=81\n")
        self.assertIn("改成几？", m.asked[1][1]["content"])
        self.assertEqual(sum(k == "user" for k, _ in ((x["item"]["kind"], 0) for x in self.sent if x["type"] == "item")), 1)
        self.assertIn([("a1", "asking")], self.jobs())

    def stopped_in_words(self, how):
        m = Both(hand(task="改端口"), job=[(use("tell_main", text="改成几？", wait=True), 0.6), ("x", 5)])
        with mock.patch.object(J.Jobs, "due", lambda *a: None):
            self.go(m, (1.2, how))   # the main one is done by then
        self.assertEqual((self.host.jobs.crews["k1"].get("a1").state, self.jobs()[-1], len(m.asked), len(m.heard)), ("halted", [], 1, 1))
        self.assertEqual([t for k, t in self.items() if k == "user"], ["做事"])

    def test_stopped_by_typing(self):
        self.stopped_in_words(dict(type="say", text="停"))

    def test_stopped_in_place_of_an_answer(self):
        self.stopped_in_words(dict(type="job.answer", conversation="k1", id="a1", text="停止"))

    def test_stopped_by_voice(self):
        self.stopped_in_words(lambda: self.host.mic.event(dict(type="words", text="先停")))

    def test_the_user_answers_it_and_stops_it(self):
        m = Both(hand(task="改端口"), hand(), job=[(use("tell_main", text="改成几？", wait=True), 0.6), ("x", 5)])
        with mock.patch.object(J.Jobs, "due", lambda *a: None):
            self.go(m, (1.2, dict(type="job.answer", conversation="k1", id="a1", text="82")), (1.6, dict(type="stop")))
        self.assertEqual(m.heard[1][-1]["content"].count("82"), 1)
        self.assertIn(("user", "82"), self.items()[:-1])
        self.assertEqual(self.host.jobs.crews["k1"].get("a1").state, "halted")
        self.assertEqual(self.jobs()[-1], [])

    def test_done_while_another_conversation_is_open(self):
        m = Both(hand(task="改端口", then="重启软件"), slow(click("重启")), DONE, job=[(self.edit()[0], 0.6), self.edit()[1], "改好了"])
        self.go(m, (0.4, dict(type="conversation", id="k2", items=[])), (1.6, lambda: self.offered()),
                (1.7, dict(type="conversation", id="k1", items=[])), (1.8, dict(type="job.go", conversation="k1", id="a1", yes=True)))
        self.assertEqual(self.offer, [("a1", "offer")])
        self.assertEqual(next(m["conversation"] for m in self.sent if m["type"] == "item" and m["item"]["kind"] == "result"), "k1")
        self.assertEqual([x for ex in self.desk.ex for x in ex.clicks], ["重启"])
        self.assertNotIn(("notice", "已停止"), [(m["item"]["kind"], m["item"].get("text")) for m in self.sent if m["type"] == "item"])

    def offered(self):
        self.offer = self.jobs()[-1]

    def test_leaving_the_app_is_no_stop_of_the_users(self):
        m = Both(hand(task="t"), (slow(None, plan=()), 5), job=[(self.edit()[0], 5)])
        self.go(m, (0.4, dict(type="say", text="另外")), (0.6, dict(type="stop", quitting=True)), (0.7, self.offered), (0.8, dict(type="stop")), (1.0, lambda: None))
        self.assertEqual(self.offer, [("a1", "working")])
        self.assertEqual(self.crew().get("a1").state, "halted")

    def test_not_to_be_gone_on_with(self):
        m = Both(hand(task="改端口", then="重启软件"), job=[(self.edit()[0], 0.6), self.edit()[1], "改好了"])
        self.go(m, (0.4, dict(type="conversation", id="k2", items=[])), (1.6, dict(type="job.go", conversation="k1", id="a1", yes=False)))
        self.assertEqual(self.jobs()[-1], [])
        self.assertEqual(self.host.jobs.crews["k1"].waiting, [])
        self.assertTrue(any(m["type"] == "item" and "先不接着做" in str(m["item"].get("text")) for m in self.sent))

    def test_nothing_is_written_while_the_user_writes(self):
        m = Both(hand(task="改端口"), job=[*self.edit(), "改好了"])
        m.job[0] = (m.job[0], 0.4)
        self.go(m, (0.3, dict(type="input", focused=True, text=True)), (1.0, lambda: self.seen(self.ini)), (1.1, dict(type="input", focused=False)), (1.6, lambda: None))
        self.assertEqual((self.was, self.ini.read_text()), ("port=80\n", "port=81\n"))

    def test_a_caret_in_the_empty_box_holds_nothing_back(self):
        m = Both(hand(task="改端口"), job=[*self.edit(), "改好了"])
        m.job[0] = (m.job[0], 0.4)
        self.go(m, (0.3, dict(type="input", focused=True, text=False)), (1.6, lambda: None))
        self.assertEqual(self.ini.read_text(), "port=81\n")

    def test_a_folder_not_trusted_is_asked_for(self):
        m = Both(hand(task="改端口"), job=[*self.edit(), "改好了"])

        def answer():
            c = [x for x in self.sent if x["type"] == "confirms"][-1]["confirms"][0]
            self.card = c
            self.host.handle(dict(type="confirm", id=c["id"], yes=True, also=True))
        self.go(m, (1.0, answer), (1.5, lambda: None), trusted=False)
        self.assertEqual(self.ini.read_text(), "port=81\n")
        self.assertTrue(self.card["also"] and "后台：" in self.card["object"])
        self.assertIn(dict(type="trust", path=str(self.work)), [dict(x, path=os.path.realpath(x["path"])) if x["type"] == "trust" else x for x in self.sent])

    def test_the_question_of_a_stopped_one_goes_away(self):
        m = Both(hand(task="改端口"), job=[*self.edit(), "改好了"])
        self.go(m, (1.0, dict(type="job.stop", conversation="k1", id="a1")), (1.4, lambda: None), trusted=False)
        self.assertEqual([x["confirms"] for x in self.sent if x["type"] == "confirms"][-1], [])
        self.assertEqual(self.ini.read_text(), "port=80\n")

    def test_what_the_main_one_wrote(self):
        new = self.work/"b.txt"
        m = Both(slow(dict(do="write", path=str(new), content="x")), DONE, slow(None, plan=()))
        self.go(m, (0.9, lambda: self.host.handle(dict(type="file.restore", conversation="k1", id=self.results()[0]["files"][0]["id"], req=1))),
                (1.1, dict(type="say", text="还在吗")))
        r = self.results()
        self.assertEqual((len(r), r[0].get("text"), r[0]["files"][0]["op"], new.exists(), self.bin), (1, None, "new", False, [str(new)]))
        self.assertIn(f"新建了 {new}（用户已撤回）", m.asked[2][1]["content"])

    def test_a_command_that_ends_after_the_task(self):
        """What it said it would change is listed once it did."""
        m = Both(slow(dict(do="run", command=f"Start-Sleep 1; Set-Content -LiteralPath '{self.ini}' new", cwd=str(self.work), changes=[str(self.ini)], bg=True)), DONE)
        self.go(m, ("asking", self.yes()), (3.5, lambda: None), commands="ask")
        self.assertEqual([(f["path"], f["op"]) for r in self.results() for f in r["files"]], [(str(self.ini), "changed")])
        self.assertEqual(self.host.status["outcome"], "ok")

    def test_a_job_runs_commands(self):
        """Its long output is kept as a file it can read; one left running is waited for, and what it changed is listed."""
        command = f"1..3000 | % {{ 'line ' + $_ + (' ' * 20) }}; Start-Sleep 1; Set-Content -LiteralPath '{self.ini}' new"
        m = Both(hand(task="跑一下"), job=[use("run", command=command, cwd=str(self.work), changes=[str(self.ini)], bg=True), lambda: use("wait_run", run=self.number(m)),
                                       lambda: use("read", path=self.full(m), start=1500, end=1501), "跑完了"])
        for i in (1, 2):   # made once it is known what the one before gave
            m.job[i] = (m.job[i], 0.02)
        self.go(m, (1.0, self.yes()), (5.0, lambda: None), commands="ask", guard=False)
        self.assertIn("line 1500", m.heard[3][-1]["content"])
        self.assertEqual([(r["job"], [f["path"] for f in r["files"]]) for r in self.results()], [("跑一下", [str(self.ini)])])

    @staticmethod
    def number(m):
        return re.search(r"还在运行（(\w+)", m.heard[-1][-1]["content"])[1]

    @staticmethod
    def full(m):
        return re.search(r"[A-Z]:\\[^\n]*?outputs\\[^\s，。）]+\.txt", m.heard[-1][-1]["content"])[0]

    def test_old_ones_are_dropped(self):
        old, new = (self.home/"history"/"k0"/"outputs"/n for n in ("old.txt", "new.txt"))
        old.parent.mkdir(parents=True)
        for f in (old, new):
            f.write_text("x")
        os.utime(old, (1, 1))
        self.go(Both(slow(None, plan=())))
        self.assertEqual((old.exists(), new.exists()), (False, True))

    def test_without_a_key_the_background_is_not_held(self):
        h = self.play(Both(), (0, self.SAY), key=False)
        self.assertFalse(h.unread)

    def crew(self):
        return self.host.jobs.crews["k1"]

    def look(self, name):
        """Notes whether the jobs are held back and what the file is."""
        self.seen_at = getattr(self, "seen_at", {})
        return lambda: self.seen_at.update({name: (self.crew().held, self.ini.read_text())})

    def test_holding_to_talk_and_letting_go(self):
        m = Both(hand(task="t"), job=[(self.edit()[0], 0.5), self.edit()[1], "好了"])
        with mock.patch.object(T.M, "AFTER_TALK_S", 0.05):
            self.go(m, (0.35, lambda: self.host.mic.talk()), (0.9, self.look("held")), (0.95, lambda: self.host.mic.let_go(True)), (1.6, self.look("after")))
        self.assertEqual(self.seen_at, dict(held=(True, "port=80\n"), after=(False, "port=81\n")))

    def test_a_draft_left_behind_in_another_conversation(self):
        m = Both(hand(task="t"), job=[(self.edit()[0], 0.5), self.edit()[1], "好了"])
        self.go(m, (0.35, dict(type="input", text=True)), (0.5, dict(type="conversation", id="k2", items=[])), (1.5, self.look("after")))
        self.assertEqual(self.seen_at["after"], (False, "port=81\n"))

    def test_a_noise_before_the_words_are_understood(self):
        m = Both(hand(task="t"), (hand(to="a1", tell="8081"), 1.0), job=[(self.edit()[0], 0.6), self.edit()[1], self.edit("port=8081")[1], "好了"])
        self.go(m, (0.4, dict(type="say", text="用 8081")), (0.7, lambda: self.host.session.hear()), (0.8, lambda: self.host.session.misheard()), (1.1, self.look("noise")), (2.2, lambda: None))
        self.assertEqual(self.seen_at["noise"], (True, "port=80\n"))
        self.assertEqual(self.ini.read_text(), "port=8081\n")

    def test_words_that_go_to_nobody_keep_it_held(self):
        m = Both(hand(task="t"), hand(to="a9", tell="8081"), (hand(to="a1", tell="8081"), 0.6), slow(None, plan=()),
                 job=[(self.edit()[0], 0.6), self.edit("port=8081")[1], "好了"])
        self.go(m, (0.4, dict(type="say", text="用 8081")), (0.9, self.look("failed")), (2.0, lambda: None))
        self.assertEqual(self.seen_at["failed"], (True, "port=80\n"))
        self.assertIn("「用 8081」", str(m.heard[-1]))

    def test_a_question_waits_for_the_user_to_come_back(self):
        m = Both(hand(task="t"), hand(to="a1", tell="81"), slow(None, plan=()), job=[(use("tell_main", text="改成几？", wait=True), 0.6), *self.edit(), "好了"])
        self.go(m, (0.4, dict(type="conversation", id="k2", items=[])), (1.0, lambda: self.offered()), (1.1, dict(type="conversation", id="k1", items=[])), (2.2, lambda: None))
        self.assertEqual(self.offer, [("a1", "asking")])
        self.assertEqual(self.ini.read_text(), "port=81\n")

    def test_what_was_changed_before_the_app_closed_is_listed(self):
        m = Both(hand(task="t"), job=[*self.edit(), ("x", 5)])
        self.go(m, (0.9, self.leave))
        m = Both(job=["接着做完了"])
        with mock.patch.object(T.HostTest, "SAY", dict(type="job.resume", conversation="k1", id="a1")):
            self.go(m, (0.6, lambda: None))
        self.assertEqual([[f["path"] for f in r["files"]] for r in self.results()], [[str(self.ini)]])

    def test_another_conversation_ends_what_goes_on(self):
        m = Both((slow(click("A")), 1.5), slow(click("B")), DONE)
        self.go(m, (0.4, dict(type="conversation", id="k2", items=[])), (0.5, dict(type="say", text="点 B")))
        self.assertEqual(self.desk.ex[-1].clicks, ["B"])
        self.assertNotIn("做事", str(m.asked[1][1:]))

    def test_deleting_is_refused_while_a_command_runs(self):
        m = Both(slow(dict(do="run", command=f"Start-Sleep 1; Set-Content -LiteralPath '{self.ini}' new", cwd=str(self.work), changes=[str(self.ini)], bg=True)), DONE)
        steps = [lambda: self.host.commands.live(), lambda: 7 in self.answers() and not self.host.commands.live(), lambda: 8 in self.answers()]

        def close(req=7):
            if steps[0]():
                steps.pop(0)
                if steps:
                    self.host.handle(dict(type="job.close", conversation="k1", req=req))
                    req += 1
            self.early = bool(steps)
            if steps:
                self.host.loop.call_later(0.05, close, req)
        self.go(m, ("asking", self.yes()), (0.1, close), commands="ask")
        self.assertIn("还有命令在跑", self.answers()[7])
        self.assertIsNone(self.answers()[8])

    def test_a_folder_no_longer_trusted(self):
        m = Both(hand(task="t"), job=[(self.edit()[0], 0.3), (self.edit()[1], 0.4), "好了"])
        self.go(m, (0.45, dict(type="setup", trustedDirs=[])), (1.2, dict(type="job.stop", conversation="k1", id="a1")), (1.4, lambda: None))
        self.assertEqual(self.ini.read_text(), "port=80\n")

    def test_the_executor_of_the_desktop(self):
        """Its own class, whose names can hide those of its parents, over a pretended window."""
        state = {"主题": "浅色", "端口": "8080", "版本号": "", "状态": "", "log": []}
        pool = ThreadPoolExecutor(1)
        self.addCleanup(pool.shutdown)
        for where, name in L.SHUT:
            p = mock.patch.object(where, name, L.shut)
            p.start()
            self.addCleanup(p.stop)
        other = self.work/"b.txt"
        m = Both(slow(dict(do="run", command=f"Set-Content -LiteralPath '{other}' new", cwd=str(self.work), changes=[str(other)])),
                 *2*[json.dumps(dict(json.loads(slow(click("深色"))), agent=dict(task="端口改成 81", title="改端口", then="点重启")), ensure_ascii=False)],   # the fast layer may not, so it is asked again
                 slow(dict(do="wait", agent="a1", s=20)), slow(click("重启")), DONE, *[DONE]*3, job=[(self.edit()[0], 0.4), self.edit()[1], "改好了"])
        self.go(m, ("asking", self.yes()), (4.0, lambda: None), commands="ask",
                make=lambda ui: L.SimEx(pool, ui, ui.tools(), self.home/"memory", state))
        self.assertEqual((state["主题"], state["状态"], other.exists(), self.ini.read_text()), ("深色", "已重启", True, "port=81\n"))
        self.assertEqual({f["path"] for r in self.results() for f in r.get("files", ())}, {str(self.ini), str(other)})

    def test_a_conversation_about_to_be_deleted(self):
        m = Both(hand(task="改端口"), job=[(self.edit()[0], 5)])
        self.go(m, (0.6, dict(type="job.close", conversation="k1", req=7)), (0.9, lambda: None))
        self.assertIn(7, self.answers())
        self.assertNotIn("k1", self.host.jobs.crews)
        self.assertEqual(self.jobs()[-1], [])

    def test_closing_the_app_leaves_it_to_be_gone_on_with(self):
        m = Both(hand(task="改端口"), job=[(self.edit()[0], 5)])
        self.go(m, (0.6, self.leave))
        crew = J.Crew(self.home/"history"/"k1", None)
        self.assertEqual(crew.get("a1").state, "left")

    def test_what_was_left_is_told_of_in_a_new_conversation(self):
        def kept(conversation, state, days=0):
            f = self.home/"history"/conversation/"agents"/"a1.jsonl"
            f.parent.mkdir(parents=True)
            f.write_text("".join(json.dumps(e)+"\n" for e in (
                dict(kind="head", v=1, id="a1", title="改端口", task="改端口", files=[], then=None, words=[], at=1),
                dict(kind="state", state=state, then=None, question=None, asked=None, result=None, changed=[], fresh=[], skills=[], locked=False, tokens=0, size=0, at=1))), "utf8")
            os.utime(f, (time.time()-86400*days,)*2)
        kept("k2", "working")   # the app broke down
        kept("k3", "left")
        kept("k4", "done")
        kept("k5", "left", days=J.LEFT_DAYS+1)
        m = Both(slow(None, dict(text="好"), plan=()), job=["改好了"])
        self.go(m, (0.3, dict(type="job.resume", conversation="k3", id="a1")), (1.0, lambda: None))
        first = next(m["jobs"] for m in self.sent if m["type"] == "jobs" and m["jobs"])
        self.assertEqual([(j["conversation"], j["state"]) for j in first], [("k2", "left"), ("k3", "left")])
        self.assertEqual([(m["conversation"], m["item"]["text"]) for m in self.sent if m["type"] == "item" and m["item"]["kind"] == "result"], [("k3", "改好了")])
        self.assertEqual(self.jobs()[-1], [("a1", "left")])

    def leave(self):
        async def out():
            self.host.jobs.closed = True
            self.host.stop()
            await self.host.jobs.close()
        self.host.later(out())


class ShellGoneTest(unittest.TestCase):
    maxDiff = None
    """The core as a process of its own, whose shell crashes: both pipes break at once."""
    CORE = """import asyncio, sys
import test_jobs as T
async def opened(desk, ui, target, s, model):
    return T.JobEx(ui)
script = T.Both(T.slow(dict(do="run", command=sys.argv[1], cwd=sys.argv[2], changes=[], bg=True)), *[(T.DONE, 30)]*9)
def connect(s, note):
    script.note = note
    return script
T.Desk.open, T.H.Desktop, T.H.connector = opened, T.Desk, lambda: connect
T.H.Mic.serve = lambda mic: setattr(mic, "serving", asyncio.Future())
asyncio.run(T.H.main())
T.os._exit(0)"""

    def test_a_command_is_ended(self):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            home = Path(tmp).resolve()
            work, began, over = home/"work", home/"work/began", home/"work/over"
            for d in (home/".SightPilot/memory", home/".SightPilot/history", work):
                d.mkdir(parents=True)
            command = f"Set-Content '{began}' 1; Start-Sleep 5; Set-Content '{over}' 1"
            p = subprocess.Popen([sys.executable, "-c", self.CORE, command, str(work)], cwd=Path(__file__).parent,
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            self.addCleanup(p.stderr.close)
            self.addCleanup(p.kill)

            def send(**m):
                p.stdin.write((json.dumps(m)+"\n").encode("utf8"))
                p.stdin.flush()
            send(type="setup", home=str(home/".SightPilot/memory"), trustedDirs=[str(work)])
            send(type="conversation", id="k1", items=[])
            send(type="say", text="x")

            timer = threading.Timer(20, p.kill)
            timer.start()
            for line in p.stdout:
                m = json.loads(line)
                for c in m["confirms"] if m["type"] == "confirms" else []:
                    send(type="confirm", id=c["id"], yes=True)
                if m["type"] == "runs" and m["runs"]:
                    break
            timer.cancel()
            end = time.monotonic()+20
            while not began.exists() and time.monotonic() < end:
                time.sleep(0.05)
            self.assertTrue(began.exists())
            p.stdout.close()
            p.stdin.close()
            code = p.wait(20)
            self.assertEqual((p.stderr.read().decode("utf8", "replace"), code), ("", 0))
            time.sleep(6)
            self.assertFalse(over.exists())


if __name__ == "__main__":
    unittest.main()
