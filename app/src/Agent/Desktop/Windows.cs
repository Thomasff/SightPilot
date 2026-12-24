namespace SightPilot.Agent.Desktop;

/// <summary>The windows of all programs: windows.py, the functions of desk.py about windows in general, and the few system calls that
/// office.py and until.py make there. An object, and virtual, only so that tests can stand in for it. mine: the process ids of
/// the assistant itself. A window handle is a mere number to whoever asks.</summary>
public class Windows(Halt halt) {
    protected Halt Halt => halt;

    public virtual string Title(nint h) => throw new NotImplementedException();
    /// <summary>desk.exe_of: lower case, without .exe; "" if it cannot be read.</summary>
    public virtual string ExeOf(nint h) => throw new NotImplementedException();
    public virtual int PidOf(nint h) => throw new NotImplementedException();
    /// <summary>desk.foreground: 0 for a moment while it changes.</summary>
    public virtual nint Foreground() => throw new NotImplementedException();
    /// <summary>GetAncestor(h, GA_ROOT)</summary>
    public virtual nint RootOf(nint h) => throw new NotImplementedException();
    /// <summary>desk.root_of(n): the top-level window a node is in, or 0.</summary>
    public virtual nint RootOf(Node n) => throw new NotImplementedException();

    public virtual bool Alive(nint h) => throw new NotImplementedException();
    /// <summary>until.alive: IsWindow alone, where Alive also asks whether it can be seen.</summary>
    public virtual bool Exists(nint h) => throw new NotImplementedException();
    public virtual bool Minimised(nint h) => throw new NotImplementedException();
    /// <summary>Whether the user holds a mouse button now.</summary>
    public virtual bool Holding() => throw new NotImplementedException();
    public virtual Spot Pointer() => throw new NotImplementedException();
    /// <summary>until.takes_over</summary>
    public virtual bool TakesOver(nint h) => throw new NotImplementedException();

    public virtual List<nint> MainWindows(IReadOnlySet<int> mine) => throw new NotImplementedException();
    public virtual nint FrontWindow(IReadOnlySet<int> mine) => throw new NotImplementedException();
    public virtual nint MainOf(nint h) => throw new NotImplementedException();
    /// <summary>windows.at: the top-level window at a point, or the one in front without one.</summary>
    public virtual nint At(Spot? point = null) => throw new NotImplementedException();
    public virtual bool IsMine(Spot? point, IReadOnlySet<int> mine) => throw new NotImplementedException();
    public virtual bool OursNear(IReadOnlyList<Spot> points, IReadOnlySet<int> mine) => throw new NotImplementedException();
    /// <summary>Whether its program runs as administrator and ours does not.</summary>
    public virtual bool Elevated(nint h) => throw new NotImplementedException();
    public virtual bool AskingPermission() => throw new NotImplementedException();
    /// <summary>When the user, or we, last used the computer, as Clock.Now has it.</summary>
    public virtual double LastInput() => throw new NotImplementedException();

    public virtual Rect ScreenOf(nint h) => throw new NotImplementedException();
    public virtual Picture Screenshot(Rect at) => throw new NotImplementedException();
    public virtual List<Rect> PasswordFields(Connection shared, Rect at, IReadOnlySet<int> mine) => throw new NotImplementedException();

    public virtual string DefaultBrowser() => throw new NotImplementedException();
    public virtual void Browse(string url) => throw new NotImplementedException();
    /// <summary>The window an app shows after it was started; 0 if none came.</summary>
    public virtual nint Opened(IReadOnlySet<nint> before, nint was, IReadOnlySet<int> mine, Func<bool>? stop = null, string page = "") => throw new NotImplementedException();
    /// <summary>windows.Window(base, h)</summary>
    public virtual Desk Window(Connection shared, nint h) => throw new NotImplementedException();
}

/// <summary>What the start menu has.</summary>
public class Apps(Windows windows) {
    protected Windows Windows => windows;
    public virtual void Warm() => throw new NotImplementedException();
    public virtual List<(string Name, string Id)> Find(string name) => throw new NotImplementedException();
    public virtual List<string> Near(string name) => throw new NotImplementedException();
    public virtual void Start(string id) => throw new NotImplementedException();
}
