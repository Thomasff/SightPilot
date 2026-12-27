using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;
using Waits = SightPilot.Agent.Host.Until;

namespace SightPilot.AgentTests;

/// <summary>What golden_office.py recorded of office.py and until.py. No window is read or touched.</summary>
[TestClass]
public class OfficeGoldenTest {
    sealed class OneWindow(Halt halt, string title, string exe) : Windows(halt) {
        public override string Title(nint h) => title;
        public override string ExeOf(nint h) => exe;
    }

    sealed class Popups(Windows windows, Halt halt, bool popup, DeskExOptions options) : DeskEx(null, windows, halt, new(null, halt, 1), options) {
        protected internal override bool InPopup(Node? n) => popup;
    }

    static DeskEx Make(DeskExOptions options, string title = "", string exe = "", bool popup = false) {
        var halt = new Halt();
        return new Popups(new OneWindow(halt, title, exe), halt, popup, options);
    }

    static string Text(JsonNode? o) => o!.GetValue<string>();
    static bool Bool(JsonNode? o) => o!.GetValue<bool>();
    static int[] Ints(JsonNode? o) => [.. o!.AsArray().Select(x => x!.GetValue<int>())];
    static string[] Texts(JsonNode? o) => [.. o!.AsArray().Select(Text)];
    static List<JsonObject> Objects(JsonNode? o) => [.. o!.AsArray().Select(x => (JsonObject)x!.DeepClone())];
    static JsonArray List(IEnumerable<string> all) => [.. all.Select(x => (JsonNode)x)];
    static JsonArray List(IEnumerable<JsonObject> all) => [.. all.Select(x => x.DeepClone())];
    static JsonArray List(params int[] all) => [.. all.Select(x => (JsonNode)x)];
    static string Md5(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    [TestMethod] public void TextsAsInPython() => Golden.Check("office_texts", q => Text(q) switch {
        "ASK" => Waits.Ask,
        "ASK_NAME" => Waits.AskName,
        // What changes was among them then, see Stage.Ported().
        "WHERE_DOC" => "只能用于这些目录：{roots}",
        "TOOLS_DOC" => Stage.Ported(OfficeText.ToolsDoc.Replace("（须是可以直接用的目录）", "（须是上面能写的目录）") + OfficeText.IndexDoc[1..]),
        var name => Stage.Ported(((string)typeof(OfficeText).GetProperty(string.Concat(name.Split('_').Select(x => x[0] + x[1..].ToLowerInvariant())))!.GetValue(null)!).Replace("text 和 why 用用户说的语言。", "")),   // those came after the port
    });

    [TestMethod] public void ActionsAsInPython() => Golden.Check("office_actions", q => {
        var a = q![0]!.AsObject();
        var scroll = (JsonObject)a.DeepClone();
        return new JsonObject {
            ["valid"] = DeskEx.Valid(a), ["tool"] = DeskEx.Valid(a, DeskEx.ToolVerbs), ["pointer"] = DeskEx.ValidPointer(scroll, Bool(q[1])),
            ["vision"] = DeskEx.ValidVision(a), ["rule"] = DeskEx.ValidRule(a), ["box"] = DeskEx.ValidBox(a["box"]),
            ["mods"] = DeskEx.ModsOf(a) is { } mods ? List(mods) : null, ["problem"] = Waits.Problem(a), ["words"] = List(Waits.Words(a)),
        };
    }, 4);

    [TestMethod] public void RuleFilesAsInPython() => Golden.Check("office_rule_files", q => DeskEx.WholeRules(q));

    [TestMethod] public void GateAsInPython() => Golden.Check("office_gate", q => {
        var ex = Make(new() { Vision = false }, Text(q!["title"]), Text(q["exe"]), Bool(q["popup"]));
        (ex.Rules, ex.Off) = (Objects(q["rules"]), [.. Texts(q["off"]).SelectMany(id => id switch {   // what are several here was one there
            "close" => [id, "restart"],
            "run" => [id, "install", "command"],
            _ => (string[])[id],
        })]);
        var node = Bool(q["node"]) ? new Node { Element = null!, Parent = null, Depth = 0, Name = "", Type = "", Control = 0, Rect = default, HasText = false } : null;
        return ex.Weigh("点击“某处”", Texts(q["names"]), Texts(q["keys"]), node, q["on"] is { } on ? (Text(on[0]), Bool(on[1])) : null) is not { } found ? null
            : found.Refusal is { } no ? no : new JsonArray(found.What, found.Step, found.Sure);
    }, 4);

    [TestMethod] public void RuleStepsAsInPython() => Golden.Check("office_rules", q => {
        JsonNode? step = null;
        DeskEx ex = null!;
        ex = Make(new() {
            Vision = false,
            Confirm = _ => {
                if (Bool(step!["yes"]) && step["asked"] is { } asked) ex.Rules = Objects(asked);
                return Bool(step["yes"]) ? Answer.Yes : Answer.No;
            },
        });
        ex.Rules = Objects(q!["rules"]);
        var told = new JsonArray(ex.RuleList());
        foreach (var s in q["steps"]!.AsArray()) {
            step = s;
            if (s!["before"] is { } before) ex.Rules = Objects(before);
            var (ok, note) = ex.Rule(s["a"]!.AsObject());
            told.Add(new JsonArray(ok, note, List(ex.Rules)));
        }
        return told;
    }, 4);

    // ---------- pictures ----------

    static Picture Noise(int w, int h, long seed, int kind) {
        var tile = new byte[4099];
        for (int i = 0; i < tile.Length; i++) {
            seed = (seed * 1103515245 + 12345) & 0x7fffffff;
            int v = (int)(seed >> 16) & 255;
            tile[i] = (byte)(kind == 0 ? v : kind == 1 ? 255 * (v & 1) : 40 + (v & 7));
        }
        var data = new byte[4 * w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) {
                int from = y * 1237 % 4099 + 3 * x, to = 4 * (y * w + x);
                for (int c = 0; c < 3; c++) data[to + 2 - c] = tile[(from + c) % 4099];
                data[to + 3] = 255;
            }
        return new(w, h, data);
    }

    static byte[] Rgb(Picture p) {
        var all = new byte[3 * p.Width * p.Height];
        for (int i = 0; i < p.Width * p.Height; i++) (all[3 * i], all[3 * i + 1], all[3 * i + 2]) = (p.Data[4 * i + 2], p.Data[4 * i + 1], p.Data[4 * i]);
        return all;
    }

    [TestMethod] public void ShotsAsInPython() => Golden.Check("office_shots", q => {
        static Spot? At(JsonNode? o) => o is null ? null : new(o[0]!.GetValue<int>(), o[1]!.GetValue<int>());
        var img = Noise(q![0]!.GetValue<int>(), q[1]!.GetValue<int>(), q[2]!.GetValue<long>(), q[3]!.GetValue<int>());
        string was = Md5(img.Data);
        var (shot, uri) = Shots.Scaled(img, Text(q[4]), At(q[5]), At(q[6]));
        Assert.AreEqual(was, Md5(img.Data), "the original was drawn on");
        const string kind = "data:image/png;base64,";
        Assert.IsTrue(uri.StartsWith(kind, StringComparison.Ordinal));
        using var tmp = new TempFolder();   // Windows makes the same picture of the file
        var again = ImageFile.Load(tmp.Put("shot.png", Convert.FromBase64String(uri[kind.Length..])));
        Assert.AreEqual((shot.Width, shot.Height), (again.Width, again.Height));
        Assert.AreEqual(Md5(Rgb(shot)), Md5(Rgb(again)));
        return new JsonArray(shot.Width, shot.Height, Md5(Rgb(shot)));
    }, 8);

    [TestMethod] public void PlacesAsInPython() => Golden.Check("office_screen", q => {
        int[] at = Ints(q![0]), size = Ints(q[1]), b = Ints(q[2]);
        var (rect, wh, box, p) = (new Rect(at[0], at[1], at[2], at[3]), (size[0], size[1]), new Rect(b[0], b[1], b[2], b[3]), new Spot(b[0], b[1]));
        var (l, t, r, d) = Shots.ToScreen(rect, wh, box);
        var spot = Shots.ToScreen(rect, wh, p);
        return new JsonArray(List(l, t, r, d), List(spot.X, spot.Y), DeskEx.Inside(wh, box), DeskEx.Inside(wh, p));
    });

    // ---------- the memory folder ----------

    static string Dated(string s) => Regex.Replace(Regex.Replace(s, @"\d{4}-\d\d-\d\d", "日期"), @"\d{8}-\d{6}", "时刻");

    [TestMethod] public void MemoryAsInPython() => Golden.Check("office_memory", q => {
        using var tmp = new TempFolder();
        string home = Path.Join(PyPath.RealPath(tmp.Path), "M");
        Directory.CreateDirectory(home);
        var files = q!["files"]!.AsObject();
        foreach (var (name, text) in files) tmp.Put("M/" + name, Text(text));
        var notes = new JsonObject();
        foreach (var (name, _) in files) notes[name] = List(DeskEx.NotesIn(Path.Join(home, name)));
        var a = new JsonObject {
            ["index"] = DeskEx.MemoryIndex(home), ["app"] = DeskEx.AppMemory(home, Text(q["app"])),
            ["shipped"] = List(DeskEx.Shipped(home).Order(Comparer<string>.Create(PyText.Compare))), ["notes"] = notes,
        };
        var tools = new Tools([]);
        tools.ShownRoots.AddRange(["R1", "R2"]);
        if (files.Count % 2 == 1) tools.ShownProtected.Add("P");
        var ex = Make(new() { Vision = false, Home = home, Tools = tools }, "某窗口", Text(q["app"]));
        a["doc"] = Md5(Encoding.UTF8.GetBytes(Stage.Ported(ex).Replace(home, "H")));
        a["asked"] = new JsonArray([.. Objects(q["writes"]).Select(w => {
            w["path"] = Text(w["path"]).Replace("{home}", home);
            return (JsonNode?)ex.MemoryWrite(w);
        })]);
        try {
            a["review"] = List(ex.Remember(q["review"]!.AsObject()).Select(Dated));
        } catch (Exception e) when (FileErrors.Any(e)) {
            a["review"] = null;
        }
        a["remembered"] = List(ex.Remembered.Select(x => Dated(PyJson.Write(x, ascii: true))));
        var after = new JsonObject();
        foreach (string name in Directory.EnumerateFiles(home, "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(home, x).Replace('\\', '/'))
            .Order(Comparer<string>.Create(PyText.Compare))) {
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Join(home, name)));
            if (!files.ContainsKey(name) || Text(files[name]) != text) after[Dated(name)] = Dated(text);
        }
        a["after"] = after;
        return a;
    }, 4);

    [TestMethod] public void PlainAsInPython() => Golden.Check("office_plain", q => {
        int from = q!.GetValue<int>();
        return Md5(Encoding.UTF8.GetBytes(string.Join(' ', Enumerable.Range(from, 1024).Select(c => Waits.Plain(char.ConvertFromUtf32(c))))));
    });
}
