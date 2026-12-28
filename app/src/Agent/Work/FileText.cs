using System.Runtime.InteropServices;
using System.Security;
using System.Text;

namespace SightPilot.Agent.Work;

/// <summary>Something did not work out; the message is written for the model. A ValueError of the Python core.</summary>
public class ToolError(string message, Exception? why = null) : Exception(message, why);

/// <summary>The file is too big for a backup, so a change could not be taken back.</summary>
public class TooBig(string path, long size) : ToolError(Lang.Of($"{path} 有 {PyText.Fixed(size / (double)(1 << 20), 0)} MB，太大，存不了备份",
    $"{path} is {PyText.Fixed(size / (double)(1 << 20), 0)} MB, too big to back up")) {
    public string Path => path;
    public long Size => size;
}

/// <summary>What Python has as OSError is spread over several types here.</summary>
public static class FileErrors {
    public static bool Any(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException;

    /// <summary>PermissionError: not allowed, or somebody else has the file open.</summary>
    public static bool Denied(Exception e) => e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xffff) is 5 or 32 or 33;

    /// <summary>FileNotFoundError: also without the drive or the share, and with a name that is too long.</summary>
    public static bool Missing(Exception e) => e is IOException && (e.HResult & 0xffff) is 2 or 3 or 15 or 18 or 53 or 67 or 161 or 206;

    /// <summary>In the words Python has for the usual ones.</summary>
    public static string Why(Exception e) =>
        Missing(e) ? "No such file or directory" : Denied(e) ? "Permission denied" : e.Message;
}

/// <summary>Text files: their encodings, line ends and how they are replaced. The helpers of tools.py that others use too.</summary>
public static partial class FileText {
    public const int Big = 50 << 20;          // bytes; larger files are not read as text
    public const int OutChars = 30000;        // command output kept, half from the head and half from the tail
    const int LineChars = 300;                // of a line that is only quoted

    public const string Utf8 = "utf-8", Utf8Bom = "utf-8-sig", Utf16 = "utf-16-le", Utf16Big = "utf-16-be";
    static readonly (string Name, byte[] Bom)[] Boms = [(Utf8Bom, [0xef, 0xbb, 0xbf]), (Utf16, [0xff, 0xfe]), (Utf16Big, [0xfe, 0xff])];

    static FileText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The encoding of this Windows for old text files.</summary>
    public static string Ansi => $"cp{GetACP()}";

    static Encoding Codec(string name) => name switch {
        Utf8 or Utf8Bom => new UTF8Encoding(false, true),
        Utf16 => new UnicodeEncoding(false, false, true),
        Utf16Big => new UnicodeEncoding(true, false, true),
        _ => Encoding.GetEncoding(int.Parse(name[2..]), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
    };

    // Windows also gives a meaning to places of GBK that hold none.
    static bool Unassigned(string name, string text) => name == "cp936" && text.Any(c => c is '\u0080' or '\u20ac' or '\u00ff' or '\uf8f5' or >= '\ue000' and <= '\uf8ff');

    public static (string Text, string Encoding) Decode(byte[] raw) {
        var (name, bom) = Boms.FirstOrDefault(b => raw.AsSpan().StartsWith(b.Bom));
        if (name is null && raw.AsSpan().Contains((byte)0)) throw new ToolError(Lang.Of("不是文本文件", "Not a text file"));
        string text;
        try {
            if (name is not null) {
                text = Codec(name).GetString(raw.AsSpan(bom.Length));
            } else {
                try {
                    (text, name) = (Codec(Utf8).GetString(raw), Utf8);
                } catch (DecoderFallbackException) {
                    name = Ansi;
                    text = Codec(name).GetString(raw);
                    // Saving would change what was not edited.
                    if (Unassigned(name, text) || !Codec(name).GetBytes(text).AsSpan().SequenceEqual(raw)) throw new ToolError(Lang.Of("不是文本文件，或编码认不出来",
                        "Not a text file, or its encoding is not recognized"));
                }
            }
        } catch (Exception e) when (e is DecoderFallbackException or EncoderFallbackException) {
            throw new ToolError(Lang.Of("不是文本文件，或编码认不出来", "Not a text file, or its encoding is not recognized"), e);
        }
        return text.Contains('\0') ? throw new ToolError(Lang.Of("不是文本文件", "Not a text file")) : (text, name);
    }

    /// <summary>The text with \n line ends, and for each of them whether it was \r\n.</summary>
    public static (string Text, List<bool> Ends) Split(string text) =>
        (text.Replace("\r\n", "\n"), [.. text.Split('\n')[..^1].Select(s => s.EndsWith('\r'))]);

    /// <summary>open(path, "rb"): also while somebody else is writing to it.</summary>
    public static FileStream Open(string path) =>
        path == "" ? throw new FileNotFoundException() : path.Contains('\0') ? throw new ToolError("embedded null character")
        : new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    public static byte[] Bytes(string path) {
        using var f = Open(path);
        using var all = new MemoryStream();
        f.CopyTo(all);
        return all.ToArray();
    }

    /// <summary>The text with \n line ends, its encoding, and whether the file used \r\n.</summary>
    public static (string Text, string Encoding, bool Crlf) Load(string path) {
        var (raw, encoding) = Decode(Bytes(path));
        var (text, ends) = Split(raw);
        return (text, encoding, ends.Contains(true));
    }

    /// <summary>A line that is only quoted, around a place in it.</summary>
    public static string Clip(string line, int at = 0) {
        int n = PyText.Len(line);
        if (n <= LineChars) return line;
        int a = Math.Max(0, Math.Min(at - LineChars / 3, n - LineChars));
        return (a > 0 ? "…" : "") + PyText.Slice(line, a, a + LineChars) + (a + LineChars < n ? "…" : "");
    }

    /// <summary>The folder part of a pattern before its first wildcard, used to check the pattern stays in a root.</summary>
    public static string FixedPart(string pattern) {
        var (drive, root, tail) = PyPath.SplitRoot(PyPath.NormPath(pattern));
        string got = drive + root + string.Join('\\', tail.Split('\\').TakeWhile(s => !Wild(s)));
        return got == "" ? "." : got;
    }

    public static bool Wild(string s) => s.AsSpan().ContainsAny('*', '?', '[');

    /// <summary>Replaces or creates a file in one step. fill writes what it is to hold.</summary>
    public static void Put(string path, Action<Stream> fill) {
        bool old = PyPath.Exists(path);
        string tmp = Path.Combine(PyPath.DirName(path), $"~{Path.GetRandomFileName()[..8]}.tmp");   // short, as ReplaceFile takes no long paths
        var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write);
        try {
            using (f) {   // what is still in its buffer may not fit on the disk either
                fill(f);
                f.Flush(true);   // else the name may be there after a power cut and the text not
            }
            // Unlike a rename this keeps who may open the file and its attributes.
            if (!old || !ReplaceFile(path, tmp, null, 0, 0, 0)) File.Move(tmp, path, true);
        } catch {
            if (PyPath.Exists(path) || !old) File.Delete(tmp);   // else it is all that is left of the file
            throw;
        }
    }

    [LibraryImport("kernel32")] private static partial uint GetACP();
    [LibraryImport("kernel32", EntryPoint = "ReplaceFileW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReplaceFile(string path, string with, string? backup, uint flags, nint exclude, nint reserved);
}
