using System.Globalization;

namespace SightPilot.Core;

/// <summary>Which language the interface is in. The pages have their words in web/src/text; here and in the shell they
/// are in Texts.resx, and in Texts.en.resx for English.</summary>
public static class Language {
    /// <summary>What there is.</summary>
    public const string Chinese = "zh-CN", English = "en";

    /// <summary>For someone who chose nothing: that of Windows if we have it, English otherwise.</summary>
    public static string Usual { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? Chinese : English;

    public static string Now { get; private set; } = Usual;

    /// <summary>For what is told to a model, which is not in Texts.resx.</summary>
    public static string Of(string chinese, string english) => Now == English ? english : chinese;

    /// <param name="setting">"system" or one of the above.</param>
    public static void Use(string setting) {
        Now = setting == "system" ? Usual : setting;
        // Taken by every thread that was given none of its own, and none is.
        CultureInfo.DefaultThreadCurrentUICulture = new(Now);
    }
}
