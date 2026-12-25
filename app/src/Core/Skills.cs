using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SightPilot.Core;

/// <summary>
/// The skills, for the user to look through, switch and delete: folders with a SKILL.md, in skills\ of the data folder
/// and, shared with other assistants, in ~\.agents\skills. experiments/tools/skills.py lists the same ones for the model.
/// Which are off, and the originals the preinstalled ones came from, is kept in skills.json, written here only.
/// </summary>
public partial class Skills : IService {
    /// <summary>Tests leave the user's recycle bin alone: a folder to use in its place, or one that is not there for none.</summary>
    static readonly string? TestBin = Environment.GetEnvironmentVariable("SIGHTPILOT_BIN");

    readonly Hub hub;
    readonly string fixtures, folder, shared, state, temp;
    readonly Dictionary<string, string> shipped = new(StringComparer.OrdinalIgnoreCase);     // name -> folder of the original
    readonly Dictionary<string, string> installed = new(StringComparer.OrdinalIgnoreCase);   // name -> hash of the original
    readonly HashSet<string> off = new(StringComparer.OrdinalIgnoreCase);

    record Skill(string Name, string Folder, bool Shared);

    /// <param name="fixtures">Has the skills that come with the app in skills\, and the English ones in en\skills\, by the same names.</param>
    public Skills(Hub hub, string home, string fixtures) {
        (this.hub, this.fixtures) = (hub, fixtures);
        folder = Path.Combine(home, "skills");
        state = Path.Combine(home, "skills.json");
        temp = Path.Combine(home, "skills.tmp");
        // Where Python's expanduser looks, too.
        shared = Path.Combine(Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agents", "skills");
        try {
            var known = File.Exists(state) ? JsonNode.Parse(File.ReadAllText(state)) as JsonObject : null;
            foreach (var name in known?["off"] as JsonArray ?? []) off.Add((string?)name ?? "");
            foreach (var (name, hash) in known?["installed"] as JsonObject ?? []) installed[name] = (string?)hash ?? "";
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
            hub.Report(e);   // all are on then, and those the user changed count as their own
        }
        Install();
    }

    public IEnumerable<string> Handles => ["skills."];

    public Task<JsonNode?> Handle(string type, JsonObject message) => Task.FromResult<JsonNode?>(type switch {
        "skills.list" => List(),
        "skills.set" => Set(Named(message), (bool)message["on"]!),
        "skills.delete" => Delete(Named(message), (bool?)message["forever"] ?? false),
        "skills.restore" => Restore((string?)message["name"], (bool?)message["forever"] ?? false),
        "skills.open" => Open(),
        _ => throw new UserError(string.Format(Texts.NoFeature, type)),
    });

    // ---------- what there is ----------

    /// <summary>A skill is called by its folder, which the format wants to be its name. Links are left out, as they would
    /// open to the model what lies elsewhere.</summary>
    static List<Skill> In(string place, bool shared) {
        try {
            return !Directory.Exists(place) ? [] : [.. new DirectoryInfo(place).EnumerateDirectories()
                .Where(d => d.LinkTarget is null && new FileInfo(Path.Combine(d.FullName, "SKILL.md")) is { Exists: true, LinkTarget: null })
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => new Skill(d.Name, d.FullName, shared))];
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return [];
        }
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Those in use. The user's own win over shared ones of the same name.</summary>
    List<Skill> All() {
        var own = In(folder, false);
        return [.. own, .. In(shared, true).Where(s => !own.Any(o => Same(o.Name, s.Name)))];
    }

    /// <summary>Preinstalled ones the user deleted.</summary>
    IEnumerable<string> Missing() {
        var own = In(folder, false);
        return shipped.Keys.Where(n => !own.Any(o => Same(o.Name, n))).Order();
    }

    JsonArray List() => new([
        .. All().Select(s => {
            bool ours = !s.Shared && shipped.ContainsKey(s.Name) && installed.ContainsKey(s.Name);
            return Row(s.Name, s.Folder, s.Shared ? "shared" : ours ? "preinstalled" : "user", ours && Hash(s.Folder) != Hash(shipped[s.Name]), false);
        }),
        .. Missing().Select(n => Row(n, shipped[n], "preinstalled", false, true)),
    ]);

    JsonNode Row(string name, string at, string source, bool changed, bool missing) => new JsonObject {
        ["name"] = name, ["description"] = Description(at), ["source"] = source, ["on"] = !off.Contains(name), ["changed"] = changed, ["missing"] = missing,
    };

    [GeneratedRegex(@"\A\uFEFF?---[ \t]*\n(.*?\n)?---[ \t]*(\n|\z)", RegexOptions.Singleline)]
    private static partial Regex Head();

    [GeneratedRegex(@"^description:[ \t]*(.*(?:\n(?:[ \t]+.*|[ \t]*(?=\n)))*)", RegexOptions.Multiline)]
    private static partial Regex About();

    [GeneratedRegex(@"\A[|>][+\-\d]*[ \t]*(#.*)?(?=\n|\z)")]
    private static partial Regex BlockSign();

    /// <summary>The one field that is needed, on one line; skills.py does the same.</summary>
    static string Description(string at) {
        string text;
        try {
            text = File.ReadAllText(Path.Combine(at, "SKILL.md")).Replace("\r\n", "\n");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return "";
        }
        text = BlockSign().Replace(About().Match(Head().Match(text).Groups[1].Value).Groups[1].Value, "");
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length < 2 || text[0] != text[^1] ? text
            : text[0] == '"' ? Regex.Replace(text[1..^1], @"\\([""\\])", "$1")
            : text[0] == '\'' ? text[1..^1].Replace("''", "'") : text;
    }

    /// <summary>Of all that lies in a folder; "" if it cannot be read, which is like no other.</summary>
    static string Hash(string at) {
        try {
            using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (string f in FilesIn(at).OrderBy(f => f.ToLowerInvariant(), StringComparer.Ordinal)) {
                byte[] bytes = File.ReadAllBytes(f);
                all.AppendData(Encoding.UTF8.GetBytes($"{Path.GetRelativePath(at, f).ToLowerInvariant()}\n{bytes.Length}\n"));
                all.AppendData(bytes);
            }
            return Convert.ToHexString(all.GetHashAndReset(), 0, 16);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return "";
        }
    }

    static string[] FilesIn(string at) =>
        Directory.GetFiles(at, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });

    // ---------- the preinstalled ones ----------

    /// <summary>Adds what was never installed and updates what the user did not touch. What they edited or deleted stays
    /// that way.</summary>
    void Install() {
        // One that is missing in English is there in Chinese.
        foreach (string originals in Language.Now == Language.English ? (string[])["skills", @"en\skills"] : ["skills"])
            foreach (var s in In(Path.Combine(fixtures, originals), false)) shipped[s.Name] = s.Folder;
        bool changed = false;
        foreach (var (name, original) in shipped) {
            string to = Path.Combine(folder, name), hash = Hash(original);
            string? was = installed.GetValueOrDefault(name), now = Path.Exists(to) ? Hash(to) : null;
            bool put = now is null ? was is null : now == was && now != hash;   // never installed, or untouched and out of date
            if (hash == "" || !put && now != hash) continue;                    // deleted, edited, or the user's own of that name
            try {
                if (put) Put(name);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                hub.Report(e);   // the next start tries again
                continue;
            }
            installed[name] = hash;
            changed |= was != hash;
        }
        try {
            if (changed) Save();
        } catch (UserError e) {
            hub.Report(e);
        }
    }

    /// <summary>After the language changed: those the user did not touch are put there in it.</summary>
    public void Reword() {
        Install();
        Tell();
    }

    /// <summary>Puts an original in place of whatever is there, all of it or nothing.</summary>
    void Put(string name) {
        string to = Path.Combine(folder, name), fresh = Path.Combine(temp, "new"), old = Path.Combine(temp, "old");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        foreach (string f in FilesIn(shipped[name])) {
            string copy = Path.Combine(fresh, Path.GetRelativePath(shipped[name], f));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllBytes(copy, File.ReadAllBytes(f));   // without its attributes: it may be read-only
        }
        Directory.CreateDirectory(folder);
        bool replaces = Directory.Exists(to);
        if (replaces) Directory.Move(to, old);
        try {
            Directory.Move(fresh, to);
        } catch {
            if (replaces) Directory.Move(old, to);
            throw;
        }
        try {
            Directory.Delete(temp, true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // The next time.
        }
    }

    // ---------- what the user does ----------

    static string Named(JsonObject message) => (string?)message["name"] ?? throw new UserError(Texts.SkillWhich);

    // Only names that were listed: they come from a page and lead to a folder.
    Skill Find(string name) => All().FirstOrDefault(s => Same(s.Name, name)) ?? throw new UserError(string.Format(Texts.SkillNone, name));

    JsonNode? Set(string name, bool on) {
        name = Find(name).Name;
        if (on ? off.Remove(name) : off.Add(name)) {
            try {
                Save();
            } catch {
                if (on) off.Add(name);
                else off.Remove(name);
                throw;
            }
        }
        return Tell();
    }

    /// <summary>{done: false} and nothing changed if it would be gone for good: then the user is asked, and it comes again with "forever".</summary>
    JsonNode Delete(string name, bool forever) {
        var s = Find(name);
        if (s.Shared) throw new UserError(Texts.SkillShared);
        if (!Remove(s.Folder, forever)) return new JsonObject { ["done"] = false };
        // Another one of this name, or this one put back, starts out switched on.
        if (off.Remove(s.Name)) Save();
        Tell();
        return new JsonObject { ["done"] = true };
    }

    /// <summary>One of them as it came, or without a name all that were deleted. Answers like <see cref="Delete"/>.</summary>
    JsonNode Restore(string? name, bool forever) {
        if (name is not null && !shipped.ContainsKey(name)) throw new UserError(string.Format(Texts.SkillNotOurs, name));
        bool done = true, any = false;
        try {
            foreach (string n in name is null ? Missing().ToList() : [name]) {
                string to = Path.Combine(folder, n);
                if (Path.Exists(to) && !Remove(to, forever)) {
                    done = false;
                    continue;
                }
                Put(n);
                installed[n] = Hash(shipped[n]);
                any = true;
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(string.Format(Texts.SkillNotRestored, e.Message));
        }
        if (any) {
            Save();
            Tell();
        }
        return new JsonObject { ["done"] = done };
    }

    JsonNode? Open() {
        try {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { folder } })?.Dispose();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            throw new UserError(string.Format(Texts.SkillNoFolder, e.Message));
        }
        return null;
    }

    JsonNode? Tell() {
        hub.Emit(new() { ["type"] = "skills" });
        return null;
    }

    void Save() {
        var all = new JsonObject {
            ["off"] = new JsonArray([.. off.Order().Select(n => (JsonNode)n)]),
            ["installed"] = new JsonObject(installed.OrderBy(x => x.Key).Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value))),
        };
        try {
            Files.Write(state, all.ToJsonString(new(Hub.Json) { WriteIndented = true }));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(string.Format(Texts.SkillNotSaved, e.Message));
        }
    }

    // ---------- the recycle bin ----------

    /// <summary>Moves a folder to the recycle bin. False and nothing done where there is none, unless it may go for good.</summary>
    static bool Remove(string path, bool forever) {
        try {
            if (TestBin is null ? HasBin(path) : Directory.Exists(TestBin)) {
                if (TestBin is not null) {
                    Directory.Move(path, Path.Combine(TestBin, Path.GetFileName(path)));
                } else {
                    // To the bin, without questions, progress or error windows. The list of paths ends with a second null.
                    var what = new FileOperation { Do = 3, From = path + "\0", Flags = 0x40 | 0x10 | 0x4 | 0x400 };
                    if (SHFileOperation(ref what) != 0 || what.Aborted || Path.Exists(path)) throw new IOException();
                }
                return true;
            }
            if (forever) Directory.Delete(path, true);
            return forever;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(Texts.SkillNotDeleted);
        }
    }

    /// <summary>Without one Windows would delete for good, and not say so.</summary>
    static bool HasBin(string path) {
        string root = Path.GetPathRoot(path)!;
        var name = new StringBuilder(64);
        if (root.StartsWith(@"\\") || new DriveInfo(root).DriveType != DriveType.Fixed || !GetVolumeNameForVolumeMountPoint(root, name, name.Capacity)) return false;
        const string Settings = @"\Software\Microsoft\Windows\CurrentVersion\";
        string volume = Regex.Match(name.ToString(), @"\{.*\}").Value;
        return Registry.GetValue($@"HKEY_CURRENT_USER{Settings}Explorer\BitBucket\Volume\{volume}", "NukeOnDelete", 0) is not 1
            && Registry.GetValue($@"HKEY_CURRENT_USER{Settings}Policies\Explorer", "NoRecycleFiles", 0) is not 1
            && Registry.GetValue($@"HKEY_LOCAL_MACHINE{Settings}Policies\Explorer", "NoRecycleFiles", 0) is not 1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOperation {
        public nint Window;
        public uint Do;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint Names;
        public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref FileOperation what);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder name, int length);
}
