// Based on Lib/re/_parser.py of CPython 3.12, the Secret Labs' Regular Expression Engine.
// Copyright (c) 1998-2001 by Secret Labs AB. All rights reserved. Redistributed under CNRI's Python 1.6 license.
// Copyright (c) 2001-2023 Python Software Foundation; All Rights Reserved. License: ../LICENSE-Python.txt
// Changed: written anew in C#. What it reads becomes a pattern for .NET instead of code for the engine of Python.

using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>What re.compile() says of a pattern that is wrong, in its words.</summary>
sealed class PatternError(string message) : Exception(message);

/// <summary>
/// A regular expression of Python, tried without regard to upper and lower case (re.I): taken apart as re/_parser.py does it,
/// with the same errors, and written anew for .NET, which reads many patterns differently or not at all. Characters beyond 16
/// bits count as one, also where .NET sees two units.
/// </summary>
sealed class PyPattern {
    const int IgnoreCase = 2, Locale = 4, Multiline = 8, DotAll = 16, Unicode = 32, Verbose = 64, Ascii = 256, Template = 1;
    const int TypeFlags = Ascii | Locale | Unicode;
    /// <summary>A pattern is not tried on longer texts; Literal() has no repeats.</summary>
    public const int MostChars = 10000;
    /// <summary>Rounds that may all be empty are gone through one by one, and those of repeats within repeats multiply.</summary>
    const long MostEmpty = 1000;
    const string Low = @"[\uDC00-\uDFFF]";
    /// <summary>Always true. Without it .NET makes (?>a+){2} into (?>a{2,}), which finds what the pattern does not.</summary>
    const string Kept = "(?!(?!))";

    readonly Seq whole;
    readonly int flags;
    /// <summary>Groups that something refers to. Within a look ahead or behind the others keep nothing: where that is repeated it would become too much.</summary>
    readonly HashSet<int> used = [];
    int looks;   // how many of those are being written around what is written now
    readonly (Regex Regex, double Span)?[] made = new (Regex, double)?[2];

    /// <summary>When a search is given up (Clock.Now), with a RegexMatchTimeoutException.</summary>
    public double Until { get; init; } = double.PositiveInfinity;

    /// <summary>re.compile(pattern, re.I). PatternError where that raises re.error, OverflowError or RecursionError, an
    /// ArgumentException where it raises something else.</summary>
    public PyPattern(string pattern) {
        try {
            (whole, flags) = new Parser(pattern, used).Parse();
            Write(false);   // some mistakes only show here
        } catch (InsufficientExecutionStackException) {
            throw new PatternError("maximum recursion depth exceeded");
        }
    }

    PyPattern(Seq whole) => (this.whole, flags) = (whole, IgnoreCase | Unicode);

    /// <summary>re.compile(re.escape(text), re.I)</summary>
    public static PyPattern Literal(string text) => new(new Seq { Items = [.. PyText.Chars(text).Select(c => new One([new Piece(c, c)]))] });

    /// <summary>re.search(): where the first match starts, -1 without one. text holds no half of a surrogate pair.</summary>
    public int Search(string text) => Ready(text.AsSpan().ContainsAnyInRange('\ud800', '\udfff')).Match(text) is { Success: true } m ? m.Index : -1;

    /// <summary>A Regex keeps its time limit, so it is made anew as the time left gets shorter.</summary>
    Regex Ready(bool pairs) {
        double left = Until - Clock.Now;
        if (left <= 0) throw new RegexMatchTimeoutException();
        ref var had = ref made[pairs ? 1 : 0];
        if (had is { } h && (double.IsInfinity(left) || left > 0.9 * h.Span)) return h.Regex;
        var limit = double.IsInfinity(left) ? Regex.InfiniteMatchTimeout : TimeSpan.FromSeconds(Math.Max(left, 0.02));
        had = (new Regex(Write(pairs), RegexOptions.CultureInvariant, limit), left);
        return had.Value.Regex;
    }

    // ---------- what a pattern consists of ----------

    abstract class Node;
    /// <summary>One character of a set.</summary>
    sealed class One(List<Piece> pieces, bool not = false) : Node {
        public List<Piece> Pieces => pieces;
        public bool Not => not;
    }
    /// <summary>.</summary>
    sealed class Any : Node;
    /// <summary>^ $ A Z b B</summary>
    sealed class At(char kind) : Node { public char Kind => kind; }
    /// <summary>How: ? for as few as possible, + for never giving back, else a space. Max: null without a limit.</summary>
    sealed class Repeat(char how, long min, long? max, Seq body) : Node {
        public char How => how;
        public long Min => min;
        public long? Max => max;
        public Seq Body => body;
    }
    sealed class Group(int? id, int add, int del, Seq body) : Node {
        public int? Id => id;
        public int Add => add;
        public int Del => del;
        public Seq Body => body;
    }
    sealed class Atomic(Seq body) : Node { public Seq Body => body; }
    sealed class Look(bool behind, bool not, Seq body) : Node {
        public bool Behind => behind;
        public bool Not => not;
        public Seq Body => body;
    }
    sealed class Branch(List<Seq> items) : Node { public List<Seq> Items => items; }
    sealed class Ref(int id, (BigInteger, BigInteger) width) : Node {
        public int Id => id;
        public (BigInteger Min, BigInteger Max) Width => width;
    }
    sealed class Condition(int id, Seq yes, Seq? no) : Node {
        public int Id => id;
        public Seq Yes => yes;
        public Seq? No => no;
    }

    /// <summary>Characters from Lo to Hi, or those of \d \s \w, or with a capital letter all others.</summary>
    readonly record struct Piece(int Lo, int Hi, char Kind = '\0');

    sealed class Seq {
        static readonly BigInteger Widest = BigInteger.One << 64;
        (BigInteger Min, BigInteger Max)? width;

        public List<Node> Items = [];

        /// <summary>getwidth(): how many characters it takes at least and at most.</summary>
        public (BigInteger Min, BigInteger Max) Width() {
            if (width is { } known) return known;
            RuntimeHelpers.EnsureSufficientExecutionStack();
            BigInteger lo = 0, hi = 0;
            foreach (var node in Items) {
                BigInteger i = 0, j = 0;
                switch (node) {
                    case Branch b:
                        i = b.Items.Min(x => x.Width().Min);
                        j = b.Items.Max(x => x.Width().Max);
                        break;
                    case Atomic a:
                        (i, j) = a.Body.Width();
                        break;
                    case Group g:
                        (i, j) = g.Body.Width();
                        break;
                    case Repeat r:
                        (i, j) = r.Body.Width();
                        i *= r.Min;
                        if (r.Max is { } max) j *= max;
                        else if (!j.IsZero) (hi, j) = (Widest, 0);
                        break;
                    case One or Any:
                        i = j = 1;
                        break;
                    case Ref r:
                        (i, j) = r.Width;
                        break;
                    case Condition c:
                        (i, j) = c.Yes.Width();
                        if (c.No is { } no) (i, j) = (BigInteger.Min(i, no.Width().Min), BigInteger.Max(j, no.Width().Max));
                        else i = 0;
                        break;
                }
                lo += i;
                hi += j;
            }
            width = (BigInteger.Min(lo, Widest), BigInteger.Min(hi, Widest));
            return width.Value;
        }
    }

    // ---------- reading it: re/_parser.py ----------

    sealed class Parser {
        const string Special = ".\\[{()*+?^$|", Digits = "0123456789", Octal = "01234567", Hex = "0123456789abcdefABCDEF";
        const long MaxRepeat = uint.MaxValue;
        static readonly Dictionary<char, int> Flags = new() {
            ['i'] = IgnoreCase, ['L'] = Locale, ['m'] = Multiline, ['s'] = DotAll, ['x'] = Verbose, ['a'] = Ascii, ['t'] = Template, ['u'] = Unicode };

        readonly int[] text;
        int index;
        /// <summary>The next character, with a backslash also the one after it; null at the end.</summary>
        string? next;

        int flags = IgnoreCase;
        readonly Dictionary<string, int> names = [];
        readonly List<Seq?> groups = [null];   // null: not closed yet
        readonly Dictionary<int, int> asked = [];   // groups a condition named by number, and where
        int? behind;   // how many groups there were when the outermost lookbehind began

        readonly HashSet<int> used;

        public Parser(string pattern, HashSet<int> used) {
            this.used = used;
            text = PyText.Chars(pattern);
            Step();
        }

        static string Str(int c) => c is >= 0xd800 and < 0xe000 || c < 0x10000 ? $"{(char)c}" : char.ConvertFromUtf32(c);
        static int Ord(string s) => PyText.Chars(s)[0];
        static bool In(string? c, string set) => c is { Length: 1 } && set.Contains(c[0]);

        void Step() {
            if (index >= text.Length) {
                next = null;
                return;
            }
            string c = Str(text[index]);
            if (c == "\\") {
                if (index + 1 >= text.Length) throw Wrong("bad escape (end of pattern)", text.Length - 1);
                c += Str(text[++index]);
            }
            index++;
            next = c;
        }

        bool Match(string c) {
            if (next != c) return false;
            Step();
            return true;
        }

        string? Get() {
            string? c = next;
            Step();
            return c;
        }

        string While(int most, string set) {
            string got = "";
            for (; most > 0 && In(next, set); most--) got += Get();
            return got;
        }

        string Till(string end, string name) {
            var got = new StringBuilder();
            while (true) {
                string? c = Get();
                if (c is null) throw got.Length == 0 ? Error("missing " + name) : Error($"missing {end}, unterminated name", PyText.Len(got.ToString()));
                if (c == end) return got.Length == 0 ? throw Error("missing " + name, 1) : got.ToString();
                got.Append(c);
            }
        }

        int Tell => index - (next is null ? 0 : PyText.Len(next));

        PatternError Error(string what, int back = 0) => Wrong(what, Tell - back);

        PatternError Wrong(string what, int at) {
            var before = text.AsSpan(0, Math.Clamp(at, 0, text.Length));
            return new($"{what} at position {at}" + (text.Contains('\n') ? $" (line {before.Count('\n') + 1}, column {at - before.LastIndexOf('\n')})" : ""));
        }

        void CheckName(string name) {
            if (!Identifier(name)) throw Error("bad character in group name " + Repr(name), PyText.Len(name) + 1);
        }

        static bool Identifier(string name) {
            bool first = true;
            foreach (int c in PyText.Chars(name)) {
                var kind = CharUnicodeInfo.GetUnicodeCategory(c);
                bool start = c == '_' || kind is <= UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber;
                if (!start && (first || !(kind is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.ConnectorPunctuation || c is 0xb7 or 0x387)))
                    return false;
                first = false;
            }
            return !first;
        }

        public (Seq Whole, int Flags) Parse() {
            var p = Alternatives((flags & Verbose) != 0, 0);
            if ((flags & Ascii) == 0) flags |= Unicode;
            else if ((flags & Unicode) != 0) throw new ArgumentException("ASCII and UNICODE flags are incompatible");
            if (next is not null) throw Error("unbalanced parenthesis");
            foreach (var (g, at) in asked)
                if (g >= groups.Count) throw Wrong($"invalid group reference {g}", at);
            return (p, flags);
        }

        Seq Alternatives(bool verbose, int nested) {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            var items = new List<Seq>();
            while (true) {
                items.Add(Sequence(verbose, nested + 1, nested == 0 && items.Count == 0));
                if (!Match("|")) break;
                if (nested == 0) verbose = (flags & Verbose) != 0;
            }
            return items.Count == 1 ? items[0] : new Seq { Items = [new Branch(items)] };
        }

        Seq Sequence(bool verbose, int nested, bool first = false) {
            var all = new Seq();
            while (next is not null && !In(next, "|)")) {
                string c = Get()!;
                if (verbose) {
                    if (In(c, " \t\n\r\v\f")) continue;
                    if (c == "#") {
                        while (Get() is not (null or "\n")) { }
                        continue;
                    }
                }
                if (c[0] == '\\') all.Items.Add(Escape(c));
                else if (!In(c, Special)) all.Items.Add(Single(Ord(c)));
                else if (c == "[") all.Items.Add(Set());
                else if (c is "?" or "*" or "+" or "{") Repeated(all, c);
                else if (c == ".") all.Items.Add(new Any());
                else if (c is "^" or "$") all.Items.Add(new At(c[0]));
                else if (Parenthesis(ref verbose, nested, first && all.Items.Count == 0) is { } node) all.Items.Add(node);
            }
            return all;
        }

        static One Single(int c) => new([new Piece(c, c)]);

        /// <summary>\a \b and the like, \x \u \U and \N: the same within a set and outside. null: something else.</summary>
        int? Character(ref string c) {
            int digits;
            switch (c[1]) {
                case 'x': digits = 2; break;
                case 'u': digits = 4; break;
                case 'U': digits = 8; break;
                case 'N':
                    if (!Match("{")) throw Error("missing {");
                    string name = Till("}", "character name");
                    // .NET does not know the names of characters.
                    throw Error("undefined character name " + Repr(name), PyText.Len(name) + 4);
                default:
                    return c[1] switch { 'a' => 7, 'b' => 8, 'f' => 12, 'n' => 10, 'r' => 13, 't' => 9, 'v' => 11, '\\' => '\\', _ => null };
            }
            c += While(digits, Hex);
            if (c.Length != digits + 2) throw Error("incomplete escape " + c, c.Length);
            uint n = uint.Parse(c[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return n <= 0x10ffff ? (int)n : throw Error("bad escape " + c, c.Length);
        }

        /// <summary>A backslash with what follows it, that has no meaning of its own.</summary>
        int Plain(string c) => char.IsAsciiLetterOrDigit(c[1]) ? throw Error("bad escape " + c, PyText.Len(c)) : Ord(c[1..]);

        /// <summary>_class_escape</summary>
        Piece InSet(string c) {
            if (c[1] is 'd' or 'D' or 's' or 'S' or 'w' or 'W') return new(0, 0, c[1]);
            if (Character(ref c) is { } known) return new(known, known);
            if (Octal.Contains(c[1])) {
                c += While(2, Octal);
                int n = Convert.ToInt32(c[1..], 8);
                return n > 255 ? throw Error($"octal escape value {c} outside of range 0-0o377", c.Length) : new(n, n);
            }
            int plain = Plain(c);
            return new(plain, plain);
        }

        /// <summary>_escape</summary>
        Node Escape(string c) {
            if (c[1] is 'A' or 'b' or 'B' or 'Z') return new At(c[1]);
            if (c[1] is 'd' or 'D' or 's' or 'S' or 'w' or 'W') return new One([new Piece(0, 0, c[1])]);
            if (Character(ref c) is { } known) return Single(known);
            if (c[1] == '0') return Single(Convert.ToInt32((c + While(2, Octal))[1..], 8));
            if (!char.IsAsciiDigit(c[1])) return Single(Plain(c));
            if (In(next, Digits)) {
                c += Get();
                if (Octal.Contains(c[1]) && Octal.Contains(c[2]) && In(next, Octal)) {
                    c += Get();
                    int n = Convert.ToInt32(c[1..], 8);
                    return n > 255 ? throw Error($"octal escape value {c} outside of range 0-0o377", c.Length) : Single(n);
                }
            }
            int group = int.Parse(c[1..], CultureInfo.InvariantCulture);
            if (group >= groups.Count) throw Error($"invalid group reference {group}", c.Length - 1);
            return Reference(group, c.Length);
        }

        bool Closed(int group) => group < groups.Count && groups[group] is not null;

        Ref Reference(int group, int back) {
            if (!Closed(group)) throw Error("cannot refer to an open group", back);
            CheckBehind(group);
            used.Add(group);
            return new(group, groups[group]!.Width());
        }

        void CheckBehind(int group) {
            if (behind is null) return;
            if (!Closed(group)) throw Error("cannot refer to an open group");
            if (group >= behind) throw Error("cannot refer to group defined in the same lookbehind subpattern");
        }

        One Set() {
            int here = Tell - 1;
            var set = new List<Piece>();
            bool not = Match("^");
            while (true) {
                string? c = Get();
                if (c is null) throw Error("unterminated character set", Tell - here);
                if (c == "]" && set.Count > 0) break;
                var from = c[0] == '\\' ? InSet(c) : new(Ord(c), Ord(c));
                if (!Match("-")) {
                    set.Add(from);
                    continue;
                }
                string? d = Get();
                if (d is null) throw Error("unterminated character set", Tell - here);
                if (d == "]") {
                    set.Add(from);
                    set.Add(new('-', '-'));
                    break;
                }
                var to = d[0] == '\\' ? InSet(d) : new(Ord(d), Ord(d));
                if (from.Kind != '\0' || to.Kind != '\0' || to.Lo < from.Lo) throw Error($"bad character range {c}-{d}", PyText.Len(c) + 1 + PyText.Len(d));
                set.Add(new(from.Lo, to.Lo));
            }
            return new(set, not);
        }

        void Repeated(Seq all, string c) {
            int here = Tell;
            long min = c == "+" ? 1 : 0;
            long? max = c == "?" ? 1 : null;
            if (c == "{") {
                if (next == "}") {
                    all.Items.Add(Single('{'));
                    return;
                }
                string lo = While(int.MaxValue, Digits), hi = Match(",") ? While(int.MaxValue, Digits) : lo;
                if (!Match("}")) {
                    all.Items.Add(Single('{'));
                    index = here;
                    Step();
                    return;
                }
                static long Number(string s) => s.TrimStart('0') is { Length: <= 10 } n && (n == "" ? 0 : long.Parse(n, CultureInfo.InvariantCulture)) is var v and < MaxRepeat ? v
                    : throw new PatternError("the repetition number is too large");
                if (lo != "") min = Number(lo);
                if (hi != "") max = Number(hi);
                if (max < min) throw Error("min repeat greater than max repeat", Tell - here);
            }
            var last = all.Items.LastOrDefault();
            if (last is null or At) throw Error("nothing to repeat", Tell - here + 1);
            if (last is Repeat) throw Error("multiple repeat", Tell - here + 1);
            char how = Match("?") ? '?' : Match("+") ? '+' : ' ';
            all.Items[^1] = new Repeat(how, min, max, new Seq { Items = [last] });
        }

        /// <summary>What an opening parenthesis begins; null for a comment and for flags of the whole pattern.</summary>
        Node? Parenthesis(ref bool verbose, int nested, bool first) {
            int start = Tell - 1, add = 0, del = 0;
            bool capture = true, atomic = false;
            string? name = null;
            PatternError Open() => Error("missing ), unterminated subpattern", Tell - start);
            if (Match("?")) {
                string c = Get() ?? throw Error("unexpected end of pattern");
                if (c == "P") {
                    if (Match("<")) {
                        name = Till(">", "group name");
                        CheckName(name);
                    } else if (Match("=")) {
                        name = Till(")", "group name");
                        CheckName(name);
                        if (!names.TryGetValue(name, out int group)) throw Error("unknown group name " + Repr(name), PyText.Len(name) + 1);
                        return Reference(group, PyText.Len(name) + 1);
                    } else {
                        c = Get() ?? throw Error("unexpected end of pattern");
                        throw Error("unknown extension ?P" + c, PyText.Len(c) + 2);
                    }
                } else if (c == ":") {
                    capture = false;
                } else if (c == "#") {
                    while (true) {
                        if (next is null) throw Error("missing ), unterminated comment", Tell - start);
                        if (Get() == ")") return null;
                    }
                } else if (c is "=" or "!" or "<") {
                    bool back = c == "<";
                    int? before = behind;
                    if (back) {
                        c = Get() ?? throw Error("unexpected end of pattern");
                        if (c is not ("=" or "!")) throw Error("unknown extension ?<" + c, PyText.Len(c) + 2);
                        behind ??= groups.Count;
                    }
                    var seen = Alternatives(verbose, nested + 1);
                    if (back) behind = before;
                    return Match(")") ? new Look(back, c == "!", seen) : throw Open();
                } else if (c == "(") {
                    string which = Till(")", "group name");
                    int group;
                    if (which.All(char.IsAsciiDigit)) {
                        var n = BigInteger.Parse(which, CultureInfo.InvariantCulture);
                        if (n.IsZero) throw Error("bad group number", which.Length + 1);
                        if (n >= int.MaxValue / 2) throw Error($"invalid group reference {n}", which.Length + 1);
                        group = (int)n;
                        asked.TryAdd(group, Tell - which.Length - 1);
                    } else {
                        CheckName(which);
                        if (!names.TryGetValue(which, out group)) throw Error("unknown group name " + Repr(which), PyText.Len(which) + 1);
                    }
                    CheckBehind(group);
                    used.Add(group);
                    var yes = Sequence(verbose, nested + 1);
                    Seq? no = null;
                    if (Match("|")) {
                        no = Sequence(verbose, nested + 1);
                        if (next == "|") throw Error("conditional backref with more than two branches");
                    }
                    return Match(")") ? new Condition(group, yes, no) : throw Open();
                } else if (c == ">") {
                    (capture, atomic) = (false, true);
                } else if (c == "-" || c.Length == 1 && Flags.ContainsKey(c[0])) {
                    if (!ReadFlags(c, out add, out del)) {
                        if (!first) throw Error("global flags not at the start of the expression", Tell - start);
                        verbose = (flags & Verbose) != 0;
                        return null;
                    }
                    capture = false;
                } else {
                    throw Error("unknown extension ?" + c, PyText.Len(c) + 1);
                }
            }
            int? id = null;
            if (capture) {
                id = groups.Count;
                groups.Add(null);
                if (name is not null && !names.TryAdd(name, id.Value))
                    throw Error($"redefinition of group name {Repr(name)} as group {id}; was group {names[name]}", PyText.Len(name) + 1);
            }
            var body = Alternatives((verbose || (add & Verbose) != 0) && (del & Verbose) == 0, nested + 1);
            if (!Match(")")) throw Open();
            if (id is { } g) groups[g] = body;
            return atomic ? new Atomic(body) : new Group(id, add, del, body);
        }

        /// <summary>_parse_flags: false if they are for the whole pattern.</summary>
        bool ReadFlags(string c, out int add, out int del) {
            (add, del) = (0, 0);
            static bool Known(string c) => c.Length == 1 && Flags.ContainsKey(c[0]);
            string Next(string end, string what) {
                string got = Get() ?? throw Error(what);
                if (In(got, end) || Known(got)) return got;
                throw Error(PyText.Chars(got).All(x => x is < 0xd800 or > 0xdfff && Rune.IsLetter(new Rune(x))) ? "unknown flag" : what, PyText.Len(got));
            }
            if (c != "-") {
                do {
                    int flag = Flags[c[0]];
                    if (c == "L") throw Error("bad inline flags: cannot use 'L' flag with a str pattern");
                    add |= flag;
                    if ((flag & TypeFlags) != 0 && (add & TypeFlags) != flag) throw Error("bad inline flags: flags 'a', 'u' and 'L' are incompatible");
                    c = Next(")-:", "missing -, : or )");
                } while (!In(c, ")-:"));
            }
            if (c == ")") {
                flags |= add;
                return false;
            }
            if ((add & Template) != 0) throw Error("bad inline flags: cannot turn on global flag", 1);
            if (c == "-") {
                c = Next("", "missing flag");
                do {
                    int flag = Flags[c[0]];
                    if ((flag & TypeFlags) != 0) throw Error("bad inline flags: cannot turn off flags 'a', 'u' and 'L'");
                    del |= flag;
                    c = Next(":", "missing :");
                } while (c != ":");
            }
            if ((del & Template) != 0) throw Error("bad inline flags: cannot turn off global flag", 1);
            if ((add & del) != 0) throw Error("bad inline flags: flag turned on and off", 1);
            return true;
        }
    }

    // ---------- writing it for .NET ----------

    /// <param name="pairs">For a text with characters of two units; any other is searched faster without that.</param>
    string Write(bool pairs) {
        var to = new StringBuilder();
        if (pairs) to.Append("(?!").Append(Low).Append(')');   // never from the middle of a character
        Write(to, whole, flags, pairs, 1, []);
        return to.ToString();
    }

    /// <param name="rounds">How often what is around it goes through it at least, though it may be empty.</param>
    /// <param name="known">How single characters are written: a long pattern has the same ones again and again.</param>
    void Write(StringBuilder to, Seq all, int flags, bool pairs, long rounds, Dictionary<(Piece, int), string> known) {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        void Body(string open, Seq body, int with, string close = ")") {
            to.Append(open);
            Write(to, body, with, pairs, rounds, known);
            to.Append(close);
        }
        foreach (var node in all.Items)
            switch (node) {
                case One { Pieces: [var one], Not: false }:
                    if (!known.TryGetValue((one, flags), out string? written)) {
                        var single = new StringBuilder();
                        Characters(single, new One([one]), flags, pairs);
                        known[(one, flags)] = written = single.ToString();
                    }
                    to.Append(written);
                    break;
                case One o:
                    Characters(to, o, flags, pairs);
                    break;
                case Any:
                    Characters(to, new One((flags & DotAll) != 0 ? [] : [new Piece('\n', '\n')], true), 0, pairs);
                    break;
                case At a:
                    to.Append(a.Kind switch {
                        '^' or '$' when (flags & Multiline) != 0 => $"(?m:{a.Kind})",
                        '^' or 'A' => @"\A",
                        '$' => "$",
                        'Z' => @"\z",
                        _ => Edge(a.Kind == 'B', flags, pairs),
                    });
                    break;
                case Repeat r:
                    if ((flags & Template) != 0) throw new PatternError($"internal: unsupported template operator {(r.How == '?' ? "MIN" : r.How == '+' ? "POSSESSIVE" : "MAX")}_REPEAT");
                    if (r.How == '+') to.Append("(?>").Append(Kept);
                    // What always is empty need not be repeated, and with one round per character and an empty one more rounds
                    // change nothing. Without this, (){1000000000} would take all memory, and (?=a)+?a is found one too far.
                    bool empty = r.Body.Width().Max.IsZero;
                    long enough = empty ? 1 : MostChars + 1, min = Math.Min(r.Min, enough), around = rounds;
                    if (r.Body.Width().Min.IsZero) {
                        min = Math.Min(min, Math.Max(1, MostEmpty / rounds));
                        rounds *= Math.Max(1, min);
                    }
                    Body("(?:", r.Body, flags);
                    rounds = around;
                    to.Append('{').Append(min).Append(',');
                    if ((r.Max ?? (empty ? 1 : null)) is { } max) to.Append(Math.Min(max, enough));
                    to.Append(r.How switch { '?' => "}?", '+' => "})", _ => "}" });
                    break;
                case Group g:
                    Body(g.Id is { } id && (looks == 0 || used.Contains(id)) ? $"(?<{id}>" : "(?:", g.Body, (((g.Add & TypeFlags) != 0 ? flags & ~TypeFlags : flags) | g.Add) & ~g.Del);
                    break;
                case Atomic a:
                    Body("(?>" + Kept, a.Body, flags);
                    break;
                case Look { Behind: false } l:
                    looks++;
                    Body(l.Not ? "(?!" : "(?=", l.Body, flags);
                    looks--;
                    break;
                case Look l:
                    var (lo, hi) = l.Body.Width();
                    if (lo > uint.MaxValue) throw new PatternError("looks too much behind");
                    if (lo != hi) throw new PatternError("look-behind requires fixed-width pattern");
                    // Python goes back that far and matches from there on, .NET would match backwards.
                    looks++;
                    Body(l.Not ? "(?<!(?=" : "(?<=(?=", l.Body, flags);
                    looks--;
                    to.Append("(?:");
                    Characters(to, new One([], true), 0, pairs);
                    to.Append("){").Append(BigInteger.Min(lo, int.MaxValue)).Append("})");
                    break;
                case Branch b:
                    to.Append("(?:");
                    for (int i = 0; i < b.Items.Count; i++) Body(i > 0 ? "|" : "", b.Items[i], flags, "");
                    to.Append(')');
                    break;
                case Ref r:
                    to.Append((flags & IgnoreCase) != 0 ? $@"(?i:\k<{r.Id}>)" : $@"(?:\k<{r.Id}>)");
                    break;
                case Condition c:
                    Body($"(?({c.Id})(?:", c.Yes, flags);
                    if (c.No is not null) Body("|(?:", c.No, flags);
                    to.Append(')');
                    break;
            }
    }

    /// <summary>\b and \B, which finds nothing in an empty text.</summary>
    static string Edge(bool not, int flags, bool pairs) {
        var w = new StringBuilder();
        Characters(w, new One([new Piece(0, 0, 'w')]), flags & ~IgnoreCase, pairs);
        return not ? $@"(?:(?<={w})(?={w})|(?<!{w})(?!{w})(?!\A\z))" : $"(?:(?<={w})(?!{w})|(?<!{w})(?={w}))";
    }

    static void Characters(StringBuilder to, One o, int flags, bool pairs) {
        bool ascii = (flags & Ascii) != 0;
        var plain = CharRanges.Of(o.Pieces.Where(p => p.Kind == '\0').Select(p => (p.Lo, p.Hi)));
        if ((flags & IgnoreCase) != 0) plain = plain.AnyCase(ascii);
        var kinds = o.Pieces.Select(p => p.Kind).Where(k => k != '\0').Distinct().ToList();
        var whole = new Lazy<CharRanges>(() => {
            var all = kinds.Aggregate(plain, (sum, k) => sum.With(CharRanges.Kind(k, ascii)));
            return o.Not ? all.Others() : all;
        });
        string bmp;
        if (kinds.Exists(char.IsUpper) || ascii && kinds.Count > 0) {
            bmp = whole.Value.Units();
        } else {
            bmp = plain.Units() + string.Concat(kinds.Select(k => k switch { 'w' => @"\p{L}\p{N}_", 'd' => @"\d", _ => @"\s\x1c-\x1f" }));
            if (o.Not) bmp = "^" + bmp + @"\uD800-\uDFFF";
        }
        string one = bmp == "" ? "(?!)" : $"[{bmp}]";
        string two = pairs ? whole.Value.Pairs() : "";
        to.Append(two == "" ? one : bmp == "" ? $"(?:{two})" : $"(?:{one}|{two})");
    }

    /// <summary>repr(s)</summary>
    internal static string Repr(string s) {
        char quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var to = new StringBuilder().Append(quote);
        foreach (int c in PyText.Chars(s)) {
            var kind = CharUnicodeInfo.GetUnicodeCategory(c);
            bool shown = c == ' ' || kind is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator);
            to.Append(c == quote || c == '\\' ? $"\\{(char)c}" : c == '\n' ? "\\n" : c == '\r' ? "\\r" : c == '\t' ? "\\t"
                : shown ? char.ConvertFromUtf32(c) : c < 0x100 ? $"\\x{c:x2}" : c < 0x10000 ? $"\\u{c:x4}" : $"\\U{c:x8}");
        }
        return to.Append(quote).ToString();
    }
}

/// <summary>A set of characters by number, as ranges in order that do not touch.</summary>
sealed class CharRanges {
    const int Last = 0x10ffff;
    static readonly Lazy<CharRanges> Words = new(() => Those(c => PyText.IsWord(new Rune(c)))), Digits = new(() => Those(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.DecimalDigitNumber)),
        Spaces = new(() => Those(c => c < 0x10000 && PyText.IsSpace((char)c)));
    static readonly CharRanges AsciiWords = Of([('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z')]), AsciiDigits = Of([('0', '9')]), AsciiSpaces = Of([(9, 13), (' ', ' ')]);

    /// <summary>Every character that is not its own small letter, is the small letter of another, or counts as the same as another one.</summary>
    static readonly Lazy<Dictionary<int, int>> Small = new(() => {
        var small = new Dictionary<int, int>();
        for (int c = 0; c <= Last; c++) {
            if (c is >= 0xd800 and < 0xe000) continue;
            int low = c == 0x130 ? 'i' : Rune.ToLowerInvariant(new Rune(c)).Value;
            if (low == c) continue;
            small[c] = low;
            small.TryAdd(low, low);
        }
        foreach (string same in PyRegex.Alike)
            foreach (char c in same) small.TryAdd(c, c);
        return small;
    });

    readonly List<(int Lo, int Hi)> ranges = [];

    public static CharRanges Of(IEnumerable<(int Lo, int Hi)> some) {
        var set = new CharRanges();
        foreach (var (lo, hi) in some.OrderBy(r => r.Lo))
            if (set.ranges.Count > 0 && lo <= set.ranges[^1].Hi + 1) set.ranges[^1] = (set.ranges[^1].Lo, Math.Max(hi, set.ranges[^1].Hi));
            else set.ranges.Add((lo, hi));
        return set;
    }

    static CharRanges Those(Func<int, bool> fits) => Of(Enumerable.Range(0, Last + 1).Where(c => c is (< 0xd800 or > 0xdfff) && fits(c)).Select(c => (c, c)));

    /// <param name="kind">d, s or w, a capital for all others</param>
    public static CharRanges Kind(char kind, bool ascii) {
        var set = char.ToLowerInvariant(kind) switch { 'w' => ascii ? AsciiWords : Words.Value, 'd' => ascii ? AsciiDigits : Digits.Value, _ => ascii ? AsciiSpaces : Spaces.Value };
        return char.IsUpper(kind) ? set.Others() : set;
    }

    public CharRanges With(CharRanges more) => Of(ranges.Concat(more.ranges));

    public CharRanges Others() {
        var set = new CharRanges();
        int from = 0;
        foreach (var (lo, hi) in ranges) {
            if (lo > from) set.ranges.Add((from, lo - 1));
            from = hi + 1;
        }
        if (from <= Last) set.ranges.Add((from, Last));
        return set;
    }

    bool Has(int c) {
        int a = 0, b = ranges.Count;
        while (a < b) {
            int m = (a + b) / 2;
            if (ranges[m].Hi < c) a = m + 1;
            else b = m;
        }
        return a < ranges.Count && ranges[a].Lo <= c;
    }

    /// <summary>All that Python takes for the same as one of these when case is ignored: _optimize_charset and _EXTRA_CASES.</summary>
    public CharRanges AnyCase(bool ascii) {
        if (ranges.Count == 0) return this;
        if (ascii)
            return Of(ranges.Concat(Enumerable.Range('A', 26).Where(c => Has(c) || Has(c + 32)).SelectMany(c => (IEnumerable<(int, int)>)[(c, c), (c + 32, c + 32)])));
        var small = Small.Value;
        var wanted = new HashSet<int>();
        foreach (var (c, low) in small)
            if (Has(c)) wanted.Add(low);
        foreach (string same in PyRegex.Alike)
            if (same.Any(c => wanted.Contains(c))) wanted.UnionWith(same.Select(c => (int)c));
        return Of(small.Where(s => wanted.Contains(s.Value)).Select(s => (s.Key, s.Key)).Concat(ranges));
    }

    static string Unit(int c) => $@"\u{c:X4}";
    static string Range(int lo, int hi) => lo == hi ? Unit(lo) : $"{Unit(lo)}-{Unit(hi)}";

    /// <summary>For within [ ]: those of one unit, without halves of a pair, which no text holds.</summary>
    public string Units() {
        var to = new StringBuilder();
        foreach (var (lo, hi) in ranges) {
            if (lo < 0xd800) to.Append(Range(lo, Math.Min(hi, 0xd7ff)));
            if (hi > 0xdfff && lo <= 0xffff) to.Append(Range(Math.Max(lo, 0xe000), Math.Min(hi, 0xffff)));
        }
        return to.ToString();
    }

    /// <summary>Those of two units, as alternatives.</summary>
    public string Pairs() {
        var all = new List<(int From, int To, string Low)>();   // first units, and the second ones that go with each
        foreach (var (lo, hi) in ranges) {
            if (hi < 0x10000) continue;
            int a = Math.Max(lo, 0x10000) - 0x10000, b = hi - 0x10000;
            while (a <= b) {
                int first = a >> 10, end = Math.Min(b, a | 0x3ff), until = first;
                if ((a & 0x3ff) == 0 && b - a >= 0x3ff) {   // whole blocks
                    until = (b + 1 >> 10) - 1;
                    end = until << 10 | 0x3ff;
                }
                string low = Range(0xdc00 + (a & 0x3ff), 0xdc00 + (end & 0x3ff));
                if (all.Count > 0 && all[^1].From == first && all[^1].To == first && until == first) all[^1] = (first, first, all[^1].Low + low);
                else all.Add((first, until, low));
                a = end + 1;
            }
        }
        return string.Join('|', all.Select(x => $"[{Range(0xd800 + x.From, 0xd800 + x.To)}][{x.Low}]"));
    }
}
