using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>parse.ps1, kept running. Called on worker threads.</summary>
public sealed class Parser : IDisposable {
    const int ParseMs = 10000;   // the first answer of the parser takes half a second, later ones a millisecond

    readonly object turn = new();
    Process? proc;
    volatile bool closed;

    /// <summary>The process that answers, null while there is none.</summary>
    public Process? Proc => proc;

    /// <summary>Start it before it is needed.</summary>
    public void Warm() => Task.Run(() => {
        try {
            Parse("1");
        } catch (Exception e) when (FileErrors.Any(e)) { }   // told again once a command is there
    });

    /// <summary>The parts of a command, see parse.ps1. IOException if they cannot be had.</summary>
    public JsonObject Parse(string text) {
        lock (turn) {
            for (int i = 0; i < 2; i++) {   // it may have died since
                if (closed) break;
                var p = proc ??= Start();
                using (new Timer(_ => Kill(p), null, ParseMs, Timeout.Infinite))
                    try {
                        p.StandardInput.BaseStream.Write(Encoding.ASCII.GetBytes(PyJson.Write(JsonValue.Create(text), ascii: true) + "\n"));
                        p.StandardInput.BaseStream.Flush();
                        if (PyJson.Parse(p.StandardOutput.ReadLine() ?? "") is JsonObject parts && !parts.ContainsKey("failed")) return parts;
                    } catch (Exception e) when (FileErrors.Any(e) || e is JsonException or ObjectDisposedException) { }
                End();
            }
        }
        throw new IOException("the command parser gave no answer");
    }

    static Process Start() {
        string script = Path.Combine(AppContext.BaseDirectory, "Work", "parse.ps1");
        var how = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script]) {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), CreateNoWindow = true };
        try {
            Process p;
            lock (Child.Starting) p = Process.Start(how)!;
            p.BeginErrorReadLine();   // nobody wants it, but a full pipe would stop it
            return p;
        } catch (Win32Exception e) {
            throw new IOException(e.Message, e);
        }
    }

    static void Kill(Process p) {
        try {
            p.Kill();
        } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }   // it has ended
    }

    /// <summary>For good. A call under way fails at once, and lets go of the process itself.</summary>
    public void Close() {
        closed = true;
        if (proc is { } p) Kill(p);
        lock (turn) End();
    }

    void End() {
        if (Interlocked.Exchange(ref proc, null) is not { } p) return;
        Kill(p);
        p.StandardInput.BaseStream.Dispose();
        p.StandardOutput.Dispose();
        p.WaitForExit();
        p.Dispose();
    }

    public void Dispose() => Close();
}

/// <summary>What was found out about a command.</summary>
public sealed class Look {
    /// <summary>It cannot be run at all.</summary>
    public string Error = "";
    /// <summary>A key of Commands.Why.</summary>
    public string? Danger;
    /// <summary>It changes nothing.</summary>
    public bool Reads;
    /// <summary>What it reads lies in the trusted folders and holds no secrets as far as can be told.</summary>
    public bool Inside;
    /// <summary>Where its relative paths start, null if unknown.</summary>
    public string? Cwd;
    /// <summary>That is only what it looks like, or the folder is not there: then going to it fails, and the rest runs where it was.</summary>
    public bool Astray;
    /// <summary>What it runs, for finding its scripts.</summary>
    public List<Command> Commands = [];
    /// <summary>What its words do not show, for the reviewer: where links lead, and what git would run.</summary>
    public List<string> Notes = [];
    /// <summary>Whether it gets something from the web, or decodes it.</summary>
    public bool Fetches;
    /// <summary>What it writes into files.</summary>
    public List<Put> Puts = [];
    /// <summary>Before a script runs there are commands of which it is not known what they write.</summary>
    public bool Loose;
    /// <summary>What else it names that it may write to.</summary>
    public List<string> Named = [];
}

/// <param name="Path">Where to, see Commands.Same; null if only known when it runs.</param>
/// <param name="Text">null if only known when it runs.</param>
public sealed record Put(string? Path, string? Text);

/// <param name="Name">Without its alias, folder and .exe.</param>
/// <param name="Plain">Called by a bare name, as opposed to a path, &amp; or .</param>
/// <param name="Before">The names before it in the pipeline, "" for what is no command.</param>
/// <param name="Said">The name as written, if it is known.</param>
public sealed record Command(string Name, List<Arg> Args, bool Plain, List<string> Before, string Said = "") {
    /// <summary>Its arguments as a program sees them, null where that is only known when it runs.</summary>
    public List<string?> Words { get; } = [.. Args.SelectMany(a => a.P is not null ? [a.Raw] : a.Values is { Count: > 0 } v ? v : (IEnumerable<string?>)[null])];
}

/// <param name="P">A parameter's name, or null.</param>
/// <param name="Values">Texts, or null if only known when it runs.</param>
/// <param name="Kind">As parse.ps1 says it.</param>
public sealed record Arg(string? P, List<string>? Values, string Raw, string Kind = "");

/// <summary>Reads the parser's answer as strictly as Python does: a missing or different part is an error, never a no.</summary>
static class Parts {
    public static JsonNode? Part(this JsonNode? of, string key) =>
        of is not JsonObject o ? throw new InvalidCastException($"no parts to look up {key} in") : o.TryGetPropertyValue(key, out var v) ? v : throw new KeyNotFoundException(key);

    public static string Text(this JsonNode? v) => v is JsonValue && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw new InvalidCastException("not a text");

    public static IEnumerable<JsonNode?> All(this JsonNode? of, string key) => of.Part(key) as JsonArray ?? throw new InvalidCastException(key + " is no list");

    public static IEnumerable<string> Texts(this JsonNode? of, string key) => of.All(key).Select(Text);

    /// <summary>A part that may be missing.</summary>
    public static JsonNode? Get(this JsonNode? of, string key) => of is JsonObject o ? o[key] : throw new InvalidCastException($"no parts to look up {key} in");

    public static bool Holds(this JsonNode? of, string key) => of is JsonObject o ? o.ContainsKey(key) : throw new InvalidCastException($"no parts to look up {key} in");

    /// <summary>bool(v)</summary>
    public static bool True(this JsonNode? v) => v switch {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => v.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.String => v.GetValue<string>() != "", _ => throw new InvalidCastException("not a yes or no") },
    };
}

/// <summary>Regular expressions that match what they match in Python.</summary>
static class PyRegex {
    // Small letters that Python takes for the same when case is ignored, though each has its own capital or none.
    internal static readonly string[] Alike = ["i\u0131", "s\u017f", "\u00b5\u03bc", "\u0345\u03b9\u1fbe", "\u0390\u1fd3", "\u03b0\u1fe3", "\u03b2\u03d0", "\u03b5\u03f5", "\u03b8\u03d1", "\u03ba\u03f0", "\u03c0\u03d6",
        "\u03c1\u03f1", "\u03c2\u03c3", "\u03c6\u03d5", "\u0432\u1c80", "\u0434\u1c81", "\u043e\u1c82", "\u0441\u1c83", "\u0442\u1c84\u1c85", "\u044a\u1c86", "\u0463\u1c87", "\u1c88\ua64b", "\u1e61\u1e9b", "\ufb05\ufb06"];

    /// <summary>Gives \w, \s and \S their Python meaning. \w needs a text that went through Flat; \b is not handled.</summary>
    /// <param name="anyCase">re.I, for patterns whose letters are all ASCII and outside of [ ].</param>
    public static Regex Make(string pattern, bool anyCase = false, RegexOptions options = RegexOptions.None) {
        var p = new StringBuilder();
        bool within = false;
        for (int i = 0; i < pattern.Length; i++) {
            char c = pattern[i];
            if (c == '\\') {
                c = pattern[++i];
                p.Append(c switch {
                    'w' => within ? @"\p{L}\p{N}_" : @"[\p{L}\p{N}_]",
                    's' => within ? @"\s\x1c-\x1f" : @"[\s\x1c-\x1f]",
                    'S' when !within => @"[^\s\x1c-\x1f]",
                    'b' or 'W' or 'S' => throw new ArgumentException(pattern),
                    _ => "\\" + c,
                });
                continue;
            }
            if (c == '[') within = true;
            if (c == ']') within = false;
            if (!anyCase || within || !char.IsAsciiLetter(c)) p.Append(c);
            else p.Append('[').Append(char.ToLowerInvariant(c)).Append(char.ToUpperInvariant(c)).Append(char.ToLowerInvariant(c) switch { 'i' => "\u0130\u0131", 's' => "\u017f", 'k' => "\u212a", _ => "" }).Append(']');
        }
        return new Regex(p.ToString(), options | RegexOptions.CultureInvariant);
    }

    /// <summary>The text with each letter or number beyond 16 bits as two plain ones, for \w; all places stay the same.</summary>
    public static string Flat(string s) {
        if (!s.Any(char.IsHighSurrogate)) return s;
        var flat = s.ToCharArray();
        for (int i = 0; i < s.Length; i++)
            if (Rune.TryGetRuneAt(s, i, out var c) && c.Utf16SequenceLength == 2) {
                if (PyText.IsWord(c)) flat[i] = flat[i + 1] = '一';
                i++;
            }
        return new string(flat);
    }

    /// <summary>re.findall for a pattern with one group, or with none.</summary>
    public static List<string> FindAll(this Regex r, string s) =>
        [.. r.Matches(Flat(s)).Select(m => m.Groups[^1]).Select(g => s.Substring(g.Index, g.Length))];

    static int Small(int c) => c is >= 0xd800 and < 0xe000 ? c : PyText.Chars(PyText.Lower(char.ConvertFromUtf32(c)))[0];

    static bool Same(int a, int b) {
        (a, b) = (Small(a), Small(b));
        return a == b || Alike.Any(x => x.Contains((char)a) && x.Contains((char)b) && a < 0x10000 && b < 0x10000);
    }

    /// <summary>Puts a value in the place of $name and ${name}, in any case: re.sub(r"\$(\{name\}|name(?!\w))", value, text, flags=re.I)</summary>
    public static string Fill(string text, string name, string value) {
        int[] all = PyText.Chars(text), n = PyText.Chars(name);
        bool Is(int at) => at + n.Length <= all.Length && !n.Where((c, i) => !Same(c, all[at + i])).Any();
        var made = new StringBuilder();
        for (int i = 0; i < all.Length; i++) {
            int end = -1;
            if (all[i] == '$') {
                int plain = i + 1 + n.Length;
                if (i + 1 < all.Length && all[i + 1] == '{' && Is(i + 2) && plain + 1 < all.Length && all[plain + 1] == '}') end = plain + 2;
                else if (Is(i + 1) && (plain == all.Length || !Rune.TryCreate(all[plain], out var next) || !PyText.IsWord(next))) end = plain;
            }
            if (end >= 0) {
                made.Append(value);
                i = end - 1;
            } else if (all[i] < 0x10000) {
                made.Append((char)all[i]);
            } else {
                made.Append(char.ConvertFromUtf32(all[i]));
            }
        }
        return made.ToString();
    }
}
