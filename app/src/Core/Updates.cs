using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Looks for a newer version on GitHub. It only tells; getting and installing it is up to the user.
///   "updates.check"   looks now, and answers with an error the user can read when that did not work
/// By itself it looks once a day, says nothing when that fails, and tries again an hour later.
/// </summary>
public class Updates : IService {
    /// <summary>"owner/name" of the repository. While it is private, GitHub answers as if it were not there.</summary>
    const string Repo = "Thomasff/SightPilot";

    static readonly TimeSpan Apart = TimeSpan.FromDays(1), Retry = TimeSpan.FromHours(1);
    static readonly Version Mine = Plain(typeof(Updates).Assembly.GetName().Version!);

    readonly Hub hub;
    readonly SettingsStore settings;
    readonly string path;
    readonly string address;
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };

    DateTimeOffset? checkedAt;
    (Version Version, string Notes)? latest;   // null unless it is newer than this one

    /// <param name="address">Where to ask instead of GitHub, for tests.</param>
    public Updates(Hub hub, SettingsStore settings, string home, string? address = null) {
        (this.hub, this.settings) = (hub, settings);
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
        if (type != "updates.check") throw new UserError("没有这个功能：" + type);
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

    async Task Check() {
        latest = Newer(Read(await Fetch(address)));
        checkedAt = DateTimeOffset.Now;
        // What the user asked for is done even if it cannot be kept.
        try {
            Files.Write(path, State().ToJsonString(Hub.Json));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }
        hub.Emit(Event());
    }

    async Task<string> Fetch(string from) {
        try {
            using var answer = await http.GetAsync(from);
            return answer.StatusCode switch {
                HttpStatusCode.OK => await answer.Content.ReadAsStringAsync(),
                HttpStatusCode.NotFound => throw new UserError("GitHub 上没有找到已发布的版本。"),
                // Without signing in, everyone behind one address shares a small allowance.
                HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => throw new UserError("GitHub 暂时不让这个网络查询，请过一小时再试。"),
                var code => throw new UserError($"GitHub 出错了（{(int)code}），请稍后再试。"),
            };
        } catch (OperationCanceledException) {   // the timeout
            throw new UserError("GitHub 一直没有回应，请检查网络或代理后再试。");
        } catch (HttpRequestException) {
            throw new UserError("连不上 GitHub，请检查网络或代理后再试。");
        }
    }

    static (Version, string) Read(string json) {
        try {
            var release = JsonNode.Parse(json)!.AsObject();
            string tag = (string)release["tag_name"]!;
            return (Plain(Version.Parse(tag.TrimStart('v', 'V'))), ((string?)release["body"] ?? "").Trim());
        } catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException or OverflowException or NullReferenceException) {
            // A sign-in page of the network answers for every address too.
            throw new UserError("收到的不是版本信息。网络可能要先登录，请检查后再试。");
        }
    }

    static (Version, string)? Newer((Version Version, string) found) => found.Version > Mine ? found : null;

    /// <summary>Three numbers, so that 0.2 and 0.2.0 are the same.</summary>
    static Version Plain(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>What the last check found. After an update that is no longer news.</summary>
    void Load() {
        try {
            var saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            checkedAt = DateTimeOffset.FromUnixTimeMilliseconds((long)saved["checkedAt"]!);
            if (saved["latest"] is { } l) latest = Newer((Plain(Version.Parse((string)l["version"]!)), (string)l["notes"]!));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException
            or ArgumentException or OverflowException or NullReferenceException) {
            (checkedAt, latest) = (null, null);   // none yet, or damaged: look again
        }
    }

    JsonObject State() => new() {
        ["checkedAt"] = checkedAt?.ToUnixTimeMilliseconds(),
        ["latest"] = latest is { } l ? new JsonObject { ["version"] = l.Version.ToString(), ["notes"] = l.Notes } : null,
    };

    JsonObject Event() {
        var about = State();
        about["version"] = Mine.ToString();
        var windows = Environment.OSVersion.Version;
        about["system"] = $"Windows {(windows.Build >= 22000 ? 11 : 10)} {windows.Build}";
        about["repo"] = Repo;
        return new() { ["type"] = "updates", ["updates"] = about };
    }
}
