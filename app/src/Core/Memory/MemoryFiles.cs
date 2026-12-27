using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>A text file as read. <paramref name="Mark"/> tells whether it is still the same later; "" is a missing file.
/// Line breaks are kept as they are, a byte order mark is left out (writing puts it back).</summary>
public record Source(string Path, string Text, string Mark);

/// <summary>What one file is to become. <paramref name="Mark"/> is the state the change was made from; a null text
/// deletes the file.</summary>
public record Change(string Path, string Mark, string? Text);

/// <summary>A file is no longer what it was when it was read; nothing was written.</summary>
public class ChangedError() : Exception("changed");

/// <summary>The files of the memory folder. Paths are relative to it, written with "/". Every path is checked, because
/// it may come from a page or a model.</summary>
public partial class MemoryFiles(string root) {
    public const string Prefs = "偏好.md", Flows = "flows", Apps = "apps", Proposals = "提案";
    /// <summary>In the folder of an app: notes the model put away, as there were too many. It is only told how many there are.</summary>
    public const string Shelf = "收起";
    public const string Rules = "rules/rules.json", Defaults = "rules/defaults.json", State = "rules/state.json", Words = "rules/words.json";

    static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Device();

    public string Root { get; } = Path.GetFullPath(root);

    /// <summary>Whether this can be the name of one file or folder and nothing else.</summary>
    public static bool IsName(string s) =>
        s.Length is > 0 and <= 120 && s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && s[^1] is not ('.' or ' ') && !Device().IsMatch(s);

    /// <summary>The full path, refusing anything that is not, or leads by a link, outside the memory folder.</summary>
    public string Resolve(string path) {
        string at = Root;
        foreach (string part in path.Replace('\\', '/').Split('/')) {
            if (!IsName(part)) throw Outside();
            at = Path.Combine(at, part);
            if (IsLink(at)) throw Outside();
        }
        return at;
    }

    static UserError Outside() => new(Texts.MemoryOutside);

    static bool IsLink(string full) =>
        (Directory.Exists(full) ? (FileSystemInfo)new DirectoryInfo(full) : new FileInfo(full)).LinkTarget is not null;

    /// <summary>A path a page or a model may read and change: preferences, flows and the apps' memories. Rules and
    /// proposals have their own ways. Returned in the usual spelling.</summary>
    public string Allowed(string? path) {
        string[] parts = (path ?? "").Replace('\\', '/').Split('/');
        bool ok = parts.Length switch {
            1 => Same(parts[0], Prefs),
            2 => Same(parts[0], Flows),
            _ => Same(parts[0], Flows) || Same(parts[0], Apps),
        };
        if (!ok) throw Outside();
        parts[0] = parts.Length == 1 ? Prefs : parts[0].ToLowerInvariant();
        string clean = string.Join('/', parts);
        Resolve(clean);
        return clean;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every file under a folder, sorted. Links are not followed.</summary>
    public List<string> List(string folder) {
        var found = new List<string>();
        void Walk(DirectoryInfo d, string prefix) {
            if (!d.Exists || d.LinkTarget is not null) return;
            foreach (var i in d.EnumerateFileSystemInfos()) {
                if (i is DirectoryInfo sub) Walk(sub, prefix + sub.Name + "/");
                else if (i.LinkTarget is null && i.Extension != ".tmp") found.Add(prefix + i.Name);
            }
        }
        Walk(new(Resolve(folder)), folder + "/");
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    /// <summary>The folders right under apps\, by process name.</summary>
    public IEnumerable<string> AppFolders() {
        var d = new DirectoryInfo(Resolve(Apps));
        return d.Exists ? d.EnumerateDirectories().Where(s => s.LinkTarget is null).Select(s => s.Name) : [];
    }

    /// <summary>The file, with an empty text and mark if there is none.</summary>
    public Source Read(string path) {
        string full = Resolve(path);
        try {
            if (Bytes(full) is not { } bytes) return new(path, "", "");
            string text = Strict.GetString(bytes);
            if (text.Contains('\0')) throw new UserError(Texts.MemoryNotText);
            return new(path, text.TrimStart('\uFEFF'), Mark(bytes));
        } catch (DecoderFallbackException) {
            throw new UserError(Texts.MemoryNotUtf8);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(Texts.MemoryLocked);
        }
    }

    /// <summary>For a file that cannot be read as text but may still be deleted.</summary>
    public string MarkOf(string path) {
        try {
            return Mark(Bytes(Resolve(path)));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return "";
        }
    }

    static byte[]? Bytes(string full) => File.Exists(full) ? File.ReadAllBytes(full) : null;

    static string Mark(byte[]? bytes) => bytes is null ? "" : Convert.ToHexString(SHA256.HashData(bytes), 0, 16);

    /// <summary>Writes all of the changes or none of them. Throws <see cref="ChangedError"/> if any file is no longer
    /// what its change was made from.</summary>
    public void Commit(IReadOnlyCollection<Change> changes) {
        var before = new List<(string Full, byte[]? Old)>();
        try {
            foreach (var c in changes) {
                string full = Resolve(c.Path);
                byte[]? old = Bytes(full);
                if (Mark(old) != c.Mark || old is null && Directory.Exists(full)) throw new ChangedError();
                before.Add((full, old));
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(Texts.MemoryNotSavedLocked);
        }
        int at = 0;
        try {
            foreach (var c in changes) {
                var (full, old) = before[at++];
                if (c.Text is null) File.Delete(full);
                else Files.Write(full, (old.AsSpan().StartsWith("\uFEFF"u8) ? "\uFEFF" : "") + c.Text);
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            foreach (var (full, old) in before.Take(at)) {
                File.Delete(full + ".tmp");
                if (Mark(Bytes(full)) == Mark(old)) continue;
                if (old is null) File.Delete(full);
                else File.WriteAllBytes(full, old);
            }
            throw new UserError(Texts.MemoryNotSavedWrite);
        }
    }

    /// <summary>Text with the line breaks another text uses.</summary>
    public static string Fit(string text, string like) {
        text = text.Replace("\r\n", "\n");
        return like.Contains("\r\n") ? text.Replace("\n", "\r\n") : text;
    }

    /// <summary>A file name made from an entry's first line, not taken yet in that folder.</summary>
    /// <param name="taken">Paths about to be written.</param>
    public string NewName(string folder, string title, string prefix = "", IEnumerable<string>? taken = null) {
        string name = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c));
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > 24) name = name[..(char.IsHighSurrogate(name[23]) ? 23 : 24)];
        name = prefix + name.Trim(' ', '.', '。', '，', '：', '；');
        if (!IsName(name)) name = prefix + "记录";
        for (int i = 1; ; i++) {
            string path = $"{folder}/{name}{(i > 1 ? $"-{i}" : "")}.md";
            if (!Path.Exists(Resolve(path)) && taken?.Contains(path, StringComparer.OrdinalIgnoreCase) is not true) return path;
        }
    }
}
