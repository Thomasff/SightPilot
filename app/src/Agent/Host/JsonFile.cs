using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>A JSON file the user may change at any time: parsed again only when it did.</summary>
public sealed class JsonFile(string path, Func<JsonNode?, bool> check) {
    /// <summary>What the file was like when it was last looked at. Known: false matches no file, so that one which could not be
    /// opened is tried again next time. At: null without a file.</summary>
    readonly record struct Mark(bool Known, (long Time, long Size)? At);

    Mark mark;

    public string Path => path;
    /// <summary>null without a file, the last good one while Bad.</summary>
    public JsonNode? Value { get; private set; }
    public bool Bad { get; private set; }
    /// <summary>How often the text was parsed, for the tests.</summary>
    internal int Parsed { get; private set; }
    /// <summary>Puts the new file in place of the old one: os.replace, for tests to have it fail.</summary>
    internal Action<string, string> Replace { get; set; } = (from, to) => File.Move(from, to, true);

    Mark Now() {
        try {
            FileSystemInfo f = new FileInfo(path);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) f = File.ResolveLinkTarget(path, true) ?? f;
            var kind = File.GetAttributes(f.FullName);   // it throws where a link leads nowhere
            return new(true, (f.LastWriteTimeUtc.Ticks, !kind.HasFlag(FileAttributes.Directory) && f is FileInfo file ? file.Length : 0));
        } catch (Exception e) when (FileErrors.Missing(e)) {
            return new(true, null);
        }
    }

    public void Load(bool again = false) {
        Mark now = default;
        try {
            now = Now();
            if (now == mark && now.Known && !again) return;
            JsonNode? value = null;
            if (now.At is not null) {
                Parsed++;
                string text = new UTF8Encoding(false, true).GetString(FileText.Bytes(path));
                value = PyJson.Parse(text.StartsWith('\ufeff') ? text[1..] : text);
                if (!check(value)) throw new JsonException();
            }
            (Value, Bad) = (value, false);
        } catch (Exception e) when (e is JsonException or DecoderFallbackException) {
            Bad = true;
        } catch (Exception e) when (FileErrors.Any(e)) {
            (Bad, now) = (true, default);
        }
        mark = now;
    }

    /// <summary>In one step, so a crash leaves either the old or the new file. FileErrors.Any if it cannot be, or if it changed
    /// since it was loaded; ToolError if it is no text.</summary>
    public void Save(JsonNode value) {
        Directory.CreateDirectory(PyPath.DirName(path));
        string temp = PyPath.SplitExt(path).Root + ".core.tmp";   // the front-end's own is rules.json.tmp
        try {
            string text = PyJson.Write(value, indent: 1);
            try {
                byte[] raw = new UTF8Encoding(false, true).GetBytes(text);
                using var f = File.Create(temp);
                f.Write(raw);
                f.Flush(true);   // as in FileText.Put()
            } catch (EncoderFallbackException e) {   // half a character, as models write now and then; a ValueError there too
                throw new ToolError($"'utf-8' codec can't encode character '\\u{(int)e.CharUnknown:x4}' in position {PyText.Len(text[..e.Index])}: surrogates not allowed", e);
            }
            if (Now() != mark) throw new IOException("changed");
            Replace(temp, path);
        } finally {
            File.Delete(temp);
        }
    }
}
