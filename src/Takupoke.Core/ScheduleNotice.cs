using System.Globalization;

namespace Takupoke.Core;

public enum NoticeEdition { Same, Replaced, Unavailable }

/// <summary>
/// What a delivered notice says about its target, so that opening it later can show the right week. It holds no subject,
/// teacher, class or file name.
/// </summary>
/// <param name="Document">The digest of the file the notice was about.</param>
/// <param name="Selection">Identifies the classes and settings the days were chosen for.</param>
public sealed record ScheduleNotice(string Kind, string? Document, string? Selection, IReadOnlyList<DateOnly> Days)
{
    // Windows limits the whole notice to 5 KB.
    public const int DayLimit = 60;
    private const string DayFormat = "yyyyMMdd";
    public static ScheduleNotice Create(string kind, string? document, string? selection, IEnumerable<DateOnly>? days = null) =>
        new(kind, document, selection, (days ?? []).Distinct().Order().Take(DayLimit).ToArray());
    public static string SelectionRevision(IEnumerable<string> classes, bool international, string rules) =>
        NotificationDiff.Digest(string.Join("|", classes.Order(StringComparer.Ordinal).Append(international ? "international" : "ordinary").Append(rules)));

    public IReadOnlyList<KeyValuePair<string, string>> Arguments()
    {
        var values = new List<KeyValuePair<string, string>> { new("destination", "timetable"), new("kind", Kind) };
        if (Document is not null) values.Add(new("document", Document));
        if (Selection is not null) values.Add(new("selection", Selection));
        if (Days.Count > 0) values.Add(new("days", string.Join(",", Days.Select(day => day.ToString(DayFormat, CultureInfo.InvariantCulture)))));
        return values;
    }
    /// <summary>Null for a notice of an earlier version, which only opens the timetable.</summary>
    public static ScheduleNotice? Read(IEnumerable<KeyValuePair<string, string>> arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in arguments) values.TryAdd(pair.Key, pair.Value);
        if (values.GetValueOrDefault("destination") != "timetable" || values.GetValueOrDefault("kind") is not ("changes" or "exam" or "examReturn")) return null;
        static string? Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower) ? value : null;
        var days = (values.GetValueOrDefault("days") ?? "").Split(',').Take(DayLimit)
            .Select(text => DateOnly.TryParseExact(text, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null).OfType<DateOnly>();
        return Create(values["kind"], Digest(values.GetValueOrDefault("document")), Digest(values.GetValueOrDefault("selection")), days);
    }

    public NoticeEdition Edition(string? currentDocument) => Document is null || currentDocument is null ? NoticeEdition.Unavailable
        : Document == currentDocument ? NoticeEdition.Same : NoticeEdition.Replaced;
    /// <summary>The announced day while the same file and settings are in use, otherwise the next day the current data has something on.</summary>
    public DateOnly? Target(DateOnly today, string? currentDocument, string selection, bool showsChanges, IEnumerable<DateOnly> upcoming)
    {
        if (Kind == "changes" && showsChanges && Selection == selection && Edition(currentDocument) == NoticeEdition.Same
            && Days.Where(day => day >= today).Cast<DateOnly?>().FirstOrDefault() is { } announced) return announced;
        return upcoming.Where(day => day >= today).Cast<DateOnly?>().Min();
    }
}
