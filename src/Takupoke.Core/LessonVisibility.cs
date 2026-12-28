namespace Takupoke.Core;

public static class ArtElective
{
    public static IReadOnlyList<string> Choices { get; } = ["音楽", "美術", "書道"];
    public static bool Applies(string cls) => cls.StartsWith("1_", StringComparison.Ordinal);
    public static string Title(IEnumerable<string> names) => "芸術（" + string.Join("・", names) + "）";
    public static string[]? Options(string source)
    {
        var text = SchoolNames.Compact(source);
        if (!text.StartsWith("芸術", StringComparison.Ordinal)) return null;
        var rest = text[2..];
        var end = rest.IndexOf(')');
        if (!rest.StartsWith('(') || end < 0)
            return rest.Length == 0 || rest.StartsWith(':') ? [] : null;
        var names = rest[1..end].Split(['・', ',', '、', '/'], StringSplitOptions.RemoveEmptyEntries);
        return names.All(Choices.Contains) ? names : [];
    }
}

public sealed class LessonVisibility(UserPreferences preferences)
{
    private readonly HashSet<string> _classes = preferences.SelectedClasses.Where(ArtElective.Applies).ToHashSet();
    private readonly string? _art = ArtElective.Choices.Contains(preferences.ArtElective) ? preferences.ArtElective : null;
    public string? Art(string cls) => _classes.Contains(cls) ? _art : null;
    public string ArtRevision => _art is null || _classes.Count == 0 ? "" : "|" + _art + "|" + string.Join(",", _classes.Order(StringComparer.Ordinal));
    public bool Hides(string cls, params string[] subjects)
    {
        if (Art(cls) is not { } art) return false;
        var named = subjects.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        return named.Length > 0 && named.All(s => ArtElective.Options(s) is { Length: > 0 } options && !options.Contains(art));
    }
    public bool Hides(ScheduleChange row) => Hides(row.DisplayClassName, row.BeforeSubject, row.IsCancellation ? "" : row.AfterSubject);
}
