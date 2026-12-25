using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// The model that understands speech. It is a gigabyte, so it does not come with the program but is downloaded when the user
/// wants it, from whichever place is the faster one. Both have the same files, so one can go on where the other stopped. Files the
/// user puts there by hand are noticed, checked and used.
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
    public sealed record Model(string Folder, Download.Part[] Parts, string[] Sources);

    static readonly Model qwen = new(@"ggml-org\Qwen3-ASR-0.6B-GGUF", [
        new("mmproj-Qwen3-ASR-0.6B-Q8_0.gguf", 214392544, "3b5e371a03e7d14bc1b5a66f38ff3c5eec3a99b3f96deb72b3814da9adafb16d"),
        new("Qwen3-ASR-0.6B-Q8_0.gguf", 804749536, "05c9e10cecb37f6fc0cac0e786195dba82f12c15021f0b8a09473dbf3b6f090d"),
    ], [
        "https://www.modelscope.cn/models/ggml-org/Qwen3-ASR-0.6B-GGUF/resolve/master/",
        "https://huggingface.co/ggml-org/Qwen3-ASR-0.6B-GGUF/resolve/main/",
    ]);

    const string Own = "SightPilot-voice";   // the folder made in the one the user chooses
    static readonly TimeSpan Often = TimeSpan.FromMilliseconds(500), Seldom = TimeSpan.FromSeconds(2);

    readonly Hub hub;
    readonly SettingsStore settings;
    readonly Model model;
    readonly string standard, kept;   // where it goes unless told otherwise; the file that remembers the rest

    Download files;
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
        (this.hub, this.settings, this.model) = (hub, settings, model ?? qwen);
        (standard, kept) = (Path.Combine(folder, this.model.Folder), Path.Combine(home, "voice.json"));
        var (at, unfinished) = Load();
        files = In(at ?? standard);
        if (unfinished is not null) Forget(this.model.Parts.SelectMany(p => new[] { p.Name, p.Name + ".part" }).Select(n => Path.Combine(unfinished, n + ".moving")));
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

    Download In(string folder) => new(folder, model.Parts, model.Sources, hub.Report);

    public IEnumerable<string> Handles => ["voiceModel."];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() {
        var (got, total) = moved ?? (files.Got, files.Total);
        var e = new JsonObject { ["type"] = "voiceModel", ["state"] = state, ["got"] = got, ["total"] = total, ["folder"] = Folder, ["free"] = Download.Free(Folder) };
        if (problem is not null) e["problem"] = problem;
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
            Files.Write(kept, new JsonObject { ["folder"] = Folder == standard ? null : Folder, ["going"] = going, ["moving"] = moving }.ToJsonString(Hub.Json));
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
        if (state == "missing" && files.Got == 0) return;
        if ((bool)settings.Current["mic"]!["enabled"]!) settings.Change(new() { ["mic"] = new JsonObject { ["enabled"] = false } });
        moved = (0, files.Total);   // to the user it is gone
        Turn("missing");   // the process that has it open ends on this
        try {
            await Closed(files.Delete);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            moved = null;
            Turn(files.Complete ? "ready" : "missing");
            throw new UserError(string.Format(Texts.VoiceNotDeleted, e.Message));
        }
        moved = null;
        Turn("missing");
    }

    // ---------- put there by hand ----------

    bool Lacking => stop is null && !placing && state is ("missing" or "failed");

    async Task Look() {
        try {
            while (true) {
                await Task.Delay(Seldom, over.Token);
                var at = files;
                if (Lacking && at.Complete && at.Mark() is { } mark) await hub.Run(() => Lacking && moved is null && files == at && mark != wrong ? Take(mark) : Task.CompletedTask);
            }
        } catch (OperationCanceledException) { }
    }

    async Task Take(string mark) {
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

    /// <summary>We made it. In any other folder the files are the user's: they are copied from there, not moved.</summary>
    bool Ours(string folder) => Same(folder, standard) || Same(Path.GetFileName(folder), Own);

    async Task Place(string chosen) {
        if (!Path.IsPathFullyQualified(chosen) || !Directory.Exists(chosen)) throw new UserError(string.Format(Texts.VoiceNoFolder, chosen));
        chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
        // An update empties the folder of the program.
        if ((chosen + "\\").StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) throw new UserError(Texts.VoiceInProgram);
        string to = Same(Path.GetFileName(chosen), Own) || Same(chosen, standard) ? chosen : Path.Combine(chosen, Own);
        if (In(chosen).Complete) to = chosen;
        if (Same(to, Folder) || Same(chosen, Folder)) return;

        stop?.Cancel();   // a download goes on there
        await work;
        var was = (state, problem);
        stop = new();
        var moving = Move(to, stop.Token);
        work = moving.ContinueWith(_ => { }, TaskScheduler.Default);   // whoever waits for it need not know how it went
        try {
            await moving;
            files.Dispose();
            files = In(to);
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

    async Task Move(string to, CancellationToken cancel) {
        string from = Folder;
        var there = In(to);
        if (there.Complete) {
            Turn("checking");
            if (!await Task.Run(() => there.Right(cancel), cancel)) throw new UserError(string.Format(Texts.VoiceOther, to));
            if (Ours(from)) await Clear(from);
            return;
        }
        var todo = model.Parts.SelectMany(p => new[] { files.At(p), files.Unfinished(p) }).Select(f => new FileInfo(f)).Where(f => f.Exists).ToList();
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
        if (Ours(from)) await Clear(from);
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

    /// <summary>Takes our files out of a folder of ours that is not used any more. That it worked elsewhere counts more.</summary>
    async Task Clear(string folder) {
        try {
            await Closed(In(folder).Delete);
            Remove(folder);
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
        files.Dispose();
    }
}
