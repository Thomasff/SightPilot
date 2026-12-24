namespace SightPilot.Core;

/// <summary>Which models to ask, from the settings and the keys. Call on the hub's queue.</summary>
public class Models(SettingsStore settings, KeyStore keys) {
    const string Url = "https://api.deepseek.com", MainName = "deepseek-flash";

    /// <summary>null without a key.</summary>
    public ModelAt? Main() => keys.Read() is { } key ? new(Url, MainName, key, Quick: false) : null;

    /// <summary>The one for small jobs; null when there is none, or no key for it.</summary>
    public ModelAt? Quick() =>
        settings.Current["model"]!["quick"] is { } q && keys.ReadQuick() is { } key
            ? new((string?)q["url"] is { Length: > 0 } url ? url : Url, (string)q["name"]!, key, Quick: true) : null;
}
