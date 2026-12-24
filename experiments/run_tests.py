"""Runs the offline Python tests in several processes at once, about a minute instead of ten. All of them, or those named:
.lab/env/office/Scripts/python.exe experiments/run_tests.py [host/test_host ...]
Not those of voice, which need their own environment. A test that fails only here may be one that minds a busy computer:
run it by itself to tell."""
import os
import subprocess
import sys
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
FOLDERS = ("correction", "desktop", "host", "tools", "vision")
ATONCE = max(1, min(12, (os.cpu_count() or 2)//2))   # leave the rest to the user
CHUNK = 6   # tests in one process: fewer cost more starts, more let one slow process hold up the end


def names(suite):
    for t in suite:
        if isinstance(t, unittest.TestSuite):
            yield from names(t)
        else:
            yield t.id()


def python(folder, *args):
    return subprocess.run([sys.executable, *args], cwd=HERE/folder, capture_output=True, encoding="utf8", errors="replace",
                          env={**os.environ, "PYTHONUTF8": "1"}, creationflags=subprocess.CREATE_NO_WINDOW)


def chunks(name):
    """A module's tests, spread so that slow neighbours do not end up together."""
    folder, module = name.split("/")
    r = python(folder, str(Path(__file__).resolve()), "--list", module)
    if r.returncode:
        sys.exit(f"{name}\n{r.stderr}")
    tests = [x[5:] for x in r.stdout.splitlines() if x.startswith("test ")]
    n = -(-len(tests)//CHUNK)
    return [(folder, tests[i::n]) for i in range(n)]


def main():
    if sys.argv[1:2] == ["--list"]:
        sys.path.insert(0, os.getcwd())
        for t in names(unittest.defaultTestLoader.loadTestsFromName(sys.argv[2])):
            print("test", t)
        return
    start, failed = time.monotonic(), 0
    modules = [a.replace("\\", "/").removesuffix(".py") for a in sys.argv[1:]] or \
        [f"{f}/{p.stem}" for f in FOLDERS for p in sorted((HERE/f).glob("test_*.py"))]
    with ThreadPoolExecutor(ATONCE) as pool:
        todo = [c for m in pool.map(chunks, modules) for c in m]
        for r in pool.map(lambda c: python(c[0], "-m", "unittest", *c[1]), todo):
            if r.returncode:
                failed += 1
                print(r.stderr)
    print(f"{sum(len(t) for _, t in todo)} tests in {time.monotonic()-start:.0f} s:", f"failures in {failed} of {len(todo)} parts" if failed else "all OK")
    sys.exit(bool(failed))


if __name__ == "__main__":
    main()
