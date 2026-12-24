using System.Globalization;
using System.Text;

namespace SightPilot.Agent;

/// <summary>
/// Text as Python sees it: lengths and places count characters, not UTF-16 units, and a few more characters are blank or
/// end a line. The limits, cuts and comparisons of the core were all measured that way.
/// </summary>
public static class PyText {
    /// <summary>The characters by number. Half of a surrogate pair by itself stays one.</summary>
    public static int[] Chars(string s) {
        var all = new int[s.Length];
        int n = 0;
        for (int i = 0; i < s.Length; i++)
            all[n++] = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? char.ConvertToUtf32(s[i], s[++i]) : s[i];
        return n == all.Length ? all : all[..n];
    }

    public static int Len(string s) {
        int n = s.Length;
        for (int i = 1; i < s.Length; i++)
            if (char.IsLowSurrogate(s[i]) && char.IsHighSurrogate(s[i - 1])) n--;
        return n;
    }

    /// <summary>s[from:to], negative places counting from the end.</summary>
    public static string Slice(string s, int from, int? to = null) {
        int n = Len(s);
        int a = Math.Clamp(from < 0 ? from + n : from, 0, n), b = to is not int t ? n : Math.Clamp(t < 0 ? t + n : t, 0, n);
        if (a >= b) return "";
        if (n == s.Length) return s[a..b];
        int start = Unit(s, 0, a);
        return s[start..Unit(s, start, b - a)];
    }

    static int Unit(string s, int from, int chars) {
        for (; chars > 0; chars--)
            from += char.IsHighSurrogate(s[from]) && from + 1 < s.Length && char.IsLowSurrogate(s[from + 1]) ? 2 : 1;
        return from;
    }

    /// <summary>The order Python sorts text in.</summary>
    public static int Compare(string a, string b) => Chars(a).AsSpan().SequenceCompareTo(Chars(b));

    /// <summary>s.lower(): .NET leaves İ as it is, and gives Σ the same small letter also at the end of a word.</summary>
    public static string Lower(string s) {
        string low = s.ToLowerInvariant();
        if (!s.AsSpan().ContainsAny('\u0130', '\u03a3')) return low;
        var text = new StringBuilder(low);
        for (int i = 0; i < s.Length; i++)
            if (s[i] == '\u03a3' && Cased(s, i, -1) && !Cased(s, i, 1)) text[i] = '\u03c2';
        return text.Replace("\u0130", "i\u0307").ToString();
    }

    // Each letter with what it is folded to, where that is not its small letter.
    static readonly Dictionary<char, string> Folds = ("\u00b5\u03bc \u00dfss \u0149\u02bcn \u017fs \u01f0j\u030c \u0345\u03b9 \u0390\u03b9\u0308\u0301 \u03b0\u03c5\u0308\u0301 "
        + "\u03c2\u03c3 \u03d0\u03b2 \u03d1\u03b8 \u03d5\u03c6 \u03d6\u03c0 \u03f0\u03ba \u03f1\u03c1 \u03f5\u03b5 \u0587\u0565\u0582 "
        + "\u1c80\u0432 \u1c81\u0434 \u1c82\u043e \u1c83\u0441 \u1c84\u0442 \u1c85\u0442 \u1c86\u044a \u1c87\u0463 \u1c88\ua64b "
        + "\u1e96h\u0331 \u1e97t\u0308 \u1e98w\u030a \u1e99y\u030a \u1e9aa\u02be \u1e9b\u1e61 \u1e9ess \u1f50\u03c5\u0313 "
        + "\u1f52\u03c5\u0313\u0300 \u1f54\u03c5\u0313\u0301 \u1f56\u03c5\u0313\u0342 \u1fb2\u1f70\u03b9 \u1fb3\u03b1\u03b9 "
        + "\u1fb4\u03ac\u03b9 \u1fb6\u03b1\u0342 \u1fb7\u03b1\u0342\u03b9 \u1fbc\u03b1\u03b9 \u1fbe\u03b9 \u1fc2\u1f74\u03b9 "
        + "\u1fc3\u03b7\u03b9 \u1fc4\u03ae\u03b9 \u1fc6\u03b7\u0342 \u1fc7\u03b7\u0342\u03b9 \u1fcc\u03b7\u03b9 "
        + "\u1fd2\u03b9\u0308\u0300 \u1fd3\u03b9\u0308\u0301 \u1fd6\u03b9\u0342 \u1fd7\u03b9\u0308\u0342 \u1fe2\u03c5\u0308\u0300 "
        + "\u1fe3\u03c5\u0308\u0301 \u1fe4\u03c1\u0313 \u1fe6\u03c5\u0342 \u1fe7\u03c5\u0308\u0342 \u1ff2\u1f7c\u03b9 "
        + "\u1ff3\u03c9\u03b9 \u1ff4\u03ce\u03b9 \u1ff6\u03c9\u0342 \u1ff7\u03c9\u0342\u03b9 \u1ffc\u03c9\u03b9 \ufb00ff \ufb01fi "
        + "\ufb02fl \ufb03ffi \ufb04ffl \ufb05st \ufb06st \ufb13\u0574\u0576 \ufb14\u0574\u0565 \ufb15\u0574\u056b \ufb16\u057e\u0576 "
        + "\ufb17\u0574\u056d").Split(' ').ToDictionary(x => x[0], x => x[1..]);

    /// <summary>s.casefold(): for comparing, also ß with ss and the like.</summary>
    public static string CaseFold(string s) {
        var text = new StringBuilder(s.Length);
        foreach (char c in s.ToLowerInvariant())
            _ = c switch {
                >= '\u13f8' and <= '\u13fd' => text.Append((char)(c - 8)),   // Cherokee has its capitals for it
                >= '\uab70' and <= '\uabbf' => text.Append((char)(c - 0xab70 + 0x13a0)),
                >= '\u1f80' and <= '\u1faf' => text.Append((char)((c < '\u1f90' ? 0x1f00 : c < '\u1fa0' ? 0x1f20 : 0x1f60) + (c & 7))).Append('\u03b9'),
                '\u0130' => text.Append("i\u0307"),
                _ => Folds.TryGetValue(c, out string? fold) ? text.Append(fold) : text.Append(c),
            };
        return text.ToString();
    }

    /// <summary>Whether the next letter that counts on this side is one with upper and lower case.</summary>
    static bool Cased(string s, int at, int step) {
        for (int i = at + step; i >= 0 && i < s.Length; i += step) {
            if (step < 0 && i > 0 && char.IsLowSurrogate(s[i])) i--;
            if (!Rune.TryGetRuneAt(s, i, out var c)) return false;
            if (step > 0 && c.Utf16SequenceLength == 2) i++;
            bool skipped = c.Value is '\'' or '.' or ':' or 0xb7 or 0x387 or 0x55f or 0x5f4 or 0x2018 or 0x2019 or 0x2024 or 0x2027 or 0xfe13 or 0xfe52 or 0xfe55 or 0xff07 or 0xff0e or 0xff1a
                || Rune.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format or UnicodeCategory.ModifierLetter or UnicodeCategory.ModifierSymbol;
            if (skipped) continue;
            return Rune.GetUnicodeCategory(c) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter;
        }
        return false;
    }

    public static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\x1c' and <= '\x1f';

    /// <summary>What \w matches there: letters, every kind of number, and the underscore.</summary>
    public static bool IsWord(Rune c) => c.Value == '_' || Rune.IsLetter(c)
        || Rune.GetUnicodeCategory(c) is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;

    /// <summary>re.sub(r"\W", "", s)</summary>
    public static string WordsOnly(string s) {
        var kept = new StringBuilder(s.Length);
        foreach (var c in s.EnumerateRunes())
            if (c != Rune.ReplacementChar && IsWord(c)) kept.Append(c);
        return kept.ToString();
    }

    /// <summary>re.sub(r"\s+", "", s)</summary>
    public static string NoSpaces(string s) => string.Concat(s.Where(c => !IsSpace(c)));

    public static string Strip(string s) => LeftStrip(RightStrip(s));

    public static string LeftStrip(string s) {
        int i = 0;
        while (i < s.Length && IsSpace(s[i])) i++;
        return s[i..];
    }

    public static string RightStrip(string s) {
        int i = s.Length;
        while (i > 0 && IsSpace(s[i - 1])) i--;
        return s[..i];
    }

    /// <summary>s.split()</summary>
    public static List<string> Split(string s) {
        var parts = new List<string>();
        for (int i = 0; i < s.Length;) {
            if (IsSpace(s[i])) {
                i++;
                continue;
            }
            int from = i;
            while (i < s.Length && !IsSpace(s[i])) i++;
            parts.Add(s[from..i]);
        }
        return parts;
    }

    /// <summary>s.splitlines()</summary>
    public static List<string> Lines(string s) {
        var lines = new List<string>();
        int from = 0;
        for (int i = 0; i < s.Length; i++) {
            if (s[i] is not ('\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x85' or '\u2028' or '\u2029')) continue;
            lines.Add(s[from..i]);
            if (s[i] == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
            from = i + 1;
        }
        if (from < s.Length) lines.Add(s[from..]);
        return lines;
    }

    /// <summary>repr(v)</summary>
    public static string Repr(double v) {
        if (double.IsNaN(v)) return "nan";
        if (double.IsInfinity(v)) return v > 0 ? "inf" : "-inf";
        if (v == 0) return double.IsNegative(v) ? "-0.0" : "0.0";
        // The shortest digits that read back the same are the same everywhere; where the exponent starts is not.
        string r = Math.Abs(v).ToString("R", CultureInfo.InvariantCulture);
        int e = r.IndexOf('E');
        string mantissa = e < 0 ? r : r[..e];
        int dot = mantissa.IndexOf('.');
        string digits = mantissa.Replace(".", "");
        int power = (dot < 0 ? mantissa.Length : dot) + (e < 0 ? 0 : int.Parse(r[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
        int zeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits.TrimStart('0').TrimEnd('0');
        power -= zeros;   // the value is 0.digits times ten to this
        string text = power is > 16 or < -3
            ? digits[..1] + (digits.Length > 1 ? "." + digits[1..] : "") + $"e{(power > 0 ? '+' : '-')}{Math.Abs(power - 1):00}"
            : power <= 0 ? "0." + new string('0', -power) + digits
            : power >= digits.Length ? digits + new string('0', power - digits.Length) + ".0"
            : digits[..power] + "." + digits[power..];
        return v < 0 ? "-" + text : text;
    }

    /// <summary>f"{v:.{places}f}": a tie goes to the even digit, where .NET goes away from zero.</summary>
    public static string Fixed(double v, int places) {
        string near = v.ToString("F" + places, CultureInfo.InvariantCulture), all = v.ToString("F" + (places + 30), CultureInfo.InvariantCulture);
        string rest = all[^30..];
        if (rest[0] != '5' || rest.AsSpan(1).ContainsAnyExcept('0')) return near;
        string down = all[..^30].TrimEnd('.');
        return (down[^1] - '0') % 2 == 0 ? down : near;
    }

    /// <summary>round(v, places)</summary>
    public static double Round(double v, int places) => double.IsFinite(v) ? double.Parse(Fixed(v, places), CultureInfo.InvariantCulture) : v;
}
