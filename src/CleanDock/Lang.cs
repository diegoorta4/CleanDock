using System.Globalization;

namespace CleanDock;

/// <summary>
/// The language CleanDock speaks: Spanish or English. Every text is written as <c>Lang.T("Spanish", "English")</c>
/// where it's used. "auto" follows Windows' display language (Spanish if Windows is in Spanish, else English).
/// </summary>
internal static class Lang
{
    public static bool English { get; private set; } = !IsWindowsSpanish();

    /// <summary>Raised when the language changes, so open windows can redraw their texts.</summary>
    public static event Action? Changed;

    public static string T(string spanish, string english) => English ? english : spanish;

    /// <summary>Takes the language from the settings; tells the open windows if it changed.</summary>
    public static void Apply(DockConfig config)
    {
        var english = config.Language switch { "en" => true, "es" => false, _ => !IsWindowsSpanish() };
        if (english == English) return;
        English = english;
        Changed?.Invoke();
    }

    /// <summary>For dates: Windows' own format when it's in the same language, else a standard one.</summary>
    public static CultureInfo Culture
    {
        get
        {
            var current = CultureInfo.CurrentCulture;
            var language = English ? "en" : "es";
            if (current.TwoLetterISOLanguageName == language) return current;
            return CultureInfo.GetCultureInfo(English ? "en-GB" : "es-ES");
        }
    }

    private static bool IsWindowsSpanish() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";
}
