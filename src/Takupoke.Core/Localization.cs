using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Takupoke.Core;

public enum AppLanguage { Japanese, English }

/// <summary>
/// The words of the app in Japanese and English. The Japanese text in the code is the key, as on iOS; en.json holds the English.
/// Only text the app itself writes goes through here, and only where it is shown. Subjects, teachers, rooms, classes, events,
/// notes, links and anything the user typed stay as they are, and saved, compared or parsed text stays Japanese.
/// </summary>
public static class Localization
{
    private sealed record Catalog(IReadOnlyDictionary<string, string> Text, IReadOnlyList<(Regex Pattern, string Key)> Messages);
    private static readonly Lazy<Catalog> English = new(Load);
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly AsyncLocal<AppLanguage?> Scoped = new();
    private static AppLanguage _language;

    public static AppLanguage Language => Scoped.Value ?? _language;
    public static bool IsEnglish => Language == AppLanguage.English;
    public static void SetLanguage(AppLanguage language) => _language = language;
    /// <summary>The language for a saved setting ("system", "ja", "en"). Like iOS, a language the app does not have falls back to Japanese.</summary>
    public static AppLanguage Resolve(string setting, string systemLanguage) =>
        (setting is "ja" or "en" ? setting : systemLanguage).Split('-', '_')[0].Equals("en", StringComparison.OrdinalIgnoreCase)
            ? AppLanguage.English : AppLanguage.Japanese;
    /// <summary>Uses a language only in the current call, for tests that run beside others.</summary>
    internal static IDisposable Use(AppLanguage language) { var previous = Scoped.Value; Scoped.Value = language; return new Restore(previous); }
    private sealed class Restore(AppLanguage? previous) : IDisposable { public void Dispose() => Scoped.Value = previous; }

    /// <summary>A fixed text, or a finished message of the app (such as a saved failure) that matches a listed message.</summary>
    public static string Tr(string text)
    {
        if (!IsEnglish || text.Length == 0) return text;
        if (English.Value.Text.TryGetValue(text, out var translated)) return translated;
        foreach (var (pattern, key) in English.Value.Messages)
            if (pattern.Match(text) is { Success: true } match)
                return Fill(English.Value.Text[key], [.. match.Groups.Values.Skip(1).Select(group => (object?)Tr(group.Value))]);
        return text;
    }
    /// <summary>Marks a text that is kept as it is and passed to <see cref="Tr"/> later, when it is shown.</summary>
    public static string Key(string text) => text;
    /// <summary>A text with values. The values can move in the translation, and "{0|one|many}" picks a word by a count.</summary>
    public static string Trf(FormattableString text) => IsEnglish && English.Value.Text.TryGetValue(text.Format, out var translated)
        ? Fill(translated, text.GetArguments()) : text.ToString();

    private static readonly Regex Plural = new(@"\{([0-9]+)\|([^|{}]*)\|([^|{}]*)\}", RegexOptions.CultureInvariant);
    private static string Fill(string format, object?[] values) => string.Format(EnglishCulture, Plural.Replace(format, match =>
        Convert.ToString(values[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)], CultureInfo.InvariantCulture) == "1"
            ? match.Groups[2].Value : match.Groups[3].Value), values);

    private static Catalog Load()
    {
        using var stream = typeof(Localization).Assembly.GetManifestResourceStream("Takupoke.Core.en.json")!;
        using var document = JsonDocument.Parse(stream);
        var text = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in document.RootElement.EnumerateObject())
            foreach (var entry in section.Value.EnumerateObject()) text.Add(entry.Name, entry.Value.GetString()!);
        // A longer message is more specific, so it is tried first.
        var messages = document.RootElement.GetProperty("messages").EnumerateObject().Where(entry => entry.Name.Contains('{'))
            .OrderByDescending(entry => entry.Name.Length)
            .Select(entry => (new Regex(@"\A" + Regex.Replace(Regex.Escape(entry.Name), @"\\\{[0-9]+\}", "(.+?)") + @"\z", RegexOptions.CultureInvariant | RegexOptions.Singleline), entry.Name)).ToArray();
        return new(text, messages);
    }
}
