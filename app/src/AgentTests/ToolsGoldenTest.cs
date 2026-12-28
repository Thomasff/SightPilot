using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Against what tools.py and toolkit.py answered: golden_tools.py.</summary>
[TestClass]
public class ToolsGoldenTest {
    const int Length = 90;   // of the path of the temp folder, as there

    static string S(JsonNode? o) => o!.GetValue<string>();
    static int I(JsonNode? o) => o!.GetValue<int>();

    [TestMethod]
    public void Patterns() => Golden.Check("tools_patterns", q => {
        PyPattern want;
        try {
            want = new(S(q![0]));
        } catch (PatternError e) {
            return e.Message;
        } catch (ArgumentException) {
            return null;
        }
        return new JsonArray([.. q[1]!.AsArray().Select(t => {
            string text = S(t);
            int at = want.Search(text);
            return (JsonNode)(at < 0 ? -1 : PyText.Len(text[..at]));
        })]);
    }, 4);

    static JsonArray Ranges(IEnumerable<int> some) {
        var all = new List<(int Lo, int Hi)>();
        foreach (int c in some)
            if (all.Count > 0 && all[^1].Hi == c - 1) all[^1] = (all[^1].Lo, c);
            else all.Add((c, c));
        return [.. all.Select(x => new JsonArray(x.Lo, x.Hi))];
    }

    [TestMethod]
    public void Characters() => Golden.Check("tools_characters", q => {
        if (S(q![0]) != "case") {
            var unknown = q[1]!.AsArray().SelectMany(x => Enumerable.Range(I(x![0]), I(x[1]) - I(x[0]) + 1)).ToHashSet();
            var want = new PyPattern(S(q[0]));
            return Ranges(Enumerable.Range(0, 0x110000).Where(c => c is < 0xd800 or > 0xdfff && !unknown.Contains(c) && want.Search(char.ConvertFromUtf32(c)) == 0));
        }
        string[] cased = [.. S(q[1]).EnumerateRunes().Select(c => c.ToString())];
        return new JsonArray([.. S(q[2]).EnumerateRunes().Select(c => {
            var want = new PyPattern(c.ToString());
            return (JsonNode)string.Concat(cased.Where(x => want.Search(x) == 0));
        })]);
    }, 4);

    [TestMethod]
    public void Gbk() => Golden.Check("tools_gbk", q => {
        var fits = new List<int>();
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int c = 0; c < 0x10000; c++)
            try {
                sum.AppendData(FileText.Encode($"{(char)c}", S(q)));
                fits.Add(c);
            } catch (EncoderFallbackException) { }
        return new JsonArray(Ranges(fits), Convert.ToHexStringLower(sum.GetHashAndReset()));
    });

    const string NoScript = "，也不要先写成脚本文件再运行";

    /// <summary>As Python has it, where every command needs a cwd.</summary>
    internal static string RunDoc => CommandRunner.RunDoc.Replace("不涉及某个文件夹的命令不用写 cwd，会在这个对话的临时文件夹里运行，中间文件也放在那里，路径是 $PWD；不要拿记忆目录当 cwd。", "").Replace(NoScript, "");

    [TestMethod]
    public void Texts() => Golden.Check("toolkit", q => S(q) == "run_doc" ? RunDoc : PyJson.Parse(PyJson.Write(new Toolkit("", null!, null!, null!, [], () => "").Schemas).Replace(PyJson.Write(JsonValue.Create(NoScript), ascii: true).Trim('"'), "").Replace(NoScript, "")));

    [TestMethod]
    public void Steps() {
        if (FileText.Ansi != "cp936") Assert.Inconclusive("recorded on a Chinese Windows");
        Golden.Check("tools_steps", q => {
            string top = Directory.CreateTempSubdirectory("sp-").FullName, deep = Path.Join(top, "d", new string('x', Length - top.Length - 3));
            Directory.CreateDirectory(deep);
            try {
                return new World(deep, q!).Run(q!["ops"]!.AsArray());
            } finally {
                foreach (string d in Directory.EnumerateDirectories(deep, "*", SearchOption.TopDirectoryOnly).SelectMany(d => Directory.EnumerateDirectories(d)).Where(d => File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)).ToList())
                    Directory.Delete(d);
                Directory.Delete(top, true);
            }
        }, 8);
    }

    sealed class World {
        readonly string top;
        readonly JsonNode q;
        readonly Tools t;
        readonly Backup? backup;
        readonly Granted granted;
        readonly Queue<string> answers;
        readonly List<string> trusted = [];
        readonly Dictionary<string, FileStream> held = [];
        JsonArray asked = [];
        int clock, taken;
        bool may = true;

        public World(string top, JsonNode q) {
            (this.top, this.q) = (top, q);
            answers = new(q["answers"]!.AsArray().Select(S));
            foreach (var d in q["dirs"]!.AsArray().Concat(q["gone"]!.AsArray())) Directory.CreateDirectory(At(S(d)));
            foreach (var l in q["links"]!.AsArray()) ToolsTest.Junction(At(S(l![0])), At(S(l[1])));
            foreach (var f in q["files"]!.AsArray()) Put(S(f![0]), Convert.FromBase64String(S(f[1])));
            foreach (var d in q["gone"]!.AsArray()) Directory.Delete(At(S(d)), true);
            backup = I(q["most"]) is > 0 and var most ? new(Path.Join(top, "backup"), recycle: File.Delete, most: most) : null;
            granted = new(trusted.Add);
            string wide = PyPath.NormCase(Path.Join(top, "w"));
            t = new([.. q["roots"]!.AsArray().Select(d => At(S(d)))], new() {
                Protected = [At("t/rules")], Readable = [At("o/.sp/skills")], Closed = [At("o/.sp")], Ask = q["asks"]!.GetValue<bool>() ? Ask : null, Granted = granted,
                Backup = backup, Unsaved = q["unsaved"]!.GetValue<bool>() ? [At("t/sub")] : [], ReadChars = I(q["chars"]),
            }) { May = () => may, Restored = _ => taken++, Wide = d => PyPath.NormCase(d) == wide };
        }

        string At(string path) => path.StartsWith("<T>", StringComparison.Ordinal) ? path.Replace("<T>", top) : Path.Join(top, path.Replace('/', '\\'));
        string Full(JsonNode? path) => S(path).Replace("<T>", top);

        Answer Ask(string kind, string title, string about, string? detail, string? also, string? yes) {
            // What the buttons say came after the port.
            detail = detail?.Replace("助手在这个对话里可以读和改", "助手可以读和改").Replace("“一直信任这个文件夹”指的是 ", "“信任整个文件夹”会一直信任 ").Replace("和子文件夹，以后都不再问。", "和子文件夹。");
            asked.Add(new JsonArray(kind, title, about, detail, also is null ? null : "信任整个文件夹"));
            if (!PyPath.NormCase(about).StartsWith(PyPath.NormCase(top), StringComparison.Ordinal)) return Answer.No;   // nothing real is ever opened to a made-up step
            return (answers.Count > 0 ? answers.Dequeue() : "no") switch { "no" => Answer.No, "yes" => Answer.Yes, _ => Answer.Also };
        }

        void Put(string name, byte[] data) {
            clock++;
            using (var f = new FileStream(At(name), FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) f.Write(data);
            File.SetLastWriteTimeUtc(At(name), DateTime.UnixEpoch.AddSeconds(1_600_000_000 + clock));
        }

        JsonNode? Do(JsonArray op) {
            int? N(int i) => op[i] is null ? null : I(op[i]);
            bool B(int i) => op[i]!.GetValue<bool>();
            List<string> All() => [.. op[1]!.AsArray().Select(Full)];
            switch (S(op[0])) {
                case "read":
                    var got = t.Read(Full(op[1]), N(2), N(3));
                    return got.Path is null ? got.Text : new JsonArray(got.Text, got.Path);
                case "list": return t.List(Full(op[1]));
                case "search": return t.Search(Full(op[1]), Full(op[2]), B(3));
                case "write": return t.Write(Full(op[1]), Full(op[2]));
                case "edit": return t.Edit(Full(op[1]), Full(op[2]), Full(op[3]), B(4));
                case "restore": return t.Restore(Full(op[1]));
                case "ok": return t.Ok(Full(op[1]));
                case "place": return t.Place(Full(op[1]), Full(op[2]));
                case "before": return new JsonArray([.. t.Before(All(), (string?)op[2]).Select(x => (JsonNode)x)]);
                case "after": t.After(All(), (string?)op[2]); return null;
                case "change": Put(S(op[1]), Convert.FromBase64String(S(op[2]))); return null;
                case "delete":
                    if (!File.Exists(At(S(op[1])))) throw new FileNotFoundException();
                    File.Delete(At(S(op[1])));
                    return null;
                case "readonly": File.SetAttributes(At(S(op[1])), File.GetAttributes(At(S(op[1]))) & ~FileAttributes.ReadOnly | (B(2) ? FileAttributes.ReadOnly : 0)); return null;
                case "hold":
                    var f = FileText.Open(At(S(op[1])));
                    if (held.Remove(S(op[1]), out var before)) before.Dispose();
                    held[S(op[1])] = f;
                    return null;
                case "let":
                    if (held.Remove(S(op[1]), out var open)) open.Dispose();
                    return null;
                case "turn": (t.Turn, t.By) = (S(op[1]), S(op[2])); return null;
                case "may": may = B(1); return null;
                case "ask": t.Ask = B(1) ? Ask : null; return null;
                default: throw new InvalidOperationException(S(op[0]));
            }
        }

        public JsonNode? Run(JsonArray ops) {
            var got = new JsonArray();
            foreach (var op in ops) {
                asked = [];
                JsonArray x;
                try {
                    x = ["ok", Do(op!.AsArray())];
                } catch (ToolError e) {
                    x = ["error", e.Message];
                } catch (Exception e) when (FileErrors.Any(e)) {
                    x = ["os", Tools.ErrorName(e)];
                }
                got.Add(new JsonArray(x, asked));
            }
            foreach (var f in held.Values) f.Dispose();
            var files = new List<(string Path, JsonArray Row)>();
            void Walk(string d) {
                foreach (var x in new DirectoryInfo(d).EnumerateFileSystemInfos().ToList()) {
                    if (d == top && x.Name == "backup") continue;
                    bool link = x.Attributes.HasFlag(FileAttributes.ReparsePoint);
                    if (x is FileInfo) {
                        files.Add((x.FullName, [x.FullName, Convert.ToBase64String(File.ReadAllBytes(x.FullName)), (int)x.Attributes & 7]));
                        File.SetAttributes(x.FullName, FileAttributes.Normal);
                        continue;
                    }
                    files.Add((x.FullName, [x.FullName, link ? "link" : "folder"]));
                    if (!link) Walk(x.FullName);
                }
            }
            Walk(top);
            static JsonArray Sorted(IEnumerable<string> all) => [.. all.OrderBy(x => x, Comparer<string>.Create(PyText.Compare)).Select(x => JsonValue.Create(x))];
            var seen = t.Seen.OrderBy(x => x.Key, Comparer<string>.Create(PyText.Compare)).Select(x => new JsonArray(x.Key, x.Value.Size, double.IsInfinity(x.Value.Lines) ? "all" : (int)x.Value.Lines));
            JsonArray? kept = backup is null ? null : [.. backup.Changes().Select(c => new JsonArray(c.Path, c.Op, c.State, c.Turn, c.By))];
            return Hide(new JsonArray(got, new JsonArray([.. files.OrderBy(f => f.Path, Comparer<string>.Create(PyText.Compare)).Select(f => f.Row)]), new JsonArray([.. seen]),
                Sorted(granted.Files), Sorted(granted.Folders), new JsonArray([.. trusted.Select(x => JsonValue.Create(x))]), taken, kept));
        }

        JsonNode? Hide(JsonNode? x) => x switch {
            JsonArray a => new JsonArray([.. a.Select(Hide)]),
            JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String => Regex.Replace(S(v), Regex.Escape(top), "<T>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            _ => x?.DeepClone(),
        };
    }
}
