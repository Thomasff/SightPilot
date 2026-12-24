using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What the model said and what came of it, in history\[conversation]\trace.jsonl: for finding out later what went
/// wrong, and for going on with a task that broke off, see Left. It stays on this computer. Only where there is a history: a
/// memory folder elsewhere has none beside it. It used to be in trace\[conversation].jsonl.</summary>
public sealed class Trace {
    const int Kept = 20;   // conversations whose trace is kept
    static readonly Encoding Utf8 = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);   // it may hold half an emoji

    readonly string task;
    /// <summary>os.fsync, for a test to stand in for.</summary>
    internal Action<FileStream> Sync = f => f.Flush(true);

    /// <summary>null once nothing is kept.</summary>
    public string? File { get; private set; }

    public Trace(JsonObject setup, string? conversation, string task) {
        this.task = task;
        if (HostText.String(setup["home"]) is not { Length: > 0 } memory || string.IsNullOrEmpty(conversation)) return;
        string home = PyPath.DirName(PyPath.NormPath(memory)), history = PyPath.Join(home, "history");
        if (!PyPath.IsDir(history)) return;
        try {
            string folder = PyPath.Join(history, HostText.FileName(conversation));
            Directory.CreateDirectory(folder);
            string old = PyPath.Join(home, "trace");
            foreach (string p in PyPath.IsDir(old) ? Directory.GetFiles(old, "*.jsonl") : []) {
                string stem = PyPath.SplitExt(PyPath.BaseName(p)).Root, to = PyPath.Join(history, stem, "trace.jsonl");
                if (!PyPath.Exists(PyPath.Join(history, stem + ".json")) || PyPath.Exists(to)) continue;
                Directory.CreateDirectory(PyPath.Join(history, stem));
                System.IO.File.Move(p, to, true);
            }
            string file = PyPath.Join(folder, "trace.jsonl");
            using (var f = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                if (f.Length > 0) {
                    f.Seek(-1, SeekOrigin.End);
                    if (f.ReadByte() != '\n') f.WriteByte((byte)'\n');   // cut in the middle of a line
                }
            var others = Directory.GetDirectories(history).Select(d => PyPath.Join(d, "trace.jsonl"))
                .Where(p => PyPath.Exists(p) && !p.Equals(file, StringComparison.OrdinalIgnoreCase)).OrderBy(System.IO.File.GetLastWriteTimeUtc).ToList();
            foreach (string p in others.SkipLast(Kept - 1)) System.IO.File.Delete(p);
            File = file;
        } catch (Exception e) when (FileErrors.Any(e)) { }
    }

    public void Write(JsonObject entry) {
        if (File is null) return;
        try {
            var line = new JsonObject { ["time"] = Clock.Ms, ["task"] = task };
            foreach (var (key, value) in entry) line[key] = value?.DeepClone();
            using var f = new FileStream(File, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            f.Write(Utf8.GetBytes(PyJson.Write(line) + "\n"));
            if (HostText.String(entry["kind"]) == "act") Sync(f);   // whatever happens to the computer while it is done, that it was begun is known
        } catch (Exception) {   // the task matters more
            File = null;
        }
    }
}
