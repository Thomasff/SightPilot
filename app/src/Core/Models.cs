namespace SightPilot.Core;

/// <summary>Which models to ask, from the settings and the keys. Call on the hub's queue.</summary>
public class Models(SettingsStore settings, KeyStore keys) {
    /// <summary>The main model unless the user names another, and the only one all of this was tried with.</summary>
    public const string Url = "https://api.deepseek.com", MainName = "deepseek-flash";

    /// <summary>null without a key.</summary>
    public ModelAt? Main() => keys.InUse() is { } m && keys.Read() is { } key
        ? new((string)m["url"]!, (string)m["name"]!, key, Quick: false, m["context"] is { } c ? long.Parse(c.ToJsonString()) : null) : null;

    /// <summary>The one for small jobs; null when there is none, or no key for it.</summary>
    public ModelAt? Quick() =>
        settings.Current["model"]!["quick"] is { } q && keys.ReadQuick() is { } key
            ? new((string?)q["url"] is { Length: > 0 } url ? url : keys.MainUrl, (string)q["name"]!, key, Quick: true) : null;
}
