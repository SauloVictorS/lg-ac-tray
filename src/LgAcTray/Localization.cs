// The UI language: Portuguese or English. Every text is written in both, side by side, where it is
// used: L.T("Ligar", "Turn on"). "auto" (the default) follows the Windows language: Portuguese if
// Windows is in Portuguese, English otherwise.

using System.Globalization;

namespace LgAcTray;

public enum UiLanguage { Pt, En }

public static class L
{
    /// <summary>The language in use. Changes only on the UI thread (at startup and in Settings).</summary>
    public static UiLanguage Current { get; set; } = FromWindows();

    public static bool En => Current == UiLanguage.En;

    /// <summary>The text in the language in use.</summary>
    public static string T(string pt, string en) => Current == UiLanguage.En ? en : pt;

    /// <summary>The app name, in titles, the tooltip and notifications.</summary>
    public static string App => T("Ar-condicionado", "Air conditioner");

    /// <summary>The language from the configuration: "pt", "en" or "auto" (the Windows one).</summary>
    public static UiLanguage FromConfig(string? language) => language?.Trim().ToLowerInvariant() switch
    {
        "pt" => UiLanguage.Pt,
        "en" => UiLanguage.En,
        _ => FromWindows(),
    };

    public static UiLanguage FromWindows() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? UiLanguage.Pt : UiLanguage.En;
}
