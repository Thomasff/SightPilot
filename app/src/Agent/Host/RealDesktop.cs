using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>The real one: host.Desktop. The hooks and the desktop thread start with the first task. On the loop.</summary>
/// <param name="windows">Has the same halt. Whatever is asked of windows, and what starts apps, goes through these two.</param>
public sealed partial class RealDesktop(Halt halt, Windows windows, Apps apps) : IDesktop {
    const int PromptMs = 200;    // between two looks whether Windows asks for permission

    readonly Halt halt = halt;
    DesktopThread? pool;
    Connection? shared;
    IReadOnlySet<int> mine = new HashSet<int>();
    Hands? watching;
    CancellationTokenSource? guard;
    (string Url, string Name, bool English)? primed;
    double letGo;

    /// <summary>With the start menu read ahead.</summary>
    public static RealDesktop Create() {
        var halt = new Halt();
        var windows = new Windows(halt);
        var apps = new Apps(windows);
        apps.Warm();
        return new(halt, windows, apps);
    }

    /// <summary>What connects to UI Automation, on the desktop thread, what hooks the input, and what makes the sound. No test does
    /// any of it.</summary>
    internal Func<Connection> Connect = Connection.Start;
    internal Func<Hands, Hands> Hook = hands => hands.Start();
    internal Action Ring = () => PlaySoundW("SystemExclamation", 0, 0x10001);   // SND_ALIAS | SND_ASYNC. Without a sound device it fails

    /// <summary>Text that never goes to the model. real.PRIVATE</summary>
    internal static IReadOnlyList<string> Private =>
        [Environment.GetEnvironmentVariable("USERNAME") is { Length: > 0 } name ? name : @"C:\Users", @"C:\Users", @"c:\users"];

    public async Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) {
        if (shared is null) {
            pool ??= new DesktopThread();
            shared = await pool.Run(Connect);
        }
        var personal = !setup.ContainsKey("guard") || Replies.Truthy(setup["guard"]) ? Private : [];
        shared.Me = personal.Count > 0 ? Connection.User : "";
        var ours = new HashSet<int> { Environment.ProcessId };
        if (setup["pids"] is JsonArray pids) ours.UnionWith(pids.Select(p => p!.GetValue<int>()));
        mine = ours;
        nint at = target ?? 0;
        at = !windows.Alive(at) || ours.Contains(windows.PidOf(at)) ? windows.FrontWindow(ours) : windows.MainOf(at);   // an open menu may have been in front
        Tools? tools = null;
        string? home = null;
        if (setup["home"]?.GetValueKind() == JsonValueKind.String && setup["home"]!.GetValue<string>() is { Length: > 0 } folder) {
            home = PyPath.NormPath(folder);
            Directory.CreateDirectory(home);
            tools = ui.Tools();
        }
        Task<Reply> Judge(IReadOnlyList<JsonObject> messages, string think, CancellationToken cancel = default) =>
            model.Ask(messages, think, purpose: "aim", cancel: cancel);
        var ex = new LiveEx(pool, windows, halt, shared, at, ui, new() {
            Tools = tools, Home = home, Judge = Judge, Apps = apps, Mine = ours, Personal = personal,
            Shell = tools is null ? null : ui.Shell(tools), Crew = tools is null ? null : ui.Crew(), Skills = ui.Skills(), Guides = ui.Guides, Notes = ui.Notes,
        });
        if (primed != (model.Url, model.Name, Lang.En)) {
            primed = (model.Url, model.Name, Lang.En);
            _ = Prime();
            async Task Prime() {
                await Task.Yield();
                await DeskEx.Prime(Judge);
            }
        }
        halt.Clear();
        return ex;
    }

    public string App(nint h) => windows.Alive(h) ? windows.ExeOf(h) : "";

    public void Watch(Session session, TaskExecutor ex, Func<bool> asking) {
        var live = (LiveEx)ex;
        void Touched(string kind, Touch info) {
            if (asking()) {   // the user may look around before they decide
                Free();
                return;
            }
            bool moved = kind == Hands.Moved;
            session.Grab(moved ? null : live.Touch(kind, info), live.Elsewhere(kind, info), moved);
            if (session.Paused) Halt();   // again: it may have been lifted since, as the task was about to carry on
            else Free();   // resting: the user's hands are their own, ours are free again
        }
        watching = Hook(new Hands(Loop.Here, halt, Touched, () => session.Stop(), null, point => windows.IsMine(point, mine)));
        _ = Prompts(session, (guard = new()).Token);
    }

    /// <summary>Has the session know of Windows' permission prompts.</summary>
    async Task Prompts(Session session, CancellationToken over) {
        await Task.Yield();
        while (!over.IsCancellationRequested) {
            session.Cover(windows.AskingPermission());
            await Task.Delay(PromptMs, over).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public void Chime() => Ring();

    public double? Touched() => windows.LastInput() is var at && at > letGo + 0.5 ? at : null;

    public void Unwatch() {
        watching?.Dispose();
        watching = null;
        guard?.Cancel();
        guard = null;
        Halt();   // nothing of the ended task may still be typed; the next one lifts this
        letGo = Clock.Now;
    }

    public void Halt() => halt.Set();

    public void Free() => halt.Clear();

    [LibraryImport("winmm", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySoundW(string sound, nint module, uint flags);
}
