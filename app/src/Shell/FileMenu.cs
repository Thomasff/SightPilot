using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>What can be done with a file named on a page. A window of its own: the bar's shows nothing outside the bar.</summary>
public static class FileMenu {
    /// <param name="workspace">The folder relative paths start from, if the conversation has one.</param>
    /// <param name="done">Called once: with what went wrong, for the user, or null.</param>
    public static void Show(Popup popup, string path, string? workspace, Point at, bool dark, Action<string?> done) {
        string? problem = null;
        ToolStripMenuItem Item(string name, Action does, string? not = null) {
            var i = new ToolStripMenuItem(name) { Enabled = not is null, ShortcutKeyDisplayString = not };
            i.Click += (_, _) => {
                try {
                    does();
                } catch (UserError e) {
                    problem = e.Message;
                }
            };
            return i;
        }
        string? within = workspace is null ? null : LocalFiles.Within(workspace, path);
        string name = Path.GetFileName(path) is { Length: > 0 } n ? n : path;   // a drive has no name
        var open = new List<ToolStripMenuItem>();
        if (LocalFiles.Code() is { } code) open.Add(Item("VS Code", () => LocalFiles.OpenIn(code, path)));
        open.Add(Item(Texts.MenuDefault, () => LocalFiles.Open(path), LocalFiles.Runs(path) ? Texts.MenuRuns : null));
        var look = new MenuLook(dark, Native.Monitor.At(at).Scale);
        popup.Show(new(look,
            look.Group(Texts.MenuCopy,
                Item(Texts.MenuFullPath, () => LocalFiles.Copy(path)),
                Item(Texts.MenuRelativePath, () => LocalFiles.Copy(within!), within is not null ? null : workspace is null ? Texts.MenuNoWorkspace : Texts.MenuOutside),
                Item(Texts.MenuFileName, () => LocalFiles.Copy(name))),
            look.Group(Texts.MenuOpenWith, [.. open]),
            Item(Texts.MenuReveal, () => LocalFiles.Reveal(path))), at, over: () => done(problem));
    }
}
