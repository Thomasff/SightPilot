using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>
/// What SightPilot has for itself outside of the user's files. Deleting temporary files of the conversation and installing
/// libraries into its own Python are left to the reviewer, as far as nothing else can be meant: all that runs before is known
/// not to change what the names stand for. All other deleting and installing is for the user to decide.
/// </summary>
/// <param name="Temp">The folder for temporary files of the conversation, its real path.</param>
/// <param name="Python">The folder of the environment all skills share.</param>
public sealed record Ours(string? Temp, string? Python) {
    static readonly HashSet<string> Switches = ["recurse", "r", "force", "confirm", "verbose"], Acts = ["erroraction", "ea"];
    static readonly HashSet<string> PipFlags = ["-U", "--upgrade", "-q", "--quiet", "--no-input", "--disable-pip-version-check", "--no-cache-dir", "--prefer-binary"];
    static readonly Regex Library = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]*(\[[A-Za-z0-9._,-]+\])?((==|>=|<=|~=|!=|<|>)[A-Za-z0-9.*]+(,(==|>=|<=|~=|!=|<|>)[A-Za-z0-9.*]+)*)?\z", RegexOptions.CultureInvariant);
    static readonly Regex Archive = new(@"\.(whl|zip|tar|t?gz|t?bz2?|tbz|t?xz|t?lz|tlz|lzma)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);   // pip takes them for files
    static readonly Regex Settings = new(@"\A(\$env:(PYTHONIOENCODING|PYTHONUTF8)|\$OutputEncoding|\[(System\.)?Console\]::(Out|In)putEncoding)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);   // of how text is written
    static readonly Regex Tries = new(@"\A\s*import [\w., ]+\z", RegexOptions.CultureInvariant);
    static readonly HashSet<string> Taken = ["pip", "__future__", "importlib"], Asks = ["readalltext", "readalllines", "exists", "combine", "getfullpath", "getfilename", "getdirectoryname"];
    static readonly Regex Linking = new("junction|symboliclink|hardlink|mklink", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What the reviewer is told of a command that may be left to it, null for any other.</summary>
    /// <param name="kind">Its danger by itself.</param>
    /// <param name="whole">The parser's answer.</param>
    /// <param name="part">The command in it.</param>
    /// <param name="start">See Commands.Constants.</param>
    internal string? Note(string? kind, JsonObject whole, JsonNode? part, string cwd, Dictionary<string, List<string>> start) {
        if (kind is not ("delete" or "install" or null)) return null;
        if (whole.Part("odd").True()) return null;
        if (whole.All("sets").Any(s => !Settings.IsMatch(s.Part("raw").Text()) && (s.Get("var") is not JsonValue v || v.Text().Contains(':') || PyText.Lower(v.Text()) == "psdefaultparametervalues"))) return null;
        Command? Read(JsonNode? p) => Commands.Command(p, Commands.Constants(whole.All("sets"), start, At(p)));
        bool Before(JsonNode? x) => part.Part("again").True() || At(x) < part.Part("end")!.GetValue<int>();   // also in its own arguments
        if (Read(part) is not { } c) return null;
        if (whole.All("uses").Any(u => Before(u) && PyText.Lower(u.Part("m").Text()) is var m && !Commands.Methods.Contains(m) && !Asks.Contains(m))) return null;
        if (whole.All("commands").Any(p => p != part && Before(p) && !(p.Part("op").Text() != "Dot" && Read(p) is { } x && Harmless(x, kind, cwd)))) return null;
        if (kind == "delete") return Clears(c, cwd) && !whole.Texts("strings").Any(Linking.IsMatch)
            ? Lang.Of($"Remove-Item 要删的都在 {Temp} 里。这是程序给这个对话放临时文件的文件夹，里面是助手自己的中间文件，不是用户的文件",
                $"All that Remove-Item is to delete is in {Temp}. This is where the program keeps temporary files of this conversation: the assistant's own, not the user's") : null;
        if (kind == "install" ? !Installs(c, cwd) : !Creates(c)) return null;
        return Lang.Of($"{Python} 是 SightPilot 自己跑脚本用的 Python 环境，不是用户的，允许写入。在里面建环境、装任务要用的库是普通步骤，不算改系统，也不算超出信任目录；库名不像任务会用到的，仍不放行",
            $"{Python} is SightPilot's own Python environment for running scripts, not the user's, and may be written to. Creating it and installing libraries the task needs is an ordinary step and counts neither as changing the system nor as leaving the trusted folders; if a library does not look like one the task would use, still do not let it through");
    }

    static int At(JsonNode? x) => x.Part("at")!.GetValue<int>();

    /// <summary>Whether names, folders and links are the same after it. A program of its own cannot change the first two, and could itself do what it may make a link for.</summary>
    bool Harmless(Command c, string? kind, string cwd) => c.Args.All(a => a.Kind != "splat") && (Commands.OnlyReads(c) || Creates(c) || Installs(c, cwd)
        || c.Name is "python" or "python3" or "py" && Program(c) && c.Words is ["-c", { } code] && Tries.IsMatch(code)
        || kind == "delete" && (c.Name == "remove-item" && c.Plain || Commands.Target(c) is not null || Commands.MakesFolder(c) || Commands.Copies(c)
            || Program(c) && (c.Name is "python" or "python3" or "py" or "node" || c.Name == "powershell" && Commands.Runs(c) is not null)));

    /// <summary>Not a script of that name.</summary>
    static bool Program(Command c) => c.Plain || PyText.Lower(c.Said).EndsWith(".exe", StringComparison.Ordinal);

    /// <summary>Whether all it deletes is known and lies in the temporary folder, also where links lead to.</summary>
    bool Clears(Command c, string cwd) {
        if (Temp is null || c.Name != "remove-item" || !c.Plain || c.Before.Count > 0) return false;
        string within = PyPath.Join(PyPath.NormCase(Temp), "");
        bool In(string path) => PyPath.NormCase(PyPath.RealPath(path)).StartsWith(within, StringComparison.Ordinal);
        int found = 0;
        for (int i = 0; i < c.Args.Count; i++) {
            var a = c.Args[i];
            if (a.P is { } given) {
                string p = PyText.Lower(given);
                if (Switches.Contains(p)) continue;
                if (Acts.Contains(p)) {
                    if (a.Kind == "") i++;
                    continue;
                }
                if (p is not ("path" or "literalpath")) return false;
                if (a.Kind == "") continue;   // the paths come next
            }
            if (a.Values is not { Count: > 0 } paths) return false;
            foreach (string path in paths) {
                if (path == "" || path.StartsWith('~') || path.StartsWith('\\') || path.StartsWith('/') || FileText.Wild(path) || path.IndexOf(':') is >= 0 and not 1) return false;
                string full = PyPath.AbsPath(PyPath.Join(cwd, path));
                if (!In(full) || !new Links(In).Walk(full, [], Links.All, false)) return false;
                found++;
            }
        }
        return found > 0;
    }

    /// <summary>Whether it is python -m pip install of our own Python, with nothing but names of libraries.</summary>
    bool Installs(Command c, string cwd) {
        if (Python is null || Commands.Same("", c.Said) != Commands.Same(Python, @"Scripts\python.exe") || !PyPath.IsAbs(c.Said)) return false;
        if (PyPath.IsDir(cwd) && Directory.EnumerateFileSystemEntries(cwd).Any(f => Taken.Contains(PyText.Lower(PyPath.BaseName(f)).Split('.')[0]))) return false;   // it would be run instead
        return c.Words is ["-m", "pip", "install", .. var rest] && rest.Any(w => w?.StartsWith('-') == false) && rest.All(w => w is not null && (PipFlags.Contains(w) || Library.IsMatch(w) && !Archive.IsMatch(w) && !Archive.IsMatch(w.Split('[')[0])));
    }

    /// <summary>Whether it is python -m venv for our own.</summary>
    bool Creates(Command c) => Python is not null && c.Name is "python" or "python3" or "py" && c.Words is ["-m", "venv", .. var rest] && rest.Where(w => w != "--clear").ToList() is [{ } folder] && PyPath.IsAbs(folder)
        && Commands.Same("", folder) == Commands.Same("", Python);
}
