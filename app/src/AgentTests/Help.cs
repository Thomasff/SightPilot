using System.Text.Json.Nodes;
using SightPilot.Agent;

// Not on all processors: some tests time programs they start. Many only wait, so it is more than it seems.
[assembly: Parallelize(Scope = ExecutionScope.MethodLevel, Workers = 12)]

namespace SightPilot.AgentTests;

/// <summary>A folder of its own for one test.</summary>
/// <param name="deep">Folders to put it in, where paths with .. must not come out among other programs' files.</param>
public sealed class TempFolder(string deep = "") : IDisposable {
    readonly string top = Directory.CreateTempSubdirectory("sightpilot-").FullName;

    public string Path => System.IO.Path.Join(top, deep);

    public string At(string name) => System.IO.Path.Combine(Path, name.Replace('/', '\\'));

    /// <summary>Writes a file, with its folders, and returns its path.</summary>
    public string Put(string name, string text = "") => Put(name, new System.Text.UTF8Encoding(false).GetBytes(text));

    public string Put(string name, byte[] data) {
        string path = At(name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    public void Dispose() {
        for (int left = 1; left >= 0; left--)   // the first time it stops short of the folder itself if there was a junction in it
            try {
                Directory.Delete(top, true);
                return;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // something still has it open
    }
}

public static class Golden {
    /// <summary>Has C# answer what the Python core was asked. Each line of golden\[name].jsonl is [question, answer].</summary>
    /// <param name="threads">More than one if the answers do not depend on each other.</param>
    /// <param name="except">Lines, from 1 on, where it is meant to go another way since.</param>
    /// <param name="drop">Takes out of an answer what there is no more.</param>
    /// <param name="skip">Questions that are answered another way since.</param>
    /// <param name="part">Only every so many-th line from this one on, and the first, which may prepare the rest.</param>
    public static void Check(string name, Func<JsonNode?, JsonNode?> ask, int threads = 1, int tries = 1, int part = 0, int parts = 1, int[]? except = null, Action<JsonNode>? drop = null, Func<JsonNode?, bool>? skip = null) {
        string file = Path.Combine(AppContext.BaseDirectory, "golden", name + ".jsonl");
        if (!File.Exists(file)) Assert.Inconclusive($"no {name}.jsonl: what the Python core answered is not in the repository");
        int all = 0, off = 0;
        var shown = new List<string>();
        (JsonNode? Asked, string Wanted, string Got) Answer(string line) {
            var pair = PyJson.Parse(line)!.AsArray();
            if (pair[1] is { } answer) drop?.Invoke(answer);
            string wanted = PyJson.Write(pair[1], ascii: true);
            string got = "";
            for (int i = 0; i < tries && got != wanted; i++)
                try {
                    got = PyJson.Write(ask(pair[0]), ascii: true);
                } catch (Exception e) {
                    got = e.ToString();
                }
            return (pair[0], wanted, got);
        }
        var lines = File.ReadLines(file).Where((_, i) => (i == 0 || i % parts == part) && except?.Contains(i + 1) is not true)
            .Where(line => skip?.Invoke(PyJson.Parse(line)![0]) is not true);
        foreach (var (asked, wanted, got) in threads == 1 ? lines.Select(Answer) : lines.AsParallel().AsOrdered().WithDegreeOfParallelism(threads).Select(Answer)) {
            all++;
            if (got == wanted || off++ >= 5) continue;
            // Long ones: only what is around the first difference.
            int at = wanted.Zip(got).TakeWhile(x => x.First == x.Second).Count(), from = Math.Max(0, at - 200);
            string Near(string s) => s.Length <= 2000 ? s : "... " + s[Math.Min(from, s.Length)..Math.Min(from + 600, s.Length)];
            string question = PyJson.Write(asked, ascii: true);
            shown.Add($"line {all}, differs from {at} on\nasked  {question[..Math.Min(2000, question.Length)]}\nwanted {Near(wanted)}\ngot    {(at == 0 ? got : Near(got))}");
        }
        Assert.IsTrue(all > 0, "nothing recorded");
        Assert.IsTrue(off == 0, $"{off} of {all} differ\n{string.Join("\n\n", shown)}");
    }
}

public static class Threads {
    /// <summary>Each test that runs a Loop holds a thread of the pool, dozens at once. The pool adds more only slowly, and until then
    /// every timer is seconds late.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer] internal static void Enough() => ThreadPool.SetMinThreads(200, 200);
}

public static class TestEnv {
    /// <summary>The project's folder, found from where the tests were built to.</summary>
    public static string Repo { get; } = Up(AppContext.BaseDirectory);
    /// <summary>The Python of the developer's computer.</summary>
    public static string Python => Path.Combine(Repo, @".lab\env\office\Scripts\python.exe");

    /// <summary>A script of tools in the Python core. This one was ported from it, and the tests name its files (desk.py, test_host.py and
    /// others), but they are not in the repository: without them, the test is skipped.</summary>
    public static string Tool(string name) {
        string path = Path.Combine(Repo, "experiments", "tools", name);
        if (!File.Exists(path)) Assert.Inconclusive($"no {name}: the Python core is not in the repository");
        return path;
    }

    static string Up(string from) {
        for (var d = new DirectoryInfo(from); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "app", "Directory.Build.props"))) return d.FullName;
        throw new DirectoryNotFoundException("the project not found above " + from);
    }
}
