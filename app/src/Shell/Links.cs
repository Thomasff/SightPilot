using System.ComponentModel;
using System.Diagnostics;
using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>Opens the few addresses our pages may lead to, in the user's own browser or mail program.</summary>
static class Links {
    /// <summary>GitHub, and mail to the author. A page shows text from models and files, so it does not get to open just anything.</summary>
    public static bool Allowed(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
            ? u.Host == "github.com" : url.Split('?')[0] == "mailto:thomasstt@163.com");

    public static void Open(string url) {
        if (!Allowed(url)) throw new UserError("不能打开这个地址");
        try {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        } catch (Win32Exception e) {
            Log.Write(e);
            throw new UserError(url.StartsWith("mailto:") ? "没能打开邮件软件。可以复制邮箱和版本信息，用网页邮箱发。" : "没能打开浏览器。");
        }
    }
}
