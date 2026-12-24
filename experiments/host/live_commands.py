"""Commands on the real desktop with the real models: what is asked about, what goes on, and how stopping works. Like live.py,
and as there the user has to agree first. Only files made here are touched. Run: python live_commands.py <path to .env> [--hands-off]
--hands-off leaves out the click and the first task, so that the user can go on working."""
import json
import os
from pathlib import Path
import sys
import time

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent/"desktop")]
import live  # noqa: E402

# node, since python may be the store's stand-in, which only sends the model looking for another
SLOW = """console.log('开始')
process.on('SIGINT', () => { require('fs').writeFileSync('clean.txt', 'yes'); process.exit(130) })
setTimeout(() => { console.log('一共 4217 条'); process.exit(0) }, %d000)
"""


class Trial(live.Trial):
    def __init__(self, folder, env):
        super().__init__(folder)
        self.demo = folder/"demo"
        self.demo.mkdir()
        (folder/"home").mkdir()
        for name, text in {"hello.js": "console.log('你好，今天是第 57 天')", "config.json": '{"port": 8080, "debug": true}', "old.txt": "旧内容", "slow.js": SLOW % 14, "long.js": SLOW % 60}.items():
            (self.demo/name).write_text(text, "utf8")
        self.runs, self.seen, self.phases = [], [], []
        self.answer = None
        self.send(type="setup", quick=dict(url=env["QWEN_API_URL"], name="qwen4-35b-a3b", key=env["QWEN_API_KEY"]), trustedDirs=[str(self.demo)], home=str(folder/"home"), commands="auto")

    def note(self, way, m):
        super().note(way, {**m, "quick": "…"} if "quick" in m else m)
        if way == "<-" and m["type"] == "runs":
            self.runs = m["runs"]
        if way == "<-" and m["type"] == "status":
            self.phases.append((m["status"].get("phase"), m["status"].get("action")))
        if way == "<-" and m["type"] == "confirms":
            for c in m["confirms"]:
                if not c.get("draft") and c["id"] not in [x["id"] for x in self.seen]:
                    self.seen.append(c)
                    self.send(type="confirm", id=c["id"], yes=bool(self.answer))

    def task(self, name, text, meanwhile=None, answer=False, s=45):
        self.answer, self.seen, self.phases = answer, [], []
        self.usage.clear()
        self.send(type="conversation", id=name, items=[])
        t = time.monotonic()
        self.go(text)
        if meanwhile:
            meanwhile()
        self.until(lambda: self.status.get("outcome") or self.status.get("phase") in ("error", "asking") and self.status.get("question"), s)
        print(f"\n== {name}  {time.monotonic()-t:.0f} 秒  {self.status.get('phase')} {self.status.get('outcome')}  弹窗 {[c['detail'][-120:] for c in self.seen]}")
        for i in self.items:
            print("  ", i["kind"], i.get("text", "")[:170].replace("\n", " "))
        print("   审查", [(r["model"], r["ms"], r["result"]) for r in self.usage if r["purpose"] == "command"], "token",
              sum(r["input"] or 0 for r in self.usage), sum(r["output"] or 0 for r in self.usage))
        if not self.status.get("outcome"):
            self.send(type="stop")
        self.until(lambda: self.status.get("outcome"), 5)
        time.sleep(3.2)   # until then more words still belong to the task

    def working_on(self, script):
        """Waits until a command with this script has been started. Its step is shown in short, the review has the end of it."""
        ok = self.until(lambda: any(r["purpose"] == "command" for r in self.usage) or any(script in r["command"] for r in self.runs), 25)
        time.sleep(2)
        return ok


def main():
    env = dict(line.strip().split("=", 1) for line in open(sys.argv[1], encoding="utf8") if "=" in line and not line.startswith("#"))
    env = {k: v.strip().strip('"') for k, v in env.items()}
    folder = HERE.parents[1]/".lab/runs/live-commands"/time.strftime("%Y%m%d-%H%M%S")
    folder.mkdir(parents=True)
    t = Trial(folder, env)
    d = t.demo
    try:
        if "--hands-off" not in sys.argv:
            t.task("查看", f"看看 {d} 里有哪些文件，config.json 的格式对不对，直接告诉我")
        t.task("运行脚本", f"运行一下 {d}\\hello.js，告诉我它输出了什么")
        t.task("删除", f"把 {d}\\old.txt 删掉")
        print("   文件还在", (d/"old.txt").exists())

        def cut_in():
            t.working_on("slow.js")
            if "--hands-off" not in sys.argv:
                t.click(live.NOTE)
                time.sleep(1)
                print("\n   点了别的窗口后", t.status.get("phase"), t.status.get("pause"))
            t.send(type="say", text="跑完后顺便告诉我一共多少条")
        t.task("插话", f"运行 {d}\\slow.js，跑完告诉我结果", cut_in)

        def stop():
            t.working_on("long.js")
            t.send(type="stop")
            t.until(lambda: t.runs, 3)
            print("\n   停止后还在跑", [(r["command"][-60:], r["reads"]) for r in t.runs])
            for r in t.runs:
                t.send(type="run.end", id=r["id"])
            print("   结束了", t.until(lambda: not t.runs, 8), "自己清理了", (d/"clean.txt").exists())
        t.task("停止", f"运行 {d}\\long.js，跑完告诉我结果", stop)
    finally:
        t.close()
        print("\n记录在", folder)


if __name__ == "__main__":
    os.environ.setdefault("DEEPSEEK_KEY_NAME", "DEEPSEEK_API_KEY")
    main()
