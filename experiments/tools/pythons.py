"""The user's Python for the scripts of skills (docs/file-work-design.md): finds one without starting any, and tells the
model how to use the environment made from it. Nothing is ever installed into the user's own.
"""
import glob
import os
from pathlib import Path
import re
import winreg

OLDEST = (3, 9)
CONDAS = ("miniconda3", "anaconda3", "miniforge3")
HEADER = re.compile(r'#define\s+PY_VERSION\s+"([^"]+)"')


def find():
    """What an environment can be made from, dict(path, version, source), the newest first and test releases last."""
    out = {}
    for source, places in (("registry", _registry), ("PATH", _path), ("conda", _conda)):
        for exe in places():
            exe = os.path.abspath(exe)
            if exe.startswith("\\\\") or "\\windowsapps\\" in exe.lower():   # may take long to answer; only opens the Store
                continue
            if version := _version(os.path.dirname(exe)):
                out.setdefault(os.path.normcase(os.path.realpath(exe)), dict(path=exe, version=version, source=source))
    return sorted(out.values(), key=lambda p: _order(p["version"]), reverse=True)


def _order(version):
    """The release first, so that 3.14.0 comes after 3.14.0rc1 and any release after a test one."""
    return version.replace(".", "").isdigit(), [int(n) for n in re.findall(r"\d+", version)]


def _registry():
    """Where installers put their entry (PEP 514)."""
    for root, view in ((winreg.HKEY_CURRENT_USER, 0), (winreg.HKEY_LOCAL_MACHINE, winreg.KEY_WOW64_64KEY), (winreg.HKEY_LOCAL_MACHINE, winreg.KEY_WOW64_32KEY)):
        for company in _keys(root, r"Software\Python", view):
            for tag in _keys(root, company, view):
                try:
                    with winreg.OpenKey(root, tag + r"\InstallPath", 0, winreg.KEY_READ | view) as k:
                        yield os.path.join(winreg.QueryValue(k, None), "python.exe")
                except OSError:
                    pass


def _keys(root, path, view):
    try:
        with winreg.OpenKey(root, path, 0, winreg.KEY_READ | view) as k:
            return [f"{path}\\{winreg.EnumKey(k, i)}" for i in range(winreg.QueryInfoKey(k)[0])]
    except OSError:
        return []


def _path():
    for d in os.environ.get("PATH", "").split(os.pathsep):
        d = os.path.expandvars(d.strip('" '))
        if os.path.isabs(d) and not d.startswith("\\\\"):
            yield os.path.join(_base(os.path.dirname(os.path.normpath(d))) or d, "python.exe")


def _base(env):
    """What an environment was made from; None if this is none."""
    try:
        cfg = (Path(env)/"pyvenv.cfg").read_text("utf-8", "replace")
    except OSError:
        return None
    return (m := re.search(r"^home\s*=\s*(.+?)\s*$", cfg, re.M)) and m[1]


def _conda():
    if exe := os.environ.get("CONDA_EXE"):
        yield os.path.join(os.path.dirname(os.path.dirname(exe)), "python.exe")
    try:
        known = Path("~/.conda/environments.txt").expanduser().read_text("utf-8", "replace").splitlines()
    except OSError:
        known = []
    # Those under envs belong to single projects and come and go.
    known = [d.strip() for d in known if d.strip() and "\\envs\\" not in d.lower()]
    for d in known + [os.path.join(p, c) for p in (os.path.expanduser("~"), os.environ.get("LOCALAPPDATA", ""), os.environ.get("PROGRAMDATA", "")) if p for c in CONDAS]:
        yield os.path.join(d, "python.exe")


def _version(folder):
    """Of the Python in a folder, None if there is none that can make an environment: too old, or without its library."""
    if not all(os.path.exists(os.path.join(folder, x)) for x in ("python.exe", r"Lib\venv", r"Lib\ensurepip")):
        return None
    dll = next((m for f in glob.glob(os.path.join(glob.escape(folder), "python3*.dll")) if (m := re.fullmatch(r"python3(\d+)\.dll", os.path.basename(f), re.I))), None)
    if not dll or (3, int(dll[1])) < OLDEST:
        return None
    try:
        said = HEADER.search((Path(folder)/"include/patchlevel.h").read_text("utf-8", "replace"))
    except OSError:
        said = None
    return said[1] if said else f"3.{dll[1]}"


def describe(env):
    """For the prompt. env: the folder of the environment all skills share, whether or not it is there yet."""
    env = os.path.abspath(env)
    exe = os.path.join(env, "Scripts", "python.exe")
    call = f"& {_quoted(exe)}"
    base, libs = _base(env), _libs(env)
    how = f"""- 运行：`{call} -X utf8 '脚本的完整路径' 参数`。不加 `-X utf8` 中文会乱码。skill 自带的脚本直接写完整路径，不要先存进变量，也不要进到 skill 的文件夹里运行，否则每次都要问用户。
- 短代码不用另存文件，照下面写。代码里只用单引号，双引号会丢：
{call} -X utf8 -c @'
print('你好')
'@"""
    if os.path.isfile(exe) and base and os.path.isfile(os.path.join(base, "python.exe")) and "pip" in libs:
        has = "、".join(f"{n} {v}" for n, v in sorted(libs.items()) if n not in ("pip", "setuptools")) or "还没有"
        return f"""跑脚本用这个 Python：{exe}
- 已装的库：{has}
- 缺库就装到这里，要用的一次装齐，会弹窗问用户：`{call} -m pip install 库名`
{how}"""
    found = find()
    if not found:
        return """这台电脑上没有找到能用的 Python（要 3.9 以上）。要跑脚本时，先告诉用户需要装 Python，可以自己去 python.org 下载，也可以同意你来装：
- 安装，会弹窗问用户：`winget install --id Python.Python.3.13 --exact --source winget --scope user`
- 装好后一般在 `$env:LOCALAPPDATA\\Programs\\Python\\Python313\\python.exe`。不要往里面装库，先用它的 `-m venv` 在 """ + f"`{env}` 建一个环境，库装在环境里。"
    return f"""跑脚本用的 Python 环境还没建。要用时先建好并装上需要的库，只要一次，会弹窗问用户。库名照 skill 里写的，一次装齐：
- `& {_quoted(found[0]["path"])} -m venv --clear {_quoted(env)}; if ($?) {{ {call} -m pip install 库名 }}`
- 不要往用户自己的 Python 里装库。
建好以后：
{how}"""


def _quoted(path):
    return "'" + path.replace("'", "''") + "'"


def _libs(env):
    """What is installed there: version by name."""
    names = (os.path.basename(d)[:-len(".dist-info")] for d in glob.glob(os.path.join(glob.escape(env), "Lib", "site-packages", "*.dist-info")))
    return {n.replace("_", "-").lower(): v for n, _, v in (x.rpartition("-") for x in names)}
