using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Gets the installer of the version that <see cref="Updates"/> found and has it replace this program, at a moment when nobody
/// is in the middle of something.
///   "update.install"   begins, or tries again
///   "update.cancel"    until the installer starts; it is kept for the next time
/// Tells: { type: "update", state, got, total, problem?, until? }, where state is
///   "none"
///   "downloading", "checking"
///   "waiting"      for what the problem says
///   "counting"     down to until, in ms
///   "installing"   this program ends now
///   "failed"       for what the problem says
///   "done"         this is the first run of the new version
/// </summary>
/// <param name="occupied">Tells what must not be interrupted, if there is anything.</param>
/// <param name="install">Ends this program and starts the installer at the path, or throws a <see cref="UserError"/>. Null where
/// nothing is installed.</param>
public sealed class Update : IService, IDisposable {
    const int CountMs = 10_000, OftenMs = 500, LookMs = 100;

    readonly Hub hub;
    readonly Updates updates;
    readonly Func<string?> occupied;
    readonly Action<string>? install;
    readonly string folder, begun;   // of the installer; the file that tells the next run of it

    string state = "none";
    string? problem;
    long got, total, until;
    CancellationTokenSource? stop;   // while it works
    Task work = Task.CompletedTask;

    public Update(Hub hub, Updates updates, string home, Func<string?> occupied, Action<string>? install) {
        (this.hub, this.updates, this.occupied, this.install) = (hub, updates, occupied, install);
        (folder, begun) = (Path.Combine(home, "update"), Path.Combine(home, "update.json"));
        try {
            if (!File.Exists(begun)) {
                // Installed by hand since. One that is newer may be gone on with.
                foreach (string old in Directory.Exists(folder) ? Directory.GetFiles(folder, "SightPilot-*") : [])
                    if (Version.TryParse(Path.GetFileName(old).Split('-')[1], out var v) && v <= Updates.Mine) File.Delete(old);
                return;
            }
            var to = Version.Parse((string)JsonNode.Parse(File.ReadAllText(begun))!["to"]!);
            File.Delete(begun);
            if (Updates.Mine >= to) {
                state = "done";
                _ = Tidy();
            } else (state, problem) = ("failed", Texts.UpdateNotDone);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException
            or NullReferenceException) {
            hub.Report(e);
        }
    }

    /// <summary>Deletes the installer. It started us, and may not have ended yet.</summary>
    async Task Tidy() {
        for (int left = 30; ; left--)
            try {
                if (stop is null && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                return;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                if (left == 0) {
                    hub.Report(e);
                    return;
                }
                await Task.Delay(1000);
            }
    }

    public IEnumerable<string> Handles => ["update."];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() {
        var e = new JsonObject { ["type"] = "update", ["state"] = state, ["got"] = got, ["total"] = total };
        if (problem is not null) e["problem"] = problem;
        if (state == "counting") e["until"] = until;
        return e;
    }

    void Turn(string to, string? why = null) {
        (state, problem) = (to, why);
        hub.Emit(Event());
    }

    public async Task<JsonNode?> Handle(string type, JsonObject message) {
        switch (type) {
            case "update.install":
                if (install is null) throw new UserError(Texts.UpdateNotInstalled);
                if (stop is not null || state == "installing") break;
                stop = new();
                work = Work(install, stop.Token);
                break;
            case "update.cancel":
                if (state == "installing") break;
                stop?.Cancel();
                await work;
                if (state != "installing") Turn("none");
                break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return null;
    }

    /// <summary>On the hub's queue but for the download.</summary>
    async Task Work(Action<string> install, CancellationToken cancel) {
        try {
            Turn("downloading");
            var found = await updates.Installer().WaitAsync(cancel);
            if (found is null) {   // it was withdrawn
                Turn("none");
                return;
            }
            string path = await Get(found, cancel);
            while (true) {
                if (occupied() is { } what) {
                    if (state != "waiting" || problem != what) Turn("waiting", what);
                } else if (state != "counting") {
                    until = Conversations.Now + CountMs;
                    Turn("counting");
                } else if (Conversations.Now >= until) break;
                await Task.Delay(LookMs, cancel);
            }
            Files.Write(begun, new JsonObject { ["to"] = found.Version.ToString() }.ToJsonString(Hub.Json));
            Turn("installing");
            try {
                install(path);
            } catch {
                File.Delete(begun);
                throw;
            }
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
        } catch (Exception e) {
            if (e is not UserError) hub.Report(e);
            Turn("failed", e is UserError ? e.Message : string.Format(Texts.DownloadNotWritten, e.Message));
        } finally {
            stop!.Dispose();
            stop = null;
        }
    }

    async Task<string> Get(Updates.Found found, CancellationToken cancel) {
        using var files = new Download(folder, [found.File], [found.Source], hub.Report);
        string path = files.At(found.File);
        (got, total) = (files.Got, files.Total);
        if (files.Complete) {   // from the last time
            Turn("checking");
            if (await Task.Run(() => files.Right(cancel), cancel)) return path;
            files.Delete();
        } else if (Directory.Exists(folder))
            foreach (string old in Directory.GetFiles(folder))
                if (old != path && old != files.Unfinished(found.File)) File.Delete(old);
        bool checking = false;
        var run = Task.Run(() => files.Run(c => Volatile.Write(ref checking, c), cancel), CancellationToken.None);
        while (true) {
            var over = await Task.WhenAny(run, Task.Delay(OftenMs, CancellationToken.None));
            got = files.Got;
            if (over == run) break;
            Turn(Volatile.Read(ref checking) ? "checking" : "downloading");
        }
        await run;
        return path;
    }

    public void Dispose() => stop?.Cancel();
}
