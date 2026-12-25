using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SightPilot.Agent.Work;

/// <summary>The user's Python for the scripts of skills: finds one without starting any, and tells
/// the model how to use the environment made from it. Nothing is ever installed into the user's own.</summary>
public static partial class Pythons {
    public sealed record Found(string Path, string Version, string Source);

    const int Oldest = 9;   // 3.9
    static readonly string[] Condas = ["miniconda3", "anaconda3", "miniforge3"];

    // \s is a little less here than in Python.
    [GeneratedRegex(@"#define[\s\x1c-\x1f]+PY_VERSION[\s\x1c-\x1f]+""([^""]+)""")] private static partial Regex Header();
    [GeneratedRegex(@"^home[\s\x1c-\x1f]*=[\s\x1c-\x1f]*(.+?)[\s\x1c-\x1f]*$", RegexOptions.Multiline)] private static partial Regex Home();
    [GeneratedRegex(@"\Apython3(\d+)\.dll\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Dll();
    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    [GeneratedRegex(@"'[^']*'?|%(%|[^%]*%?)|\$(\$|[-A-Za-z0-9_]+|\{[^}]*\}?)")] private static partial Regex Variable();

    /// <summary>What an environment can be made from, the newest first and test releases last.</summary>
    public static List<Found> Find() => Find(FromRegistry(), FromPath(), FromConda());

    internal static List<Found> Find(IEnumerable<string> registry, IEnumerable<string> path, IEnumerable<string> conda) {
        var found = new List<Found>();
        var seen = new HashSet<string>();
        foreach (var (source, places) in new[] { ("registry", registry), ("PATH", path), ("conda", conda) })
            foreach (string place in places) {
                string exe = PyPath.AbsPath(place);
                // The first may take long to answer; the second only opens the Store.
                if (exe.StartsWith(@"\\", StringComparison.Ordinal) || PyText.Lower(exe).Contains(@"\windowsapps\")) continue;
                if (Version(PyPath.DirName(exe)) is { } version && seen.Add(PyPath.NormCase(PyPath.RealPath(exe)))) found.Add(new(exe, version, source));
            }
        return [.. found.OrderByDescending(p => p.Version, Comparer<string>.Create(Order))];
    }

    /// <summary>The release first, so that 3.14.0 comes after 3.14.0rc1 and any release after a test one.</summary>
    internal static int Order(string a, string b) {
        int by = Release(a).CompareTo(Release(b));
        if (by != 0) return by;
        var (x, y) = (Numbers(a), Numbers(b));
        for (int i = 0; i < x.Length && i < y.Length; i++)
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        return x.Length.CompareTo(y.Length);
    }

    /// <summary>version.replace(".", "").isdigit()</summary>
    static bool Release(string version) {
        string all = version.Replace(".", "");
        return all != "" && all.EnumerateRunes().All(c => CharUnicodeInfo.GetDigitValue(c.ToString(), 0) >= 0);
    }

    static BigInteger[] Numbers(string version) => [.. Digits().Matches(version).Select(m => Number(m.Value))];

    /// <summary>int(digits), which may be those of any script.</summary>
    static BigInteger Number(string digits) => digits.Aggregate(BigInteger.Zero, (n, c) => n * 10 + CharUnicodeInfo.GetDecimalDigitValue(c));

    /// <summary>Where installers put their entry (PEP 514).</summary>
    internal static IEnumerable<string> FromRegistry() {
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) }) {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            foreach (string company in Keys(root, @"Software\Python"))
                foreach (string tag in Keys(root, company))
                    if (Default(root, tag + @"\InstallPath") is { } folder) yield return PyPath.Join(folder, "python.exe");
        }
    }

    static List<string> Keys(RegistryKey root, string path) {
        try {
            using var k = root.OpenSubKey(path);
            return k is null ? [] : [.. k.GetSubKeyNames().Select(n => $@"{path}\{n}")];
        } catch (Exception e) when (FileErrors.Any(e)) {
            return [];
        }
    }

    /// <summary>winreg.QueryValue: "" for a key without a default value, null where Python has an OSError.</summary>
    internal static string? Default(RegistryKey root, string path) {
        try {
            using var k = root.OpenSubKey(path);
            if (k is null) return null;
            if (k.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } value) return "";
            return k.GetValueKind("") == RegistryValueKind.String ? ((string)value).Split('\0')[0] : null;
        } catch (Exception e) when (FileErrors.Any(e)) {
            return null;
        }
    }

    internal static IEnumerable<string> FromPath(Func<string, string?>? env = null) {
        env ??= Environment.GetEnvironmentVariable;
        foreach (string part in (env("PATH") ?? "").Split(';')) {
            string d = ExpandVars(part.Trim('"', ' '), env);
            if (PyPath.IsAbs(d) && !d.StartsWith(@"\\", StringComparison.Ordinal))
                yield return PyPath.Join(Base(PyPath.DirName(PyPath.NormPath(d))) ?? d, "python.exe");
        }
    }

    /// <summary>What an environment was made from; null if this is none.</summary>
    internal static string? Base(string env) => Read(PyPath.Join(env, "pyvenv.cfg")) is { } cfg && Home().Match(cfg) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Path(path).read_text("utf-8", "replace"), null where that is an OSError.</summary>
    static string? Read(string path) {
        try {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // somebody may be writing it
            var raw = new MemoryStream();
            file.CopyTo(raw);
            return Encoding.UTF8.GetString(raw.GetBuffer(), 0, (int)raw.Length).Replace("\r\n", "\n").Replace('\r', '\n');
        } catch (Exception e) when (FileErrors.Any(e)) {
            return null;
        }
    }

    internal static IEnumerable<string> FromConda(Func<string, string?>? env = null) {
        env ??= Environment.GetEnvironmentVariable;
        if (env("CONDA_EXE") is { Length: > 0 } exe) yield return PyPath.Join(PyPath.DirName(PyPath.DirName(exe)), "python.exe");
        string? home = env("USERPROFILE") ?? (env("HOMEPATH") is { } p ? PyPath.Join(env("HOMEDRIVE") ?? "", p) : null);
        if (home is null) throw new InvalidOperationException("Could not determine home directory.");
        // Those under envs belong to single projects and come and go.
        var known = PyText.Lines(Read(PyPath.Join(home, ".conda", "environments.txt")) ?? "").Select(PyText.Strip).Where(d => d != "" && !PyText.Lower(d).Contains(@"\envs\"));
        var usual = new[] { home, env("LOCALAPPDATA") ?? "", env("PROGRAMDATA") ?? "" }.Where(f => f != "").SelectMany(f => Condas, (f, c) => PyPath.Join(f, c));
        foreach (string d in known.Concat(usual)) yield return PyPath.Join(d, "python.exe");
    }

    /// <summary>os.path.expandvars</summary>
    internal static string ExpandVars(string path, Func<string, string?> env) => Variable().Replace(path, m => {
        if (m.Groups[1] is { Success: true, Value: var percent })
            return percent == "%" ? percent : percent.EndsWith('%') ? env(percent[..^1]) ?? m.Value : m.Value;
        if (m.Groups[2] is not { Success: true, Value: var name }) return m.Value;
        if (name == "$") return name;
        if (name.StartsWith('{')) {
            if (!name.EndsWith('}')) return m.Value;
            name = name[1..^1];
        }
        return env(name) ?? m.Value;
    });

    /// <summary>Of the Python in a folder, null if there is none that can make an environment: too old, or without its library.
    /// A link that leads nowhere does not count.</summary>
    internal static string? Version(string folder) {
        if (!new[] { "python.exe", @"Lib\venv", @"Lib\ensurepip" }.All(x => PyPath.Exists(PyPath.Join(folder, x)))) return null;
        string? minor = Names(folder, "python3*.dll").Select(n => Dll().Match(n)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        if (minor is null || Number(minor) < Oldest) return null;
        return Read(PyPath.Join(folder, "include/patchlevel.h")) is { } text && Header().Match(text) is { Success: true } said ? said.Groups[1].Value : $"3.{minor}";
    }

    /// <summary>The names in a folder that fit, as glob has them: none if it cannot be read.</summary>
    static List<string> Names(string folder, string pattern) {
        try {
            return [.. Directory.EnumerateFileSystemEntries(folder, pattern).Select(PyPath.BaseName)];
        } catch (Exception e) when (FileErrors.Any(e)) {
            return [];
        }
    }

    /// <summary>For the prompt. env: the folder of the environment all skills share, whether or not it is there yet.</summary>
    public static string Describe(string env) => Describe(env, Find);

    internal static string Describe(string env, Func<List<Found>> find) {
        env = PyPath.AbsPath(env);
        string exe = PyPath.Join(env, "Scripts", "python.exe");
        string call = $"& {Quoted(exe)}";
        var (made, libs) = (Base(env), Libs(env));
        string how = Lang.Of($"""
            - 运行：`{call} -X utf8 '脚本的完整路径' 参数`。不加 `-X utf8` 中文会乱码。skill 自带的脚本直接写完整路径，不要先存进变量，也不要进到 skill 的文件夹里运行，否则每次都要问用户。
            - 短代码不用另存文件，照下面写。代码里只用单引号，双引号会丢：
            {call} -X utf8 -c @'
            print('你好')
            '@
            """, $"""
            - To run a script: `{call} -X utf8 'full path of the script' arguments`. Without `-X utf8`, text that is not ASCII, such as Chinese, comes out garbled. For a script that comes with a skill, write its full path directly; do not put it into a variable first, and do not go into the skill's folder to run it, or the user has to be asked every time.
            - Short code need not be saved to a file; write it as below. Use only single quotes in the code, as double quotes get lost:
            {call} -X utf8 -c @'
            print('hello')
            '@
            """);
        if (PyPath.IsFile(exe) && made is not null && PyPath.IsFile(PyPath.Join(made, "python.exe")) && libs.ContainsKey("pip")) {
            string has = string.Join(Lang.Of("、", ", "), libs.Where(l => l.Key is not ("pip" or "setuptools")).OrderBy(l => l.Key, Comparer<string>.Create(PyText.Compare)).Select(l => $"{l.Key} {l.Value}"));
            return Lang.Of($"""
                跑脚本用这个 Python：{exe}
                - 已装的库：{(has == "" ? "还没有" : has)}
                - 缺库就装到这里，要用的一次装齐，会弹窗问用户：`{call} -m pip install 库名`
                {how}
                """, $"""
                Use this Python to run scripts: {exe}
                - Libraries installed: {(has == "" ? "none yet" : has)}
                - If a library is missing, install it here, all that are needed at once; a popup asks the user: `{call} -m pip install library-name`
                {how}
                """);
        }
        var found = find();
        if (found.Count == 0)
            return Lang.Of($"""
                这台电脑上没有找到能用的 Python（要 3.9 以上）。要跑脚本时，先告诉用户需要装 Python，可以自己去 python.org 下载，也可以同意你来装：
                - 安装，会弹窗问用户：`winget install --id Python.Python.3.13 --exact --source winget --scope user`
                - 装好后一般在 `$env:LOCALAPPDATA\Programs\Python\Python313\python.exe`。不要往里面装库，先用它的 `-m venv` 在 `{env}` 建一个环境，库装在环境里。
                """, $"""
                No usable Python was found on this computer (3.9 or later is needed). When a script has to be run, first tell the user that Python needs to be installed: they can download it from python.org themselves, or agree to you installing it:
                - To install it, with a popup asking the user: `winget install --id Python.Python.3.13 --exact --source winget --scope user`
                - Once installed, it is usually at `$env:LOCALAPPDATA\Programs\Python\Python313\python.exe`. Do not install libraries into it; first use its `-m venv` to create an environment at `{env}`, and install the libraries in that environment.
                """);
        return Lang.Of($$"""
            跑脚本用的 Python 环境还没建。要用时先建好并装上需要的库，只要一次，会弹窗问用户。库名照 skill 里写的，一次装齐：
            - `& {{Quoted(found[0].Path)}} -m venv --clear {{Quoted(env)}}; if ($?) { {{call}} -m pip install 库名 }`
            - 不要往用户自己的 Python 里装库。
            建好以后：
            {{how}}
            """, $$"""
            The Python environment for running scripts has not been created yet. When you need it, first create it and install the libraries needed; this is done only once, and a popup asks the user. Use the library names given in the skill, and install them all at once:
            - `& {{Quoted(found[0].Path)}} -m venv --clear {{Quoted(env)}}; if ($?) { {{call}} -m pip install library-name }`
            - Do not install libraries into the user's own Python.
            Once it is created:
            {{how}}
            """);
    }

    internal static string Quoted(string path) => "'" + path.Replace("'", "''") + "'";

    /// <summary>What is installed there: version by name.</summary>
    internal static Dictionary<string, string> Libs(string env) {
        var libs = new Dictionary<string, string>();
        foreach (string file in Names(PyPath.Join(env, "Lib", "site-packages"), "*.dist-info")) {
            if (file.StartsWith('.')) continue;   // hidden, for glob
            string name = file[..^".dist-info".Length];
            int dash = name.LastIndexOf('-');
            libs[PyText.Lower(name[..Math.Max(dash, 0)].Replace('_', '-'))] = name[(dash + 1)..];
        }
        return libs;
    }
}
