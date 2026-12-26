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
        ["谷歌"] = "google chrome", ["chrome browser"] = "google chrome", ["edge browser"] = "microsoft edge", ["firefox browser"] = "firefox", ["edge 浏览器"] = "microsoft edge", ["edge浏览器"] = "microsoft edge", ["火狐"] = "firefox",
        ["火狐浏览器"] = "firefox", ["资源管理器"] = "文件资源管理器", ["文件管理器"] = "文件资源管理器", ["cmd"] = "命令提示符",
        ["notepad"] = "记事本", ["mspaint"] = "画图", ["calc"] = "计算器", ["calculator"] = "计算器", ["explorer"] = "文件资源管理器",
    };
    // What comes with Windows or has a name in both languages is called by that of Windows in the Start menu, and by that of the
    // assistant in what the model writes.
    static readonly string[][] Both = [
        ["文件资源管理器", "file explorer"], ["命令提示符", "command prompt"], ["记事本", "notepad"], ["画图", "paint"], ["计算器", "calculator"],
        ["设置", "settings"], ["终端", "terminal"], ["截图工具", "snipping tool"], ["任务管理器", "task manager"], ["控制面板", "control panel"],
        ["照片", "photos"], ["相机", "camera"], ["时钟", "clock"], ["日历", "calendar"], ["微信", "wechat"], ["企业微信", "wecom"], ["钉钉", "dingtalk"],
        ["飞书", "feishu", "lark"], ["便笺", "sticky notes"], ["qq音乐", "qq music"], ["网易云音乐", "netease cloud music"], ["腾讯会议", "tencent meeting"],
    ];
    // The same in every language of Windows, by the first name in Both. Not all have one that says what they are.
    static readonly Dictionary<string, string> Ids = new() {
        ["文件资源管理器"] = "Microsoft.Windows.Explorer", ["记事本"] = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", ["画图"] = "Microsoft.Paint_8wekyb3d8bbwe!App",
        ["计算器"] = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ["设置"] = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        ["终端"] = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", ["截图工具"] = "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", ["控制面板"] = "Microsoft.Windows.ControlPanel",
        ["相机"] = "Microsoft.WindowsCamera_8wekyb3d8bbwe!App", ["时钟"] = "Microsoft.WindowsAlarms_8wekyb3d8bbwe!App", ["便笺"] = "Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe!App",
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
        if (want is "浏览器" or "默认浏览器" or "browser" or "web browser" or "default browser") {
            if (Windows.DefaultBrowser() is { Length: > 0 } browser) want = browser;
            return Browsers.GetValueOrDefault(want, want);
        }
        return Aliases.GetValueOrDefault(want, want);
    }

    /// <summary>The name in the Start menu, then what it may be called there in the other language.</summary>
    List<string> Calls(string name) {
        string want = Wanted(name);
        return [want, .. (Both.FirstOrDefault(b => b.Contains(want)) ?? []).Where(x => x != want)];
    }

    /// <summary>The apps a name may mean: those called so, else what comes with Windows under that name, else those whose name, else
    /// whose id, has it as whole words or, in the name, at the end. "QQ" is not taken for "QQ音乐": see Near.</summary>
    public virtual List<(string Name, string Id)> Find(string name) {
        var calls = Calls(name);
        string? id = Both.FirstOrDefault(b => b.Contains(calls[0])) is { } both ? Ids.GetValueOrDefault(both[0]) : null;
        Func<(string Name, string Id), string, bool>[] ways = [
            (x, want) => PyText.Lower(x.Name) == want,
            (x, want) => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase),
            (x, want) => PyText.Lower(x.Name) is var low && (Whole(want, low) || low.EndsWith(want, StringComparison.Ordinal)),
            (x, want) => Whole(want, PyText.Lower(x.Id)),
        ];
        foreach (bool fresh in (bool[])[All is null, true]) {
            if (fresh) Read();
            foreach (var fits in ways)
                foreach (string want in fits == ways[0] ? calls : calls[..1])   // in the other language only the whole name: 画图 is not Paint 3D
                    if (All!.Where(x => fits(x, want)).ToList() is { Count: > 0 } hits) return hits;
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
        List<string> calls = Lang.En ? Calls(name) : [Wanted(name)];
        var names = new OrderedDictionary<string, string>();
        foreach (var (each, _) in All ?? []) names[PyText.Lower(each)] = each;
        var close = names.Keys.Where(x => calls.Exists(want => x.Contains(want, StringComparison.Ordinal))).Concat(calls.SelectMany(want => Difflib.CloseMatches(want, names.Keys, 5, 0.6)));
        return [.. close.Distinct().Select(x => names[x]).Take(5)];
    }

    /// <summary>IOException if Windows cannot.</summary>
    public virtual void Start(string id) => Windows.StartFile(@"shell:AppsFolder\" + id);
}
