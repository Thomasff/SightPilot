using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>What the start menu can open, read ahead (see Warm) or when first asked for, and again when a name is not found.</summary>
public class Apps(Windows windows) {
    const int ReadMs = 30000;

    // What people call an app: its name in the Start menu.
    static readonly Dictionary<string, string> Aliases = new() {
        ["ppt"] = "powerpoint", ["vscode"] = "visual studio code", ["vs code"] = "visual studio code", ["谷歌浏览器"] = "google chrome",
        ["谷歌"] = "google chrome", ["edge 浏览器"] = "microsoft edge", ["edge浏览器"] = "microsoft edge", ["火狐"] = "firefox",
        ["火狐浏览器"] = "firefox", ["资源管理器"] = "文件资源管理器", ["文件管理器"] = "文件资源管理器", ["cmd"] = "命令提示符",
        ["notepad"] = "记事本", ["mspaint"] = "画图", ["calc"] = "计算器", ["calculator"] = "计算器", ["explorer"] = "文件资源管理器",
    };
    static readonly Dictionary<string, string> Browsers = new() { ["chrome"] = "google chrome", ["msedge"] = "microsoft edge" };   // by process name

    protected Windows Windows => windows;
    internal List<(string Name, string Id)>? All { get; set; }

    internal virtual void Read() {
        string[] command = ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress @(Get-StartApps | Select-Object Name,AppID)"];
        var write = Child.Pipe(out var read);
        using var output = new StreamReader(new FileStream(read, FileAccess.Read, 0), new UTF8Encoding(false, true), false);
        using var process = Start();
        var text = Task.Run(output.ReadToEnd);
        if (Task.WaitAny([text], ReadMs) < 0) {
            Child.Kill(process);
            Task.WaitAny(text);
            throw new TimeoutException("Get-StartApps");
        }
        All = [.. PyJson.Parse(text.GetAwaiter().GetResult() is { Length: > 0 } json ? json : "[]")!.AsArray()
            .Select(x => (x!["Name"]!.GetValue<string>(), x["AppID"]!.GetValue<string>()))];

        Microsoft.Win32.SafeHandles.SafeProcessHandle Start() {
            using (write) return Child.Start(command, null, write, errors: false).Process;
        }
    }

    /// <summary>Read the list on a thread of its own: it takes over a second, which the first open need not wait for.</summary>
    public virtual void Warm() => new Thread(() => {
        try {
            Read();
        } catch (Exception) { }   // it is read again when asked for
    }) { IsBackground = true }.Start();

    string Wanted(string name) {
        string want = PyText.Lower(PyText.Strip(name));
        if (want.EndsWith(".exe", StringComparison.Ordinal)) want = want[..^4];
        if (want is "浏览器" or "默认浏览器" or "browser") {
            if (Windows.DefaultBrowser() is { Length: > 0 } browser) want = browser;
            return Browsers.GetValueOrDefault(want, want);
        }
        return Aliases.GetValueOrDefault(want, want);
    }

    /// <summary>The apps a name may mean: those called so, else those whose name, else whose id, has it as whole words or, in
    /// the name, at the end. "QQ" is not taken for "QQ音乐": see Near.</summary>
    public virtual List<(string Name, string Id)> Find(string name) {
        string want = Wanted(name);
        Func<(string Name, string Id), bool>[] ways = [
            x => PyText.Lower(x.Name) == want,
            x => PyText.Lower(x.Name) is var low && (Whole(want, low) || low.EndsWith(want, StringComparison.Ordinal)),
            x => Whole(want, PyText.Lower(x.Id)),
        ];
        foreach (bool fresh in (bool[])[All is null, true]) {
            if (fresh) Read();
            foreach (var fits in ways)
                if (All!.Where(fits).ToList() is { Count: > 0 } hits) return hits;
        }
        return [];
    }

    /// <summary>re.search(rf"(?&lt;!\w){want}(?!\w)", text)</summary>
    static bool Whole(string want, string text) {
        for (int at = 0; at <= text.Length && (at = text.IndexOf(want, at, StringComparison.Ordinal)) >= 0; at++) {
            Rune.DecodeLastFromUtf16(text.AsSpan(0, at), out var before, out _);   // the replacement character if there is none: no word
            Rune.DecodeFromUtf16(text.AsSpan(at + want.Length), out var after, out _);
            if (!PyText.IsWord(before) && !PyText.IsWord(after)) return true;
        }
        return false;
    }

    /// <summary>Names to offer when Find has none: those that contain it, then those spelled like it.</summary>
    public virtual List<string> Near(string name) {
        string want = Wanted(name);
        var names = new OrderedDictionary<string, string>();
        foreach (var (each, _) in All ?? []) names[PyText.Lower(each)] = each;
        var close = names.Keys.Where(x => x.Contains(want, StringComparison.Ordinal)).Concat(Difflib.CloseMatches(want, names.Keys, 5, 0.6));
        return [.. close.Distinct().Select(x => names[x]).Take(5)];
    }

    /// <summary>IOException if Windows cannot.</summary>
    public virtual void Start(string id) => Windows.StartFile(@"shell:AppsFolder\" + id);
}
