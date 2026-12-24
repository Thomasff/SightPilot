using System.Text.Json.Nodes;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>Which other program records.</summary>
[TestClass]
public class OthersTest {
    /// <summary>steps: who records and for how many tenths of a second, or null to allow them. The names told of, one after the other.</summary>
    static string Looks(params (uint[] Who, int Tenths)?[] steps) {
        uint[] now = [];
        int n = 0;
        var got = new List<string?> { null };
        var others = new Others(() => now, p => $"P{p}");
        foreach (var step in steps) {
            if (step is not var (who, tenths)) {
                others.Allow();
                continue;
            }
            now = who;
            for (int i = 0; i < tenths; i++)
                if (others.Look(++n / 10.0) is var name && name != got[^1]) got.Add(name);
        }
        return string.Join(' ', got.Skip(1).Select(x => x ?? "none"));
    }

    [TestMethod]
    public void Short_ones_do_not_count() {
        Assert.AreEqual("", Looks(([1], 2), ([], 1), ([1], 2), ([], 9)));
        Assert.AreEqual("P1 none", Looks(([1], 9), ([], 3), ([1], 9), ([], 9)));   // a short stop does not end it
    }

    [TestMethod]
    public void Allowed_until_it_stops() =>
        Assert.AreEqual("P1 none P2 none P1", Looks(([1], 9), null, ([1], 9), ([1, 2], 9), ([1], 9), ([], 9), ([1], 9)));

    [TestMethod]
    public void As_Python_looks() => Golden.Check("ears_others", q => {
        uint[] now = [];
        var others = new Others(() => now, p => $"P{p}");
        var got = new JsonArray();
        foreach (var s in q!.AsArray()) {
            if (s is JsonArray look) {
                now = [.. look[1]!.AsArray().Select(p => (uint)p!)];
                got.Add(others.Look((double)look[0]!));
            } else {
                others.Allow();
                got.Add(null);
            }
        }
        return got;
    }, 4);

    [TestMethod]
    public void Windows_can_be_asked() {
        // Who records or plays just now is nobody's business here: only that asking works, also when the devices are listed anew.
        foreach (uint flow in (uint[])[1, 0]) {
            var recording = new Recording(flow);
            for (int i = 0; i < 25; i++) CollectionAssert.DoesNotContain(recording.Processes().ToList(), (uint)Environment.ProcessId);
        }
    }

    [TestMethod]
    public void Programs_have_names() {
        Assert.AreEqual("别的软件", Recording.Name(0u));
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.System);
        Assert.AreEqual(System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Join(windows, "cmd.exe")).FileDescription, Recording.Name(Path.Join(windows, "cmd.exe")));
        Assert.AreEqual("nothing.here", Recording.Name(@"C:\none\nothing.here.exe"));
        Assert.AreNotEqual("别的软件", Recording.Name((uint)Environment.ProcessId));
    }
}
