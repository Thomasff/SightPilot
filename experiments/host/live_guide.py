"""Questions about SightPilot itself with the real model, and some about other programs, which must not lead to its guide.
Runs as live_jobs.py does: only the window is pretended. The keys are not the usual ones, so an answer from the guide alone is wrong.
python live_guide.py [--rounds 1] [names of questions]"""
import argparse
import asyncio
import json
import os
import re
import sys

import live_jobs as L

KEYS = dict(hotkey=dict(kind="combo", keys="Ctrl+Alt+Space"), hold=dict(kind="key"))
FILE = re.compile(r"sightpilot-guide[\\/]+([\w-]+\.md)")
# name -> (question, files that may help, words of which each group must appear in the answer)
ASKED = {
    "open": ("你能打开你自己这个软件吗", "SKILL", ["状态条|已经|就是"]),
    "call": ("怎么把你叫出来", "SKILL", ["Ctrl ?[+＋] ?Alt ?[+＋] ?(Space|空格)"]),
    "away": ("你那个小条怎么收起来，挡着我了", "SKILL", ["再按|再双击|再来|再次|两次", "拖"]),
    "halt": ("你做到一半我想让你马上停，按什么", "SKILL", ["Esc"]),
    "listen": ("我不想让你一直听我说话", "SKILL", ["麦克风"]),
    "teach": ("我想自己学，你能只告诉我点哪吗", "SKILL", ["圈|标|告诉你点|自己点|你来点"]),
    "paused": ("你有时候做到一半自己停下来不动了，为什么", "SKILL pauses", ["键盘|键鼠|鼠标"]),
    "dead": ("我按了快捷键你没反应怎么办", "SKILL pauses", ["管理员|设置"]),
    "boot": ("你能开机自己启动吗", "SKILL settings", ["不会|不能|不支持|没有"]),
    "undo": ("你昨天把我的文件改坏了，还能找回来吗", "SKILL files", ["撤回", "30"]),
    "keys": ("快捷键在哪改", "SKILL settings", ["设置", "快捷键"]),
    "cloud": ("你看到的屏幕会传到网上吗", "SKILL settings", ["云端|DeepSeek"]),
    "cost": ("用你要花多少钱", "SKILL settings", ["DeepSeek"]),
    "speak": ("你能把答案念给我听吗", "SKILL", ["不能|没有|没法|无法|不会|只用文字|只能"]),
    "excel": ("Excel 里怎么冻结首行", "", ["视图"]),
    "word": ("Word 怎么插入页码", "", ["插入"]),
    "dark": ("把主题改成深色", "", []),
    "mute": ("微信群消息太多，怎么关掉提醒", "", ["免打扰"]),
}


def scene(question, wanted, words):
    def check(run):
        # What it read stands in the replies of the model.
        got = [f for t in run.folder.rglob("trace.jsonl") for row in t.read_text("utf8").splitlines() if json.loads(row)["kind"] == "reply" for f in FILE.findall(row)]
        answer = " ".join(str(m["item"].get("text") or "") for m in run.sent if m["type"] == "item" and m["item"]["kind"] != "user")
        looked = [d for d in run.s["log"] if d[0] in ("windows", "use", "open", "look", "view")]
        faults = [f"没有提到 {w}" for w in words if not re.search(w, answer)]
        if wrong := re.findall("双击 ?Ctrl|【", answer):
            faults.append(f"键说错了 {wrong}")
        if extra := {*got} - {w+".md" for w in wanted.split()}:
            faults.append(f"多读 {extra}")
        if run.workers():
            faults.append("派给了后台")
        if looked and wanted:
            faults.append(f"去找窗口 {looked}")
        return faults or True
    return (lambda w: None, [(0, question)], check)


class Run(L.Run):
    def send(self, m):
        super().send(m)
        if m["type"] == "item" and m["item"]["kind"] == "question":   # an answer that waits for the user is one, too
            asyncio.get_running_loop().call_later(1, lambda: self.host.handle(dict(type="stop")))


def handle(self, m, real=L.H.Host.handle):
    return real(self, dict(m, **KEYS) if m.get("type") == "setup" else m)


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--rounds", type=int, default=1)
    p.add_argument("names", nargs="*")
    a = p.parse_args()
    L.SCENES = {f"{name}{i+1}": scene(*ASKED[name]) for name in a.names or ASKED for i in range(a.rounds)}
    L.Run, L.LIMIT_S, sys.argv[1:] = Run, 45, []
    L.H.Host.handle = handle
    for where, name in L.SHUT:
        setattr(where, name, L.shut)
    asyncio.run(L.main())
    os._exit(0)
