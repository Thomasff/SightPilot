namespace SightPilot.Core;

/// <summary>Memories are filed by process name, rules name an app by a word of its window title, and people know it by
/// yet another name. This ties the three together for common apps; any other app goes by what it is given.</summary>
public static class KnownApps {
    static readonly (string Id, string Name, string Title)[] All = [
        ("excel", "Excel", "Excel"), ("winword", "Word", "Word"), ("powerpnt", "PowerPoint", "PowerPoint"),
        ("outlook", "Outlook", "Outlook"), ("onenote", "OneNote", "OneNote"), ("wps", "WPS", "WPS"),
        ("code", "VS Code", "Visual Studio Code"), ("devenv", "Visual Studio", "Visual Studio"),
        ("msedge", "Edge", "Edge"), ("chrome", "Chrome", "Chrome"), ("firefox", "Firefox", "Firefox"),
        ("explorer", "文件资源管理器", "文件资源管理器"), ("notepad", "记事本", "记事本"), ("mspaint", "画图", "画图"),
        ("windowsterminal", "终端", "终端"), ("weixin", "微信", "微信"), ("wxwork", "企业微信", "企业微信"),
        ("qq", "QQ", "QQ"), ("dingtalk", "钉钉", "钉钉"), ("feishu", "飞书", "飞书"),
        ("calculatorapp", "计算器", "计算器"), ("systemsettings", "设置", "设置"),
    ];

    /// <summary>What the user calls it, in the language in use.</summary>
    public static string NameOf(string id) => id switch {
        "explorer" => Texts.AppExplorer, "notepad" => Texts.AppNotepad, "mspaint" => Texts.AppPaint, "windowsterminal" => Texts.AppTerminal,
        "weixin" => Texts.AppWeixin, "wxwork" => Texts.AppWxwork, "dingtalk" => Texts.AppDingtalk, "feishu" => Texts.AppFeishu,
        "calculatorapp" => Texts.AppCalculator, "systemsettings" => Texts.AppSettings,
        _ => All.FirstOrDefault(a => a.Id == id).Name ?? id,
    };

    /// <summary>What a rule for the app is to look for in window titles.</summary>
    public static string TitleOf(string id) => All.FirstOrDefault(a => a.Id == id).Title ?? id;

    public static bool Knows(string id) => All.Any(a => a.Id == id);

    /// <summary>The app meant by any of its three names. Those of other languages are not among them: "wechat" is a
    /// process too, and not the one of 微信 here.</summary>
    public static string IdOf(string name) {
        name = name.Trim().ToLowerInvariant();
        return All.FirstOrDefault(a => a.Id == name || a.Name.ToLowerInvariant() == name || a.Title.ToLowerInvariant() == name).Id ?? name;
    }

    /// <summary>The same for a name given in words, which may be the one shown to the user.</summary>
    public static string Meant(string name) =>
        IdOf(name) is var id && Knows(id) ? id : All.FirstOrDefault(a => NameOf(a.Id).Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).Id ?? id;
}
