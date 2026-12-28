using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// The model that understands speech. It is big, so it does not come with the program but is downloaded when the user
/// wants it, from whichever place is the faster one. Both have the same files, so one can go on where the other stopped. Files the
/// user puts there by hand are noticed, checked and used. So are those that versions up to 0.1.1 downloaded, which are not
/// downloaded any more: whoever has them keeps them until deleting them.
///   "voiceModel.download"   begins, goes on where it stopped, or tries again
///   "voiceModel.cancel"     stops and keeps what is there
///   "voiceModel.delete"     takes it away, and turns the microphone off
///   "voiceModel.place"      { folder } keeps it there from now on, with whatever is there of it; one that lies there is used
/// Tells: { type: "voiceModel", state: "missing" | "downloading" | "checking" | "moving" | "ready" | "failed", got, total, folder,
/// free, problem? }. Without a network it stays "downloading", with a problem, until there is one. What went on when the program
/// ended goes on with the next start, unlike what the user stopped.
/// </summary>
public sealed class VoiceModel : IService, IDisposable {
    /// <param name="Sources">Where the files lie, by their names.</param>
    /// <param name="Before">The one it took the place of.</param>
    public sealed record Model(string Folder, Download.Part[] Parts, string[] Sources, Model? Before = null);

    static readonly Model q8 = new(@"ggml-org\Qwen3-ASR-0.6B-GGUF", [
        new("mmproj-Qwen3-ASR-0.6B-Q8_0.gguf", 214392544, "3b5e371a03e7d14bc1b5a66f38ff3c5eec3a99b3f96deb72b3814da9adafb16d"),
        new("Qwen3-ASR-0.6B-Q8_0.gguf", 804749536, "05c9e10cecb37f6fc0cac0e786195dba82f12c15021f0b8a09473dbf3b6f090d"),
    ], [
        "https://www.modelscope.cn/models/ggml-org/Qwen3-ASR-0.6B-GGUF/resolve/master/",
        "https://huggingface.co/ggml-org/Qwen3-ASR-0.6B-GGUF/resolve/main/",
    ]);
    static readonly Model qwen = new(@"lightstudio\Qwen3-ASR-0.6B-Q4_K_M-GGUF", [
        new("Qwen3-ASR-0.6B.mmproj-Q8_0.gguf", 214392608, "0138afe958883431cffc177cbb24b2ec2f2f56c2766d2cf7f02157d707b684ad"),
        new("Qwen3-ASR-0.6B.Q4_K_M.gguf", 484216288, "40d27969c614b4492f330baa41fcc8d00e25264aebbe3f16eaf5e4bd5af35cd5"),
    ], [
        "https://www.modelscope.cn/models/lightstudio/Qwen3-ASR-0.6B-Q4_K_M-GGUF/resolve/master/",
        "https://huggingface.co/mradermacher/Qwen3-ASR-0.6B-GGUF/resolve/main/",
    ], q8);

    const string Own = "SightPilot-voice";   // the folder made in the one the user chooses
    static readonly TimeSpan Often = TimeSpan.FromMilliseconds(500), Seldom = TimeSpan.FromSeconds(2);

    readonly Hub hub;
    readonly SettingsStore settings;
    readonly Model[] models;          // the one to download, and the one before it
    readonly string standard, kept;   // where they go unless told otherwise, each in its folder; the file that remembers the rest

    Download[] sets;                  // the files of each
    Download files;                   // those that are used, or else to be downloaded
    string state = "missing";
    string? problem;
    bool going;                       // to be gone on with after a start
    (long Got, long Total)? moved;
    bool placing;
    CancellationTokenSource? stop;    // while it works
    Task work = Task.CompletedTask;
    string? wrong;                    // the files there that are not the right ones, by their Mark()
    readonly CancellationTokenSource over = new();

    /// <param name="home">Where it is remembered.</param>
    /// <param name="folder">Where models are kept; this one gets a folder of its own there.</param>
    /// <param name="model">Another one, for tests.</param>
    public VoiceModel(Hub hub, SettingsStore settings, string home, string folder, Model? model = null) {
        (this.hub, this.settings, model) = (hub, settings, model ?? qwen);
        models = model.Before is { } before ? [model, before] : [model];
        (standard, kept) = (folder, Path.Combine(home, "voice.json"));
        var (at, unfinished) = Load();
        if (at is not null && Usual(at)) at = null;
        files = Best(sets = In(at));
        if (unfinished is not null) Forget(models.SelectMany(m => m.Parts).SelectMany(p => new[] { p.Name, p.Name + ".part" }).Select(n => Path.Combine(unfinished, n + ".moving")));
        foreach (var old in sets[1..])
            if (!old.Complete && old.Got > 0 && Ours(old.Folder)) _ = Clear(old, keep: at is not null);   // nobody goes on with it
        if (files.Complete) state = "ready";
        else if (at is not null && !Directory.Exists(at)) problem = string.Format(Texts.VoiceLost, at);
        else if (going) _ = hub.Run(() => {
            Begin();
            return Task.CompletedTask;
        });
        _ = Look();
    }

    public bool Ready => state == "ready";

    /// <summary>The one with the files in it.</summary>
    public string Folder => files.Folder;

    /// <param name="folder">Null for the usual ones.</param>
    Download[] In(string? folder) => [.. models.Select(m => new Download(folder ?? Path.Combine(standard, m.Folder), m.Parts, m.Sources, hub.Report))];

    static Download Best(Download[] sets) => sets.FirstOrDefault(s => s.Complete) ?? sets[0];

    public IEnumerable<string> Handles => ["voiceModel."];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() {
        var (got, total) = moved ?? (files.Got, files.Total);
        var e = new JsonObject { ["type"] = "voiceModel", ["state"] = state, ["got"] = got, ["total"] = total, ["folder"] = Folder, ["free"] = Download.Free(Folder) };
        if (problem is not null) e["problem"] = problem;
        if (!Ours(Folder)) e["theirs"] = true;
        return e;
    }

    void Turn(string to, string? why = null) {
        (state, problem) = (to, why);
        hub.Emit(Event());
    }

    // ---------- what is remembered ----------

    (string? At, string? Unfinished) Load() {
        try {
            var o = JsonNode.Parse(File.ReadAllText(kept))!;
            going = (bool?)o["going"] ?? false;
            return ((string?)o["folder"], (string?)o["moving"]);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NullReferenceException) {
            return default;   // nothing yet
        }
    }

    /// <param name="moving">Where files are being copied to.</param>
    void Save(string? moving = null) {
        try {
            Files.Write(kept, new JsonObject { ["folder"] = Usual(Folder) ? null : Folder, ["going"] = going, ["moving"] = moving }.ToJsonString(Hub.Json));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }
    }

    // ---------- on the hub's queue ----------

    public async Task<JsonNode?> Handle(string type, JsonObject message) {
        switch (type) {
            case "voiceModel.download":
                if (stop is { IsCancellationRequested: true }) await work;   // just stopped, and not done with it yet
                if (Ready || stop is not null || placing) break;
                Begin();
                break;
            case "voiceModel.cancel":
                if (going) {
                    going = false;
                    Save();
                }
                Halt();
                await work;
                break;
            case "voiceModel.delete":
                going = false;
                Halt();
                await work;
                await Delete();
                break;
            case "voiceModel.place":
                if (placing) throw new UserError(Texts.VoiceMoving);
                placing = true;
                try {
                    await Place((string)message["folder"]!);
                } finally {
                    placing = false;
                    if (going && !Ready) Begin();
                }
                break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return null;
    }

    /// <summary>Says so at once: until the last of it is on a busy disk may take seconds.</summary>
    void Halt() {
        stop?.Cancel();
        if (state == "downloading") Turn("missing");
    }

    void Begin() {
        if (wrong is not null && wrong == files.Mark()) files.Delete();   // else they would be taken for downloaded
        wrong = null;
        files = sets[0];
        going = true;
        Save();
        stop = new();
        work = Get(stop.Token);
    }

    async Task Get(CancellationToken cancel) {
        Turn("downloading");
        using var telling = new CancellationTokenSource();
        _ = Tell(telling.Token);
        try {
            await Task.Run(() => files.Run(checking => hub.Run(() => {
                if (state is "downloading" or "checking") Turn(checking ? "checking" : "downloading");
                return Task.CompletedTask;
            }), cancel, waiting => hub.Run(() => {
                if (state == "downloading") Turn(state, waiting ? Texts.DownloadWaits : null);
                return Task.CompletedTask;
            })), CancellationToken.None);
            going = false;
            Turn("ready");
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
            Turn("missing");
        } catch (Exception e) {
            going = false;
            if (e is not UserError) hub.Report(e);
            Turn("failed", e is UserError ? e.Message : string.Format(Texts.DownloadNotWritten, e.Message));
        } finally {
            telling.Cancel();
            stop!.Dispose();
            stop = null;
        }
        if (!going) Save();
    }

    async Task Tell(CancellationToken over) {
        try {
            while (true) {
                await Task.Delay(Often, over);
                hub.Emit(Event());
            }
        } catch (OperationCanceledException) { }
    }

    async Task Delete() {
        Save();
        if (state == "missing" && sets.All(s => s.Got == 0)) return;
        if ((bool)settings.Current["mic"]!["enabled"]!) settings.Change(new() { ["mic"] = new JsonObject { ["enabled"] = false } });
        if (!Ours(Folder)) {   // the files there are the user's: they are only used no more
            foreach (var s in sets) s.Dispose();
            files = Best(sets = In(null));
            Save();
        }
        moved = (0, sets[0].Total);   // to the user it is gone
        Turn("missing");   // the process that has it open ends on this
        try {
            foreach (var s in sets) await Closed(s.Delete);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            moved = null;
            Turn(files.Complete ? "ready" : "missing");
            throw new UserError(string.Format(Texts.VoiceNotDeleted, e.Message));
        }
        files = sets[0];
        moved = null;
        Turn("missing");
    }

    // ---------- put there by hand ----------

    bool Lacking => stop is null && !placing && state is ("missing" or "failed");

    async Task Look() {
        try {
            while (true) {
                await Task.Delay(Seldom, over.Token);
                var at = Best(sets);
                if (Lacking && at.Complete && at.Mark() is { } mark) await hub.Run(() => Lacking && moved is null && sets.Contains(at) && mark != wrong ? Take(at, mark) : Task.CompletedTask);
            }
        } catch (OperationCanceledException) { }
    }

    async Task Take(Download at, string mark) {
        files = at;
        stop = new();
        await (work = Check(mark, stop.Token));
    }

    async Task Check(string mark, CancellationToken cancel) {
        var was = (state, problem);
        Turn("checking");
        try {
            if (await Task.Run(() => files.Right(cancel), cancel)) {
                going = false;
                Turn("ready");
            } else {
                wrong = mark;
                Turn("failed", string.Format(Texts.VoiceOther, Folder));
            }
        } catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException) {
            Turn(was.state, was.problem);
        } finally {
            stop!.Dispose();
            stop = null;
        }
        if (Ready) Save();
    }

    /// <summary>Does something with files that the process of the microphone may still have open for a moment.</summary>
    static async Task Closed(Action change) {
        for (int left = 25; ; left--)
            try {
                change();
                return;
            } catch (Exception e) when (left > 0 && e is IOException or UnauthorizedAccessException) {
                await Task.Delay(200);
            }
    }

    // ---------- another place ----------

    static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Also by another name, as over a link: moved there, the files would be deleted. What is put into one is in the other.</summary>
    bool OneFolder(string a, string b) {
        if (Same(a, b)) return true;
        if (!Directory.Exists(a) || !Directory.Exists(b)) return false;
        string name = $".{Guid.NewGuid():n}";
        try {
            File.WriteAllText(Path.Combine(b, name), "");
            return File.Exists(Path.Combine(a, name));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {   // nothing can be deleted there either
            return false;
        } finally {
            Forget([Path.Combine(b, name)]);
        }
    }

    bool Usual(string folder) => models.Any(m => Same(folder, Path.Combine(standard, m.Folder)));

    /// <summary>We made it. In any other folder the files are the user's: they are copied from there, not moved.</summary>
    bool Ours(string folder) => Usual(folder) || Same(Path.GetFileName(folder), Own);

    async Task Place(string chosen) {
        if (!Path.IsPathFullyQualified(chosen) || !Directory.Exists(chosen)) throw new UserError(string.Format(Texts.VoiceNoFolder, chosen));
        chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
        // An update empties the folder of the program.
        if ((chosen + "\\").StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) throw new UserError(Texts.VoiceInProgram);
        var next = In(Usual(chosen) ? null : chosen);
        if (!Usual(chosen) && !Same(Path.GetFileName(chosen), Own) && !Best(next).Complete) next = In(Path.Combine(chosen, Own));
        string to = next[Array.IndexOf(sets, files)].Folder;
        if (OneFolder(to, Folder) || OneFolder(chosen, Folder)) return;

        stop?.Cancel();   // a download goes on there
        await work;
        var was = (state, problem);
        stop = new();
        var moving = Move(next, to, stop.Token);
        work = moving.ContinueWith(_ => { }, TaskScheduler.Default);   // whoever waits for it need not know how it went
        try {
            await moving;
            foreach (var s in sets) s.Dispose();
            files = Best(sets = next);
            moved = null;
            Save();
            Turn(files.Complete ? "ready" : "missing");
        } catch (Exception e) {
            if (e is not (UserError or OperationCanceledException)) hub.Report(e);
            moved = null;
            Save();
            Turn(was.state, was.problem);
            if (e is OperationCanceledException) return;
            throw e as UserError ?? new UserError(string.Format(Texts.VoiceNotMoved, e.Message));
        } finally {
            stop.Dispose();
            stop = null;
        }
    }

    async Task Move(Download[] next, string to, CancellationToken cancel) {
        string from = Folder;
        var there = Best(next);
        if (there.Complete) {
            Turn("checking");
            if (!await Task.Run(() => there.Right(cancel), cancel)) throw new UserError(string.Format(Texts.VoiceOther, there.Folder));
            if (Ours(from)) await Clear(files);
            return;
        }
        var todo = files.Parts.SelectMany(p => new[] { files.At(p), files.Unfinished(p) }).Select(f => new FileInfo(f)).Where(f => f.Exists).ToList();
        bool rename = Ours(from) && Same(Path.GetPathRoot(from)!, Path.GetPathRoot(to)!), made = !Directory.Exists(to);
        long total = todo.Sum(f => f.Length);
        if (!rename) Download.Room(to, total);
        Save(moving: to);
        moved = (0, total);
        if (total > 0) Turn("moving");
        var done = new List<(string From, string To)>();
        try {
            Directory.CreateDirectory(to);
            foreach (var f in todo) {
                string at = Path.Combine(to, f.Name);
                if (rename) await Closed(() => File.Move(f.FullName, at, overwrite: true));
                else await Copy(f.FullName, at, cancel);
                done.Add((f.FullName, at));
                if (rename) moved = (moved.Value.Got + f.Length, total);
            }
            string test = Path.Combine(to, ".test");   // nothing may have been written so far
            File.WriteAllText(test, "");
            File.Delete(test);
        } catch {
            foreach (var (back, at) in done)
                if (rename) File.Move(at, back);
                else Forget([at]);
            Forget(todo.Select(f => Path.Combine(to, f.Name + ".moving")));
            if (made) Remove(to);
            throw;
        }
        if (Ours(from)) await Clear(files);
    }

    async Task Copy(string from, string to, CancellationToken cancel) {
        using (var source = File.OpenRead(from))
        using (var target = File.Create(to + ".moving")) {
            var buffer = new byte[1 << 20];
            long told = Environment.TickCount64;
            for (int n; (n = await source.ReadAsync(buffer, cancel)) > 0;) {
                await target.WriteAsync(buffer.AsMemory(0, n), cancel);
                moved = (moved!.Value.Got + n, moved.Value.Total);
                if (Environment.TickCount64 - told < Often.TotalMilliseconds) continue;
                told = Environment.TickCount64;
                hub.Emit(Event());
            }
        }
        File.Move(to + ".moving", to, overwrite: true);
    }

    /// <summary>Takes files that are not used any more out of a folder of ours. That it worked elsewhere counts more.</summary>
    /// <param name="keep">The folder itself is still used.</param>
    async Task Clear(Download old, bool keep = false) {
        try {
            await Closed(old.Delete);
            if (!keep) Remove(old.Folder);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }
    }

    void Forget(IEnumerable<string> paths) {
        foreach (string p in paths)
            try {
                if (File.Exists(p)) File.Delete(p);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                hub.Report(e);
            }
    }

    static void Remove(string folder) {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    public void Dispose() {
        over.Cancel();
        stop?.Cancel();
        foreach (var s in sets) s.Dispose();
    }
}
