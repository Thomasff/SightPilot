using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>
/// What can be told of a PowerShell command without running it or asking a model: whether it only reads, whether what it
/// reads lies in the trusted folders, and whether it is of a kind the user always decides on.
/// parse.ps1 takes the command apart; everything is judged here. In doubt a command does not count as read-only.
/// </summary>
public static class Commands {
    const int Long = 10000;    // characters: a longer command is not looked at but asked about
    const int Deep = 3;        // commands within commands
    /// <summary>Calls within calls. Python gives up a little below 1000 (RecursionError), and here the stack would end the whole core.</summary>
    internal const int Nested = 900;

    /// <summary>The kinds of danger, the first that fits counts, and what the user is told.</summary>
    public static OrderedDictionary<string, string> Why => Lang.En ? WhyEn : WhyZh;
    static readonly OrderedDictionary<string, string> WhyZh = new() {
        ["delete"] = "会删除、清空或丢弃内容", ["install"] = "会安装、更新或卸载软件", ["power"] = "会关机、重启或结束程序", ["system"] = "会改系统或全局设置",
        ["admin"] = "要用管理员权限运行", ["send"] = "会向外发送内容，或连到别的电脑", ["opaque"] = "看不出实际会执行什么", ["own"] = "会动 SightPilot 自己的规则、设置或记忆",
    }, WhyEn = new() {
        ["delete"] = "This would delete, empty or discard content", ["install"] = "This would install, update or uninstall software",
        ["power"] = "This would shut down or restart the computer, or end programs", ["system"] = "This would change system or global settings",
        ["admin"] = "This needs administrator rights", ["send"] = "This would send content out or connect to another computer",
        ["opaque"] = "Can't tell what would actually run", ["own"] = "This would touch SightPilot's own rules, settings or memory",
    };

    // Python compares characters; .NET's own StartsWith(string) would go by the language of Windows.
    static bool Starts(this string s, string with) => s.StartsWith(with, StringComparison.Ordinal);
    static bool Starts(this string s, params ReadOnlySpan<string> any) {
        foreach (string x in any)
            if (s.Starts(x)) return true;
        return false;
    }
    static bool Ends(this string s, string[] any) => any.Any(x => s.EndsWith(x, StringComparison.Ordinal));
    static string Low(this string s) => PyText.Lower(s);
    static HashSet<string> Set(string words) => [.. PyText.Split(words)];
    static bool Has(this List<string> words, params ReadOnlySpan<string> any) {
        foreach (string x in any)
            if (words.Contains(x)) return true;
        return false;
    }

    // ---------- reading ----------

    // Their arguments are paths, or may be.
    static readonly HashSet<string> Files = Set("""
        get-childitem get-content get-item select-string test-path resolve-path get-filehash get-itemproperty get-itempropertyvalue
        import-csv get-acl get-authenticodesignature findstr set-location
        """);
    static readonly HashSet<string> Plain = Set("""
        get-location get-service get-process get-ciminstance get-winevent get-eventlog get-windowscapability get-windowsoptionalfeature get-date
        get-computerinfo get-hotfix get-volume get-disk get-partition get-physicaldisk get-psdrive get-netipaddress get-netadapter get-nettcpconnection
        get-netipconfiguration get-scheduledtask get-appxpackage get-culture get-timezone get-pnpdevice get-printer get-command get-host get-member
        get-random get-unique get-counter hostname systeminfo tasklist whoami
        write-output write-host where-object foreach-object select-object sort-object group-object measure-object measure-command compare-object
        format-table format-list format-wide out-null out-string out-default convertfrom-json convertto-json test-json convertfrom-csv convertto-csv
        join-path split-path new-timespan start-sleep
        """);
    static readonly HashSet<string> Methods = Set("""
        substring gettype min max split trim trimstart trimend tostring contains startswith endswith round floor ceiling abs tolower toupper
        padleft padright indexof lastindexof join isnullorempty isnullorwhitespace adddays addhours addminutes
        """);
    // Casting to a type may run its constructor, so only these.
    static readonly HashSet<string> Types = Set("""
        string int int32 int64 long uint32 uint64 double float single decimal bool boolean datetime timespan math char array object pscustomobject
        psobject ordered hashtable regex version xml guid void console text.encoding
        """);
    static readonly Regex OutputEncoding = PyRegex.Make(@"\A\[(system\.)?console\]::(out|in)putencoding\z", anyCase: true);
    const string Defaults = "psdefaultparametervalues";   // names files for commands that seem to have none
    static readonly HashSet<string> Git = ["status", "log", "diff", "show", "rev-parse", "branch"];
    static readonly HashSet<string> GitBranch = ["--show-current", "-a", "--all", "-r", "-v", "-vv", "--list"];
    static readonly Dictionary<string, string[]> Version = new() {
        ["python"] = ["--version", "-V"], ["py"] = ["--version", "-V"], ["node"] = ["--version", "-v"], ["npm"] = ["--version", "-v"], ["git"] = ["--version"],
        ["dotnet"] = ["--version", "--info", "--list-sdks"], ["java"] = ["-version", "--version"], ["go"] = ["version"], ["cargo"] = ["--version", "-V"],
        ["pip"] = ["--version", "-V"],
    };
    // Parameters whose value is no path. Written out in full only: a shorter form may mean another one.
    static readonly HashSet<string> NoPath = Set("""
        pattern encoding filter include exclude totalcount tail head first last depth algorithm context delimiter erroraction ea readcount
        pathtype attributes
        """);
    static readonly HashSet<string> Lists = ["get-childitem", "get-item", "resolve-path", "where-object", "sort-object", "select-object"];   // what they pass on is where they looked
    static readonly Regex Drive = PyRegex.Make(@"(?<![A-Za-z])[A-Za-z]:[\\/]");
    static readonly Regex Dots = PyRegex.Make(@"(^|[\\/])\.\.($|[\\/])");
    static readonly Regex Keeps = PyRegex.Make(@"^(ov|pv|ev|wv|iv|outv\w*|pipelinev\w*|errorv\w*|warningv\w*|informationv\w*)$", anyCase: true);   // -OutVariable and the like

    /// <summary>Any beginning of a parameter's name stands for it.</summary>
    static bool IsRemote(string p) => p.Low() == "cn" || p != "" && ((string[])["computername", "cimsession", "pssession"]).Any(x => x.Starts(p.Low()));

    /// <summary>Whether this command by itself changes nothing. What stands in its blocks is judged on its own.</summary>
    static bool OnlyReads(Command c) {
        if (!c.Plain || c.Args.Any(a => a.Kind == "splat")) return false;
        string n = c.Name;
        var words = c.Words;
        if (Version.TryGetValue(n, out var asks) && words.Count == 1 && asks.Contains(words[0])) return true;
        if (n == "git") {
            if (words.Contains(null) || words.Count == 0 || !Git.Contains(words[0]!)) return false;
            if (words.Any(w => w!.Starts("--") && PyText.Len(w!) > 4 && ((string[])["output", "ext-diff", "textconv", "no-index"]).Any(x => x.Starts(w![2..].Split('=')[0])))) return false;
            return words[0] != "branch" || words.Skip(1).All(w => GitBranch.Contains(w!));
        }
        if (!Files.Contains(n) && !Plain.Contains(n) || c.Args.Any(a => a.P is not null && IsRemote(a.P))) return false;
        if (n == "foreach-object")   // its other form names a method to call
            return c.Args.All(a => a.Kind == "block" || a.P is not null && a.P.Low() is "begin" or "process" or "end") && c.Args.Count > 0;
        if (n == "hostname") return words.Count == 0;
        if (n is "systeminfo" or "tasklist") return !words.Any(w => w is null || w.Low().Starts("/s", "-s"));
        return !(n == "get-ciminstance" && words.Any(w => string.IsNullOrEmpty(w) || w.Low().Contains("win32_product")));   // it repairs what it lists
    }

    /// <summary>Whether all this file command may open is known and fits ok(path).</summary>
    static bool ReadsInside(Command c, Func<string, bool> ok) {
        // What comes through the pipeline is searched itself by these two; for others paths may come from anywhere.
        if (c.Name is not ("select-string" or "findstr") && !c.Before.All(x => Lists.Contains(x.Low()))) return false;
        if (c.Name == "findstr" && c.Words.Any(w => FindFlags(w).AsSpan().ContainsAny('f', 'g', 'd'))) return false;   // names from a file, words from a file, folders
        bool skip = false;
        foreach (var a in c.Args) {
            if (a.P is not null) {
                bool none = NoPath.Contains(a.P.Low());
                skip = none && a.Values is null && a.Kind == "";
                if (a.Kind != "" && !none && !(a.Values is { Count: > 0 } && a.Values.All(ok))) return false;
                continue;
            }
            if (skip) {
                skip = false;
                continue;
            }
            if (a.Values is null) return false;
            foreach (string v in a.Values) {
                if (!(c.Name == "findstr" && v.StartsWith('/')) && !ok(v)) return false;
            }
        }
        return true;
    }

    /// <summary>The letters of an option of findstr, which may stand together and after a dash as well; "" for anything else.</summary>
    static string FindFlags(string? word) => word is ['/' or '-', ..] ? word.Low().Split(':')[0] : "";

    /// <summary>Whether what findstr goes through holds no link that leads out. It goes into linked folders too.</summary>
    static bool FindStays(Command c, string cwd, Links links) {
        bool deep = c.Words.Any(w => FindFlags(w).Contains('s')), given = c.Words.Any(w => FindFlags(w).Contains('c'));
        var files = c.Args.Where(a => a.P is null).SelectMany(a => a.Values ?? []).Where(v => !v.StartsWith('/')).Skip(given ? 0 : 1);   // the first is what to look for
        return files.All(f => PyPath.Join(cwd, f) is var full && deep ? links.Walk(FileText.Wild(full) ? FileText.FixedPart(full) : PyPath.DirName(full), [], Links.All, false)
            : !FileText.Wild(full) || links.Stays(full, false));
    }

    // Parameters with which Get-ChildItem neither goes into subfolders nor shows what is hidden, and those with which it only does the first.
    static readonly HashSet<string> Here = Set("path literalpath filter include exclude file directory name erroraction ea"), Below = Set("recurse r s depth");

    /// <summary>Whether what a list of files passes on to a command that opens them holds no link that leads out.</summary>
    /// <param name="levels">How many commands after it open what they get.</param>
    static bool ListStays(Command c, string cwd, int levels, Links links) {
        var names = c.Args.Where(a => a.P is not null).Select(a => a.P!.Low()).ToList();
        bool deep = names.Any(p => !Here.Contains(p) && p != "force"), visible = c.Name == "get-childitem" && names.All(p => Here.Contains(p) || Below.Contains(p));
        var places = c.Args.Where((a, i) => a.P is null ? i == 0 || c.Args[i - 1] is not { P: { } p, Kind: "" } || !NoPath.Contains(p.Low()) : !NoPath.Contains(a.P.Low()))
            .SelectMany(a => a.Values ?? []).DefaultIfEmpty(".");
        return places.All(p => {
            string full = PyPath.Join(cwd, p);
            if (deep) return links.Walk(FileText.Wild(full) ? FileText.FixedPart(full) : PyPath.IsDir(full) ? full : PyPath.DirName(full), [], Links.All, visible);
            return FileText.Wild(full) ? links.Stays(full, true, levels) : links.Walk(full, [], levels, visible);
        });
    }

    // ---------- always for the user to decide ----------

    static readonly HashSet<string> Delete = Set("""
        rm del erase rd rmdir ri unlink shred clear-content clear-item clear-itemproperty clear-recyclebin clear-disk clear-eventlog format-volume
        initialize-disk remove-partition diskpart format sdelete vssadmin wevtutil
        """);
    static readonly HashSet<string> Power = Set("shutdown logoff stop-computer restart-computer stop-process taskkill tskill pskill kill pkill killall spps");
    static readonly HashSet<string> SystemWide = Set("""
        regedit regini bcdedit bcdboot bootrec icacls cacls takeown set-acl setx netsh set-executionpolicy set-mppreference add-mppreference set-date
        set-timezone rename-computer add-computer invoke-cimmethod invoke-wmimethod set-ciminstance new-ciminstance set-wmiinstance fsutil mountvol
        manage-bde new-service set-service start-service stop-service restart-service suspend-service resume-service
        """);
    static readonly HashSet<string> Send = Set("scp sftp ssh ftp tftp rsync send-mailmessage nc ncat telnet winrm winrs enter-pssession new-pssession psexec");
    static readonly HashSet<string> Opaque = Set("invoke-expression add-type mshta rundll32 regsvr32 cscript wscript");
    static readonly Dictionary<string, HashSet<string>> Install = new() {
        ["winget"] = Set("install upgrade uninstall update import add remove rm"), ["choco"] = Set("install upgrade uninstall update"),
        ["scoop"] = Set("install update uninstall"),
        ["pip"] = Set("install uninstall"), ["pip3"] = Set("install uninstall"), ["pipx"] = Set("install uninstall upgrade inject"),
        ["conda"] = Set("install create remove update upgrade"), ["gem"] = Set("install uninstall update"),
        ["npm"] = Set("install i ci add uninstall un remove rm r update up upgrade link ln"), ["pnpm"] = Set("install i add remove rm update up link"),
        ["yarn"] = Set("install add remove upgrade up global link"),
        ["bun"] = Set("install i add remove update link"), ["cargo"] = Set("install uninstall"), ["go"] = Set("install"), ["uv"] = Set("add remove sync tool"),
    };
    static readonly HashSet<string> Installers = Set("""
        msiexec dism add-appxpackage add-appxprovisionedpackage add-windowscapability enable-windowsoptionalfeature disable-windowsoptionalfeature
        update-module update-script update-help
        """);
    static readonly Regex Registry = PyRegex.Make("^(registry::|hk(lm|cu|cr|u|cc):|hkey_)", anyCase: true);
    static readonly Regex RegistryMachine = PyRegex.Make("^(registry::hkey_local_machine|hklm:)", anyCase: true);
    static readonly HashSet<string> GhReads = ["view", "list", "status", "diff", "checks", "search", "watch", "browse", "checkout", "clone", "download"];
    static readonly Dictionary<string, string> Calls = new() {
        ["delete"] = "delete", ["deletefile"] = "delete", ["deletedirectory"] = "delete", ["deletesubkey"] = "delete", ["deletesubkeytree"] = "delete",
        ["deletevalue"] = "delete", ["movetorecyclebin"] = "delete",
        ["kill"] = "power", ["terminate"] = "power", ["setenvironmentvariable"] = "system", ["setvalue"] = "system", ["createsubkey"] = "system",
        ["create"] = "opaque",
        ["invokescript"] = "opaque", ["uploadstring"] = "send", ["uploadfile"] = "send", ["uploaddata"] = "send", ["uploadvalues"] = "send",
        ["postasync"] = "send", ["putasync"] = "send", ["send"] = "send",
    };
    static readonly Regex CurlSends = PyRegex.Make(@"^-(d.*|F.+|F|T.*|-data.*|-form.*|-json.*|-upload-file.*|-post-(data|file).*|-body-.*)$", options: RegexOptions.Singleline);
    static readonly Regex CurlMethod = PyRegex.Make(@"^(?:-X|--request|--method)=?(.*)$", options: RegexOptions.Singleline);
    static readonly Regex SystemVerb = PyRegex.Make(@"^(?:(set|new|enable|disable|restart|rename)-(net|dnsclient|bitlocker|localuser|localgroup)|(add|enable|disable)-(localgroupmember|localuser|bitlocker))");
    static readonly Regex TaskVerb = PyRegex.Make(@"^(register|set|new|enable|disable|start|stop)-scheduledtask");
    static readonly Regex ShortOptions = PyRegex.Make(@"^-[a-zA-Z]+$");

    /// <summary>The value of a cmdlet's parameter, by any beginning of its name of at least this length: a text, "" without a
    /// known one, null if it is not there.</summary>
    static string? Option(List<Arg> args, string name, int least = 1) {
        static string First(Arg a) => a.Values is { Count: > 0 } v ? v[0] : "";
        for (int i = 0; i < args.Count; i++) {
            var a = args[i];
            if (a.P is null || PyText.Len(a.P) < least || !name.Starts(a.P.Low())) continue;
            if (a.Kind != "") return First(a);
            return i + 1 < args.Count && args[i + 1].P is null ? First(args[i + 1]) : "";
        }
        return null;
    }

    /// <summary>The kind of danger this command is by itself, or null.</summary>
    static string? Danger(Command c) {
        string n = c.Name;
        List<string> low = [.. c.Words.Select(w => (w ?? "").Low())];
        string verb = low.FirstOrDefault(w => w != "" && !w.StartsWith('-')) ?? "";
        if (Delete.Contains(n) || n.Starts("remove-") && n is not ("remove-variable" or "remove-job" or "remove-module")
            || n == "robocopy" && low.Has("/mir", "/purge", "/mov", "/move"))
            return n == "remove-itemproperty" || low.Any(Registry.IsMatch) ? "system" : "delete";
        if (n == "foreach-object") {
            string? name = Option(c.Args, "membername");
            if (string.IsNullOrEmpty(name)) name = c.Args.FirstOrDefault(a => a.P is null && a.Values is { Count: > 0 })?.Values![0] ?? "";
            return Calls.GetValueOrDefault(name.Low());
        }
        if (n == "git") return GitDanger(c);
        if (n == "docker" && (low.Has("prune", "rm", "rmi") || low.Has("push"))) return verb == "push" ? "send" : "delete";
        if (n == "find" && low.Has("-delete", "rm")) return "delete";
        if (Installers.Contains(n) || n.Starts("install-", "uninstall-") || Install.TryGetValue(n, out var installs) && (installs.Contains(verb) || n == "yarn" && low.Count == 0)
            || n == "dotnet" && low.Count > 0 && low[0] is "tool" or "workload" && low.Has("install", "uninstall", "update")
            || n == "wsl" && low.Any(w => w.Starts("--install", "--unregister", "--update")) || n == "code" && low.Has("--install-extension"))
            return "install";
        if (n is "python" or "python3" or "py" && low.IndexOf("-m") is >= 0 and var m && m + 1 < low.Count && low[m + 1] is "pip" or "ensurepip" && low.Has("install", "uninstall", "ensurepip"))
            return "install";
        if (Power.Contains(n)) return "power";
        if (SystemWide.Contains(n) || SystemVerb.IsMatch(n)
            || TaskVerb.IsMatch(n)
            || n == "reg" && verb is not ("query" or "compare") || n == "schtasks" && !low.Has("/query")
            || n == "sc" && verb is not ("" or "query" or "queryex" or "qc") || n == "net" && verb is not ("" or "view" or "statistics" or "help")
            || n == "powercfg" && !low.Any(w => w.TrimStart('/', '-') is "list" or "l" or "query" or "q" or "getactivescheme" or "a" or "batteryreport")
            || n == "tzutil" && low.Has("/s") || n == "w32tm" && low.Has("/config") || n is "npm" or "pnpm" or "yarn" or "pip" && verb == "config" && low.Has("set", "delete", "edit", "unset")
            || n == "npm" && verb == "set" || n == "wmic" && low.Has("call", "delete", "set", "create"))
            return "system";
        if (!Files.Contains(n) && !Plain.Contains(n) && low.Any(Registry.IsMatch)) return "system";   // Set-ItemProperty, New-Item, Copy-Item ...
        if (n is "runas" or "sudo" or "gsudo" || n == "start-process" && (Option(c.Args, "verb", 2) ?? "").Low().Contains("runas")) return "admin";
        if (Send.Contains(n) || n is "npm" or "pnpm" or "yarn" or "cargo" && verb == "publish" || n == "twine" && verb == "upload" || n == "gh" && GhSends(low)
            || n == "start-bitstransfer" && (Option(c.Args, "transfertype", 9) ?? "").Low().Contains("upload")
            || n is "invoke-command" or "stop-computer" && c.Args.Any(a => a.P is not null && IsRemote(a.P)) || WebSends(c))
            return "send";
        if (Opaque.Contains(n) || n == "certutil" && low.Any(w => w.TrimStart('-', '/').Starts("urlcache", "decode"))) return "opaque";
        return null;
    }

    public static string? GitDanger(Command c) {
        List<string> words = [.. c.Words.Select(w => w ?? "")];
        int i = 0;
        while (i < words.Count && words[i].StartsWith('-'))   // git -C folder -c a=b status
            i += words[i] is "-C" or "-c" ? 2 : 1;
        string sub = i < words.Count ? words[i] : "";
        List<string> rest = [.. words.Skip(i + 1)];
        string shorts = string.Concat(rest.Where(w => ShortOptions.IsMatch(w)).Select(w => w[1..]));
        if (sub == "push") return "send";
        if (sub == "config" && rest.Has("--global", "--system")) {
            bool reads = rest.Any(w => w.Starts("--get", "--list") || w == "-l") || rest.Count(w => !w.StartsWith('-')) == 1 && !rest.Has("--unset");
            return reads ? null : "system";
        }
        if (sub is "clean" or "restore" or "rm" || sub == "reset" && rest.Has("--hard")
            || sub == "checkout" && (rest.Has("--", ".", "--force") || shorts.Contains('f'))
            || sub == "switch" && (rest.Has("--force", "--discard-changes") || shorts.Contains('f'))
            || sub == "stash" && rest.Has("drop", "clear") || sub is "branch" or "tag" && (rest.Has("--delete") || shorts.Low().Contains('d'))
            || sub == "worktree" && rest.Has("remove"))
            return "delete";
        return null;
    }

    static bool GhSends(List<string> low) {
        List<string> words = [.. low.Where(w => !w.StartsWith('-'))];
        if (words.Count > 0 && words[0] == "api") return low.Any(w => w.Starts("-x", "-f", "--method", "--field", "--raw-field", "--input"));
        return words.Count > 1 && !GhReads.Contains(words[1]);
    }

    /// <summary>A request with anything more to it than an address to read.</summary>
    public static bool WebSends(Command c) {
        if (c.Name is "invoke-webrequest" or "invoke-restmethod")
            return Option(c.Args, "method") is { } method && method.Low() is not ("get" or "head") || ((string[])["body", "infile", "form", "custommethod"]).Any(x => Option(c.Args, x) is not null);
        if (c.Name is "curl" or "wget") {
            List<string> words = [.. c.Words.Select(w => w ?? "")];
            for (int i = 0; i < words.Count; i++) {
                var m = CurlMethod.Match(words[i]);
                if (m.Success && (m.Groups[1].Value is not "" and var said ? said : i + 1 < words.Count ? words[i + 1] : "").ToUpperInvariant() is not ("GET" or "HEAD") || CurlSends.IsMatch(words[i]))
                    return true;
            }
        }
        return false;
    }

    static readonly Regex ShellWords = PyRegex.Make("""
        "[^"]*"|'[^']*'|\S+
        """);
    static readonly Regex SetsVariable = PyRegex.Make(@"^\w+=");
    static readonly HashSet<string> LeadsUp = ["call", "start", "exec", "env", "cross-env", "nohup", "time", "if", "do", "then", "@"];

    /// <summary>The same for a line of another shell, only by its words: cmd, bash, a script of package.json.</summary>
    public static string? TextDanger(string text) => TextDanger(text, 0);

    static string? TextDanger(string text, int nested) {
        if (nested > Nested) throw new InsufficientExecutionStackException();
        foreach (string part in text.Split([';', '&', '|', '\n', '(', ')', '`'])) {
            List<string> words = [.. ShellWords.FindAll(part).Select(w => w.Trim('"', '\''))];
            int from = 0;   // what only leads up to a command
            while (from < words.Count && (SetsVariable.IsMatch(PyRegex.Flat(words[from])) || LeadsUp.Contains(words[from].Low()))) from++;
            if (from == words.Count) continue;
            var c = new Command(Bare(words[from].TrimStart('@')), [.. words.Skip(from + 1).Select(w => new Arg(null, [w], w))], true, []);
            string? kind = Danger(c);
            if (kind is null && ShellText(c) is { Count: > 0 } inner) kind = TextDanger(string.Join(' ', inner), nested + 1);
            if (kind is not null) return kind;
        }
        return null;
    }

    // ---------- commands within commands ----------

    static readonly Regex ProgramEnd = PyRegex.Make(@"\.(exe|cmd|bat|com)$");

    static string Bare(string name) => ProgramEnd.Replace(PyPath.BaseName(name.Replace('/', '\\')).Low(), "");

    /// <summary>The words another shell is to run, or null.</summary>
    static List<string>? ShellText(Command c) {
        List<string> words = [.. c.Words.Select(w => w ?? "")];
        if (c.Name == "cmd") {
            int i = words.FindIndex(w => w.Low().Starts("/c", "/k"));
            return i < 0 ? null : [words[i][2..], .. words.Skip(i + 1)];
        }
        if (c.Name is "bash" or "sh" or "zsh") return words.IndexOf("-c") is >= 0 and var at ? [.. words.Skip(at + 1)] : null;
        if (c.Name is "wsl" or "forfiles") return [.. words.Where(w => !w.Starts("--", "/p", "/m", "/d"))];
        return null;
    }

    static readonly HashSet<string> TakesValue = ["executionpolicy", "ep", "ex", "exec", "windowstyle", "w", "version", "outputformat", "inputformat"];

    /// <summary>What powershell.exe is to run: the text, null if only known then, and whether it is hidden on purpose.</summary>
    public static (string? Text, bool Hidden) PsText(Command c) {
        for (int i = 0; i < c.Args.Count; i++) {
            int from = i;   // the default is -Command
            if (c.Args[i].P is { } p) {
                p = p.Low();
                if (p is "e" or "ec" || p.Length > 1 && "encodedcommand".Starts(p)) return (null, true);
                if (!"command".Starts(p)) {
                    if ("file".Starts(p)) return (null, false);
                    continue;
                }
                from = i + 1;
            } else if (i > 0 && c.Args[i - 1].P is { } before && TakesValue.Contains(before.Low())) {
                continue;   // its value
            }
            var rest = c.Args[from..];
            if (rest.Any(x => x.Values is null && x.P is null)) return (null, false);
            return (string.Join(' ', rest.Select(x => x.P is not null ? x.Raw : string.Join(' ', x.Values!))), false);
        }
        return ("", false);
    }

    // ---------- scripts ----------

    static readonly Dictionary<string, string[]> Runners = new() {
        ["python"] = [".py", ".pyw"], ["pythonw"] = [".py", ".pyw"], ["python3"] = [".py"], ["py"] = [".py", ".pyw"],
        ["node"] = [".js", ".mjs", ".cjs", ".ts"], ["deno"] = [".js", ".ts", ".mjs"], ["bun"] = [".js", ".ts", ".mjs"],
        ["tsx"] = [".ts", ".js"], ["bash"] = [".sh"], ["sh"] = [".sh"], ["powershell"] = [".ps1"], ["pwsh"] = [".ps1"], ["cmd"] = [".bat", ".cmd"],
        ["ruby"] = [".rb"], ["uv"] = [".py"], ["poetry"] = [".py"], ["pipenv"] = [".py"], ["conda"] = [".py"],
        ["npx"] = [".js", ".mjs", ".cjs", ".ts"], ["perl"] = [".pl"], ["php"] = [".php"],
    };
    static readonly string[] Scripts = [".py", ".pyw", ".js", ".mjs", ".cjs", ".ts", ".ps1", ".bat", ".cmd", ".sh"];
    static readonly HashSet<string> Paired = ["-X", "-W", "-r", "--require", "--import"];   // options that take the next word
    static readonly HashSet<string> Inline = ["-c", "-m", "-e", "-p", "--eval", "--print"];   // what follows is code or a module, not a file

    /// <summary>What a command runs out of a file: ("file", path), ("module", name), ("job", name), the second null if only known
    /// when it runs; null if it runs no script.</summary>
    public static (string Kind, string? Name)? Runs(Command c) {
        if (c.Said.Low().Ends(Scripts)) return ("file", c.Said);
        var words = c.Words;
        if (c.Name is "npm" or "pnpm" or "yarn" or "bun") {
            List<string?> rest = [.. words.Where(w => w is null || !w.StartsWith('-'))];
            if (rest.Count == 0) return null;
            return rest[0] switch {
                "run" or "run-script" => rest.Count > 1 ? ("job", rest[1]) : null,
                "t" or "tst" => ("job", "test"),
                "test" or "start" or "stop" or "restart" => ("job", rest[0]),   // these go without "run"
                _ => null,
            };
        }
        var inner = c.Name is "start-process" or "invoke-item" ? words : c.Name is "cmd" or "bash" or "sh" or "wsl" ? ShellText(c)?.ConvertAll(w => (string?)w) : null;
        if (inner is not null) {   // another command as text, or in parts
            List<string> parts = [.. inner.Where(w => !string.IsNullOrEmpty(w)).SelectMany(w => PyText.Split(w!)).Select(p => p.Trim('"', '\'', ','))];
            if (parts.Find(p => p.Low().Ends(Scripts)) is { } script) return ("file", script);
            return parts.Any(p => p.Low() is "npm" or "pnpm" or "yarn" or "bun") ? ("job", null) : null;
        }
        if (!Runners.TryGetValue(c.Name, out var ends)) return null;
        if (c.Name is "powershell" or "pwsh") return Option(c.Args, "file") is { } file ? ("file", file == "" ? null : file) : null;
        for (int i = 0; i < words.Count; i++) {
            if (words[i] is not { } w) return ("file", null);
            if (Inline.Contains(w)) return w == "-m" && i + 1 < words.Count ? ("module", words[i + 1]) : null;
            if (!w.StartsWith('-') && (i == 0 || !Paired.Contains(words[i - 1]!)) && (w.Low().Ends(ends) || PyPath.SplitExt(w).Ext == "" && c.Name is "node" or "python" or "py" or "python3"))
                return ("file", w);
        }
        return null;
    }

    /// <summary>Whether a full path lies in the skills of SightPilot's own folders.</summary>
    public static bool InSkills(string path, IEnumerable<string> own) =>
        own.Any(o => (PyPath.NormPath(path).Low() + "\\").Starts(PyPath.NormPath(o).Low() + "\\skills\\"));

    /// <summary>Whether a command that may change things names SightPilot's own folders for anything but running a script of a skill.
    /// One kept in a variable counts as that: it may be used for more than what can be seen here.</summary>
    /// <param name="known">The variables' values.</param>
    public static bool TouchesOwn(string text, IEnumerable<Command> commands, IEnumerable<List<string>> known, string cwd, IReadOnlyList<string> own) {
        List<string> homes = [.. own.Select(o => o.Low().TrimEnd('\\'))];
        if (homes.Any(h => (cwd.Low() + "\\").Starts(h + "\\"))) return true;
        List<string> ran = [.. commands.Select(Runs).Where(w => w is { Kind: "file", Name: not (null or "") } && InSkills(w.Value.Name, own)).Select(w => Flat(w!.Value.Name!))], marks = [".sightpilot", .. homes];
        string all = Flat(text);
        return known.Any(vs => vs.Any(v => marks.Any(Flat(v).Contains))) || marks.Any(h => Count(all, h) > ran.Sum(r => Count(r, h)));
    }

    static int Count(string text, string part) {
        if (part == "") return PyText.Len(text) + 1;
        int n = 0;
        for (int i = 0; (i = text.IndexOf(part, i, StringComparison.Ordinal)) >= 0; i += part.Length) n++;
        return n;
    }

    static string Flat(string text) => text.Low().Replace('/', '\\');

    // ---------- all of it ----------

    /// <param name="parse">Parser.Parse</param>
    /// <param name="trusted">Whether a path lies in the trusted folders.</param>
    /// <param name="own">Folders of SightPilot itself, for the user alone to have changed.</param>
    public static Look Look(Func<string, JsonObject> parse, string text, string cwd, Func<string, bool> trusted, IReadOnlyList<string> own, int deep = 0) {
        if (PyText.Len(text) > Long) return new Look { Danger = "opaque" };
        var r = parse(text);
        if (r.Part("error").True()) return new Look { Error = r.Part("error").Text(), Danger = deep > 0 ? "opaque" : null };
        List<JsonNode?> parts = [.. r.All("commands")];
        bool keeps = parts.Any(c => c.All("args").Any(a => a.Get("p") is { } p && Keeps.IsMatch(PyRegex.Flat(p.Text()))));
        var known = keeps ? [] : Constants(r.All("sets"));
        var got = new Look { Cwd = cwd };
        List<Command?> all = [.. parts.Select(c => Command(c, known))];
        var moved = parts.Zip(all).Where(x => x.Second?.Name is "set-location" or "push-location").ToList();
        if (moved.Count > 0) {   // a cd in front is common; any other leaves it open where the rest runs
            var (c, x) = moved[0];
            string? to = x!.Args.Find(a => a.P is null && a.Values is { Count: > 0 })?.Values![0];
            got.Cwd = moved.Count == 1 && c.Part("first").True() && !string.IsNullOrEmpty(to) ? PyPath.NormPath(PyPath.Join(cwd, to)) : null;
        }

        var links = new Links(trusted);
        bool Ok(string path) {
            if (Registry.IsMatch(path)) return RegistryMachine.IsMatch(path);
            if (NamedDrive(path) || path.StartsWith('~') || got.Cwd is null) return false;
            string full = PyPath.Join(got.Cwd, path);
            return FileText.Wild(full) ? trusted(FileText.FixedPart(full)) && links.Stays(full) : trusted(full);
        }
        List<string?> kinds = [.. r.Texts("calls").Select(m => Calls.GetValueOrDefault(m.Low()) ?? (m == "" ? "opaque" : null))];
        got.Reads = !(r.Part("files").True() || r.Part("odd").True()) && r.Texts("calls").All(m => Methods.Contains(m.Low())) && r.Texts("types").All(KindOk)
            && r.All("sets").All(s => s.Holds("var") && s.Part("var").Text().Low().Split(':')[^1] != Defaults || OutputEncoding.IsMatch(s.Part("raw").Text()));
        got.Inside = (got.Cwd == cwd || got.Cwd is not null && trusted(got.Cwd)) && r.Texts("drives").All(Ok) && r.Texts("strings").Where(s => Drive.IsMatch(s) || Dots.IsMatch(s)).All(Ok);
        int levels = all.Count(c => c?.Before.Count > 0 && Files.Contains(c.Name));
        for (int i = 0, first = all.Count; i < first; i++) {   // not those added on the way, which were looked at
            if (all[i] is not { } c) {   // its name is only known when it runs
                kinds.Add("opaque");
                got.Reads = false;
                continue;
            }
            kinds.Add(Danger(c));
            // An object made up on the way may name any file to the command it is passed to.
            bool reads = OnlyReads(c), inside = !Files.Contains(c.Name) || ReadsInside(c, Ok) && !(r.Part("hash").True() && c.Before.Count > 0);
            if (got.Cwd is { } at) {
                if (c.Name == "git") {
                    inside = c.Words.All(w => string.IsNullOrEmpty(w) || w[0] is not ('\\' or '/') && !(reads && PyPath.Exists(PyPath.Join(at, w))) || Ok(w));   // it compares any two files too
                    if (reads) got.Notes.AddRange(Repos.Notes(at));
                    inside &= got.Notes.Count == 0;
                } else if (inside && c.Name == "findstr") {
                    inside = FindStays(c, at, links);
                } else if (inside && levels > 0 && c.Name is "get-childitem" or "get-item" or "resolve-path") {
                    inside = ListStays(c, at, levels, links);
                }
            }
            if (ShellText(c) is { } inner) {
                kinds.Add(TextDanger(string.Join(' ', inner)));
            } else if (c.Name == "start-process") {
                kinds.Add(TextDanger(string.Join(' ', c.Words.Where(w => !string.IsNullOrEmpty(w) && (!w.StartsWith('-') || w.Length > 2 && w[1] == '-')))));
            } else if (c.Name is "powershell" or "pwsh") {
                var (said, hidden) = PsText(c);
                if (hidden || !string.IsNullOrEmpty(said) && deep >= Deep) {
                    kinds.Add("opaque");
                } else if (!string.IsNullOrEmpty(said)) {
                    var x = Look(parse, said, string.IsNullOrEmpty(got.Cwd) ? cwd : got.Cwd, trusted, own, deep + 1);
                    kinds.Add(x.Danger);
                    (reads, inside) = (c.Plain && x.Reads, inside && x.Inside && got.Cwd is not null);
                    all.AddRange(x.Commands);
                    got.Notes.AddRange(x.Notes);
                }
            }
            got.Reads &= reads;
            got.Inside &= inside;
        }
        got.Commands = [.. all.OfType<Command>()];
        if (!got.Reads && TouchesOwn(text, got.Commands, known.Values, cwd, own)) kinds.Add("own");
        got.Danger = Why.Keys.FirstOrDefault(kinds.Contains);
        if (got.Danger is null && !(got.Reads && got.Inside)) {
            links.Look(got.Cwd ?? cwd, [".", .. got.Commands.SelectMany(c => c.Args).SelectMany(a => a.Values ?? []), .. (r.Get("strings") as JsonArray ?? []).Select(s => s.Text())]);
            got.Notes = [.. got.Notes.Concat(links.Notes()).Distinct()];
        }
        return got;
    }

    /// <summary>re.match(r"\w{2,}:", path): what stands before the colon is more than a letter.</summary>
    static bool NamedDrive(string path) {
        int colon = path.IndexOf(':');
        return colon > 1 && PyText.Len(path[..colon]) > 1 && path[..colon].EnumerateRunes().All(c => c != System.Text.Rune.ReplacementChar && PyText.IsWord(c));
    }

    static bool KindOk(string t) {
        t = t.Low();
        if (t.Starts("system.")) t = t["system.".Length..];
        return Types.Contains(t.EndsWith("[]", StringComparison.Ordinal) ? t[..^2] : t);
    }

    /// <summary>The variables given one plain text and nothing else, by name.</summary>
    static Dictionary<string, List<string>> Constants(IEnumerable<JsonNode?> sets) {
        var given = sets.Where(s => s.Holds("var")).GroupBy(s => s.Part("var").Text().Low());
        var known = new Dictionary<string, List<string>>();
        foreach (var g in given)
            if (g.Count() == 1 && g.First().Get("v") is { } v && Worth(v, []) is { Count: > 0 } got) known[g.Key] = got;
        return known;
    }

    /// <summary>The texts an expression stands for, or null if they are only known when it runs.</summary>
    static List<string>? Worth(JsonNode? v, Dictionary<string, List<string>> known) {
        switch (v.Part("k").Text()) {
            case "const":
                return [v.Part("s").Text()];
            case "var":
                return known.GetValueOrDefault(v.Part("s").Text().Low());
            case "list":
                List<List<string>?> got = [.. v.All("items").Select(x => Worth(x, known))];
                return got.Contains(null) ? null : [.. got.SelectMany(g => g!)];
            case "expand":
                string text = v.Part("s").Text();
                foreach (string name in v.Texts("vars")) {
                    if (known.GetValueOrDefault(name.Low()) is not { Count: 1 } one) return null;
                    text = PyRegex.Fill(text, name, one[0]);
                }
                return [text];
            default:
                return null;
        }
    }

    /// <summary>Null if what it runs is only known then.</summary>
    static Command? Command(JsonNode? c, Dictionary<string, List<string>> known) {
        string? given = c.Part("name")?.Text(), name = given;
        if (string.IsNullOrEmpty(name)) name = Worth(c.Part("worth"), known) is { Count: > 0 } w ? w[0] : null;
        if (string.IsNullOrEmpty(name)) return null;
        var args = new List<Arg>();
        foreach (var a in c.All("args")) {
            var v = a.Get("v");
            args.Add(new Arg(a.Get("p")?.Text(), v is null ? null : Worth(v, known), a.Part("raw").Text(), v is null ? "" : v.Part("k").Text()));
        }
        bool plain = c.Part("op").Text() == "Unknown" && given is not null && !c.Part("said").Text().AsSpan().ContainsAny('\\', '/');
        List<string> before = [.. c.Texts("before")];
        string? said = c.Part("said")?.Text();
        return new Command(Bare(name), args, plain, before, string.IsNullOrEmpty(said) ? name : said);
    }
}
