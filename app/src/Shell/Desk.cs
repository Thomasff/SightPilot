using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>Everything on the desktop, put together: passes messages between the core, the pages and the windows.
/// All of it runs on the window thread, except where the core calls in.</summary>
public class Desk : ApplicationContext {
    const uint Away = 60_000;   // ms without input after which the user counts as gone

    readonly App app;
    readonly SynchronizationContext ui;
    readonly ForegroundWatch foreground;
    readonly BarWindow bar;
    readonly ManagerWindow manager;
    readonly Marks marks;
    readonly Hotkeys hotkeys;
    readonly Tray tray;
    readonly Popup menus = new();
    readonly string? play;
    string phase = "idle";
    long? started;
    HashSet<string> wanting = [];
    bool working;                          // in the background
    bool counting;                         // down to an update
    string? hotkey, hold;                  // as the settings had them last
    string? hotkeyProblem, holdProblem;
    string theme;
    string language = Language.Now;
    string? modifier;     // of the double tap that calls up the bar
    bool holding;         // the right Ctrl key is for talking
    (string? modifier, bool holding, bool busy)? watched;
    int unsaved;   // changes to the memories the user has not decided on
    int running;   // commands in the background that may be changing something
    bool welcomed, barReady, listens;
    bool locked;           // the computer is
    bool touring, doing;   // the first steps are under way; they are at the first task
    readonly bool installed;
    readonly Dictionary<string, IDisposable> ways = [];   // where the core is clicking now

    /// <summary>For the executor, before it clicks.</summary>
    public StepAside Aside { get; }

    /// <param name="play">A scenario to play at once.</param>
    /// <param name="startup">Windows opened it: the bar is enough.</param>
    /// <param name="installed">So that Windows can.</param>
    public Desk(App app, string home, string web, string? play, bool startup, bool installed) {
        (this.app, this.play, this.installed) = (app, play, installed);
        ui = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        // Nothing runs in the core yet, so its settings can be read directly this once.
        var settings = app.Settings.Current;
        theme = (string?)settings["bar"]!["theme"] ?? "system";
        welcomed = (bool?)settings["welcomed"] ?? false;
        Captures.Hide((bool?)settings["capture"]?["hidden"] ?? false);

        var host = new WebHost(home, web);
        foreground = new();
        bar = new(host, foreground);
        manager = new(host, foreground, home, Dark);
        marks = new(foreground, () => [bar.OnScreen ? bar.Area : default, doing && manager.Covers ? manager.Bounds : default],
            () => hotkeys!.Presence.Last(Presence.System));
        Aside = new(bar, manager, marks);
        hotkeys = new();
        tray = new(menus, () => Dark);

        bar.Page.Received += m => FromPage(bar.Page, m);
        manager.Page.Received += m => FromPage(manager.Page, m);
        bar.Page.Broken += why => {
            tray.Toast(Texts.PageBroken, why);
            manager.Open(null, quiet: true);   // it says the same, with room for it and a way to try again
        };
        bar.Moved += to => Send(new() { ["type"] = "settings.set", ["patch"] = new JsonObject { ["bar"] = new JsonObject { ["position"] = to } } });
        bar.Unfocused += () => bar.Page.Send(new() { ["type"] = "host.unfocused" });
        bar.Returning += () => {
            // The first steps are what the user looks at, whatever they were in before.
            if (!touring || !manager.Covers) return;
            if (doing) manager.KeepClear(foreground.Last);
            manager.HoldFront();
            Native.OnTop(bar.Handle, true);   // before it as ever
        };
        manager.Activated += (_, _) => {
            if (doing) Native.OnTop(bar.Handle, true);
        };
        bar.Toggled += WatchPresses;
        menus.Toggled += WatchPresses;
        bar.SystemChanged += () => {
            marks.ScreensChanged();
            tray.Show();
            manager.SetLook(Dark);
        };
        marks.Closed += id => Send(new() { ["type"] = "mark.closed", ["id"] = id });
        hotkeys.Called += () => Call(toggle: true);
        hotkeys.TalkNear += on => {
            if (welcomed && !(on && locked)) Send(new() { ["type"] = "mic.near", ["on"] = on });
            // Too short to count, which the first steps tell of.
            if (!on && touring) manager.Page.Send(new() { ["type"] = "host.talk", ["on"] = false });
        };
        hotkeys.TalkStarted += waited => {
            if (locked || !ReadyForUser()) return;
            ShowBar();
            bar.Page.Send(new() { ["type"] = "host.talk", ["on"] = true, ["waited"] = waited });
        };
        hotkeys.TalkEnded += cancel => bar.Page.Send(new() { ["type"] = "host.talk", ["on"] = false, ["cancel"] = cancel });
        hotkeys.Stopped += () => Send(new() { ["type"] = "stop" });
        hotkeys.Pressed += OnPress;
        tray.Clicked += () => manager.Open(null, quiet: false);
        tray.Called += () => Call();
        tray.Noticed += ShowBar;
        tray.Opened += tab => manager.Open(new JsonObject { ["tab"] = tab }, quiet: false);
        tray.Played += Play;
        tray.SteppingAside += ShowSteppingAside;
        tray.Toured += () => {
            Send(new() { ["type"] = "settings.set", ["patch"] = new JsonObject { ["tour"] = "try", ["hints"] = new JsonArray() } });
            manager.Open(null, quiet: false);
        };
        manager.Shut += () => {
            // They would go on unseen.
            if (touring) Send(new() { ["type"] = "settings.set", ["patch"] = new JsonObject { ["tour"] = "off" } });
        };
        tray.Quit += Quit;

        foreground.Changed += TellTarget;
        foreground.Changed += Accompany;
        SystemEvents.SessionSwitch += OnSession;   // comes on this thread

        app.Hub.Failed += Log.Write;
        app.Hub.Event += FromCore;
        // The core's current state, the way a page gets it.
        app.Hub.Receive(new() { ["type"] = "hello" }, FromCore);
        app.Hub.Receive(new() { ["type"] = "dev.list", ["req"] = 0 }, r => {
            if (r["data"]?.DeepClone() is JsonArray list) ui.Post(_ => tray.SetDemos(list), null);
        });

        TellTarget();

        bar.Show();
        bar.Page.Start();
        if (startup && welcomed) ShowBar();
        else if (play is null) manager.Open(null, quiet: false);
    }

    bool Dark => theme == "system" ? Theme.AppsDark : theme == "dark";

    bool Busy => phase is "working" or "paused" or "asking" or "error";

    void Send(JsonObject message) => app.Hub.Receive(message, _ => { });

    // ---------- from the core ----------

    // On the core's queue. Turned into text there, since the message may change once this returns; posted in order.
    void FromCore(JsonObject message) {
        string json = message.ToJsonString(Hub.Json);
        bool ours = (string?)message["type"] is "way" or "way.shot" or "way.done" or "mark.hold";
        ui.Post(_ => {
            if (!ours) {
                bar.Page.SendText(json);
                manager.Page.SendText(json);
            }
            Follow(JsonNode.Parse(json)!.AsObject());
        }, null);
    }

    void Follow(JsonObject m) {
        switch ((string?)m["type"]) {
            case "status": OnStatus(m["status"]!); break;
            case "settings": OnSettings(m["settings"]!); break;
            case "confirms":
                bool asked = Aside.Confirming;
                Aside.Confirming = m["confirms"]!.AsArray().Any(c => (bool?)c!["draft"] != true);
                if (Aside.Confirming && !asked) ShowBar();   // work in the background asks without a task
                break;
            case "jobs": OnJobs(m["jobs"]!.AsArray()); break;
            case "runs": running = m["runs"]!.AsArray().Count(r => !(bool)r!["reads"]!); break;
            case "memory.draft": unsaved = m["changes"]!.AsArray().Count; break;
            case "mark": marks.Show(m["mark"]!.AsObject()); break;
            case "mark.clear": marks.Clear((string?)m["id"]); break;
            case "mark.hold": marks.Hold((bool)m["on"]!); break;
            case "way": MakeWay((string)m["id"]!, m["path"]!.AsArray()); break;
            case "way.shot": Hide((string)m["id"]!); break;
            case "way.done": EndWay((string?)m["id"]); break;
            case "update":
                bool counts = (string?)m["state"] == "counting";
                if (counts && !counting) ShowBar();   // there it can be stopped
                counting = counts;
                break;
            case "toast":
                // Someone at the computer has the bar to look at.
                if (hotkeys.Presence.IdleMs >= Away) tray.Toast((string?)m["title"] ?? "SightPilot", (string?)m["text"] ?? "");
                break;
            case "panel":
                var panel = m["panel"]!;
                if ((string?)panel["do"] == "open") manager.Open(panel["page"], quiet: true);
                else if ((string?)panel["do"] == "expand") ShowBar();
                break;
        }
    }

    /// <summary>The core is about to use the mouse there.</summary>
    async void MakeWay(string id, JsonArray path) {
        menus.Close();
        IDisposable? way = null;
        try {
            way = await Aside.Clear([.. path.Select(p => new Point((int)p![0]!, (int)p[1]!))]);
        } catch (Exception e) {
            Log.Write(e);
        }
        if (way is not null) ways[id] = way;
        Send(new() { ["type"] = "way.clear", ["id"] = id, ["ok"] = way is not null });
    }

    /// <summary>The core is about to take a picture of the whole screen.</summary>
    void Hide(string id) {
        ways[id] = Captures.Shot();
        Send(new() { ["type"] = "way.clear", ["id"] = id, ["ok"] = true });
    }

    /// <param name="id">Null for all: the core is gone.</param>
    void EndWay(string? id) {
        foreach (string k in ways.Keys.Where(k => id is null || k == id).ToList()) {
            ways.Remove(k, out var way);
            way!.Dispose();
        }
    }

    /// <summary>The window a task starts in is the one the user was at last.</summary>
    void TellTarget() {
        if (foreground.Last != 0) Send(new() { ["type"] = "target", ["hwnd"] = (long)foreground.Last });
    }

    /// <summary>The first steps stay in view through the first task, beside the window it is in.</summary>
    void Accompany() {
        if (doing) manager.KeepClear(foreground.Last);
    }

    /// <summary>The bar comes when one of them has something new for the user to answer.</summary>
    void OnJobs(JsonArray jobs) {
        var now = jobs.Where(j => (string?)j!["state"] == "offer" || (string?)j["state"] == "asking" && j["question"] is not null)
            .Select(j => $"{j!["conversation"]} {j["id"]} {j["state"]}").ToHashSet();
        bool news = !now.IsSubsetOf(wanting);
        wanting = now;
        // Stopping reaches those of the open conversation: the others say where they are from.
        working = jobs.Any(j => (string?)j!["state"] is "working" or "queued" or "asking" && j["from"] is null);
        if (news) ShowBar();
        WatchKeys();
    }

    void OnStatus(JsonNode s) {
        string now = (string?)s["phase"] ?? "idle";
        long? since = (long?)s["startedAt"];
        // The bar comes with a new task, and when the user is needed. In between, hidden stays hidden.
        bool news = now != phase && now is "asking" or "error" || now == "working" && since != started;
        if (now != phase) tray.Show(now);
        (phase, started) = (now, since);
        marks.Needed = now == "asking" || now is "working" or "paused" && (bool?)s["guiding"] == true;
        if (news) ShowBar();
        if (doing) manager.KeepClear(foreground.Last);   // which may have grown or been moved
        WatchKeys();
    }

    void OnSettings(JsonNode s) {
        theme = (string?)s["bar"]!["theme"] ?? "system";
        welcomed = (bool?)s["welcomed"] ?? false;
        string? tour = (string?)s["tour"];
        if (!barReady) tour = null;   // left over from the last time; the bar gives it up
        var (toured, did) = (touring, doing);
        touring = tour is not (null or "off");
        doing = tour == "do";
        Captures.Hide((bool?)s["capture"]?["hidden"] ?? false);
        marks.Fades = (bool?)s["marks"]?["fade"] ?? true;
        manager.SetLook(Dark);
        if (Language.Now != language) {
            language = Language.Now;
            bar.Text = Texts.BarTitle;
            tray.Show();
        }
        // Also as the task begins: the user's window has just come before it, with the keyboard back from the bar.
        if (touring && !toured || doing && !did) manager.Open(null, quiet: true);
        manager.Pin(doing);
        if (doing) {
            manager.KeepClear(foreground.Last);
            if (!did) Native.OnTop(bar.Handle, true);   // before it as ever
        }
        if (toured && !touring) {
            manager.Dismiss();
            ShowBar();   // which tells how to go on with what was skipped
        }
        if (did && !doing) manager.GoBack();
        bar.MoveTo(s["bar"]!["position"]!.DeepClone().AsObject());
        SetKeys(s["hotkey"]!, s["mic"]!["hold"]!);
        // Whoever has it listen all the time has to see that it does.
        bool hears = welcomed && (bool)s["mic"]!["enabled"]!;
        if (hears && !listens) ShowBar();
        listens = hears;
    }

    void SetKeys(JsonNode call, JsonNode talk) {
        // After a failure, saving again tries again.
        bool callChanged = call.ToJsonString() != hotkey || hotkeyProblem is not null;
        bool talkChanged = talk.ToJsonString() != hold || holdProblem is not null;
        if (!callChanged && !talkChanged) return;
        (hotkey, hold) = (call.ToJsonString(), talk.ToJsonString());
        var was = (hotkeyProblem, holdProblem);
        if (callChanged) hotkeyProblem = Register(call, hotkeys.Register);
        if (talkChanged) holdProblem = Register(talk, hotkeys.RegisterHold);
        if ((hotkeyProblem, holdProblem) != was) {
            TellHotkey();
            if ((hotkeyProblem ?? holdProblem) is { } problem && !manager.Covers) tray.Toast(Texts.KeysTitle, problem);
        }
        modifier = (string?)call["kind"] == "double" ? (string?)call["key"] ?? "Ctrl" : null;
        holding = (string?)talk["kind"] == "key";
        WatchKeys();
    }

    /// <returns>What is wrong with it, for the user.</returns>
    static string? Register(JsonNode wanted, Func<Combo?, bool> register) {
        string? combo = (string?)wanted["kind"] == "combo" ? (string?)wanted["keys"] ?? "" : null;
        var parsed = combo is null ? null : Combo.Parse(combo);
        bool registered = register(parsed);
        return combo is not null && parsed is null ? string.Format(Texts.KeysUnread, combo)
            : !registered ? string.Format(Texts.KeysTaken, combo) : null;
    }

    void TellHotkey() => manager.Page.Send(new() { ["type"] = "host.hotkey", ["problem"] = hotkeyProblem, ["hold"] = holdProblem });

    void WatchPresses() => hotkeys.WatchPresses(bar.OnScreen || menus.IsOpen);

    void WatchKeys() {
        var now = (modifier, holding, Busy || working);
        if (now == watched) return;
        watched = now;
        hotkeys.Watch(modifier, holding, Busy || working);   // double Esc only means something while there is something to stop
    }

    // ---------- from the pages ----------

    void FromPage(WebPage page, JsonObject m) {
        string type = (string?)m["type"] ?? "";
        try {
            switch (type) {
                case "hello":
                    app.Hub.Receive(m, r => ToPage(page, r));
                    if (page == bar.Page) OnBarReady();
                    else ui.Post(_ => {
                        manager.PageReady();
                        TellHotkey();
                    }, null);
                    break;
                case "host.size" when page == bar.Page:
                    bar.SetSize(new((float)m["left"]!, 0, (float)m["width"]!, (float)m["height"]!), (float)m["widest"]!, (float)m["middle"]!);
                    break;
                case "host.drag" when page == bar.Page: bar.StartDrag(); break;
                case "host.focus" when page == bar.Page: bar.Focus((bool)m["on"]!); break;
                case "host.hide": bar.Dismiss(); break;
                case "host.bar": Call(); break;
                case "host.manager": manager.Open(m["page"], quiet: false); break;
                case "host.close": manager.Dismiss(); break;
                case "host.pick-folder": PickFolder(page, m); break;
                case "host.app-icon": SendIcon(page, m); break;
                case "host.startup": AnswerStartup(page, m); break;
                case "host.open": OpenLink(page, m); break;
                case "host.open-file" or "host.file-menu": OnFile(page, m, menu: type == "host.file-menu"); break;
                case "conversation.open" when page == manager.Page:
                    app.Hub.Receive(m, r => {
                        ToPage(page, r);
                        // The user wants to go on with it, and that happens in the bar.
                        if (r["error"] is null) ui.Post(_ => Call(), null);
                    });
                    break;
                default:
                    if (!type.StartsWith("host.")) app.Hub.Receive(m, r => ToPage(page, r));
                    break;
            }
        } catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException) {
            Log.Write($"A bad message from a page, {type}: {e.Message}");
        }
    }

    void ToPage(WebPage page, JsonObject reply) {
        string json = reply.ToJsonString(Hub.Json);
        ui.Post(_ => page.SendText(json), null);
    }

    void OnBarReady() {
        bar.TellSide();
        if (barReady) return;
        barReady = true;
        if (play is not null) Play(play);
    }

    void PickFolder(WebPage page, JsonObject m) {
        using var dialog = new FolderBrowserDialog { Description = Texts.PickFolder, UseDescriptionForTitle = true };
        string? path = dialog.ShowDialog(page.FindForm()) == DialogResult.OK ? dialog.SelectedPath : null;
        page.Send(new() { ["type"] = "reply", ["req"] = m["req"]?.DeepClone(), ["data"] = path });
    }

    void OpenLink(WebPage page, JsonObject m) {
        var answer = new JsonObject { ["type"] = "reply", ["req"] = m["req"]?.DeepClone(), ["data"] = null };
        try {
            Links.Open((string)m["url"]!);
        } catch (UserError e) {
            answer["error"] = e.Message;
        }
        page.Send(answer);
    }

    /// <summary>Tells whether Windows opens us, after changing that if the page asks to. Null if we are not installed.</summary>
    void AnswerStartup(WebPage page, JsonObject m) {
        var answer = new JsonObject { ["type"] = "reply", ["req"] = m["req"]?.DeepClone(), ["data"] = null };
        try {
            if (installed) {
                if (m["on"] is { } on) Startup.Set((bool)on);
                if ((bool?)m["windows"] == true) Startup.OpenWindowsSettings();
                answer["data"] = Startup.State;
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or Win32Exception) {
            Log.Write(e);
            answer["error"] = e.Message;
        }
        page.Send(answer);
    }

    /// <summary>Opens a file a page names, or puts up what else can be done with it. The answer comes when that is over.</summary>
    async void OnFile(WebPage page, JsonObject m, bool menu) {
        void Answer(string? problem) {
            var answer = new JsonObject { ["type"] = "reply", ["req"] = m["req"]?.DeepClone(), ["data"] = null };
            if (problem is not null) answer["error"] = problem;
            page.Send(answer);
        }
        try {
            string named = (string)m["path"]!;
            string path = await Task.Run(() => LocalFiles.Find(named));
            if (!menu) {
                LocalFiles.Open(path);
                Answer(null);
                return;
            }
            var at = page.PointToScreen(new((int)(double)m["x"]!, (int)(double)m["y"]!));
            FileMenu.Show(menus, path, (string?)m["workspace"], at, Dark, Answer);
            if (page == manager.Page) menus.TakeKeyboard();
        } catch (UserError e) {
            Answer(e.Message);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or NullReferenceException or ArgumentException) {
            Log.Write(e);
            Answer(Texts.FileNotOpened);
        }
    }

    async void SendIcon(WebPage page, JsonObject m) =>
        ToPage(page, new() { ["type"] = "reply", ["req"] = m["req"]?.DeepClone(), ["data"] = await OtherApps.Icon((string)m["app"]!) });

    // ---------- from the user ----------

    /// <summary>Nothing is listened to while the computer is locked, and what is being held then is thrown away: letting go of the key
    /// may not be seen any more.</summary>
    void OnSession(object sender, SessionSwitchEventArgs e) {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
        locked = marks.Locked = e.Reason == SessionSwitchReason.SessionLock;
        if (locked) bar.Page.Send(new() { ["type"] = "host.talk", ["on"] = false, ["cancel"] = true });
        Send(new() { ["type"] = "mic.locked", ["on"] = locked });
    }

    /// <summary>Another start of the app. May be called from any thread.</summary>
    public void Wake() => ui.Post(_ => {
        if (welcomed) ShowBar();
        manager.Open(null, quiet: false);
    }, null);

    void ShowBar() {
        if (bar.Page.IsBroken) bar.Page.Start();
        bar.Appear();
    }

    /// <summary>The first-run page comes first; opens it when that is still to be done.</summary>
    bool ReadyForUser() {
        if (!welcomed) manager.Open(null, quiet: false);
        return welcomed;
    }

    /// <param name="toggle">Also puts it away, where its input box is open already.</param>
    void Call(bool toggle = false) {
        if (!ReadyForUser()) return;
        ShowBar();
        JsonObject m = new() { ["type"] = "host.input" };
        if (toggle) m["toggle"] = true;
        bar.Page.Send(m);
    }

    async void OnPress(Point at) {
        if (menus.Covers(at)) return;
        menus.Close();
        if (!bar.OnScreen || Native.IsAt(bar.Handle, at)) return;
        if (Native.GetForegroundWindow() == bar.Handle) {
            // A press that leaves the keyboard here was on something that helps typing, like the input method's list.
            await Task.Delay(150);
            if (bar.IsDisposed || Native.GetForegroundWindow() == bar.Handle) return;
        }
        bar.Page.Send(new() { ["type"] = "host.outside" });
    }

    void Play(string name) => Send(new() { ["type"] = "dev.play", ["name"] = name });

    async void ShowSteppingAside() {
        ShowBar();
        await Task.Delay(400);
        // Once, then a run of three, which keeps it away until the last.
        foreach (int pause in (int[])[1500, 300, 300, 300]) {
            using (var way = await Aside.Clear(new Point(bar.Area.Left + bar.Area.Width / 2, bar.Area.Top + bar.Area.Height / 2))) {
                if (way is null) {
                    tray.Toast(Texts.AsideNo, Texts.AsideWhy);
                    return;
                }
                await Task.Delay(300);   // where the click would be
            }
            await Task.Delay(pause);
        }
    }

    /// <summary>On the core's queue. Has the installer replace this program, which it waits for and starts again.</summary>
    public void Install(string setup) => ui.Send(_ => {
        try {
            Process.Start(new ProcessStartInfo(setup, "/SILENT /SP- /NORESTART /update=1"))!.Dispose();
        } catch (Win32Exception e) {
            throw new UserError(string.Format(Texts.UpdateNotStarted, e.Message));
        }
        ExitThread();
    }, null);

    async void Quit() {
        if (unsaved > 0 && MessageBox.Show(string.Format(Texts.QuitUnsaved, unsaved), "SightPilot",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (Busy) {
            // What goes on in the background can be gone on with next time, unlike after a stop of the user's.
            _ = app.Hub.Receive(new() { ["type"] = "stop", ["quitting"] = true }, _ => { });
            for (int i = 0; Busy && i < 20; i++) await Task.Delay(100);   // what it leaves running is told before that it stopped
        }
        if (running > 0 && MessageBox.Show(Texts.QuitRunning, "SightPilot",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        ExitThread();
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            app.Hub.Event -= FromCore;
            SystemEvents.SessionSwitch -= OnSession;
            foreground.Changed -= TellTarget;
            foreground.Changed -= Accompany;
            tray.Dispose();
            hotkeys.Dispose();
            marks.Dispose();
            menus.Dispose();
            foreground.Dispose();
            bar.Dispose();
            manager.Dispose();
        }
        base.Dispose(disposing);
    }
}
