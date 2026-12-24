"""What Python answers on commands and scripts, for the C# core to be checked against (app/src/AgentTests). Made-up
inputs only, none is run; run it again whenever commands.py, parse.ps1 or review.py changes.
python golden_commands.py [seed] [folder]"""
import copy
import json
import ntpath
import os
from pathlib import Path
import random
import re
import sys
import tempfile

import commands as C
import review as R
import test_commands as T

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
OWN = [r"D:\home"]
SKILL = r"D:\home\skills\pdf\scripts\x.py"
ODD = ["é", "İ", "ı", "ſ", "K", "Σς", "字", "😀", "𐐀", "²", "\u0301", "\u200b", "\xa0", "\x1c", "\x85", "‘", "’", "“", "–", "—", "\ud83d", "\t", "ß", "٣", "‿", "`", "\0"]
PATHS = ["a.txt", r"D:\work\x\a.py", r"C:\b\a.txt", r"..\a.txt", r"..\..\a.txt", "sub/a.ps1", "~\\a", "*.txt", r"..\*\a.txt", "a[1].txt", r"D:\work\demo\..\..\x", r"\\srv\s\a", "C:a.txt", "d:/WORK/a", r"HKLM:\a", r"hkcu:\a",
         r"Registry::HKEY_LOCAL_MACHINE\a", r"registry::hkey_users\a", "HKEY_x", "env:PATH", "ab:c", "𐐀:c", "é😀:c", SKILL, SKILL.replace("\\", "/"), r"D:\home\settings.json", r"D:\HOME\skills\..\x.py", r"D:\home\skills2\x.py", r"C:\u\.SightPilot\a",
         "a.js", "a", "@a", "HKLM:\\a", "hKlm:\\a", r"D:\work:x", "", ".", "..", "a b.py", "$x", "$d\\a.txt", "${d}/a", "\"$D\\a\"", "'a'", "$(gi a)", "@($d)", "a,b", "'a','C:\\b'", "@{a=1}", "{ rm a }"]
NAMES = sorted(C.FILES | C.PLAIN | C.DELETE | C.POWER | C.SYSTEM | C.SEND | C.OPAQUE | C.INSTALLERS | set(C.INSTALL) | set(C.RUNNERS) | C.STARTERS | set(C.VERSION)) + \
    """git git git gh gh docker find dotnet wsl code twine reg schtasks sc net powercfg tzutil w32tm wmic certutil runas sudo start-process start-process start-bitstransfer invoke-command invoke-webrequest invoke-restmethod curl
    wget curl cmd cmd bash sh zsh wsl forfiles powershell powershell pwsh robocopy foreach-object set-location push-location copy-item remove-variable remove-itemproperty install-x uninstall-y set-netx enable-localuser
    add-localgroupmember stop-scheduledtask new-item echo gc dir % cd ls sl iwr irm start hello""".split()
WORDS = """status log diff show branch -a --all --list push -C -c -f -fd --force . -- checkout switch stash drop clear restore reset --hard tag -d -D --delete worktree remove config --global --system --get --unset -l user.name rev-parse clean
    pull --output=x --ext --ext-diff --no-index --no-ind --no-i --no --textconv --o= --out --t -vv --version -V -v version --info -version run run-script test t tst start build publish install i ci add uninstall rm un set delete edit api -X -XPOST -XGET --request --request=PUT
    --method=get POST GET get head Head -F -Fx -d -d@x -T --data --data-raw --form --json --upload-file --post-data --post-file --body-data --post-x --field --input pr merge view list issue prune rmi /mir /MOV /purge /E /c /k /C /cdel /s /S -s
    /f:x /F /g /d /v query /query qc stop start view statistics help /l -list /q /a /config call create tool workload -m pip ensurepip mod -X -W -r --import -e -p --eval -- -unregister --unregister --install --update --install-extension
    -urlcache /decode -enc -encodedcommand -e -ec -NoProfile -ExecutionPolicy Bypass -ep -w hidden -Command -c -comm -File -f -Path -LiteralPath -Encoding utf8 -TotalCount 5 -Filter -Filt -ComputerName -cn -comp -cim -PSSession -Verb RunAs -v -ve
    -ArgumentList -Method -Me -Body -InFile -Form -CustomMethod -Uri -TransferType Upload -TransferT -MemberName Delete Kill GetType Name -Process -Begin -OutVariable p -ov x -PipelineVariable -pv -ErrorV -ErrorAction Stop -Recurse -Name:a
    -Path:a.txt -Path:C:\\a -Encoding:utf8 -Method:Post -Body:$b $null $true 1 0x10 Win32_Product win32_disk 'x' "y" "" '' $_ npm node python a.exe b.CMD cmd del rm "del a" 'rm a; b' -OutVarié -outv😀 -outv𐐀 --% @a @args""".split()
CALLS = ["$PSDefaultParameterValues=@{}", "$PSDefaultParameterValues['a:b']='c'", "$global:PSDefaultParameterValues='a'", "${script:psdefaultparametervalues}=1", "foreach($psDefaultParameterValues in 1){ }",
         "$PSDefaultParameterValues.Add('a','b')", "$xPSDefaultParameterValues=1", "(gi a).Delete()", "$x.Kill()", "$x.$m()", "$x.'Delete'()", "[math]::Round(1.5)", "'a'.Trim()", "'a'.ToUpper().Split('b')", "[IO.File]::ReadAllText('a')", "[string]1", "[int[]]@(1)", "[System.String]'a'", "[xml]'<a/>'",
         "[IO.File]'a'", "[System.Text.Encoding]::UTF8", "[Console]::OutputEncoding=1", "[system.console]::INPUTENCODING = 1", "[Console]::Title='x'", "$x++", "$x.n++", "$x.n--", "$h=@{Path='x'}", "$x='a'", "$d='D:\\work'", "$D=\"C:\\x\"",
         "$c='rm'", "$x=$d", "$x=\"$d\\a\"", "$x='a','C:\\b'", "$x=,,,,,,,,,,'a'", "gc $x", "gc $d\\a.txt", "gc \"${d}\\a\"", "gc \"$d$x\"", "& $c a", ". $c", "$ſ='a'; $s='b'; gc \"$ſ $S\"", "$é='a'; gc \"$É\\b\"", "$İ='a'; gc \"$i$İ\"", "$env:X='a'",
         "$script:a='b'; gc $script:a", "param($a)", "function f { }", "class A { }", "trap { }", "using namespace System", "for($i=0;$i -lt 3;$i++){ $i }", "while($true){ break }", "1 > a", "gc a > $null", "gc a 2> b", "gc a >> C:\\b", "return", "exit 1",
         "[ref]$x = 1", "[string]$x='a'; gc $x", "$x+='a'", "$a,$b='x','y'; gc $a", "\"$(gc a)\"", "\"a$d..\\b\"", "@'\nC:\\x\n'@", "\"`$d\"", "switch(1){ 1 { gi a } }", "[Diagnostics.Process]::Start('a')", "New-Object Net.WebClient", "$x::Create()",
         "gc a | iex", "$x='a'; $x='b'; gc $x", "foreach($p in 1){ gc $p }", "$_.Name", "${a b}='c'; gc \"${a b}\"", "$p1='a'; gc \"$p1$p\"", "$x=1; gc $x", "$x=1.0", "gc 1kb"]
ENDS = [" exe", ".exe", ".EXE", ".cmd", ".com"]


def save(name, rows):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for x in rows:
            f.write(json.dumps(x) + "\n")
    print(name, len(rows), flush=True)


def trusted(p):
    return (ntpath.normpath(p).lower()+"\\").startswith("d:\\work\\") and ":" not in p[2:]


def plain(c):
    return [c.name, [[a.p, a.values, a.raw, a.kind] for a in c.args], c.plain, c.before, c.said]


def told(parse, text, cwd, own):
    try:
        x = C.look(parse, text, cwd, trusted, own)
    except (OSError, RecursionError, KeyError, TypeError, AttributeError):   # the last one reaches the caller here, but not in C#
        return "error"
    return [x.error.split(" ")[0], x.danger, x.reads, x.inside, x.cwd, [plain(c) for c in x.commands]]   # the rest of an error is in the language of Windows


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
    pick = r.choice
    known = T.FREE + T.OUTSIDE + T.REVIEW + [x for xs in T.DANGER.values() for x in xs if len(x) < 1000] + CALLS

    def made():
        words = [pick(WORDS) if r.random() < 0.65 else pick(PATHS) for _ in range(r.choice([0, 1, 1, 2, 2, 3, 4, 6]))]
        name = pick(NAMES)
        if r.random() < 0.15:
            name = pick([f"& '{name}'", f"& \"{name}\"", f". {name}", f"C:\\x\\{name}.exe", name + ".exe", f"'{name}'", f"& (\"{name}\")", name + ".CMD", f"M\\{name}"])
        return " ".join([name, *words])

    def one():
        return pick(known) if r.random() < 0.45 else made()

    def case(s):
        return "".join(c.upper() if r.random() < 0.5 else c.lower() for c in s)

    def odd(s):
        i = r.randint(0, len(s))
        return pick([s[:i] + pick(ODD) + s[i:], s[:i] + s[i+1:], s[:i] + pick("'\"`$@(){};|&<>,-/\\: \n") + s[i:], s.replace("i", "İ", 1), s.replace("k", "K", 1), s.replace("s", "ſ", 1), s.replace("-", "–", 1)])

    def text(deep=0):
        s, way = one(), r.random()
        if way < 0.25:
            s = pick(["; ", " | ", "\n", " && ", "\r\n", ";", " & ", " || "]).join([s] + [one() for _ in range(r.randint(1, 3))])
        elif way < 0.45 and deep < 4:
            x = text(deep + 1)
            one_quoted, two = x.replace("'", "''"), x.replace("`", "``").replace('"', '`"').replace("$", "`$")
            s = pick([f"powershell -Command \"{two}\"", f"powershell '{one_quoted}'", f"powershell -NoProfile -c '{one_quoted}'", f"powershell -ep Bypass {x}", f"pwsh -c {{ {x} }}", f"cmd /c {x}", f"cmd /c '{one_quoted}'", f"cmd.exe /d /C\"{two}\"",
                      f"bash -c '{one_quoted}'", f"bash -c \"{two}\"", f"wsl {x}", f"wsl -- sh -c '{one_quoted}'", f"Start-Process cmd -ArgumentList '/c {one_quoted}'", f"start {x}", f"forfiles /c '{one_quoted}'", f"powershell -Command {x}"])
        elif way < 0.6:
            s = pick(["if ($true) { %s }", "try { %s } catch { }", "gci | % { %s }", "$x = %s", "$(%s)", "(%s)", "@(%s)", "foreach ($p in 'a','b') { %s }", "& { %s }", "gci | %s", "cd sub; %s", "cd ..\\..\\x; %s", "cd $x; %s", "$d='D:\\work'; %s",
                      "$x='a.txt'; %s", "%s > b.txt", "%s 2>$null", "gci | select @{n='a';e={%s}}", "gc list | %s", "%s | Out-Null", "[void](%s)", "gi a | where { %s }", "sl D:\\work\\z; %s", "$c='gc'; %s", "%s -OutVariable d"]).replace("%s", s)
        elif way < 0.7:
            s = case(s)
        if r.random() < 0.2:
            s = odd(s)
        if r.random() < 0.05:
            s = odd(odd(s))
        return s

    parse = C.Parser()
    try:
        cwds = [T.CWD] * 12 + [r"D:\home\skills\pdf", r"D:\home", r"C:\x", "D:\\work", "D:/work/demo", ""]
        asks = [[x, T.CWD, OWN] for x in known + T.BROKEN + ["a"*10000, "a"*10001, "😀"*5000 + "a"*5000, "cmd /c " + "wsl "*1200, "cmd /c " + "wsl "*300 + "rm a", "", " ", "#", "$x=" + ","*12 + "'a'", "$x=" + ","*4 + "'a'; gc $x"]]
        asks += [[text(), pick(cwds), pick([OWN] * 6 + [[], [r"C:\u\.SightPilot", "D:\\home\\"]])] for _ in range(6000)]
        save("commands", [[a, told(parse, *a)] for a in asks])

        parts = []
        for x in [pick(known) for _ in range(50)] + ["cd a; gc 'b','c' | gc \"$x\" -Path:a", "$d='a'; gc \"$d\\b\"; & $d x; $d.Trim(); [string]1; ${C:\\a}"]:
            tree = parse(x)
            for path in list(places(tree)):
                for null in (False, True):
                    if null and (len(path) != 1 or r.random() < 0.7):
                        continue
                    t = copy.deepcopy(tree)
                    at = t
                    for k in path[:-1]:
                        at = at[k]
                    if null:
                        at[path[-1]] = None
                    else:
                        del at[path[-1]]
                    parts.append([[x, t], told(lambda s: t if s == x else {"error": "x"}, x, T.CWD, OWN)])
        save("commands_parts", r.sample(parts, min(len(parts), 3000)))
    finally:
        parse.close()

    def shell():
        s = pick([" ", " ", " ", "  ", "\t", "\x1c", "\xa0"]).join([pick(["", "", "", "", "A=b", "call", "START", "env", "é=1", "𐐀_=1", "😀=1", "²=", "if", "@", "\"exec\"", "\u0301="]), pick(["", "@", "", "", "'", '"', "x/", "C:\\b\\"]) + pick(NAMES) + pick(["", "", "", *ENDS]),
                                                           *[pick(WORDS) if r.random() < 0.7 else pick(PATHS) for _ in range(r.randint(0, 4))]])
        if r.random() < 0.3:
            s = pick(["cmd /c ", "bash -c ", "wsl ", "cmd /k\"", "sh -c '", "forfiles /p x /c "]) + s + pick(["", "", '"', "'"])
        if r.random() < 0.3:
            s += pick([";", "&", "|", "\n", "(", ")", "`", " && ", " ; "]) + shell()
        return odd(s) if r.random() < 0.15 else case(s) if r.random() < 0.1 else s

    def danger(s):
        try:
            return C.text_danger(s)
        except RecursionError:
            return "error"
    save("commands_text", [[s, danger(s)] for s in ["wsl "*1200 + "rm a", "wsl "*500 + "rm a", "", "rm", "yarn"] + [shell() for _ in range(6000)]])

    def arg():
        w = pick(WORDS + PATHS)
        if w.startswith("-") and r.random() < 0.8:
            p, _, v = w.lstrip("-").partition(":")
            if r.random() < 0.08:
                p = odd(p)
            return C.Arg(p, [v] if v else None, w, "const" if v else pick(["", "", "", "var", "block"]))
        return C.Arg(None, pick([[w], [w], [w], [w], None, [w, pick(PATHS)], []]), w, pick(["const", "const", "var", "list", "splat", "expand"]))
    ones = []
    for _ in range(6000):
        name = pick(["git", "git", "curl", "wget", "invoke-webrequest", "invoke-restmethod", "powershell", "powershell", "pwsh", "npm", "yarn", "python", "node", "cmd", "bash", "wsl", "start-process", "bun", pick(NAMES)])
        first = {"npm": ["run", "test", "t", "run-script"], "yarn": ["run", "stop"], "bun": ["run", "tst"], "python": ["-m", "-X"], "node": ["-r", "--import", "-e"], "bash": ["-c"], "cmd": ["/c"], "powershell": ["-File", "-c"], "git": ["config", "checkout", "branch"]}.get(name)
        lead = [C.Arg(*((w.strip("-"), None) if name == "powershell" else (None, [w])), w)] if first and r.random() < 0.6 and (w := pick(first)) else []
        c = C.Command(name, lead + [arg() for _ in range(r.randint(0, 5))], r.random() < 0.8, [pick(["", "Get-Item", "x"]) for _ in range(r.randint(0, 2))], pick([name, "", pick(PATHS), odd(name), case(".\\A.PS1")]))
        body = " ".join([c.said, *(a.raw for a in c.args), pick(["", "", pick(PATHS), "> " + pick(PATHS)])])
        named = {str(i): [pick(PATHS) for _ in range(r.randint(0, 2))] for i in range(pick([0, 0, 0, 1, 2]))}
        cwd, own = pick([T.CWD, T.CWD, r"D:\home\x", r"D:\homes"]), pick([OWN, OWN, [], ["D:\\home\\", r"C:\u\.SightPilot"]])
        ones.append([[plain(c), body, list(named.values()), cwd, own], [C.runs(c), C.git_danger(c), C.web_sends(c), C.ps_text(c), C.touches_own(body, [c], named, cwd, own)]])
    save("commands_one", ones)

    def answer():
        why = "".join(pick(["好", "a", " ", "\n", '"', '\\"', "\t", "\x1c", "\x85", "，", '"ok":true}', '"why":"', "😀", "}", "\r\n"]) for _ in range(r.randint(0, 6)))
        s = pick(['{"why":"%s","ok":%s}', '{"why":"%s","ok":%s}', '```json\n{"why":"%s","ok":%s}\n```', '{"why" : "%s" , "ok" : %s }', '{"ok":%s}', '{"ok":%s,"why":"x"}', '{"why":"%s","ok":%s}\n\n', '{"why":"%s","ok":%s}```\x1c\n', '{"why":"%s","ok":%s} 以上',
                  '{"why":"%s",\x1f"ok"\u3000:\x85%s}', '{"why":"%s","ok":%s}```json', '{"why":"%s","ok":"%s"}', '{"why":"%s","ok":%s}{"why":"y","ok":false}', "{'why':'%s','ok':%s}", '{"why":"%s","ok":%s'])
        value = pick(["true", "true", "false", "True", "null", "1", "true ", "truefalse", "ture"])
        s = s.replace("%s", value) if s.count("%s") == 1 else s.replace("%s", why, 1).replace("%s", value)
        return odd(s) if r.random() < 0.3 else s

    def judged(s):
        ok, why = R.OK.search(s), R.WHY.search(s)
        return [ok[1] == "true", " ".join(why[1].split()) if why else None] if ok else None
    save("review_answers", [[s, judged(s)] for s in ["", "true"] + [answer() for _ in range(5000)]])

    names = ["a.py", "b.PY", "pkg/__init__.py", "pkg/c.py", "字.py", "𐐀.py", "é.py", "lib/d.js", "lib/index.js", "e.ts", "f.mjs", "g.cjs", "h.ps1", "sub/i.ps1", "j.bat", "k.cmd", "l.sh", "a b.py", ".py", "m.js", "lib/x/index.js", "main.x"]
    lines = ["import a", "import a, b as c, pkg", "  import pkg.c as x # y", "from a import x", "from .a import (x, y)", "from . import a, b", "from . import (a as q, b)", "from .. import a", "from .pkg.c import *", "from pkg import c", "import 字; import a", "import 𐐀, é",
             "from 𐐀 import x", "from é import x", "from\x1ca import x", "from a\xa0import x", "ximport a", "import\ta", "from  ...a  import b", "import a.b.c", "import pkg.", "from . import pkg \\", "import , a", "from . import a) #",
             "import x from './lib/d'", "const a = require('./lib')", "import('./e.ts')", "require( \"./f\")", "import './g'", "from './m.js'", "require('../x')", "require('lib/d.js')", "import x from './lib/x'", "from '.\\lib\\d.js'", "require('./字.py')",
             ". $PSScriptRoot\\h.ps1", ". .\\h.ps1", "& './sub/i.ps1'", "\"$PSScriptRoot/sub/i.ps1\"", "$psscriptroot\\h.ps1", "..\\h.ps1", ".\\sub\\..\\h.PS1", "call j.bat", "k.cmd & l.sh", "python a.py", "字.py", "x𐐀.py", "𐐀.py", "😀a.py", "a.pyc", "a.py😀", "a.py𐐀",
             "a.py\u0301", "A.BAT j.BAT", "j.bat.bak", "./pkg/c.py", "l.ſh", "pkg\\c.py;a.py", "\u200ba.py", "²a.py"]
    asks = []
    for _ in range(3000):
        s = pick(["\n", "\n", "\r\n", "; ", "\n\n"]).join(pick(lines) for _ in range(r.randint(1, 5)))
        asks.append([pick(["", "", "", "pkg/", "lib/"]) + pick(["z.py", "z.py", "z.pyw", "z.js", "z.TS", "z.mjs", "z.ps1", "z.ps1", "z.bat", "z.sh", "z"]), odd(s) if r.random() < 0.2 else s])
    with tempfile.TemporaryDirectory() as tmp:
        tmp = os.path.join(os.path.realpath(tmp), "x", "y")   # so that ../ stays in a folder of ours
        for n in names:
            os.makedirs(os.path.dirname(os.path.join(tmp, n)), exist_ok=True)
            open(os.path.join(tmp, n), "w").close()
        save("review_files", [names])
        save("review_imports", [[[p, s], [x.replace(tmp, ".") for x in R.imports(os.path.join(tmp, p.replace("/", "\\")), s)]] for p, s in asks])


def places(tree, at=()):
    """Where the dicts of a parser's answer have their parts."""
    for k, v in tree.items() if isinstance(tree, dict) else enumerate(tree) if isinstance(tree, list) else ():
        if isinstance(tree, dict):
            yield (*at, k)
        yield from places(v, (*at, k))


if __name__ == "__main__":
    main()
