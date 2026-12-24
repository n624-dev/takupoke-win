using Takupoke.Core;

namespace Takupoke.Win.Platform;

/// <summary>The language the app is shown in: the user's choice, or the first language of Windows.</summary>
internal static class DisplayLanguage
{
    // Read from Windows rather than CultureInfo, which can follow the override below.
    private static string System
    {
        get
        {
            // Offline tests are written for the Japanese text whatever the language of the test machine is.
            if (Environment.GetEnvironmentVariable("TAKUPOKE_OFFLINE_TEST_MODE") == "1") return Environment.GetEnvironmentVariable("TAKUPOKE_TEST_LANGUAGE") ?? "ja";
            try { return Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault() ?? "ja"; }
            catch { return "ja"; }
        }
    }
    /// <summary>For the calendar and time controls of Windows.</summary>
    internal static string Tag => Localization.IsEnglish ? "en-US" : "ja-JP";
    internal static void Apply(string setting)
    {
        SetLanguage(Resolve(setting, System));
        // The words inside the standard controls. Windows can refuse this; the app's own text does not depend on it.
        try { Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Tag; } catch { }
    }
}
