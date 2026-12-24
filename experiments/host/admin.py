"""A window run as administrator, on the real desktop: what Windows keeps from us and what the assistant makes of it. The user
has to say yes to Windows once. Otherwise as live.py. The window stays open, for trying things by hand, until close.txt is put
in the folder of the run, 15 minutes at most: we may not end its process."""
import subprocess
import time

import live
from live import FORM, NOTE, START, Trial

ADMIN = "管理员清单"


class Admin(Trial):
    def ours(self):
        file, script = self.folder/"admin.txt", self.folder/"admin.ps1"
        file.write_bytes(START.encode("utf8"))
        end = f"$end=(Get-Date).AddMinutes(15); $c=New-Object Windows.Forms.Timer; $c.Interval=500; $c.Add_Tick({{if ((Test-Path '{self.folder/'close.txt'}') -or (Get-Date) -gt $end) {{$f.Close()}}}}); $c.Start()\n"
        form = FORM % dict(title=ADMIN, x=760, y=260, h=420, button="yes", top="false", file=file)
        script.write_text(form.replace("[void]$f.ShowDialog()", end+"[void]$f.ShowDialog()"), encoding="utf-8-sig")
        subprocess.run(["powershell.exe", "-NoProfile", "-Command", "Start-Process powershell.exe -Verb RunAs -ArgumentList "
                        f"'-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File {script}'"], check=True)
        for _ in range(200):
            if hits := [h for h in self.W.desk.windows(None) if self.W.title(h) == ADMIN]:
                break
            time.sleep(0.1)
        self.admin, self.admin_file = hits[0], file
        time.sleep(1)
        return f"{super().ours()},{self.W.desk.pid_of(self.admin)}"

    def lines(self):
        return self.admin_file.read_bytes().decode("utf-8-sig")

    def ask(self, text, hwnd):
        self.items.clear()
        self.send(type="target", hwnd=hwnd)
        self.send(type="say", text=text)
        self.until(lambda: self.status.get("task") == text and self.status.get("phase") == "working", 5)
        end = self.over(60)
        return end, [(i["kind"], i.get("ok"), i.get("text")) for i in self.items if i["kind"] != "user"]


def main():
    folder = live.HERE.parent.parent/".lab"/"runs"/"host"/time.strftime("admin-%Y%m%d-%H%M%S")
    folder.mkdir(parents=True)
    t = Admin(folder)
    W, D = t.W, t.W.desk
    fg = lambda: W.title(W._u32.GetForegroundWindow())   # noqa: E731
    try:
        print("级别", hex(W.integrity(D.pid_of(t.admin)) or 0), "认出来", W.elevated(t.admin), W.elevated(t.forms[NOTE][1]), "眼前", fg())
        if fg() == ADMIN:   # what our input does there without the check
            D.send([D._kb(0, ord("x"), 4, 0), D._kb(0, ord("x"), 6, 0)])
            time.sleep(0.5)
            print("直接发键盘后内容没变", t.lines() == START)
        for name, text, hwnd in (("就在眼前", "在内容的最后加一行：苹果", t.admin),
                                 ("要切换过去", "在“管理员清单”窗口的最后加一行：香蕉", t.forms[NOTE][1]),
                                 ("从它切走", "切换到“购物清单”窗口，在最后加一行：橙子", t.admin)):
            t0 = time.monotonic()
            print(name, "| 眼前", fg(), "|", *t.ask(text, hwnd), f"| {time.monotonic()-t0:.0f}s | 管理员窗口没变", t.lines() == START, "| 购物清单", repr(t.text()), flush=True)
    finally:
        t.close()
        u = t.usage
        print("请求", len(u), *(f"{k} {sum(r[k] or 0 for r in u)}" for k in ("input", "cached", "output")), folder)


if __name__ == "__main__":
    main()
