using System.ComponentModel;
using System.Diagnostics;
using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>Opens the few addresses our pages may lead to, in the user's own browser or mail program.</summary>
static class Links {
    /// <summary>Where the services we recommend give out keys, see web/src/settings/services.ts.</summary>
    static readonly string[] Keys = ["https://platform.deepseek.com/api_keys", "https://bailian.console.aliyun.com/cn-beijing/model/settings/api-key"];

    /// <summary>Where Microsoft gives out what shows our pages.</summary>
    public const string WebView = "https://developer.microsoft.com/microsoft-edge/webview2/consumer/";
    /// <summary>Where Windows can be told to let desktop programs use the microphone, see web/src/voice.tsx.</summary>
    const string Microphone = "ms-settings:privacy-microphone";

    /// <summary>GitHub, those, and mail to the author. A page shows text from models and files, so it does not get to open just anything.</summary>
    public static bool Allowed(string url) =>
        Keys.Contains(url) || url is WebView or Microphone || Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" && u.IsDefaultPort && u.UserInfo.Length == 0
            ? u.Host == "github.com" : url.Split('?')[0] == "mailto:thomasstt@163.com");

    public static void Open(string url) {
        if (!Allowed(url)) throw new UserError(Texts.LinkRefused);
        try {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        } catch (Win32Exception e) {
            Log.Write(e);
            throw new UserError(url.StartsWith("mailto:") ? Texts.MailNotOpened : Texts.BrowserNotOpened);
        }
    }
}
