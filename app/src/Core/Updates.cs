using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Looks for a newer version on GitHub. It only tells; <see cref="Update"/> installs it.
///   "updates.check"   looks now, and answers with an error the user can read when that did not work
/// By itself it looks once a day, says nothing when that fails, and tries again an hour later.
/// </summary>
public class Updates : IService {
    /// <summary>"owner/name" of the repository. While it is private, GitHub answers as if it were not there.</summary>
    const string Repo = "Thomasff/SightPilot";

    static readonly TimeSpan Apart = TimeSpan.FromDays(1), Retry = TimeSpan.FromHours(1);
    public static readonly Version Mine = Plain(typeof(Updates).Assembly.GetName().Version!);

    readonly Hub hub;
    readonly SettingsStore settings;
    readonly string path;
    readonly string address;
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };

    DateTimeOffset? checkedAt;
    (Version Version, string Notes, long? Size)? latest;   // null unless it is newer than this one; the bytes of its installer

    readonly bool installs;

    /// <param name="address">Where to ask instead of GitHub, for tests.</param>
    /// <param name="installs">Whether this program can be replaced, which is only so if it was installed.</param>
    public Updates(Hub hub, SettingsStore settings, string home, string? address = null, bool installs = false) {
        (this.hub, this.settings, this.installs) = (hub, settings, installs);
        path = Path.Combine(home, "updates.json");
        this.address = address ?? $"https://api.github.com/repos/{Repo}/releases/latest";
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SightPilot/" + Mine);   // GitHub refuses those without a name
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        Load();
        _ = hub.Run(Watch);
    }

    public IEnumerable<string> Handles => ["updates."];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    public async Task<JsonNode?> Handle(string type, JsonObject message) {
        if (type != "updates.check") throw new UserError(string.Format(Texts.NoFeature, type));
        await Check();
        return null;
    }

    async Task Watch() {
        while (true) {
            var now = settings.Current;
            // Not before the first-run page is done. A clock set back must not stop it for long.
            bool due = checkedAt is not { } at || (DateTimeOffset.Now - at).Duration() >= Apart;
            if (due && (bool)now["welcomed"]! && (bool)now["updates"]!["auto"]!) {
                try {
                    await Check();
                } catch (UserError) {
                    // Often there is just no network; the page has a button that tells why.
                } catch (Exception e) {
                    hub.Report(e);
                }
            }
            await Task.Delay(Retry);
        }
    }

    /// <summary>Gives what GitHub says of the latest version.</summary>
    async Task<string> Check() {
        string release = await Fetch(address);
        latest = Newer(Read(release));
        checkedAt = DateTimeOffset.Now;
        // What the user asked for is done even if it cannot be kept.
        try {
            Files.Write(path, State().ToJsonString(Hub.Json));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }
        hub.Emit(Event());
        return release;
    }

    public sealed record Found(Version Version, Download.Part File, string Source);

    /// <summary>Looks again, for the files may have been replaced since the last time. Null if there is nothing newer any more.</summary>
    public async Task<Found?> Installer() {
        string release = await Check();
        if (latest is not { } l) return null;
        if (Asset(release) is { Hash: { } hash } a) return new(l.Version, new(a.Name, a.Size, hash), a.Source);
        throw new UserError(Texts.UpdateNotThere);
    }

    /// <summary>The installer among the files of a release. GitHub tells its SHA-256, but not of old ones.</summary>
    static (string Name, long Size, string? Hash, string Source)? Asset(string json) {
        try {
            foreach (var a in JsonNode.Parse(json)!["assets"]!.AsArray()) {
                string name = (string)a!["name"]!, from = (string)a["browser_download_url"]!;
                if (!name.StartsWith("SightPilot-") || !name.EndsWith("-Setup.exe") || Path.GetFileName(name) != name || !from.EndsWith("/" + name)) continue;
                return (name, (long)a["size"]!, (string?)a["digest"] is { } d && d.StartsWith("sha256:") ? d["sha256:".Length..].ToLowerInvariant() : null, from[..^name.Length]);
            }
        } catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NullReferenceException) { }
        return null;
    }

    async Task<string> Fetch(string from) {
        try {
            using var answer = await http.GetAsync(from);
            return answer.StatusCode switch {
                HttpStatusCode.OK => await answer.Content.ReadAsStringAsync(),
                HttpStatusCode.NotFound => throw new UserError(Texts.UpdateNone),
                // Without signing in, everyone behind one address shares a small allowance.
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => throw new UserError(Texts.UpdateLater),
                var code => throw new UserError(string.Format(Texts.UpdateError, (int)code)),
            };
        } catch (OperationCanceledException) {   // the timeout
            throw new UserError(Texts.UpdateSilent);
        } catch (HttpRequestException) {
            throw new UserError(Texts.UpdateUnreached);
        }
    }

    static (Version, string, long?) Read(string json) {
        try {
            var release = JsonNode.Parse(json)!.AsObject();
            string tag = (string)release["tag_name"]!;
            return (Plain(Version.Parse(tag.TrimStart('v', 'V'))), ((string?)release["body"] ?? "").Trim(), Asset(json)?.Size);
        } catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException or NullReferenceException) {
            // A sign-in page of the network answers for every address too.
            throw new UserError(Texts.UpdateNotGitHub);
        }
    }

    static (Version, string, long?)? Newer((Version Version, string, long?) found) => found.Version > Mine ? found : null;

    /// <summary>Three numbers, so that 0.2 and 0.2.0 are the same.</summary>
    public static Version Plain(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>What the last check found. After an update that is no longer news.</summary>
    void Load() {
        try {
            var saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            checkedAt = DateTimeOffset.FromUnixTimeMilliseconds((long)saved["checkedAt"]!);
            if (saved["latest"] is { } l) latest = Newer((Plain(Version.Parse((string)l["version"]!)), (string)l["notes"]!, (long?)l["size"]));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException
            or ArgumentException or OverflowException or NullReferenceException) {
            (checkedAt, latest) = (null, null);   // none yet, or damaged: look again
        }
    }

    JsonObject State() => new() {
        ["checkedAt"] = checkedAt?.ToUnixTimeMilliseconds(),
        ["latest"] = latest is { } l ? new JsonObject { ["version"] = l.Version.ToString(), ["notes"] = l.Notes, ["size"] = l.Size } : null,
    };

    JsonObject Event() {
        var about = State();
        about["version"] = Mine.ToString();
        var windows = Environment.OSVersion.Version;
        about["system"] = $"Windows {(windows.Build >= 22000 ? 11 : 10)} {windows.Build}";
        about["repo"] = Repo;
        about["installs"] = installs;
        return new() { ["type"] = "updates", ["updates"] = about };
    }
}
