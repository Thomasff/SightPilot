using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SightPilot.Agent.Work;

/// <summary>One command. Reads: it changes nothing, so it may be ended at any moment. Away: it went on in the background.
/// Told: the model knows how it ended. Full: the file with all of its output, null as long as that is short.</summary>
public sealed partial class Run {
    static Dictionary<string, string> Enders => Lang.En ? EndersEn : EndersZh;
    static readonly Dictionary<string, string> EndersZh = new() {
        ["user"] = "用户结束了它", ["model"] = "你结束了它", ["stop"] = "用户停止任务时结束了它", ["exit"] = "退出软件时结束了它" };
    static readonly Dictionary<string, string> EndersEn = new() {
        ["user"] = "the user ended it", ["model"] = "you ended it", ["stop"] = "it was ended when the user stopped the task", ["exit"] = "it was ended when the app closed" };
    internal static readonly UTF8Encoding Utf8 = new(false);
    internal static readonly Encoding Whole = Encoding.GetEncoding("utf-8", EncoderFallback.ReplacementFallback, new DecoderReplacementFallback(""));

    readonly TaskCompletionSource over = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly long start;
    internal readonly List<byte> Head = [], Tail = [];   // the reader writes them, the loop looks at them: under a lock on Head
    byte[] open = [];   // the start of a character whose rest has not come yet
    internal long Size;
    string? folder;
    FileStream? file, pipe;
    internal int Room;
    SafeProcessHandle? process;   // as long as it is held, no other process gets the same number

    internal Run(string id, string command, string? cwd, bool reads, string? owner, string? folder = null, int most = Runs.FullMost) {
        (Id, Command, Cwd, Reads, Owner, this.folder, Room) = (id, command, cwd, reads, owner, folder == "" ? null : folder, most);
        At = (long)Math.Round((DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds);
        start = Stopwatch.GetTimestamp();
    }

    public string Id { get; }
    public string Command { get; }
    public string? Cwd { get; }
    public bool Reads { get; }
    public string? Owner { get; }
    public bool Away { get; set; }
    public bool Told { get; set; }
    /// <summary>user, model, stop or exit, if it did not end by itself.</summary>
    public string? EndedBy { get; internal set; }
    public long At { get; }
    public double? Took { get; internal set; }
    public Task Over => over.Task;
    public string? Full { get; internal set; }
    public int Pid { get; private set; }
    /// <summary>Who started it: "" for the main agent, else the id of a job. Turn: the instruction its changes are kept under.
    /// Noted: done once they are, where it said what it changes; that may be after it ended.</summary>
    public string By { get; internal set; } = "";
    public string Turn { get; internal set; } = "";
    public Task? Noted { get; internal set; }
    public uint? Code { get; internal set; }

    /// <summary>A command sees the user's variables but for what looks like a key: its output goes to the model.</summary>
    [GeneratedRegex("keys?(?![a-z])|tokens?(?![a-z])|secret|passw|passphrase|credential|auth$|authorization|(^|[_.-])pat$|.pwd$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();
    [GeneratedRegex(@"://[^/@\s]*:[^/@\s]+@|https?://[^/@\s]+@|\b(password|pwd)\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Login();   // a password within a value
    [GeneratedRegex(@"^[a-z]:[\\/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Place();   // where a key is kept is no key

    /// <summary>What runs a command. Windows runs no scripts, npm among them, until told otherwise: those on this computer may run
    /// here unless the user chose something. chosen: that, for each place where it can be set.</summary>
    internal static string[] Line(string command, params string?[] chosen) =>
        ["powershell.exe", "-NoProfile", "-NonInteractive", .. chosen.All(c => c is null or "" or "Undefined") ? (string[])["-ExecutionPolicy", "RemoteSigned"] : [],
         "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + command];

    static string? Chosen(string root) => Registry.GetValue(root + @"\Software\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell", "ExecutionPolicy", null) as string;

    internal void Launch() {
        using var write = Child.Pipe(out var read);
        pipe = new FileStream(read, FileAccess.Read, 0);
        try {
            (process, Pid) = Child.Start(Line(Command, Environment.GetEnvironmentVariable("PSExecutionPolicyPreference"), Chosen("HKEY_CURRENT_USER"), Chosen("HKEY_LOCAL_MACHINE")), Cwd, write,
                hide: (name, value) => Secret().IsMatch(name) && !Place().IsMatch(value) || Login().IsMatch(value));
        } catch {
            pipe.Dispose();
            throw;
        }
    }

    internal void Read() {
        try {
            var piece = new byte[65536];
            while (pipe!.Read(piece) is > 0 and var n) Take(piece.AsSpan(0, n));
        } catch (Exception e) {
            Console.Error.WriteLine(e);   // it ends the reading, not the core
        } finally {
            CloseFile();
        }
    }

    internal void CloseFile() {
        try {
            file?.Dispose();
        } catch (Exception e) when (FileErrors.Any(e)) { }
    }

    internal void Wait() => Code = Child.Wait(process!);

    internal void Finish() {
        Took = Stopwatch.GetElapsedTime(start).TotalSeconds;
        over.SetResult();
    }

    internal void Take(ReadOnlySpan<byte> piece) {
        lock (Head) {
            int fits = Math.Min(Runs.Keep - Head.Count, piece.Length);
            Head.AddRange(piece[..fits]);
            Tail.AddRange(piece[fits..]);
            if (Tail.Count > Runs.Keep) Tail.RemoveRange(0, Tail.Count - Runs.Keep);
            Size += piece.Length;
        }
        if (folder is null) return;
        try {
            Save(piece);
        } catch (Exception e) when (FileErrors.Any(e)) {   // no room on the disk; the command goes on all the same
            folder = Full = null;
        }
    }

    /// <summary>All of it goes to a file as it comes, since only the ends are kept here.</summary>
    void Save(ReadOnlySpan<byte> piece) {
        if (file is null) {
            if (PyText.Len(Utf8.GetString(CollectionsMarshal.AsSpan(Head))) <= Runs.FullChars) return;
            piece = (byte[])[.. Head, .. Tail];   // nothing was left out so far
            Directory.CreateDirectory(folder!);
            string time = DateTimeOffset.FromUnixTimeMilliseconds(At).LocalDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string full = PyPath.Join(folder!, $"{time}-{Id}.txt");
            file = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 0);   // unbuffered: it may be read before the command ends
            Full = full;
        }
        if (Room <= 0) return;
        string text = Decode(piece).Replace("\0", "");   // with those it would not count as text
        string kept = PyText.Slice(text, 0, Room);
        Room -= PyText.Len(text);
        file.Write(Utf8.GetBytes(Room <= 0 ? kept + Lang.Of("\n…（太长，后面的没有存）", "\n... (too long; the rest was not saved)") : kept));
    }

    /// <summary>The next piece of the output as text, where a character may be cut anywhere. A Decoder does the same but for
    /// the first two bytes of half a surrogate pair, on which Python waits for the third.</summary>
    internal string Decode(ReadOnlySpan<byte> piece) {
        byte[] all = [.. open, .. piece];
        int n = Math.Min(3, all.Length);
        while (n > 0 && !(Rune.DecodeFromUtf8(all.AsSpan(^n..), out _, out _) == OperationStatus.NeedMoreData || all[^n..] is [0xed, >= 0xa0 and <= 0xbf])) n--;
        open = all[^n..];
        return Utf8.GetString(all, 0, all.Length - n);
    }

    public double Seconds() => Took ?? Stopwatch.GetElapsedTime(start).TotalSeconds;

    /// <summary>What it wrote so far, without the middle where that is too long.</summary>
    public string Output(int most = FileText.OutChars) {
        byte[] first, last;
        bool all;
        lock (Head) (first, last, all) = ([.. Head], [.. Tail], Size <= Head.Count + Tail.Count);
        string text;
        if (all) {
            text = PyText.Strip(Utf8.GetString([.. first, .. last]).Replace("\r\n", "\n"));
            if (PyText.Len(text) <= most) return text;
        } else {
            text = Whole.GetString(first).Replace("\r\n", "\n") + "\n" + Whole.GetString(last).Replace("\r\n", "\n");
        }
        int half = most / 2;
        string full = Full is { } path ? Lang.Of($"，全文在 {path}，用 read 看", $"; all of it is in {path}, use read to see it") : "";
        return PyText.Strip(Lang.Of($"{PyText.Slice(text, 0, half)}\n…（中间省略{full}）…\n{PyText.Slice(text, -half)}",
            $"{PyText.Slice(text, 0, half)}\n... (the middle is left out{full}) ...\n{PyText.Slice(text, -half)}"));
    }

    /// <summary>How it stands, for the model.</summary>
    public string Tell(int most = FileText.OutChars) {
        string how = !Over.IsCompleted ? Lang.Of($"还在运行（{Id}，已 {Runs.Span(Seconds())}）", $"Still running ({Id}, {Runs.Span(Seconds())} so far)")
            : EndedBy is not null ? Lang.Of($"没跑完，{Enders[EndedBy]}", $"Did not finish: {Enders[EndedBy]}") + (Reads ? "" : Lang.Of("，可能留下半成品。先检查，再跟用户说明，不要自己清理",
                ". It may have left something half done. Check first, then explain it to the user; do not clean up yourself"))
            : Lang.Of($"退出码 {Code}", $"Exit code {Code}");
        return PyText.RightStrip($"{how}\n{Output(most)}");
    }
}

/// <summary>Commands under way: started once they may run, read as they go, and left running while
/// the assistant or the user does something else. None is ended for taking long. All of them are here, whichever task or
/// conversation (owner) they belong to. Lives on the event loop. changed(): what runs in the background is no longer the
/// same. ended(run): one in the background ended.</summary>
public sealed partial class Runs {
    public const int Most = 3;            // at the same time
    public const int WaitS = 60;          // a command gets this long before it goes on in the background
    const int LastS = 1;                  // once it ended, a program it started may keep its output open
    const int GraceS = 3;                 // after Ctrl+C, before it is ended by force
    internal const int Keep = 4 * FileText.OutChars;   // bytes from each end of the output
    internal const int FullChars = 4000;  // output longer than this is written to a file as a whole
    internal const int FullMost = 15_000_000;   // characters of it, in case a command never stops talking
    const int LineChars = 200;            // of a command, where it is only mentioned
    const int Shown = 20;                 // the latest that ended are remembered

    readonly Action changed;
    readonly Action<Run> ended;
    int last;
    readonly HashSet<Task> starting = [];
    bool closed;

    public Runs(Action? changed = null, Action<Run>? ended = null) {
        (this.changed, this.ended) = (changed ?? (() => { }), ended ?? (_ => { }));
        // Whoever is started inherits whether Ctrl+C is ignored, and some shells start their programs that way.
        SetConsoleCtrlHandler(0, false);
    }

    public List<Run> All { get; private set; } = [];

    public List<Run> Live() => [.. All.Where(r => !r.Over.IsCompleted)];
    public List<Run> Live(string? owner) => [.. All.Where(r => !r.Over.IsCompleted && r.Owner == owner)];
    public Run? Get(string id) => All.Find(r => r.Id == id);
    public Run? Get(string id, string? owner) => All.Find(r => r.Id == id && r.Owner == owner);

    /// <summary>An IOException if it cannot be started, a ToolError once closed. folder: for output that is long.</summary>
    public async Task<Run> Start(string command, string? cwd, bool reads, string? owner, string? folder = null, int fullMost = FullMost) {
        if (closed) throw new ToolError(Lang.Of("软件正在退出", "The app is closing"));
        var start = Begin(command, cwd, reads, owner, folder, fullMost);
        starting.Add(start);
        try {
            return await start;
        } finally {
            starting.Remove(start);
        }
    }

    async Task<Run> Begin(string command, string? cwd, bool reads, string? owner, string? folder, int fullMost) {
        var loop = SynchronizationContext.Current ?? throw new InvalidOperationException("not on the loop");
        string id = $"r{++last}";
        var run = await Task.Run(() => {   // takes some 0.3 s
            var r = new Run(id, command, cwd, reads, owner, folder, fullMost);
            r.Launch();
            return r;
        });
        var gone = All.Where(r => r.Over.IsCompleted).SkipLast(Shown).ToHashSet();
        All = [.. All.Where(r => !gone.Contains(r)), run];
        var reader = new Thread(run.Read) { IsBackground = true };
        reader.Start();
        new Thread(() => {
            run.Wait();
            reader.Join(LastS * 1000);
            loop.Post(_ => Finish(run), null);
        }) { IsBackground = true }.Start();
        return run;
    }

    void Finish(Run run) {
        run.Finish();
        if (!run.Away) return;
        changed();
        ended(run);
    }

    /// <summary>It goes on in the background from now on.</summary>
    public void Leave(Run run) {
        if (run.Away || run.Over.IsCompleted) return;
        run.Away = true;
        changed();
    }

    /// <summary>Has it stop by itself if it may be in the middle of changing something, else at once.</summary>
    public async Task End(Run run, string by) {
        if (run.Over.IsCompleted) return;
        run.EndedBy ??= by;
        if (!run.Reads) {
            await Task.Run(() => Press(run.Pid));
            if (await Soon(run.Over)) return;
        }
        await Task.Run(() => Kill(run.Pid));
        await Soon(run.Over);
    }

    static async Task<bool> Soon(Task over) {
        try {
            await over.WaitAsync(TimeSpan.FromSeconds(GraceS));
            return true;
        } catch (TimeoutException) {
            return false;
        }
    }

    /// <summary>The user stopped the task: what only reads ends, the rest goes on in the background. The latter is told at
    /// once; the former is what may be awaited.</summary>
    public Task Stop(string? owner) {
        foreach (var r in Live(owner))
            if (!r.Reads) Leave(r);
        return Task.WhenAll(Live(owner).Where(r => r.Reads).Select(r => End(r, "stop")));
    }

    public async Task Close() {
        closed = true;
        await Task.WhenAll(starting).ContinueWith(_ => { }, TaskScheduler.Default);   // whoever started it is told if it failed
        await Task.WhenAll(Live().Select(r => End(r, "exit")));
    }

    /// <summary>Ctrl+C reaches every program on one console, so a process of its own goes there to press it (Program.cs).</summary>
    static void Press(int pid) => Child.Run([Path.Combine(AppContext.BaseDirectory, "SightPilot.Agent.exe"), "--press", $"{pid}"]);

    /// <summary>The whole tree, so a child the command started cannot keep running.</summary>
    static void Kill(int pid) => Child.Run(["taskkill", "/T", "/F", "/PID", $"{pid}"]);

    public static string Span(double s) => s < 60 ? Lang.Of($"{PyText.Fixed(s, 0)} 秒", $"{PyText.Fixed(s, 0)} s") : Lang.Of($"{(long)s / 60} 分 {(long)s % 60} 秒",
        $"{(long)s / 60} min {(long)s % 60} s");

    public static string Brief(string command) {
        string text = string.Join(' ', PyText.Split(command));
        return PyText.Len(text) <= LineChars ? text : PyText.Slice(text, 0, LineChars) + "…";
    }

    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);
}

/// <summary>Starts programs as subprocess.Popen does: without a window, with nothing to read, and with no other handles than
/// their own. Process.Start has no way to give one pipe for both outputs, which is what keeps their order. Never our own
/// input: the core is always reading it, and a program that looks at it meanwhile hangs.</summary>
static unsafe partial class Child {
    /// <summary>To be held by whoever starts a process in another way: Process.Start hands on every handle that can be inherited,
    /// so also those meant for a process that starts at the same moment, and a pipe somebody else holds never ends.</summary>
    internal static readonly Lock Starting = new();

    /// <summary>The end to write to; what is read comes out of the other.</summary>
    public static SafeFileHandle Pipe(out SafeFileHandle read) => CreatePipe(out read, out var write, 0, 0) ? write : throw Error();

    /// <summary>Both outputs go to the same place, or nowhere. The console goes with the process: with a group of its own
    /// Ctrl+C would not reach it.</summary>
    /// <param name="input">What it reads, if anything.</param>
    /// <param name="errors">Whether its errors go where the output goes; else they are dropped.</param>
    /// <param name="hide">Which variables, by name and value, it does not get; null: it gets ours as they are.</param>
    public static (SafeProcessHandle Process, int Pid) Start(string[] args, string? cwd = null, SafeFileHandle? output = null, SafeFileHandle? input = null, bool errors = true,
            Func<string, string, bool>? hide = null) {
        string line = Line(args);
        if (line.Contains('\0') || cwd?.Contains('\0') == true) throw new ToolError("embedded null character");
        using var none = CreateFile("NUL", 0xc0000000, 3, 0, 3, 0, 0);   // GENERIC_READ | GENERIC_WRITE, shared, OPEN_EXISTING
        if (none.IsInvalid) throw Error();
        using var alone = Starting.EnterScope();
        // Each its own, so that a program may close one of them and go on with the other.
        using SafeFileHandle zero = Copy(input ?? none), first = Copy(output ?? none), second = Copy(errors ? output ?? none : none);
        nint* own = stackalloc nint[] { zero.DangerousGetHandle(), first.DangerousGetHandle(), second.DangerousGetHandle() };
        nuint room = 0;
        InitializeProcThreadAttributeList(null, 1, 0, ref room);
        var memory = new byte[room];
        fixed (byte* list = memory)
        fixed (char* text = (line + '\0').ToCharArray())
        fixed (char* env = hide is null ? null : Variables(hide)) {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref room)) throw Error();
            try {
                if (!UpdateProcThreadAttribute(list, 0, 0x20002, own, (nuint)(3 * sizeof(nint)), 0, 0)) throw Error();   // PROC_THREAD_ATTRIBUTE_HANDLE_LIST
                var how = new Startup { Size = sizeof(Startup), Flags = 0x100, Input = own[0], Output = own[1], Error = own[2], List = list };   // STARTF_USESTDHANDLES
                // CREATE_NO_WINDOW | EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT
                if (!CreateProcess(null, text, 0, 0, true, 0x08080400, (nint)env, cwd, &how, out var got)) throw Error();
                CloseHandle(got.Thread);
                return (new SafeProcessHandle(got.Process, true), got.Pid);
            } finally {
                DeleteProcThreadAttributeList(list);
            }
        }
    }

    static string Variables(Func<string, string, bool> hide) => string.Concat(Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
        .Where(v => !hide((string)v.Key, (string)v.Value!)).OrderBy(v => (string)v.Key, StringComparer.OrdinalIgnoreCase).Select(v => $"{v.Key}={v.Value}\0")) + '\0';

    /// <summary>Starts it and waits for its end; what it says is dropped.</summary>
    public static uint Run(string[] args) {
        using var p = Start(args).Process;
        return Wait(p);
    }

    public static uint Wait(SafeProcessHandle p) =>
        WaitForSingleObject(p, 0xffffffff) != 0xffffffff && GetExitCodeProcess(p, out uint code) ? code : throw Error();

    /// <summary>Whether it ended within this time.</summary>
    public static bool Wait(SafeProcessHandle p, uint ms) => WaitForSingleObject(p, ms) switch { 0 => true, 0x102 => false, _ => throw Error() };   // WAIT_TIMEOUT

    /// <summary>Only the process itself, as Popen.kill() has it.</summary>
    public static bool Kill(SafeProcessHandle p) => TerminateProcess(p, 1);

    /// <summary>subprocess.list2cmdline(args)</summary>
    internal static string Line(string[] args) {
        var line = new StringBuilder();
        foreach (string arg in args) {
            if (line.Length > 0) line.Append(' ');
            bool quoted = arg == "" || arg.AsSpan().ContainsAny(' ', '\t');
            if (quoted) line.Append('"');
            int slashes = 0;
            foreach (char c in arg) {
                if (c == '"') line.Append('\\', slashes + 1);
                line.Append(c);
                slashes = c == '\\' ? slashes + 1 : 0;
            }
            if (quoted) line.Append('\\', slashes).Append('"');
        }
        return line.ToString();
    }

    static SafeFileHandle Copy(SafeFileHandle h) =>
        DuplicateHandle(-1, h, -1, out var copy, 0, true, 2) ? copy : throw Error();   // DUPLICATE_SAME_ACCESS

    static IOException Error() {
        var why = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException(why.Message, unchecked((int)0x80070000) | why.NativeErrorCode);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Startup {   // STARTUPINFOEXW
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, More;
        public nint MoreData, Input, Output, Error;
        public byte* List;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Started {   // PROCESS_INFORMATION
        public nint Process, Thread;
        public int Pid, Tid;
    }

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint security, uint size);
    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateHandle(nint from, SafeFileHandle h, nint to, out SafeFileHandle copy, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(byte* list, int count, uint flags, ref nuint size);
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(byte* list, uint flags, nuint what, nint* value, nuint size, nint before, nint returned);
    [LibraryImport("kernel32")]
    private static partial void DeleteProcThreadAttributeList(byte* list);
    [LibraryImport("kernel32", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcess(string? app, char* line, nint process, nint thread, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint env, string? cwd, Startup* how, out Started got);
    [LibraryImport("kernel32", SetLastError = true)]
    private static partial uint WaitForSingleObject(SafeProcessHandle h, uint ms);
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(SafeProcessHandle h, out uint code);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle h, uint code);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);
}
