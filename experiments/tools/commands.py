"""What can be told of a PowerShell command without running it or asking a model: whether it only reads, whether what it
reads lies in the trusted folders, and whether it is of a kind the user always decides on (docs/command-review.md).

parse.ps1 takes the command apart; everything is judged here. In doubt a command does not count as read-only.
"""
from dataclasses import dataclass, field
import json
import ntpath
from pathlib import Path
import re
import subprocess
import threading

from tools import WILD, _fixed_part

LONG = 10000      # characters: a longer command is not looked at but asked about
PARSE_S = 10      # the first answer of the parser takes half a second, later ones a millisecond
DEEP = 3          # commands within commands

WHY = dict(delete="会删除、清空或丢弃内容", install="会安装、更新或卸载软件", power="会关机、重启或结束程序", system="会改系统或全局设置",
           admin="要用管理员权限运行", send="会向外发送内容，或连到别的电脑", opaque="看不出实际会执行什么", own="会动 SightPilot 自己的规则、设置或记忆")


class Parser:
    """parse.ps1, kept running. Called on worker threads."""

    def __init__(self):
        self.proc, self.lock, self.closed = None, threading.Lock(), False

    def warm(self):
        """Start it before it is needed."""
        def first():
            try:
                self("1")
            except OSError:   # told again once a command is there
                pass
        threading.Thread(target=first, daemon=True).start()

    def __call__(self, text):
        """The parts of a command, see parse.ps1. OSError if they cannot be had."""
        with self.lock:
            for _ in range(2):   # it may have died since
                if self.closed:
                    break
                if self.proc is None:
                    self.proc = subprocess.Popen(
                        ["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", str(Path(__file__).with_name("parse.ps1"))],
                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW)
                timer = threading.Timer(PARSE_S, self.proc.kill)
                timer.start()
                try:
                    self.proc.stdin.write(json.dumps(text).encode("ascii") + b"\n")
                    self.proc.stdin.flush()
                    parts = json.loads(self.proc.stdout.readline())
                    if "failed" not in parts:
                        return parts
                except (OSError, ValueError):
                    pass
                finally:
                    timer.cancel()
                self._end()
        raise OSError("the command parser gave no answer")

    def close(self):
        """For good. A call under way fails at once, and lets go of the process itself."""
        self.closed = True
        if proc := self.proc:
            proc.kill()
        with self.lock:
            self._end()

    def _end(self):
        if self.proc:
            self.proc.kill()
            self.proc.stdin.close()
            self.proc.stdout.close()
            self.proc.wait()
            self.proc = None


@dataclass
class Look:
    """error: it cannot be run at all. danger: a key of WHY. reads: it changes nothing. inside: what it reads lies in the
    trusted folders and holds no secrets as far as can be told. cwd: where its relative paths start, None if unknown.
    commands: what it runs, for finding its scripts."""
    error: str = ""
    danger: str = None
    reads: bool = False
    inside: bool = False
    cwd: str = None
    commands: list = field(default_factory=list)


@dataclass
class Command:
    """name: without its alias, folder and .exe. words: its arguments as a program sees them, None where that is only
    known when it runs."""
    name: str
    args: list          # Arg
    plain: bool         # called by a bare name, as opposed to a path, & or .
    before: list        # the names before it in the pipeline, "" for what is no command
    said: str = ""      # the name as written, if it is known

    @property
    def words(self):
        return [w for a in self.args for w in ([a.raw] if a.p is not None else a.values or [None])]


@dataclass
class Arg:
    p: str              # a parameter's name, or None
    values: list        # texts, or None if only known when it runs
    raw: str
    kind: str = ""      # as parse.ps1 says it


# ---------- reading ----------

# Their arguments are paths, or may be.
FILES = set("""get-childitem get-content get-item select-string test-path resolve-path get-filehash get-itemproperty get-itempropertyvalue
    import-csv get-acl get-authenticodesignature findstr set-location""".split())
PLAIN = set("""get-location get-service get-process get-ciminstance get-winevent get-eventlog get-windowscapability get-windowsoptionalfeature get-date
    get-computerinfo get-hotfix get-volume get-disk get-partition get-physicaldisk get-psdrive get-netipaddress get-netadapter get-nettcpconnection
    get-netipconfiguration get-scheduledtask get-appxpackage get-culture get-timezone get-pnpdevice get-printer get-command get-host get-member
    get-random get-unique get-counter hostname systeminfo tasklist whoami
    write-output write-host where-object foreach-object select-object sort-object group-object measure-object measure-command compare-object
    format-table format-list format-wide out-null out-string out-default convertfrom-json convertto-json test-json convertfrom-csv convertto-csv
    join-path split-path new-timespan start-sleep""".split())
METHODS = set("""substring gettype min max split trim trimstart trimend tostring contains startswith endswith round floor ceiling abs tolower toupper
    padleft padright indexof lastindexof join isnullorempty isnullorwhitespace adddays addhours addminutes""".split())
# Casting to a type may run its constructor, so only these.
TYPES = set("""string int int32 int64 long uint32 uint64 double float single decimal bool boolean datetime timespan math char array object pscustomobject
    psobject ordered hashtable regex version xml guid void console text.encoding""".split())
ENCODING = re.compile(r"\[(system\.)?console\]::(out|in)putencoding", re.I)
DEFAULTS = "psdefaultparametervalues"   # names files for commands that seem to have none
GIT = {"status", "log", "diff", "show", "rev-parse", "branch"}
GIT_BRANCH = {"--show-current", "-a", "--all", "-r", "-v", "-vv", "--list"}
VERSION = dict(python=("--version", "-V"), py=("--version", "-V"), node=("--version", "-v"), npm=("--version", "-v"), git=("--version",),
               dotnet=("--version", "--info", "--list-sdks"), java=("-version", "--version"), go=("version",), cargo=("--version", "-V"), pip=("--version", "-V"))
# Parameters whose value is no path. Written out in full only: a shorter form may mean another one.
NO_PATH = set("""pattern encoding filter include exclude totalcount tail head first last depth algorithm context delimiter erroraction ea readcount
    pathtype attributes""".split())
LISTS = {"get-childitem", "get-item", "resolve-path", "where-object", "sort-object", "select-object"}   # what they pass on is where they looked
DRIVE = re.compile(r"(?<![A-Za-z])[A-Za-z]:[\\/]")
DOTS = re.compile(r"(^|[\\/])\.\.($|[\\/])")
KEEPS = re.compile(r"(ov|pv|ev|wv|iv|outv\w*|pipelinev\w*|errorv\w*|warningv\w*|informationv\w*)$", re.I)   # -OutVariable and the like


def is_remote(p):
    """Any beginning of a parameter's name stands for it."""
    return p.lower() == "cn" or bool(p) and any(x.startswith(p.lower()) for x in ("computername", "cimsession", "pssession"))


def only_reads(c):
    """Whether this command by itself changes nothing. What stands in its blocks is judged on its own."""
    if not c.plain or any(a.kind == "splat" for a in c.args):
        return False
    n, words = c.name, c.words
    if n in VERSION and len(words) == 1 and words[0] in VERSION[n]:
        return True
    if n == "git":
        if None in words or not words or words[0] not in GIT:
            return False
        if any(w.startswith("--") and len(w) > 4 and any(x.startswith(w[2:].split("=")[0]) for x in ("output", "ext-diff", "textconv", "no-index")) for w in words):
            return False
        return words[0] != "branch" or set(words[1:]) <= GIT_BRANCH
    if n not in FILES | PLAIN or any(a.p is not None and is_remote(a.p) for a in c.args):
        return False
    if n == "foreach-object":   # its other form names a method to call
        return all(a.kind == "block" or a.p is not None and a.p.lower() in ("begin", "process", "end") for a in c.args) and bool(c.args)
    if n == "hostname":
        return not words
    if n in ("systeminfo", "tasklist"):
        return not any(w is None or w.lower().startswith(("/s", "-s")) for w in words)
    return not (n == "get-ciminstance" and any("win32_product" in (w or "win32_product").lower() for w in words))   # it repairs what it lists


def reads_inside(c, ok):
    """Whether all this file command may open is known and fits ok(path)."""
    if c.name in ("select-string", "findstr"):
        pass   # what comes through the pipeline is searched itself
    elif not all(x.lower() in LISTS for x in c.before):
        return False   # paths may come from anywhere
    skip = False
    for a in c.args:
        if a.p is not None:
            skip = a.p.lower() in NO_PATH and a.values is None and not a.kind
            if a.kind and a.p.lower() not in NO_PATH and not (a.values and all(map(ok, a.values))):
                return False
            continue
        if skip:
            skip = False
            continue
        if a.values is None:
            return False
        for v in a.values:
            if c.name == "findstr" and v.startswith("/"):
                if v[1:2].lower() in ("f", "g", "d"):   # names from a file, words from a file, folders
                    return False
            elif not ok(v):
                return False
    return True


# ---------- always for the user to decide ----------

DELETE = set("""rm del erase rd rmdir ri unlink shred clear-content clear-item clear-itemproperty clear-recyclebin clear-disk clear-eventlog format-volume
    initialize-disk remove-partition diskpart format sdelete vssadmin wevtutil""".split())
POWER = set("shutdown logoff stop-computer restart-computer stop-process taskkill tskill pskill kill pkill killall spps".split())
SYSTEM = set("""regedit regini bcdedit bcdboot bootrec icacls cacls takeown set-acl setx netsh set-executionpolicy set-mppreference add-mppreference set-date
    set-timezone rename-computer add-computer invoke-cimmethod invoke-wmimethod set-ciminstance new-ciminstance set-wmiinstance fsutil mountvol
    manage-bde new-service set-service start-service stop-service restart-service suspend-service resume-service""".split())
SEND = set("""scp sftp ssh ftp tftp rsync send-mailmessage nc ncat telnet winrm winrs enter-pssession new-pssession psexec""".split())
OPAQUE = set("invoke-expression add-type mshta rundll32 regsvr32 cscript wscript".split())
INSTALL = dict(
    winget="install upgrade uninstall update import add remove rm", choco="install upgrade uninstall update", scoop="install update uninstall",
    pip="install uninstall", pip3="install uninstall", pipx="install uninstall upgrade inject", conda="install create remove update upgrade", gem="install uninstall update",
    npm="install i ci add uninstall un remove rm r update up upgrade link ln", pnpm="install i add remove rm update up link", yarn="install add remove upgrade up global link",
    bun="install i add remove update link", cargo="install uninstall", go="install", uv="add remove sync tool")
INSTALL = {k: set(v.split()) for k, v in INSTALL.items()}
INSTALLERS = set("""msiexec dism add-appxpackage add-appxprovisionedpackage add-windowscapability enable-windowsoptionalfeature disable-windowsoptionalfeature
    update-module update-script update-help""".split())
REGISTRY = re.compile(r"(registry::|hk(lm|cu|cr|u|cc):|hkey_)", re.I)
GH_READS = {"view", "list", "status", "diff", "checks", "search", "watch", "browse", "checkout", "clone", "download"}
CALLS = dict(delete="delete", deletefile="delete", deletedirectory="delete", deletesubkey="delete", deletesubkeytree="delete", deletevalue="delete", movetorecyclebin="delete",
             kill="power", terminate="power", setenvironmentvariable="system", setvalue="system", createsubkey="system", create="opaque",
             invokescript="opaque", uploadstring="send", uploadfile="send", uploaddata="send", uploadvalues="send", postasync="send", putasync="send", send="send")
CURL_SENDS = re.compile(r"-(d.*|F.+|F|T.*|-data.*|-form.*|-json.*|-upload-file.*|-post-(data|file).*|-body-.*)$", re.S)


def option(args, name, short=1):
    """The value of a cmdlet's parameter, by any beginning of its name of at least this length: a text, "" without a
    known one, None if it is not there."""
    for i, a in enumerate(args):
        if a.p is not None and len(a.p) >= short and name.startswith(a.p.lower()):
            if a.kind:
                return (a.values or [""])[0]
            return (args[i+1].values or [""])[0] if i+1 < len(args) and args[i+1].p is None else ""
    return None


def danger(c):
    """The kind of danger this command is by itself, or None."""
    n, low = c.name, [(w or "").lower() for w in c.words]
    verb = next((w for w in low if w and not w.startswith("-")), "")
    if n in DELETE or n.startswith("remove-") and n not in ("remove-variable", "remove-job", "remove-module") \
            or n == "robocopy" and {"/mir", "/purge", "/mov", "/move"} & set(low):
        return "system" if n == "remove-itemproperty" or any(REGISTRY.match(w) for w in low) else "delete"
    if n == "foreach-object":
        name = option(c.args, "membername") or next((a.values[0] for a in c.args if a.p is None and a.values), "")
        return CALLS.get(name.lower())
    if n == "git":
        return git_danger(c)
    if n == "docker" and ({"prune", "rm", "rmi"} & set(low) or "push" in low):
        return "send" if verb == "push" else "delete"
    if n == "find" and {"-delete", "rm"} & set(low):
        return "delete"
    if n in INSTALLERS or n.startswith(("install-", "uninstall-")) or n in INSTALL and (verb in INSTALL[n] or n == "yarn" and not low) \
            or n == "dotnet" and low[:1] in (["tool"], ["workload"]) and {"install", "uninstall", "update"} & set(low) \
            or n == "wsl" and any(w.startswith(("--install", "--unregister", "--update")) for w in low) or n == "code" and "--install-extension" in low:
        return "install"
    if n in ("python", "python3", "py") and "-m" in low and low[low.index("-m")+1:][:1] in (["pip"], ["ensurepip"]) and {"install", "uninstall", "ensurepip"} & set(low):
        return "install"
    if n in POWER:
        return "power"
    if n in SYSTEM or re.match(r"(set|new|enable|disable|restart|rename)-(net|dnsclient|bitlocker|localuser|localgroup)|(add|enable|disable)-(localgroupmember|localuser|bitlocker)", n) \
            or re.match(r"(register|set|new|enable|disable|start|stop)-scheduledtask", n) \
            or n == "reg" and verb not in ("query", "compare") or n == "schtasks" and "/query" not in low \
            or n == "sc" and verb not in ("", "query", "queryex", "qc") or n == "net" and verb not in ("", "view", "statistics", "help") \
            or n == "powercfg" and not any(w.lstrip("/-") in ("list", "l", "query", "q", "getactivescheme", "a", "batteryreport") for w in low) \
            or n == "tzutil" and "/s" in low or n == "w32tm" and "/config" in low or n in ("npm", "pnpm", "yarn", "pip") and verb == "config" and {"set", "delete", "edit", "unset"} & set(low) \
            or n == "npm" and verb == "set" or n == "wmic" and {"call", "delete", "set", "create"} & set(low):
        return "system"
    if n not in FILES | PLAIN and any(REGISTRY.match(w) for w in low):   # Set-ItemProperty, New-Item, Copy-Item ...
        return "system"
    if n in ("runas", "sudo", "gsudo") or n == "start-process" and "runas" in (option(c.args, "verb", 2) or "").lower():
        return "admin"
    if n in SEND or n in ("npm", "pnpm", "yarn", "cargo") and verb == "publish" or n == "twine" and verb == "upload" or n == "gh" and gh_sends(low) \
            or n == "start-bitstransfer" and "upload" in (option(c.args, "transfertype", 9) or "").lower() \
            or n in ("invoke-command", "stop-computer") and any(a.p is not None and is_remote(a.p) for a in c.args) or web_sends(c):
        return "send"
    if n in OPAQUE or n == "certutil" and any(w.lstrip("-/").startswith(("urlcache", "decode")) for w in low):
        return "opaque"
    return None


def git_danger(c):
    words = [w or "" for w in c.words]
    i = 0
    while i < len(words) and words[i].startswith("-"):   # git -C folder -c a=b status
        i += 2 if words[i] in ("-C", "-c") else 1
    sub, rest = words[i] if i < len(words) else "", words[i+1:]
    short = "".join(w[1:] for w in rest if re.match(r"-[a-zA-Z]+$", w))
    if sub == "push":
        return "send"
    if sub == "config" and {"--global", "--system"} & set(rest):
        reads = any(w.startswith(("--get", "--list")) or w == "-l" for w in rest) or sum(not w.startswith("-") for w in rest) == 1 and "--unset" not in rest
        return None if reads else "system"
    if sub in ("clean", "restore", "rm") or sub == "reset" and "--hard" in rest \
            or sub == "checkout" and ({"--", ".", "--force"} & set(rest) or "f" in short) \
            or sub == "switch" and ({"--force", "--discard-changes"} & set(rest) or "f" in short) \
            or sub == "stash" and {"drop", "clear"} & set(rest) or sub in ("branch", "tag") and ("--delete" in rest or "d" in short.lower()) \
            or sub == "worktree" and "remove" in rest:
        return "delete"
    return None


def gh_sends(low):
    words = [w for w in low if not w.startswith("-")]
    if words[:1] == ["api"]:
        return any(re.match(r"-x|-f|--method|--field|--raw-field|--input", w) for w in low)
    return len(words) > 1 and words[1] not in GH_READS


def web_sends(c):
    """A request with anything more to it than an address to read."""
    if c.name in ("invoke-webrequest", "invoke-restmethod"):
        method = option(c.args, "method")
        return method is not None and method.lower() not in ("get", "head") or any(option(c.args, x) is not None for x in ("body", "infile", "form", "custommethod"))
    if c.name in ("curl", "wget"):
        words = [w or "" for w in c.words]
        for i, w in enumerate(words):
            m = re.match(r"(?:-X|--request|--method)=?(.*)$", w, re.S)
            if m and (m[1] or "".join(words[i+1:i+2])).upper() not in ("GET", "HEAD") or CURL_SENDS.match(w):
                return True
    return False


def text_danger(text):
    """The same for a line of another shell, only by its words: cmd, bash, a script of package.json."""
    for part in re.split(r"[;&|\n()`]+", text):
        words = re.findall(r'"[^"]*"|\'[^\']*\'|\S+', part)
        words = [w.strip("\"'") for w in words]
        while words and (re.match(r"\w+=", words[0]) or words[0].lower() in ("call", "start", "exec", "env", "cross-env", "nohup", "time", "if", "do", "then", "@")):
            words = words[1:]   # what only leads up to a command
        if not words:
            continue
        c = Command(bare(words[0].lstrip("@")), [Arg(None, [w], w) for w in words[1:]], True, [])
        if kind := danger(c) or text_danger(" ".join(inner)) if (inner := shell_text(c)) else danger(c):
            return kind
    return None


# ---------- commands within commands ----------

def bare(name):
    return re.sub(r"\.(exe|cmd|bat|com)$", "", ntpath.basename(name.replace("/", "\\")).lower())


def shell_text(c):
    """The words another shell is to run, or None."""
    words = [w or "" for w in c.words]
    if c.name == "cmd":
        i = next((i for i, w in enumerate(words) if w.lower()[:2] in ("/c", "/k")), None)
        return None if i is None else [words[i][2:], *words[i+1:]]
    if c.name in ("bash", "sh", "zsh"):
        return words[words.index("-c")+1:] if "-c" in words else None
    if c.name in ("wsl", "forfiles"):
        return [w for w in words if not w.startswith(("--", "/p", "/m", "/d"))]
    return None


def ps_text(c):
    """What powershell.exe is to run: (text or None if only known then, whether it is hidden on purpose)."""
    for i, a in enumerate(c.args):
        if a.p is None:   # the default is -Command
            rest = c.args[i:]
        elif a.p.lower() in ("e", "ec") or len(a.p) > 1 and "encodedcommand".startswith(a.p.lower()):
            return None, True
        elif "command".startswith(a.p.lower()):
            rest = c.args[i+1:]
        elif "file".startswith(a.p.lower()):
            return None, False
        elif a.p.lower() in ("executionpolicy", "ep", "ex", "exec", "windowstyle", "w", "version", "outputformat", "inputformat"):
            continue
        else:
            continue
        if a.p is None and i and c.args[i-1].p and c.args[i-1].p.lower() in ("executionpolicy", "ep", "ex", "exec", "windowstyle", "w", "version", "outputformat", "inputformat"):
            continue   # its value
        if any(x.values is None and x.p is None for x in rest):
            return None, False
        return " ".join(x.raw if x.p is not None else " ".join(x.values) for x in rest), False
    return "", False


# ---------- scripts ----------

RUNNERS = dict(python=(".py", ".pyw"), pythonw=(".py", ".pyw"), python3=(".py",), py=(".py", ".pyw"), node=(".js", ".mjs", ".cjs", ".ts"), deno=(".js", ".ts", ".mjs"), bun=(".js", ".ts", ".mjs"),
               tsx=(".ts", ".js"), bash=(".sh",), sh=(".sh",), powershell=(".ps1",), pwsh=(".ps1",), cmd=(".bat", ".cmd"), ruby=(".rb",), uv=(".py",), poetry=(".py",), pipenv=(".py",), conda=(".py",), npx=(".js", ".mjs", ".cjs", ".ts"),
               perl=(".pl",), php=(".php",))
SCRIPTS = (".py", ".pyw", ".js", ".mjs", ".cjs", ".ts", ".ps1", ".bat", ".cmd", ".sh")
STARTERS = {"start-process", "invoke-item"}
JOBS = {"test", "start", "stop", "restart"}   # npm runs these without "run"
PAIRED = {"-X", "-W", "-r", "--require", "--import"}   # options that take the next word
INLINE = {"-c", "-m", "-e", "-p", "--eval", "--print"}   # what follows is code or a module, not a file


def runs(c):
    """What a command runs out of a file: ("file", path), ("module", name), ("job", name), the second None if only known when it runs;
    None if it runs no script."""
    if c.said.lower().endswith(SCRIPTS):
        return "file", c.said
    words = c.words
    if c.name in ("npm", "pnpm", "yarn", "bun"):
        rest = [w for w in words if w is None or not w.startswith("-")]
        if rest[:1] in (["run"], ["run-script"]):
            return ("job", rest[1]) if len(rest) > 1 else None
        if rest and rest[0] in JOBS | {"t", "tst"}:
            return "job", "test" if rest[0] in ("t", "tst") else rest[0]
        return None
    inner = words if c.name in STARTERS else shell_text(c) if c.name in ("cmd", "bash", "sh", "wsl") else None
    if inner is not None:   # another command as text, or in parts
        parts = [p.strip("\"',") for w in inner if w for p in w.split()]
        if script := next((p for p in parts if p.lower().endswith(SCRIPTS)), None):
            return "file", script
        return ("job", None) if {"npm", "pnpm", "yarn", "bun"} & {p.lower() for p in parts} else None
    ends = RUNNERS.get(c.name)
    if not ends:
        return None
    if c.name in ("powershell", "pwsh"):
        file = option(c.args, "file")
        return None if file is None else ("file", file or None)
    for i, w in enumerate(words):
        if w is None:
            return "file", None
        if w in INLINE:
            return ("module", words[i+1]) if w == "-m" and i+1 < len(words) else None
        if not w.startswith("-") and (not i or words[i-1] not in PAIRED) and (w.lower().endswith(ends) or not ntpath.splitext(w)[1] and c.name in ("node", "python", "py", "python3")):
            return "file", w
    return None


def in_skills(path, own):
    """Whether a full path lies in the skills of SightPilot's own folders."""
    return any((ntpath.normpath(path).lower()+"\\").startswith(ntpath.normpath(str(o)).lower()+"\\skills\\") for o in own)


def touches_own(text, commands, known, cwd, own):
    """Whether a command that may change things names SightPilot's own folders for anything but running a script of a skill.
    One kept in a variable counts as that: it may be used for more than what can be seen here."""
    homes = [str(o).lower().rstrip("\\") for o in own]
    if any((cwd.lower()+"\\").startswith(h+"\\") for h in homes):
        return True
    ran = [w[1] for w in map(runs, commands) if w and w[0] == "file" and w[1] and in_skills(w[1], own)]
    marks = (".sightpilot", *homes)
    return any(h in flat(v) for vs in known.values() for v in vs for h in marks) or any(flat(text).count(h) > sum(flat(r).count(h) for r in ran) for h in marks)


def flat(text):
    return text.lower().replace("/", "\\")


# ---------- all of it ----------

def look(parse, text, cwd, trusted, own=(), deep=0):
    """trusted(path) -> bool. own: folders of SightPilot itself, for the user alone to have changed."""
    if len(text) > LONG:
        return Look(danger="opaque")
    r = parse(text)
    if r["error"]:
        return Look(error=r["error"], danger="opaque" if deep else None)
    keeps = any(KEEPS.match(a.get("p") or "") for c in r["commands"] for a in c["args"])
    known = {} if keeps else constants(r["sets"])
    out = Look(cwd=cwd)
    out.commands = [command(c, known) for c in r["commands"]]
    moved = [(c, x) for c, x in zip(r["commands"], out.commands) if x and x.name in ("set-location", "push-location")]
    if moved:   # a cd in front is common; any other leaves it open where the rest runs
        c, x = moved[0]
        to = next((a.values[0] for a in x.args if a.p is None and a.values), None)
        out.cwd = ntpath.normpath(ntpath.join(cwd, to)) if len(moved) == 1 and c["first"] and to else None

    def ok(path):
        if REGISTRY.match(path):
            return re.match(r"(registry::hkey_local_machine|hklm:)", path, re.I) is not None
        if re.match(r"\w{2,}:", path) or path.startswith("~") or out.cwd is None:
            return False
        full = ntpath.join(out.cwd, path)
        return trusted(_fixed_part(full) if WILD & set(full) else full)
    kinds = [CALLS.get(m.lower(), "opaque" if not m else None) for m in r["calls"]]
    out.reads = not (r["files"] or r["odd"]) and all(m.lower() in METHODS for m in r["calls"]) and all(kind_ok(t) for t in r["types"]) \
        and all("var" in s and s["var"].lower().split(":")[-1] != DEFAULTS or ENCODING.fullmatch(s["raw"]) for s in r["sets"])
    out.inside = (out.cwd == cwd or out.cwd is not None and trusted(out.cwd)) and all(ok(d) for d in r["drives"]) and all(ok(s) for s in r["strings"] if DRIVE.search(s) or DOTS.search(s))
    for c in list(out.commands):   # not those added on the way, which were looked at
        if c is None:   # its name is only known when it runs
            kinds.append("opaque")
            out.reads = False
            continue
        kinds.append(danger(c))
        # An object made up on the way may name any file to the command it is passed to.
        reads, inside = only_reads(c), c.name not in FILES or reads_inside(c, ok) and not (r["hash"] and c.before)
        if c.name == "git":   # it compares any two files too
            inside = all(ok(w) for w in c.words if w and w[0] in "\\/")
        inner = shell_text(c)
        if inner is not None:
            kinds.append(text_danger(" ".join(inner)))
        elif c.name == "start-process":
            kinds.append(text_danger(" ".join(w for w in c.words if w and not w.startswith("-") or w and len(w) > 2 and w[1] == "-")))
        elif c.name in ("powershell", "pwsh"):
            said, hidden = ps_text(c)
            if hidden or said and deep >= DEEP:
                kinds.append("opaque")
            elif said:
                x = look(parse, said, out.cwd or cwd, trusted, own, deep+1)
                kinds.append(x.danger)
                reads, inside = c.plain and x.reads, inside and x.inside and out.cwd is not None
                out.commands += x.commands
        out.reads &= reads
        out.inside &= inside
    out.commands = [c for c in out.commands if c]
    if not out.reads and touches_own(text, out.commands, known, cwd, own):
        kinds.append("own")
    out.danger = next((k for k in WHY if k in kinds), None)
    return out


def kind_ok(t):
    return t.lower().removeprefix("system.").removesuffix("[]") in TYPES


def constants(sets):
    """The variables given one plain text and nothing else, by name."""
    count = {}
    for s in sets:
        if "var" in s:
            count[s["var"].lower()] = count.get(s["var"].lower(), 0)+1
    out = {}
    for s in sets:
        v = s.get("v")
        if "var" in s and count[s["var"].lower()] == 1 and v and (got := worth(v, {})):
            out[s["var"].lower()] = got
    return out


def worth(v, known):
    """The texts an expression stands for, or None if they are only known when it runs."""
    if v["k"] == "const":
        return [v["s"]]
    if v["k"] == "var":
        return known.get(v["s"].lower())
    if v["k"] == "list":
        got = [worth(x, known) for x in v["items"]]
        return None if None in got else [x for g in got for x in g]
    if v["k"] == "expand":
        text = v["s"]
        for name in v["vars"]:
            one = known.get(name.lower())
            if not one or len(one) != 1:
                return None
            text = re.sub(r"\$(\{%s\}|%s(?!\w))" % (re.escape(name), re.escape(name)), lambda _: one[0], text, flags=re.I)
        return [text]
    return None


def command(c, known):
    """A Command, or None if what it runs is only known then."""
    name = c["name"] or next(iter(worth(c["worth"], known) or []), None)
    if not name:
        return None
    args = []
    for a in c["args"]:
        v = a.get("v")
        args.append(Arg(a.get("p"), worth(v, known) if v else None, a["raw"], v["k"] if v else ""))
    plain = c["op"] == "Unknown" and c["name"] is not None and not re.search(r"[\\/]", c["said"])
    return Command(bare(name), args, plain, c["before"], c["said"] or name)
