// Based on Lib/ntpath.py of CPython 3.12.
// Copyright (c) 2001-2023 Python Software Foundation; All Rights Reserved. License: ../LICENSE-Python.txt
// Changed: written anew in C#, only the functions used here, with calls to Windows of its own.

using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SightPilot.Agent.Work;

/// <summary>Paths as Python's ntpath and os.path treat them. What may be touched was decided on these, so they are not
/// replaced by System.IO.Path, which differs in places.</summary>
public static partial class PyPath {
    const string Long = @"\\?\", LongUnc = @"\\?\UNC\";

    public static (string Drive, string Root, string Tail) SplitRoot(string p) {
        string n = p.Replace('/', '\\');
        if (n.StartsWith(@"\\", StringComparison.Ordinal)) {
            int start = n.Length >= 8 && n[..8].Equals(LongUnc, StringComparison.OrdinalIgnoreCase) ? 8 : 2;
            int one = n.IndexOf('\\', start);
            int two = one < 0 ? -1 : n.IndexOf('\\', one + 1);
            return two < 0 ? (p, "", "") : (p[..two], p[two..(two + 1)], p[(two + 1)..]);
        }
        if (n.StartsWith('\\')) return ("", p[..1], p[1..]);
        int at = AfterDrive(n);
        if (at == 0) return ("", "", p);
        return n.Length > at && n[at] == '\\' ? (p[..at], p[at..(at + 1)], p[(at + 1)..]) : (p[..at], "", p[at..]);
    }

    /// <summary>Where a drive with its colon ends, 0 without one. Any character does for the letter, also one of two units.</summary>
    static int AfterDrive(string n) {
        int colon = n.Length > 2 && char.IsSurrogatePair(n[0], n[1]) ? 2 : 1;
        return n.Length > colon && n[colon] == ':' ? colon + 1 : 0;
    }

    public static string Join(string path, params ReadOnlySpan<string> more) {
        var (drive, root, tail) = SplitRoot(path);
        foreach (string p in more) {
            var (d, r, t) = SplitRoot(p);
            if (r != "") {
                if (d != "" || drive == "") drive = d;
                (root, tail) = (r, t);
                continue;
            }
            if (d != "" && d != drive) {
                bool same = PyText.Lower(d) == PyText.Lower(drive);
                drive = d;
                if (!same) {
                    (root, tail) = (r, t);
                    continue;
                }
            }
            if (tail != "" && tail[^1] is not ('\\' or '/')) tail += '\\';
            tail += t;
        }
        return tail != "" && root == "" && drive != "" && drive[^1] is not (':' or '\\' or '/') ? drive + '\\' + tail : drive + root + tail;
    }

    public static (string Head, string Tail) Split(string p) {
        var (drive, root, tail) = SplitRoot(p);
        int i = tail.LastIndexOfAny(['\\', '/']) + 1;
        return (drive + root + tail[..i].TrimEnd('\\', '/'), tail[i..]);
    }

    public static string DirName(string p) => Split(p).Head;
    public static string BaseName(string p) => Split(p).Tail;

    public static (string Root, string Ext) SplitExt(string p) {
        int dot = p.LastIndexOf('.'), name = p.LastIndexOfAny(['\\', '/']) + 1;
        for (int i = name; i < dot; i++)
            if (p[i] != '.') return (p[..dot], p[dot..]);
        return (p, "");
    }

    public static string NormPath(string p) {
        var (drive, root, tail) = SplitRoot(p.Replace('/', '\\'));
        var kept = new List<string>();
        foreach (string s in tail.Split('\\')) {
            if (s is "" or ".") continue;
            if (s != ".." || kept.Count == 0 && root == "" || kept.Count > 0 && kept[^1] == "..") kept.Add(s);
            else if (kept.Count > 0) kept.RemoveAt(kept.Count - 1);
        }
        return drive + root == "" && kept.Count == 0 ? "." : drive + root + string.Join('\\', kept);
    }

    public static bool IsAbs(string p) {
        string n = p.Replace('/', '\\');
        return n.StartsWith('\\') || AfterDrive(n) is > 0 and var at && n.Length > at && n[at] == '\\';
    }

    /// <summary>In lower case and with backslashes: two paths that are the same this way name the same file.</summary>
    public static string NormCase(string p) {
        if (p == "") return p;
        p = p.Replace('/', '\\');
        var low = new char[p.Length];
        int n = LCMapStringEx("", 0x100, p, p.Length, low, low.Length, 0, 0, 0);   // LCMAP_LOWERCASE
        return n == 0 ? throw new Win32Exception() : new string(low, 0, n);
    }

    public static string AbsPath(string p) {
        p = NormPath(p);
        if (p.Contains('\0')) return NormPath(Join(Environment.CurrentDirectory, p));
        var full = new char[Math.Max(260, p.Length + 260)];
        uint n = GetFullPathName(p, (uint)full.Length, full, 0);
        if (n > full.Length) n = GetFullPathName(p, n, full = new char[n], 0);
        return n == 0 ? NormPath(Join(Environment.CurrentDirectory, p)) : new string(full, 0, (int)n);
    }

    /// <summary>Where a path really leads, links followed, with upper and lower case as on the disk. What is not there
    /// stays as it was written.</summary>
    public static string RealPath(string path) {
        path = NormPath(path);
        if (NormCase(path) == "nul") return @"\\.\NUL";
        bool given = path.StartsWith(Long, StringComparison.Ordinal);
        if (!given && !IsAbs(path)) path = Join(Environment.CurrentDirectory, path);
        if (path.Contains('\0')) return NormPath(path);
        string real = Final(path, out int error) ?? AsFarAsThere(path);
        if (given || !real.StartsWith(Long, StringComparison.Ordinal)) return real;
        string plain = real.StartsWith(LongUnc, StringComparison.Ordinal) ? @"\\" + real[LongUnc.Length..] : real[Long.Length..];
        string? again = Final(plain, out int other);
        return again == real || again is null && other == error ? plain : real;
    }

    /// <summary>Whether what a path leads to is there. System.IO also says yes to a link that leads nowhere.</summary>
    public static bool Exists(string p) => Path.Exists(Followed(p));
    public static bool IsFile(string p) => File.Exists(Followed(p));
    public static bool IsDir(string p) => Directory.Exists(Followed(p));

    static string? Followed(string p) {
        try {
            if (!File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) return p;
        } catch (Exception e) when (FileErrors.Any(e) || e is ArgumentException) {
            return null;
        }
        // What cannot be opened is not there for Python either, unless it is no link but only stored in a way that nobody here can read.
        return Final(p, out int error) ?? (error == 1920 && !IsLink(p) ? p : null);   // ERROR_CANT_ACCESS_FILE
    }

    /// <summary>Whether a reparse point stands for another file (IsReparseTagNameSurrogate).</summary>
    internal static bool IsLink(string p) {
        nint h = CreateFile(p, 0x80, 0, 0, 3, 0x02200000, 0);   // the reparse point itself
        if (h == -1) return true;
        try {
            return !GetFileInformationByHandleEx(h, 9, out long info, 8) || (info >> 32 & 0x20000000) != 0;   // FileAttributeTagInfo: the attributes, then the tag
        } finally {
            CloseHandle(h);
        }
    }

    /// <summary>os.path.islink: a junction is none.</summary>
    public static bool IsSymlink(string p) {
        nint h = CreateFile(p, 0x80, 0, 0, 3, 0x02200000, 0);   // the reparse point itself
        if (h == -1) return false;
        try {
            return GetFileInformationByHandleEx(h, 9, out long info, 8) && (uint)(info >> 32) == 0xA000000C;   // IO_REPARSE_TAG_SYMLINK
        } finally {
            CloseHandle(h);
        }
    }

    /// <summary>pathlib's exists(): the error where Exists only says no because it could not look.</summary>
    public static bool ExistsOrThrow(string p) {
        if (Exists(p)) return true;
        if (Final(p, out int error) is not null || error is 2 or 3 or 15 or 18 or 21 or 53 or 67 or 123 or 161 or 206 or 267 or 1921) return false;
        throw new IOException(new Win32Exception(error).Message.TrimEnd('.', ' '));
    }

    static string AsFarAsThere(string path) {
        string tail = "";
        while (path != "") {
            if (Final(path, out _) is { } real) return tail == "" ? real : Join(real, tail);
            if (Follow(path) is { } to && to != path) return tail == "" ? to : Join(to, tail);
            var (head, name) = Split(path);
            if (head != "" && name == "") return head + tail;
            tail = tail == "" ? name : Join(name, tail);
            path = head;
        }
        return tail;
    }

    /// <summary>A link followed by hand, for one that leads nowhere or in a circle.</summary>
    static string? Follow(string path) {
        var seen = new HashSet<string>();
        while (seen.Add(NormCase(path))) {
            try {
                if (new FileInfo(path).LinkTarget is not { } to) break;
                path = IsAbs(to) ? to : NormPath(Join(DirName(path), to));
            } catch (Exception e) when (FileErrors.Any(e)) {
                break;
            }
        }
        return path;
    }

    static string? Final(string path, out int error) {
        nint h = CreateFile(path, 0, 0, 0, 3, 0x02000000, 0);   // OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS
        if (h == -1) {
            error = Marshal.GetLastPInvokeError();
            return null;
        }
        try {
            var name = new char[1024];
            uint n = GetFinalPathNameByHandle(h, name, (uint)name.Length, 0);
            if (n > name.Length) n = GetFinalPathNameByHandle(h, name = new char[n], n, 0);
            error = n == 0 ? Marshal.GetLastPInvokeError() : 0;
            return n == 0 ? null : new string(name, 0, (int)n);
        } finally {
            CloseHandle(h);
        }
    }

    /// <summary>The longest path all of them lie in; null on different drives or if only some are absolute.</summary>
    public static string? CommonPath(params ReadOnlySpan<string> paths) {
        if (paths.IsEmpty) return null;
        var all = new List<(string Drive, string Root, string Tail)>();
        foreach (string p in paths) all.Add(SplitRoot(p.Replace('/', '\\')));
        if (all.Any(a => PyText.Lower(a.Drive) != PyText.Lower(all[0].Drive) || a.Root != all[0].Root)) return null;
        var first = SplitRoot(paths[0].Replace('/', '\\'));
        var parts = all.Select(a => a.Tail.Split('\\').Where(s => s is not ("" or ".")).ToArray()).ToArray();
        int n = 0;
        while (parts.All(p => n < p.Length && PyText.Lower(p[n]) == PyText.Lower(parts[0][n]))) n++;
        return first.Drive + first.Root + string.Join('\\', parts[0][..n]);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int LCMapStringEx(string locale, uint flags, string from, int length, [Out] char[] to, int room, nint version, nint reserved, nint sort);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "GetFullPathNameW")]
    static extern uint GetFullPathName(string path, uint room, [Out] char[] full, nint part);
    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFile(string path, uint access, uint share, nint security, uint how, uint flags, nint template);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(nint h, [Out] char[] name, uint room, uint flags);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(nint h, int what, out long info, uint size);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);
}
