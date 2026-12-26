using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>What the pages share: one browser, and the folder they are served from.</summary>
public class WebHost(string home, string web) {
    // .example never exists as a real site, and nothing is looked up for it.
    const string HostName = "sightpilot.example";
    public const string Origin = "https://" + HostName;

    Task<CoreWebView2Environment>? environment;

    public string Web => web;

    public Task<CoreWebView2Environment> Environment() {
        if (environment is not null) return environment;
        string data = Path.Combine(home, "webview2");
        try {
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "writable"), "");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // The browser would put up a dialog of its own and wait for it.
            Log.Write(e);
            throw new UserError(string.Format(Texts.DataLocked, data));
        }
        return environment = CoreWebView2Environment.CreateAsync(null, data);
    }

    /// <summary>After the browser went away or did not start; the next page starts a new one.</summary>
    public void Forget() => environment = null;

    public void Map(CoreWebView2 core) =>
        core.SetVirtualHostNameToFolderMapping(HostName, web, CoreWebView2HostResourceAccessKind.DenyCors);
}

/// <summary>One of our pages. It can only show our own files and only talks through messages.</summary>
public class WebPage : Panel {
    const int CrashesAllowed = 3;   // within a minute
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);   // for the browser to start

    readonly WebHost host;
    readonly string file;
    readonly Color back;
    readonly Queue<long> crashes = [];
    WebView2? view;
    Control? notice;

    /// <summary>A message from the page.</summary>
    public event Action<JsonObject>? Received;

    /// <summary>Raised when the page cannot be shown, with the reason.</summary>
    public event Action<string>? Broken;

    public bool IsBroken { get; private set; }

    public WebPage(WebHost host, string file, Color back) {
        (this.host, this.file, this.back) = (host, file, back);
        Dock = DockStyle.Fill;
        BackColor = back == Color.Transparent ? Color.Black : back;
    }

    public async void Start() {
        IsBroken = false;
        notice?.Dispose();
        notice = null;
        try {
            string path = Path.Combine(host.Web, file);
            if (!File.Exists(path)) throw new UserError(string.Format(Texts.PageMissing, path));
            var v = view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = back };
            Controls.Add(v);
            await v.EnsureCoreWebView2Async(await host.Environment()).WaitAsync(Patience);
            if (v != view) return;
            Prepare(v.CoreWebView2);
            v.CoreWebView2.Navigate(Address);
        } catch (Exception e) when (!IsDisposed) {
            Log.Write(e);
            host.Forget();
            Fail(e switch {
                UserError => e.Message,
                WebView2RuntimeNotFoundException => Texts.NoWebView,
                TimeoutException => Texts.PageSilent,
                _ => string.Format(Texts.PageFailed, e.Message),
            }, e is WebView2RuntimeNotFoundException);
        }
    }

    string Address => $"{WebHost.Origin}/{file}";

    /// <summary>Whether a URL is this page; the part after # is the page's own business.</summary>
    bool IsThis(string uri) => uri.Split('#')[0].Equals(Address, StringComparison.OrdinalIgnoreCase);

    void Prepare(CoreWebView2 core) {
        host.Map(core);
        bool debug = Native.Capturable;
        var s = core.Settings;
        s.AreDevToolsEnabled = s.AreDefaultContextMenusEnabled = s.AreBrowserAcceleratorKeysEnabled = debug;
        s.IsZoomControlEnabled = s.IsPinchZoomEnabled = s.IsSwipeNavigationEnabled = false;
        s.IsStatusBarEnabled = s.IsBuiltInErrorPageEnabled = s.AreHostObjectsAllowed = false;
        s.IsGeneralAutofillEnabled = s.IsPasswordAutosaveEnabled = false;

        core.NavigationStarting += (_, e) => e.Cancel = !IsThis(e.Uri);
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += (_, e) => {
            if (!IsThis(e.Source)) return;
            JsonObject? m = null;
            try {
                m = JsonNode.Parse(e.WebMessageAsJson) as JsonObject;
            } catch (JsonException) { }
            if (m is null) return;
            // Not from inside the browser's callback: a dialog opened there would block the page.
            BeginInvoke(() => Received?.Invoke(m));
        };
        core.ProcessFailed += (_, e) => BeginInvoke(() => Recover(e.ProcessFailedKind));
    }

    void Recover(CoreWebView2ProcessFailedKind kind) {
        Log.Write($"{file}: {kind}");
        bool all = kind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
        if (!all && kind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
        long now = Stopwatch.GetTimestamp();
        while (crashes.Count > 0 && Stopwatch.GetElapsedTime(crashes.Peek(), now).TotalMinutes > 1) crashes.Dequeue();
        crashes.Enqueue(now);
        if (crashes.Count > CrashesAllowed) {
            crashes.Clear();
            Fail(Texts.PageGaveUp);
        } else if (all) {
            host.Forget();
            Close();
            Start();
        } else {
            view?.CoreWebView2?.Reload();
        }
    }

    void Close() {
        var old = view;
        view = null;
        if (old is not null) Controls.Remove(old);
        old?.Dispose();
    }

    /// <param name="lacking">It takes the WebView2 Runtime, which is not there.</param>
    void Fail(string why, bool lacking = false) {
        Close();
        IsBroken = true;
        BuildNotice(why, lacking);
        Broken?.Invoke(why);
    }

    void BuildNotice(string why, bool lacking) {
        int pad = LogicalToDeviceUnits(24);
        var column = new FlowLayoutPanel {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(pad), BackColor = SystemColors.Window,
        };
        var text = new Label {
            AutoSize = true, MaximumSize = new(LogicalToDeviceUnits(560), 0), ForeColor = SystemColors.WindowText,
            Font = new("Microsoft YaHei UI", 10), Text = string.Format(Texts.Report, why, Log.File), Margin = new(0, 0, 0, pad / 2),
        };
        Button New(string name, Action click) {
            var button = new Button { AutoSize = true, Text = name, Font = text.Font, Padding = new(pad / 3, pad / 8, pad / 3, pad / 8) };
            button.Click += (_, _) => click();
            return button;
        }
        column.Controls.Add(text);
        if (lacking) column.Controls.Add(New(Texts.GetWebView, () => {
            try {
                Links.Open(Links.WebView);
            } catch (UserError e) {
                text.Text = e.Message + "\n" + Links.WebView;
            }
        }));
        column.Controls.Add(New(Texts.Again, Start));
        notice = column;
        Controls.Add(column);
    }

    public void SendText(string json) {
        try {
            view?.CoreWebView2?.PostWebMessageAsJson(json);
        } catch (InvalidOperationException) {
            // The browser just died; Recover follows, and the page asks for everything again.
        }
    }

    public void Send(JsonObject message) => SendText(message.ToJsonString(Hub.Json));

    /// <summary>Gives the page the keyboard. Its window has to be active.</summary>
    public void TakeKeyboard() => view?.Focus();
}
