using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>The windows of all programs: windows.py, the functions of desk.py about windows in general, and the few system calls that
/// office.py and until.py make there. An object, and virtual, only so that tests can stand in for it. mine: the process ids of
/// the assistant itself. A window handle is a mere number to whoever asks.</summary>
public partial class Windows(Halt halt) {
    const int Style = -16, ExStyle = -20, Caption = 0xC00000, Transparent = 0x20, ToolWindow = 0x80, AppWindow = 0x40000, TopMost = 0x8;
    const uint Root = 2, RootOwner = 3, Owner = 4;
    const string StoreFrame = "applicationframehost", StoreWindow = "Windows.UI.Core.CoreWindow";
    static readonly HashSet<string> Shell = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", StoreWindow];
    const double OpenS = 15;   // an app gets this long to show a window
    const double SameS = 3;    // an app that only brings its open window to the front shows no new one
    const double PageS = 1;    // a page opened in a browser that is in front already
    const int Margin = 4;      // pixels around our own windows that count as theirs, as in the shell's StepAside
    const int MenuPx = 20;     // smaller is no menu: some programs give the focus to a window nobody is to see

    protected Halt Halt => halt;

    /// <summary>What the windows made here send through, see Desk.Send.</summary>
    internal Action<InputEvent[]> Send { get; set; } = Input.Send;

    /// <summary>Has Windows tell this process real pixels on every screen. Once, before the first window or picture.</summary>
    public static void AwareOfScaling() => SetProcessDpiAwarenessContext(-4);   // per monitor, version 2

    public virtual string Title(nint h) => View.OneLine(Told(512, (text, room) => GetWindowTextW(h, text, room)));
    /// <summary>A window of the file explorer, whose process also has the taskbar and the desktop.</summary>
    public virtual bool IsFolder(nint h) => ClassOf(h) == "CabinetWClass";
    static string ClassOf(nint h) => Told(64, (text, room) => GetClassNameW(h, text, room));

    static string Told(int room, Func<char[], int, int> ask) {
        var text = new char[room];
        return new(text, 0, ask(text, room));
    }

    /// <summary>desk.windows(None): the visible top-level ones, front to back.</summary>
    public virtual List<nint> All() => WindowReader.Visible();
    public virtual int PidOf(nint h) => WindowReader.Pid(h);

    /// <summary>desk.exe_of: lower case, without .exe; "" if it cannot be read.
    /// Store apps all show in windows of one process: theirs is the one of the window inside.</summary>
    public virtual string ExeOf(nint h) {
        string name = Process(h);
        return name != StoreFrame ? name : Inside(h) is var own and not 0 ? Process(own) : "";
    }

    /// <summary>The window of the store app in the frame h, or 0.</summary>
    nint Inside(nint h) {
        nint own = FindWindowExW(h, 0, StoreWindow, null);
        if (own == 0 && Title(h) is { Length: > 0 } title) own = FindWindowW(StoreWindow, title);   // not in its frame: minimized, suspended or just started
        return own;
    }

    internal virtual string Process(nint h) {
        string name = PyText.Lower(PathOf(h).Split('\\')[^1]);
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
    }

    /// <summary>The file of its program; "" if it cannot be read.</summary>
    string PathOf(nint h) {
        nint process = OpenProcess(0x1000, false, PidOf(h));   // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == 0) return "";
        try {
            var path = new char[520];
            int size = path.Length;
            return QueryFullProcessImageNameW(process, 0, path, ref size) ? new(path, 0, size) : "";
        } finally {
            CloseHandle(process);
        }
    }

    /// <summary>What a user calls the program, by its file: product and description, lower case; "" if there are none. The title may be
    /// something else altogether, as that of the song a player plays, and a menu has none.</summary>
    public virtual string ProductOf(nint h) {
        string path = PathOf(Process(h) == StoreFrame ? Inside(h) : h);
        return path == "" ? "" : products.GetOrAdd(path, static path => {
            try {
                var told = FileVersionInfo.GetVersionInfo(path);
                return PyText.Lower($"{told.ProductName}\n{told.FileDescription}").Trim();
            } catch (Exception e) when (FileErrors.Any(e)) {
                return "";
            }
        });
    }

    readonly ConcurrentDictionary<string, string> products = [];

    /// <summary>desk.foreground: 0 for a moment while it changes.</summary>
    public virtual nint Foreground() => WindowReader.GetForegroundWindow();
    /// <summary>GetAncestor(h, GA_ROOT)</summary>
    public virtual nint RootOf(nint h) => WindowReader.GetAncestor(h, Root);
    /// <summary>desk.root_of(n): the top-level window a node is in, or 0.</summary>
    public virtual nint RootOf(Node n) => WindowReader.TopOf(n);
    /// <summary>The window at the end of the chain of owners.</summary>
    internal virtual nint OwnerOf(nint h) => WindowReader.GetAncestor(h, RootOwner);

    /// <summary>Shown as far as Windows says, but not on screen: suspended store apps, windows on another virtual desktop.</summary>
    internal virtual bool Cloaked(nint h) {
        _ = DwmGetWindowAttribute(h, 14, out int v, sizeof(int));   // DWMWA_CLOAKED
        return v != 0;
    }

    public virtual bool Alive(nint h) => h != 0 && IsWindow(h) && WindowReader.IsWindowVisible(h) && !Cloaked(h);
    /// <summary>until.alive: IsWindow alone, where Alive also asks whether it can be seen.</summary>
    public virtual bool Exists(nint h) => IsWindow(h);
    public virtual bool Minimised(nint h) => IsIconic(h);
    /// <summary>Whether the program of the window does not answer: reading it would wait for that.</summary>
    internal virtual bool Hung(nint h) => IsHungAppWindow(h);

    /// <summary>Whether the user holds a mouse button now: something half dragged is not a finished move.</summary>
    public virtual bool Holding() => ((GetAsyncKeyState(1) | GetAsyncKeyState(2)) & 0x8000) != 0;

    public virtual Spot Pointer() {
        GetCursorPos(out var p);
        return p;
    }

    /// <summary>until.takes_over: whether a new window of the app is one to tell of, a dialog: it has the focus or a title bar.
    /// Menus have neither.</summary>
    public virtual bool TakesOver(nint h) => h == Foreground() || (WindowReader.GetWindowLongW(h, Style) & Caption) == Caption;

    /// <summary>Whether the mouse goes through the window: a shadow or an overlay, nothing to look at or click.</summary>
    public virtual bool ClickThrough(nint h) => (WindowReader.GetWindowLongW(h, ExStyle) & Transparent) != 0;

    /// <summary>Whether this is an open menu or list rather than a dialog: a tool window with neither title nor caption bar. Those of
    /// Office take the focus as a dialog does.</summary>
    public virtual bool Flyout(nint h) =>
        (WindowReader.GetWindowLongW(h, ExStyle) & ToolWindow) != 0 && (WindowReader.GetWindowLongW(h, Style) & Caption) != Caption && GetWindowTextLengthW(h) == 0;

    /// <summary>The menu that has come up in front, whatever program it is of, or 0: that of an icon in the notification area belongs
    /// to the program of the icon, and to no window of it. Either it has the focus itself, or a hidden window of its program has.</summary>
    /// <param name="before">The windows that were there already.</param>
    public virtual nint NewMenu(IReadOnlySet<nint> before, IReadOnlySet<int> mine) {
        nint front = Foreground();
        if (front == 0 || PidOf(front) is var pid && mine.Contains(pid)) return 0;
        bool Fits(nint h) => !before.Contains(h) && PidOf(h) == pid && Title(h) == ""
            && !Shell.Contains(ClassOf(h)) && !ClickThrough(h) && Alive(h) && WindowReader.WindowRect(h) is var r && r.Right - r.Left >= MenuPx && r.Bottom - r.Top >= MenuPx;
        return Fits(front) ? front : All().Find(h => Flyout(h) && Fits(h));
    }

    /// <summary>Whether h is a window a user would name: one with a place in the taskbar, not a popup of another.</summary>
    internal virtual bool IsMain(nint h) {
        int style = WindowReader.GetWindowLongW(h, ExStyle);
        if ((style & ToolWindow) != 0 || GetWindow(h, Owner) != 0 && (style & AppWindow) == 0) return false;
        return Title(h) != "" && !Shell.Contains(ClassOf(h)) && Alive(h);
    }

    /// <summary>The desktop, 0 if there is none. The taskbar and the notification area count as its popups: they are of the same process,
    /// and belong to no window. No main window, for nobody has it open.</summary>
    public virtual nint DesktopWindow() => GetShellWindow();

    /// <summary>Front to back.</summary>
    public virtual List<nint> MainWindows(IReadOnlySet<int> mine) => [.. All().Where(h => IsMain(h) && !mine.Contains(PidOf(h)))];

    internal virtual bool OnTop(nint h) => (WindowReader.GetWindowLongW(h, ExStyle) & TopMost) != 0;

    /// <summary>The window the user is at, else the one they were at last; 0 when none is open.</summary>
    public virtual nint FrontWindow(IReadOnlySet<int> mine) {
        nint root = OwnerOf(Foreground());
        if (root != 0 && IsMain(root) && !mine.Contains(PidOf(root))) return root;
        List<nint> now = [.. MainWindows(mine).Where(h => !Minimised(h))];
        // What stays on top of everything, such as the floating ball of a chat app, comes first wherever the user was.
        return now.Find(h => !OnTop(h)) is var h and not 0 ? h : now.FirstOrDefault();
    }

    /// <summary>The window h belongs to: h may be a menu or a dialog of it that has the focus. h itself when there is none.</summary>
    public virtual nint MainOf(nint h) {
        nint root = OwnerOf(h);
        if (root != 0 && IsMain(root)) return root;
        if (Shell.Contains(ClassOf(h))) return DesktopWindow() is var desktop and not 0 && PidOf(desktop) == PidOf(h) ? desktop : h;
        return All().Find(x => PidOf(x) == PidOf(h) && IsMain(x)) is var main and not 0 ? main : h;
    }

    /// <summary>windows.at: the top-level window at a point, or the one in front without one: also a menu or a dialog, or part of
    /// Windows itself.</summary>
    public virtual nint At(Spot? point = null) => (point is { } p ? WindowFromPoint(p) : Foreground()) is var h and not 0 ? RootOf(h) : 0;

    /// <summary>See Hands: whether the window at the point, or with the focus, belongs to one of the processes in mine.</summary>
    public virtual bool IsMine(Spot? point, IReadOnlySet<int> mine) => At(point) is var h and not 0 && mine.Contains(PidOf(h));

    /// <summary>Whether a window of the processes in mine may be at one of the points or between them. Rather yes than no: by the
    /// box around the points, and cloaked windows count, since the bar is cloaked while aside and may be about to return.
    /// Click-through ones (marks) do not.</summary>
    public virtual bool OursNear(IReadOnlyList<Spot> points, IReadOnlySet<int> mine) {
        int left = points.Min(p => p.X), right = points.Max(p => p.X), top = points.Min(p => p.Y), bottom = points.Max(p => p.Y);
        return All().Exists(h => {
            if (!mine.Contains(PidOf(h)) || ClickThrough(h)) return false;
            var r = WindowReader.WindowRect(h);
            return r.Left - Margin <= right && left <= r.Right + Margin && r.Top - Margin <= bottom && top <= r.Bottom + Margin;
        });
    }

    /// <summary>The integrity level of a process: 0x2000 for a usual one, 0x3000 as administrator. null if it cannot be told.</summary>
    internal static unsafe int? Integrity(int pid) {
        nint process = OpenProcess(0x1000, false, pid), token = 0;   // PROCESS_QUERY_LIMITED_INFORMATION
        try {
            if (process == 0 || !OpenProcessToken(process, 8, out token))   // TOKEN_QUERY
                return Marshal.GetLastPInvokeError() == 5 ? 0x3000 : null;   // access denied, so kept from us: another account's, or above us
            byte* label = stackalloc byte[256];
            if (!GetTokenInformation(token, 25, label, 256, out _)) return null;   // TokenIntegrityLevel
            nint sid = *(nint*)label;
            return *GetSidSubAuthority(sid, (uint)(*GetSidSubAuthorityCount(sid) - 1));
        } finally {
            if (token != 0) CloseHandle(token);
            if (process != 0) CloseHandle(process);
        }
    }

    /// <summary>Whether Windows keeps our input from the window: its process runs at a higher level than ours.</summary>
    public virtual bool Elevated(nint h) => Integrity(PidOf(h)) is int level && level > (Integrity(Environment.ProcessId) is int own and not 0 ? own : 0x2000);

    /// <summary>The processes of that name, also those of other accounts.</summary>
    internal virtual unsafe HashSet<int> Pids(string exe) {
        var found = new HashSet<int>();
        var entry = new ProcessEntry { Size = sizeof(ProcessEntry) };
        nint all = CreateToolhelp32Snapshot(2, 0);   // TH32CS_SNAPPROCESS
        for (bool more = Process32FirstW(all, &entry); more; more = Process32NextW(all, &entry))
            if (PyText.Lower(new string(entry.Exe)) == exe) found.Add(entry.Pid);
        CloseHandle(all);
        return found;
    }

    /// <summary>Whether the user is at a desktop of Windows' own that is kept from us: a permission prompt or the lock screen.</summary>
    internal virtual bool ShutOut() {
        nint h = OpenInputDesktop(0, false, 1);   // DESKTOP_READOBJECTS
        if (h != 0) CloseDesktop(h);
        return h == 0;
    }

    /// <summary>Whether Windows' permission prompt (UAC) is up: on its own desktop, or in front on ours when set so. The lock screen
    /// is none.</summary>
    public virtual bool AskingPermission() {
        const string Prompt = "consent.exe";
        if (ShutOut()) return Pids(Prompt).Count > 0;
        nint h = Foreground();
        return h != 0 && Process(h) is "" or "consent" && Pids(Prompt).Contains(PidOf(h));   // listing them takes longer
    }

    /// <summary>When the user, or we, last used the computer, as Clock.Now has it.</summary>
    public virtual double LastInput() {
        var info = new LastInputInfo { Size = 8 };
        GetLastInputInfo(ref info);
        return Clock.Now - unchecked(GetTickCount() - info.Time) / 1000.0;
    }

    /// <summary>desk.desktop_rect(): all screens together.</summary>
    public virtual Rect DesktopRect() => Input.Screens();

    /// <summary>The bounds of the screen that window h is on most.</summary>
    public virtual Rect ScreenOf(nint h) {
        var info = new MonitorInfo { Size = 40 };
        GetMonitorInfoW(WindowReader.MonitorFromWindow(h, 2), ref info);   // MONITOR_DEFAULTTONEAREST
        return info.Screen;
    }

    /// <summary>What is on the screen there. Our own windows are in it unless they were asked to stay out, see LiveEx.Shoot(). IOException if
    /// Windows gives none, as at a permission prompt.</summary>
    public virtual Picture Screenshot(Rect at) {
        int width = at.Right - at.Left, height = at.Bottom - at.Top;
        return WindowReader.Drawn(width, height, dc => {
            nint screen = WindowReader.GetDC(0);
            bool done = BitBlt(dc, 0, 0, width, height, screen, at.Left, at.Top, 0xCC0020);   // SRCCOPY
            _ = WindowReader.ReleaseDC(0, screen);
            if (!done) throw new IOException("screen grab failed");
        });
    }

    /// <summary>Where password fields are to be seen on that part of the screen, in any window. mine: see IsMine; our own windows
    /// are not in a screenshot, so what is under them is in sight there.</summary>
    public virtual List<Rect> PasswordFields(Connection shared, Rect at, IReadOnlySet<int> mine) {
        var found = new List<Rect>();
        foreach (nint h in All()) {
            var w = Alone(shared, h);
            var f = w.FrameRect();
            if (mine.Contains(PidOf(h)) || Math.Max(f.Left, at.Left) >= Math.Min(f.Right, at.Right) || Math.Max(f.Top, at.Top) >= Math.Min(f.Bottom, at.Bottom)
                || Cloaked(h) || Hung(h)) continue;
            w.Read();
            foreach (var r in w.SecretFields().Select(n => n.Rect)) {
                bool InSight(int x, int y) => At(new(x, y)) is var top && (top == h || top != 0 && mine.Contains(PidOf(top)));
                int[] ys = [r.Top + 1, r.Top + r.Bottom >> 1, r.Bottom - 2];
                if (((int[])[r.Left + 1, r.Left + r.Right >> 1, r.Right - 2]).Any(x => ys.Any(y => InSight(x, y)))) found.Add(r);
            }
        }
        return found;
    }

    /// <summary>To read one window without its popups.</summary>
    internal virtual WindowReader Alone(Connection shared, nint h) => new Single(this, shared, Halt, h);

    sealed class Single(Windows windows, Connection shared, Halt halt, nint hwnd) : Window(windows, shared, halt, hwnd) {
        public override List<nint> Tops() => [Hwnd];
    }

    /// <summary>The process name of the browser that opens links; "" if it cannot be told.</summary>
    public virtual string DefaultBrowser() {
        string? command;
        try {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            if (choice?.GetValue("ProgId") is not string ident) return "";
            using var open = Registry.ClassesRoot.OpenSubKey(ident + @"\shell\open\command");
            command = open?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        } catch (Exception e) when (FileErrors.Any(e)) {
            return "";
        }
        var found = Program().Match(command ?? "");
        return found.Success ? PyText.Lower(PyPath.SplitExt(PyPath.BaseName(found.Groups[1].Success ? found.Groups[1].Value : found.Groups[2].Value)).Root) : "";
    }

    [GeneratedRegex("""^(?:"([^"]+)"|(\S+))""")]
    private static partial Regex Program();

    /// <summary>Open a page in the default browser, or one of the Windows settings.</summary>
    public virtual void Browse(string url) => StartFile(url);

    /// <summary>os.startfile(what). Without Child.Starting: what it starts gets no handles of ours, and it takes until the user has
    /// answered if Windows asks them for permission.</summary>
    internal static void StartFile(string what) {
        if (ShellExecuteW(0, null, what, null, null, 1) > 32) return;   // SW_SHOWNORMAL
        var why = new Win32Exception(Marshal.GetLastPInvokeError());
        throw new IOException(why.Message, unchecked((int)0x80070000) | why.NativeErrorCode);
    }

    /// <summary>Wait for the window an app shows after it was started. 0 if none came or stop() said so.</summary>
    /// <param name="before">The main windows then.</param>
    /// <param name="was">The one in front then, or 0.</param>
    /// <param name="page">A page was opened in the browser of this process name, which may show it in a window it has.</param>
    public virtual nint Opened(IReadOnlySet<nint> before, nint was, IReadOnlySet<int> mine, Func<bool>? stop = null, string page = "") {
        nint New() => MainWindows(mine).Find(h => !before.Contains(h));
        double start = Clock.Now;
        while (Clock.Now - start is var took and < OpenS && stop?.Invoke() is not true) {
            if (New() is var first and not 0) {
                Input.Rest(0.5);   // a splash screen may give way to the real window
                return New() is var real and not 0 ? real : first;
            }
            nint now = FrontWindow(mine);
            if (now != 0 && (took >= SameS && now != was || page != "" && took >= PageS && ExeOf(now) == page)) return now;
            Input.Rest(0.15);
        }
        return 0;
    }

    /// <summary>windows.Window(base, h)</summary>
    public virtual Desk Window(Connection shared, nint h) =>
        h != 0 && h == DesktopWindow() ? new DesktopWindow(this, shared, Halt, h) { Send = Send } : new Window(this, shared, Halt, h) { Send = Send };

    /// <summary>One that NewMenu() found.</summary>
    public virtual Desk MenuWindow(Connection shared, nint h) => new MenuWindow(this, shared, Halt, h) { Send = Send };

    struct LastInputInfo {
        public int Size;
        public uint Time;
    }

    struct MonitorInfo {
        public int Size;
        public Rect Screen, Work;
        public int Flags;
    }

    unsafe struct ProcessEntry {   // PROCESSENTRY32W
        public int Size, Usage, Pid;
        public nuint Heap;
        public int Module, Threads, Parent, Priority, Flags;
        public fixed char Exe[260];
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetProcessDpiAwarenessContext(nint context);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetWindowTextW(nint h, [Out] char[] text, int room);
    [LibraryImport("user32")] private static partial int GetWindowTextLengthW(nint h);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetClassNameW(nint h, [Out] char[] text, int room);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowExW(nint parent, nint after, string? kind, string? title);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string? kind, string? title);
    [LibraryImport("user32")] private static partial nint GetWindow(nint h, uint which);
    [LibraryImport("user32")] private static partial nint GetShellWindow();
    [LibraryImport("user32")] private static partial nint WindowFromPoint(Spot p);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint h);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint h);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsHungAppWindow(nint h);
    [LibraryImport("user32")] private static partial short GetAsyncKeyState(int vk);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Spot p);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetLastInputInfo(ref LastInputInfo info);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32")] private static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseDesktop(nint h);
    [LibraryImport("dwmapi")] private static partial int DwmGetWindowAttribute(nint h, int attribute, out int value, int size);
    [LibraryImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint to, int x, int y, int width, int height, nint from, int left, int top, uint how);
    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint ShellExecuteW(nint h, string? verb, string what, string? args, string? cwd, int show);
    [LibraryImport("kernel32")] private static partial uint GetTickCount();
    [LibraryImport("kernel32", SetLastError = true)] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] path, ref int size);
    [LibraryImport("kernel32")] private static partial nint CreateToolhelp32Snapshot(uint what, uint pid);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool Process32FirstW(nint all, ProcessEntry* entry);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool Process32NextW(nint all, ProcessEntry* entry);
    [LibraryImport("advapi32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(nint token, int what, byte* to, int room, out int size);
    [LibraryImport("advapi32")] private static unsafe partial byte* GetSidSubAuthorityCount(nint sid);
    [LibraryImport("advapi32")] private static unsafe partial int* GetSidSubAuthority(nint sid, uint which);
}
