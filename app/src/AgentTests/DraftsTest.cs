using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

[TestClass]
public class DraftsTest {
    const string Good = "好😀\n“行”";

    static string Json(JsonNode? o) => PyJson.Write(o);

    static JsonObject Without(JsonObject a, string key) {
        var b = (JsonObject)a.DeepClone();
        b[key] = "";
        return b;
    }

    /// <summary>The start of a text by characters, as Python cuts it.</summary>
    static IEnumerable<string> Starts(string raw) => Enumerable.Range(0, PyText.Len(raw)).Select(i => PyText.Slice(raw, 0, i));

    [TestMethod] public void SaidSoFar() {
        var answer = new JsonObject { ["target"] = "A", ["box"] = new JsonArray(1, 20, 3, 4), ["text"] = Good };
        string slow = Json(new JsonObject { ["intent"] = "i", ["done_when"] = "d", ["plan"] = new JsonArray("一"), ["act"] = null, ["mark"] = answer.DeepClone() });
        foreach (var (raw, whole) in ((string, JsonObject)[])[(slow, answer),
                ("""{"do":"mark","img":12,"text":"看"}""", new JsonObject { ["img"] = 12, ["text"] = "看" }),
                ("""{"act":null,"mark":"只有话"}""", new JsonObject { ["text"] = "只有话" })]) {
            Assert.AreEqual(Json(whole), Json(Drafts.Said(raw)));
            foreach (string start in Starts(raw))
                if (Drafts.Said(start) is { } a) {
                    Assert.AreEqual(Json(Without(whole, "text")), Json(Without(a, "text")));
                    Assert.IsTrue(whole["text"]!.GetValue<string>().StartsWith(a["text"]!.GetValue<string>(), StringComparison.Ordinal));
                }
        }
        foreach (string raw in (string[])["""{"do":"click","target":"A"}""", """{"mark":null,"act":null}""", """{"say":"\"mark\":{\"text\":\"x\"}"}""",
                """{"do":"mark","target":"A"}""", """{"do":"mark"}"""])
            Assert.IsNull(Drafts.Said(raw), raw);
    }

    [TestMethod] public void AFieldMayHaveANameBeyond16Bits() =>
        Assert.AreEqual("{\"𠀀\": 1, \"text\": \"看\"}", Json(Drafts.Said("""{"mark":{"𠀀":1,"text":"看"}}""")));

    [TestMethod] public void WrittenSoFar() {
        var action = new JsonObject { ["do"] = "edit", ["path"] = @"C:\a", ["old"] = "x\"do\":\"run\"", ["new"] = "好😀\n" };
        string full = PyJson.Write(action, ascii: true);
        Assert.AreEqual(Json(action), Json(Drafts.Written("{\"act\":" + full + "}")));
        foreach (string start in Starts(full))
            if (Drafts.Written(start) is { } a) {
                StringAssert.Contains(@"C:\a", a["path"]?.GetValue<string>() ?? @"C:\a");
                Assert.IsTrue("好😀\n".StartsWith(a["new"]?.GetValue<string>() ?? "", StringComparison.Ordinal));
                new UTF8Encoding(false, true).GetBytes(Json(a));
            }
        Assert.IsNull(Drafts.Written("""{"do":"click","target":"A"}"""));
    }

    [TestMethod] public void TheTextSoFarIsHeardNowAndThen() {
        var pieces = new List<string>();
        var heard = new List<(string Text, long At)>();
        var sink = new Sink(pieces.Add, raw => heard.Add((raw, Stopwatch.GetTimestamp())));
        sink.Append("");
        Assert.AreEqual(0, heard.Count);   // nothing new to look at
        sink.Append("字");
        Assert.AreEqual("字", heard.Single().Text);   // the first at once
        for (int i = 0; heard.Count < 4; i++) {
            int before = heard.Count;
            sink.Append(i % 2 == 0 ? "" : "x");
            if (heard.Count > before) Assert.AreEqual(string.Concat(pieces), heard[^1].Text);
            Thread.Sleep(1);
        }
        foreach (var (a, b) in heard.Zip(heard.Skip(1)))
            Assert.IsTrue(Stopwatch.GetElapsedTime(a.At, b.At).TotalMilliseconds > 45);   // a little less than 50: it is noted before
        new Sink(null, _ => { }).Append("x");
    }

    [TestMethod] public void AsInPython() => Golden.Check("drafts", q => {
        string raw = q!.GetValue<string>();
        return new JsonArray(Drafts.Written(raw), Drafts.Said(raw));
    });

    /// <summary>Of every start of a reply; only a hash of the answers is recorded, they would be too long.</summary>
    [TestMethod] public void AsInPythonAtEveryCut() => Golden.Check("drafts_cuts", q => {
        string raw = q!.GetValue<string>();
        var all = new StringBuilder();
        foreach (string start in Starts(raw).Append(raw))
            all.Append(PyJson.Write(new JsonArray(Drafts.Written(start), Drafts.Said(start)), ascii: true)).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(all.ToString())));
    });
}
