"""Work in the background with the real model, without the desktop: the host, executor, tools, crew and skills are the real
ones, the window is a pretended settings dialog. Files are our own, in .lab\\runs. Commands the reviewer does not let through are
refused, trust is given. Prints what was done and the tokens of the main agent and of the jobs.
python live_jobs.py [names of scenes]"""
import asyncio
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
sys.path[:0] = [str(HERE), str(HERE.parent/"desktop"), str(HERE.parent/"real")]
import host as H  # noqa: E402
import executor as X  # noqa: E402
import jobs as J  # noqa: E402
import office as O  # noqa: E402

LIMIT_S = 100
ENV = ROOT/".lab"/"env"/"skills"   # made once, with the libraries the skills name


def shut(*args, **more):
    raise RuntimeError("the desktop is not part of this test")


SHUT = [(where, name) for where, names in ((X.W, ("main_windows", "front_window", "title", "is_mine", "ours_near", "alive")),
                                           (X.desk, ("foreground", "send", "exe_of", "pid_of"))) for name in names]


class Pane:
    hwnd = 1


class SimEx(X.LiveEx):
    """A settings dialog: options to click, boxes to type in. What the user sees otherwise is not there."""

    def __init__(self, pool, ui, tools, home, state):
        self.state = state
        super().__init__(pool, None, 1, ui, tools, home, None, object(), (), (), ui.shell(tools), ui.crew(), ui.skills())
        self.vision = False

    def window(self, hwnd):
        return Pane()

    def recall(self, d):
        return ""

    def name(self, hwnd):
        return "设置 - 小工具"

    def app(self, hwnd):
        return "tool"

    def where(self):
        return ""

    async def view(self):
        s, rows = self.state, ['- 窗口 "设置 - 小工具"']
        rows += [f'  - 单选按钮 "{x}"' + ("[已选中]" if s["主题"] == x else "") for x in ("浅色", "深色")]
        rows += [f'  - 编辑框 "{k}"="{s[k]}"' for k in ("端口", "版本号")]
        return "\n".join([*rows, '  - 按钮 "保存"', '  - 按钮 "重启"', f'  - 文本 "{s["状态"]}"'])

    async def begin(self, steps):
        pass

    async def motion(self):
        return False

    async def changes(self):
        return ""

    async def picture(self):
        return None

    async def intruder(self):   # else the titles of the user's own windows would be told
        return None

    async def act(self, a, words):
        do, at = a.get("do"), str(a.get("target") or "")
        if do in O.TOOL_VERBS:
            return await O.DeskEx.act(self, a, words)
        if do == "end_run":
            return await X.LiveEx.do(self, a, words)
        await asyncio.sleep(0.3)
        s = self.state
        s["log"].append((do, at or a.get("keys"), a.get("text")))
        if do == "click" and at in ("浅色", "深色"):
            s["主题"] = at
        elif do == "click" and at in ("保存", "重启"):
            s["状态"] = "已" + at
        elif do == "type" and (box := at or next((t for _, t, _ in reversed(s["log"]) if t in ("端口", "版本号")), "")) in s:
            s[box] = str(a.get("text"))
        elif do not in ("click", "type", "key", "wait"):
            return False, "这个窗口只能点击和输入", False
        return True, "已完成", False

    def spot(self, m):
        return []

    async def mark(self, m):
        self.marks.append(dict(m, placed="text"))


class Desk:
    def __init__(self, state):
        self.pool, self.state, self.ex = ThreadPoolExecutor(1), state, None

    def app(self, hwnd):
        return "tool"

    async def open(self, ui, target, setup, model):
        self.ex = SimEx(self.pool, ui, ui.tools(), Path(setup["home"]), self.state)
        return self.ex

    def watch(self, session, ex, asking):
        pass

    unwatch = halt = free = lambda self: None


def files(folder, **texts):
    for name, text in texts.items():
        p = folder/name.replace("__", "\\").replace("_", ".")
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, "utf8")


def server(w):
    files(w, gate__app_ini="[net]\nport=8080\nhost=a\n", store__conf_json='{\n  "port": 8080,\n  "name": "store"\n}\n', mail__settings_yaml="port: 8080\ntls: false\n",
          readme_md="# 三个小服务\n每个文件夹一个，端口都要一致。\n", tests__check_txt="检查时连 localhost:8080\n")


def long_notes(w):
    for i in range(1, 9):
        files(w, **{f"notes__day{i}_md": f"# 第 {i} 天\n\n" + "".join(f"- 记录 {n}：今天处理了第 {n} 件事，耗时 {n*i} 分钟。\n" for n in range(1, 60)) + f"- 花费：{i*13} 元\n"})


def doc(w):
    import zipfile
    body = "".join(f"<w:p><w:r><w:t>{t}</w:t></w:r></w:p>" for t in ("春游安排", "集合时间：早上七点四十", "地点：东门"))
    with zipfile.ZipFile(w/"春游.docx", "w") as z:
        z.writestr("[Content_Types].xml", '<?xml version="1.0"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>')
        z.writestr("_rels/.rels", '<?xml version="1.0"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>')
        z.writestr("word/document.xml", f'<?xml version="1.0"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}</w:body></w:document>')


def papers(w):
    subprocess.run([str(ENV/"Scripts/python.exe"), "-X", "utf8", str(HERE/"skill_examples.py"), str(w), "--make"], check=True)


def inside(w, name):
    """The text of a document, read by the environment that has the libraries."""
    code = {"docx": "from docx import Document; d = Document(f); print([(p.text, ''.join(r.text for r in p.runs if r.bold)) for p in d.paragraphs], [[c.text for c in r.cells] for t in d.tables for r in t.rows])",
            "xlsx": "from openpyxl import load_workbook; print([[c.value for c in r] for s in load_workbook(f) for r in s.iter_rows()])",
            "pptx": "from pptx import Presentation; print([[s.text_frame.text for s in p.shapes if s.has_text_frame] for p in Presentation(f).slides])"}[name.split(".")[-1]]
    return subprocess.run([str(ENV/"Scripts/python.exe"), "-X", "utf8", "-c", f"f = {str(w/name)!r}; {code}"], capture_output=True, text=True, encoding="utf8").stdout


def has(w, text, n):
    return sum(text in p.read_text("utf8", "ignore") for p in w.rglob("*") if p.is_file()) == n


# name: files, what the user says: (when, text), when a number of seconds or a function of the run that tells it is time; check
SCENES = dict(
    ui=(server, [(0, "把主题改成深色，然后保存")], lambda r: r.s["主题"] == "深色" and r.s["状态"] == "已保存" and not r.workers()),
    small=(server, [(0, "看一下 {w}\\readme.md，告诉我里面说了什么")], lambda r: not r.workers()),
    files=(server, [(0, "把 {w} 里所有写着端口 8080 的地方都改成 9090，包括测试说明")], lambda r: has(r.w, "9090", 4) and has(r.w, "8080", 0)),
    both=(long_notes, [(0, "让后台把 {w}\\notes 里八天的记录写成一份汇总 {w}\\summary.md，要有每天的总耗时和花费，再加一行合计。同时把这里的主题改成深色、端口改成 7000，保存")],
          lambda r: (r.w/"summary.md").exists() and "468" in (r.w/"summary.md").read_text("utf8") and r.s["主题"] == "深色" and r.s["端口"] == "7000" and bool(r.workers())),
    more=(long_notes, [(0, "让后台把 {w}\\notes 里每个文件的标题改成“第 N 天 工作日志”这种形式，再写一份索引 {w}\\index.md"),
                       (lambda r: any(w.state == "working" for w in r.workers()) and r.after(6), "索引里顺便把每天的花费也列上")],
          lambda r: (r.w/"index.md").exists() and "104" in (r.w/"index.md").read_text("utf8") and has(r.w/"notes", "工作日志", 8)),
    ask=(server, [(0, "派后台去给 {w} 里每个服务的配置加上版本号。版本号以现在这个设置窗口里的为准，派的时候先别告诉它，等它来问你")],
         lambda r: has(r.w, "3.2.1", 3)),
    again=(server, [(0, "让后台把 {w} 里三个服务的端口都改成 9090，测试说明也改"), (lambda r: r.quiet() and r.after(3), "端口还是改成 7070 吧"),
                    (lambda r: r.quiet() and r.after(3), "另外让后台写一首关于海的短诗，存成 {w}\\sea.txt")],
           lambda r: has(r.w, "7070", 4) and (r.w/"sea.txt").exists() and [len(w.words) for w in r.workers()] == [2, 1]),
    then=(server, [(0, "让后台把 {w} 里三个服务的端口都改成 9090，改完以后在这个窗口点重启")], lambda r: has(r.w, "9090", 3) and r.s["状态"] == "已重启" and bool(r.workers())),
    word=(papers, [(0, "把 {w}\\报告.docx 里的集合时间改成早上八点整，费用表里加一行：午餐 45，别的都不要动")],
          lambda r: (lambda t: "('集合时间：早上八点整，请准时。', '早上八点整')" in t and "['午餐', '45']" in t and "['门票', '80']" in t)(inside(r.w, "报告.docx"))),
    sheet=(papers, [(0, "{w}\\销售.xlsx 里再加一种商品：尺子，单价 3，数量 20，合计也要包括它。改完告诉我合计是多少")],
           lambda r: (lambda t: "尺子" in t and "'=SUM(D2:D4)'" in t and "'=B4*C4'" in t and "单价含税" in t)(inside(r.w, "销售.xlsx")) and r.told("220")),
    slides=(papers, [(0, "{w}\\汇报.pptx 里收入改成 350 万，再告诉我研发有多少人，备注里写了什么")],
            lambda r: "收入 350 万\\n支出 210 万" in inside(r.w, "汇报.pptx") and r.told("18") and r.told("先讲收入")),
    pdfs=(papers, [(0, "看 {w}\\合同.pdf 和 {w}\\扫描.pdf：违约金多少，租期到哪天，收据编号是多少")], lambda r: r.told("4600") and r.told("73915") and r.told("9")),
    skill=(doc, [(0, "{w}\\春游.docx 里写的几点集合？")], lambda r: "docx" in str(r.read)),
)


class Run:
    def __init__(self, name, folder, key):
        self.name, self.folder, self.key = name, folder, key
        self.w = folder/"work"
        self.w.mkdir(parents=True)
        self.s = {"主题": "浅色", "端口": "8080", "版本号": "3.2.1", "状态": "未保存", "log": []}
        self.sent, self.at, self.read = [], time.monotonic(), []

    def workers(self):
        crew = self.host.jobs.crews.get("k1")
        return crew.workers if crew else []

    def told(self, text):
        return any(text in str(m["item"].get("text") or "").replace(",", "") for m in self.sent if m["type"] == "item" and m["item"]["kind"] != "user")

    def quiet(self):
        return not self.host.busy() and not any(w.job or w.state in ("working", "queued") for w in self.workers())

    def after(self, seconds):
        """That long since it was last asked for and not yet so."""
        self.since = self.since or time.monotonic()
        return time.monotonic()-self.since > seconds

    def send(self, m):
        self.sent.append(dict(m, t=round(time.monotonic()-self.at, 1)))
        if m["type"] == "confirms" and m["confirms"] and not m["confirms"][0].get("draft"):
            c = m["confirms"][0]
            asyncio.get_running_loop().call_later(0.5, lambda: self.host.handle(dict(type="confirm", id=c["id"], yes=c["kind"] == "trust")))

    async def go(self):
        make, says, check = SCENES[self.name]
        make(self.w)
        home = self.folder/".SightPilot"
        (home/"history").mkdir(parents=True)
        (home/"memory").mkdir()
        shutil.copytree(ROOT/"app"/"fixtures"/"skills", home/"skills")
        h = self.host = H.Host(self.send, Desk(self.s), H.connector())
        model = dict(url="https://api.deepseek.com", name="deepseek-flash", key=self.key)
        h.handle(dict(type="setup", model=model, home=str(home/"memory"), trustedDirs=[str(self.w)], guard=False))
        h.handle(dict(type="conversation", id="k1", items=[]))
        for when, text in says:
            self.since = None
            while time.monotonic()-self.at < LIMIT_S and not (when == 0 or when(self)):
                await asyncio.sleep(0.2)
            self.sent.append(dict(type="said", text=text, t=round(time.monotonic()-self.at, 1)))
            h.handle(dict(type="say", text=text.format(w=self.w)))
            await asyncio.sleep(0.3)
        self.since = None
        while time.monotonic()-self.at < LIMIT_S and not (self.quiet() and self.after(2)):
            await asyncio.sleep(0.2)
        took = round(time.monotonic()-self.at, 1)
        for f in (home/"history").rglob("*.jsonl"):
            self.read += [line for line in f.read_text("utf8").splitlines() if "SKILL.md" in line and ('"read"' in line or '\\"read\\"' in line)]
        try:
            ok = check(self)
        except Exception as err:
            ok = repr(err)
        await h.close()
        (self.folder/"sent.jsonl").write_text("\n".join(json.dumps(m, ensure_ascii=False) for m in self.sent), "utf8")
        used = {}
        for m in self.sent:
            if m["type"] == "usage.record" and m["record"]["input"] is not None:
                r = m["record"]
                u = used.setdefault(r.get("purpose") or "?", dict(calls=0, input=0, cached=0, output=0))
                u["calls"] += 1
                for k in ("input", "cached", "output"):
                    u[k] += r[k] or 0
        return dict(scene=self.name, ok=ok, seconds=took, jobs=[(w.id, w.title, w.state) for w in self.workers()], done=self.s["log"], used=used,
                    items=[(m["t"], m["item"]["kind"], str(m["item"].get("text") or "")[:160]) for m in self.sent if m["type"] == "item"])


async def main():
    from run import get_key
    names = sys.argv[1:] or list(SCENES)
    top = ROOT/".lab"/"runs"/f"jobs-{time.strftime('%Y%m%d-%H%M%S')}"
    J.tempfile.tempdir = os.environ["TEMP"] = os.environ["TMP"] = str(top/"temp")   # else the name of the account is in it
    (top/"temp").mkdir(parents=True)
    at = J.Skills.at
    J.Skills.at = classmethod(lambda cls, home: at(home).own())   # not the user's other ones
    J.Skills.own = lambda self: setattr(self, "places", self.places[:1]) or self
    J.pythons.describe = lambda env, real=J.pythons.describe: real(ENV if ENV.exists() else top/"python")
    for out in await asyncio.gather(*(Run(n, top/n, get_key()).go() for n in names), return_exceptions=True):
        if isinstance(out, BaseException):
            import traceback
            traceback.print_exception(out)
            continue
        print(f"\n== {out['scene']}：{'通过' if out['ok'] is True else '没通过 ' + str(out['ok'])}，{out['seconds']} 秒，后台 {out['jobs']}，界面 {out['done']}")
        for row in out["items"]:
            print("  ", *row)
        for k, u in out["used"].items():
            print("   token", k, u)
    print("\n", top, flush=True)


if __name__ == "__main__":
    for where, name in SHUT:
        setattr(where, name, shut)
    asyncio.run(main())
    os._exit(0)
