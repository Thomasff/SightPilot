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
        open.Add(Item("默认应用", () => LocalFiles.Open(path), LocalFiles.Runs(path) ? "会运行，不直接打开" : null));
        var look = new MenuLook(dark, Native.Monitor.At(at).Scale);
        popup.Show(new(look,
            look.Group("复制",
                Item("绝对路径", () => LocalFiles.Copy(path)),
                Item("相对路径", () => LocalFiles.Copy(within!), within is not null ? null : workspace is null ? "没选工作区" : "不在工作区里"),
                Item("文件名", () => LocalFiles.Copy(name))),
            look.Group("打开方式", [.. open]),
            Item("在资源管理器中显示", () => LocalFiles.Reveal(path))), at, over: () => done(problem));
    }
}
